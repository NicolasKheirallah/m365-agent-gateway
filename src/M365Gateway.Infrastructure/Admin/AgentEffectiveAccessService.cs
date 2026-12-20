using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Policy;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Policy;
using M365Gateway.Infrastructure.Tools;

namespace M365Gateway.Infrastructure.Admin;

/// <summary>Effective access of one agent: every catalog tool with its assignment, policy decision, approval, permission and blocker.</summary>
public sealed record AgentEffectiveAccessResult(
    string Basis,
    DateTimeOffset EvaluatedAt,
    AgentEffectiveAccessAgent Agent,
    IReadOnlyList<AgentEffectiveAccessTool> Tools);

public sealed record AgentEffectiveAccessAgent(
    string Id,
    string Name,
    AgentStatus Status,
    AuthenticationMode? AuthenticationMode,
    string ConnectionId,
    string? ConnectionName,
    string PolicyId,
    string? PolicyName,
    int? PolicyVersion);

/// <summary>
/// The policy decision for one tool on example arguments. <c>Allowed</c> is null when no decision was made. <c>ArgumentDependent</c>
/// is true when a matching policy rule constrains arguments, so other arguments can produce another decision.
/// </summary>
public sealed record AgentEffectiveAccessPolicy(
    string Outcome,
    bool? Allowed,
    string ReasonCode,
    string Reason,
    string? MatchedRuleId,
    bool ArgumentDependent);

/// <summary>Permission readiness from stored configuration only. It is never "ready" unless the consent was read, and nothing here reads it.</summary>
public sealed record AgentEffectiveAccessPermission(
    string Status,
    string ReasonCode,
    string Reason,
    IReadOnlyList<string> RequiredPermissions);

public sealed record AgentEffectiveAccessBlocker(string Code, string Message);

public sealed record AgentEffectiveAccessTool(
    string Name,
    string Title,
    ToolOperation Operation,
    ToolRisk Risk,
    bool Assigned,
    AgentEffectiveAccessPolicy Policy,
    bool RequiresApproval,
    AgentEffectiveAccessPermission Permission,
    AgentEffectiveAccessBlocker? BlockingReason);

