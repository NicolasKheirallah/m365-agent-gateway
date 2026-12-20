using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Microsoft.Identity.Client;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.Data;

namespace M365Gateway.Infrastructure.Security;

/// <summary>
/// Process-wide MSAL confidential-client cache keyed by immutable connection identity. MSAL
/// applications (and their in-memory token caches) are thread-safe and expensive to construct;
/// registering this factory as a singleton lets separate scoped request services share them.
/// Connection tenant, client ID and authentication mode are immutable. The credential is read on every
/// request (AGW-AUTH-009): an application is reused only while the credential's fingerprint is unchanged,
/// so a rotated secret or certificate takes effect on the next token request without a restart. A
/// configured credential that cannot be read is refused, never replaced by the previous application.
/// Failed constructions are evicted so a corrected configuration or readable credential can retry.
/// </summary>
public sealed class MsalClientApplicationFactory(
    IConfiguration configuration,
    IOptions<GatewaySettings> settings)
{
    private readonly ConcurrentDictionary<string, CredentialEntry> _apps = new(StringComparer.Ordinal);
    private readonly object _onBehalfOfGate = new();
    private readonly Dictionary<string, LinkedListNode<OnBehalfOfPartition>> _onBehalfOfIndex = new(StringComparer.Ordinal);
    private readonly LinkedList<OnBehalfOfPartition> _onBehalfOfRecency = new();

    private sealed record CredentialEntry(string Fingerprint, Lazy<IConfidentialClientApplication> Application);

    private sealed record OnBehalfOfPartition(string Key, Lazy<IConfidentialClientApplication> Application);

    /// <summary>The credential as read for one request. Only the fingerprint and the resolved secret are kept.</summary>
    private sealed record CredentialSnapshot(ConnectionCredentialSettings Settings, string? ClientSecret, string Fingerprint);

    public IConfidentialClientApplication GetOrCreate(ConnectionEntity connection)
    {
        var snapshot = ReadSnapshot(connection);
        var entry = _apps.AddOrUpdate(
            connection.Id,
            _ => NewEntry(connection, snapshot),
            (_, current) => string.Equals(current.Fingerprint, snapshot.Fingerprint, StringComparison.Ordinal)
                ? current
                : NewEntry(connection, snapshot));
        try
        {
            return entry.Application.Value;
        }
        catch
        {
            // A failed build (missing/malformed credential, unreadable certificate)
            // must not poison the singleton cache until restart. Remove only this failed instance
            // so a corrected configuration or file can be retried without disturbing a concurrent winner.
            _apps.TryRemove(new KeyValuePair<string, CredentialEntry>(connection.Id, entry));
            throw;
        }
    }

    /// <summary>
    /// AGW-AUTH-008. The MSAL application for one user assertion, used for the on-behalf-of exchange. MSAL keys
    /// on-behalf-of entries by a hash of the upstream assertion, and its default in-memory cache has no size limit, so
    /// every distinct assertion would add entries for the life of the process. Each assertion here gets its own
    /// application, and the applications are held in a least-recently-used set bounded by Gateway:Entra:OboMaxPartitions.
    /// An evicted application is rebuilt on its next use, which costs one token exchange. Entries never cross
    /// assertions: each application matches entries only on its own assertion hash.
    /// </summary>
    public IConfidentialClientApplication GetOrCreateForOnBehalfOf(ConnectionEntity connection, string incomingUserAssertion)
    {
        var snapshot = ReadSnapshot(connection);
        var key = connection.Id + "\u001f" + snapshot.Fingerprint + "\u001f" +
                  Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(incomingUserAssertion)));
        Lazy<IConfidentialClientApplication> application;
        lock (_onBehalfOfGate)
        {
            if (_onBehalfOfIndex.TryGetValue(key, out var existing))
            {
                _onBehalfOfRecency.Remove(existing);
                _onBehalfOfRecency.AddFirst(existing);
                application = existing.Value.Application;
            }
            else
            {
                application = new Lazy<IConfidentialClientApplication>(
                    () => Build(connection, snapshot),
                    LazyThreadSafetyMode.ExecutionAndPublication);
                _onBehalfOfIndex[key] = _onBehalfOfRecency.AddFirst(new OnBehalfOfPartition(key, application));
                var limit = Math.Clamp(settings.Value.Entra.OboMaxPartitions, EntraSettings.MinOboMaxPartitions, EntraSettings.MaxOboMaxPartitions);
                while (_onBehalfOfIndex.Count > limit)
                {
                    var oldest = _onBehalfOfRecency.Last!;
                    _onBehalfOfRecency.RemoveLast();
                    _onBehalfOfIndex.Remove(oldest.Value.Key);
                }
            }
        }

        try
        {
            return application.Value;
        }
        catch
        {
            // Same rule as GetOrCreate: a failed build is not kept, so a corrected configuration can be retried.
            lock (_onBehalfOfGate)
            {
                if (_onBehalfOfIndex.TryGetValue(key, out var failed) && ReferenceEquals(failed.Value.Application, application))
                {
                    _onBehalfOfRecency.Remove(failed);
                    _onBehalfOfIndex.Remove(key);
                }
            }
            throw;
        }
    }

    /// <summary>The number of on-behalf-of applications currently held. It never exceeds Gateway:Entra:OboMaxPartitions.</summary>
    public int OnBehalfOfPartitionCount
    {
        get
        {
            lock (_onBehalfOfGate)
            {
                return _onBehalfOfIndex.Count;
            }
        }
    }

    public ConnectionCredentialSettings ReadCredentialSettings(string connectionId)
    {
        var section = configuration.GetSection($"Gateway:ConnectionCredentials:{connectionId}");
        var value = new ConnectionCredentialSettings();
        section.Bind(value);
        return value;
    }

    private CredentialEntry NewEntry(ConnectionEntity connection, CredentialSnapshot snapshot) =>
        new(snapshot.Fingerprint, new Lazy<IConfidentialClientApplication>(
            () => Build(connection, snapshot),
            LazyThreadSafetyMode.ExecutionAndPublication));

    /// <summary>
    /// Reads the credential now. A configured secret reference or certificate that cannot be read throws here, so a
    /// rotation that broke the credential fails the request instead of silently using the previous application.
    /// </summary>
    private CredentialSnapshot ReadSnapshot(ConnectionEntity connection)
    {
        var credentials = ReadCredentialSettings(connection.Id);
        if (!credentials.IsConfigured())
        {
            throw new MsalClientException("credential_not_configured", "No client credential is configured for this connection.");
        }

        var clientSecret = credentials.Kind == ConnectionCredentialKind.ClientSecret ? ResolveClientSecret(credentials) : null;
        return new CredentialSnapshot(credentials, clientSecret, Fingerprint(connection, credentials, clientSecret));
    }

    /// <summary>
    /// A digest of everything that changes the application: authority, tenant, client, credential kind and the
    /// credential material. The secret and certificate password are hashed, so no credential value is kept in a key.
    /// </summary>
    private string Fingerprint(ConnectionEntity connection, ConnectionCredentialSettings credentials, string? clientSecret)
    {
        var parts = new List<string>
        {
            settings.Value.Entra.AuthorityHost.TrimEnd('/'),
            connection.TenantId,
            connection.ClientId,
            credentials.Kind.ToString(),
        };
        switch (credentials.Kind)
        {
            case ConnectionCredentialKind.ClientSecret:
                parts.Add(Digest(Encoding.UTF8.GetBytes(clientSecret ?? string.Empty)));
                break;
            case ConnectionCredentialKind.ClientCertificate:
                parts.Add(string.IsNullOrEmpty(credentials.CertificatePath)
                    ? string.Empty
                    : Digest(File.ReadAllBytes(credentials.CertificatePath)));
                parts.Add(Digest(Encoding.UTF8.GetBytes(credentials.CertificatePassword ?? string.Empty)));
                break;
            case ConnectionCredentialKind.ClientAssertionFile:
                parts.Add(credentials.ClientAssertionFile ?? string.Empty);
                break;
        }
        return Digest(Encoding.UTF8.GetBytes(string.Join('\n', parts)));
    }

    private static string Digest(byte[] value) => Convert.ToHexString(SHA256.HashData(value));

    private IConfidentialClientApplication Build(ConnectionEntity connection, CredentialSnapshot snapshot)
    {
        var credentials = snapshot.Settings;
        var authority = settings.Value.Entra.AuthorityHost.TrimEnd('/');
        var builder = ConfidentialClientApplicationBuilder
            .Create(connection.ClientId)
            .WithAuthority(new Uri($"{authority}/{connection.TenantId}"), validateAuthority: true)
            .WithTenantId(connection.TenantId)
            .WithClientCapabilities(["cp1"])
            .WithRedirectUri("http://localhost/unused");

        switch (credentials.Kind)
        {
            case ConnectionCredentialKind.ClientSecret:
                builder = builder.WithClientSecret(snapshot.ClientSecret!);
                break;
            case ConnectionCredentialKind.ClientCertificate:
                builder = builder.WithCertificate(LoadCertificate(credentials));
                break;
            case ConnectionCredentialKind.ClientAssertionFile:
                var path = credentials.ClientAssertionFile!;
                builder = builder.WithClientAssertion(async ct => (await File.ReadAllTextAsync(path, ct)).Trim());
                break;
            case ConnectionCredentialKind.ManagedIdentity:
                throw new MsalClientException("credential_kind_not_supported_for_msal", "Managed identity is handled by Azure.Identity for client-credential flows and cannot be used for OBO.");
            default:
                throw new MsalClientException("credential_kind_not_supported", "The configured credential kind is not supported.");
        }

        return builder.Build();
    }

    /// <summary>Resolves the secret for MSAL. A reference that cannot be read is reported as an MSAL configuration error, and nothing else is tried.</summary>
    private static string ResolveClientSecret(ConnectionCredentialSettings credentials)
    {
        try
        {
            return credentials.ResolveClientSecret();
        }
        catch (ClientSecretReferenceException ex)
        {
            throw new MsalClientException(ex.Code, ex.Message);
        }
    }

    private static X509Certificate2 LoadCertificate(ConnectionCredentialSettings credentials)
    {
        var path = credentials.CertificatePath ?? throw new InvalidOperationException("Certificate path missing.");
        if (path.EndsWith(".pem", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".crt", StringComparison.OrdinalIgnoreCase))
        {
            return string.IsNullOrEmpty(credentials.CertificatePassword)
                ? X509Certificate2.CreateFromPemFile(path)
                : X509Certificate2.CreateFromEncryptedPemFile(path, credentials.CertificatePassword);
        }
        return X509CertificateLoader.LoadPkcs12FromFile(path, credentials.CertificatePassword);
    }
}
