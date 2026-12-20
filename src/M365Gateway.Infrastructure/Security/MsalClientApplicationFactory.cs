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
/// Connection tenant, client ID, and authentication mode are immutable; credential configuration
/// is read once when the app is first built and requires a process restart to rotate. Failed
/// constructions are evicted so a corrected configuration or readable credential can retry.
/// </summary>
public sealed class MsalClientApplicationFactory(
    IConfiguration configuration,
    IOptions<GatewaySettings> settings)
{
    private readonly ConcurrentDictionary<string, Lazy<IConfidentialClientApplication>> _apps = new(StringComparer.Ordinal);
    private readonly object _onBehalfOfGate = new();
    private readonly Dictionary<string, LinkedListNode<OnBehalfOfPartition>> _onBehalfOfIndex = new(StringComparer.Ordinal);
    private readonly LinkedList<OnBehalfOfPartition> _onBehalfOfRecency = new();

    private sealed record OnBehalfOfPartition(string Key, Lazy<IConfidentialClientApplication> Application);

    public IConfidentialClientApplication GetOrCreate(ConnectionEntity connection)
    {
        var lazy = _apps.GetOrAdd(connection.Id,
            _ => new Lazy<IConfidentialClientApplication>(
                () => Build(connection),
                LazyThreadSafetyMode.ExecutionAndPublication));
        try
        {
            return lazy.Value;
        }
        catch
        {
            // A failed build (missing/malformed credential, unreadable certificate)
            // must not poison the singleton cache until restart. Remove only this failed instance
            // so a corrected configuration or file can be retried without disturbing a concurrent winner.
            _apps.TryRemove(new KeyValuePair<string, Lazy<IConfidentialClientApplication>>(connection.Id, lazy));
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
        var key = connection.Id + "\u001f" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(incomingUserAssertion)));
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
                    () => Build(connection),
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

    private IConfidentialClientApplication Build(ConnectionEntity connection)
    {
        var credentials = ReadCredentialSettings(connection.Id);
        if (!credentials.IsConfigured())
        {
            throw new MsalClientException("credential_not_configured", "No client credential is configured for this connection.");
        }

        var authority = settings.Value.Entra.AuthorityHost.TrimEnd('/');
        var builder = ConfidentialClientApplicationBuilder
            .Create(connection.ClientId)
            .WithAuthority(new Uri($"{authority}/{connection.TenantId}"), validateAuthority: true)
            .WithTenantId(connection.TenantId)
            .WithRedirectUri("http://localhost/unused");

        switch (credentials.Kind)
        {
            case ConnectionCredentialKind.ClientSecret:
                builder = builder.WithClientSecret(ResolveClientSecret(credentials));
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
