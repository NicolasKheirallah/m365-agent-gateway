using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using M365Gateway.Infrastructure.Configuration;

namespace M365Gateway.Infrastructure.Security;

public sealed class ValidatedEntraToken
{
    public required string ObjectId { get; init; }
    public required string TenantId { get; init; }
    public string? UserPrincipalName { get; init; }
    public string? DisplayName { get; init; }
    public required string ClientAppId { get; init; }
    public required IReadOnlySet<string> Scopes { get; init; }
    public required IReadOnlySet<string> Roles { get; init; }

    /// <summary>
    /// Group object IDs (lower-case GUIDs) from the signed groups claim (AGW-POL-008). Null when the claim is missing or
    /// Entra signalled group overage, so membership is unknown and group rules fail closed.
    /// </summary>
    public IReadOnlyCollection<string>? Groups { get; init; }

    public required string TokenId { get; init; }
    public required DateTimeOffset ExpiresOn { get; init; }
    /// <summary>True when the token identifies a B2B guest user (acct=1 or #EXT# UPN) (AGW-AUTH-019).</summary>
    public bool IsGuest { get; init; }

    /// <summary>Validated incoming assertion, retained only for a server-side OBO exchange.</summary>
    public required string RawToken { get; init; }

    public override string ToString() =>
        $"ValidatedEntraToken(tenant={TenantId}, client={ClientAppId}, tokenId={TokenId})";
}

public sealed record EntraValidationResult(bool Success, ValidatedEntraToken? Token, string ErrorCode, string SafeMessage);

public interface IEntraConfigurationSource
{
    Task<OpenIdConnectConfiguration> GetConfigurationAsync(string tenantId, CancellationToken cancellationToken);
    /// <summary>Requests a fresh metadata/key download after an unknown signing key is seen.</summary>
    void RequestRefresh(string tenantId) { }
}

/// <summary>Fetches tenant-specific OpenID Connect metadata with automatic key refresh.</summary>
public sealed class EntraConfigurationSource(IOptions<GatewaySettings> settings, TimeProvider? timeProvider = null) : IEntraConfigurationSource
{
    private readonly ConcurrentDictionary<string, ConfigurationManager<OpenIdConnectConfiguration>> _managers = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _forcedRefreshes = new(StringComparer.Ordinal);
    private static readonly TimeSpan ForcedRefreshCooldown = TimeSpan.FromSeconds(30);
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    public Task<OpenIdConnectConfiguration> GetConfigurationAsync(string tenantId, CancellationToken cancellationToken)
    {
        var authority = settings.Value.Entra.AuthorityHost.TrimEnd('/');
        var manager = _managers.GetOrAdd(tenantId, id =>
            new ConfigurationManager<OpenIdConnectConfiguration>(
                $"{authority}/{id}/v2.0/.well-known/openid-configuration",
                new OpenIdConnectConfigurationRetriever(),
                new HttpDocumentRetriever { RequireHttps = authority.StartsWith("https://", StringComparison.OrdinalIgnoreCase) })
            {
                RefreshInterval = TimeSpan.FromMinutes(5),
            });
        return manager.GetConfigurationAsync(cancellationToken);
    }

    public void RequestRefresh(string tenantId)
    {
        // ConfigurationManager's RequestRefresh is throttled by RefreshInterval. Replace the
        // manager to force a fresh metadata/JWKS fetch immediately, with a per-tenant cooldown so
        // attacker-supplied unknown key IDs cannot drive unbounded outbound metadata requests.
        var now = _timeProvider.GetUtcNow();
        var previous = _forcedRefreshes.GetOrAdd(tenantId, DateTimeOffset.MinValue);
        if (now - previous < ForcedRefreshCooldown) return;
        if (!_forcedRefreshes.TryUpdate(tenantId, now, previous)) return;
        _managers.TryRemove(tenantId, out _);
    }
}

