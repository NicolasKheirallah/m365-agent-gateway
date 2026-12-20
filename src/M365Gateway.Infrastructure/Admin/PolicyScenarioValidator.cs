using System.Text.Json;
using M365Gateway.Core.Policy;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Tools;

namespace M365Gateway.Infrastructure.Admin;

/// <summary>Validates saved scenario definitions before they are stored or run (AGW-POL-005).</summary>
public static class PolicyScenarioValidator
{
    private static readonly JsonElement EmptyObject = JsonSerializer.SerializeToElement(new { });

    /// <summary>Replaces an absent argument value with an empty object so that the stored form is always an object.</summary>
    public static IReadOnlyList<PolicyScenario> Normalize(IReadOnlyList<PolicyScenario> scenarios) =>
        scenarios.Select(s => s.Arguments.ValueKind == JsonValueKind.Undefined ? s with { Arguments = EmptyObject } : s).ToList();

    public static IReadOnlyList<string> Validate(IReadOnlyList<PolicyScenario> scenarios)
    {
        var errors = new List<string>();
        if (scenarios.Count > PolicyScenarioJson.MaxScenarios)
        {
            errors.Add($"A policy can have at most {PolicyScenarioJson.MaxScenarios} saved scenarios.");
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < scenarios.Count; index++)
        {
            var scenario = scenarios[index];
            var label = string.IsNullOrWhiteSpace(scenario.Name) ? $"Scenario {index + 1}" : $"Scenario '{scenario.Name}'";
            if (string.IsNullOrWhiteSpace(scenario.Name) || scenario.Name.Length > 100)
            {
                errors.Add($"Scenario {index + 1}: name is required and must be at most 100 characters.");
            }
            else if (!names.Add(scenario.Name))
            {
                errors.Add($"Scenario names must be unique: '{scenario.Name}'.");
            }

            if (string.IsNullOrWhiteSpace(scenario.AgentId) || scenario.AgentId.Length > 200)
            {
                errors.Add($"{label}: agentId is required and must be at most 200 characters.");
            }
            if (!ToolCatalog.TryGet(scenario.Tool ?? string.Empty, out _))
            {
                errors.Add($"{label}: tool '{scenario.Tool}' is not in the catalog.");
            }
            if (scenario.Arguments.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Object))
            {
                errors.Add($"{label}: arguments must be a JSON object.");
            }
            if (!PolicyScenarioJson.ExpectedOutcomes.Contains(scenario.ExpectedOutcome, StringComparer.Ordinal))
            {
                errors.Add($"{label}: expectedOutcome must be one of allow, deny or require_approval.");
            }
            if (scenario.ExpectedReasonCode is { Length: > 100 })
            {
                errors.Add($"{label}: expectedReasonCode must be at most 100 characters.");
            }
            if (scenario.TenantId is { Length: > 200 } || scenario.UserObjectId is { Length: > 200 })
            {
                errors.Add($"{label}: tenantId and userObjectId must be at most 200 characters.");
            }
        }
        return errors;
    }
}
