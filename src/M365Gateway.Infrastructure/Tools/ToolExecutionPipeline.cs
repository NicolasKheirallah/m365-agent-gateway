using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Identity;
using M365Gateway.Core.Policy;
using M365Gateway.Core.Providers;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Approvals;
using M365Gateway.Infrastructure.Audit;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.Controls;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Lifecycle;
using M365Gateway.Infrastructure.Observability;
using M365Gateway.Infrastructure.Policy;
using M365Gateway.Infrastructure.Providers;
using M365Gateway.Infrastructure.Quotas;
using M365Gateway.Infrastructure.RateLimiting;
using M365Gateway.Infrastructure.Security;

namespace M365Gateway.Infrastructure.Tools;

public interface IToolExecutionPipeline
{
    Task<ToolResultEnvelope> ExecuteAsync(
        GatewayPrincipal principal,
        string toolName,
        JsonElement arguments,
        string? correlationId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<ToolDefinition>> ListVisibleToolsAsync(GatewayPrincipal principal, CancellationToken cancellationToken);
}

/// <summary>
/// The only path allowed to execute a tool. Pipeline stages are deliberately linear and
/// fail closed: authenticate/resolve -> validate tool + schema -> structural authz -> policy
/// -> rate limit -> approval gate -> revalidate permissions/token -> atomic consume -> provider
/// -> validate/sanitize output -> audit -> structured result.
/// </summary>
public sealed class ToolExecutionPipeline(
    GatewayDbContext db,
    IPolicyEngine policyEngine,
    IRateLimiter rateLimiter,
    AgentQuotaService quotas,
    ApprovalService approvals,
    IAuditService audit,
    IOnBehalfOfTokenProvider onBehalfOfTokens,
    IApplicationTokenProvider applicationTokens,
    IDelegatedTokenProvider delegatedTokens,
    IWorkIqOnBehalfOfTokenProvider workIqTokens,
    IProviderRegistry providerRegistry,
    TimeProvider timeProvider,
    IOptions<GatewaySettings> settings,
    GatewayControlStateService controlState,
    PolicyDocumentCache policyDocuments,
    GatewayShutdownCoordinator shutdown,
    GraphCircuitBreaker graphCircuits,
    RegistryCache registryCache,
    ILogger<ToolExecutionPipeline> logger) : IToolExecutionPipeline
{
    public async Task<IReadOnlyList<ToolDefinition>> ListVisibleToolsAsync(GatewayPrincipal principal, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(principal.AgentId) || principal.IsAdministrator) return [];

        GatewayControlSnapshot controls;
        try
        {
            controls = await controlState.GetAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogError("Emergency control state could not be read ({ErrorType}); listing no tools.", ex.GetType().Name);
            return [];
        }
        if (controls.Frozen) return [];

        var registry = await registryCache.GetAsync(db, cancellationToken);
        var agent = registry.AgentById(principal.AgentId);
        if (agent is null || agent.Status != AgentStatus.Active) return [];

        var connection = registry.ConnectionById(agent.ConnectionId);
        var policy = registry.ActivePolicyById(agent.PolicyId);
        if (connection is null || connection.Status != ConnectionStatus.Active || policy is null) return [];

        if (!PrincipalMatchesConnection(principal, agent, connection, out _)) return [];

        PolicyDocument document;
        try
        {
            document = policyDocuments.Get(policy.Id, policy.Version, policy.DocumentJson);
        }
        catch (JsonException)
        {
            return [];
        }

        var agentTools = ParseStringSet(agent.AllowedToolsJson);
        var agentTenants = ParseStringSet(agent.AllowedTenantsJson);
        if (!agentTenants.Contains(connection.TenantId)) return [];
        var allowedPatterns = document.AllowedTools ?? [];
        var deniedPatterns = document.DeniedTools ?? [];
        var mode = connection.AuthenticationMode;
        var result = new List<ToolDefinition>();
        if (!(document.AllowedTenants ?? []).Contains(connection.TenantId)) return [];
        foreach (var tool in ToolCatalog.All)
        {
            if (!agentTools.Contains(tool.Name)) continue;
            if (!PreviewFeatures.IsToolAvailable(settings.Value, tool)) continue;
            if (connection.UsesSitesSelected && !tool.SupportsSitesSelected) continue;
            if (!allowedPatterns.Any(p => PolicyToolPatterns.IsValidPattern(p) && PolicyToolPatterns.Matches(p, tool.Name))) continue;
            if (deniedPatterns.Any(p => PolicyToolPatterns.IsValidPattern(p) && PolicyToolPatterns.Matches(p, tool.Name))) continue;
            if (!(document.AllowedAuthModes ?? []).Contains(mode)) continue;
            if (!tool.SupportedAuthenticationModes.Contains(mode)) continue;
            if (tool.RequiredPermissionsFor(mode).Count == 0) continue;
            if (mode == AuthenticationMode.Delegated &&
                tool.RequiredDelegatedPermissions.Any(p => !principal.Scopes.Contains(p))) continue;
            if (document.RateLimits is null || !document.RateLimits.TryGetValue(tool.RateLimitCategory, out var limit) || limit <= 0) continue;
            var hasPotentialAllowRule = (document.Rules ?? []).Any(r =>
                r.Effect == RuleEffect.Allow &&
                ((r.Tools ?? []).Count == 0 || r.Tools!.Any(p => PolicyToolPatterns.IsValidPattern(p) && PolicyToolPatterns.Matches(p, tool.Name))) &&
                ((r.Operations ?? []).Count == 0 || r.Operations!.Contains(tool.Operation)) &&
                ((r.AuthModes ?? []).Count == 0 || r.AuthModes!.Contains(mode)) &&
                ((r.RiskLevels ?? []).Count == 0 || r.RiskLevels!.Contains(tool.Risk)) &&
                ((r.DataSensitivities ?? []).Count == 0 || r.DataSensitivities!.Contains(tool.DataSensitivity)));
            if (!hasPotentialAllowRule) continue;
            result.Add(tool);
        }
        return result
            .Where(t => !controls.DisabledTools.Contains(t.Name) && !(controls.ReadOnly && t.Operation == ToolOperation.Write))
            .OrderBy(t => t.Name, StringComparer.Ordinal)
            .ToArray();
    }

    public async Task<ToolResultEnvelope> ExecuteAsync(
        GatewayPrincipal principal,
        string toolName,
        JsonElement arguments,
        string? correlationId,
        CancellationToken cancellationToken)
    {
        // Admission (AGW-FND-003). Once shutdown has begun, no new call starts. The lease keeps this call in flight until
        // its outcome is recorded, and its forced-stop token is cancelled when the shutdown deadline passes.
        using var call = shutdown.TryBeginCall();
        if (call is null) return await RefuseDuringShutdownAsync(principal, toolName, correlationId);
        return await ExecuteAdmittedAsync(principal, toolName, arguments, correlationId, cancellationToken, call.ForcedStop);
    }

