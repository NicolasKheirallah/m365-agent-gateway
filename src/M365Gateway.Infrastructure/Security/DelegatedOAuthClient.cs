using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Identity.Client;
using Microsoft.IdentityModel.JsonWebTokens;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.Data;

namespace M365Gateway.Infrastructure.Security;

public sealed class DelegatedExchangeResult
{
    public bool Success { get; init; }
    public string ErrorCode { get; init; } = string.Empty;
    public string SafeMessage { get; init; } = string.Empty;
    /// <summary>Data-Protection ciphertext of the MSAL v3 user token cache; never returned to callers.</summary>
    public string? ProtectedTokenCache { get; init; }
    public string? ObjectId { get; init; }
    public string? TenantId { get; init; }
    public string? UserPrincipalName { get; init; }
    public string? DisplayName { get; init; }
    /// <summary>MSAL home account identifier; not a credential by itself.</summary>
    public string? AccountId { get; init; }
    public IReadOnlySet<string> GrantedScopes { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    public override string ToString() =>
        $"DelegatedExchangeResult(success={Success}, error={ErrorCode}, tenant={TenantId}, user={ObjectId})";
}

public sealed class DelegatedSilentTokenResult
{
    public bool Success { get; init; }
    public string ErrorCode { get; init; } = string.Empty;
    public string SafeMessage { get; init; } = string.Empty;
    public string? AccessToken { get; init; }
    public DateTimeOffset ExpiresOn { get; init; }
    public IReadOnlySet<string> GrantedScopes { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    public string? ProtectedTokenCache { get; init; }
    public string? ObjectId { get; init; }

    public override string ToString() =>
        $"DelegatedSilentTokenResult(success={Success}, error={ErrorCode}, expiresOn={ExpiresOn:O})";
}

public interface IDelegatedOAuthClient
{
    string BuildAuthorizationUrl(
        ConnectionEntity connection,
        IReadOnlyList<string> graphPermissions,
        string state,
        string codeChallenge,
        string redirectUri);

    Task<DelegatedExchangeResult> ExchangeAuthorizationCodeAsync(
        ConnectionEntity connection,
        IReadOnlyList<string> graphPermissions,
        string code,
        string codeVerifier,
        string redirectUri,
        CancellationToken cancellationToken);

    Task<DelegatedSilentTokenResult> AcquireTokenSilentlyAsync(
        ConnectionEntity connection,
        string protectedTokenCache,
        string accountId,
        IReadOnlyList<string> graphPermissions,
        CancellationToken cancellationToken);
}

/// <summary>Acquires a Microsoft Graph access token only for an active, bound Mode A session.</summary>
public interface IDelegatedTokenProvider
{
    Task<TokenAcquisitionResult> AcquireAsync(
        string connectionId,
        string sessionId,
        IReadOnlyList<string> graphPermissions,
        CancellationToken cancellationToken);
}

/// <summary>
/// MSAL authorization-code + PKCE and silent refresh for opt-in Mode A delegated sessions.
/// Upstream access/refresh tokens live only in the encrypted per-session MSAL cache; no upstream
/// token is returned to the browser or MCP client, and there is no fallback to another mode.
/// </summary>
public sealed class MsalDelegatedOAuthClient(
    IConfiguration configuration,
    IOptions<GatewaySettings> settings,
    IPayloadProtector protector,
    ILogger<MsalDelegatedOAuthClient> logger) : IDelegatedOAuthClient
{
    public const string GraphScopePrefix = "https://graph.microsoft.com/";
    private const string CachePurpose = "delegated-token-cache-v1";

    public static string BuildAuthorizationUrl(
        string authorityHost,
        ConnectionEntity connection,
        IReadOnlyList<string> graphPermissions,
        string state,
        string codeChallenge,
        string redirectUri)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(authorityHost);
        var scopes = graphPermissions
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(p => p.StartsWith(GraphScopePrefix, StringComparison.OrdinalIgnoreCase) ? p : GraphScopePrefix + p)
            .Concat(["openid", "profile", "offline_access"]);
        var authority = authorityHost.TrimEnd('/');
        return $"{authority}/{Uri.EscapeDataString(connection.TenantId)}/oauth2/v2.0/authorize" +
               $"?client_id={Uri.EscapeDataString(connection.ClientId)}" +
               "&response_type=code&response_mode=form_post" +
               $"&redirect_uri={Uri.EscapeDataString(redirectUri)}" +
               $"&scope={Uri.EscapeDataString(string.Join(' ', scopes))}" +
               $"&state={Uri.EscapeDataString(state)}" +
               $"&code_challenge={Uri.EscapeDataString(codeChallenge)}" +
               "&code_challenge_method=S256&prompt=select_account";
    }

