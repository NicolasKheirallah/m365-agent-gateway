using System.Collections.Concurrent;
using System.Security.Cryptography.X509Certificates;
using Azure.Core;
using Azure.Identity;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Identity.Client;
using Microsoft.IdentityModel.JsonWebTokens;
using M365Gateway.Core.Providers;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.Data;

namespace M365Gateway.Infrastructure.Security;

public sealed record TokenAcquisitionResult(bool Success, DownstreamCredential? Credential, string ErrorCode, string SafeMessage);

public interface IOnBehalfOfTokenProvider
{
    Task<TokenAcquisitionResult> ExchangeAsync(
        string connectionId,
        string incomingUserAssertion,
        IReadOnlyList<string> graphPermissions,
        CancellationToken cancellationToken);
}

public interface IApplicationTokenProvider
{
    Task<TokenAcquisitionResult> AcquireAsync(
        string connectionId,
        IReadOnlyList<string> graphPermissions,
        CancellationToken cancellationToken);
}

/// <summary>
/// MSAL-backed downstream token acquisition. Every method is explicit about connection,
/// authentication mode, and target Graph scope. There is no silent fallback between modes.
/// </summary>
public sealed class MsalConnectionTokenService(
    IConfiguration configuration,
    IOptions<GatewaySettings> settings,
    GatewayDbContext db,
    TimeProvider timeProvider,
    IDelegatedOAuthClient delegatedOAuthClient,
    DelegatedSessionRefreshLock sessionRefreshLock,
    ILogger<MsalConnectionTokenService> logger) : IOnBehalfOfTokenProvider, IApplicationTokenProvider, IDelegatedTokenProvider
{
    public const string GraphScopePrefix = "https://graph.microsoft.com/";
    private readonly ConcurrentDictionary<string, IConfidentialClientApplication> _apps = new(StringComparer.Ordinal);

    public async Task<TokenAcquisitionResult> ExchangeAsync(
        string connectionId,
        string incomingUserAssertion,
        IReadOnlyList<string> graphPermissions,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(incomingUserAssertion))
        {
            return Fail("missing_user_assertion", "A validated user assertion is required for delegated access.");
        }
        if (graphPermissions.Count == 0)
        {
            return Fail("no_delegated_permissions", "This operation has no delegated permission contract.");
        }

        var connection = await db.Connections.FindAsync([connectionId], cancellationToken);
        if (connection is null || connection.Status != ConnectionStatus.Active || connection.Provider != "graph")
        {
            return Fail("connection_unavailable", "The Microsoft 365 connection is not active.");
        }
        if (connection.AuthenticationMode != Core.Auth.AuthenticationMode.OnBehalfOf)
        {
            return Fail("auth_mode_mismatch", "This connection is not configured for On-Behalf-Of authentication.");
        }

        try
        {
            var app = GetOrBuildApp(connection);
            var scopes = ToGraphScopes(graphPermissions);
            var result = await app.AcquireTokenOnBehalfOf(scopes, new UserAssertion(incomingUserAssertion))
                .ExecuteAsync(cancellationToken);
            return Success(result, isSynthetic: false);
        }
        catch (MsalUiRequiredException ex)
        {
            logger.LogWarning("OBO requires user interaction or consent for connection {ConnectionId}: {MsalError}", connectionId, ex.ErrorCode);
            return Fail("consent_required", "Microsoft Entra requires additional user or admin consent for this delegated operation.");
        }
        catch (MsalServiceException ex)
        {
            logger.LogWarning("OBO exchange failed for connection {ConnectionId}: {MsalError}", connectionId, ex.ErrorCode);
            return MapServiceError(ex);
        }
        catch (MsalClientException ex)
        {
            logger.LogWarning("OBO client configuration error for connection {ConnectionId}: {MsalError}", connectionId, ex.ErrorCode);
            return Fail("token_configuration_error", "The Microsoft identity client configuration is invalid for this operation.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Fail("token_timeout", "Downstream token acquisition timed out.");
        }
    }

    public async Task<TokenAcquisitionResult> AcquireAsync(
        string connectionId,
        IReadOnlyList<string> graphPermissions,
        CancellationToken cancellationToken)
    {
        if (graphPermissions.Count == 0)
        {
            return Fail("no_application_permissions", "This operation has no application permission contract.");
        }

        var connection = await db.Connections.FindAsync([connectionId], cancellationToken);
        if (connection is null || connection.Status != ConnectionStatus.Active || connection.Provider != "graph")
        {
            return Fail("connection_unavailable", "The Microsoft 365 connection is not active.");
        }
        if (connection.AuthenticationMode != Core.Auth.AuthenticationMode.Application)
        {
            return Fail("auth_mode_mismatch", "This connection is not configured for application-only authentication.");
        }

        var credentialSettings = ReadCredentialSettings(connectionId);
        if (credentialSettings.Kind == ConnectionCredentialKind.ManagedIdentity)
        {
            try
            {
                TokenCredential credential = new ManagedIdentityCredential(
                    string.IsNullOrWhiteSpace(credentialSettings.ManagedIdentityClientId)
                        ? ManagedIdentityId.SystemAssigned
                        : ManagedIdentityId.FromUserAssignedClientId(credentialSettings.ManagedIdentityClientId));
                var scopes = ToGraphScopes(graphPermissions);
                var accessToken = await credential.GetTokenAsync(new TokenRequestContext(scopes.ToArray()), cancellationToken);
                var (tokenScopes, tokenRoles) = ReadJwtClaims(accessToken.Token);
                return TokenSuccess(accessToken.Token, accessToken.ExpiresOn, tokenScopes, tokenRoles);
            }
            catch (CredentialUnavailableException ex)
            {
                logger.LogWarning("Managed identity unavailable for connection {ConnectionId}: {ErrorType}", connectionId, ex.GetType().Name);
                return Fail("managed_identity_unavailable", "No managed identity is available for this connection.");
            }
            catch (AuthenticationFailedException ex)
            {
                logger.LogWarning("Managed identity token request failed for connection {ConnectionId}: {ErrorType}", connectionId, ex.GetType().Name);
                return Fail("token_acquisition_failed", "The application token could not be acquired.");
            }
        }

        if (credentialSettings.Kind == ConnectionCredentialKind.ClientAssertionFile && !File.Exists(credentialSettings.ClientAssertionFile))
        {
            return Fail("credential_not_configured", "The workload identity assertion file is missing.");
        }

        try
        {
            var app = GetOrBuildApp(connection);
            var scopes = ToGraphScopes(graphPermissions);
            var result = await app.AcquireTokenForClient(scopes).ExecuteAsync(cancellationToken);
            return Success(result, isSynthetic: false);
        }
        catch (MsalServiceException ex)
        {
            logger.LogWarning("Application token request failed for connection {ConnectionId}: {MsalError}", connectionId, ex.ErrorCode);
            return MapServiceError(ex);
        }
        catch (MsalClientException ex)
        {
            logger.LogWarning("Application client configuration error for connection {ConnectionId}: {MsalError}", connectionId, ex.ErrorCode);
            return Fail("token_configuration_error", "The Microsoft identity client configuration is invalid for this operation.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Fail("token_timeout", "Downstream token acquisition timed out.");
        }
    }

    public async Task<TokenAcquisitionResult> AcquireAsync(
        string connectionId,
        string sessionId,
        IReadOnlyList<string> graphPermissions,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return Fail("session_invalid", "A delegated session credential is required for this operation.");
        }
        if (graphPermissions.Count == 0)
        {
            return Fail("no_delegated_permissions", "This operation has no delegated permission contract.");
        }
        var connection = await db.Connections.AsNoTracking().FirstOrDefaultAsync(c => c.Id == connectionId, cancellationToken);
        if (connection is null || connection.Status != ConnectionStatus.Active || connection.Provider != "graph")
        {
            return Fail("connection_unavailable", "The Microsoft 365 connection is not active.");
        }
        if (connection.AuthenticationMode != Core.Auth.AuthenticationMode.Delegated)
        {
            return Fail("auth_mode_mismatch", "This connection is not configured for interactive delegated sessions.");
        }

        using var sessionLease = await sessionRefreshLock.AcquireAsync(sessionId, cancellationToken);
        try
        {
            var now = timeProvider.GetUtcNow();
            var session = await db.DelegatedSessions.AsNoTracking().FirstOrDefaultAsync(s => s.Id == sessionId, cancellationToken);
            if (session is null || session.ConnectionId != connection.Id ||
                !string.Equals(session.TenantId, connection.TenantId, StringComparison.Ordinal) ||
                !string.Equals(session.ClientAppId, connection.ClientId, StringComparison.OrdinalIgnoreCase) ||
                session.RevokedAt is not null || session.ExpiresAt <= now ||
                string.IsNullOrWhiteSpace(session.ProtectedTokenCache) || string.IsNullOrWhiteSpace(session.MsalAccountId))
            {
                return Fail("session_invalid", "The delegated session is expired, revoked, or not active for this connection.");
            }
            var sessionScopes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var scope in JsonSerializer.Deserialize<string[]>(session.ScopesJson) ?? [])
                {
                    if (!string.IsNullOrWhiteSpace(scope)) sessionScopes.Add(NormalizePermission(scope));
                }
            }
            catch (JsonException)
            {
                return Fail("session_invalid", "The delegated session permission snapshot is invalid. Start a new delegated sign-in.");
            }
            if (graphPermissions.Any(p => !sessionScopes.Contains(NormalizePermission(p))))
            {
                return Fail("session_scope_not_granted", "The delegated session was not issued for a permission required by this tool. Start a new delegated sign-in.");
            }

            var result = await delegatedOAuthClient.AcquireTokenSilentlyAsync(
                connection, session.ProtectedTokenCache, session.MsalAccountId, graphPermissions, cancellationToken);
            if (!result.Success || string.IsNullOrWhiteSpace(result.AccessToken) || result.ExpiresOn <= timeProvider.GetUtcNow())
            {
                var errorCode = string.IsNullOrWhiteSpace(result.ErrorCode) ? "token_acquisition_failed" : result.ErrorCode;
                var safeMessage = string.IsNullOrWhiteSpace(result.SafeMessage)
                    ? "A delegated Microsoft Graph token could not be acquired."
                    : result.SafeMessage;
                return Fail(errorCode, safeMessage);
            }
            var expectedUser = Guid.TryParse(session.UserObjectId, out var sessionUser) ? sessionUser.ToString() : null;
            if (expectedUser is null || !string.Equals(result.ObjectId, expectedUser, StringComparison.OrdinalIgnoreCase))
            {
                return Fail("identity_mismatch", "The delegated token identity no longer matches the session user. Start a new delegated sign-in.");
            }

            if (!string.IsNullOrWhiteSpace(result.ProtectedTokenCache))
            {
                var refreshedAt = timeProvider.GetUtcNow();
                var updated = await db.DelegatedSessions
                    .Where(s => s.Id == sessionId && s.RevokedAt == null && s.ExpiresAt > refreshedAt)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(s => s.ProtectedTokenCache, result.ProtectedTokenCache!)
                        .SetProperty(s => s.LastRefreshedAt, refreshedAt), cancellationToken);
                if (updated != 1)
                {
                    return Fail("session_invalid", "The delegated session was revoked or expired during token acquisition.");
                }
            }

            return new TokenAcquisitionResult(true, new DownstreamCredential
            {
                AccessToken = result.AccessToken,
                ExpiresOn = result.ExpiresOn,
                GrantedScopes = result.GrantedScopes.ToHashSet(StringComparer.OrdinalIgnoreCase),
                GrantedRoles = new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                IsSynthetic = false,
            }, string.Empty, string.Empty);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Fail("token_timeout", "Delegated Microsoft Graph token acquisition timed out.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Delegated token acquisition failed for connection {ConnectionId} ({ErrorType}).", connectionId, ex.GetType().Name);
            return Fail("token_acquisition_failed", "A delegated Microsoft Graph token could not be acquired.");
        }
    }

    private static string NormalizePermission(string permission) =>
        permission.StartsWith(GraphScopePrefix, StringComparison.OrdinalIgnoreCase)
            ? permission[GraphScopePrefix.Length..]
            : permission;

    private IConfidentialClientApplication GetOrBuildApp(ConnectionEntity connection)
    {
        if (_apps.TryGetValue(connection.Id, out var existing)) return existing;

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
                builder = builder.WithClientSecret(credentials.ClientSecret);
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

        var app = builder.Build();
        return _apps.GetOrAdd(connection.Id, app);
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

    private ConnectionCredentialSettings ReadCredentialSettings(string connectionId)
    {
        var section = configuration.GetSection($"Gateway:ConnectionCredentials:{connectionId}");
        var value = new ConnectionCredentialSettings();
        section.Bind(value);
        return value;
    }

    private static List<string> ToGraphScopes(IReadOnlyList<string> permissions) =>
        permissions.Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(p => p.StartsWith(GraphScopePrefix, StringComparison.OrdinalIgnoreCase) ? p : GraphScopePrefix + p)
            .ToList();

    private TokenAcquisitionResult Success(AuthenticationResult result, bool isSynthetic)
    {
        var (claimScopes, claimRoles) = ReadJwtClaims(result.AccessToken);
        var scopes = result.Scopes.ToHashSet(StringComparer.OrdinalIgnoreCase);
        scopes.UnionWith(claimScopes);
        return TokenSuccess(result.AccessToken, result.ExpiresOn, scopes, claimRoles);
    }

    private TokenAcquisitionResult TokenSuccess(string accessToken, DateTimeOffset expiresOn, HashSet<string> scopes, HashSet<string> roles)
    {
        if (string.IsNullOrEmpty(accessToken))
        {
            return Fail("token_acquisition_failed", "Microsoft identity returned no access token.");
        }

        // Guard against an obviously stale token even if a library returns one.
        if (expiresOn <= timeProvider.GetUtcNow())
        {
            return Fail("token_expired", "The acquired access token is already expired.");
        }

        var normalizedScopes = scopes.Select(s => s.StartsWith(GraphScopePrefix, StringComparison.OrdinalIgnoreCase)
            ? s[GraphScopePrefix.Length..]
            : s).ToHashSet(StringComparer.OrdinalIgnoreCase);

        return new TokenAcquisitionResult(true, new DownstreamCredential
        {
            AccessToken = accessToken,
            ExpiresOn = expiresOn,
            GrantedScopes = normalizedScopes,
            GrantedRoles = roles,
            IsSynthetic = false,
        }, string.Empty, string.Empty);
    }

    private static (HashSet<string> Scopes, HashSet<string> Roles) ReadJwtClaims(string accessToken)
    {
        var scopes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var roles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var token = new JsonWebTokenHandler().ReadJsonWebToken(accessToken);
            if (token.TryGetClaim("scp", out var scp) && scp.Value is { Length: > 0 })
            {
                foreach (var scope in scp.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries)) scopes.Add(scope);
            }
            foreach (var role in token.Claims.Where(c => c.Type == "roles").Select(c => c.Value)) roles.Add(role);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            // Effective permission check fails closed at the pipeline when claims cannot be read.
        }
        return (scopes, roles);
    }

    private static TokenAcquisitionResult MapServiceError(MsalServiceException ex)
    {
        var error = ex.ErrorCode ?? string.Empty;
        if (error.Contains("interaction_required", StringComparison.OrdinalIgnoreCase) ||
            error.Contains("consent_required", StringComparison.OrdinalIgnoreCase) ||
            error.Contains("invalid_grant", StringComparison.OrdinalIgnoreCase) ||
            ex.StatusCode == 400)
        {
            return Fail("consent_required", "Microsoft Entra requires additional user or admin consent for this operation.");
        }
        if (ex.StatusCode is 401 or 403)
        {
            return Fail("permission_denied", "Microsoft Entra denied the requested token.");
        }
        return Fail("token_acquisition_failed", "The downstream token could not be acquired.");
    }

    private static TokenAcquisitionResult Fail(string code, string message) => new(false, null, code, message);
}
