using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Policy;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Policy;
using M365Gateway.Infrastructure.Providers;
using M365Gateway.Infrastructure.Tools;

namespace M365Gateway.Infrastructure.Admin;

public sealed record PolicySimulationRequest(
    string AgentId,
    string ToolName,
    JsonElement? Arguments,
    string? UserObjectId,
    string? TenantId,
    DateTimeOffset? NowUtc,
    /// <summary>Entra group object IDs to evaluate as the caller's groups. Null leaves them unknown (AGW-POL-008).</summary>
    IReadOnlyCollection<string>? UserGroups = null);

public sealed record PolicySimulationResult
{
    public required bool Allowed { get; init; }
    public required string Outcome { get; init; }
    public required string ReasonCode { get; init; }
    public required string Reason { get; init; }
    public string? MatchedRuleId { get; init; }
    public bool RequiresApproval { get; init; }
    public required string Engine { get; init; }
    public string? PolicyId { get; init; }
    public int? PolicyVersion { get; init; }
    public string? AgentId { get; init; }
    public string? ToolName { get; init; }
    public string? AuthenticationMode { get; init; }
    public string? TenantId { get; init; }
    public string? UserObjectId { get; init; }
    public string? ResourceValue { get; init; }
    public IReadOnlyList<string> Errors { get; init; } = [];

    /// <summary>
    /// Guard and rule explanation (AGW-POL-009). Administrator simulation only. Null when the request was refused before
    /// the policy engine ran (for example an inactive agent or a tool the connection cannot use).
    /// </summary>
    public PolicyExplanation? Explanation { get; init; }
}

/// <summary>
/// Everything one evaluation needs, already resolved from the registry. Built by the simulation and by the
/// scenario and impact analysis, so that all three run the same checks in the same order.
/// </summary>
public sealed record PolicyTrial(
    AgentEntity Agent,
    ConnectionEntity Connection,
    string PolicyId,
    string PolicyName,
    int PolicyVersion,
    PolicyDocument Document,
    ToolDefinition Tool,
    string TenantId,
    string UserObjectId,
    JsonElement Arguments,
    DateTimeOffset NowUtc,
    IReadOnlyCollection<string>? UserGroups = null);