    public string BuildAuthorizationUrl(
        ConnectionEntity connection,
        IReadOnlyList<string> graphPermissions,
        string state,
        string codeChallenge,
        string redirectUri) =>
        BuildAuthorizationUrl(settings.Value.Entra.AuthorityHost, connection, graphPermissions, state, codeChallenge, redirectUri);

    public async Task<DelegatedExchangeResult> ExchangeAuthorizationCodeAsync(
        ConnectionEntity connection,
        IReadOnlyList<string> graphPermissions,
        string code,
        string codeVerifier,
        string redirectUri,
        CancellationToken cancellationToken)
    {
        IConfidentialClientApplication app;
        try
        {
            app = BuildApp(connection, redirectUri);
        }
        catch (MsalClientException)
        {
            return ExchangeFail("credential_not_configured", "No supported server-side Microsoft Entra credential is configured for interactive delegated sign-in.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or System.Security.Cryptography.CryptographicException)
        {
            logger.LogWarning("Delegated OAuth app configuration failed for connection {ConnectionId} ({ErrorType}).", connection.Id, ex.GetType().Name);
            return ExchangeFail("credential_not_configured", "The configured Microsoft Entra client credential could not be loaded.");
        }

        try
        {
            byte[]? cacheBytes = null;
            ConfigureCache(app, () => cacheBytes, value => cacheBytes = value);
            var result = await app.AcquireTokenByAuthorizationCode(ToGraphScopes(graphPermissions), code)
                .WithPkceCodeVerifier(codeVerifier)
                .ExecuteAsync(cancellationToken);
            var claims = ReadAccessTokenIdentity(result.AccessToken);
            if (claims is null)
            {
                return ExchangeFail("identity_claims_missing", "Microsoft Entra returned a token without the required user or tenant identity claims.");
            }
            var expectedTenant = NormalizeGuid(connection.TenantId);
            var accountObjectId = NormalizeGuid(result.Account?.HomeAccountId?.ObjectId);
            var resultTenant = NormalizeGuid(result.TenantId);
            if (expectedTenant is null || !string.Equals(claims.TenantId, expectedTenant, StringComparison.Ordinal) ||
                accountObjectId is null || !string.Equals(claims.ObjectId, accountObjectId, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrEmpty(result.TenantId) && !string.Equals(claims.TenantId, resultTenant, StringComparison.Ordinal)))
            {
                return ExchangeFail("identity_tenant_mismatch", "The signed-in Microsoft Entra tenant does not match the connection tenant.");
            }

            var accountId = result.Account?.HomeAccountId?.Identifier;
            if (string.IsNullOrWhiteSpace(accountId) || cacheBytes is not { Length: > 0 })
            {
                return ExchangeFail("token_cache_missing", "Microsoft Entra did not return a cacheable delegated account.");
            }
            var protectedCache = protector.Protect(Convert.ToBase64String(cacheBytes), CachePurpose);
            return new DelegatedExchangeResult
            {
                Success = true,
                ProtectedTokenCache = protectedCache,
                AccountId = accountId,
                ObjectId = claims.ObjectId,
                TenantId = claims.TenantId,
                UserPrincipalName = claims.UserPrincipalName,
                DisplayName = claims.DisplayName,
                GrantedScopes = NormalizeScopes(result.Scopes, claims.Scopes),
            };
        }
        catch (MsalUiRequiredException)
        {
            logger.LogWarning("Delegated authorization code requires interaction for connection {ConnectionId}.", connection.Id);
            return ExchangeFail("consent_required", "Microsoft Entra requires additional consent or interaction. Start a new delegated sign-in.");
        }
        catch (MsalServiceException ex)
        {
            logger.LogWarning("Delegated authorization code exchange failed for connection {ConnectionId} ({ErrorType}).", connection.Id, ex.GetType().Name);
            var mapped = MapServiceError(ex, interactive: true);
            return ExchangeFail(mapped.Code, mapped.Message);
        }
        catch (MsalClientException ex)
        {
            logger.LogWarning("Delegated authorization code client error for connection {ConnectionId} ({ErrorType}).", connection.Id, ex.GetType().Name);
            return ExchangeFail("token_configuration_error", "The Microsoft identity client configuration is invalid for delegated sign-in.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return ExchangeFail("token_timeout", "Microsoft Entra sign-in timed out. Start a new delegated sign-in.");
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return ExchangeFail("token_storage_failed", "The delegated session token store could not be encrypted or serialized.");
        }
    }

    public async Task<DelegatedSilentTokenResult> AcquireTokenSilentlyAsync(
        ConnectionEntity connection,
        string protectedTokenCache,
        string accountId,
        IReadOnlyList<string> graphPermissions,
        CancellationToken cancellationToken)
    {
        IConfidentialClientApplication app;
        byte[]? cacheBytes;
        try
        {
            app = BuildApp(connection, settings.Value.DelegatedOAuth.RedirectUri);
            cacheBytes = Convert.FromBase64String(protector.Unprotect(protectedTokenCache, CachePurpose));
        }
        catch (Exception ex) when (ex is MsalClientException or FormatException or CryptographicException or InvalidOperationException)
        {
            logger.LogWarning("Delegated token cache could not be restored for connection {ConnectionId} ({ErrorType}).", connection.Id, ex.GetType().Name);
            return SilentFail("session_invalid", "The delegated session token store could not be restored. Start a new delegated sign-in.");
        }

        try
        {
            ConfigureCache(app, () => cacheBytes, value => cacheBytes = value);
            var account = string.IsNullOrWhiteSpace(accountId) ? null : await app.GetAccountAsync(accountId);
            if (account is null)
            {
                return SilentFail("session_expired", "The delegated session no longer has a Microsoft account cache. Start a new delegated sign-in.");
            }
            var result = await app.AcquireTokenSilent(ToGraphScopes(graphPermissions), account).ExecuteAsync(cancellationToken);
            var claims = ReadAccessTokenIdentity(result.AccessToken);
            if (claims is null)
            {
                return SilentFail("identity_claims_missing", "Microsoft Entra returned a token without identity claims.");
            }
            var expectedTenant = NormalizeGuid(connection.TenantId);
            var accountObjectId = NormalizeGuid(result.Account?.HomeAccountId?.ObjectId);
            var resultTenant = NormalizeGuid(result.TenantId);
            if (expectedTenant is null || !string.Equals(claims.TenantId, expectedTenant, StringComparison.Ordinal) ||
                !string.Equals(claims.ObjectId, accountObjectId, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrEmpty(result.TenantId) && !string.Equals(claims.TenantId, resultTenant, StringComparison.Ordinal)) ||
                string.IsNullOrWhiteSpace(result.AccessToken))
            {
                return SilentFail("identity_tenant_mismatch", "The delegated token tenant does not match the connection tenant.");
            }
            if (cacheBytes is not { Length: > 0 })
            {
                return SilentFail("session_invalid", "The delegated session token cache is unavailable. Start a new delegated sign-in.");
            }
            var protectedCache = protector.Protect(Convert.ToBase64String(cacheBytes), CachePurpose);
            return new DelegatedSilentTokenResult
            {
                Success = true,
                AccessToken = result.AccessToken,
                ExpiresOn = result.ExpiresOn,
                GrantedScopes = NormalizeScopes(result.Scopes, claims.Scopes),
                ProtectedTokenCache = protectedCache,
                ObjectId = claims.ObjectId,
            };
        }
        catch (MsalUiRequiredException)
        {
            return SilentFail("consent_required", "Microsoft Entra requires sign-in or additional consent. Start a new delegated sign-in.");
        }
        catch (MsalServiceException ex)
        {
            logger.LogWarning("Delegated silent token acquisition failed for connection {ConnectionId} ({ErrorType}).", connection.Id, ex.GetType().Name);
            var mapped = MapServiceError(ex, interactive: false);
            return SilentFail(mapped.Code, mapped.Message);
        }
        catch (MsalClientException ex)
        {
            logger.LogWarning("Delegated silent token client error for connection {ConnectionId} ({ErrorType}).", connection.Id, ex.GetType().Name);
            return SilentFail("token_configuration_error", "The Microsoft identity client configuration is invalid for delegated token refresh.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return SilentFail("token_timeout", "Downstream delegated token acquisition timed out.");
        }
    }

    private IConfidentialClientApplication BuildApp(ConnectionEntity connection, string redirectUri)
    {
        var credentials = ReadCredentialSettings(connection.Id);
        if (!credentials.IsConfigured())
        {
            throw new MsalClientException("credential_not_configured", "No client credential is configured for this connection.");
        }
        if (credentials.Kind == ConnectionCredentialKind.ManagedIdentity)
        {
            throw new MsalClientException("credential_kind_not_supported_for_delegated", "Managed identity cannot perform interactive user sign-in.");
        }

        var authority = settings.Value.Entra.AuthorityHost.TrimEnd('/');
        var builder = ConfidentialClientApplicationBuilder
            .Create(connection.ClientId)
            .WithAuthority(new Uri($"{authority}/{connection.TenantId}"), validateAuthority: true)
            .WithTenantId(connection.TenantId)
            .WithRedirectUri(redirectUri);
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
            default:
                throw new MsalClientException("credential_kind_not_supported", "The configured credential kind is not supported.");
        }
        return builder.Build();
    }

    private ConnectionCredentialSettings ReadCredentialSettings(string connectionId)
    {
        var section = configuration.GetSection($"Gateway:ConnectionCredentials:{connectionId}");
        var value = new ConnectionCredentialSettings();
        section.Bind(value);
        return value;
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

    private static List<string> ToGraphScopes(IReadOnlyList<string> permissions) =>
        permissions.Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(p => p.StartsWith(GraphScopePrefix, StringComparison.OrdinalIgnoreCase) ? p : GraphScopePrefix + p)
            .ToList();

    private sealed record AccessTokenIdentity(
        string ObjectId,
        string TenantId,
        string? UserPrincipalName,
        string? DisplayName,
        HashSet<string> Scopes);

    private static AccessTokenIdentity? ReadAccessTokenIdentity(string? accessToken)
    {
        if (string.IsNullOrWhiteSpace(accessToken)) return null;
        try
        {
            var token = new JsonWebTokenHandler().ReadJsonWebToken(accessToken);
            var oid = NormalizeGuid(token.Claims.FirstOrDefault(c => c.Type == "oid")?.Value);
            var tid = NormalizeGuid(token.Claims.FirstOrDefault(c => c.Type == "tid")?.Value);
            if (oid is null || tid is null) return null;
            var scopes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (token.TryGetClaim("scp", out var scp) && scp.Value is { Length: > 0 })
            {
                foreach (var scope in scp.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries)) scopes.Add(NormalizeScope(scope));
            }
            var upn = token.Claims.FirstOrDefault(c => c.Type is "upn" or "preferred_username")?.Value;
            var name = token.Claims.FirstOrDefault(c => c.Type == "name")?.Value;
            return new AccessTokenIdentity(oid, tid, upn, name, scopes);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    private static HashSet<string> NormalizeScopes(IEnumerable<string> resultScopes, IEnumerable<string> claimScopes)
    {
        var set = claimScopes.Select(NormalizeScope).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var scope in resultScopes) set.Add(NormalizeScope(scope));
        // OIDC scopes are protocol plumbing, not Microsoft Graph delegated permissions.
        set.Remove("openid");
        set.Remove("profile");
        set.Remove("offline_access");
        return set;
    }

    private static string NormalizeScope(string scope) =>
        scope.StartsWith(GraphScopePrefix, StringComparison.OrdinalIgnoreCase) ? scope[GraphScopePrefix.Length..] : scope;

    private static void ConfigureCache(
        IConfidentialClientApplication app,
        Func<byte[]?> readCache,
        Action<byte[]>? writeCache)
    {
        app.UserTokenCache.SetBeforeAccess(args =>
        {
            var existing = readCache();
            if (existing is { Length: > 0 })
            {
                args.TokenCache.DeserializeMsalV3(existing, shouldClearExistingCache: false);
            }
        });
        app.UserTokenCache.SetAfterAccess(args =>
        {
            if (args.HasStateChanged)
            {
                writeCache?.Invoke(args.TokenCache.SerializeMsalV3());
            }
        });
    }

    private static string? NormalizeGuid(string? value) =>
        Guid.TryParse(value, out var id) ? id.ToString() : null;

    private static (string Code, string Message) MapServiceError(MsalServiceException ex, bool interactive)
    {
        var error = ex.ErrorCode ?? string.Empty;
        var status = ex.StatusCode;
        if (error.Contains("access_denied", StringComparison.OrdinalIgnoreCase) || status == 403)
        {
            return ("consent_denied", "Microsoft Entra sign-in or consent was denied.");
        }
        if (error.Contains("invalid_grant", StringComparison.OrdinalIgnoreCase))
        {
            return interactive
                ? ("authorization_code_invalid", "The Microsoft Entra authorization code is expired, already used, or invalid. Start a new delegated sign-in.")
                : ("session_expired", "The delegated session can no longer be refreshed. Start a new delegated sign-in.");
        }
        if (error.Contains("interaction_required", StringComparison.OrdinalIgnoreCase) ||
            error.Contains("consent_required", StringComparison.OrdinalIgnoreCase))
        {
            return ("consent_required", "Microsoft Entra requires interactive sign-in or additional consent. Start a new delegated sign-in.");
        }
        return interactive
            ? ("authorization_exchange_failed", "Microsoft Entra did not accept the delegated authorization code exchange.")
            : ("token_acquisition_failed", "A delegated Microsoft Graph token could not be acquired.");
    }

    private static DelegatedExchangeResult ExchangeFail(string code, string message) =>
        new() { Success = false, ErrorCode = code, SafeMessage = message };

    private static DelegatedSilentTokenResult SilentFail(string code, string message) =>
        new() { Success = false, ErrorCode = code, SafeMessage = message };
}
