using System.Text.Json;
using System.Text.Json.Serialization;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Tools;

namespace M365Gateway.Core.Policy;

public enum RuleEffect
{
    Allow,
    Deny,
    /// <summary>Adds human approval to a call that an allow rule already permits (schema v2).</summary>
    RequireApproval,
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

    /// <summary>
    /// Schema v2: argument constraints keyed by declared argument name (AGW-TOOL-003). Omitted from
    /// JSON when absent, so v1 documents serialize byte-for-byte as before.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, ArgumentConstraint>? Constraints { get; init; }

    /// <summary>
    /// Schema v3: Entra group object IDs (AGW-POL-008). The rule matches when the caller belongs to any listed group.
    /// Groups come only from the validated token. When the caller's groups are unknown, an allow rule with groups never
    /// matches, and a deny or requireApproval rule with groups does match (fail closed). Omitted when absent, so older
    /// documents serialize as before.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Groups { get; init; }
}

/// <summary>
/// Constraint on one declared argument. The form that is valid depends on the argument's declared
/// <see cref="ToolConstraintType"/>; the validator rejects any other combination on save.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ArgumentConstraint
{
    /// <summary>Recipients: every address domain must be one of these (case-insensitive, exact match).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Domains { get; init; }

    /// <summary>Recipients: maximum number of addresses.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Max { get; init; }

    /// <summary>Identifier: the exact values that are allowed (ordinal, case-sensitive).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? Allow { get; init; }

    /// <summary>Date span: maximum length in whole days between start and end.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MaxDays { get; init; }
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

    /// <summary>
    /// Values of the tool's declared constrainable arguments only (never the full argument object,
    /// so message bodies are not sent to any policy engine). Null means none were supplied.
    /// </summary>
    public IReadOnlyDictionary<string, JsonElement>? ConstrainedArguments { get; init; }

    /// <summary>
    /// Entra group object IDs of the caller, from the validated token only (AGW-POL-008). Null means the groups are not
    /// known: agent-key, application and mock callers, Mode A sessions, tokens without a groups claim, and group overage.
    /// Rules that name groups fail closed against null.
    /// </summary>
    public IReadOnlyCollection<string>? UserGroups { get; init; }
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

    public static PolicyDecision RequireApproval(string engine, string ruleId) => new()
    {
        Outcome = PolicyOutcome.RequireApproval,
        ReasonCode = "approval_required_by_rule",
        Reason = $"Approval is required by rule '{ruleId}'.",
        MatchedRuleId = ruleId,
        Engine = engine,
    };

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

public static class PolicySchema
{
    /// <summary>Highest document schema version this release understands. Older engines reject newer documents.</summary>
    public const int HighestVersion = 3;

    /// <summary>
    /// True for an Entra group object ID in its exact 36-character "D" form. Surrounding white space is refused,
    /// which Guid.TryParse would otherwise accept.
    /// </summary>
    public static bool IsGroupObjectId(string? value) =>
        value is { Length: 36 } && Guid.TryParseExact(value, "D", out _);

    /// <summary>Lowest schema version whose semantics this document depends on, whatever it declares.</summary>
    public static int RequiredVersion(PolicyDocument document)
    {
        var rules = (document.Rules ?? []).Where(r => r is not null).ToList();
        if (rules.Any(r => (r.Groups?.Count ?? 0) > 0)) return 3;
        if (rules.Any(r => r.Effect == RuleEffect.RequireApproval || (r.Constraints?.Count ?? 0) > 0)) return 2;
        return 1;
    }
}

public static class PolicyApprovalRules
{
    /// <summary>
    /// Structural approval (writes and tools marked RequiresApproval) plus any policy-required approval.
    /// Policy can only add approval here; no document can remove the structural requirement.
    /// </summary>
    public static bool RequiresHumanApproval(ToolDefinition tool, PolicyOutcome outcome) =>
        tool.Operation == ToolOperation.Write || tool.RequiresApproval || outcome == PolicyOutcome.RequireApproval;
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