/// <summary>Read-only policy simulation with no token acquisition, approval creation, or execution.</summary>
public sealed class PolicySimulationService(
    GatewayDbContext db,
    IPolicyEngine policyEngine,
    TimeProvider timeProvider,
    PolicyDocumentCache documents)
{
    /// <summary>Name of the engine that decides simulations and impact analysis.</summary>
    public string EngineName => policyEngine.Name;

    public async Task<PolicySimulationResult> SimulateAsync(PolicySimulationRequest request, CancellationToken cancellationToken)
    {
        var engineName = policyEngine.Name;
        PolicySimulationResult Error(string code, string message, string outcome = "error") => new()
        {
            Allowed = false,
            Outcome = outcome,
            ReasonCode = code,
            Reason = message,
            Engine = engineName,
            AgentId = request.AgentId,
            ToolName = request.ToolName,
            Errors = [message],
        };

        if (string.IsNullOrWhiteSpace(request.AgentId) || string.IsNullOrWhiteSpace(request.ToolName))
        {
            return Error("invalid_request", "agentId and tool are required.");
        }
        if (!ToolCatalog.TryGet(request.ToolName, out var tool))
        {
            return Error("unknown_tool", "The requested tool does not exist in the catalog.", "invalid_request");
        }

        var agent = await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == request.AgentId, cancellationToken);
        if (agent is null) return Error("agent_not_found", "Agent not found.");
        var connection = await db.Connections.AsNoTracking().FirstOrDefaultAsync(c => c.Id == agent.ConnectionId, cancellationToken);
        if (connection is null) return Error("connection_not_found", "The agent connection was not found.");
        var policy = await db.Policies.AsNoTracking().FirstOrDefaultAsync(p => p.Id == agent.PolicyId, cancellationToken);
        if (policy is null) return Error("policy_not_found", "The assigned policy was not found.");

        PolicyDocument document;
        try
        {
            document = documents.Get(policy);
        }
        catch (JsonException)
        {
            return Error("policy_invalid", "The assigned policy document is invalid.");
        }

        var tenantId = ResolveTenant(request.TenantId, connection);
        var mode = connection.AuthenticationMode;
        var userId = string.IsNullOrWhiteSpace(request.UserObjectId)
            ? UserForMode(mode, connection, tenantId)
            : request.UserObjectId!.Trim();
        var args = request.Arguments is { ValueKind: JsonValueKind.Object } supplied ? supplied : JsonSerializer.SerializeToElement(new { });

        if (request.UserGroups is not null && !request.UserGroups.All(PolicySchema.IsGroupObjectId))
        {
            return Error("invalid_request", "groups must be Entra group object IDs (GUIDs).", "invalid_request");
        }

        var trial = new PolicyTrial(
            agent,
            connection,
            policy.Id,
            policy.Name,
            policy.Version,
            document,
            tool,
            tenantId,
            userId,
            args,
            (request.NowUtc ?? timeProvider.GetUtcNow()).ToUniversalTime(),
            request.UserGroups);
        return await EvaluateTrialAsync(trial, cancellationToken);
    }

    /// <summary>
    /// Runs schema validation, the structural guards, and the policy engine for one resolved trial. Makes no provider call,
    /// writes nothing, and is the only place the simulation, scenarios and impact analysis reach a decision.
    /// </summary>
    public async Task<PolicySimulationResult> EvaluateTrialAsync(PolicyTrial trial, CancellationToken cancellationToken)
    {
        var engineName = policyEngine.Name;
        var agent = trial.Agent;
        var connection = trial.Connection;
        var tool = trial.Tool;
        var mode = connection.AuthenticationMode;
        var tenantId = trial.TenantId;
        var userId = trial.UserObjectId;
        var args = trial.Arguments;

        var schema = JsonSchemaValidation.Validate(tool.InputSchema, args);
        if (!schema.IsValid)
        {
            return new PolicySimulationResult
            {
                Allowed = false,
                Outcome = "invalid_request",
                ReasonCode = "schema_validation_failed",
                Reason = schema.Error ?? "Arguments do not match the tool schema.",
                Engine = engineName,
                PolicyId = trial.PolicyId,
                PolicyVersion = trial.PolicyVersion,
                AgentId = agent.Id,
                ToolName = tool.Name,
                AuthenticationMode = mode.ToString(),
                TenantId = tenantId,
                UserObjectId = userId,
                Errors = [schema.Error ?? "Arguments do not match the tool schema."],
            };
        }

        var resourceValue = tool.ResourceArgument is not null &&
                            args.TryGetProperty(tool.ResourceArgument, out var resourceElement) &&
                            resourceElement.ValueKind == JsonValueKind.String
            ? resourceElement.GetString()
            : null;

        var agentTools = ParseSet(agent.AllowedToolsJson);
        var agentTenants = ParseSet(agent.AllowedTenantsJson);

        PolicySimulationResult Deny(string code, string reason, PolicyExplanation? explanation = null, string? ruleId = null)
        {
            return new PolicySimulationResult
            {
                Allowed = false,
                Outcome = "deny",
                ReasonCode = code,
                Reason = reason,
                Engine = engineName,
                PolicyId = trial.PolicyId,
                PolicyVersion = trial.PolicyVersion,
                AgentId = agent.Id,
                ToolName = tool.Name,
                AuthenticationMode = mode.ToString(),
                TenantId = tenantId,
                UserObjectId = userId,
                ResourceValue = resourceValue,
                MatchedRuleId = ruleId,
                Explanation = explanation,
            };
        }

        if (agent.Status != AgentStatus.Active) return Deny("agent_inactive", "The agent is not active.");
        if (connection.Status != ConnectionStatus.Active) return Deny("connection_unavailable", "The connection is not active.");
        if (!agentTools.Contains(tool.Name)) return Deny("tool_not_assigned_to_agent", "The tool is not enabled for this agent.");
        if (!agentTenants.Contains(tenantId)) return Deny("tenant_not_allowed_by_agent", "The simulated tenant is not enabled for this agent.");
        if (!tool.SupportedAuthenticationModes.Contains(mode)) return Deny("auth_mode_not_supported_by_tool", "The tool does not support the connection's authentication mode.");
        if (connection.UsesSitesSelected && !tool.SupportsSitesSelected) return Deny("tool_not_supported_on_sites_selected_connection", "The connection uses Sites.Selected, which Microsoft documents as unsupported for this tool.");
        if (tool.RequiredPermissionsFor(mode).Count == 0) return Deny("no_permission_contract", "The tool has no permission contract for this authentication mode.");

        var context = new PolicyEvaluationContext
        {
            AgentId = agent.Id,
            AgentAllowedTools = agentTools,
            AgentAllowedTenants = agentTenants,
            PolicyName = trial.PolicyName,
            PolicyVersion = trial.PolicyVersion,
            Policy = trial.Document,
            Tool = tool,
            AuthenticationMode = mode,
            TenantId = tenantId,
            UserObjectId = userId,
            ResourceValue = resourceValue,
            NowUtc = trial.NowUtc,
            ConstrainedArguments = ToolConstraintArguments.Extract(tool, args),
            UserGroups = trial.UserGroups,
        };

        PolicyEvaluation evaluation;
        try
        {
            evaluation = await policyEngine.ExplainAsync(context, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            return Deny("policy_evaluation_failed", "Policy evaluation failed closed.");
        }

        var decision = evaluation.Decision;
        if (decision.Outcome == PolicyOutcome.Deny)
        {
            return Deny(decision.ReasonCode, decision.Reason, evaluation.Explanation, decision.MatchedRuleId);
        }

        var approvalNeeded = PolicyApprovalRules.RequiresHumanApproval(tool, decision.Outcome);
        return new PolicySimulationResult
        {
            Allowed = true,
            Outcome = approvalNeeded ? "require_approval" : "allow",
            ReasonCode = approvalNeeded ? "approval_required" : "allowed",
            Reason = approvalNeeded
                ? $"Policy allows this request; human approval is mandatory before execution. {decision.Reason}"
                : decision.Reason,
            MatchedRuleId = decision.MatchedRuleId,
            RequiresApproval = approvalNeeded,
            Engine = decision.Engine,
            PolicyId = trial.PolicyId,
            PolicyVersion = trial.PolicyVersion,
            AgentId = agent.Id,
            ToolName = tool.Name,
            AuthenticationMode = mode.ToString(),
            TenantId = tenantId,
            UserObjectId = userId,
            ResourceValue = resourceValue,
            Explanation = evaluation.Explanation,
        };
    }

    /// <summary>Tenant used by a simulation: the requested tenant when given, otherwise the connection's tenant.</summary>
    public static string ResolveTenant(string? requestedTenantId, ConnectionEntity connection) =>
        string.IsNullOrWhiteSpace(requestedTenantId) ? connection.TenantId : requestedTenantId!.Trim();

    /// <summary>The user object identifier a connection's mode evaluates for, when the request does not name one.</summary>
    public static string UserForMode(AuthenticationMode mode, ConnectionEntity connection, string tenantId) => mode switch
    {
        AuthenticationMode.MockDelegated => MockIdentity.ResolveUser(tenantId).Id,
        AuthenticationMode.Application => "application:" + connection.Id,
        _ => "simulated-user-0001",
    };

    private static HashSet<string> ParseSet(string? json)
    {
        try
        {
            return (JsonSerializer.Deserialize<string[]>(json ?? "[]") ?? []).ToHashSet(StringComparer.Ordinal);
        }
        catch (JsonException)
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }
    }
}
