using System.Text.Json;
using System.Text.Json.Serialization;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Tools;

namespace M365Gateway.Core.Policy;

public enum RuleEffect
{
    Allow,
    Deny,
}

public enum PolicyOutcome
{
    Allow,
    Deny,
    RequireApproval,
}

public sealed record TimeWindowUtc
{
    public string Start { get; init; } = string.Empty;
    public string End { get; init; } = string.Empty;
}

public sealed record PolicyRule
{
    public string Id { get; init; } = string.Empty;
    public RuleEffect Effect { get; init; } = RuleEffect.Deny;
    public IReadOnlyList<string> Tools { get; init; } = [];
    public IReadOnlyList<ToolOperation> Operations { get; init; } = [];
    public IReadOnlyList<AuthenticationMode> AuthModes { get; init; } = [];
    public IReadOnlyList<ToolRisk> RiskLevels { get; init; } = [];
    public IReadOnlyList<DataSensitivity> DataSensitivities { get; init; } = [];
    public IReadOnlyList<string> Tenants { get; init; } = [];
    public IReadOnlyList<string> Users { get; init; } = [];
    public IReadOnlyList<string> ResourcePrefixes { get; init; } = [];
    public IReadOnlyList<TimeWindowUtc> TimeWindowsUtc { get; init; } = [];
}

/// <summary>
/// Versioned, deny-by-default policy document. The evaluator never accepts a default allow
/// and write approval cannot be disabled by this document.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PolicyDocument
{
    public int SchemaVersion { get; init; } = 1;
    public string Description { get; init; } = string.Empty;
    public IReadOnlyList<string> AllowedTools { get; init; } = [];
    public IReadOnlyList<string> DeniedTools { get; init; } = [];
    public IReadOnlyList<string> AllowedTenants { get; init; } = [];
    public IReadOnlyList<AuthenticationMode> AllowedAuthModes { get; init; } = [];
    public IReadOnlyList<PolicyRule> Rules { get; init; } = [];
    public IReadOnlyDictionary<string, int> RateLimits { get; init; } = new Dictionary<string, int>();
    public int ApprovalTtlMinutes { get; init; } = 15;
}

public static class PolicyJson
{
    public static readonly JsonSerializerOptions Options = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            PropertyNameCaseInsensitive = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            WriteIndented = false,
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return options;
    }

    public static PolicyDocument Deserialize(string json) =>
        JsonSerializer.Deserialize<PolicyDocument>(json, Options)
        ?? throw new JsonException("Policy document was null.");

    public static string Serialize(PolicyDocument document) =>
        JsonSerializer.Serialize(document, Options);
}

/// <summary>
/// Server-constructed context for policy evaluation. Agent, connection, tenant, and tool
/// properties come from registry records, never from tool arguments or client headers.
/// </summary>
public sealed record PolicyEvaluationContext
{
    public required string AgentId { get; init; }
    public required IReadOnlyCollection<string> AgentAllowedTools { get; init; }
    public required IReadOnlyCollection<string> AgentAllowedTenants { get; init; }
    public required string PolicyName { get; init; }
    public required int PolicyVersion { get; init; }
    public required PolicyDocument Policy { get; init; }
    public required ToolDefinition Tool { get; init; }
    public required AuthenticationMode AuthenticationMode { get; init; }
    public required string TenantId { get; init; }
    public required string UserObjectId { get; init; }
    public string? ResourceValue { get; init; }
    public required DateTimeOffset NowUtc { get; init; }
}

public sealed record PolicyDecision
{
    public required PolicyOutcome Outcome { get; init; }
    public required string ReasonCode { get; init; }
    public required string Reason { get; init; }
    public string? MatchedRuleId { get; init; }
    public string Engine { get; init; } = "unknown";
    public int? RetryAfterSeconds { get; init; }

    public bool IsAllowed => Outcome is PolicyOutcome.Allow or PolicyOutcome.RequireApproval;

    public static PolicyDecision Allow(string engine, string? ruleId = null) => new()
    {
        Outcome = PolicyOutcome.Allow,
        ReasonCode = "allowed",
        Reason = ruleId is null ? "Request allowed by policy." : $"Request allowed by rule '{ruleId}'.",
        MatchedRuleId = ruleId,
        Engine = engine,
    };

    public static PolicyDecision Deny(string reasonCode, string reason, string engine, string? ruleId = null) => new()
    {
        Outcome = PolicyOutcome.Deny,
        ReasonCode = reasonCode,
        Reason = reason,
        MatchedRuleId = ruleId,
        Engine = engine,
    };
}

public static class PolicyToolPatterns
{
    /// <summary>Supports exact tool names, "*" for all tools, and a single trailing '*' wildcard.</summary>
    public static bool IsValidPattern(string? pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern)) return false;
        var star = pattern.IndexOf('*');
        return star < 0 || pattern == "*" || (star == pattern.Length - 1 && star > 0);
    }

    public static bool Matches(string pattern, string value)
    {
        if (pattern.EndsWith('*'))
        {
            return value.StartsWith(pattern[..^1], StringComparison.Ordinal);
        }
        return string.Equals(pattern, value, StringComparison.Ordinal);
    }

    public static string DescribeMatching(string reason, PolicyOutcome outcome, string? ruleId, string engine) => reason;
}