/// <summary>
/// AGW-ADM-005 and AGW-AGT-010: what one agent can actually do, in one read. The policy decision is the same evaluation the
/// policy simulation runs, on each tool's example arguments, and the blocking reason follows the simulation's check order.
/// The read is strictly read-only: it calls no provider, acquires no token, writes nothing and records no audit event.
/// </summary>
public sealed class AgentEffectiveAccessService(
    GatewayDbContext db,
    PolicySimulationService simulator,
    PolicyDocumentCache documents,
    TimeProvider timeProvider)
{
    public const string BasisExampleArguments = "example_arguments";
    public const string ReasonToolNotAssigned = "tool_not_assigned_to_agent";
    public const string ReasonNoExampleArguments = "no_example_arguments";
    public const string ReasonConnectionNotFound = "connection_not_found";
    public const string ReasonPolicyNotFound = "policy_not_found";
    public const string ReasonPolicyInvalid = "policy_invalid";

    /// <summary>The agent's effective access, or null when the agent does not exist.</summary>
    public async Task<AgentEffectiveAccessResult?> GetAsync(string agentId, CancellationToken cancellationToken)
    {
        var agent = await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == agentId, cancellationToken);
        if (agent is null) return null;
        var connection = await db.Connections.AsNoTracking().FirstOrDefaultAsync(c => c.Id == agent.ConnectionId, cancellationToken);
        var policy = await db.Policies.AsNoTracking().FirstOrDefaultAsync(p => p.Id == agent.PolicyId, cancellationToken);
        var now = timeProvider.GetUtcNow();
        var assigned = ParseSet(agent.AllowedToolsJson);

        PolicyDocument? document = null;
        (string Code, string Message)? precheck = null;
        if (connection is null)
        {
            precheck = (ReasonConnectionNotFound, "The agent connection was not found.");
        }
        else if (policy is null)
        {
            precheck = (ReasonPolicyNotFound, "The assigned policy was not found.");
        }
        else
        {
            try
            {
                document = documents.Get(policy);
            }
            catch (JsonException)
            {
                precheck = (ReasonPolicyInvalid, "The assigned policy document is invalid.");
            }
        }

        var tools = new List<AgentEffectiveAccessTool>(ToolCatalog.All.Count);
        foreach (var tool in ToolCatalog.All.OrderBy(t => t.Name, StringComparer.Ordinal))
        {
            var isAssigned = assigned.Contains(tool.Name);
            var requiresApproval = PolicyApprovalRules.RequiresHumanApproval(tool, PolicyOutcome.Allow);
            var permission = connection is null
                ? new AgentEffectiveAccessPermission(ToolReadinessPreflight.StatusUnknown, ReasonConnectionNotFound,
                    "The connection was not found, so readiness is not known.", [])
                : AgentEffectiveAccessReadiness.For(tool, connection);

            if (precheck is not null || document is null || connection is null || policy is null)
            {
                // The simulation refuses before any assignment or policy check; the same reason blocks every tool.
                var (code, message) = precheck ?? (ReasonPolicyInvalid, "The assigned policy document is invalid.");
                tools.Add(new AgentEffectiveAccessTool(tool.Name, tool.Title, tool.Operation, tool.Risk, isAssigned,
                    new AgentEffectiveAccessPolicy("not_evaluated", null, code, message, null, false),
                    requiresApproval, permission, new AgentEffectiveAccessBlocker(code, message)));
                continue;
            }

            var argumentDependent = DependsOnArguments(document, tool);
            var exampleArguments = PolicyImpactService.ExampleArguments(tool);
            if (exampleArguments is null)
            {
                const string noExample = "This tool needs argument values that the catalog does not provide, so the policy decision is not made here. Run a policy simulation with real arguments.";
                tools.Add(new AgentEffectiveAccessTool(tool.Name, tool.Title, tool.Operation, tool.Risk, isAssigned,
                    new AgentEffectiveAccessPolicy("not_evaluated", null, ReasonNoExampleArguments, noExample, null, argumentDependent),
                    requiresApproval, permission,
                    isAssigned ? null : new AgentEffectiveAccessBlocker(ReasonToolNotAssigned, NotAssignedMessage)));
                continue;
            }

            // The trial runs with the tool added to the agent's allowed tools, so the decision is the policy's own. The
            // assignment is then judged separately below. The copy is never saved.
            var probe = new AgentEntity
            {
                Id = agent.Id,
                Name = agent.Name,
                ConnectionId = agent.ConnectionId,
                PolicyId = agent.PolicyId,
                KeyHash = string.Empty,
                KeyPrefix = string.Empty,
                Status = agent.Status,
                AllowedToolsJson = JsonSerializer.Serialize(assigned.Append(tool.Name).Distinct(StringComparer.Ordinal).ToArray()),
                AllowedTenantsJson = agent.AllowedTenantsJson,
            };
            var tenant = PolicySimulationService.ResolveTenant(null, connection);
            var user = PolicySimulationService.UserForMode(connection.AuthenticationMode, connection, tenant);
            var evaluation = await simulator.EvaluateTrialAsync(
                new PolicyTrial(probe, connection, policy.Id, policy.Name, policy.Version, document, tool, tenant, user, exampleArguments.Value, now),
                cancellationToken);

            AgentEffectiveAccessBlocker? blocker;
            if (!isAssigned && evaluation.ReasonCode is "agent_inactive" or "connection_unavailable")
            {
                // The simulation checks the agent and connection status before the assignment.
                blocker = new AgentEffectiveAccessBlocker(evaluation.ReasonCode, evaluation.Reason);
            }
            else if (!isAssigned)
            {
                blocker = new AgentEffectiveAccessBlocker(ReasonToolNotAssigned, NotAssignedMessage);
            }
            else
            {
                blocker = evaluation.Allowed ? null : new AgentEffectiveAccessBlocker(evaluation.ReasonCode, evaluation.Reason);
            }

            tools.Add(new AgentEffectiveAccessTool(tool.Name, tool.Title, tool.Operation, tool.Risk, isAssigned,
                new AgentEffectiveAccessPolicy(evaluation.Outcome, evaluation.Allowed, evaluation.ReasonCode, evaluation.Reason, evaluation.MatchedRuleId, argumentDependent),
                requiresApproval || evaluation.RequiresApproval, permission, blocker));
        }

        var identity = new AgentEffectiveAccessAgent(
            agent.Id,
            agent.Name,
            agent.Status,
            connection?.AuthenticationMode,
            agent.ConnectionId,
            connection?.Name,
            agent.PolicyId,
            policy?.Name,
            policy?.Version);
        return new AgentEffectiveAccessResult(BasisExampleArguments, now, identity, tools);
    }

    private const string NotAssignedMessage = "The tool is not in this agent's allowed tools.";

    /// <summary>
    /// True when a rule that applies to the tool constrains its arguments: an argument constraint, or a resource-prefix condition
    /// on a tool that has a resource argument. A rule with no tool patterns applies to every tool, as the evaluator treats it.
    /// </summary>
    public static bool DependsOnArguments(PolicyDocument document, ToolDefinition tool) =>
        document.Rules.Any(rule => rule is not null
            && (rule.Tools.Count == 0 || rule.Tools.Any(pattern => PolicyToolPatterns.Matches(pattern, tool.Name)))
            && (rule.Constraints is { Count: > 0 } || (tool.ResourceArgument is not null && rule.ResourcePrefixes.Count > 0)));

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