/// <summary>
/// Validates Entra access tokens: signature, issuer, audience, lifetime, tenant, authorized
/// client, and required scope/role. It never trusts client-supplied identity headers.
/// </summary>
public sealed class EntraTokenValidator(
    IEntraConfigurationSource configurationSource,
    IOptions<GatewaySettings> settings,
    TimeProvider timeProvider,
    ILogger<EntraTokenValidator> logger)
{
    private readonly JsonWebTokenHandler _handler = new() { MapInboundClaims = false };

    public async Task<EntraValidationResult> ValidateAsync(
        string rawToken,
        IReadOnlyCollection<string> allowedTenantIds,
        IReadOnlyCollection<string> allowedClientIds,
        bool requireAdministratorRole,
        CancellationToken cancellationToken)
    {
        var entra = settings.Value.Entra;
        if (string.IsNullOrWhiteSpace(rawToken) || rawToken.Length > 16384 || !_handler.CanReadToken(rawToken))
        {
            return Fail("invalid_token", "The bearer token is invalid.");
        }
        if (string.IsNullOrWhiteSpace(entra.GatewayAudience) || allowedTenantIds.Count == 0 || allowedClientIds.Count == 0)
        {
            return Fail("token_validation_not_configured", "Microsoft Entra token validation is not configured.");
        }

        JsonWebToken unvalidated;
        try
        {
            unvalidated = _handler.ReadJsonWebToken(rawToken);
        }
        catch (Exception ex) when (ex is ArgumentException or SecurityTokenException)
        {
            return Fail("invalid_token", "The bearer token is invalid.");
        }
        if (string.Equals(ReadString(unvalidated, "ver"), "1.0", StringComparison.Ordinal))
        {
            return Fail(
                "token_version_unsupported",
                "Microsoft Entra v1.0 access tokens are not accepted. Request a v2.0 token for the gateway API audience.");
        }

        var tid = ReadString(unvalidated, "tid");
        if (string.IsNullOrWhiteSpace(tid) || !Guid.TryParse(tid, out var tenantGuid) ||
            !allowedTenantIds.Contains(tid, StringComparer.OrdinalIgnoreCase))
        {
            return Fail("tenant_not_allowed", "The token tenant is not registered with this gateway.");
        }

        tid = tenantGuid.ToString();
        OpenIdConnectConfiguration configuration;
        try
        {
            configuration = await configurationSource.GetConfigurationAsync(tid, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("Unable to load OpenID Connect metadata for tenant {TenantId}: {ErrorType}", tid, ex.GetType().Name);
            return Fail("configuration_unavailable", "Signing metadata is unavailable for this tenant.");
        }

        var authority = entra.AuthorityHost.TrimEnd('/');
        var expectedIssuer = $"{authority}/{tid}/v2.0";
        var validAudiences = new List<string> { entra.GatewayAudience.Trim() };
        foreach (var alias in entra.GatewayAudienceAliases)
        {
            var trimmed = alias?.Trim();
            if (!string.IsNullOrEmpty(trimmed) && !validAudiences.Contains(trimmed, StringComparer.Ordinal))
                validAudiences.Add(trimmed);
        }
        var validationParameters = new TokenValidationParameters
        {
            ValidateIssuerSigningKey = true,
            IssuerSigningKeys = configuration.SigningKeys,
            RequireSignedTokens = true,
            ValidAlgorithms = ["RS256"],
            ValidateIssuer = true,
            ValidIssuer = expectedIssuer,
            ValidateAudience = true,
            ValidAudiences = validAudiences,
            ValidateLifetime = true,
            RequireExpirationTime = true,
            LifetimeValidator = (notBefore, expires, _, parameters) =>
            {
                var now = timeProvider.GetUtcNow().UtcDateTime;
                var skew = parameters.ClockSkew;
                return expires.HasValue && expires.Value > now.Subtract(skew) && (!notBefore.HasValue || notBefore.Value <= now.Add(skew));
            },
            ClockSkew = TimeSpan.FromSeconds(Math.Clamp(entra.ClockSkewSeconds, 0, 300)),
        };

        TokenValidationResult result;
        try
        {
            result = await _handler.ValidateTokenAsync(rawToken, validationParameters);
        }
        catch (Exception ex) when (ex is SecurityTokenException or ArgumentException or InvalidOperationException)
        {
            return Fail("invalid_token", "The bearer token is invalid.");
        }
        if (!result.IsValid && result.Exception is SecurityTokenSignatureKeyNotFoundException)
        {
            // Key rollover: refresh metadata once when the signed token names a key the cached
            // configuration does not contain. Do not refresh for a present-but-invalid signature.
            configurationSource.RequestRefresh(tid);
            try
            {
                configuration = await configurationSource.GetConfigurationAsync(tid, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning("Unable to refresh OpenID Connect metadata for tenant {TenantId}: {ErrorType}", tid, ex.GetType().Name);
                return Fail("configuration_unavailable", "Signing metadata is unavailable for this tenant.");
            }
            validationParameters.IssuerSigningKeys = configuration.SigningKeys;
            try
            {
                result = await _handler.ValidateTokenAsync(rawToken, validationParameters);
            }
            catch (Exception ex) when (ex is SecurityTokenException or ArgumentException or InvalidOperationException)
            {
                return Fail("invalid_token", "The bearer token is invalid.");
            }
        }

        if (!result.IsValid)
        {
            logger.LogWarning("Entra token validation failed for tenant {TenantId}: {ErrorType}", tid, result.Exception?.GetType().Name ?? "unknown");
            return Fail("invalid_token", "The bearer token is invalid.");
        }

        var claims = result.Claims;
        var tokenTenant = ReadClaim(claims, "tid");
        if (!string.Equals(tokenTenant, tid, StringComparison.OrdinalIgnoreCase))
        {
            return Fail("invalid_token", "The bearer token is invalid.");
        }

        var objectId = ReadClaim(claims, "oid") ?? ReadClaim(claims, "sub");
        if (string.IsNullOrWhiteSpace(objectId))
        {
            return Fail("invalid_token", "The bearer token does not identify a subject.");
        }

        var clientId = ReadClaim(claims, "azp") ?? ReadClaim(claims, "appid");
        if (string.IsNullOrWhiteSpace(clientId) || !allowedClientIds.Contains(clientId, StringComparer.OrdinalIgnoreCase))
        {
            return Fail("client_not_allowed", "The calling client application is not authorized for this gateway.");
        }
        // Entra client IDs are GUIDs; normalize casing so DB binding comparisons are stable.
        if (Guid.TryParse(clientId, out var clientGuid)) clientId = clientGuid.ToString();

        var scopes = ReadClaim(claims, "scp") is { Length: > 0 } scp
            ? scp.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);
        var roles = claims.TryGetValue("roles", out var rolesValue) && rolesValue is not null
            ? FlattenClaims(rolesValue).ToHashSet(StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);

        if (!scopes.Contains(entra.ApiScope))
        {
            return Fail("scope_not_granted", "The access token does not contain the required gateway scope.");
        }

        if (requireAdministratorRole && !roles.Contains(settings.Value.Admin.AdministratorRole))
        {
            return Fail("administrator_role_required", "The access token does not carry the gateway administrator role.");
        }

        var expires = ReadLong(claims, "exp");
        var expiresOn = expires.HasValue
            ? DateTimeOffset.FromUnixTimeSeconds(expires.Value)
            : timeProvider.GetUtcNow();
        var tokenId = ReadClaim(claims, "jti") ?? Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(rawToken)))[..24];
        var upn = ReadClaim(claims, "preferred_username") ?? ReadClaim(claims, "upn");
        var acct = ReadClaim(claims, "acct");
        var isGuest = string.Equals(acct, "1", StringComparison.Ordinal) ||
                      (!string.IsNullOrWhiteSpace(upn) && upn.Contains("#EXT#", StringComparison.OrdinalIgnoreCase));

        if (isGuest && !entra.AllowGuestUsers)
        {
            return Fail("guest_user_not_allowed", "External B2B guest users are not allowed by gateway configuration.");
        }

        return new EntraValidationResult(true, new ValidatedEntraToken
        {
            ObjectId = objectId,
            IsGuest = isGuest,
            TenantId = tid,
            UserPrincipalName = ReadClaim(claims, "upn") ?? ReadClaim(claims, "preferred_username"),
            DisplayName = ReadClaim(claims, "name"),
            ClientAppId = clientId,
            Scopes = scopes,
            Roles = roles,
            Groups = ReadGroups(claims),
            TokenId = tokenId,
            ExpiresOn = expiresOn,
            RawToken = rawToken,
        }, string.Empty, string.Empty);
    }

    /// <summary>
    /// Group membership comes only from the signed token (AGW-POL-008); no Graph call is made. Entra omits the groups
    /// claim when a user has more groups than fit in a token and signals overage instead, so overage and a missing
    /// claim both leave membership unknown. Values that are not GUIDs are dropped, because policy only names GUIDs.
    /// </summary>
    private static IReadOnlyCollection<string>? ReadGroups(IDictionary<string, object> claims)
    {
        if (claims.ContainsKey("hasgroups") || NamesGroupsClaim(claims)) return null;
        if (!claims.TryGetValue("groups", out var value) || value is null) return null;

        return FlattenClaims(value)
            .Select(v => Guid.TryParseExact(v, "D", out var id) ? id.ToString("D") : null)
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>True when Entra has moved the groups claim to a Graph endpoint (group overage).</summary>
    private static bool NamesGroupsClaim(IDictionary<string, object> claims)
    {
        if (!claims.TryGetValue("_claim_names", out var names) || names is null) return false;
        return names switch
        {
            JsonElement { ValueKind: JsonValueKind.Object } element => element.TryGetProperty("groups", out _),
            IDictionary<string, object> dictionary => dictionary.ContainsKey("groups"),
            IDictionary<string, string> strings => strings.ContainsKey("groups"),
            _ => false,
        };
    }

    private static EntraValidationResult Fail(string code, string message) => new(false, null, code, message);

    private static string? ReadClaim(IDictionary<string, object> claims, string type)
    {
        if (!claims.TryGetValue(type, out var value) || value is null) return null;
        var values = FlattenClaims(value).ToArray();
        return values.Length == 0 ? null : values[0];
    }

    private static long? ReadLong(IDictionary<string, object> claims, string type)
    {
        var raw = ReadClaim(claims, type);
        return long.TryParse(raw, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
    }

    private static IEnumerable<string> FlattenClaims(object value) => value switch
    {
        string s => [s],
        IEnumerable<string> many => many,
        IEnumerable<object> many => many.SelectMany(FlattenClaims),
        JsonElement { ValueKind: JsonValueKind.Array } array => array.EnumerateArray().Select(e => e.GetString()).OfType<string>(),
        JsonElement { ValueKind: JsonValueKind.String } element => [element.GetString()!],
        _ => [],
    };

    private static string? ReadString(JsonWebToken token, string type) =>
        token.TryGetClaim(type, out var claim) ? claim.Value : null;
}

public static class TokenClaims
{
    public static (HashSet<string> Scopes, HashSet<string> Roles) FromMsalClaims(string? claimsJson)
    {
        var scopes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var roles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(claimsJson)) return (scopes, roles);
        try
        {
            using var document = JsonDocument.Parse(claimsJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return (scopes, roles);
            if (document.RootElement.TryGetProperty("scp", out var scp) && scp.ValueKind == JsonValueKind.String)
            {
                foreach (var scope in (scp.GetString() ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries)) scopes.Add(scope);
            }
            if (document.RootElement.TryGetProperty("roles", out var rolesElement) && rolesElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var role in rolesElement.EnumerateArray())
                {
                    if (role.ValueKind == JsonValueKind.String && role.GetString() is { Length: > 0 } value) roles.Add(value);
                }
            }
        }
        catch (JsonException)
        {
            // Fail closed at the caller: missing effective scopes/roles cause a permission denial.
        }
        return (scopes, roles);
    }
}
