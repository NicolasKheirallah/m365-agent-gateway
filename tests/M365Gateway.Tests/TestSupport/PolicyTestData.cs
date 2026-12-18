using M365Gateway.Core.Auth;
using M365Gateway.Core.Policy;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Tools;

namespace M365Gateway.Tests.TestSupport;

public sealed record PolicyTestCase(
    string Name,
    PolicyEvaluationContext Context,
    PolicyOutcome ExpectedOutcome,
    string ExpectedReasonCode,
    string? ExpectedRuleId = null);

public static class PolicyTestData
{
    public static readonly DateTimeOffset Now = new(2026, 12, 18, 22, 0, 0, TimeSpan.Zero);

    public static PolicyRule AllowReads(string id = "allow-reads") => new()
    {
        Id = id,
        Effect = RuleEffect.Allow,
        Tools = ["*"],
        Operations = [ToolOperation.Read],
        RiskLevels = [ToolRisk.Low, ToolRisk.Medium],
        DataSensitivities = [DataSensitivity.Public, DataSensitivity.Internal, DataSensitivity.Confidential],
    };

    public static PolicyDocument BasePolicy() => new()
    {
        SchemaVersion = 1,
        Description = "Test policy",
        AllowedTools = ["m365_user_profile", "m365_search_files"],
        DeniedTools = [],
        AllowedTenants = ["tenant-a"],
        AllowedAuthModes = [AuthenticationMode.MockDelegated],
        Rules = [AllowReads()],
        RateLimits = new Dictionary<string, int> { ["read"] = 60, ["search"] = 30, ["write"] = 5 },
        ApprovalTtlMinutes = 15,
    };

    public static PolicyEvaluationContext BaseContext() => new()
    {
        AgentId = "agt_test",
        AgentAllowedTools = ["m365_user_profile", "m365_search_files"],
        AgentAllowedTenants = ["tenant-a"],
        PolicyName = "test-policy",
        PolicyVersion = 3,
        Policy = BasePolicy(),
        Tool = ToolCatalog.Get("m365_user_profile"),
        AuthenticationMode = AuthenticationMode.MockDelegated,
        TenantId = "tenant-a",
        UserObjectId = "user-object",
        ResourceValue = null,
        NowUtc = Now,
    };

