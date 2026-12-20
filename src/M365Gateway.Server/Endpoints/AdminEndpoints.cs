using System.Globalization;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Policy;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Admin;
using M365Gateway.Infrastructure.Approvals;
using M365Gateway.Infrastructure.Notifications;
using M365Gateway.Infrastructure.Audit;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.Controls;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Dev;
using M365Gateway.Infrastructure.Policy;
using M365Gateway.Infrastructure.Providers;
using M365Gateway.Infrastructure.Security;
using M365Gateway.Infrastructure.Tools;
using M365Gateway.Server.Authentication;

namespace M365Gateway.Server.Endpoints;

public static class AdminEndpoints
{
    private const string Version = "0.1.0-alpha";

    /// <summary>Name of the generated admin OpenAPI document, served at <c>/api/admin/openapi.json</c> (AGW-DX-002).</summary>
    public const string AdminOpenApiDocumentName = "openapi";

    /// <summary>
    /// Registers the admin OpenAPI document. It contains only the /api/admin paths, has no examples and carries no
    /// credentials: it is a description of routes, roles are not listed, and it is served behind the admin policy.
    /// </summary>
    public static IServiceCollection AddAdminOpenApi(this IServiceCollection services)
    {
        services.AddOpenApi(AdminOpenApiDocumentName, options =>
        {
            options.AddDocumentTransformer((document, _, _) =>
            {
                document.Info.Title = "M365 Agent Gateway admin API";
                document.Info.Version = Version;
                document.Info.Description = "Administration API under /api/admin. Send an Entra administrator access token or the administrator bootstrap key as a Bearer credential. The roles that may call each route are listed in docs/API.md.";
                foreach (var path in document.Paths.Keys.Where(key => !key.StartsWith("/api/admin", StringComparison.Ordinal)).ToList())
                {
                    document.Paths.Remove(path);
                }
                return Task.CompletedTask;
            });
        });
        return services;
    }

    public static IEndpointRouteBuilder MapAdminEndpoints(this IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup("/api/admin").RequireAuthorization(GatewayAuthenticationDefaults.AdminPolicy);
        // Administrator only, like the other admin reads. The group's policy applies to this route as well.
        admin.MapOpenApi("/{documentName}.json");
        var auditRead = app.MapGroup("/api/admin").RequireAuthorization(GatewayAuthenticationDefaults.AuditReadPolicy);
        var approvalReaders = app.MapGroup("/api/admin").RequireAuthorization(GatewayAuthenticationDefaults.ApprovalMetadataReadPolicy);
        var approvers = app.MapGroup("/api/admin").RequireAuthorization(GatewayAuthenticationDefaults.ApproverPolicy);
        var operators = app.MapGroup("/api/admin").RequireAuthorization(GatewayAuthenticationDefaults.OperatorPolicy);
        var sessionReaders = app.MapGroup("/api/admin").RequireAuthorization(GatewayAuthenticationDefaults.SessionReadPolicy);

        // Every admin role reads its own identity. The response reports only the caller's highest role.
        sessionReaders.MapGet("/session", GetSession);
        admin.MapGet("/overview", GetOverview);

        // Operators may read agents and disable or enable them. Create, update, revoke and rotate-key (which returns a usable credential) stay administrator-only.
        operators.MapGet("/agents", ListAgents);
        admin.MapPost("/agents", CreateAgent);
        operators.MapGet("/agents/{id}", GetAgent);
        // AGW-ADM-005. Read-only effective access for one agent; the same roles as GET /agents/{id}.
        operators.MapGet("/agents/{id}/effective-access", GetAgentEffectiveAccess);
        admin.MapGet("/agents/{id}/recommendations", GetAgentRecommendations);
        admin.MapPut("/agents/{id}", UpdateAgent);
        operators.MapPost("/agents/{id}/disable", (string id, HttpContext http, GatewayDbContext db, RegistryService registry, TimeProvider time, CancellationToken ct) => ChangeAgentStatus(id, "disable", http, db, registry, time, ct));
        operators.MapPost("/agents/{id}/enable", (string id, HttpContext http, GatewayDbContext db, RegistryService registry, TimeProvider time, CancellationToken ct) => ChangeAgentStatus(id, "enable", http, db, registry, time, ct));
        admin.MapPost("/agents/{id}/revoke", (string id, HttpContext http, GatewayDbContext db, RegistryService registry, TimeProvider time, CancellationToken ct) => ChangeAgentStatus(id, "revoke", http, db, registry, time, ct));
        admin.MapPost("/agents/{id}/rotate-key", RotateAgentKey);
        // AGW-AUTH-006. Opts the agent into private_key_jwt and registers its public keys. Calling it again rotates them.
        admin.MapPut("/agents/{id}/assertion-keys", SetAgentAssertionKeys);

        admin.MapGet("/connections", ListConnections);
        admin.MapPost("/connections", CreateConnection);
        admin.MapPut("/connections/{id}", UpdateConnection);
        admin.MapPost("/connections/{id}/disable", (string id, HttpContext http, GatewayDbContext db, RegistryService registry, IConfiguration configuration, CancellationToken ct) => ChangeConnectionStatus(id, "disable", http, db, registry, configuration, ct));
        admin.MapPost("/connections/{id}/enable", (string id, HttpContext http, GatewayDbContext db, RegistryService registry, IConfiguration configuration, CancellationToken ct) => ChangeConnectionStatus(id, "enable", http, db, registry, configuration, ct));
        admin.MapPost("/connections/{id}/test", TestConnection);

        admin.MapGet("/tools", ListTools);
        admin.MapPost("/tools/{name}/validate", ValidateTool);

        admin.MapGet("/policies", ListPolicies);
        admin.MapGet("/policies/{id}", GetPolicy);
        admin.MapGet("/policies/{id}/history", GetPolicyHistory);
        admin.MapGet("/policies/{id}/diff", GetPolicyDiff);
        admin.MapPost("/policies/{id}/impact", AnalyzePolicyImpact);
        admin.MapPost("/policies", CreatePolicy);
        admin.MapPut("/policies/{id}", UpdatePolicy);
        admin.MapPost("/policies/simulate", SimulatePolicy);

        // Two-person review of policy changes (AGW-POL-004). Pending changes are listed and decided here; only the proposer withdraws.
        admin.MapGet("/policy-changes", ListPolicyChanges);
        admin.MapGet("/policy-changes/{id}", GetPolicyChange);
        admin.MapPost("/policy-changes/{id}/approve", (string id, PolicyChangeDecisionRequest? request, HttpContext http, PolicyChangeService changes, CancellationToken ct) => DecidePolicyChange(id, "approve", request, http, changes, ct));
        admin.MapPost("/policy-changes/{id}/reject", (string id, PolicyChangeDecisionRequest? request, HttpContext http, PolicyChangeService changes, CancellationToken ct) => DecidePolicyChange(id, "reject", request, http, changes, ct));
        admin.MapPost("/policy-changes/{id}/withdraw", (string id, PolicyChangeDecisionRequest? request, HttpContext http, PolicyChangeService changes, CancellationToken ct) => DecidePolicyChange(id, "withdraw", request, http, changes, ct));

        approvalReaders.MapGet("/approvals", ListApprovals);
        approvers.MapGet("/approvals/{id}", GetApproval);
        approvers.MapPost("/approvals/{id}/approve", (string id, ApprovalDecisionRequest request, HttpContext http, ApprovalService approvals, GatewayDbContext db, TimeProvider time, CancellationToken ct) => DecideApproval(id, true, request, http, approvals, db, time, ct));
        approvers.MapPost("/approvals/{id}/reject", (string id, ApprovalDecisionRequest request, HttpContext http, ApprovalService approvals, GatewayDbContext db, TimeProvider time, CancellationToken ct) => DecideApproval(id, false, request, http, approvals, db, time, ct));
        approvers.MapPost("/approvals/{id}/reconcile", (string id, ApprovalReconcileRequest request, HttpContext http, ApprovalService approvals, GatewayDbContext db, TimeProvider time, CancellationToken ct) => ReconcileApproval(id, request, http, approvals, db, time, ct));
        approvers.MapPost("/approvals/{id}/delegate", DelegateApproval);

        auditRead.MapGet("/audit", QueryAudit);
        auditRead.MapGet("/audit/export", ExportAudit);
        auditRead.MapGet("/audit/export/stream", ExportAuditStream);
        auditRead.MapGet("/audit/verify", VerifyAudit);
        auditRead.MapGet("/audit/timeline/{correlationId}", GetAuditTimeline);

        admin.MapGet("/security", GetSecurityOverview);
        admin.MapGet("/security/posture", GetSecurityPosture);
        admin.MapGet("/delegated-sessions", ListDelegatedSessions);
        admin.MapPost("/delegated-sessions/{id}/revoke", RevokeDelegatedSession);
        admin.MapGet("/diagnostics", GetDiagnostics);
        admin.MapPost("/diagnostics/inspect-token", InspectToken);
        admin.MapGet("/diagnostics/mcp-selftest", GetMcpSelfTest);
        admin.MapGet("/workiq/usage", GetWorkIqUsage);
        admin.MapGet("/capability-report", GetCapabilityReport);
        admin.MapGet("/settings", GetSettings);

        // Emergency controls (AGW-AGT-009, AGW-POL-007): auditors may read the state, only administrators change it.
        auditRead.MapGet("/controls", GetControls);
        admin.MapPut("/controls", UpdateControls);
        return app;
    }

    private static async Task<IResult> ListDelegatedSessions(
        DelegatedOAuthService oauth,
        CancellationToken ct,
        string? status = null,
        string? agentId = null,
        int? limit = null,
        int? offset = null) =>
        Results.Ok(await oauth.ListAsync(ct, status, agentId, limit ?? 200, offset ?? 0));

    private static async Task<IResult> RevokeDelegatedSession(
        string id,
        DelegatedSessionRevokeRequest? request,
        HttpContext http,
        DelegatedOAuthService oauth,
        CancellationToken ct)
    {
        var result = await oauth.RevokeAsync(id, AdminId(http), request?.Reason, ct);
        if (!result.Success || result.Session is null)
        {
            var status = result.ErrorCode switch
            {
                "not_found" => StatusCodes.Status404NotFound,
                "session_not_active" => StatusCodes.Status409Conflict,
                _ => StatusCodes.Status503ServiceUnavailable,
            };
            return Error(result.ErrorCode ?? "revocation_failed", result.SafeMessage ?? "The delegated session could not be revoked.", status);
        }
        var view = await oauth.GetViewAsync(result.Session.Id, ct);
        return Results.Ok(new { success = true, session = view });
    }

    private static string AdminId(HttpContext http) =>
        (http.Items[GatewayPrincipalContext.ItemKey] as GatewayPrincipal)?.AdminId ?? "unknown-admin";

    /// <summary>Operator tokens audit agent decisions as Operator; administrator and bootstrap paths as Administrator.</summary>
    private static string RegistryActorType(HttpContext http) =>
        (http.Items[GatewayPrincipalContext.ItemKey] as GatewayPrincipal)?.CredentialKind == CredentialKind.EntraOperatorToken
            ? "Operator"
            : "Administrator";

    private static IResult Error(string code, string message, int statusCode = StatusCodes.Status400BadRequest, IReadOnlyList<string>? errors = null, IReadOnlyList<string>? warnings = null) =>
        Results.Json(new
        {
            error = statusCode == 404 ? "not_found" : statusCode == 409 ? "conflict" : "request_rejected",
            code,
            message,
            errors = errors ?? [message],
            warnings = warnings ?? [],
        }, statusCode: statusCode);

    private static async Task<IResult> GetSession(HttpContext http, IHostEnvironment environment, IOptions<GatewaySettings> settings)
    {
        await Task.CompletedTask;
        var principal = http.Items[GatewayPrincipalContext.ItemKey] as GatewayPrincipal;
        if (principal is null) return Results.Unauthorized();
        // The session policy admits the four admin roles only, so a principal without one of them is refused here too.
        var role = EffectiveAdminRole(principal);
        if (role is null) return Results.StatusCode(StatusCodes.Status403Forbidden);
        var authType = principal.CredentialKind switch
        {
            CredentialKind.AdminBootstrapKey => "bootstrap-key",
            CredentialKind.EntraAdminToken or CredentialKind.EntraApproverToken or CredentialKind.EntraAuditorToken or CredentialKind.EntraOperatorToken => "entra-access-token",
            _ => "other",
        };
        return Results.Json(new
        {
            adminId = principal.AdminId,
            authType,
            role,
            tenantId = principal.TenantId,
            environmentName = environment.EnvironmentName,
            isDevelopment = environment.IsDevelopment(),
            deploymentMode = settings.Value.DeploymentMode,
            version = Version,
        });
    }

    /// <summary>The caller's admin role in administrator &gt; approver &gt; auditor &gt; operator priority, or null when it holds none.</summary>
    private static string? EffectiveAdminRole(GatewayPrincipal principal) =>
        principal.IsAdministrator ? GatewayRoles.Administrator
        : principal.IsApprover ? GatewayRoles.Approver
        : principal.IsAuditor ? GatewayRoles.Auditor
        : principal.IsOperator ? GatewayRoles.Operator
        : null;

    // ---------------------------------------------------------------- Overview

