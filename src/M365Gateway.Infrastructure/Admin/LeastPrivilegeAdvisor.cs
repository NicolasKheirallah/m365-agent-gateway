using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using M365Gateway.Infrastructure.Data;

namespace M365Gateway.Infrastructure.Admin;

public sealed record LeastPrivilegeRecommendation(
    string ToolName,
    string Kind,
    int SuccessfulCalls,
    int DeniedCalls,
    string Rationale);

public sealed record LeastPrivilegeReport(
    string AgentId,
    string AgentName,
    int LookbackDays,
    int AssignedToolCount,
    int UnusedToolCount,
    IReadOnlyList<LeastPrivilegeRecommendation> Recommendations);

/// <summary>
/// Analyzes audit history to identify assigned tools that have gone unused or are repeatedly denied (AGW-INNO-003).
/// </summary>
public static class LeastPrivilegeAdvisor
{
    public static async Task<LeastPrivilegeReport?> AnalyzeAsync(
        GatewayDbContext db,
        string agentId,
        int lookbackDays,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        var agent = await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == agentId, ct);
        if (agent is null) return null;

        var days = Math.Clamp(lookbackDays, 1, 365);
        var since = nowUtc.AddDays(-days);
        var assigned = ParseTools(agent.AllowedToolsJson);

        var stats = await db.AuditEvents.AsNoTracking()
            .Where(e => e.AgentId == agentId && e.Timestamp >= since && e.ToolName != null)
            .GroupBy(e => e.ToolName!)
            .Select(g => new
            {
                ToolName = g.Key,
                Success = g.Count(e => e.Outcome == "completed" || e.Outcome == "Allowed"),
                Denied = g.Count(e => e.Outcome == "denied" || e.Outcome == "permission_denied"),
            })
            .ToDictionaryAsync(x => x.ToolName, StringComparer.Ordinal, ct);

        var recs = new List<LeastPrivilegeRecommendation>();
        foreach (var tool in assigned)
        {
            stats.TryGetValue(tool, out var s);
            var ok = s?.Success ?? 0;
            var denied = s?.Denied ?? 0;
            if (ok == 0 && denied == 0)
            {
                recs.Add(new LeastPrivilegeRecommendation(
                    tool,
                    "unused_tool",
                    0,
                    0,
                    $"Tool '{tool}' has 0 recorded calls in the last {days} days; consider removing it from the agent's allowlist."));
            }
            else if (ok == 0 && denied >= 3)
            {
                recs.Add(new LeastPrivilegeRecommendation(
                    tool,
                    "repeatedly_denied",
                    0,
                    denied,
                    $"Tool '{tool}' was denied {denied} times with 0 successful calls in the last {days} days; review policy or remove assignment."));
            }
        }

        return new LeastPrivilegeReport(
            agent.Id,
            agent.Name,
            days,
            assigned.Count,
            recs.Count(r => r.Kind == "unused_tool"),
            recs);
    }

    private static IReadOnlyList<string> ParseTools(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try { return JsonSerializer.Deserialize<string[]>(json) ?? []; }
        catch (JsonException) { return []; }
    }
}