    /// <summary>Refuses a call that arrives during shutdown. Nothing is evaluated or executed, and the refusal is audited.</summary>
    private async Task<ToolResultEnvelope> RefuseDuringShutdownAsync(GatewayPrincipal principal, string toolName, string? correlationId)
    {
        var requestId = "req_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12));
        var correlation = NormalizeCorrelation(correlationId) ?? requestId;
        long? auditId = null;
        using var auditCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            var entry = await audit.AppendAsync(new AuditDraft
            {
                EventType = "tool.invocation",
                ActorType = string.IsNullOrWhiteSpace(principal.AgentId) ? "Unknown" : "Agent",
                ActorId = principal.AgentId ?? "unauthenticated",
                CorrelationId = correlation,
                RequestId = requestId,
                AgentId = principal.AgentId,
                TenantId = principal.TenantId,
                UserObjectId = principal.UserObjectId,
                ToolName = toolName.Length <= 100 ? toolName : toolName[..100],
                Operation = "tool",
                PolicyDecision = "not_evaluated",
                ReasonCode = "gateway_shutting_down",
                Outcome = "denied",
                ErrorCategory = "gateway_shutting_down",
                Metadata = new Dictionary<string, string>
                {
                    ["dataSource"] = "gateway",
                    ["isSynthetic"] = "false",
                    ["provider"] = "gateway",
                },
            }, auditCts.Token);
            auditId = entry.Id;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogCritical("A tool call refused during shutdown could not be audited ({ErrorType}).", ex.GetType().Name);
        }