    private static async Task<IResult> GetOverview(
        GatewayDbContext db,
        IPolicyEngine policyEngine,
        IOptions<GatewaySettings> settings,
        TimeProvider timeProvider,
        CancellationToken ct)
    {
        var now = timeProvider.GetUtcNow();
        var since = now.AddHours(-24);
        var agents = await db.Agents.AsNoTracking().ToListAsync(ct);
        var connections = await db.Connections.AsNoTracking().OrderBy(c => c.Name).ToListAsync(ct);
        var policyHealth = await policyEngine.CheckHealthAsync(ct);
        var pendingApprovals = await db.Approvals.AsNoTracking().CountAsync(a => a.Status == ApprovalStatus.Pending && a.ExpiresAt > now, ct);
        var expiredPending = await db.Approvals.AsNoTracking().CountAsync(a => a.Status == ApprovalStatus.Pending && a.ExpiresAt <= now, ct);

        var toolEvents = db.AuditEvents.AsNoTracking().Where(e => e.EventType == "tool.invocation" && e.Timestamp >= since);
        var requests24h = await toolEvents.CountAsync(ct);
        var completed24h = await toolEvents.CountAsync(e => e.Outcome == "completed", ct);
        var denied24h = await toolEvents.CountAsync(e => e.Outcome == "denied", ct);
        var approvalRequired24h = await toolEvents.CountAsync(e => e.Outcome == "approval_required", ct);
        var failed24h = await toolEvents.CountAsync(e =>
            e.Outcome == "provider_error" || e.Outcome == "timeout" || e.Outcome == "indeterminate" ||
            e.Outcome == "internal_error" || e.Outcome == "validation_error" || e.Outcome == "authentication_error" ||
            e.Outcome == "permission_denied" || e.Outcome == "rate_limited" || e.Outcome == "not_found" || e.Outcome == "cancelled", ct);
        var recent = await db.AuditEvents.AsNoTracking().OrderByDescending(e => e.Id).Take(8).ToListAsync(ct);
        var recentDenials = await db.AuditEvents.AsNoTracking()
            .Where(e => e.EventType == "tool.invocation" && e.Outcome == "denied")
            .OrderByDescending(e => e.Id).Take(5).ToListAsync(ct);

        var activeMock = connections.Count(c => c.Provider == "mock" && c.Status == ConnectionStatus.Active);
        var activeLive = connections.Count(c => c.Provider == "graph" && c.Status == ConnectionStatus.Active);
        var dataMode = activeLive > 0 ? (activeMock > 0 ? "mixed" : "live-unverified") : "synthetic-demo";
        var providers = connections.Select(c => new
        {
            connectionId = c.Id,
            name = c.Name,
            provider = c.Provider,
            authenticationMode = c.AuthenticationMode,
            status = c.Status != ConnectionStatus.Active ? "disabled" : c.Provider == "mock" ? "synthetic" : "unverified",
            liveVerified = false,
            summary = c.Status != ConnectionStatus.Active
                ? "Connection is disabled."
                : c.Provider == "mock"
                    ? "Synthetic data only. No Microsoft 365 calls are made."
                    : "Configured for Microsoft Graph. No live connectivity check has been run by this overview.",
        }).ToArray();

        return Results.Json(new
        {
            generatedAt = now,
            dataMode,
            health = new
            {
                status = policyHealth.Healthy ? "healthy" : "degraded",
                database = "ok",
                policyEngine = new { name = policyHealth.Engine, healthy = policyHealth.Healthy, summary = policyHealth.Summary },
                liveMicrosoftValidation = "not_performed",
                syntheticConnectionsActive = activeMock,
                liveConnectionsActive = activeLive,
            },
            metrics = new
            {
                agentsTotal = agents.Count,
                agentsActive = agents.Count(a => a.Status == AgentStatus.Active),
                connectionsTotal = connections.Count,
                connectionsActive = connections.Count(c => c.Status == ConnectionStatus.Active),
                requests24h,
                completed24h,
                denied24h,
                policyDenials24h = denied24h,
                approvalRequired24h,
                failed24h,
                errorRate24h = requests24h == 0 ? 0d : Math.Round((double)failed24h / requests24h, 4),
                pendingApprovals,
                expiredPendingApprovals = expiredPending,
            },
            providers,
            recentEvents = recent.Select(ToAuditView).ToArray(),
            recentDenials = recentDenials.Select(ToAuditView).ToArray(),
            cost = new
            {
                gatewayRequestsObserved24h = requests24h,
                microsoftBilledUsage = "not_metered",
                estimatedCurrencyCost = (decimal?)null,
                note = activeMock > 0
                    ? "Gateway requests shown here are locally observed counts, not Microsoft invoice amounts. Mock operations make no Microsoft API calls and incur no Microsoft API cost. No Microsoft usage or billing API is configured."
                    : "Gateway requests shown here are locally observed counts, not Microsoft invoice amounts. No Microsoft usage or billing API is configured.",
            },
            deploymentMode = settings.Value.DeploymentMode,
        });
    }

    // ---------------------------------------------------------------- Agents

    private static async Task<IResult> ListAgents(GatewayDbContext db, CancellationToken ct)
    {
        var agents = await db.Agents.AsNoTracking().OrderBy(a => a.Name).ToListAsync(ct);
        var connections = await db.Connections.AsNoTracking().ToDictionaryAsync(c => c.Id, ct);
        var policies = await db.Policies.AsNoTracking().ToDictionaryAsync(p => p.Id, ct);
        return Results.Ok(agents.Select(a => ToAgentView(a, connections.GetValueOrDefault(a.ConnectionId), policies.GetValueOrDefault(a.PolicyId))).ToArray());
    }