/// <summary>
/// Readiness of one tool for one connection without any provider call. Application roles and delegated consent are read only by
/// the connection test, so for a Graph connection they are reported as unknown. Mock connections are synthetic.
/// </summary>
internal static class AgentEffectiveAccessReadiness
{
    public const string ReasonApplicationRolesNotStored = "application_roles_not_stored";

    public static AgentEffectiveAccessPermission For(ToolDefinition tool, ConnectionEntity connection)
    {
        var mode = connection.AuthenticationMode;
        var required = tool.RequiredPermissionsFor(mode, connection.UsesSitesSelected);
        if (!tool.SupportedAuthenticationModes.Contains(mode))
        {
            return new AgentEffectiveAccessPermission(ToolReadinessPreflight.StatusNotSupported, ToolReadinessPreflight.ReasonAuthModeNotSupported,
                $"This tool is not offered for {mode} connections, so no permission can make it ready on this connection.", []);
        }
        if (connection.Status != ConnectionStatus.Active)
        {
            return Unknown(ToolReadinessPreflight.ReasonConnectionDisabled, "The connection is disabled, so readiness is not known.", required);
        }
        if (connection.Provider == "mock")
        {
            return new AgentEffectiveAccessPermission(ToolReadinessPreflight.StatusSynthetic, ToolReadinessPreflight.ReasonSyntheticProvider,
                "Mock provider is synthetic. Its permissions are simulated, so no Microsoft 365 permission was checked.", required);
        }
        if (mode is AuthenticationMode.OnBehalfOf or AuthenticationMode.Delegated)
        {
            return Unknown(ToolReadinessPreflight.ReasonUserConsentNotVerifiable,
                "Delegated consent is given per signed-in user. It is not stored here, so it cannot be known.", required);
        }
        if (mode != AuthenticationMode.Application)
        {
            return Unknown(ToolReadinessPreflight.ReasonModeNotTestable,
                "This authentication mode cannot be checked without a sign-in, so readiness is unknown.", required);
        }
        if (connection.UsesSitesSelected)
        {
            return tool.SupportsSitesSelected
                ? Unknown(ToolReadinessPreflight.ReasonSitesSelectedGrantsUnverified,
                    "Per-site grants are set in SharePoint Online and are not stored here, so they cannot be known.", required)
                : new AgentEffectiveAccessPermission(ToolReadinessPreflight.StatusNotSupported, ToolReadinessPreflight.ReasonSitesSelectedNotSupported,
                    "This connection uses Sites.Selected, and this tool is not documented to work with it.", []);
        }
        if (tool.RequiredApplicationPermissions.Count == 0)
        {
            return Unknown(ToolReadinessPreflight.ReasonNoApplicationPermissionContract,
                "This tool declares no application permission, so readiness cannot be derived.", required);
        }
        return Unknown(ReasonApplicationRolesNotStored,
            "Granted application roles are read only by the connection test, which acquires a token. This view reads no token, so consent cannot be known here.", required);
    }

    private static AgentEffectiveAccessPermission Unknown(string reasonCode, string reason, IReadOnlyList<string> required) =>
        new(ToolReadinessPreflight.StatusUnknown, reasonCode, reason, required);
}
