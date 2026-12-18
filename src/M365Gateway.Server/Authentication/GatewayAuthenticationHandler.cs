using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using M365Gateway.Core.Auth;
using M365Gateway.Infrastructure.Audit;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Observability;
using M365Gateway.Infrastructure.Security;

namespace M365Gateway.Server.Authentication;

public static class GatewayAuthenticationDefaults
{
    public const string SchemeName = "GatewayBearer";
    public const string AgentPolicy = "AgentOnly";
    public const string AdminPolicy = "AdminOnly";
}

/// <summary>
/// Single bearer-token authentication entry point supporting hashed local agent keys, hashed
/// bootstrap admin keys, and validated Microsoft Entra access tokens. Error responses are
/// deliberately generic; details never include token material, signatures, or upstream errors.
/// </summary>
public sealed class GatewayAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    BootstrapAdminProvider bootstrapAdmin,
    EntraTokenValidator entraValidator,
    GatewayDbContext db,
    IOptions<GatewaySettings> settings,
    IAuditService audit)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!TryReadBearerToken(out var token))
        {
            return AuthenticateResult.NoResult();
        }
        if (token.Length > 16384)
        {
            return await RejectAsync("token_too_long", "bearer", "bearer");
        }

        if (token.StartsWith(AgentKeyService.AdminKeyPrefix, StringComparison.Ordinal))
        {
            if (bootstrapAdmin.Enabled && bootstrapAdmin.Verify(token))
            {
                return Success(new GatewayPrincipal
                {
                    CredentialKind = CredentialKind.AdminBootstrapKey,
                    AdminId = "bootstrap-admin",
                    Roles = new HashSet<string>(StringComparer.Ordinal) { GatewayRoles.Administrator },
                    CredentialId = AgentKeyService.HashKey(token)[..16],
                }, [new Claim(ClaimTypes.Role, GatewayRoles.Administrator), new Claim("admin_id", "bootstrap-admin")]);
            }
            return await RejectAsync("invalid_admin_key", "admin-key", "admin-key");
        }

        if (token.StartsWith(AgentKeyService.AgentKeyPrefix, StringComparison.Ordinal))
        {
            return await AuthenticateAgentKeyAsync(token);
        }

        if (token.StartsWith("m365dlg_", StringComparison.Ordinal))
        {
            return await RejectAsync("delegated_session_not_enabled", "delegated-session", "delegated-session");
        }

        return await AuthenticateEntraTokenAsync(token);
    }

    private async Task<AuthenticateResult> AuthenticateAgentKeyAsync(string token)
    {
        var hash = AgentKeyService.HashKey(token);
        var agent = await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.KeyHash == hash, Context.RequestAborted);
        if (agent is null || !AgentKeyService.VerifyHash(token, agent.KeyHash))
        {
            return await RejectAsync("invalid_agent_key", "agent-key", "agent-key");
        }
        if (agent.Status != AgentStatus.Active)
        {
            return await RejectAsync("agent_inactive", "agent-key", "agent-key");
        }

        var connection = await db.Connections.AsNoTracking().FirstOrDefaultAsync(c => c.Id == agent.ConnectionId, Context.RequestAborted);
        if (connection is null || connection.Status != ConnectionStatus.Active)
        {
            return await RejectAsync("connection_unavailable", "agent-key", "agent-key");
        }
        if (connection.AuthenticationMode is AuthenticationMode.OnBehalfOf or AuthenticationMode.Delegated or AuthenticationMode.WorkIqDelegated)
        {
            // An API key proves the agent, not a signed-in user. Never downgrade OBO/delegated to key auth.
            return await RejectAsync("agent_key_not_allowed_for_mode", "agent-key", "agent-key");
        }

        var principal = new GatewayPrincipal
        {
            CredentialKind = CredentialKind.AgentApiKey,
            AgentId = agent.Id,
            TenantId = connection.TenantId,
            AuthenticationMode = connection.AuthenticationMode,
            Roles = new HashSet<string>(StringComparer.Ordinal) { GatewayRoles.Agent },
            CredentialId = agent.KeyPrefix,
        };
        return Success(principal,
        [
            new Claim(ClaimTypes.NameIdentifier, agent.Id),
            new Claim(ClaimTypes.Role, GatewayRoles.Agent),
            new Claim("agent_id", agent.Id),
        ]);
    }

    private async Task<AuthenticateResult> AuthenticateEntraTokenAsync(string token)
    {
        var entra = settings.Value.Entra;
        var allowedClients = entra.AllowedClientIds.Where(c => !string.IsNullOrWhiteSpace(c)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var activeConnectionTenants = await db.Connections.AsNoTracking()
            .Where(c => c.Provider == "graph" && c.Status == ConnectionStatus.Active)
            .Select(c => c.TenantId)
            .ToArrayAsync(Context.RequestAborted);
        // Explicitly configured tenant GUIDs enable initial Entra-administrator onboarding on a
        // fresh database before the first Graph connection exists. They do not grant agent/user
        // access by themselves: non-admin tokens still require a registered active agent bound to
        // an active Graph connection in the same tenant.
        var allowedTenants = activeConnectionTenants
            .Concat(entra.AllowedTenants)
            .Select(NormalizeGuidOrNull)
            .Where(id => id is not null)
            .Select(id => id!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var validation = await entraValidator.ValidateAsync(token, allowedTenants, allowedClients, requireAdministratorRole: false, Context.RequestAborted);
        if (!validation.Success || validation.Token is null)
        {
            return await RejectAsync(validation.ErrorCode, "entra-token", "entra-jwt");
        }

        var validated = validation.Token;
        var isAdmin = validated.Roles.Contains(settings.Value.Admin.AdministratorRole);
        if (isAdmin)
        {
            var admin = new GatewayPrincipal
            {
                CredentialKind = CredentialKind.EntraAdminToken,
                AdminId = validated.ObjectId,
                TenantId = validated.TenantId,
                UserObjectId = validated.ObjectId,
                UserDisplayName = validated.DisplayName,
                UserPrincipalName = validated.UserPrincipalName,
                ClientAppId = validated.ClientAppId,
                Scopes = validated.Scopes,
                Roles = validated.Roles,
                TokenId = validated.TokenId,
                CredentialId = validated.TokenId,
            };
            return Success(admin,
            [
                new Claim(ClaimTypes.NameIdentifier, validated.ObjectId),
                new Claim(ClaimTypes.Role, settings.Value.Admin.AdministratorRole),
                new Claim("admin_id", validated.ObjectId),
            ]);
        }

        var agent = await (
            from a in db.Agents.AsNoTracking()
            join c in db.Connections.AsNoTracking() on a.ConnectionId equals c.Id
            where a.EntraClientId == validated.ClientAppId &&
                  c.TenantId == validated.TenantId &&
                  c.Provider == "graph" &&
                  c.Status == ConnectionStatus.Active &&
                  c.AuthenticationMode == AuthenticationMode.OnBehalfOf &&
                  a.Status == AgentStatus.Active
            select a).FirstOrDefaultAsync(Context.RequestAborted);
        if (agent is null)
        {
            return await RejectAsync("agent_not_registered_for_token", "entra-token", "entra-jwt");
        }

        var principal = new GatewayPrincipal
        {
            CredentialKind = CredentialKind.EntraUserToken,
            AgentId = agent.Id,
            TenantId = validated.TenantId,
            UserObjectId = validated.ObjectId,
            UserDisplayName = validated.DisplayName,
            UserPrincipalName = validated.UserPrincipalName,
            ClientAppId = validated.ClientAppId,
            AuthenticationMode = AuthenticationMode.OnBehalfOf,
            Scopes = validated.Scopes,
            Roles = new HashSet<string>(StringComparer.Ordinal) { GatewayRoles.Agent },
            TokenId = validated.TokenId,
            CredentialId = validated.TokenId,
            IncomingUserAssertion = validated.RawToken,
        };
        return Success(principal,
        [
            new Claim(ClaimTypes.NameIdentifier, validated.ObjectId),
            new Claim(ClaimTypes.Role, GatewayRoles.Agent),
            new Claim("agent_id", agent.Id),
            new Claim("tenant_id", validated.TenantId),
        ]);
    }

    private AuthenticateResult Success(GatewayPrincipal principal, IEnumerable<Claim> claims)
    {
        Context.Items[GatewayPrincipalContext.ItemKey] = principal;
        var identity = new ClaimsIdentity(claims, Scheme.Name);
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name);
        return AuthenticateResult.Success(ticket);
    }

    private async Task<AuthenticateResult> RejectAsync(string reason, string category, string credentialKind)
    {
        GatewayTelemetry.AuthenticationFailures.Add(1, new KeyValuePair<string, object?>("category", category));
        try
        {
            await audit.AppendAsync(new AuditDraft
            {
                EventType = "auth.failure",
                ActorType = "Unknown",
                ActorId = "unauthenticated",
                Outcome = "rejected",
                ReasonCode = reason,
                ErrorCategory = category,
                Metadata = new Dictionary<string, string>
                {
                    ["credentialKind"] = credentialKind,
                    ["isSynthetic"] = "false",
                    ["dataSource"] = "gateway",
                },
            }, CancellationToken.None);
        }
        catch (Exception ex)
        {
            Logger.LogWarning("Authentication failure audit could not be written ({ErrorType}).", ex.GetType().Name);
        }
        return AuthenticateResult.Fail(reason);
    }

    private bool TryReadBearerToken(out string token)
    {
        token = string.Empty;
        var header = Context.Request.Headers.Authorization.ToString();
        if (string.IsNullOrWhiteSpace(header) || !AuthenticationHeaderValue.TryParse(header, out var parsed) ||
            !string.Equals(parsed.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(parsed.Parameter))
        {
            return false;
        }
        token = parsed.Parameter.Trim();
        return true;
    }

    private static string? NormalizeGuidOrNull(string? value) =>
        Guid.TryParse(value, out var id) ? id.ToString() : null;

    protected override Task HandleChallengeAsync(AuthenticationProperties properties) =>
        WriteErrorAsync(StatusCodes.Status401Unauthorized, "unauthorized", "Authentication is required.");

    protected override Task HandleForbiddenAsync(AuthenticationProperties properties) =>
        WriteErrorAsync(StatusCodes.Status403Forbidden, "forbidden", "The authenticated caller does not have the required role.");

    private Task WriteErrorAsync(int statusCode, string error, string message)
    {
        Response.StatusCode = statusCode;
        Response.ContentType = "application/json; charset=utf-8";
        Response.Headers.CacheControl = "no-store";
        if (statusCode == StatusCodes.Status401Unauthorized)
        {
            Response.Headers.WWWAuthenticate = "Bearer";
        }
        return Response.WriteAsync(JsonSerializer.Serialize(new { error, message }, JsonOptions), Context.RequestAborted);
    }
}
