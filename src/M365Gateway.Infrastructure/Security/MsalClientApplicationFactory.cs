using System.Collections.Concurrent;
using System.Security.Cryptography.X509Certificates;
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
