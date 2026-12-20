using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Policy;
using M365Gateway.Infrastructure.Audit;
using M365Gateway.Infrastructure.Policy;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Observability;
using M365Gateway.Infrastructure.Security;
using M365Gateway.Infrastructure.Tools;

namespace M365Gateway.Server.Authentication;

public static class GatewayAuthenticationDefaults
{
    public const string SchemeName = "GatewayBearer";
    public const string AgentPolicy = "AgentOnly";
    public const string AdminPolicy = "AdminOnly";
    public const string SessionReadPolicy = "AdminSessionRead";
    public const string AuditReadPolicy = "AuditReadOnly";
    public const string ApproverPolicy = "ApproverOnly";
    public const string ApprovalMetadataReadPolicy = "ApprovalMetadataRead";
    public const string OperatorPolicy = "OperatorOnly";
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
    RegistryCache registryCache,
    IOptions<GatewaySettings> settings,
    TimeProvider timeProvider,
    AuthenticationFailureAuditLimiter authFailureAuditLimiter,
    ClientIpResolver clientIpResolver,
    IAuditService audit,
    IHostEnvironment hostEnvironment,
    PolicyDocumentCache policyDocuments)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan LastUsedWriteInterval = TimeSpan.FromMinutes(5);
    private const string InsufficientScopeItemKey = "gateway.insufficient_scope";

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
            return await AuthenticateDelegatedSessionAsync(token);
        }

        // Routed on the JOSE typ header alone (AGW-AUTH-006). Entra access tokens never carry the gateway's typ, so they
        // keep the existing path below unchanged.
        if (AgentAssertionVerifier.IsAgentAssertion(token))
        {
            return await AuthenticateAgentAssertionAsync(token);
        }

        return await AuthenticateEntraTokenAsync(token);
    }

    /// <summary>
    /// Authenticates an agent with a private_key_jwt assertion (AGW-AUTH-006). The signature, audience, issuer, subject,
    /// lifetime and key are checked before the jti is recorded, so an unsigned or forged token never reaches the replay
    /// store. Every refusal returns the same generic 401 and writes an auth.failure audit with a reason code.
    /// </summary>
    private async Task<AuthenticateResult> AuthenticateAgentAssertionAsync(string token)
    {
        const string category = "agent-assertion";
        var assertionSettings = settings.Value.AgentAssertions;
        if (string.IsNullOrWhiteSpace(assertionSettings.Audience))
        {
            // Fail closed until an operator names the audience the gateway accepts.
            return await RejectAsync("assertion_audience_not_configured", category, category);
        }
        if (!AgentAssertionVerifier.TryReadRouting(token, out var routing) || routing.Issuer is null)
        {
            return await RejectAsync("assertion_malformed", category, category);
        }

        var registry = await registryCache.GetAsync(db, Context.RequestAborted);
        var agent = registry.AgentById(routing.Issuer);
        if (agent is null || agent.AuthMethod != AgentAuthMethods.PrivateKeyJwt)
        {
            // Unknown agents and agents that have not opted in get the same reason, so the audit reveals no registry detail.
            return await RejectAsync("invalid_agent_assertion", category, category);
        }
        if (agent.Status != AgentStatus.Active)
        {
            return await RejectAsync("agent_inactive", category, category);
        }

        var now = timeProvider.GetUtcNow();
        var options = new AgentAssertionOptions(
            assertionSettings.Audience,
            TimeSpan.FromSeconds(Math.Clamp(assertionSettings.MaxLifetimeSeconds, 1, 300)),
            TimeSpan.FromSeconds(Math.Clamp(assertionSettings.ClockSkewSeconds, 0, 60)));
        var verification = await AgentAssertionVerifier.VerifyAsync(token, agent.Id, ParseAssertionKeys(agent.AssertionKeysJson), options, now);
        if (!verification.Success || verification.JwtId is null)
        {
            return await RejectAsync(verification.ReasonCode ?? "invalid_agent_assertion", category, category);
        }

        // Spent as soon as the signature and claims verify, before any later refusal. A verified assertion that a
        // source or connection check then refuses is therefore not reusable from another source within its lifetime.
        // A failure to record refuses the request (fail closed).
        bool fresh;
        try
        {
            fresh = await AgentAssertionReplayStore.TryRecordAsync(db, agent.Id, verification.JwtId, verification.ExpiresAt, now, options.ClockSkew, Context.RequestAborted);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogWarning("Agent assertion replay check could not complete ({ErrorType}).", ex.GetType().Name);
            return await RejectAsync("assertion_replay_check_failed", category, category);
        }
        if (!fresh)
        {
            return await RejectAsync("assertion_replayed", category, category);
        }

        var allowedSources = settings.Value.AgentKeys.AllowedSourceCidrs.Where(entry => !string.IsNullOrWhiteSpace(entry)).ToArray();
        if (allowedSources.Length > 0)
        {
            var source = clientIpResolver.Resolve(Context);
            if (!allowedSources.Any(entry => ClientIpResolver.MatchesCidr(source, entry)))
            {
                return await RejectAsync("agent_source_not_allowed", category, category);
            }
        }

        var connection = registry.ConnectionById(agent.ConnectionId);
        if (connection is null || connection.Status != ConnectionStatus.Active)
        {
            return await RejectAsync("connection_unavailable", category, category);
        }
        if (connection.AuthenticationMode is AuthenticationMode.OnBehalfOf or AuthenticationMode.Delegated or AuthenticationMode.WorkIqDelegated)
        {
            return await RejectAsync("agent_assertion_not_allowed_for_mode", category, category);
        }

        var principal = new GatewayPrincipal
        {
            CredentialKind = CredentialKind.AgentAssertion,
            AgentId = agent.Id,
            TenantId = connection.TenantId,
            AuthenticationMode = connection.AuthenticationMode,
            Roles = new HashSet<string>(StringComparer.Ordinal) { GatewayRoles.Agent },
            // The key id identifies the credential without carrying any key or token material.
            CredentialId = verification.KeyId,
        };
        await TouchAgentLastUsedAsync(agent);
        return Success(principal,
        [
            new Claim(ClaimTypes.NameIdentifier, agent.Id),
            new Claim(ClaimTypes.Role, GatewayRoles.Agent),
            new Claim("agent_id", agent.Id),
        ]);
    }

    private static IReadOnlyList<AgentAssertionKey> ParseAssertionKeys(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            return JsonSerializer.Deserialize<AgentAssertionKey[]>(json, JsonOptions) ?? [];
        }
        catch (JsonException)
        {
            // Stored keys that no longer parse refuse every assertion for the agent. They never fall back to another key.
            return [];
        }
    }

    private async Task<AuthenticateResult> AuthenticateDelegatedSessionAsync(string token)
    {
        if (!PreviewFeatures.IsEnabled(settings.Value, PreviewFeature.DelegatedOAuth))
        {
            return await RejectAsync("delegated_session_not_enabled", "delegated-session", "delegated-session");
        }
        if (!DelegatedSessionTokens.IsPlausible(token))
        {
            return await RejectAsync("invalid_delegated_session", "delegated-session", "delegated-session");
        }

        var hash = DelegatedSessionTokens.HashToken(token);
        var session = await db.DelegatedSessions.AsNoTracking().FirstOrDefaultAsync(s => s.TokenHash == hash, Context.RequestAborted);
        if (session is null || !AgentKeyService.VerifyHash(token, session.TokenHash))
        {
            return await RejectAsync("invalid_delegated_session", "delegated-session", "delegated-session");
        }
        if (session.RevokedAt is not null)
        {
            return await RejectAsync("delegated_session_revoked", "delegated-session", "delegated-session");
        }
        if (session.ExpiresAt <= timeProvider.GetUtcNow())
        {
            return await RejectAsync("delegated_session_expired", "delegated-session", "delegated-session");
        }
        var allowedDelegatedUsers = settings.Value.DelegatedOAuth.AllowedUserObjectIds
            .Select(NormalizeGuidOrNull)
            .Where(id => id is not null)
            .Select(id => id!)
            .ToArray();
        var sessionUser = NormalizeGuidOrNull(session.UserObjectId);
        if (allowedDelegatedUsers.Length > 0 &&
            (sessionUser is null || !allowedDelegatedUsers.Contains(sessionUser, StringComparer.OrdinalIgnoreCase)))
        {
            return await RejectAsync("delegated_session_user_not_allowed", "delegated-session", "delegated-session");
        }

        var registry = await registryCache.GetAsync(db, Context.RequestAborted);
        var agent = registry.AgentById(session.AgentId);
        var connection = registry.ConnectionById(session.ConnectionId);
        var policy = agent is null ? null : registry.ActivePolicyById(agent.PolicyId);
        if (agent is null || agent.Status != AgentStatus.Active || connection is null || connection.Status != ConnectionStatus.Active ||
            connection.Provider != "graph" || connection.AuthenticationMode != AuthenticationMode.Delegated ||
            agent.ConnectionId != session.ConnectionId ||
            !string.Equals(connection.TenantId, session.TenantId, StringComparison.Ordinal) ||
            !string.Equals(connection.ClientId, session.ClientAppId, StringComparison.OrdinalIgnoreCase) ||
            policy is null)
        {
            return await RejectAsync("delegated_session_unavailable", "delegated-session", "delegated-session");
        }

        PolicyDocument document;
        try
        {
            document = policyDocuments.Get(policy.Id, policy.Version, policy.DocumentJson);
        }
        catch (JsonException)
        {
            return await RejectAsync("delegated_session_unavailable", "delegated-session", "delegated-session");
        }
        var agentTenants = ParseStringSet(agent.AllowedTenantsJson);
        if (!(document.AllowedAuthModes ?? []).Contains(AuthenticationMode.Delegated) ||
            !(document.AllowedTenants ?? []).Contains(connection.TenantId) ||
            !agentTenants.Contains(connection.TenantId))
        {
            return await RejectAsync("delegated_session_unavailable", "delegated-session", "delegated-session");
        }

        // Per-agent Mode A assignment, rechecked on every use of an existing session (after the global list).
        if (!AgentUserAssignments.Permits(agent.AllowedUserObjectIdsJson, session.UserObjectId,
                settings.Value.DelegatedOAuth.RequireAgentUserAssignment))
        {
            return await RejectAsync("user_not_assigned", "delegated-session", "delegated-session");
        }

        var principal = new GatewayPrincipal
        {
            CredentialKind = CredentialKind.DelegatedSession,
            AgentId = agent.Id,
            TenantId = connection.TenantId,
            UserObjectId = session.UserObjectId,
            UserDisplayName = session.UserDisplayName,
            UserPrincipalName = session.UserPrincipalName,
            ClientAppId = connection.ClientId,
            AuthenticationMode = AuthenticationMode.Delegated,
            Scopes = ParseStringSet(session.ScopesJson),
            Roles = new HashSet<string>(StringComparer.Ordinal) { GatewayRoles.Agent },
            SessionId = session.Id,
            CredentialId = session.Id,
        };
        await TouchAgentLastUsedAsync(agent);
        return Success(principal,
        [
            new Claim(ClaimTypes.NameIdentifier, session.UserObjectId),
            new Claim(ClaimTypes.Role, GatewayRoles.Agent),
            new Claim("agent_id", agent.Id),
            new Claim("tenant_id", connection.TenantId),
            new Claim("delegated_session_id", session.Id),
        ]);
    }

    private static HashSet<string> ParseStringSet(string? json)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(json)) return result;
        try
        {
            var values = JsonSerializer.Deserialize<string[]>(json);
            if (values is not null)
            {
                foreach (var value in values) if (!string.IsNullOrWhiteSpace(value)) result.Add(value);
            }
        }
        catch (JsonException)
        {
            // Corrupt session scopes fail closed as empty rather than granting permissions.
        }
        return result;
    }

    private async Task<AuthenticateResult> AuthenticateAgentKeyAsync(string token)
    {
        var hash = AgentKeyService.HashKey(token);
        var registry = await registryCache.GetAsync(db, Context.RequestAborted);
        var agent = registry.AgentByKeyHash(hash);
        if (agent is null || !AgentKeyService.VerifyHash(token, agent.KeyHash))
        {
            return await RejectAsync("invalid_agent_key", "agent-key", "agent-key");
        }
        if (agent.AuthMethod == AgentAuthMethods.PrivateKeyJwt)
        {
            // An agent that moved to private_key_jwt (AGW-AUTH-006) no longer accepts its bearer key.
            return await RejectAsync("agent_key_not_allowed_for_auth_method", "agent-key", "agent-key");
        }
        if (agent.Status != AgentStatus.Active)
        {
            return await RejectAsync("agent_inactive", "agent-key", "agent-key");
        }
        var maxAgeDays = settings.Value.AgentKeys.MaxAgeDays;
        if (maxAgeDays > 0 && (agent.KeyRotatedAt ?? agent.CreatedAt) <= timeProvider.GetUtcNow().AddDays(-maxAgeDays))
        {
            return await RejectAsync("agent_key_expired", "agent-key", "agent-key");
        }
        // Per-key expiry (AGW-AUTH-005). Keys issued before it existed have no KeyExpiresAt and only the global limit applies.
        if (agent.KeyExpiresAt is { } keyExpiresAt && keyExpiresAt <= timeProvider.GetUtcNow())
        {
            return await RejectAsync("agent_key_expired", "agent-key", "agent-key");
        }
        var allowedSources = settings.Value.AgentKeys.AllowedSourceCidrs
            .Where(entry => !string.IsNullOrWhiteSpace(entry)).ToArray();
        if (allowedSources.Length > 0)
        {
            var source = clientIpResolver.Resolve(Context);
            if (!allowedSources.Any(entry => ClientIpResolver.MatchesCidr(source, entry)))
            {
                return await RejectAsync("agent_source_not_allowed", "agent-key", "agent-key");
            }
        }

        var connection = registry.ConnectionById(agent.ConnectionId);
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
        await TouchAgentLastUsedAsync(agent);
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
        var graphTenants = await db.Connections.AsNoTracking()
            .Where(c => c.Provider == "graph" && c.Status == ConnectionStatus.Active)
            .Select(c => c.TenantId)
            .ToArrayAsync(Context.RequestAborted);
        // AGW-WIQ-001: an active Work IQ connection admits its tenant to token validation, so its users can reach their agent.
        // It never grants a gateway role, so it is left out of the tenants that may hold a role (roleTenants below).
        var workIqTenants = await db.Connections.AsNoTracking()
            .Where(c => c.Provider == "workiq" && c.Status == ConnectionStatus.Active)
            .Select(c => c.TenantId)
            .ToArrayAsync(Context.RequestAborted);
        // Explicitly configured tenant GUIDs enable initial Entra-administrator onboarding only
        // while no active Graph connection exists. Once a tenant is active, configured-but-inactive
        // tenant GUIDs must not keep granting global administrator access. Non-admin tokens still
        // require a registered active agent bound to an active Graph connection in the same tenant.
        var onboardingTenants = graphTenants.Length == 0 ? entra.AllowedTenants : [];
        // A pinned administrator home tenant needs no Graph connection of its own. This only admits
        // the token to validation; roleless tokens still need an active agent/connection in their tenant.
        var roleTenants = NormalizeTenants(graphTenants.Concat(onboardingTenants).Concat(entra.AdminTenantIds));
        var allowedTenants = NormalizeTenants(graphTenants.Concat(onboardingTenants).Concat(entra.AdminTenantIds).Concat(workIqTenants));

        var validation = await entraValidator.ValidateAsync(token, allowedTenants, allowedClients, requireAdministratorRole: false, Context.RequestAborted);
        if (!validation.Success || validation.Token is null)
        {
            if (validation.ErrorCode == "scope_not_granted" && IsMcpRequest())
            {
                // The signature and identity checks passed but the token lacks the gateway scope: RFC 6750
                // insufficient_scope is a 403 with a challenge, not an invalid-token 401.
                Context.Items[InsufficientScopeItemKey] = true;
            }
            return await RejectAsync(validation.ErrorCode, "entra-token", "entra-jwt");
        }

        var validated = validation.Token;
        var isAdmin = validated.Roles.Contains(settings.Value.Admin.AdministratorRole);
        var isApprover = !isAdmin && validated.Roles.Contains(GatewayRoles.Approver);
        var isAuditor = !isAdmin && !isApprover && validated.Roles.Contains(GatewayRoles.Auditor);
        var isOperator = !isAdmin && !isApprover && !isAuditor && validated.Roles.Contains(GatewayRoles.Operator);
        if (isAdmin || isApprover || isAuditor || isOperator)
        {
            // A tenant that is valid only because of a Work IQ connection holds no gateway role. For every other tenant this is
            // already guaranteed by validation, because roleTenants is the same set that validation accepted before Work IQ.
            if (!roleTenants.Contains(validated.TenantId, StringComparer.OrdinalIgnoreCase))
            {
                return await RejectAsync("role_tenant_not_allowed", "entra-token", "entra-jwt");
            }
            if (entra.AdminTenantIds.Any(id => !string.IsNullOrWhiteSpace(id)) &&
                !entra.AdminTenantIds.Any(id => string.Equals(id.Trim(), validated.TenantId, StringComparison.OrdinalIgnoreCase)))
            {
                return await RejectAsync("administrator_tenant_not_allowed", "entra-token", "entra-jwt");
            }
            // Only the highest-priority scoped role is effective: administrator, approver, auditor, operator.
            var effectiveRole = isAdmin ? GatewayRoles.Administrator
                : isApprover ? GatewayRoles.Approver
                : isAuditor ? GatewayRoles.Auditor
                : GatewayRoles.Operator;
            var admin = new GatewayPrincipal
            {
                CredentialKind = isAdmin ? CredentialKind.EntraAdminToken
                    : isApprover ? CredentialKind.EntraApproverToken
                    : isAuditor ? CredentialKind.EntraAuditorToken
                    : CredentialKind.EntraOperatorToken,
                AdminId = validated.ObjectId,
                TenantId = validated.TenantId,
                UserObjectId = validated.ObjectId,
                UserDisplayName = validated.DisplayName,
                UserPrincipalName = validated.UserPrincipalName,
                ClientAppId = validated.ClientAppId,
                Scopes = validated.Scopes,
                Roles = isAdmin
                    ? new HashSet<string>(validated.Roles, StringComparer.Ordinal) { GatewayRoles.Administrator }
                    : new HashSet<string>(StringComparer.Ordinal) { effectiveRole },
                TokenId = validated.TokenId,
                CredentialId = validated.TokenId,
            };
            return Success(admin,
            [
                new Claim(ClaimTypes.NameIdentifier, validated.ObjectId),
                new Claim(ClaimTypes.Role, effectiveRole),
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
        // AGW-WIQ-001: a Work IQ agent is found by the same client ID, but only on a "workiq" connection in WorkIqDelegated mode.
        var workIqAgent = await (
            from a in db.Agents.AsNoTracking()
            join c in db.Connections.AsNoTracking() on a.ConnectionId equals c.Id
            where a.EntraClientId == validated.ClientAppId &&
                  c.TenantId == validated.TenantId &&
                  c.Provider == "workiq" &&
                  c.Status == ConnectionStatus.Active &&
                  c.AuthenticationMode == AuthenticationMode.WorkIqDelegated &&
                  a.Status == AgentStatus.Active
            select a).FirstOrDefaultAsync(Context.RequestAborted);
        if (agent is not null && workIqAgent is not null)
        {
            // One Entra client must not pick between a Graph agent and a Work IQ agent. Refusing is safer than a silent choice.
            return await RejectAsync("agent_registration_ambiguous", "entra-token", "entra-jwt");
        }
        var userMode = workIqAgent is null ? AuthenticationMode.OnBehalfOf : AuthenticationMode.WorkIqDelegated;
        agent ??= workIqAgent;
        if (agent is null)
        {
            return await RejectAsync("agent_not_registered_for_token", "entra-token", "entra-jwt");
        }
        if (!AgentUserAssignments.Permits(agent.AllowedUserObjectIdsJson, validated.ObjectId))
        {
            return await RejectAsync("user_not_assigned", "entra-token", "entra-jwt");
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
            AuthenticationMode = userMode,
            Scopes = validated.Scopes,
            Roles = new HashSet<string>(StringComparer.Ordinal) { GatewayRoles.Agent },
            TokenId = validated.TokenId,
            CredentialId = validated.TokenId,
            IncomingUserAssertion = validated.RawToken,
            UserGroups = validated.Groups,
        };
        await TouchAgentLastUsedAsync(agent);
        return Success(principal,
        [
            new Claim(ClaimTypes.NameIdentifier, validated.ObjectId),
            new Claim(ClaimTypes.Role, GatewayRoles.Agent),
            new Claim("agent_id", agent.Id),
            new Claim("tenant_id", validated.TenantId),
        ]);
    }

    /// <summary>
    /// Records agent use (AGW-AGT-002). A conditional update writes at most once per agent per five minutes.
    /// It never fails the request: a failed write is logged with the exception type only.
    /// </summary>
    private async Task TouchAgentLastUsedAsync(AgentEntity agent)
    {
        try
        {
            var now = timeProvider.GetUtcNow();
            var threshold = now.Add(-LastUsedWriteInterval);
            // Even an UPDATE that matches no row takes SQLite's write lock, so skip it when nothing is due.
            if (agent.LastUsedAt > threshold) return;
            await db.Agents
                .Where(a => a.Id == agent.Id && (a.LastUsedAt == null || a.LastUsedAt <= threshold))
                .ExecuteUpdateAsync(setters => setters.SetProperty(a => a.LastUsedAt, now), Context.RequestAborted);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Logger.LogWarning("Could not record LastUsedAt for agent {AgentId} ({ErrorType}).", agent.Id, ex.GetType().Name);
        }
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
        AuthenticationFailureAuditDecision decision;
        try
        {
            decision = authFailureAuditLimiter.ShouldAudit(clientIpResolver.Resolve(Context));
        }
        catch
        {
            // Fail closed on durable auditing for unexpected limiter errors rather than amplifying writes.
            decision = new AuthenticationFailureAuditDecision(false, 0);
        }
        if (!decision.Emit)
        {
            return AuthenticateResult.Fail(reason);
        }
        try
        {
            var metadata = new Dictionary<string, string>
            {
                ["credentialKind"] = credentialKind,
                ["isSynthetic"] = "false",
                ["dataSource"] = "gateway",
            };
            if (decision.SuppressedBeforeThisEvent > 0)
            {
                metadata["suppressedAuthenticationFailures"] = decision.SuppressedBeforeThisEvent.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            await audit.AppendAsync(new AuditDraft
            {
                EventType = "auth.failure",
                ActorType = "Unknown",
                ActorId = "unauthenticated",
                Outcome = "rejected",
                ReasonCode = reason,
                ErrorCategory = category,
                Metadata = metadata,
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

    private static string[] NormalizeTenants(IEnumerable<string> tenantIds) =>
        tenantIds.Select(NormalizeGuidOrNull)
            .Where(id => id is not null)
            .Select(id => id!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private static string? NormalizeGuidOrNull(string? value) =>
        Guid.TryParse(value, out var id) ? id.ToString() : null;

    protected override Task HandleChallengeAsync(AuthenticationProperties properties) =>
        Context.Items.ContainsKey(InsufficientScopeItemKey)
            ? WriteErrorAsync(StatusCodes.Status403Forbidden, "forbidden", "The authenticated caller does not have the required scope.", "insufficient_scope")
            : WriteErrorAsync(StatusCodes.Status401Unauthorized, "unauthorized", "Authentication is required.");

    // Only the MCP endpoint's agent policy is a scope/role refusal for an authenticated caller, so only that
    // refusal carries the insufficient_scope challenge. Other forbidden responses keep the plain 403.
    protected override Task HandleForbiddenAsync(AuthenticationProperties properties) =>
        IsMcpRequest() && Context.User.Identity?.IsAuthenticated == true
            ? WriteErrorAsync(StatusCodes.Status403Forbidden, "forbidden", "The authenticated caller does not have the required role.", "insufficient_scope")
            : WriteErrorAsync(StatusCodes.Status403Forbidden, "forbidden", "The authenticated caller does not have the required role.");

    private bool IsMcpRequest() => Context.Request.Path.StartsWithSegments(OAuthProtectedResourceMetadata.McpResourcePath);

    private Task WriteErrorAsync(int statusCode, string error, string message, string? challengeError = null)
    {
        Response.StatusCode = statusCode;
        Response.ContentType = "application/json; charset=utf-8";
        Response.Headers.CacheControl = "no-store";
        if (statusCode == StatusCodes.Status401Unauthorized || challengeError is not null)
        {
            // resource_metadata is advertised only on MCP responses and only when metadata is configured.
            var metadata = OAuthProtectedResourceMetadata.TryCreate(
                settings.Value, hostEnvironment.IsDevelopment(), out var metadataUrl);
            var parameters = new List<string>(2);
            if (challengeError is not null)
            {
                parameters.Add($"error=\"{challengeError}\"");
            }
            if (metadata is not null && IsMcpRequest())
            {
                parameters.Add($"resource_metadata=\"{metadataUrl!.AbsoluteUri}\"");
            }
            Response.Headers.WWWAuthenticate = parameters.Count == 0
                ? "Bearer"
                : "Bearer " + string.Join(", ", parameters);
        }
        return Response.WriteAsync(JsonSerializer.Serialize(new { error, message }, JsonOptions), Context.RequestAborted);
    }
}
