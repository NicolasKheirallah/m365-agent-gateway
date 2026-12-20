using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using M365Gateway.Core.Policy;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Policy;
using M365Gateway.Infrastructure.Tools;

namespace M365Gateway.Infrastructure.Admin;

/// <summary>Outcome of one saved scenario. Passed means the outcome (and the reason code, when expected) matched.</summary>
public sealed record PolicyScenarioResult(
    string Name,
    string AgentId,
    string Tool,
    string ExpectedOutcome,
    string? ExpectedReasonCode,
    string ActualOutcome,
    string ActualReasonCode,
    string? MatchedRuleId,
    bool Passed,
    bool Blocking,
    string Reason)
{
    /// <summary>Outcome of the same scenario under the stored policy. Set only by impact analysis.</summary>
    public string? PreviousOutcome { get; init; }
    public string? PreviousReasonCode { get; init; }
}

/// <summary>Identity of the policy a trial is evaluated under.</summary>
public sealed record PolicyIdentity(string Id, string Name, int Version);

public sealed record PolicyImpactOutcome(string Outcome, string ReasonCode, string? MatchedRuleId);

/// <summary>One agent and tool whose decision differs between the stored policy and the draft.</summary>
public sealed record PolicyImpactChange(
    string AgentId,
    string Tool,
    PolicyImpactOutcome Before,
    PolicyImpactOutcome After);

public sealed record PolicyImpactResult(
    string Engine,
    IReadOnlyList<PolicyScenarioResult> Scenarios,
    IReadOnlyList<PolicyImpactChange> Changes,
    int EvaluatedCount,
    int UnchangedCount,
    int SkippedCount,
    int AgentsEvaluated,
    bool Truncated,
    bool WouldBlockSave);