    private static async Task<IResult> GetAgent(string id, GatewayDbContext db, CancellationToken ct)
    {
        var agent = await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct);
        if (agent is null) return Error("agent_not_found", "Agent not found.", StatusCodes.Status404NotFound);
        var connection = await db.Connections.AsNoTracking().FirstOrDefaultAsync(c => c.Id == agent.ConnectionId, ct);
        var policy = await db.Policies.AsNoTracking().FirstOrDefaultAsync(p => p.Id == agent.PolicyId, ct);
        return Results.Ok(ToAgentView(agent, connection, policy));
    }

    private static async Task<IResult> GetAgentEffectiveAccess(string id, AgentEffectiveAccessService access, CancellationToken ct)
    {
        var result = await access.GetAsync(id, ct);
        return result is null ? Error("agent_not_found", "Agent not found.", StatusCodes.Status404NotFound) : Results.Ok(result);
    }

    private static async Task<IResult> CreateAgent(
        CreateAgentRequest request,
        HttpContext http,
        GatewayDbContext db,
        RegistryService registry,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.ConnectionId) || string.IsNullOrWhiteSpace(request.PolicyId))
        {
            return Error("validation_failed", "connectionId and policyId are required.");
        }
        var result = await registry.CreateAgentAsync(new AgentDraft(
            request.Name ?? string.Empty,
            request.Description,
            request.Owner,
            request.ClientType,
            request.ConnectionId,
            request.PolicyId,
            request.AllowedTools,
            request.AllowedTenants,
            request.EntraClientId,
            request.AllowedUserObjectIds,
            request.KeyLifetimeDays,
            request.DailyCallQuota,
            request.MonthlyCallQuota,
            request.OwnerObjectId,
            request.BackupOwnerObjectId), AdminId(http), ct);
        if (!result.Success || result.Value is null)
        {
            return Error(result.ErrorCode ?? "validation_failed", "The agent could not be created.", errors: result.Errors);
        }

        var connection = await db.Connections.AsNoTracking().FirstOrDefaultAsync(c => c.Id == result.Value.Agent.ConnectionId, ct);
        var policy = await db.Policies.AsNoTracking().FirstOrDefaultAsync(p => p.Id == result.Value.Agent.PolicyId, ct);
        var view = ToAgentView(result.Value.Agent, connection, policy);
        return Results.Json(new AgentSecretResponse(view, result.Value.ApiKey, "Store this agent API key now. It is shown once and cannot be recovered."), statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> UpdateAgent(
        string id,
        UpdateAgentRequest request,
        HttpContext http,
        GatewayDbContext db,
        RegistryService registry,
        PolicyChangeService changes,
        IOptions<GatewaySettings> settings,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.PolicyId)) return Error("validation_failed", "policyId is required.");
        var draft = new AgentUpdateDraft(
            request.Name ?? string.Empty,
            request.Description,
            request.Owner,
            request.ClientType,
            request.PolicyId,
            request.AllowedTools,
            request.AllowedTenants,
            request.EntraClientId,
            request.AllowedUserObjectIds,
            request.DailyCallQuota,
            request.MonthlyCallQuota,
            request.OwnerObjectId,
            request.BackupOwnerObjectId);
        // Moving an agent to another policy changes what it may do, so with review on it waits for a different administrator.
        // Other agent fields do not change what a policy allows and are still applied at once.
        if (settings.Value.Policy.TwoPersonReview)
        {
            var currentPolicyId = await db.Agents.AsNoTracking().Where(a => a.Id == id).Select(a => a.PolicyId).FirstOrDefaultAsync(ct);
            if (currentPolicyId is not null && !string.Equals(currentPolicyId, request.PolicyId, StringComparison.Ordinal))
            {
                var proposal = await changes.ProposeAgentUpdateAsync(id, draft, AdminId(http), CorrelationId(http), ct);
                if (!proposal.Success || proposal.Change is null) return PolicyChangeFailure(proposal);
                return Results.Json(new PolicyChangeAcceptedResponse(ToPolicyChangeView(proposal.Change), [], []), statusCode: StatusCodes.Status202Accepted);
            }
        }
        var result = await registry.UpdateAgentAsync(id, draft, AdminId(http), ct);
        if (!result.Success || result.Value is null)
        {
            var status = result.ErrorCode switch
            {
                "not_found" => StatusCodes.Status404NotFound,
                "agent_revoked" => StatusCodes.Status409Conflict,
                _ => StatusCodes.Status400BadRequest,
            };
            return Error(result.ErrorCode ?? "validation_failed", "The agent could not be updated.", status, result.Errors);
        }
        var connection = await db.Connections.AsNoTracking().FirstOrDefaultAsync(c => c.Id == result.Value.ConnectionId, ct);
        var policy = await db.Policies.AsNoTracking().FirstOrDefaultAsync(p => p.Id == result.Value.PolicyId, ct);
        return Results.Ok(ToAgentView(result.Value, connection, policy));
    }

    private static async Task<IResult> ChangeAgentStatus(
        string id, string action, HttpContext http, GatewayDbContext db, RegistryService registry, TimeProvider timeProvider, CancellationToken ct)
    {
        var target = action switch
        {
            "disable" => AgentStatus.Disabled,
            "enable" => AgentStatus.Active,
            "revoke" => AgentStatus.Revoked,
            _ => (AgentStatus?)null,
        };
        if (target is null) return Error("invalid_action", "Unsupported agent action.");
        var result = await registry.SetAgentStatusAsync(id, target.Value, AdminId(http), ct, RegistryActorType(http));
        if (!result.Success || result.Value is null)
        {
            var status = result.ErrorCode switch
            {
                "not_found" => StatusCodes.Status404NotFound,
                "agent_revoked" or "invalid_transition" => StatusCodes.Status409Conflict,
                _ => StatusCodes.Status400BadRequest,
            };
            return Error(result.ErrorCode ?? "invalid_transition", "The agent status could not be changed.", status, result.Errors);
        }
        var connection = await db.Connections.AsNoTracking().FirstOrDefaultAsync(c => c.Id == result.Value.ConnectionId, ct);
        var policy = await db.Policies.AsNoTracking().FirstOrDefaultAsync(p => p.Id == result.Value.PolicyId, ct);
        return Results.Ok(ToAgentView(result.Value, connection, policy));
    }

    private static async Task<IResult> RotateAgentKey(
        string id, RotateAgentKeyRequest? request, HttpContext http, GatewayDbContext db, RegistryService registry, CancellationToken ct)
    {
        var result = await registry.RotateAgentKeyAsync(id, AdminId(http), ct, request?.KeyLifetimeDays);
        if (!result.Success || result.Value is null)
        {
            var status = result.ErrorCode switch
            {
                "not_found" => StatusCodes.Status404NotFound,
                "validation_error" => StatusCodes.Status400BadRequest,
                _ => StatusCodes.Status409Conflict,
            };
            return Error(result.ErrorCode ?? "key_rotation_failed", "The agent key could not be rotated.", status, result.Errors);
        }
        var connection = await db.Connections.AsNoTracking().FirstOrDefaultAsync(c => c.Id == result.Value.Agent.ConnectionId, ct);
        var policy = await db.Policies.AsNoTracking().FirstOrDefaultAsync(p => p.Id == result.Value.Agent.PolicyId, ct);
        return Results.Ok(new AgentSecretResponse(ToAgentView(result.Value.Agent, connection, policy), result.Value.ApiKey, "The previous key is invalid immediately. Store this new key now; it is shown once."));
    }

    private static async Task<IResult> SetAgentAssertionKeys(
        string id, AgentAssertionKeysRequest? request, HttpContext http, GatewayDbContext db, RegistryService registry, CancellationToken ct)
    {
        var result = await registry.SetAgentAssertionKeysAsync(id, request?.Keys ?? new List<AgentAssertionKey>(), AdminId(http), ct);
        if (!result.Success || result.Value is null)
        {
            var status = result.ErrorCode switch
            {
                "not_found" => StatusCodes.Status404NotFound,
                "validation_error" => StatusCodes.Status400BadRequest,
                _ => StatusCodes.Status409Conflict,
            };
            return Error(result.ErrorCode ?? "assertion_keys_failed", "The public keys could not be registered.", status, result.Errors);
        }
        var connection = await db.Connections.AsNoTracking().FirstOrDefaultAsync(c => c.Id == result.Value.ConnectionId, ct);
        var policy = await db.Policies.AsNoTracking().FirstOrDefaultAsync(p => p.Id == result.Value.PolicyId, ct);
        return Results.Ok(ToAgentView(result.Value, connection, policy));
    }

    private static AgentView ToAgentView(AgentEntity agent, ConnectionEntity? connection, PolicyEntity? policy)
    {
        var allowedTools = ParseStrings(agent.AllowedToolsJson);
        var delegated = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var application = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sitesSelected = connection?.UsesSitesSelected ?? false;
        foreach (var name in allowedTools)
        {
            if (!ToolCatalog.TryGet(name, out var tool)) continue;
            foreach (var permission in tool.RequiredDelegatedPermissions) delegated.Add(permission);
            // A tool that a Sites.Selected connection refuses contributes no application permission (AGW-SPO-003).
            if (sitesSelected && !tool.SupportsSitesSelected) continue;
            foreach (var permission in tool.RequiredPermissionsFor(AuthenticationMode.Application, sitesSelected)) application.Add(permission);
        }
        return new AgentView(
            agent.Id,
            agent.Name,
            agent.Description,
            agent.Owner,
            agent.ClientType,
            agent.ConnectionId,
            connection?.Name,
            agent.PolicyId,
            policy?.Name,
            connection?.AuthenticationMode,
            allowedTools,
            ParseStrings(agent.AllowedTenantsJson),
            agent.EntraClientId,
            agent.Status,
            agent.KeyPrefix,
            allowedTools.Count(t => ToolCatalog.TryGet(t, out _)),
            delegated.OrderBy(p => p, StringComparer.Ordinal).ToArray(),
            application.OrderBy(p => p, StringComparer.Ordinal).ToArray(),
            agent.CreatedAt,
            agent.UpdatedAt,
            agent.LastUsedAt,
            agent.KeyRotatedAt,
            agent.KeyExpiresAt,
            ParseStrings(agent.AllowedUserObjectIdsJson),
            LiveVerified: false,
            DailyCallQuota: agent.DailyCallQuota,
            MonthlyCallQuota: agent.MonthlyCallQuota,
            OwnerObjectId: agent.OwnerObjectId,
            BackupOwnerObjectId: agent.BackupOwnerObjectId);
    }

    // ---------------------------------------------------------------- Connections

    private static async Task<IResult> ListConnections(GatewayDbContext db, IConfiguration configuration, CancellationToken ct)
    {
        var connections = await db.Connections.AsNoTracking().OrderBy(c => c.Name).ToListAsync(ct);
        var agentCounts = await db.Agents.AsNoTracking().Where(a => a.Status == AgentStatus.Active)
            .GroupBy(a => a.ConnectionId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        return Results.Ok(connections.Select(c => ToConnectionView(c, configuration, agentCounts.GetValueOrDefault(c.Id))).ToArray());
    }

    private static async Task<IResult> CreateConnection(
        CreateConnectionRequest request,
        HttpContext http,
        GatewayDbContext db,
        IConfiguration configuration,
        RegistryService registry,
        CancellationToken ct)
    {
        var result = await registry.CreateConnectionAsync(new ConnectionDraft(
            request.Name ?? string.Empty,
            request.Description,
            request.Provider ?? string.Empty,
            request.TenantId ?? string.Empty,
            request.TenantName ?? string.Empty,
            request.ClientId ?? string.Empty,
            request.AuthenticationMode,
            request.CredentialReference,
            request.SitesSelected ?? false), AdminId(http), ct);
        if (!result.Success || result.Value is null)
        {
            return Error(result.ErrorCode ?? "validation_failed", "The connection could not be created.", errors: result.Errors);
        }
        return Results.Json(ToConnectionView(result.Value, configuration, 0), statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> UpdateConnection(
        string id,
        UpdateConnectionRequest request,
        HttpContext http,
        GatewayDbContext db,
        IConfiguration configuration,
        RegistryService registry,
        CancellationToken ct)
    {
        var result = await registry.UpdateConnectionAsync(id, new ConnectionUpdateDraft(request.Name ?? string.Empty, request.Description, request.TenantName), AdminId(http), ct);
        if (!result.Success || result.Value is null)
        {
            var status = result.ErrorCode == "not_found" ? StatusCodes.Status404NotFound : StatusCodes.Status400BadRequest;
            return Error(result.ErrorCode ?? "validation_failed", "The connection could not be updated.", status, result.Errors);
        }
        var activeCount = await db.Agents.AsNoTracking().CountAsync(a => a.ConnectionId == id && a.Status == AgentStatus.Active, ct);
        return Results.Ok(ToConnectionView(result.Value, configuration, activeCount));
    }

    private static async Task<IResult> ChangeConnectionStatus(
        string id, string action, HttpContext http, GatewayDbContext db, RegistryService registry, IConfiguration configuration, CancellationToken ct)
    {
        var target = action == "disable" ? ConnectionStatus.Disabled : ConnectionStatus.Active;
        var result = await registry.SetConnectionStatusAsync(id, target, AdminId(http), ct);
        if (!result.Success || result.Value is null)
        {
            var status = result.ErrorCode == "not_found" ? StatusCodes.Status404NotFound : StatusCodes.Status400BadRequest;
            return Error(result.ErrorCode ?? "validation_failed", "The connection status could not be changed.", status, result.Errors);
        }
        var activeCount = await db.Agents.AsNoTracking().CountAsync(a => a.ConnectionId == id && a.Status == AgentStatus.Active, ct);
        return Results.Ok(ToConnectionView(result.Value, configuration, activeCount));
    }

    private const string OnBehalfOfConsentReason =
        "On-Behalf-Of consent is granted per signed-in user. It cannot be known without a user token, and this test does not sign a user in.";
    private const string DelegatedConsentReason =
        "Delegated consent is granted per signed-in user. It cannot be known without that user's session, and this test does not use a session.";

    /// <summary>
    /// Non-executing connection test (AGW-TOOL-005). It acquires an application token at most once and
    /// reads only the <c>roles</c> claim from it. It never calls Microsoft Graph and never returns or
    /// stores the token. Every response lists readiness for each catalog tool.
    /// </summary>
    private static async Task<IResult> TestConnection(
        string id,
        GatewayDbContext db,
        IConfiguration configuration,
        IApplicationTokenProvider applicationTokens,
        TimeProvider timeProvider,
        ILoggerFactory loggerFactory,
        CancellationToken ct)
    {
        var connection = await db.Connections.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id, ct);
        if (connection is null) return Error("connection_not_found", "Connection not found.", StatusCodes.Status404NotFound);
        var mode = connection.AuthenticationMode;
        if (connection.Status != ConnectionStatus.Active)
        {
            return Results.Ok(new ConnectionTestResponse(connection.Id, "disabled", false, "The connection is disabled.", null,
                ToolReadinessPreflight.Unverified(mode, ToolReadinessPreflight.ReasonConnectionDisabled, "The connection is disabled, so readiness was not checked.")));
        }
        if (connection.Provider == "mock")
        {
            return Results.Ok(new ConnectionTestResponse(connection.Id, "synthetic_ok", false, "Mock provider is synthetic and ready. No Microsoft 365 call was made.", null,
                ToolReadinessPreflight.Synthetic(mode)));
        }
        if (mode == AuthenticationMode.OnBehalfOf)
        {
            return Results.Ok(new ConnectionTestResponse(connection.Id, "unverified", false, "On-Behalf-Of requires a signed-in user token and cannot be tested non-interactively. Use a registered MCP client with a validated Entra user access token.", null,
                ToolReadinessPreflight.Unverified(mode, ToolReadinessPreflight.ReasonUserConsentNotVerifiable, OnBehalfOfConsentReason)));
        }
        if (mode != AuthenticationMode.Application)
        {
            var reasonCode = mode == AuthenticationMode.Delegated
                ? ToolReadinessPreflight.ReasonUserConsentNotVerifiable
                : ToolReadinessPreflight.ReasonModeNotTestable;
            var reason = mode == AuthenticationMode.Delegated
                ? DelegatedConsentReason
                : "This authentication mode cannot be tested non-interactively, so its readiness is unknown.";
            return Results.Ok(new ConnectionTestResponse(connection.Id, "unverified", false, "This authentication mode is not testable non-interactively.", null,
                ToolReadinessPreflight.Unverified(mode, reasonCode, reason)));
        }

        var credential = configuration.GetSection($"Gateway:ConnectionCredentials:{connection.Id}").Get<ConnectionCredentialSettings>() ?? new ConnectionCredentialSettings();
        if (!credential.IsConfigured())
        {
            return Results.Ok(new ConnectionTestResponse(connection.Id, "unconfigured", false, "No server-side client credential is configured for this connection.", "credential_not_configured",
                ToolReadinessPreflight.Unverified(mode, ToolReadinessPreflight.ReasonCredentialNotConfigured, "No server-side client credential is configured, so no token was requested.")));
        }
        var fileFinding = BuildCredentialFileFinding(connection.Name, credential, timeProvider.GetUtcNow());
        if (fileFinding is not null && !fileFinding.Code.EndsWith("_expiring", StringComparison.Ordinal))
        {
            return Results.Ok(new ConnectionTestResponse(connection.Id, "failed", false, fileFinding.Description, fileFinding.Code,
                ToolReadinessPreflight.Unverified(mode, fileFinding.Code, fileFinding.Description)));
        }

        TokenAcquisitionResult test;
        try
        {
            test = await applicationTokens.AcquireAsync(connection.Id, ToolReadinessPreflight.ApplicationPermissionsToRequest(), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The raw exception text may carry provider detail, so only its type is logged and nothing is returned.
            loggerFactory.CreateLogger(nameof(AdminEndpoints)).LogWarning("Application token preflight failed for connection {ConnectionId} ({ErrorType}).", connection.Id, ex.GetType().Name);
            test = new TokenAcquisitionResult(false, null, "token_acquisition_failed", "The application token could not be acquired.");
        }

        if (!test.Success || test.Credential is null)
        {
            var failureCode = string.IsNullOrWhiteSpace(test.ErrorCode) ? "token_acquisition_failed" : test.ErrorCode;
            return Results.Ok(new ConnectionTestResponse(connection.Id, "failed", false, test.SafeMessage, test.ErrorCode,
                ToolReadinessPreflight.Unverified(mode, failureCode, test.SafeMessage)));
        }

        var readiness = ToolReadinessPreflight.FromApplicationRoles(test.Credential.GrantedRoles, connection.UsesSitesSelected);
        var ready = readiness.Count(entry => entry.Status == ToolReadinessPreflight.StatusReady);
        var missing = readiness.Count(entry => entry.Status == ToolReadinessPreflight.StatusMissingPermission);
        return Results.Ok(new ConnectionTestResponse(connection.Id, "token_acquired", false,
            $"An Entra application token was acquired and its app roles were read: {ready} catalog tool(s) ready, {missing} missing an application permission. No Microsoft Graph call was made; run a read-only tool through a registered agent to check end to end.",
            null, readiness));
    }

    private static ConnectionView ToConnectionView(ConnectionEntity c, IConfiguration configuration, int activeAgents)
    {
        var isMock = c.Provider == "mock";
        var credentials = configuration.GetSection($"Gateway:ConnectionCredentials:{c.Id}").Get<ConnectionCredentialSettings>() ?? new ConnectionCredentialSettings();
        var configured = isMock || credentials.IsConfigured();
        return new ConnectionView(
            c.Id, c.Name, c.Description, c.Provider, c.TenantId, c.TenantName, c.ClientId, c.AuthenticationMode,
            c.CredentialReference,
            isMock ? null : $"Gateway:ConnectionCredentials:{c.Id}",
            configured,
            isMock ? "synthetic" : credentials.Kind.ToString(),
            c.GraphBaseUrl,
            c.Status,
            isMock,
            LiveVerified: false,
            SitesSelected: c.SitesSelected,
            isMock ? ParseStrings(c.SimulatedDelegatedPermissionsJson) : [],
            activeAgents,
            c.CreatedAt,
            c.UpdatedAt);
    }

    // ---------------------------------------------------------------- Tools

    private static IResult ListTools()
    {
        var tools = ToolCatalog.All.OrderBy(t => t.Name, StringComparer.Ordinal).Select(t => new
        {
            t.Name,
            t.Title,
            t.Description,
            inputSchema = JsonElement.Parse(t.InputSchema),
            outputSchema = ParseNullableJson(t.OutputSchema),
            t.RequiredDelegatedPermissions,
            t.RequiredApplicationPermissions,
            t.SupportedAuthenticationModes,
            t.Operation,
            t.Risk,
            t.RequiresApproval,
            t.RateLimitCategory,
            t.DataSensitivity,
            t.Provider,
            t.Version,
            t.TimeoutSeconds,
            t.ResourceArgument,
            exampleArguments = ParseNullableJson(t.ExampleArguments),
            liveValidated = false,
        }).ToArray();
        return Results.Ok(new
        {
            catalogVersion = ToolCatalog.CatalogVersion,
            liveValidation = "not_performed",
            tools,
        });
    }

    private static IResult ValidateTool(string name, ValidateToolRequest request)
    {
        if (!ToolCatalog.TryGet(name, out var tool)) return Error("unknown_tool", "Tool not found.", StatusCodes.Status404NotFound);
        var arguments = request.Arguments is { } supplied ? supplied : JsonSerializer.SerializeToElement(new { });
        var result = JsonSchemaValidation.Validate(tool.InputSchema, arguments);
        return Results.Ok(new { valid = result.IsValid, error = result.Error, tool = tool.Name, executed = false });
    }

    // ---------------------------------------------------------------- Policies

    private static async Task<IResult> ListPolicies(GatewayDbContext db, CancellationToken ct)
    {
        var policies = await db.Policies.AsNoTracking().OrderBy(p => p.Name).ToListAsync(ct);
        var counts = await db.Agents.AsNoTracking().GroupBy(a => a.PolicyId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        return Results.Ok(policies.Select(p => ToPolicyView(p, counts.GetValueOrDefault(p.Id))).ToArray());
    }

    private static async Task<IResult> GetPolicy(string id, GatewayDbContext db, CancellationToken ct)
    {
        var policy = await db.Policies.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, ct);
        if (policy is null) return Error("policy_not_found", "Policy not found.", StatusCodes.Status404NotFound);
        var count = await db.Agents.AsNoTracking().CountAsync(a => a.PolicyId == id, ct);
        return Results.Ok(ToPolicyView(policy, count));
    }

    private static async Task<IResult> GetPolicyHistory(string id, GatewayDbContext db, CancellationToken ct)
    {
        if (!await db.Policies.AsNoTracking().AnyAsync(p => p.Id == id, ct)) return Error("policy_not_found", "Policy not found.", StatusCodes.Status404NotFound);
        var revisions = await db.PolicyRevisions.AsNoTracking().Where(r => r.PolicyId == id).OrderByDescending(r => r.Version).ToListAsync(ct);
        return Results.Ok(revisions.Select(r => new PolicyHistoryView(r.Id, r.PolicyId, r.Version, r.CreatedAt, r.CreatedBy, r.ChangeNote, JsonElement.Parse(r.DocumentJson), ScenariosOf(r.ScenariosJson))).ToArray());
    }

    /// <summary>Line diff between two stored versions of one policy (AGW-POL-006). Reads only.</summary>
    private static async Task<IResult> GetPolicyDiff(string id, string? from, string? to, GatewayDbContext db, CancellationToken ct)
    {
        if (!int.TryParse(from, NumberStyles.None, CultureInfo.InvariantCulture, out var fromVersion) || fromVersion < 1 ||
            !int.TryParse(to, NumberStyles.None, CultureInfo.InvariantCulture, out var toVersion) || toVersion < 1)
        {
            return Error("invalid_version", "from and to must be positive version numbers.");
        }
        var revisions = await db.PolicyRevisions.AsNoTracking()
            .Where(r => r.PolicyId == id && (r.Version == fromVersion || r.Version == toVersion))
            .ToListAsync(ct);
        var before = revisions.FirstOrDefault(r => r.Version == fromVersion);
        var after = revisions.FirstOrDefault(r => r.Version == toVersion);
        if (before is null || after is null) return Error("version_not_found", "One of the requested policy versions does not exist.", StatusCodes.Status404NotFound);

        var diff = PolicyVersionDiff.Compare(before.DocumentJson, after.DocumentJson);
        return Results.Ok(new PolicyDiffView(id, fromVersion, toVersion, diff.Identical, diff.Truncated, diff.Added, diff.Removed, diff.Lines));
    }

    /// <summary>
    /// What saving a draft would change (AGW-INNO-002). Bounded and read-only: no provider call, no writes, no audit entries.
    /// </summary>
    private static async Task<IResult> AnalyzePolicyImpact(
        string id,
        PolicyImpactRequest request,
        GatewayDbContext db,
        PolicyImpactService impact,
        CancellationToken ct)
    {
        if (request.Document is not { ValueKind: JsonValueKind.Object } document)
        {
            return Error("invalid_policy_document", "document must be a JSON object.");
        }
        var (draft, validation, parseError) = RegistryService.ParseAndValidatePolicy(document.GetRawText());
        if (draft is null) return Error("invalid_policy_document", parseError ?? "Policy document is invalid.", errors: validation?.Errors, warnings: validation?.Warnings);
        if (!validation!.IsValid) return Error("invalid_policy_document", "The draft policy is invalid.", errors: validation.Errors, warnings: validation.Warnings);

        var policy = await db.Policies.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, ct);
        if (policy is null) return Error("policy_not_found", "Policy not found.", StatusCodes.Status404NotFound);

        IReadOnlyList<PolicyScenario> scenarios;
        if (request.Scenarios is { } scenarioElement)
        {
            try
            {
                scenarios = PolicyScenarioJson.Parse(scenarioElement);
            }
            catch (JsonException)
            {
                return Error("invalid_scenarios", "scenarios must be an array of scenario objects.");
            }
        }
        else
        {
            scenarios = ScenariosOf(policy.ScenariosJson);
        }
        var scenarioErrors = PolicyScenarioValidator.Validate(scenarios);
        if (scenarioErrors.Count > 0) return Error("invalid_scenarios", "The scenario list is invalid.", errors: scenarioErrors);

        var result = await impact.AnalyzeAsync(policy, draft, PolicyScenarioValidator.Normalize(scenarios), ct);
        return Results.Ok(result);
    }

    private static IReadOnlyList<PolicyScenario> ScenariosOf(string? json)
    {
        try
        {
            return PolicyScenarioJson.Deserialize(string.IsNullOrWhiteSpace(json) ? "[]" : json);
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static IResult ScenarioBlocked(PolicyMutation result) => Results.Json(new
    {
        error = "request_rejected",
        code = "scenario_blocked",
        message = "A blocking saved scenario failed, so the policy was not saved.",
        errors = result.Errors,
        warnings = result.Warnings,
        scenarioResults = result.ScenarioResults ?? [],
    }, statusCode: StatusCodes.Status422UnprocessableEntity);

    private static IReadOnlyList<PolicyScenario>? ParseScenarios(JsonElement? element)
    {
        if (element is null) return null;
        return PolicyScenarioJson.Parse(element.Value);
    }

    private static async Task<IResult> CreatePolicy(
        CreatePolicyRequest request,
        HttpContext http,
        GatewayDbContext db,
        RegistryService registry,
        PolicyChangeService changes,
        IOptions<GatewaySettings> settings,
        CancellationToken ct)
    {
        if (request.Document is not { ValueKind: JsonValueKind.Object } document)
        {
            return Error("invalid_policy_document", "document must be a JSON object.");
        }
        IReadOnlyList<PolicyScenario>? scenarios;
        try
        {
            scenarios = ParseScenarios(request.Scenarios);
        }
        catch (JsonException)
        {
            return Error("invalid_scenarios", "scenarios must be an array of scenario objects.");
        }
        var draft = new PolicyDraft(request.Name ?? string.Empty, request.Description, document.GetRawText(), request.ChangeNote, scenarios);
        if (settings.Value.Policy.TwoPersonReview)
        {
            var proposal = await changes.ProposePolicyCreateAsync(draft, AdminId(http), CorrelationId(http), ct);
            if (!proposal.Success || proposal.Change is null) return PolicyChangeFailure(proposal);
            return Results.Json(new PolicyChangeAcceptedResponse(ToPolicyChangeView(proposal.Change), proposal.Warnings, proposal.ScenarioResults), statusCode: StatusCodes.Status202Accepted);
        }
        var result = await registry.CreatePolicyAsync(draft, AdminId(http), ct);
        if (result.ErrorCode == "scenario_blocked") return ScenarioBlocked(result);
        if (!result.Success || result.Policy is null)
        {
            var status = result.ErrorCode == "policy_name_conflict" ? StatusCodes.Status409Conflict : StatusCodes.Status400BadRequest;
            return Error(result.ErrorCode ?? "invalid_policy", "The policy could not be created.", status, result.Errors, result.Warnings);
        }
        return Results.Json(new PolicyMutationResponse(ToPolicyView(result.Policy, 0), result.Warnings, result.ScenarioResults ?? []), statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> UpdatePolicy(
        string id,
        UpdatePolicyRequest request,
        HttpContext http,
        GatewayDbContext db,
        RegistryService registry,
        PolicyChangeService changes,
        IOptions<GatewaySettings> settings,
        CancellationToken ct)
    {
        if (request.Document is not { ValueKind: JsonValueKind.Object } document)
        {
            return Error("invalid_policy_document", "document must be a JSON object.");
        }
        IReadOnlyList<PolicyScenario>? scenarios;
        try
        {
            scenarios = ParseScenarios(request.Scenarios);
        }
        catch (JsonException)
        {
            return Error("invalid_scenarios", "scenarios must be an array of scenario objects.");
        }
        var draft = new PolicyUpdateDraft(request.ExpectedVersion, request.Description, document.GetRawText(), request.ChangeNote, scenarios);
        if (settings.Value.Policy.TwoPersonReview)
        {
            var proposal = await changes.ProposePolicyUpdateAsync(id, draft, AdminId(http), CorrelationId(http), ct);
            if (!proposal.Success || proposal.Change is null) return PolicyChangeFailure(proposal);
            return Results.Json(new PolicyChangeAcceptedResponse(ToPolicyChangeView(proposal.Change), proposal.Warnings, proposal.ScenarioResults), statusCode: StatusCodes.Status202Accepted);
        }
        var result = await registry.UpdatePolicyAsync(id, draft, AdminId(http), ct);
        if (result.ErrorCode == "scenario_blocked") return ScenarioBlocked(result);
        if (!result.Success || result.Policy is null)
        {
            var status = result.ErrorCode switch
            {
                "not_found" => StatusCodes.Status404NotFound,
                "version_conflict" => StatusCodes.Status409Conflict,
                _ => StatusCodes.Status400BadRequest,
            };
            return Error(result.ErrorCode ?? "invalid_policy", "The policy could not be updated.", status, result.Errors, result.Warnings);
        }
        var count = await db.Agents.AsNoTracking().CountAsync(a => a.PolicyId == id, ct);
        return Results.Ok(new PolicyMutationResponse(ToPolicyView(result.Policy, count), result.Warnings, result.ScenarioResults ?? []));
    }

    private static async Task<IResult> SimulatePolicy(SimulatePolicyRequest request, PolicySimulationService simulator, CancellationToken ct)
    {
        var result = await simulator.SimulateAsync(new PolicySimulationRequest(
            request.AgentId ?? string.Empty,
            request.Tool ?? string.Empty,
            request.Arguments,
            request.UserObjectId,
            request.TenantId,
            request.NowUtc,
            request.Groups), ct);
        return Results.Ok(result);
    }

    private static PolicyView ToPolicyView(PolicyEntity policy, int assignedAgents)
    {
        JsonElement document;
        IReadOnlyList<string> warnings;
        try
        {
            document = JsonElement.Parse(policy.DocumentJson);
            var parsed = PolicyJson.Deserialize(policy.DocumentJson);
            warnings = PolicyValidator.Validate(parsed).Warnings;
        }
        catch (JsonException)
        {
            document = JsonSerializer.SerializeToElement(new { invalid = true });
            warnings = ["Policy document is invalid and will fail closed at execution."];
        }
        return new PolicyView(policy.Id, policy.Name, policy.Description, policy.Version, policy.IsActive, policy.CreatedAt, policy.CreatedBy, policy.UpdatedAt, policy.UpdatedBy, assignedAgents, document, warnings, ScenariosOf(policy.ScenariosJson));
    }

    // ---------------------------------------------------------------- Policy changes (AGW-POL-004)

    private static async Task<IResult> ListPolicyChanges(
        string? status, int? limit, int? offset, PolicyChangeService changes, IOptions<GatewaySettings> settings, CancellationToken ct)
    {
        var filter = (status ?? PolicyChangeStatuses.Pending).Trim().ToLowerInvariant();
        if (filter is not ("all" or PolicyChangeStatuses.Pending or PolicyChangeStatuses.Applied or PolicyChangeStatuses.Rejected or PolicyChangeStatuses.Withdrawn))
        {
            return Error("invalid_status", "status must be pending, applied, rejected, withdrawn or all.");
        }
        var items = await changes.ListAsync(filter, Math.Clamp(limit ?? 100, 1, 200), Math.Max(offset ?? 0, 0), ct);
        return Results.Ok(new PolicyChangeListResponse(settings.Value.Policy.TwoPersonReview, items.Select(ToPolicyChangeView).ToArray()));
    }

    private static async Task<IResult> GetPolicyChange(string id, PolicyChangeService changes, CancellationToken ct)
    {
        var detail = await changes.GetDetailAsync(id, ct);
        if (detail is null) return Error("policy_change_not_found", "Policy change not found.", StatusCodes.Status404NotFound);
        var (change, diff) = detail.Value;
        return Results.Ok(new PolicyChangeDetailView(
            ToPolicyChangeView(change),
            new PolicyChangeDiffView(diff.Identical, diff.Truncated, diff.Added, diff.Removed, diff.Lines)));
    }

    private static async Task<IResult> DecidePolicyChange(
        string id, string decision, PolicyChangeDecisionRequest? request, HttpContext http, PolicyChangeService changes, CancellationToken ct)
    {
        var actor = AdminId(http);
        var correlation = CorrelationId(http);
        var comment = request?.Comment;
        var result = decision switch
        {
            "approve" => await changes.ApproveAsync(id, actor, comment, correlation, ct),
            "reject" => await changes.RejectAsync(id, actor, comment, correlation, ct),
            _ => await changes.WithdrawAsync(id, actor, comment, correlation, ct),
        };
        if (!result.Success || result.Change is null) return PolicyChangeFailure(result);
        return Results.Ok(new PolicyChangeDecisionResponse(true, result.ReasonCode, result.Message, ToPolicyChangeView(result.Change)));
    }

    /// <summary>Refusals of a review step. A blocking scenario failure carries its scenario results, as a direct save does.</summary>
    private static IResult PolicyChangeFailure(PolicyChangeResult result)
    {
        var status = result.ReasonCode switch
        {
            "not_found" or "policy_not_found" => StatusCodes.Status404NotFound,
            "self_approval_forbidden" or "not_proposer" => StatusCodes.Status403Forbidden,
            "scenario_blocked" => StatusCodes.Status422UnprocessableEntity,
            "change_not_pending" or "version_conflict" or "agent_changed" or "agent_revoked" or "policy_name_conflict" => StatusCodes.Status409Conflict,
            _ => StatusCodes.Status400BadRequest,
        };
        if (result.ReasonCode == "scenario_blocked")
        {
            return Results.Json(new
            {
                error = "request_rejected",
                code = "scenario_blocked",
                message = "A blocking saved scenario failed, so the change was not applied.",
                errors = result.Errors,
                warnings = result.Warnings,
                scenarioResults = result.ScenarioResults,
            }, statusCode: status);
        }
        return Error(result.ReasonCode, result.Message, status, result.Errors, result.Warnings);
    }

    private static PolicyChangeView ToPolicyChangeView(PolicyChangeEntity c) => new(
        c.Id, c.Kind, c.Status, c.PolicyId, c.AgentId, c.TargetName, c.BaseVersion, c.AppliedVersion,
        c.ProposedBy, c.ProposedAt, c.DecidedBy, c.DecidedAt, c.DecisionComment, c.ChangeNote);

    private static string CorrelationId(HttpContext http) => http.Request.Headers["X-Correlation-Id"].FirstOrDefault() ?? string.Empty;

    // ---------------------------------------------------------------- Approvals

    private static async Task<IResult> ListApprovals(
        string? status, string? agentId, int? limit, int? offset,
        GatewayDbContext db, TimeProvider timeProvider, CancellationToken ct)
    {
        var now = timeProvider.GetUtcNow();
        var filter = (status ?? "pending").Trim().ToLowerInvariant();
        IQueryable<ApprovalEntity> query = db.Approvals.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(agentId)) query = query.Where(a => a.AgentId == agentId);
        query = filter switch
        {
            "pending" => query.Where(a => a.Status == ApprovalStatus.Pending && a.ExpiresAt > now).OrderBy(a => a.CreatedAt).ThenBy(a => a.Id),
            "history" => query.Where(a => a.Status != ApprovalStatus.Pending && a.Status != ApprovalStatus.Approved).OrderByDescending(a => a.CreatedAt).ThenByDescending(a => a.Id),
            "decided" => query.Where(a => a.Status == ApprovalStatus.Approved && a.ExpiresAt > now).OrderBy(a => a.CreatedAt).ThenBy(a => a.Id),
            "processed" => query.Where(a => a.Status != ApprovalStatus.Pending).OrderByDescending(a => a.CreatedAt).ThenByDescending(a => a.Id),
            _ => query.OrderByDescending(a => a.CreatedAt).ThenByDescending(a => a.Id),
        };
        var take = Math.Clamp(limit ?? 100, 1, 200);
        var skip = Math.Max(offset ?? 0, 0);
        var items = await query.Skip(skip).Take(take).ToListAsync(ct);
        var agentIds = items.Select(a => a.AgentId).Distinct().ToArray();
        var names = await db.Agents.AsNoTracking().Where(a => agentIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, a => a.Name, ct);
        return Results.Ok(items.Select(a => ToApprovalView(a, names.GetValueOrDefault(a.AgentId), now)).ToArray());
    }

    private static async Task<IResult> GetApproval(string id, ApprovalService approvals, GatewayDbContext db, TimeProvider timeProvider, CancellationToken ct)
    {
        var details = await approvals.GetDetailsAsync(id, ct);
        if (details is null) return Error("approval_not_found", "Approval request not found.", StatusCodes.Status404NotFound);
        return Results.Ok(await BuildApprovalDetailAsync(details, db, timeProvider, ct));
    }

    private static async Task<IResult> DecideApproval(
        string id, bool approve, ApprovalDecisionRequest request, HttpContext http, ApprovalService approvals, GatewayDbContext db, TimeProvider timeProvider, CancellationToken ct)
    {
        var adminId = AdminId(http);
        var actorType = (http.Items[GatewayPrincipalContext.ItemKey] as GatewayPrincipal)?.CredentialKind == CredentialKind.EntraApproverToken
            ? "Approver"
            : "Administrator";
        var correlation = http.Request.Headers["X-Correlation-Id"].FirstOrDefault();
        var result = approve
            ? await approvals.ApproveAsync(id, adminId, request.Comment, correlation ?? string.Empty, ct, actorType)
            : await approvals.RejectAsync(id, adminId, request.Comment, correlation ?? string.Empty, ct, actorType);
        if (!result.Success || result.Approval is null)
        {
            var status = result.ReasonCode == "not_found"
                ? StatusCodes.Status404NotFound
                : result.ReasonCode is "self_approval_forbidden" or "distinct_approver_required"
                    ? StatusCodes.Status403Forbidden
                    : StatusCodes.Status409Conflict;
            var existing = result.Approval is null ? null : ToApprovalView(result.Approval, await AgentNameAsync(db, result.Approval.AgentId, ct), timeProvider.GetUtcNow());
            return Results.Json(new ApprovalDecisionResponse(false, result.ReasonCode, result.Message, existing), statusCode: status);
        }
        var view = ToApprovalView(result.Approval, await AgentNameAsync(db, result.Approval.AgentId, ct), timeProvider.GetUtcNow());
        return Results.Ok(new ApprovalDecisionResponse(true, result.ReasonCode, result.Message, view));
    }

    /// <summary>Records the verified outcome of an Indeterminate write (AGW-APR-009). Nothing is executed or retried.</summary>
    private static async Task<IResult> ReconcileApproval(
        string id, ApprovalReconcileRequest request, HttpContext http, ApprovalService approvals, GatewayDbContext db, TimeProvider timeProvider, CancellationToken ct)
    {
        var requested = request.Outcome?.Trim();
        ApprovalReconciliationOutcome outcome;
        if (string.Equals(requested, "confirmedExecuted", StringComparison.OrdinalIgnoreCase)) outcome = ApprovalReconciliationOutcome.ConfirmedExecuted;
        else if (string.Equals(requested, "confirmedNotExecuted", StringComparison.OrdinalIgnoreCase)) outcome = ApprovalReconciliationOutcome.ConfirmedNotExecuted;
        else return Error("invalid_reconciliation_outcome", "Outcome must be confirmedExecuted or confirmedNotExecuted.", StatusCodes.Status400BadRequest);

        var adminId = AdminId(http);
        var actorType = (http.Items[GatewayPrincipalContext.ItemKey] as GatewayPrincipal)?.CredentialKind == CredentialKind.EntraApproverToken
            ? "Approver"
            : "Administrator";
        var correlation = http.Request.Headers["X-Correlation-Id"].FirstOrDefault();
        var result = await approvals.ReconcileAsync(id, adminId, outcome, request.Note, correlation ?? string.Empty, ct, actorType);
        if (!result.Success || result.Approval is null)
        {
            var status = result.ReasonCode switch
            {
                "not_found" => StatusCodes.Status404NotFound,
                "self_reconciliation_forbidden" => StatusCodes.Status403Forbidden,
                "approval_not_indeterminate" => StatusCodes.Status409Conflict,
                _ => StatusCodes.Status400BadRequest,
            };
            var existing = result.Approval is null ? null : ToApprovalView(result.Approval, await AgentNameAsync(db, result.Approval.AgentId, ct), timeProvider.GetUtcNow());
            return Results.Json(new ApprovalDecisionResponse(false, result.ReasonCode, result.Message, existing), statusCode: status);
        }
        var view = ToApprovalView(result.Approval, await AgentNameAsync(db, result.Approval.AgentId, ct), timeProvider.GetUtcNow());
        return Results.Ok(new ApprovalDecisionResponse(true, result.ReasonCode, result.Message, view));
    }

    private static async Task<string?> AgentNameAsync(GatewayDbContext db, string agentId, CancellationToken ct) =>
        await db.Agents.AsNoTracking().Where(a => a.Id == agentId).Select(a => a.Name).FirstOrDefaultAsync(ct);

    private static async Task<ApprovalDetailView> BuildApprovalDetailAsync(ApprovalDetails details, GatewayDbContext db, TimeProvider timeProvider, CancellationToken ct)
    {
        var a = details.Approval;
        var view = ToApprovalView(a, await AgentNameAsync(db, a.AgentId, ct), timeProvider.GetUtcNow());
        try
        {
            var parsed = JsonElement.Parse(details.ArgumentsJson);
            if (parsed.ValueKind == JsonValueKind.Object && parsed.TryGetProperty("_error", out _))
            {
                return new ApprovalDetailView(view, null, "Arguments cannot be decrypted with the current key ring. Reject this request and ask the agent to submit a new one.");
            }
            return new ApprovalDetailView(view, parsed, null);
        }
        catch (JsonException)
        {
            return new ApprovalDetailView(view, null, "Decrypted arguments are not valid JSON. Reject this request.");
        }
    }

    private static ApprovalView ToApprovalView(ApprovalEntity a, string? agentName, DateTimeOffset now) => new(
        a.Id, a.Status, a.AgentId, agentName, a.ToolName, a.ToolVersion, a.TenantId, a.UserObjectId, a.UserPrincipalName,
        a.ClientAppId, a.AuthenticationMode, a.PolicyId, a.PolicyVersion, a.ConnectionId, a.ArgumentsHash,
        a.CreatedAt, a.ExpiresAt, a.Status == ApprovalStatus.Pending && a.ExpiresAt <= now,
        a.DecidedAt, a.DecidedBy, a.DecisionComment, a.ConsumedAt, a.CompletedAt, a.FailureCode,
        a.ReconciledAt, a.ReconciledBy, a.ReconciliationNote,
        a.RequiredApprovals, a.FirstApprovedBy, a.FirstApprovedAt, a.FirstApprovalComment);

    // ---------------------------------------------------------------- Audit

    private static async Task<IResult> QueryAudit(
        string? agentId, string? tool, string? decision, string? outcome, string? correlationId, DateTimeOffset? since, int? limit, int? offset,
        GatewayDbContext db, CancellationToken ct)
    {
        IQueryable<AuditEventEntity> query = db.AuditEvents.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(agentId)) query = query.Where(e => e.AgentId == agentId);
        if (!string.IsNullOrWhiteSpace(tool)) query = query.Where(e => e.ToolName == tool);
        if (!string.IsNullOrWhiteSpace(decision)) query = query.Where(e => e.PolicyDecision == decision);
        if (!string.IsNullOrWhiteSpace(outcome)) query = query.Where(e => e.Outcome == outcome);
        if (!string.IsNullOrWhiteSpace(correlationId)) query = query.Where(e => e.CorrelationId == correlationId);
        if (since.HasValue) query = query.Where(e => e.Timestamp >= since.Value);

        var take = Math.Clamp(limit ?? 50, 1, 200);
        var skip = Math.Max(offset ?? 0, 0);
        var total = await query.CountAsync(ct);
        var items = await query.OrderByDescending(e => e.Timestamp).ThenByDescending(e => e.Id).Skip(skip).Take(take).ToListAsync(ct);
        return Results.Ok(new AuditPageResponse(items.Select(ToAuditView).ToArray(), total, take, skip));
    }

    private const int AuditExportMaxRows = 5000;
    private static readonly JsonSerializerOptions AuditExportJsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Bounded JSON export of audit metadata for operator retention/offline review. This is a
    /// download, not a tamper-proof WORM sink; credentials and tool arguments remain excluded.
    /// </summary>
    private static async Task<IResult> ExportAudit(
        string? agentId, string? tool, string? decision, string? outcome, DateTimeOffset? since, string? format,
        GatewayDbContext db, TimeProvider timeProvider, CancellationToken ct)
    {
        if (format is not null && format is not ("json" or "syslog"))
        {
            return Error("invalid_format", "format must be json or syslog.");
        }
        // Count and rows share one read transaction snapshot so concurrent appends cannot produce
        // inconsistent exported/totalMatching/truncated metadata.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        IQueryable<AuditEventEntity> query = db.AuditEvents.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(agentId)) query = query.Where(e => e.AgentId == agentId);
        if (!string.IsNullOrWhiteSpace(tool)) query = query.Where(e => e.ToolName == tool);
        if (!string.IsNullOrWhiteSpace(decision)) query = query.Where(e => e.PolicyDecision == decision);
        if (!string.IsNullOrWhiteSpace(outcome)) query = query.Where(e => e.Outcome == outcome);
        if (since.HasValue) query = query.Where(e => e.Timestamp >= since.Value);
        var total = await query.CountAsync(ct);
        var items = await query.OrderByDescending(e => e.Timestamp).ThenByDescending(e => e.Id)
            .Take(AuditExportMaxRows).ToListAsync(ct);
        await transaction.CommitAsync(ct);
        var now = timeProvider.GetUtcNow();
        if (string.Equals(format, "syslog", StringComparison.Ordinal))
        {
            var lines = string.Join('\n', items.Select(e => AuditSyslogFormatter.Format(e))) + (items.Count > 0 ? "\n" : "");
            var syslogBytes = System.Text.Encoding.UTF8.GetBytes(lines);
            return Results.File(syslogBytes, "text/plain; charset=utf-8", $"m365-audit-export-{now.ToString("yyyyMMddTHHmmssZ", System.Globalization.CultureInfo.InvariantCulture)}.log");
        }
        var payload = new
        {
            formatVersion = 1,
            exportedAt = now,
            totalMatching = total,
            exported = items.Count,
            truncated = total > items.Count,
            maxRows = AuditExportMaxRows,
            items = items.Select(ToAuditView).ToArray(),
        };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, AuditExportJsonOptions);
        return Results.File(bytes, "application/json", $"m365-audit-export-{now.ToString("yyyyMMddTHHmmssZ", System.Globalization.CultureInfo.InvariantCulture)}.json");
    }

    private const int AuditStreamDefaultPageSize = 500;
    private const int AuditStreamMaxPageSize = 1000;

    /// <summary>
    /// Streams audit metadata as NDJSON (AGW-OBS-007). The first line is a header, each following line is one event in
    /// ascending id order, and the last line is a trailer. Rows are read in keyset pages of at most
    /// <c>pageSize</c>, so memory is bounded by one page however many rows match.
    /// <para>
    /// The cursor is the id of the last event delivered. To resume after an interrupted stream, pass that id as
    /// <c>cursor</c> with the same filters, and the header's <c>through</c> as <c>through</c>. <c>through</c> is the
    /// snapshot bound: rows appended after the export started are not included. A stream without a trailer was cut
    /// short; resume it from the last event line received.
    /// </para>
    /// <para>
    /// Retention (AGW-OBS-004) can archive the oldest events. The header carries <c>archivedThroughId</c> (the newest
    /// archived id, or null) and <c>retainedFromId</c> (the oldest id still present). When the cursor is below
    /// <c>archivedThroughId</c>, a <c>gap</c> line with <c>fromId</c>, <c>throughId</c> and <c>reason</c> <c>archived</c>
    /// follows the header. Gap lines are not filtered: the range is archived whatever the filters are.
    /// </para>
    /// Filters, role checks and redaction are the same as <c>/audit/export</c>, which is unchanged.
    /// </summary>
    private static async Task<IResult> ExportAuditStream(
        string? agentId, string? tool, string? decision, string? outcome, DateTimeOffset? since,
        string? cursor, string? through, string? pageSize,
        GatewayDbContext db, TimeProvider timeProvider, HttpContext http)
    {
        if (!TryParseAuditId(cursor, out var startAfter)) return Error("invalid_cursor", "cursor must be a non-negative audit event id.");
        if (through is not null && !TryParseAuditId(through, out _)) return Error("invalid_through", "through must be a non-negative audit event id.");
        long? requestedThrough = through is null ? null : long.Parse(through, NumberStyles.None, CultureInfo.InvariantCulture);
        if (requestedThrough is { } bound && bound < startAfter) return Error("invalid_cursor", "cursor must not be greater than through.");
        int size;
        if (pageSize is null)
        {
            size = AuditStreamDefaultPageSize;
        }
        else if (!int.TryParse(pageSize, NumberStyles.None, CultureInfo.InvariantCulture, out size) || size < 1 || size > AuditStreamMaxPageSize)
        {
            return Error("invalid_page_size", $"pageSize must be between 1 and {AuditStreamMaxPageSize}.");
        }

        IQueryable<AuditEventEntity> query = db.AuditEvents.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(agentId)) query = query.Where(e => e.AgentId == agentId);
        if (!string.IsNullOrWhiteSpace(tool)) query = query.Where(e => e.ToolName == tool);
        if (!string.IsNullOrWhiteSpace(decision)) query = query.Where(e => e.PolicyDecision == decision);
        if (!string.IsNullOrWhiteSpace(outcome)) query = query.Where(e => e.Outcome == outcome);
        if (since.HasValue) query = query.Where(e => e.Timestamp >= since.Value);

        var snapshot = requestedThrough ?? await db.AuditEvents.MaxAsync(e => (long?)e.Id, http.RequestAborted) ?? 0;
        // Retention (AGW-OBS-004) removes an oldest prefix of events. The header names the bounds; a gap line marks any
        // archived range this cursor would otherwise skip without a trace.
        var archivedThrough = await db.AuditCheckpoints.AsNoTracking()
            .Where(c => c.Kind == AuditCheckpointKinds.Retention)
            .MaxAsync(c => (long?)c.LastEventId, http.RequestAborted);
        var retainedFrom = await db.AuditEvents.AsNoTracking().MinAsync(e => (long?)e.Id, http.RequestAborted);
        var now = timeProvider.GetUtcNow();
        var cancellation = http.RequestAborted;
        var fileName = $"m365-audit-export-{now.ToString("yyyyMMddTHHmmssZ", CultureInfo.InvariantCulture)}.ndjson";

        return Results.Stream(async body =>
        {
            await using var writer = new StreamWriter(body, new System.Text.UTF8Encoding(false), leaveOpen: true) { NewLine = "\n" };
            await WriteAuditLineAsync(writer, new { type = "header", formatVersion = 1, exportedAt = now, order = "id_ascending", cursor = startAfter, through = snapshot, pageSize = size, archivedThroughId = archivedThrough, retainedFromId = retainedFrom }, cancellation);
            if (archivedThrough is { } archived && startAfter < archived)
            {
                var gapThrough = Math.Min(archived, snapshot);
                if (startAfter < gapThrough)
                {
                    await WriteAuditLineAsync(writer, new { type = "gap", fromId = startAfter + 1, throughId = gapThrough, reason = "archived" }, cancellation);
                }
            }
            var last = startAfter;
            var exported = 0;
            while (true)
            {
                var page = await query.Where(e => e.Id > last && e.Id <= snapshot)
                    .OrderBy(e => e.Id).Take(size).ToListAsync(cancellation);
                if (page.Count == 0) break;
                foreach (var entity in page)
                {
                    await WriteAuditLineAsync(writer, new { type = "event", @event = ToAuditView(entity) }, cancellation);
                }
                exported += page.Count;
                last = page[^1].Id;
                await writer.FlushAsync(cancellation);
            }
            await WriteAuditLineAsync(writer, new { type = "trailer", exported, lastId = last, complete = true }, cancellation);
            await writer.FlushAsync(cancellation);
        }, contentType: "application/x-ndjson", fileDownloadName: fileName);
    }

    private static bool TryParseAuditId(string? value, out long id)
    {
        id = 0;
        if (string.IsNullOrEmpty(value)) return value is null;
        return long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out id) && id >= 0;
    }

    private static async Task WriteAuditLineAsync(TextWriter writer, object line, CancellationToken cancellation)
    {
        await writer.WriteLineAsync(JsonSerializer.Serialize(line, AuditExportJsonOptions).AsMemory(), cancellation);
    }

    /// <summary>
    /// Verifies the audit chain. <c>mode=full</c> (the default) checks every checkpoint, archive segment and event.
    /// <c>mode=incremental</c> checks checkpoint signatures and the events after the latest checkpoint only (AGW-OBS-002).
    /// </summary>
    private static async Task<IResult> VerifyAudit(IAuditService audit, string? mode, CancellationToken ct)
    {
        if (mode is not null && mode is not ("full" or "incremental"))
        {
            return Error("invalid_mode", "mode must be full or incremental.");
        }
        var result = mode == "incremental"
            ? await audit.VerifyChainIncrementalAsync(ct)
            : await audit.VerifyChainAsync(ct);
        return Results.Ok(result);
    }

    /// <summary>
    /// Filesystem/certificate metadata check for configured file-backed credentials. Never reads
    /// credential contents into findings and never returns paths or passwords in messages.
    /// </summary>
    public static FindingView? BuildCredentialFileFinding(string connectionName, ConnectionCredentialSettings credentials, DateTimeOffset now)
    {
        var safeName = connectionName.Replace("\r", " ").Replace("\n", " ");
        switch (credentials.Kind)
        {
            case ConnectionCredentialKind.ClientCertificate:
                var certificatePath = credentials.CertificatePath;
                if (string.IsNullOrWhiteSpace(certificatePath)) return null;
                if (!File.Exists(certificatePath))
                {
                    return new FindingView("high", "credential_file_unavailable", $"Credential file unavailable for '{safeName}'", "The configured client certificate file does not exist or cannot be accessed. Application and OBO token acquisition will fail closed.", "Restore the certificate file or update Gateway:ConnectionCredentials with a readable path, then call the connection test.");
                }
                try
                {
                    // Mirror runtime PEM selection; PFX/P12 or unknown extensions are handled by
                    // platform certificate loaders at token acquisition, so only existence and
                    // read access are checked here (PFX parsing would import keys into the host key store).
                    var isPem = certificatePath.EndsWith(".pem", StringComparison.OrdinalIgnoreCase) ||
                                certificatePath.EndsWith(".crt", StringComparison.OrdinalIgnoreCase);
                    if (!isPem)
                    {
                        using var _ = File.OpenRead(certificatePath);
                        return null;
                    }
                    using var certificate = string.IsNullOrEmpty(credentials.CertificatePassword)
                        ? X509Certificate2.CreateFromPemFile(certificatePath)
                        : X509Certificate2.CreateFromEncryptedPemFile(certificatePath, credentials.CertificatePassword);
                    var expires = certificate.NotAfter.ToUniversalTime();
                    var expiresText = expires.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    if (expires <= now.UtcDateTime)
                    {
                        return new FindingView("high", "credential_certificate_expired", $"Client certificate expired for '{safeName}'", $"The configured certificate expired on {expiresText}. Token acquisition will fail closed.", "Upload a renewed certificate, rotate the Entra app credential, and update the configured certificate path before retrying.");
                    }
                    if (expires <= now.AddDays(30).UtcDateTime)
                    {
                        return new FindingView("medium", "credential_certificate_expiring", $"Client certificate expires soon for '{safeName}'", $"The configured certificate expires on {expiresText} (within 30 days).", "Renew and rotate the certificate before it expires; a process restart is required to reload cached MSAL credentials.");
                    }
                    return null;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException or ArgumentException or InvalidOperationException)
                {
                    return new FindingView("high", "credential_file_unavailable", $"Credential file unreadable for '{safeName}'", "The configured client certificate could not be read or parsed (for PEM include both certificate and private key). Token acquisition will fail closed.", "Fix the certificate file configuration, then call the connection test.");
                }
            case ConnectionCredentialKind.ClientAssertionFile:
                var assertionPath = credentials.ClientAssertionFile;
                if (string.IsNullOrWhiteSpace(assertionPath)) return null;
                if (!File.Exists(assertionPath))
                {
                    return new FindingView("high", "credential_file_unavailable", $"Credential file unavailable for '{safeName}'", "The configured client assertion file does not exist or cannot be accessed. Application token acquisition will fail closed.", "Restore the assertion file or update Gateway:ConnectionCredentials with a readable path, then call the connection test.");
                }
                try
                {
                    var info = new FileInfo(assertionPath);
                    if (info.Length is <= 0 or > 16384)
                    {
                        return new FindingView("high", "credential_assertion_unreadable", $"Client assertion unreadable for '{safeName}'", "The configured client assertion file is empty or too large to be a signed assertion JWT.", "Have the credential sidecar write a fresh compact-serialized signed assertion JWT, then call the connection test.");
                    }
                    var parts = File.ReadAllText(assertionPath).Trim().Split('.');
                    if (parts.Length != 3 || parts[1].Length == 0)
                    {
                        return new FindingView("high", "credential_assertion_unreadable", $"Client assertion unreadable for '{safeName}'", "The configured client assertion file is not a compact-serialized JWT with three segments.", "Have the credential sidecar write a fresh signed assertion JWT, then call the connection test.");
                    }
                    var payload = parts[1].Replace('-', '+').Replace('_', '/');
                    payload = payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');
                    using var assertion = JsonDocument.Parse(Convert.FromBase64String(payload));
                    if (assertion.RootElement.ValueKind != JsonValueKind.Object ||
                        !assertion.RootElement.TryGetProperty("exp", out var expElement) ||
                        expElement.ValueKind != JsonValueKind.Number || !expElement.TryGetInt64(out var expSeconds))
                    {
                        return new FindingView("high", "credential_assertion_unreadable", $"Client assertion unreadable for '{safeName}'", "The configured client assertion JWT has no numeric exp claim.", "Have the credential sidecar write a short-lived signed assertion with exp, then call the connection test.");
                    }
                    var expires = DateTimeOffset.FromUnixTimeSeconds(expSeconds);
                    var expiresText = expires.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
                    if (expires <= now)
                    {
                        return new FindingView("high", "credential_assertion_expired", $"Client assertion expired for '{safeName}'", $"The configured client assertion expired at {expiresText}. Token acquisition will fail closed until the file is refreshed.", "Refresh the assertion file from the credential sidecar immediately and call the connection test.");
                    }
                    if (expires <= now.AddSeconds(120))
                    {
                        return new FindingView("medium", "credential_assertion_expiring", $"Client assertion expires soon for '{safeName}'", $"The configured client assertion expires at {expiresText} (within 2 minutes).", "Verify the external credential sidecar refreshes the assertion file before expiry; the gateway re-reads it for each uncached token request and does not mint assertions itself.");
                    }
                    return null;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException or JsonException or ArgumentException or InvalidOperationException)
                {
                    return new FindingView("high", "credential_assertion_unreadable", $"Client assertion unreadable for '{safeName}'", "The configured client assertion could not be read as a base64url JSON payload. Token acquisition will fail closed.", "Have the credential sidecar write a fresh signed assertion JWT, then call the connection test.");
                }
            case ConnectionCredentialKind.ClientSecret:
                if (string.IsNullOrWhiteSpace(credentials.ClientSecretReference)) return null;
                try
                {
                    // Resolved only to learn whether it can be read now. The value is discarded here and never returned.
                    _ = credentials.ResolveClientSecret();
                    return null;
                }
                catch (ClientSecretReferenceException ex)
                {
                    return new FindingView("high", ex.Code, $"Client secret reference unusable for '{safeName}'", ex.Message,
                        "Set the environment variable or file that the reference names, or use a supported reference form. Token acquisition fails closed until the secret resolves.");
                }
            default:
                return null;
        }
    }

    // The redaction boundary is AuditEventRecord, which the SIEM stream also uses (AGW-OBS-003).
    private static AuditEventView ToAuditView(AuditEventEntity e)
    {
        var r = AuditEventRecord.From(e);
        return new AuditEventView(
            r.Id, r.Timestamp, r.CorrelationId, r.RequestId, r.EventType, r.ActorType, r.ActorId, r.AgentId, r.TenantId,
            r.UserObjectId, r.ToolName, r.Operation, r.AuthenticationMode, r.PolicyId, r.PolicyVersion, r.PolicyDecision,
            r.ReasonCode, r.ApprovalId, r.Outcome, r.ErrorCategory, r.LatencyMs, r.Metadata, r.PreviousHash, r.EventHash);
    }

    // ---------------------------------------------------------------- Security & diagnostics

    private static async Task<IResult> GetSecurityOverview(
        HttpContext http,
        IHostEnvironment environment,
        IOptions<GatewaySettings> settings,
        BootstrapAdminProvider bootstrapAdmin,
        IConfiguration configuration,
        GatewayDbContext db,
        IAuditService audit,
        TimeProvider timeProvider,
        CancellationToken ct)
    {
        var now = timeProvider.GetUtcNow();
        var agents = await db.Agents.AsNoTracking().ToListAsync(ct);
        var connections = await db.Connections.AsNoTracking().ToListAsync(ct);
        var policies = await db.Policies.AsNoTracking().ToDictionaryAsync(p => p.Id, ct);
        var connectionsById = connections.ToDictionary(c => c.Id);
        var chain = await audit.VerifyChainAsync(ct);
        var findings = new List<FindingView>();

        if (!chain.Valid)
        {
            findings.Add(new FindingView("critical", "audit_chain_invalid", "Audit hash chain verification failed", chain.Summary + $" First broken event: {chain.FirstBrokenEventId?.ToString(CultureInfo.InvariantCulture) ?? "unknown"}.", "Stop tool execution, preserve the database, and investigate audit tampering or corruption immediately."));
        }
        if (environment.IsProduction() && connections.Any(c => c.Provider == "mock" && c.Status == ConnectionStatus.Active))
        {
            findings.Add(new FindingView("high", "mock_connection_in_production", "Synthetic mock connection active in Production", "Production contains an active mock connection. Synthetic data could be confused with live Microsoft 365 data.", "Disable mock connections in Production and investigate how the environment was seeded or configured."));
        } else if (connections.Any(c => c.Provider == "mock" && c.Status == ConnectionStatus.Active))
        {
            findings.Add(new FindingView("info", "synthetic_demo_active", "Synthetic demo data is active", "One or more mock connections are enabled. All mock tool results are labelled synthetic and make no Microsoft 365 calls.", "Expected for local development and evaluation. Do not treat synthetic results as live tenant validation."));
        }
        if (bootstrapAdmin.Enabled && environment.IsProduction())
        {
            findings.Add(new FindingView("high", "bootstrap_admin_production", "Bootstrap administrator credential is active in Production", "A static bootstrap administrator credential is enabled in Production.", "Prefer Entra administrator role tokens and disable bootstrap administrator keys."));
        } else if (bootstrapAdmin.Enabled)
        {
            findings.Add(new FindingView("info", "bootstrap_admin_local", "Local bootstrap administrator key is enabled", "The local operator key is enabled for this non-production deployment. It is not a Microsoft Entra identity.", "Use only in local development or explicitly approved bootstrap scenarios. Switch to Entra administrator role tokens for shared deployments."));
        }
        if (environment.IsProduction() && !settings.Value.AgentKeys.AllowedSourceCidrs.Any(entry => !string.IsNullOrWhiteSpace(entry)))
        {
            findings.Add(new FindingView("low", "agent_key_source_restriction_disabled",
                "Local agent API keys have no source CIDR allowlist",
                "Gateway:AgentKeys:AllowedSourceCidrs is empty. A copied local agent key is accepted from any source address that can reach the gateway.",
                "Where agents use stable egress addresses, configure AllowedSourceCidrs with exact IPv4/IPv6 addresses or CIDR prefixes and keep tokens short-lived."));
        }
        if (environment.IsProduction() && settings.Value.Concurrency.MaxInFlightPerAgent == 0)
        {
            findings.Add(new FindingView("low", "agent_concurrency_limit_disabled",
                "No per-agent in-flight MCP concurrency limit is configured",
                "Gateway:Concurrency:MaxInFlightPerAgent is zero (disabled). One authenticated agent can occupy an unbounded number of concurrent tool executions in this process, contending for database, provider and approval resources.",
                "Set Gateway:Concurrency:MaxInFlightPerAgent to a bounded value (for example 4), monitor ledgers, and use a distributed gateway/limiter for multi-replica deployments."));
        }
        if (environment.IsProduction() && PreviewFeatures.IsEnabled(settings.Value, PreviewFeature.DelegatedOAuth) &&
            !settings.Value.DelegatedOAuth.AllowedUserObjectIds.Any(id => !string.IsNullOrWhiteSpace(id)))
        {
            // AGW-AUTH-007: this finding also reports active Mode A agents whose per-agent list is empty. Those agents
            // inherit the open global list, so they are counted here rather than in a second finding.
            var unassignedDelegatedAgents = agents.Count(a =>
                a.Status == AgentStatus.Active &&
                connectionsById.TryGetValue(a.ConnectionId, out var agentConnection) &&
                agentConnection.Status == ConnectionStatus.Active &&
                agentConnection.Provider == "graph" &&
                agentConnection.AuthenticationMode == AuthenticationMode.Delegated &&
                AgentUserAssignments.IsUnassigned(a.AllowedUserObjectIdsJson));
            var description = "Interactive delegated OAuth is enabled without Gateway:DelegatedOAuth:AllowedUserObjectIds. Any validated user in the connected tenant who completes consent can obtain a delegated session for any eligible delegated agent.";
            var remediation = "Configure AllowedUserObjectIds with approved Entra user object IDs where a limited user population is intended, or document an explicit risk acceptance; per-agent user assignments (AllowedUserObjectIds on each agent) narrow access further but do not replace this global list.";
            if (unassignedDelegatedAgents > 0)
            {
                var count = unassignedDelegatedAgents.ToString(CultureInfo.InvariantCulture);
                description += settings.Value.DelegatedOAuth.RequireAgentUserAssignment
                    ? $" {count} active Mode A agent(s) have no per-agent user assignment; Gateway:DelegatedOAuth:RequireAgentUserAssignment refuses sign-in and existing sessions for them."
                    : $" {count} active Mode A agent(s) have no per-agent user assignment, so any validated user who completes consent can start a session for them.";
                remediation += " Assign each Mode A agent an approved user list, or set Gateway:DelegatedOAuth:RequireAgentUserAssignment to refuse agents without one.";
            }
            findings.Add(new FindingView("medium", "delegated_user_allowlist_disabled",
                "Mode A delegated sign-in accepts any validated tenant user",
                description,
                remediation));
        }

        foreach (var connection in connections.Where(c => c.Provider == "graph" && c.Status == ConnectionStatus.Active))
        {
            var credentials = configuration.GetSection($"Gateway:ConnectionCredentials:{connection.Id}").Get<ConnectionCredentialSettings>() ?? new ConnectionCredentialSettings();
            var hasAgents = agents.Any(a => a.ConnectionId == connection.Id && a.Status == AgentStatus.Active);
            if (!credentials.IsConfigured())
            {
                findings.Add(new FindingView(hasAgents ? "high" : "medium", "connection_credential_missing", $"Credential not configured for '{connection.Name}'", "No server-side client credential is configured for this active Graph connection. Agents using it will fail closed.", $"Set Gateway:ConnectionCredentials:{connection.Id} with an explicit Kind and server-managed credential."));
            }
            else
            {
                var credentialFinding = BuildCredentialFileFinding(connection.Name, credentials, now);
                if (credentialFinding is not null) findings.Add(credentialFinding);
            }
            if (connection.AuthenticationMode == AuthenticationMode.Application)
            {
                var exposed = ToolCatalog.All.Where(t => t.RequiredApplicationPermissions.Count > 0).SelectMany(t => t.RequiredApplicationPermissions).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(p => p, StringComparer.Ordinal).ToArray();
                findings.Add(new FindingView("medium", "application_mode_enabled", $"Application-only mode enabled on '{connection.Name}'", $"Application permissions bypass signed-in user scoping by design. Catalog operations that can run app-only expose: {string.Join(", ", exposed)}. Tenant app-role consent is not verified by this page.", "Assign only the app roles needed for explicitly approved jobs, review consent grants in Entra, and keep write tools delegated-only."));
            }
        }

        foreach (var agent in agents.Where(a => a.Status == AgentStatus.Active))
        {
            var connection = connectionsById.GetValueOrDefault(agent.ConnectionId);
            if (connection?.AuthenticationMode == AuthenticationMode.OnBehalfOf && string.IsNullOrWhiteSpace(agent.EntraClientId))
            {
                findings.Add(new FindingView("high", "obo_agent_unbound", $"OBO agent '{agent.Name}' has no Entra client binding", "The agent cannot receive a verified OBO identity without an EntraClientId.", "Edit the agent and bind its Entra client application ID, or revoke it."));
            }
        }

        // Per-key expiry (AGW-AUTH-005). Keys issued before per-key expiry existed have no expiry and are not listed here.
        foreach (var agent in agents.Where(a => a.Status == AgentStatus.Active && a.KeyExpiresAt is not null))
        {
            var keyExpiresAt = agent.KeyExpiresAt!.Value;
            var expiresText = keyExpiresAt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            if (keyExpiresAt <= now)
            {
                findings.Add(new FindingView("medium", "agent_key_expired", $"API key expired for '{agent.Name}'", $"The local API key for this agent expired at {expiresText}. The agent cannot authenticate with it.", "Rotate the agent key and deliver the new key to the agent, or disable the agent if it is no longer needed."));
            }
            else if (keyExpiresAt <= now.AddDays(AgentKeyLifetime.ExpiringSoonDays))
            {
                findings.Add(new FindingView("low", "agent_key_expiring_soon", $"API key expires within 14 days for '{agent.Name}'", $"The local API key for this agent expires at {expiresText}.", "Rotate the agent key before it expires and deliver the replacement to the agent. Rotation issues a new key with a fresh lifetime."));
            }
        }

        foreach (var policy in policies.Values.Where(p => p.IsActive))
        {
            PolicyDocument document;
            try { document = PolicyJson.Deserialize(policy.DocumentJson); }
            catch (JsonException)
            {
                findings.Add(new FindingView("high", "policy_invalid", $"Policy '{policy.Name}' is invalid", "The stored policy document cannot be parsed and will fail closed.", "Fix the policy document and publish a new version."));
                continue;
            }
            var broadWrite = (document.Rules ?? []).Any(r => r.Effect == RuleEffect.Allow &&
                ((r.Tools ?? []).Count == 0 || r.Tools!.Any(p => PolicyToolPatterns.Matches(p, "m365_send_email"))) &&
                ((r.Operations ?? []).Count == 0 || r.Operations!.Contains(ToolOperation.Write)));
            if (broadWrite)
            {
                findings.Add(new FindingView("low", "broad_write_policy", $"Policy '{policy.Name}' allows write operations at the rule level", "Write tools are still mandatory approval-gated, but this policy's allow rules do not narrow write access beyond explicit tool lists.", "Review allowedTools and rule tool patterns; restrict write capabilities to agents that require them."));
            }
        }

        var expiredPending = await db.Approvals.AsNoTracking().CountAsync(a => a.Status == ApprovalStatus.Pending && a.ExpiresAt <= now, ct);
        if (expiredPending > 0)
        {
            findings.Add(new FindingView("low", "approvals_expired_pending", $"{expiredPending} expired approval request(s) still pending", "Expired requests cannot be approved and will be marked Expired by the approval worker.", "No action is required unless this count persists, which may indicate the approval expiry worker is not running."));
        }

        var exposure = new List<PermissionExposureView>();
        foreach (var agent in agents.Where(a => a.Status == AgentStatus.Active))
        {
            var connection = connectionsById.GetValueOrDefault(agent.ConnectionId);
            if (connection is null) continue;
            var allowedTools = ParseStrings(agent.AllowedToolsJson);
            var policy = policies.GetValueOrDefault(agent.PolicyId);
            PolicyDocument? document = null;
            if (policy is not null)
            {
                try { document = PolicyJson.Deserialize(policy.DocumentJson); } catch (JsonException) { }
            }
            var effectiveTools = allowedTools.Where(name => ToolCatalog.TryGet(name, out var tool) &&
                !(connection.UsesSitesSelected && !tool.SupportsSitesSelected) &&
                (document is null || ((document.AllowedTools ?? []).Any(p => PolicyToolPatterns.Matches(p, tool.Name)) && !(document.DeniedTools ?? []).Any(p => PolicyToolPatterns.Matches(p, tool.Name)))))
                .Distinct(StringComparer.Ordinal).OrderBy(t => t, StringComparer.Ordinal).ToArray();
            var delegated = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var application = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var hasWrite = false;
            var hasHighData = false;
            foreach (var name in effectiveTools)
            {
                if (!ToolCatalog.TryGet(name, out var tool)) continue;
                hasWrite |= tool.Operation == ToolOperation.Write;
                hasHighData |= ToolClassification.Rank(tool.DataSensitivity) >= ToolClassification.Rank(DataSensitivity.Confidential);
                foreach (var p in tool.RequiredDelegatedPermissions) delegated.Add(p);
                foreach (var p in tool.RequiredPermissionsFor(AuthenticationMode.Application, connection.UsesSitesSelected)) application.Add(p);
            }
            var risk = connection.AuthenticationMode == AuthenticationMode.Application ? "high" : hasWrite ? "medium" : hasHighData ? "medium" : "low";
            exposure.Add(new PermissionExposureView(agent.Id, agent.Name, connection.AuthenticationMode, connection.Id, risk, effectiveTools, delegated.OrderBy(p => p, StringComparer.Ordinal).ToArray(), application.OrderBy(p => p, StringComparer.Ordinal).ToArray()));
        }

        var credentialHealth = connections.Select(c =>
        {
            if (c.Provider == "mock")
            {
                return new CredentialHealthView(c.Id, c.Name, c.Provider, true, false, "Synthetic connection: no Microsoft credential required.");
            }
            var credentials = configuration.GetSection($"Gateway:ConnectionCredentials:{c.Id}").Get<ConnectionCredentialSettings>() ?? new ConnectionCredentialSettings();
            var configured = credentials.IsConfigured();
            return new CredentialHealthView(c.Id, c.Name, c.Provider, configured, false,
                configured ? $"Server-side credential kind '{credentials.Kind}' is configured. Live connection is not verified by this page." : "No server-side credential is configured. Requests using this connection fail closed.");
        }).OrderBy(c => c.Name, StringComparer.Ordinal).ToArray();

        var counts = findings.GroupBy(f => f.Severity).ToDictionary(g => g.Key, g => g.Count());
        return Results.Ok(new SecurityOverviewView(now, chain.Valid, chain.EventsVerified, chain.Summary, counts, findings, exposure, credentialHealth));
    }

    // AGW-INNO-004: feature gates, catalog permissions and the areas the gateway does not check. No Graph call is made.
    private static IResult GetCapabilityReport(IOptions<GatewaySettings> settings, TimeProvider timeProvider)
    {
        var report = M365Gateway.Infrastructure.Admin.TenantCapabilityReport.Build(settings.Value);
        return Results.Json(new
        {
            generatedAt = timeProvider.GetUtcNow(),
            gates = report.Gates,
            tools = report.Tools,
            notChecked = report.NotChecked,
        });
    }

    private static async Task<IResult> GetSecurityPosture(
        IAuditService audit,
        BootstrapAdminProvider bootstrapAdmin,
        IOptions<GatewaySettings> settings,
        IHostEnvironment environment,
        TimeProvider timeProvider,
        CancellationToken ct)
    {
        var chain = await audit.VerifyChainIncrementalAsync(ct);
        var summary = ZeroTrustPostureReport.Evaluate(
            settings.Value,
            environment.IsProduction(),
            bootstrapAdmin.Enabled,
            chain.Valid,
            timeProvider.GetUtcNow());
        return Results.Ok(summary);
    }

    private sealed record ApprovalDelegateRequest(string DelegateTo, string? Reason = null);

    private static async Task<IResult> DelegateApproval(
        string id,
        ApprovalDelegateRequest request,
        HttpContext http,
        ApprovalService approvals,
        CancellationToken ct)
    {
        var correlationId = http.TraceIdentifier;
        var actorType = (http.Items[GatewayPrincipalContext.ItemKey] as GatewayPrincipal)?.CredentialKind == CredentialKind.EntraApproverToken
            ? "Approver"
            : "Administrator";
        var result = await approvals.DelegateAsync(id, AdminId(http), request.DelegateTo, request.Reason, correlationId, ct, actorType);
        if (!result.Success)
        {
            var status = result.ReasonCode switch
            {
                "not_found" => StatusCodes.Status404NotFound,
                "invalid_delegate" or "self_delegation_forbidden" => StatusCodes.Status400BadRequest,
                _ => StatusCodes.Status409Conflict,
            };
            return Error(result.ReasonCode, result.Message, status);
        }
        return Results.Ok(new { approvalId = id, status = result.ReasonCode, delegatedTo = request.DelegateTo.Trim(), message = result.Message });
    }

    private sealed record TokenInspectRequest(string Token);

    private static IResult InspectToken(
        TokenInspectRequest request,
        IOptions<GatewaySettings> settings,
        TimeProvider timeProvider)
    {
        var report = TokenTroubleshooter.Inspect(request.Token, settings.Value.Entra, timeProvider.GetUtcNow());
        return Results.Ok(report);
    }

    private static IResult GetMcpSelfTest(IOptions<GatewaySettings> settings, TimeProvider timeProvider) =>
        Results.Ok(McpCompatibilitySelfTest.Run(settings.Value, timeProvider.GetUtcNow()));

    private static async Task<IResult> GetAgentRecommendations(
        string id,
        int? days,
        GatewayDbContext db,
        TimeProvider timeProvider,
        CancellationToken ct)
    {
        var report = await LeastPrivilegeAdvisor.AnalyzeAsync(db, id, days ?? 30, timeProvider.GetUtcNow(), ct);
        return report is null ? Error("not_found", "Agent not found.", StatusCodes.Status404NotFound) : Results.Ok(report);
    }

    private static async Task<IResult> GetAuditTimeline(
        string correlationId,
        GatewayDbContext db,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(correlationId))
        {
            return Error("invalid_correlation_id", "correlationId is required.");
        }
        var events = await db.AuditEvents.AsNoTracking()
            .Where(e => e.CorrelationId == correlationId)
            .OrderBy(e => e.Timestamp)
            .ThenBy(e => e.Id)
            .Take(200)
            .ToListAsync(ct);
        if (events.Count == 0)
        {
            return Error("not_found", "No audit events found for this correlation ID.", StatusCodes.Status404NotFound);
        }
        var totalDurationMs = (long)(events[^1].Timestamp - events[0].Timestamp).TotalMilliseconds;
        return Results.Ok(new
        {
            correlationId,
            eventCount = events.Count,
            startedAt = events[0].Timestamp,
            endedAt = events[^1].Timestamp,
            totalDurationMs,
            events = events.Select(ToAuditView).ToArray(),
        });
    }

    private static async Task<IResult> GetWorkIqUsage(
        int? days,
        GatewayDbContext db,
        TimeProvider timeProvider,
        CancellationToken ct)
    {
        var lookback = Math.Clamp(days ?? 30, 1, 365);
        var since = timeProvider.GetUtcNow().AddDays(-lookback);
        var rows = await db.AuditEvents.AsNoTracking()
            .Where(e => e.Timestamp >= since && (e.ToolName == "m365_workiq_ask" || e.ToolName == "m365_workiq_retrieve"))
            .GroupBy(e => new { e.AgentId, e.ToolName, e.Outcome })
            .Select(g => new { g.Key.AgentId, g.Key.ToolName, g.Key.Outcome, count = g.Count() })
            .ToListAsync(ct);

        return Results.Ok(new
        {
            lookbackDays = lookback,
            totalCalls = rows.Sum(r => r.count),
            breakdown = rows,
            billingLinks = new[]
            {
                new { label = "Microsoft 365 Admin Center — Billing overview", url = "https://admin.microsoft.com/#/billoverview" },
                new { label = "Azure Cost Management", url = "https://portal.azure.com/#blade/Microsoft_Azure_CostManagement/Menu/overview" },
            },
            note = "Counts reflect observed gateway tool invocations only; Microsoft 365 billing and licensing charges are authoritative only in Microsoft Admin Center.",
        });
    }

    private static async Task<IResult> GetDiagnostics(
        GatewayDbContext db,
        IPolicyEngine policyEngine,
        BootstrapAdminProvider bootstrapAdmin,
        IOptions<GatewaySettings> settings,
        IHostEnvironment environment,
        IConfiguration configuration,
        TimeProvider timeProvider,
        ApprovalNotificationQueue approvalWebhook,
        CancellationToken ct)
    {
        var now = timeProvider.GetUtcNow();
        var dbHealthy = await db.Database.CanConnectAsync(ct);
        var policyHealth = await policyEngine.CheckHealthAsync(ct);
        var activeDelegatedSessions = await db.DelegatedSessions.AsNoTracking()
            .CountAsync(s => s.RevokedAt == null && s.ExpiresAt > now, ct);
        var connections = await db.Connections.AsNoTracking().OrderBy(c => c.Name).ToListAsync(ct);
        var configuredClients = settings.Value.Entra.AllowedClientIds.Count(c => !string.IsNullOrWhiteSpace(c));
        var graphCredentialsConfigured = connections.Where(c => c.Provider == "graph")
            .Count(c => (configuration.GetSection($"Gateway:ConnectionCredentials:{c.Id}").Get<ConnectionCredentialSettings>() ?? new ConnectionCredentialSettings()).IsConfigured());

        return Results.Json(new
        {
            generatedAt = now,
            version = Version,
            environmentName = environment.EnvironmentName,
            deploymentMode = settings.Value.DeploymentMode,
            dataMode = connections.Any(c => c.Provider == "graph" && c.Status == ConnectionStatus.Active) ? "mixed-or-live-unverified" : "synthetic-demo",
            database = new { healthy = dbHealthy, provider = "sqlite", schemaMode = "migrations", journalMode = "wal" },
            approvalWebhook = approvalWebhook.Snapshot(),
            policyEngine = new { configured = settings.Value.Policy.Engine, active = policyHealth.Engine, healthy = policyHealth.Healthy, summary = policyHealth.Summary },
            mcp = new { endpoint = "/mcp", transport = "Streamable HTTP", mode = "stateless", sdk = "ModelContextProtocol.AspNetCore 2.5.0", legacySseEnabled = false },
            authentication = new
            {
                agentKeys = new { enabled = true, mode = "hashed opaque agent API keys" },
                bootstrapAdmin = new { enabled = bootstrapAdmin.Enabled, source = bootstrapAdmin.Source },
                entraTokenValidation = new
                {
                    configured = !string.IsNullOrWhiteSpace(settings.Value.Entra.GatewayAudience),
                    audienceConfigured = !string.IsNullOrWhiteSpace(settings.Value.Entra.GatewayAudience),
                    allowedClients = configuredClients,
                    allowedTenantsConfigured = settings.Value.Entra.AllowedTenants.Count(t => Guid.TryParse(t, out _)),
                    // Upstream maintainer evidence is reference-only; this deployment has not run live validation.
                    liveValidationPerformed = false,
                    referenceLiveValidationRecorded = true,
                },
                delegatedInteractiveSessions = new
                {
                    implemented = true,
                    enabled = PreviewFeatures.IsEnabled(settings.Value, PreviewFeature.DelegatedOAuth),
                    redirectUriConfigured = Uri.TryCreate(settings.Value.DelegatedOAuth.RedirectUri, UriKind.Absolute, out _),
                    sessionTtlMinutes = settings.Value.DelegatedOAuth.SessionTtlMinutes,
                    activeSessions = activeDelegatedSessions,
                    liveValidationPerformed = false,
                    referenceLiveValidationRecorded = true,
                },
            },
            connections = connections.Select(c => new
            {
                c.Id,
                c.Name,
                c.Provider,
                c.AuthenticationMode,
                status = c.Status.ToString(),
                liveVerified = false,
            }).ToArray(),
            graphCredentialsConfigured,
            telemetry = new { otlpConfigured = !string.IsNullOrWhiteSpace(settings.Value.Telemetry.OtlpEndpoint), serviceName = settings.Value.Telemetry.ServiceName },
            validationMatrix = new[]
            {
                new { capability = "Mock provider (synthetic data)", status = "synthetic-only", evidence = "No Microsoft 365 calls. Every mock response is labelled synthetic." },
                new { capability = "MCP Streamable HTTP, stateless", status = "exercised-by-automated-tests", evidence = "Gateway SDK integration tests use the official MCP C# client. See QUALITY_SCORECARD.md." },
                new { capability = "Policy enforcement (built-in)", status = "exercised-by-automated-tests", evidence = "Deny-by-default, structural invariants, and approval gating are covered by backend tests." },
                new { capability = "OPA/Rego decision point", status = policyHealth.Engine == "opa" && policyHealth.Healthy ? "reachable-fail-closed" : "configured-fail-closed-or-inactive", evidence = "OPA adapter denies on timeout/error/unrecognized output. See policy test scripts." },
                new { capability = "Microsoft Entra token validation", status = "reference-live-validated", evidence = "Reference maintainer run (not this deployment): 2026-12-19 a real client-app user token for the gateway API scope was validated live — OBO mapping, user-token admin 403, tampered-token 401 (docs/LIVE_VALIDATION.md). Signed-token tests cover signature/issuer/audience/lifetime/tenant/client/scope. MFA/CA denial, other tenants, Administrator-role tokens and every deployment remain live-unverified." },
                new { capability = "On-Behalf-Of exchange", status = "reference-live-validated", evidence = "Reference maintainer run (not this deployment): 2026-12-19 MSAL OBO exchange with a real inbound Entra user token completed five delegated Graph reads and one approval-gated self-email; no fallback. Consent-denial, expiry, other tenants and every deployment remain live-unverified." },
                new { capability = "Application permissions", status = "reference-live-validated", evidence = "Reference maintainer runs (not this deployment): 2026-12-19 client-secret app-only Graph access with Graph /.default completed list_sites (5), get_site, and list_drives with granted app roles; a separate client-certificate connection completed list_sites (5) and get_site while list_drives was correctly denied for missing Files.Read.All. ClientAssertionFile completed list_sites (5)/get_site with a short-lived signed assertion; only ManagedIdentity (no Azure endpoint on this host), other tenants and every deployment remain live-unverified." },
                new { capability = "Microsoft Graph live reads/writes", status = "reference-partially-live-validated", evidence = "Reference maintainer runs (not this deployment) on 2026-12-19 exercised all eleven reviewed tools across Mode A, OBO, and application identities: profile, file search, get file metadata, list/get sites, list drives, calendar, list mail metadata, get message metadata, approval-gated Mail.Send, and approval-gated m365_post_teams_message (one synthetic message in a private test channel). Broader Teams workflows (replies/attachments/edits/deletes), other tenants/denial paths and every deployment remain live-unverified." },
                new { capability = "Interactive delegated Mode A OAuth", status = "reference-live-validated", evidence = "Reference maintainer runs (not this deployment): 2026-12-19 authorization-code + PKCE/form_post consent, MSAL code exchange/encrypted cache refresh, least-scope delegated permissions, reads, approval-gated self-email, concurrent refresh, revoke/cache scrub, and a restricted Files.Read+Mail.ReadBasic run and a sixth run posting one approval-gated synthetic Teams channel message with only ChannelMessage.Send (docs/LIVE_VALIDATION.md). Conditional Access/MFA denial, expiry sweep, multi-node, other tenants and every deployment were not exercised live." },
                new { capability = "Work IQ delegated tools", status = "preview", evidence = "m365_workiq_ask and m365_workiq_retrieve are off by default (Gateway:WorkIq:Enabled, Gateway:WorkIqRetrieve:Enabled). Not live-verified; no tenant probe." },
                new { capability = "PostgreSQL / Redis / Kubernetes runtime", status = "not-implemented-or-static-only", evidence = "SQLite and single-node rate limiting are the only runtime-verified persistence/coordination paths. Deployment assets may be static examples." },
            },
        });
    }

    private static async Task<IResult> GetSettings(
        GatewayDbContext db,
        IOptions<GatewaySettings> settings,
        IHostEnvironment environment,
        BootstrapAdminProvider bootstrapAdmin,
        IConfiguration configuration,
        CancellationToken ct)
    {
        var connections = await db.Connections.AsNoTracking().ToListAsync(ct);
        var hasMock = connections.Any(c => c.Provider == "mock" && c.Status == ConnectionStatus.Active);
        var allowedClients = settings.Value.Entra.AllowedClientIds.Count(c => !string.IsNullOrWhiteSpace(c));
        var graphCredentialsConfigured = connections.Where(c => c.Provider == "graph")
            .Count(c => (configuration.GetSection($"Gateway:ConnectionCredentials:{c.Id}").Get<ConnectionCredentialSettings>() ?? new ConnectionCredentialSettings()).IsConfigured());
        return Results.Ok(new
        {
            environmentName = environment.EnvironmentName,
            deploymentMode = settings.Value.DeploymentMode,
            dataMode = hasMock ? "synthetic-demo-enabled" : "live-only-unverified",
            mcpEndpoint = "/mcp",
            adminConsole = "/admin/",
            policy = new { engine = settings.Value.Policy.Engine, opaBaseUrl = settings.Value.Policy.OpaBaseUrl, decisionPath = settings.Value.Policy.OpaDecisionPath, timeoutMs = settings.Value.Policy.OpaTimeoutMilliseconds, twoPersonReview = settings.Value.Policy.TwoPersonReview },
            tokenValidation = new
            {
                audienceConfigured = !string.IsNullOrWhiteSpace(settings.Value.Entra.GatewayAudience),
                apiScope = settings.Value.Entra.ApiScope,
                allowedClientCount = allowedClients,
                allowedTenantCount = settings.Value.Entra.AllowedTenants.Count(t => Guid.TryParse(t, out _)),
                authorityHost = settings.Value.Entra.AuthorityHost,
            },
            bootstrapAdministrator = new { enabled = bootstrapAdmin.Enabled, source = bootstrapAdmin.Source },
            agentKeyLifetime = new
            {
                defaultDays = AgentKeyLifetime.DefaultFor(settings.Value.AgentKeys.MaxAgeDays),
                minDays = AgentKeyLifetime.MinimumDays,
                maxDays = AgentKeyLifetime.EffectiveMaximumFor(settings.Value.AgentKeys.MaxAgeDays),
                globalMaxAgeDays = settings.Value.AgentKeys.MaxAgeDays,
            },
            graphConnections = new { total = connections.Count(c => c.Provider == "graph"), credentialsConfigured = graphCredentialsConfigured },
            telemetry = new { otlpConfigured = !string.IsNullOrWhiteSpace(settings.Value.Telemetry.OtlpEndpoint), serviceName = settings.Value.Telemetry.ServiceName },
            costMetering = new { mode = "not_configured", note = "Gateway request counts are operational observations. Microsoft 365 usage and billing are not queried; no currency cost is estimated or displayed." },
            notes = new[]
            {
                "Runtime settings are environment/configuration-file driven; this console is read-only for security-sensitive settings.",
                "Credentials for Graph connections are never stored in or returned by the admin API. Configure Gateway:ConnectionCredentials:<connectionId> out of band.",
                "Live Microsoft integration status remains unverified until a credentialed tenant validation run is recorded.",
            },
        });
    }

    // ---------------------------------------------------------------- Helpers

    // ---------------------------------------------------------------- Emergency controls

    private static async Task<IResult> GetControls(GatewayControlStateService controls, CancellationToken ct)
    {
        var snapshot = await controls.GetAsync(ct);
        return Results.Ok(ToControlsView(snapshot));
    }

    private static async Task<IResult> UpdateControls(
        GatewayControlsUpdateRequest request,
        HttpContext http,
        RegistryService registry,
        CancellationToken ct)
    {
        if (request.Frozen is not { } frozen || request.ReadOnly is not { } readOnly ||
            request.DisabledTools is not { } disabledTools || request.ExpectedVersion is not { } expectedVersion)
        {
            return Error("validation_error", "frozen, readOnly, disabledTools and expectedVersion are all required.");
        }
        var result = await registry.UpdateGatewayControlsAsync(
            new GatewayControlsDraft(frozen, readOnly, disabledTools, expectedVersion),
            AdminId(http),
            ct);
        if (!result.Success || result.Value is null)
        {
            var status = result.ErrorCode == "version_conflict" ? StatusCodes.Status409Conflict : StatusCodes.Status400BadRequest;
            return Error(result.ErrorCode ?? "validation_failed", "The emergency controls could not be saved.", status, result.Errors);
        }
        return Results.Ok(ToControlsView(result.Value));
    }

    private static GatewayControlsView ToControlsView(GatewayControlSnapshot snapshot) => new(
        snapshot.Frozen,
        snapshot.ReadOnly,
        snapshot.DisabledTools.OrderBy(name => name, StringComparer.Ordinal).ToArray(),
        snapshot.Version,
        snapshot.UpdatedAt,
        snapshot.UpdatedBy,
        ToolCatalog.All
            .OrderBy(tool => tool.Name, StringComparer.Ordinal)
            .Select(tool => new GatewayControlToolView(tool.Name, tool.Title, tool.Operation.ToString().ToLowerInvariant()))
            .ToArray());

    private static IReadOnlyList<string> ParseStrings(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return (JsonSerializer.Deserialize<string[]>(json) ?? []).Where(v => !string.IsNullOrWhiteSpace(v)).ToArray(); }
        catch (JsonException) { return []; }
    }


    private static JsonElement? ParseNullableJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonElement.Parse(json); }
        catch (JsonException) { return null; }
    }
}