    public static IReadOnlyList<PolicyTestCase> Cases()
    {
        var b = BaseContext();
        var cases = new List<PolicyTestCase>();
        void Add(string name, PolicyEvaluationContext ctx, PolicyOutcome outcome, string code, string? rule = null) =>
            cases.Add(new PolicyTestCase(name, ctx, outcome, code, rule));

        Add("baseline allow read", b, PolicyOutcome.Allow, "allowed", "allow-reads");
        Add("tool not assigned to agent", b with { AgentAllowedTools = [] }, PolicyOutcome.Deny, "tool_not_assigned_to_agent");
        Add("tenant not allowed by agent", b with { TenantId = "tenant-b" }, PolicyOutcome.Deny, "tenant_not_allowed_by_agent");
        Add("tenant not allowed by policy", b with { TenantId = "tenant-b", AgentAllowedTenants = ["tenant-a", "tenant-b"] }, PolicyOutcome.Deny, "tenant_not_allowed_by_policy");
        Add("denied by deniedTools pattern", b with { Policy = b.Policy with { DeniedTools = ["m365_user_*"] } }, PolicyOutcome.Deny, "tool_denied_by_policy");
        Add("tool absent from allowedTools", b with { Policy = b.Policy with { AllowedTools = ["m365_search_*"] } }, PolicyOutcome.Deny, "tool_not_allowed_by_policy");
        Add("auth mode not allowed by policy", b with { Policy = b.Policy with { AllowedAuthModes = [AuthenticationMode.OnBehalfOf] } }, PolicyOutcome.Deny, "auth_mode_not_allowed_by_policy");
        Add("missing rate limit", b with { Policy = b.Policy with { RateLimits = new Dictionary<string, int>() } }, PolicyOutcome.Deny, "rate_limit_not_configured");
        Add("explicit deny rule precedes allow", b with
        {
            Policy = b.Policy with
            {
                Rules =
                [
                    new PolicyRule { Id = "deny-profile", Effect = RuleEffect.Deny, Tools = ["m365_user_profile"] },
                    AllowReads(),
                ],
            },
        }, PolicyOutcome.Deny, "denied_by_rule", "deny-profile");
        Add("no matching rule", b with { Policy = b.Policy with { Rules = [] } }, PolicyOutcome.Deny, "no_matching_allow_rule");
        Add("rule risk mismatch", b with { Policy = b.Policy with { Rules = [AllowReads() with { RiskLevels = [ToolRisk.Critical] }] } }, PolicyOutcome.Deny, "no_matching_allow_rule");
        Add("rule operation mismatch", b with { Policy = b.Policy with { Rules = [AllowReads() with { Operations = [ToolOperation.Write] }] } }, PolicyOutcome.Deny, "no_matching_allow_rule");
        Add("rule sensitivity mismatch", b with { Policy = b.Policy with { Rules = [AllowReads() with { DataSensitivities = [DataSensitivity.Restricted] }] } }, PolicyOutcome.Deny, "no_matching_allow_rule");
        Add("rule auth mode mismatch", b with { Policy = b.Policy with { Rules = [AllowReads() with { AuthModes = [AuthenticationMode.Application] }] } }, PolicyOutcome.Deny, "no_matching_allow_rule");
        Add("rule user mismatch", b with { Policy = b.Policy with { Rules = [AllowReads() with { Users = ["someone-else"] }] } }, PolicyOutcome.Deny, "no_matching_allow_rule");
        Add("rule user matches case-insensitively", b with { Policy = b.Policy with { Rules = [AllowReads() with { Users = ["USER-OBJECT"] }] } }, PolicyOutcome.Allow, "allowed", "allow-reads");
        Add("resource prefix mismatch", b with { ResourceValue = "drv-b-1", Policy = b.Policy with { Rules = [AllowReads() with { ResourcePrefixes = ["drv-a"] }] } }, PolicyOutcome.Deny, "no_matching_allow_rule");
        Add("resource prefix match", b with { ResourceValue = "drv-a-1", Policy = b.Policy with { Rules = [AllowReads() with { ResourcePrefixes = ["drv-a"] }] } }, PolicyOutcome.Allow, "allowed", "allow-reads");
        Add("time window match", b with { Policy = b.Policy with { Rules = [AllowReads() with { TimeWindowsUtc = [new TimeWindowUtc { Start = "21:00", End = "23:00" }] }] } }, PolicyOutcome.Allow, "allowed", "allow-reads");
        Add("time window mismatch", b with { Policy = b.Policy with { Rules = [AllowReads() with { TimeWindowsUtc = [new TimeWindowUtc { Start = "08:00", End = "17:00" }] }] } }, PolicyOutcome.Deny, "no_matching_allow_rule");
        Add("wildcard tool and unconstrained rule allow", b with
        {
            Policy = b.Policy with
            {
                AllowedTools = ["m365_*"],
                Rules = [new PolicyRule { Id = "allow-all-catalog", Effect = RuleEffect.Allow, Tools = ["*"] }],
            },
        }, PolicyOutcome.Allow, "allowed", "allow-all-catalog");
        Add("rule tenant condition mismatch", b with { Policy = b.Policy with { Rules = [AllowReads() with { Tenants = ["tenant-x"] }] } }, PolicyOutcome.Deny, "no_matching_allow_rule");
        Add("deny rule that does not match is ignored", b with { Policy = b.Policy with { Rules = [AllowReads(), new PolicyRule { Id = "deny-other", Effect = RuleEffect.Deny, Tools = ["m365_send_email"] }] } }, PolicyOutcome.Allow, "allowed", "allow-reads");
        Add("rule tools pattern mismatch", b with { Policy = b.Policy with { Rules = [AllowReads() with { Tools = ["m365_search_*"] }] } }, PolicyOutcome.Deny, "no_matching_allow_rule");
        Add("invalid pattern in deny list is ignored", b with { Policy = b.Policy with { DeniedTools = ["a*b", "m365_user_profile!"] } }, PolicyOutcome.Allow, "allowed", "allow-reads");
        Add("rule duplicate-less first allow selected", b with { Policy = b.Policy with { Rules = [AllowReads("first-allow"), AllowReads("second-allow")] } }, PolicyOutcome.Allow, "allowed", "first-allow");
        Add("explicit deny after allow still wins", b with { Policy = b.Policy with { Rules = [AllowReads(), new PolicyRule { Id = "late-deny", Effect = RuleEffect.Deny, Tools = ["m365_user_profile"] }] } }, PolicyOutcome.Deny, "denied_by_rule", "late-deny");
        return cases;
    }
}