/// <summary>
/// Scenario runs and impact analysis (AGW-POL-005, AGW-INNO-002). Both evaluate through the same trial path as the
/// simulation. The set is finite: the saved scenarios, plus the agents assigned to the policy and the catalog tools
/// each of them may call, capped at <see cref="MaxAgents"/> agents and <see cref="MaxComparisons"/> comparisons.
/// Nothing is written and no provider is called.
/// </summary>
public sealed class PolicyImpactService(
    GatewayDbContext db,
    PolicySimulationService simulator,
    PolicyDocumentCache documents,
    TimeProvider timeProvider)
{
    public const int MaxAgents = 200;
    public const int MaxComparisons = 2000;

    private sealed record Resolved(Data.AgentEntity Agent, Data.ConnectionEntity Connection);

    /// <summary>Runs every scenario against the document, as a save does.</summary>
    public async Task<IReadOnlyList<PolicyScenarioResult>> RunScenariosAsync(
        IReadOnlyList<PolicyScenario> scenarios,
        PolicyDocument document,
        PolicyIdentity identity,
        CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var resolved = new Dictionary<string, Resolved?>(StringComparer.Ordinal);
        var results = new List<PolicyScenarioResult>(scenarios.Count);
        foreach (var scenario in scenarios)
        {
            var (result, _) = await EvaluateScenarioAsync(scenario, document, identity, now, resolved, cancellationToken);
            results.Add(result);
        }
        return results;
    }

    /// <summary>
    /// What saving <paramref name="draft"/> over the stored version of <paramref name="current"/> would change.
    /// <c>Changes</c> compares every assigned agent and tool (example arguments). Saved scenarios are compared
    /// on their own, with their previous outcome, in <c>Scenarios</c>.
    /// </summary>
    public async Task<PolicyImpactResult> AnalyzeAsync(
        PolicyEntity current,
        PolicyDocument draft,
        IReadOnlyList<PolicyScenario> scenarios,
        CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var stored = documents.Get(current);
        var identity = new PolicyIdentity(current.Id, current.Name, current.Version);
        var resolved = new Dictionary<string, Resolved?>(StringComparer.Ordinal);
        var changes = new List<PolicyImpactChange>();
        var evaluated = 0;
        var skipped = 0;
        var truncated = false;

        var scenarioResults = new List<PolicyScenarioResult>(scenarios.Count);
        foreach (var scenario in scenarios)
        {
            var (after, _) = await EvaluateScenarioAsync(scenario, draft, identity, now, resolved, cancellationToken);
            var (previous, _) = await EvaluateScenarioAsync(scenario, stored, identity, now, resolved, cancellationToken);
            scenarioResults.Add(after with { PreviousOutcome = previous.ActualOutcome, PreviousReasonCode = previous.ActualReasonCode });
        }

        var agents = await db.Agents.AsNoTracking()
            .Where(a => a.PolicyId == current.Id)
            .OrderBy(a => a.Id)
            .Take(MaxAgents + 1)
            .ToListAsync(cancellationToken);
        if (agents.Count > MaxAgents)
        {
            truncated = true;
            agents = agents.Take(MaxAgents).ToList();
        }

        var agentsEvaluated = 0;
        foreach (var agent in agents)
        {
            var entry = await ResolveAsync(agent.Id, resolved, cancellationToken);
            if (entry is null) continue;
            agentsEvaluated++;

            var assigned = AssignedTools(agent);
            foreach (var tool in ToolCatalog.All.Where(t => assigned.Contains(t.Name)).OrderBy(t => t.Name, StringComparer.Ordinal))
            {
                if (evaluated >= MaxComparisons)
                {
                    truncated = true;
                    break;
                }

                var arguments = ExampleArguments(tool);
                if (arguments is null)
                {
                    skipped++;
                    continue;
                }

                var tenant = entry.Connection.TenantId;
                var user = PolicySimulationService.UserForMode(entry.Connection.AuthenticationMode, entry.Connection, tenant);
                var before = await simulator.EvaluateTrialAsync(
                    new PolicyTrial(entry.Agent, entry.Connection, identity.Id, identity.Name, identity.Version, stored, tool, tenant, user, arguments.Value, now),
                    cancellationToken);
                if (before.Outcome == "invalid_request")
                {
                    skipped++;
                    continue;
                }

                var after = await simulator.EvaluateTrialAsync(
                    new PolicyTrial(entry.Agent, entry.Connection, identity.Id, identity.Name, identity.Version, draft, tool, tenant, user, arguments.Value, now),
                    cancellationToken);
                evaluated++;
                if (Changed(before, after))
                {
                    changes.Add(new PolicyImpactChange(agent.Id, tool.Name, Outcome(before), Outcome(after)));
                }
            }
            if (evaluated >= MaxComparisons) break;
        }

        return new PolicyImpactResult(
            simulator.EngineName,
            scenarioResults,
            changes,
            evaluated,
            evaluated - changes.Count,
            skipped,
            agentsEvaluated,
            truncated,
            scenarioResults.Any(r => !r.Passed && r.Blocking));
    }

    private async Task<(PolicyScenarioResult Result, PolicySimulationResult? Evaluation)> EvaluateScenarioAsync(
        PolicyScenario scenario,
        PolicyDocument document,
        PolicyIdentity identity,
        DateTimeOffset now,
        Dictionary<string, Resolved?> resolved,
        CancellationToken cancellationToken)
    {
        PolicyScenarioResult Failed(string outcome, string reasonCode, string reason) => new(
            scenario.Name, scenario.AgentId, scenario.Tool ?? string.Empty, scenario.ExpectedOutcome, scenario.ExpectedReasonCode,
            outcome, reasonCode, null, false, scenario.Blocking, reason);

        var entry = await ResolveAsync(scenario.AgentId, resolved, cancellationToken);
        if (entry is null)
        {
            return (Failed("error", "agent_not_found", "The scenario agent was not found."), null);
        }
        if (!ToolCatalog.TryGet(scenario.Tool ?? string.Empty, out var tool))
        {
            return (Failed("invalid_request", "unknown_tool", "The scenario tool does not exist in the catalog."), null);
        }

        var tenant = PolicySimulationService.ResolveTenant(scenario.TenantId, entry.Connection);
        var user = string.IsNullOrWhiteSpace(scenario.UserObjectId)
            ? PolicySimulationService.UserForMode(entry.Connection.AuthenticationMode, entry.Connection, tenant)
            : scenario.UserObjectId.Trim();
        var arguments = scenario.Arguments.ValueKind == JsonValueKind.Object ? scenario.Arguments : JsonSerializer.SerializeToElement(new { });
        var evaluation = await simulator.EvaluateTrialAsync(
            new PolicyTrial(
                entry.Agent,
                entry.Connection,
                identity.Id,
                identity.Name,
                identity.Version,
                document,
                tool,
                tenant,
                user,
                arguments,
                (scenario.NowUtc ?? now).ToUniversalTime()),
            cancellationToken);

        var passed = evaluation.Outcome == scenario.ExpectedOutcome &&
                     (scenario.ExpectedReasonCode is null || evaluation.ReasonCode == scenario.ExpectedReasonCode);
        var result = new PolicyScenarioResult(
            scenario.Name,
            scenario.AgentId,
            tool.Name,
            scenario.ExpectedOutcome,
            scenario.ExpectedReasonCode,
            evaluation.Outcome,
            evaluation.ReasonCode,
            evaluation.MatchedRuleId,
            passed,
            scenario.Blocking,
            evaluation.Reason);
        return (result, evaluation);
    }

    private async Task<Resolved?> ResolveAsync(string agentId, Dictionary<string, Resolved?> resolved, CancellationToken cancellationToken)
    {
        if (resolved.TryGetValue(agentId, out var known)) return known;
        var agent = await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == agentId, cancellationToken);
        Resolved? result = null;
        if (agent is not null)
        {
            var connection = await db.Connections.AsNoTracking().FirstOrDefaultAsync(c => c.Id == agent.ConnectionId, cancellationToken);
            if (connection is not null) result = new Resolved(agent, connection);
        }
        resolved[agentId] = result;
        return result;
    }

    /// <summary>
    /// The example arguments of a catalog tool. A tool without examples is evaluated with an empty object only when it
    /// needs no argument values; otherwise the comparison would be meaningless, so it is skipped.
    /// </summary>
    internal static JsonElement? ExampleArguments(ToolDefinition tool)
    {
        if (tool.ExampleArguments is null)
        {
            if (tool.ResourceArgument is not null || tool.Constraints.Count > 0) return null;
            return JsonSerializer.SerializeToElement(new { });
        }
        try
        {
            using var document = JsonDocument.Parse(tool.ExampleArguments);
            return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static HashSet<string> AssignedTools(AgentEntity agent)
    {
        try
        {
            return (JsonSerializer.Deserialize<string[]>(agent.AllowedToolsJson ?? "[]") ?? []).ToHashSet(StringComparer.Ordinal);
        }
        catch (JsonException)
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }
    }

    private static bool Changed(PolicySimulationResult before, PolicySimulationResult after) =>
        before.Outcome != after.Outcome || before.ReasonCode != after.ReasonCode;

    private static PolicyImpactOutcome Outcome(PolicySimulationResult result) =>
        new(result.Outcome, result.ReasonCode, result.MatchedRuleId);
}
