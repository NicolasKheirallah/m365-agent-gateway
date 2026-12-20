using System.Text.Json;
using System.Text.Json.Serialization;

namespace M365Gateway.Core.Policy;

/// <summary>
/// Saved test scenario (AGW-POL-005): one agent calling one tool with fixed arguments, and the outcome it must
/// produce. Scenarios are stored beside the policy document, never inside it, and do not change any decision.
/// A failing scenario is reported on every save; it blocks the save only when <see cref="Blocking"/> is true.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PolicyScenario
{
    public string Name { get; init; } = string.Empty;
    public string AgentId { get; init; } = string.Empty;
    public string Tool { get; init; } = string.Empty;

    /// <summary>Tool arguments as a JSON object. An absent value is normalized to an empty object before use.</summary>
    public JsonElement Arguments { get; init; }

    public string? UserObjectId { get; init; }
    public string? TenantId { get; init; }

    /// <summary>Evaluation time. When absent the scenario runs at the time of the save or preview.</summary>
    public DateTimeOffset? NowUtc { get; init; }

    /// <summary>allow, deny or require_approval, as reported by the simulation outcome.</summary>
    public string ExpectedOutcome { get; init; } = string.Empty;

    /// <summary>Optional reason code the decision must also carry.</summary>
    public string? ExpectedReasonCode { get; init; }

    public bool Blocking { get; init; }
}

public static class PolicyScenarioJson
{
    public const int MaxScenarios = 50;
    public static readonly string[] ExpectedOutcomes = ["allow", "deny", "require_approval"];

    public static IReadOnlyList<PolicyScenario> Deserialize(string json) =>
        JsonSerializer.Deserialize<List<PolicyScenario>>(json, PolicyJson.Options)
        ?? throw new JsonException("Scenario list was null.");

    public static IReadOnlyList<PolicyScenario> Parse(JsonElement element) => Deserialize(element.GetRawText());

    public static string Serialize(IReadOnlyList<PolicyScenario> scenarios) =>
        JsonSerializer.Serialize(scenarios, PolicyJson.Options);
}