        ToolContentTrust? contentTrust = ToolCatalog.TryGet(toolName, out var catalogEntry) ? catalogEntry.ContentTrust : null;
        return new ToolResultEnvelope
        {
            Ok = false,
            Status = ToolResultStatuses.Denied,
            Error = new ToolError(
                "gateway_shutting_down",
                "The gateway is shutting down and accepts no new tool calls. Retry after it restarts. Do not assume the call ran.",
                "gateway_control"),
            Meta = new ToolResultMeta(requestId, "gateway", false, null, 0, correlation, auditId?.ToString(CultureInfo.InvariantCulture), null, null, contentTrust),
        };
    }

    private async Task<ToolResultEnvelope> ExecuteAdmittedAsync(
        GatewayPrincipal principal,
        string toolName,
        JsonElement arguments,
        string? correlationId,
        CancellationToken cancellationToken,
        CancellationToken forcedStop)
    {
        var stopwatch = Stopwatch.StartNew();
        var requestId = "req_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12));
        var correlation = NormalizeCorrelation(correlationId) ?? requestId;
        var now = timeProvider.GetUtcNow();
        var telemetryTool = ToolCatalog.TryGet(toolName, out _) ? toolName : "unknown";
        var providerStarted = false;
        using var activity = GatewayTelemetry.ActivitySource.StartActivity("tool.invocation");
        activity?.SetTag("gateway.request_id", requestId);
        activity?.SetTag("mcp.tool.name", telemetryTool);

        AgentEntity? agent = null;
        ConnectionEntity? connection = null;
        PolicyEntity? policy = null;
        PolicyDocument? document = null;
        AuthenticationMode? authMode = null;
        string? userObjectId = null;
        string? userPrincipalName = null;
        IReadOnlyCollection<string>? userGroups = null;
        string? clientAppId = null;
        string? policyDecision = "not_evaluated";
        string? reasonCode = "not_evaluated";
        string? approvalId = null;
        string? matchedRule = null;
        ProviderCallTrace? providerCall = null;

        ToolResultEnvelope BuildEnvelope(
            string status,
            ToolError? error,
            JsonElement? data,
            ApprovalInfo? approval,
            string dataSource,
            bool isSynthetic,
            string? provider,
            long? auditId)
        {
            var elapsed = Math.Max(0, (long)stopwatch.Elapsed.TotalMilliseconds);
            // The label is the reviewed catalog value for the requested name (AGW-TOOL-004). Unknown names get none.
            ToolContentTrust? contentTrust = ToolCatalog.TryGet(toolName, out var catalogEntry) ? catalogEntry.ContentTrust : null;
            return new ToolResultEnvelope
            {
                Ok = status == ToolResultStatuses.Completed,
                Status = status,
                Data = data,
                Error = error,
                Approval = approval,
                Meta = new ToolResultMeta(
                    requestId,
                    dataSource,
                    isSynthetic,
                    provider,
                    elapsed,
                    correlation,
                    auditId?.ToString(CultureInfo.InvariantCulture),
                    providerCall?.RequestId,
                    providerCall?.ClientRequestId,
                    contentTrust),
            };
        }

        async Task<ToolResultEnvelope> FinishAsync(
            string status,
            ToolError? error,
            JsonElement? data,
            ApprovalInfo? approval,
            string dataSource,
            bool isSynthetic,
            string? provider,
            string outcome,
            bool bestEffortAudit = false)
        {
            var elapsed = Math.Max(0, (long)stopwatch.Elapsed.TotalMilliseconds);
            activity?.SetTag("gateway.outcome", outcome);
            activity?.SetTag("gateway.policy.reason_code", reasonCode);
            activity?.SetTag("gateway.approval.required", approval is not null || approvalId is not null);
            activity?.SetStatus(status == ToolResultStatuses.Completed ? ActivityStatusCode.Ok : ActivityStatusCode.Error, outcome);
            var tags = new TagList
            {
                { "tool", telemetryTool },
                { "status", status },
                { "auth_mode", authMode?.ToString() ?? "none" },
            };
            GatewayTelemetry.ToolInvocations.Add(1, tags);
            GatewayTelemetry.ToolDuration.Record(elapsed, tags);

            long? auditId = null;
            using var terminalAuditCts = (bestEffortAudit || providerStarted)
                ? new CancellationTokenSource(TimeSpan.FromSeconds(10))
                : null;
            var auditToken = terminalAuditCts?.Token ?? cancellationToken;
            try
            {
                var entry = await audit.AppendAsync(new AuditDraft
                {
                    EventType = "tool.invocation",
                    ActorType = string.IsNullOrWhiteSpace(principal.AgentId) ? "Unknown" : "Agent",
                    ActorId = principal.AgentId ?? "unauthenticated",
                    CorrelationId = correlation,
                    RequestId = requestId,
                    AgentId = agent?.Id ?? principal.AgentId,
                    TenantId = connection?.TenantId ?? principal.TenantId,
                    UserObjectId = userObjectId ?? principal.UserObjectId,
                    ToolName = toolName.Length <= 100 ? toolName : toolName[..100],
                    Operation = "tool",
                    AuthenticationMode = authMode?.ToString(),
                    PolicyId = policy?.Id,
                    PolicyVersion = policy?.Version,
                    PolicyDecision = policyDecision,
                    ReasonCode = reasonCode,
                    ApprovalId = approvalId,
                    Outcome = outcome,
                    ErrorCategory = error?.Code,
                    LatencyMs = elapsed,
                    Metadata = new Dictionary<string, string>
                    {
                        ["dataSource"] = dataSource,
                        ["isSynthetic"] = isSynthetic ? "true" : "false",
                        ["provider"] = provider ?? "gateway",
                        ["matchedRule"] = matchedRule ?? string.Empty,
                        ["providerRequestId"] = providerCall?.RequestId ?? string.Empty,
                        ["providerClientRequestId"] = providerCall?.ClientRequestId ?? string.Empty,
                        ["providerAttempts"] = providerCall is null ? string.Empty : providerCall.Attempts.ToString(CultureInfo.InvariantCulture),
                    },
                }, auditToken);
                auditId = entry.Id;
            }
            catch (Exception ex) when (bestEffortAudit || providerStarted)
            {
                logger.LogCritical("Audit append failed after provider execution ({ErrorType}). Manual reconciliation is required.", ex.GetType().Name);
            }

            return BuildEnvelope(status, error, data, approval, dataSource, isSynthetic, provider, auditId);
        }

        async Task<ToolResultEnvelope> DenyAuthContextAsync()
        {
            policyDecision = "not_evaluated";
            reasonCode = "auth_context_mismatch";
            return await FinishAsync(
                ToolResultStatuses.AuthenticationError,
                new ToolError("auth_context_mismatch", "The verified caller identity does not match the agent connection's authentication mode."),
                null, null, "gateway", false, null, "authentication_error");
        }

        async Task<ToolResultEnvelope> DenyPolicyAsync(string reason)
        {
            policyDecision = "deny";
            reasonCode = reason;
            return await FinishAsync(
                ToolResultStatuses.Denied,
                new ToolError("policy_denied", "The operation was denied by gateway policy.", "policy", new Dictionary<string, string> { ["reasonCode"] = reason }),
                null, null, "gateway", false, null, "denied");
        }

        async Task<ToolResultEnvelope> DenyControlAsync(string code, string message, string decision = "not_evaluated")
        {
            policyDecision = decision;
            reasonCode = code;
            return await FinishAsync(
                ToolResultStatuses.Denied,
                new ToolError(code, message, "gateway_control"),
                null, null, "gateway", false, null, "denied");
        }

        // Refusal for an exhausted call budget. The reason is fixed text: no counters or limit values are returned.
        async Task<ToolResultEnvelope> DenyQuotaAsync(AgentQuotaRefusal refusal)
        {
            reasonCode = "quota_exceeded";
            var resetsAt = AgentQuotaPeriods.FormatReset(refusal.ResetsAt);
            return await FinishAsync(
                ToolResultStatuses.RateLimited,
                new ToolError(
                    "quota_exceeded",
                    $"The agent's {refusal.Period} call budget is used up. It resets at {resetsAt}.",
                    "rate_limit",
                    new Dictionary<string, string>
                    {
                        ["quota"] = refusal.Period,
                        ["resetsAt"] = resetsAt,
                        ["retryAfterSeconds"] = AgentQuotaPeriods.RetryAfterSeconds(refusal.ResetsAt, now).ToString(CultureInfo.InvariantCulture),
                    }),
                null, null, "gateway", false, null, "rate_limited");
        }

        async Task<ToolResultEnvelope> DownstreamFailureAsync(string errorCode, string safeMessage, string mode)
        {
            reasonCode = errorCode;
            var status = errorCode switch
            {
                "consent_required" or "permission_denied" or "session_scope_not_granted" => ToolResultStatuses.PermissionDenied,
                "token_timeout" => ToolResultStatuses.Timeout,
                _ => ToolResultStatuses.AuthenticationError,
            };
            var category = mode == "application" ? "application_token" : "delegated_token";
            return await FinishAsync(status, new ToolError(errorCode, safeMessage, category), null, null, "gateway", false, null, status);
        }

        // 1. Principal and registered agent resolution.
        if (string.IsNullOrWhiteSpace(principal.AgentId) || principal.IsAdministrator)
        {
            reasonCode = "agent_principal_required";
            return await FinishAsync(ToolResultStatuses.AuthenticationError, new ToolError("agent_principal_required", "An authenticated agent identity is required."), null, null, "gateway", false, null, "authentication_error");
        }

        // One registry read for the whole late check, so the agent, connection and policy come from the same version.
        var registry = await registryCache.GetAsync(db, cancellationToken);
        agent = registry.AgentById(principal.AgentId);
        if (agent is null || agent.Status != AgentStatus.Active)
        {
            reasonCode = agent is null ? "agent_not_found" : "agent_inactive";
            return await FinishAsync(ToolResultStatuses.AuthenticationError, new ToolError("agent_inactive", "The agent is disabled, revoked, or unknown."), null, null, "gateway", false, null, "authentication_error");
        }

        connection = registry.ConnectionById(agent.ConnectionId);
        if (connection is null || connection.Status != ConnectionStatus.Active)
        {
            reasonCode = "connection_unavailable";
            return await FinishAsync(ToolResultStatuses.Denied, new ToolError("connection_unavailable", "The Microsoft 365 connection is not active."), null, null, "gateway", false, null, "denied");
        }

        policy = registry.ActivePolicyById(agent.PolicyId);
        if (policy is null)
        {
            reasonCode = "policy_unavailable";
            return await FinishAsync(ToolResultStatuses.Denied, new ToolError("policy_unavailable", "The assigned policy is not active."), null, null, "gateway", false, null, "denied");
        }

        try
        {
            document = policyDocuments.Get(policy.Id, policy.Version, policy.DocumentJson);
        }
        catch (JsonException)
        {
            reasonCode = "policy_invalid";
            return await FinishAsync(ToolResultStatuses.Denied, new ToolError("policy_invalid", "The assigned policy could not be evaluated safely."), null, null, "gateway", false, null, "denied");
        }

        var agentTools = ParseStringSet(agent.AllowedToolsJson);
        var agentTenants = ParseStringSet(agent.AllowedTenantsJson);
        authMode = connection.AuthenticationMode;

        // 2. Bind the caller's verified transport identity to the connection's configured mode.
        switch (authMode.Value)
        {
            case AuthenticationMode.MockDelegated:
                if (connection.Provider != "mock" || principal.CredentialKind is not (CredentialKind.AgentApiKey or CredentialKind.AgentAssertion))
                {
                    return await DenyAuthContextAsync();
                }
                var mockUser = MockIdentity.ResolveUser(connection.TenantId);
                userObjectId = mockUser.Id;
                userPrincipalName = mockUser.UserPrincipalName;
                clientAppId = connection.ClientId;
                break;

            case AuthenticationMode.OnBehalfOf:
                if (connection.Provider != "graph" ||
                    principal.CredentialKind != CredentialKind.EntraUserToken ||
                    principal.AuthenticationMode != AuthenticationMode.OnBehalfOf ||
                    principal.AgentId != agent.Id ||
                    !string.Equals(principal.TenantId, connection.TenantId, StringComparison.Ordinal) ||
                    string.IsNullOrEmpty(agent.EntraClientId) ||
                    !string.Equals(agent.EntraClientId, principal.ClientAppId, StringComparison.OrdinalIgnoreCase) ||
                    string.IsNullOrWhiteSpace(principal.IncomingUserAssertion))
                {
                    return await DenyAuthContextAsync();
                }
                userObjectId = principal.UserObjectId ?? string.Empty;
                userPrincipalName = principal.UserPrincipalName;
                clientAppId = principal.ClientAppId;
                // AGW-POL-008: the caller's groups come from this user's validated token, and only from it.
                userGroups = principal.UserGroups;
                break;

            case AuthenticationMode.Application:
                if (connection.Provider != "graph" || principal.CredentialKind is not (CredentialKind.AgentApiKey or CredentialKind.AgentAssertion))
                {
                    // An Entra user token must never be silently upgraded to application identity.
                    return await DenyAuthContextAsync();
                }
                userObjectId = "application:" + connection.Id;
                clientAppId = connection.ClientId;
                break;

            case AuthenticationMode.Delegated:
                if (principal.CredentialKind != CredentialKind.DelegatedSession ||
                    principal.AuthenticationMode != AuthenticationMode.Delegated ||
                    principal.AgentId != agent.Id ||
                    !string.Equals(principal.TenantId, connection.TenantId, StringComparison.Ordinal))
                {
                    return await DenyAuthContextAsync();
                }
                userObjectId = principal.UserObjectId ?? string.Empty;
                userPrincipalName = principal.UserPrincipalName;
                clientAppId = principal.ClientAppId;
                break;

            case AuthenticationMode.WorkIqDelegated:
                // AGW-WIQ-001: a Work IQ call needs an Entra user token from the agent's registered client, on a Work IQ connection.
                // A Graph connection or a Graph principal never matches here, and neither does an API key.
                if (connection.Provider != MsalConnectionTokenService.WorkIqProvider ||
                    principal.CredentialKind != CredentialKind.EntraUserToken ||
                    principal.AuthenticationMode != AuthenticationMode.WorkIqDelegated ||
                    principal.AgentId != agent.Id ||
                    !string.Equals(principal.TenantId, connection.TenantId, StringComparison.Ordinal) ||
                    string.IsNullOrEmpty(agent.EntraClientId) ||
                    !string.Equals(agent.EntraClientId, principal.ClientAppId, StringComparison.OrdinalIgnoreCase) ||
                    string.IsNullOrWhiteSpace(principal.IncomingUserAssertion))
                {
                    return await DenyAuthContextAsync();
                }
                userObjectId = principal.UserObjectId ?? string.Empty;
                userPrincipalName = principal.UserPrincipalName;
                clientAppId = principal.ClientAppId;
                userGroups = principal.UserGroups;
                break;

            default:
                reasonCode = "auth_mode_not_available";
                return await FinishAsync(ToolResultStatuses.AuthenticationError, new ToolError("auth_mode_not_available", "This authentication mode is not available for tool execution."), null, null, "gateway", false, null, "authentication_error");
        }

        // 3. Resolve and validate the tool contract before authorization.
        if (!ToolCatalog.TryGet(toolName, out var tool))
        {
            reasonCode = "unknown_tool";
            return await FinishAsync(ToolResultStatuses.ValidationError, new ToolError("unknown_tool", "The requested tool is not available."), null, null, "gateway", false, null, "validation_error");
        }

        if (arguments.ValueKind != JsonValueKind.Object)
        {
            reasonCode = "invalid_arguments";
            return await FinishAsync(ToolResultStatuses.ValidationError, new ToolError("validation_error", "Tool arguments must be a JSON object."), null, null, "gateway", false, null, "validation_error");
        }

        var schema = JsonSchemaValidation.Validate(tool.InputSchema, arguments);
        if (!schema.IsValid)
        {
            reasonCode = "schema_validation_failed";
            return await FinishAsync(ToolResultStatuses.ValidationError, new ToolError("validation_error", schema.Error ?? "Tool arguments did not match the schema."), null, null, "gateway", false, null, "validation_error");
        }

        // 4. Structural invariants that no policy document or rule can waive.
        // AGW-SPO-005, AGW-SPO-006, AGW-TMO-007: a tool whose preview feature is off is refused before anything is read and
        // before any approval is created. The reason code names the first such feature (AGW-FND-008, PreviewFeatures).
        if (PreviewFeatures.FirstDisabledFeature(settings.Value, tool) is { } disabledFeature)
        {
            return await DenyPolicyAsync(PreviewFeatures.DisabledReasonCode(disabledFeature));
        }
        var unsupportedReason = StructuralDenial(agent, connection, document, tool, agentTools, agentTenants);
        if (unsupportedReason is not null)
        {
            return await DenyPolicyAsync(unsupportedReason);
        }

        string? resourceValue = null;
        if (!string.IsNullOrEmpty(tool.ResourceArgument) &&
            arguments.TryGetProperty(tool.ResourceArgument, out var resourceElement) &&
            resourceElement.ValueKind == JsonValueKind.String)
        {
            resourceValue = resourceElement.GetString();
        }

        // 4b. Emergency controls (AGW-AGT-009, AGW-POL-007). Checked before policy so that a freeze,
        // read-only switch, or tool kill switch holds while the policy engine (OPA) is unavailable.
        async Task<ToolResultEnvelope?> EnforceEmergencyControlsAsync(string decision)
        {
            GatewayControlSnapshot current;
            try
            {
                current = await controlState.GetAsync(cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                logger.LogError("Emergency control state could not be read ({ErrorType}). Refusing the call.", ex.GetType().Name);
                return await DenyControlAsync("gateway_controls_unavailable", "The gateway control state could not be read. The call was refused.", decision);
            }
            var denial = EmergencyControlDenial(current, tool);
            return denial is null ? null : await DenyControlAsync(denial.Value.Code, denial.Value.Message, decision);
        }

        var controlRefusal = await EnforceEmergencyControlsAsync("not_evaluated");
        if (controlRefusal is not null) return controlRefusal;

        // 5. Policy evaluation (deny-by-default contract; OPA or in-process reference engine).
        var evaluationContext = new PolicyEvaluationContext
        {
            AgentId = agent.Id,
            AgentAllowedTools = agentTools,
            AgentAllowedTenants = agentTenants,
            PolicyName = policy.Name,
            PolicyVersion = policy.Version,
            Policy = document,
            Tool = tool,
            AuthenticationMode = authMode.Value,
            TenantId = connection.TenantId,
            UserObjectId = userObjectId!,
            ResourceValue = resourceValue,
            NowUtc = now,
            ConstrainedArguments = ToolConstraintArguments.Extract(tool, arguments),
            UserGroups = userGroups,
        };

        PolicyDecision decision;
        try
        {
            using var policySpan = GatewayTelemetry.ActivitySource.StartActivity("tool.policy");
            policySpan?.SetTag("gateway.policy_engine", policyEngine.Name);
            policySpan?.SetTag("gateway.tool", tool.Name);
            decision = await policyEngine.EvaluateAsync(evaluationContext, cancellationToken);
            policySpan?.SetTag("gateway.policy_outcome", decision.Outcome.ToString().ToLowerInvariant());
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogError("Policy evaluation failed closed ({ErrorType}).", ex.GetType().Name);
            return await DenyPolicyAsync("policy_evaluation_failed");
        }

        matchedRule = decision.MatchedRuleId;
        GatewayTelemetry.PolicyEvaluations.Add(1, new KeyValuePair<string, object?>("engine", policyEngine.Name), new KeyValuePair<string, object?>("outcome", decision.Outcome.ToString().ToLowerInvariant()));
        if (decision.Outcome == PolicyOutcome.Deny)
        {
            return await DenyPolicyAsync(decision.ReasonCode);
        }

        policyDecision = "allow";
        reasonCode = "allowed";

        // 5b. Optional global outbound-recipient exact-domain allowlist, before rate limit and approval creation.
        // Meeting attendees receive invitations, so the same global domain allowlist applies to them (AGW-TMO-006).
        if (tool.Name is "m365_send_email" or "m365_create_meeting" &&
            !EmailRecipientPolicy.AllRecipientsAllowed(arguments, settings.Value.Email.AllowedRecipientDomains, tool.Name == "m365_create_meeting" ? "attendees" : "to"))
        {
            policyDecision = "deny";
            reasonCode = "recipient_domain_not_allowed";
            return await FinishAsync(
                ToolResultStatuses.Denied,
                new ToolError("recipient_domain_not_allowed", "One or more email recipients are outside the domains allowed by gateway policy.", "policy", new Dictionary<string, string> { ["reasonCode"] = reasonCode }),
                null, null, "gateway", false, null, "denied");
        }

        // 5c. Optional Sites.Selected pre-call site allowlist (AGW-SPO-003).
        if (connection.UsesSitesSelected &&
            settings.Value.SharePoint.SelectedSiteIds is { Length: > 0 } allowedSites &&
            arguments.TryGetProperty("site_id", out var siteIdEl) &&
            siteIdEl.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(siteIdEl.GetString()) &&
            !allowedSites.Any(s => string.Equals(s.Trim(), siteIdEl.GetString()!.Trim(), StringComparison.OrdinalIgnoreCase)))
        {
            policyDecision = "deny";
            reasonCode = "site_not_in_selected_allowlist";
            return await FinishAsync(
                ToolResultStatuses.Denied,
                new ToolError("site_not_in_selected_allowlist", "The requested SharePoint site is not in the configured Gateway:SharePoint:SelectedSiteIds allowlist.", "policy", new Dictionary<string, string> { ["reasonCode"] = reasonCode }),
                null, null, "gateway", false, null, "denied");
        }

        // 6. Per-agent/category rate limit. Limits come only from the validated policy document.
        if (!document.RateLimits.TryGetValue(tool.RateLimitCategory, out var perMinute) || perMinute <= 0)
        {
            return await DenyPolicyAsync("rate_limit_not_configured");
        }
        var rate = rateLimiter.Acquire($"{agent.Id}:{tool.RateLimitCategory}", perMinute, now);
        if (!rate.Allowed)
        {
            reasonCode = "rate_limit_exceeded";
            return await FinishAsync(
                ToolResultStatuses.RateLimited,
                new ToolError("rate_limited", $"Rate limit exceeded for category '{tool.RateLimitCategory}'. Retry after {rate.RetryAfterSeconds} seconds.", "rate_limit", new Dictionary<string, string> { ["retryAfterSeconds"] = rate.RetryAfterSeconds.ToString(CultureInfo.InvariantCulture) }),
                null, null, "gateway", false, null, "rate_limited");
        }

        // 6b. Per-agent call budgets (AGW-AGT-005). This read-only check stops an exhausted agent from queueing new
        // approvals. The authoritative, atomic reservation happens immediately before the provider can run (step 9b).
        var quotaLimits = new AgentQuotaLimits(agent.DailyCallQuota, agent.MonthlyCallQuota);
        if (quotaLimits.IsConfigured)
        {
            var quotaCheck = await quotas.CheckAsync(agent.Id, quotaLimits, now, cancellationToken);
            if (!quotaCheck.Allowed)
            {
                return await DenyQuotaAsync(quotaCheck.Refusal!);
            }
        }

        // 7. Approval gate for every write and every tool marked RequiresApproval.
        var provider = providerRegistry.Resolve(connection.Provider);
        if (provider is null)
        {
            reasonCode = "provider_not_configured";
            return await FinishAsync(ToolResultStatuses.ProviderError, new ToolError("provider_not_configured", "No provider implementation is registered for this connection."), null, null, "gateway", false, null, "provider_error");
        }

        // Structural approval (writes, RequiresApproval tools) plus any requireApproval rule that matched.
        var requiresApproval = PolicyApprovalRules.RequiresHumanApproval(tool, decision.Outcome);
        ApprovalEntity? approvedToConsume = null;
        string canonicalJson = string.Empty;
        ApprovalBinding? binding = null;
        // End-to-end deadline budget covering policy, approval, token acquisition and provider call (AGW-FND-010).
        using var deadlineCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadlineCts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(tool.TimeoutSeconds + 15, 10, 150)));
        var budgetToken = deadlineCts.Token;

        if (requiresApproval)
        {
            using var approvalSpan = GatewayTelemetry.ActivitySource.StartActivity("tool.approval");
            approvalSpan?.SetTag("gateway.tool", tool.Name);
            policyDecision = "require_approval";
            var canonical = ApprovalCanonicalizer.Canonicalize(arguments);
            canonicalJson = canonical.Json;
            binding = new ApprovalBinding(
                agent.Id, policy.Id, policy.Version, connection.Id, connection.TenantId, userObjectId!,
                clientAppId!, authMode.Value, tool.Name, tool.Version, canonical.Hash);

            approvedToConsume = await approvals.FindApprovedForExecutionAsync(binding, budgetToken);
            if (approvedToConsume is null)
            {
                ApprovalEntity pending;
                try
                {
                    pending = await approvals.CreatePendingAsync(binding, canonicalJson, document.ApprovalTtlMinutes, correlation, budgetToken, tool.Risk);
                }
                catch (ApprovalCapacityExceededException)
                {
                    reasonCode = "approval_queue_full";
                    return await FinishAsync(
                        ToolResultStatuses.Denied,
                        new ToolError("approval_queue_full", "The pending approval limit for this agent or requesting user has been reached. Resolve or wait for existing approvals to expire before requesting more.", "approval"),
                        null, null, "gateway", false, null, "policy_denied");
                }
                reasonCode = "approval_required";
                approvalId = pending.Id;
                return await FinishAsync(
                    ToolResultStatuses.ApprovalRequired,
                    null, null,
                    new ApprovalInfo(pending.Id, "pending", pending.ExpiresAt, "Human approval is required for the exact operation, arguments, identity, and policy version. Retry the identical call after approval; never mutate arguments."),
                    "gateway", false, null, "approval_required");
            }

            approvalId = approvedToConsume.Id;
            reasonCode = "approval_approved";
        }

        // 8. Downstream token acquisition and effective-permission verification. No fallback mode exists.
        var requiredPermissions = tool.RequiredPermissionsFor(authMode.Value, connection.UsesSitesSelected);
        DownstreamCredential? downstream = null;
        HashSet<string> granted = new(StringComparer.OrdinalIgnoreCase);
        using (var tokenSpan = GatewayTelemetry.ActivitySource.StartActivity("tool.token"))
        {
            tokenSpan?.SetTag("gateway.auth_mode", authMode.Value.ToString());
            switch (authMode.Value)
            {
                case AuthenticationMode.MockDelegated:
                    granted = ParseStringSet(connection.SimulatedDelegatedPermissionsJson);
                    downstream = new DownstreamCredential
                    {
                        AccessToken = "synthetic-no-token",
                        ExpiresOn = timeProvider.GetUtcNow().AddMinutes(5),
                        IsSynthetic = true,
                        GrantedScopes = granted,
                    };
                    break;

                case AuthenticationMode.OnBehalfOf:
                    var obo = await onBehalfOfTokens.ExchangeAsync(connection.Id, principal.IncomingUserAssertion!, requiredPermissions, budgetToken);
                    if (!obo.Success || obo.Credential is null)
                    {
                        return await DownstreamFailureAsync(obo.ErrorCode, obo.SafeMessage, "delegated");
                    }
                    downstream = obo.Credential;
                    granted = downstream.GrantedScopes.ToHashSet(StringComparer.OrdinalIgnoreCase);
                    break;

                case AuthenticationMode.Application:
                    var app = await applicationTokens.AcquireAsync(connection.Id, requiredPermissions, budgetToken);
                    if (!app.Success || app.Credential is null)
                    {
                        return await DownstreamFailureAsync(app.ErrorCode, app.SafeMessage, "application");
                    }
                    downstream = app.Credential;
                    granted = downstream.GrantedRoles.ToHashSet(StringComparer.OrdinalIgnoreCase);
                    break;

                case AuthenticationMode.Delegated:
                    if (principal.CredentialKind != CredentialKind.DelegatedSession || string.IsNullOrWhiteSpace(principal.SessionId))
                    {
                        reasonCode = "delegated_session_unavailable";
                        return await FinishAsync(ToolResultStatuses.AuthenticationError, new ToolError("delegated_session_unavailable", "A valid interactive delegated session is required; no application fallback was attempted."), null, null, "gateway", false, null, "authentication_error");
                    }
                    var delegated = await delegatedTokens.AcquireAsync(connection.Id, principal.SessionId, requiredPermissions, budgetToken);
                    if (!delegated.Success || delegated.Credential is null)
                    {
                        return await DownstreamFailureAsync(delegated.ErrorCode, delegated.SafeMessage, "delegated");
                    }
                    downstream = delegated.Credential;
                    granted = downstream.GrantedScopes.ToHashSet(StringComparer.OrdinalIgnoreCase);
                    break;

                case AuthenticationMode.WorkIqDelegated:
                    // AGW-WIQ-001: the exchange requests only the fixed Work IQ scope. No Graph scope is requested on this path.
                    var workIq = await workIqTokens.ExchangeAsync(connection.Id, principal.IncomingUserAssertion!, budgetToken);
                    if (!workIq.Success || workIq.Credential is null)
                    {
                        return await DownstreamFailureAsync(workIq.ErrorCode, workIq.SafeMessage, "delegated");
                    }
                    downstream = workIq.Credential;
                    granted = downstream.GrantedScopes.ToHashSet(StringComparer.OrdinalIgnoreCase);
                    break;

                default:
                    reasonCode = "auth_mode_not_available";
                    return await FinishAsync(ToolResultStatuses.AuthenticationError, new ToolError("auth_mode_not_available", "This authentication mode is not available for tool execution."), null, null, "gateway", false, null, "authentication_error");
            }
        }

        if (downstream is null || downstream.ExpiresOn <= timeProvider.GetUtcNow())
        {
            return await DownstreamFailureAsync("token_expired", "The downstream token is missing or expired.", authMode == AuthenticationMode.Application ? "application" : "delegated");
        }

        var missingPermissions = requiredPermissions.Where(p => !granted.Contains(p)).ToArray();
        if (missingPermissions.Length > 0)
        {
            var code = authMode == AuthenticationMode.Application ? "insufficient_application_permissions" : "insufficient_permissions";
            reasonCode = code;
            return await FinishAsync(
                ToolResultStatuses.PermissionDenied,
                new ToolError(code, "Microsoft Entra consent for this operation is incomplete.", "consent", new Dictionary<string, string> { ["missingPermissions"] = string.Join(", ", missingPermissions) }),
                null, null, "gateway", false, null, "permission_denied");
        }

        var executionIdentity = new IdentityContext
        {
            RequestId = requestId,
            AgentId = agent.Id,
            ConnectionId = connection.Id,
            TenantId = connection.TenantId,
            UserObjectId = userObjectId!,
            UserPrincipalName = userPrincipalName,
            ClientAppId = clientAppId!,
            AuthenticationMode = authMode.Value,
            DownstreamResource = connection.Provider == "mock" ? "Synthetic Microsoft 365 data"
                : connection.Provider == MsalConnectionTokenService.WorkIqProvider ? "Work IQ MCP"
                : "Microsoft Graph v1.0",
            DownstreamBaseUrl = connection.Provider == "graph" ? connection.GraphBaseUrl : null,
            GrantedPermissions = granted,
            Operation = tool.Name,
            SessionId = principal.SessionId,
            ResourceId = resourceValue,
        };

        // 9a. Re-check the emergency controls. A freeze or disable that landed during token acquisition
        // stops the call here, before any approval is consumed, so the approval stays available.
        var lateControlRefusal = await EnforceEmergencyControlsAsync(requiresApproval ? "require_approval" : "not_evaluated");
        if (lateControlRefusal is not null) return lateControlRefusal;

        // 9a2. Outage breaker for real provider calls (AGW-PERF-005). Checked before the quota is reserved and before the
        // approval is consumed, so a refusal reserves nothing and leaves the approval usable. Step 10 reports the outcome;
        // a permit that ends without a report counts as neutral when this method returns.
        using var circuitPermit = provider.IsSynthetic ? null : graphCircuits.TryAcquire(connection.Id);
        if (circuitPermit is { Allowed: false })
        {
            reasonCode = "graph_circuit_open";
            return await FinishAsync(
                ToolResultStatuses.ProviderError,
                new ToolError(
                    "provider_circuit_open",
                    "Microsoft Graph has failed repeatedly for this connection, so the call was not sent. Retry after the period in retryAfterSeconds.",
                    "provider",
                    new Dictionary<string, string> { ["retryAfterSeconds"] = circuitPermit.RetryAfterSeconds.ToString(CultureInfo.InvariantCulture) }),
                null, null, "gateway", false, provider.ProviderId, "provider_error");
        }

        // 9b. Reserve one call from each configured budget immediately before the provider can run (AGW-AGT-005).
        // Done before the approval is consumed, so a refused call leaves the approval usable.
        var quotaReservedAt = timeProvider.GetUtcNow();
        var quotaReserved = false;
        if (quotaLimits.IsConfigured)
        {
            var reservation = await quotas.ReserveAsync(agent.Id, quotaLimits, quotaReservedAt, cancellationToken);
            if (!reservation.Allowed)
            {
                return await DenyQuotaAsync(reservation.Refusal!);
            }
            quotaReserved = true;
        }

        // 9. Atomically consume the approved operation immediately before the provider call.
        if (approvedToConsume is not null && binding is not null)
        {
            // The shutdown deadline passed before consumption: nothing ran, so the approval stays Approved and is not spent.
            if (forcedStop.IsCancellationRequested)
            {
                if (quotaReserved)
                {
                    await quotas.ReleaseAsync(agent.Id, quotaLimits, quotaReservedAt, CancellationToken.None);
                }
                reasonCode = "gateway_shutdown_deadline";
                return await FinishAsync(
                    ToolResultStatuses.Cancelled,
                    new ToolError("gateway_shutdown_deadline", "The gateway stopped before the approved operation started. It did not run, and the approval remains available."),
                    null, null, "gateway", false, null, "cancelled");
            }
            var consumed = await approvals.TryConsumeAsync(approvedToConsume.Id, binding, cancellationToken);
            if (!consumed)
            {
                if (quotaReserved)
                {
                    await quotas.ReleaseAsync(agent.Id, quotaLimits, quotaReservedAt, CancellationToken.None);
                }
                reasonCode = "approval_not_available";
                policyDecision = "require_approval";
                return await FinishAsync(
                    ToolResultStatuses.Denied,
                    new ToolError("approval_not_available", "The approval is no longer available because it expired, was consumed, or was superseded. Do not retry a completed action."),
                    null, null, "gateway", false, null, "denied");
            }
            reasonCode = "approved_action_executing";
        }

        // 10. Provider execution with a hard per-tool timeout bounded by the end-to-end deadline. No automatic retries.
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(budgetToken, forcedStop);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(tool.TimeoutSeconds, 1, 120)));
        ProviderResult? providerResult;
        providerStarted = true;
        try
        {
            using var providerSpan = GatewayTelemetry.ActivitySource.StartActivity("tool.provider");
            providerSpan?.SetTag("gateway.provider", provider.ProviderId);
            providerSpan?.SetTag("gateway.tool", tool.Name);
            providerResult = await provider.ExecuteAsync(executionIdentity, arguments, downstream, timeoutCts.Token);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await HandleExecutionFailureAsync(markIndeterminate: true, "cancelled");
            reasonCode = "client_cancelled";
            return await FinishAsync(ToolResultStatuses.Cancelled, new ToolError("cancelled", "The tool call was cancelled."), null, null, "gateway", false, provider.ProviderId, "cancelled", bestEffortAudit: approvedToConsume is not null);
        }
        catch (OperationCanceledException) when (forcedStop.IsCancellationRequested)
        {
            // The shutdown deadline cancelled the call (AGW-FND-003). Writes are never retried, and an approved write is
            // recorded Indeterminate, because it may already have reached the provider.
            var uncertainShutdown = tool.Operation == ToolOperation.Write || approvedToConsume is not null;
            await HandleExecutionFailureAsync(markIndeterminate: true, "shutdown_deadline");
            reasonCode = "gateway_shutdown_deadline";
            return await FinishAsync(
                uncertainShutdown ? ToolResultStatuses.Indeterminate : ToolResultStatuses.Cancelled,
                new ToolError("gateway_shutdown_deadline", "The gateway stopped before the operation finished. Writes are never retried; verify the target resource first.", "gateway"),
                null, null, "gateway", false, provider.ProviderId,
                uncertainShutdown ? "indeterminate" : "cancelled",
                bestEffortAudit: approvedToConsume is not null);
        }
        catch (OperationCanceledException)
        {
            circuitPermit?.RecordOutageFailure();
            await HandleExecutionFailureAsync(markIndeterminate: true, "timeout");
            reasonCode = "provider_timeout";
            return await FinishAsync(ToolResultStatuses.Timeout, new ToolError("provider_timeout", "The Microsoft 365 operation timed out. Writes are never retried automatically.", "timeout"), null, null, "gateway", false, provider.ProviderId, "timeout", bestEffortAudit: approvedToConsume is not null);
        }
        catch (ProviderException ex)
        {
            providerCall = ex.CallTrace;
            logger.LogWarning("Provider {Provider} failed for tool {Tool}: {ErrorCode}", provider.ProviderId, tool.Name, ex.Code);
            var uncertain = tool.Operation == ToolOperation.Write && ex.Transient;
            if (GraphCircuitBreaker.IsOutageCode(ex.Code)) circuitPermit?.RecordOutageFailure();
            await HandleExecutionFailureAsync(markIndeterminate: uncertain, ex.Code);
            var (status, errorCode, message) = MapProviderError(ex, tool.Operation == ToolOperation.Write);
            reasonCode = errorCode;
            return await FinishAsync(status, new ToolError(errorCode, message, "provider", RetryAfterDetails(ex)), null, null, "gateway", false, provider.ProviderId, uncertain ? "indeterminate" : "provider_error", bestEffortAudit: approvedToConsume is not null);
        }
        catch (Exception ex)
        {
            logger.LogError("Unexpected provider failure for tool {Tool}: {ErrorType}", tool.Name, ex.GetType().Name);
            var uncertain = tool.Operation == ToolOperation.Write;
            await HandleExecutionFailureAsync(markIndeterminate: uncertain, "internal_provider_error");
            var status = uncertain ? ToolResultStatuses.Indeterminate : ToolResultStatuses.ProviderError;
            reasonCode = "internal_provider_error";
            return await FinishAsync(status, new ToolError("internal_provider_error", uncertain ? "The write may or may not have completed. Do not retry automatically; verify the target resource first." : "The provider failed unexpectedly."), null, null, "gateway", false, provider.ProviderId, uncertain ? "indeterminate" : "provider_error", bestEffortAudit: approvedToConsume is not null);
        }

        // The provider answered, so the outage breaker sees a success. A response that fails validation below is not an outage.
        circuitPermit?.RecordSuccess();

        // 11. Output contract validation, defense-in-depth sanitization, then success commit.
        providerCall = providerResult?.CallTrace;
        JsonElement sanitized;
        try
        {
            if (providerResult is null) throw new ProviderException("invalid_provider_response", "The provider returned no result.");
            if (provider.IsSynthetic != providerResult.IsSynthetic)
            {
                throw new ProviderException("invalid_provider_response", "The provider response provenance did not match the provider identity.");
            }
            JsonSchemaValidation.EnsureValidToolOutput(tool, providerResult.Data);
            sanitized = ResponseSanitizer.Sanitize(providerResult.Data, tool.MaxOutputStringCharacters);
            JsonSchemaValidation.EnsureValidToolOutput(tool, sanitized);
        }
        catch (ProviderException ex)
        {
            logger.LogWarning("Provider response rejected for tool {Tool}: {ErrorCode}", tool.Name, ex.Code);
            // A write already returned from the provider before its response failed validation.
            // The side effect may have landed, so never mark it as a clean failure that invites a retry.
            var uncertainWrite = tool.Operation == ToolOperation.Write;
            await HandleExecutionFailureAsync(markIndeterminate: uncertainWrite, ex.Code);
            reasonCode = ex.Code;
            var status = uncertainWrite ? ToolResultStatuses.Indeterminate : ToolResultStatuses.ProviderError;
            var message = uncertainWrite
                ? "The write provider returned a response that failed validation. The operation may have completed. Do not retry automatically; verify the target resource first."
                : ex.SafeMessage;
            return await FinishAsync(status, new ToolError(ex.Code, message, "provider"), null, null, "gateway", false, provider.ProviderId, uncertainWrite ? "indeterminate" : "provider_error", bestEffortAudit: approvedToConsume is not null);
        }

        policyDecision = requiresApproval ? "require_approval" : "allow";
        reasonCode = approvedToConsume is not null ? "approved_action_completed" : "completed";
        if (approvedToConsume is not null)
        {
            try
            {
                using var completionCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await approvals.MarkCompletedAsync(approvedToConsume, correlation, completionCts.Token);
            }
            catch (Exception ex)
            {
                logger.LogCritical("Approval {ApprovalId} executed but could not be marked complete ({ErrorType}).", approvedToConsume.Id, ex.GetType().Name);
            }
        }

        var durationMs = Math.Max(0, (long)stopwatch.Elapsed.TotalMilliseconds);
        return await FinishAsync(
            ToolResultStatuses.Completed,
            null,
            sanitized,
            null,
            provider.DataSource,
            provider.IsSynthetic,
            provider.ProviderId,
            "completed",
            bestEffortAudit: true);

        async Task HandleExecutionFailureAsync(bool markIndeterminate, string failureCode)
        {
            if (approvedToConsume is null) return;
            try
            {
                // The provider may already have accepted a write. Terminal approval bookkeeping
                // must not be abandoned because the MCP client disconnected/cancelled.
                using var terminalCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await approvals.MarkFailedAsync(approvedToConsume, markIndeterminate ? ApprovalStatus.Indeterminate : ApprovalStatus.Failed, failureCode, correlation, terminalCts.Token);
            }
            catch (Exception ex)
            {
                logger.LogCritical("Approval {ApprovalId} failed after consumption but could not be finalized ({ErrorType}).", approvedToConsume.Id, ex.GetType().Name);
            }
        }
    }

    private static (string Code, string Message)? EmergencyControlDenial(GatewayControlSnapshot controls, ToolDefinition tool)
    {
        if (controls.Frozen)
        {
            return ("gateway_frozen", "The gateway is frozen by an administrator. No tool calls are accepted until the freeze is lifted.");
        }
        if (controls.DisabledTools.Contains(tool.Name))
        {
            return ("tool_disabled", "This tool has been disabled by an administrator.");
        }
        if (controls.ReadOnly && tool.Operation == ToolOperation.Write)
        {
            return ("gateway_read_only", "The gateway is in read-only mode. Write operations are refused.");
        }
        return null;
    }

    private static string? StructuralDenial(
        AgentEntity agent,
        ConnectionEntity connection,
        PolicyDocument document,
        ToolDefinition tool,
        IReadOnlySet<string> agentTools,
        IReadOnlySet<string> agentTenants)
    {
        if (!agentTools.Contains(tool.Name)) return "tool_not_assigned_to_agent";
        if (!agentTenants.Contains(connection.TenantId)) return "tenant_not_allowed_by_agent";
        if (!tool.SupportedAuthenticationModes.Contains(connection.AuthenticationMode)) return "auth_mode_not_supported_by_tool";
        // AGW-SPO-003: site search is documented as unsupported with Sites.Selected, so the tool is refused, not called.
        if (connection.UsesSitesSelected && !tool.SupportsSitesSelected) return "tool_not_supported_on_sites_selected_connection";
        if (tool.RequiredPermissionsFor(connection.AuthenticationMode).Count == 0) return "no_permission_contract";
        if (!(document.AllowedAuthModes ?? []).Contains(connection.AuthenticationMode)) return "auth_mode_not_allowed_by_policy";
        return null;
    }

    private static IReadOnlyDictionary<string, string>? RetryAfterDetails(ProviderException ex) =>
        ex.RetryAfterSeconds is { } seconds
            ? new Dictionary<string, string> { ["retryAfterSeconds"] = seconds.ToString(CultureInfo.InvariantCulture) }
            : null;

    private static (string Status, string Code, string Message) MapProviderError(ProviderException ex, bool writeOperation)
    {
        if (writeOperation && ex.Transient)
        {
            return (ToolResultStatuses.Indeterminate, "write_outcome_indeterminate", "The write may or may not have completed. Do not retry automatically; verify the target resource first.");
        }
        return ex.Code switch
        {
            "invalid_arguments" or "invalid_cursor" or "cursor_expired" => (ToolResultStatuses.ValidationError, ex.Code, ex.SafeMessage),
            "not_found" => (ToolResultStatuses.NotFound, ex.Code, ex.SafeMessage),
            "permission_denied" => (ToolResultStatuses.PermissionDenied, ex.Code, ex.SafeMessage),
            "downstream_authentication_failed" => (ToolResultStatuses.AuthenticationError, ex.Code, ex.SafeMessage),
            "provider_timeout" => (ToolResultStatuses.Timeout, ex.Code, ex.SafeMessage),
            "throttled" or "provider_unavailable" => (ToolResultStatuses.ProviderError, ex.Code, ex.SafeMessage),
            "invalid_provider_response" => (ToolResultStatuses.ProviderError, ex.Code, ex.SafeMessage),
            _ => (ToolResultStatuses.ProviderError, "provider_error", "The provider could not complete the operation."),
        };
    }

    private static bool PrincipalMatchesConnection(GatewayPrincipal principal, AgentEntity agent, ConnectionEntity connection, out AuthenticationMode mode)
    {
        mode = connection.AuthenticationMode;
        return mode switch
        {
            AuthenticationMode.MockDelegated => connection.Provider == "mock" && principal.CredentialKind is CredentialKind.AgentApiKey or CredentialKind.AgentAssertion,
            AuthenticationMode.Application => connection.Provider == "graph" && principal.CredentialKind is CredentialKind.AgentApiKey or CredentialKind.AgentAssertion,
            AuthenticationMode.OnBehalfOf => connection.Provider == "graph" && principal.CredentialKind == CredentialKind.EntraUserToken &&
                principal.AuthenticationMode == AuthenticationMode.OnBehalfOf && principal.AgentId == agent.Id &&
                string.Equals(principal.TenantId, connection.TenantId, StringComparison.Ordinal) &&
                !string.IsNullOrEmpty(agent.EntraClientId) && string.Equals(agent.EntraClientId, principal.ClientAppId, StringComparison.OrdinalIgnoreCase),
            AuthenticationMode.Delegated => connection.Provider == "graph" && principal.CredentialKind == CredentialKind.DelegatedSession &&
                principal.AuthenticationMode == AuthenticationMode.Delegated && principal.AgentId == agent.Id &&
                string.Equals(principal.TenantId, connection.TenantId, StringComparison.Ordinal),
            AuthenticationMode.WorkIqDelegated => connection.Provider == MsalConnectionTokenService.WorkIqProvider &&
                principal.CredentialKind == CredentialKind.EntraUserToken &&
                principal.AuthenticationMode == AuthenticationMode.WorkIqDelegated && principal.AgentId == agent.Id &&
                string.Equals(principal.TenantId, connection.TenantId, StringComparison.Ordinal) &&
                !string.IsNullOrEmpty(agent.EntraClientId) && string.Equals(agent.EntraClientId, principal.ClientAppId, StringComparison.OrdinalIgnoreCase),
            _ => false,
        };
    }

    private static HashSet<string> ParseStringSet(string? json)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(json)) return result;
        try
        {
            var values = JsonSerializer.Deserialize<string[]>(json);
            if (values is not null)
            {
                foreach (var value in values)
                {
                    if (!string.IsNullOrWhiteSpace(value)) result.Add(value);
                }
            }
        }
        catch (JsonException)
        {
            // Corrupt registry data yields an empty set (fail closed).
        }
        return result;
    }

    private static string? NormalizeCorrelation(string? correlationId)
    {
        if (string.IsNullOrWhiteSpace(correlationId)) return null;
        var trimmed = correlationId.Trim();
        if (trimmed.Length is < 8 or > 80) return null;
        return trimmed.All(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.') ? trimmed : null;
    }
}
