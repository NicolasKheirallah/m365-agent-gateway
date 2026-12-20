using System.Text.Json;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Policy;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Policy;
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

    /// <summary>
    /// Context for one catalog tool with its own rules and arguments. Constrained values are
    /// extracted exactly as the pipeline does, so both engines see the same input.
    /// </summary>
    public static PolicyEvaluationContext ToolContext(
        string toolName,
        object? arguments,
        IReadOnlyList<PolicyRule> rules,
        IReadOnlyList<string>? allowedTools = null)
    {
        var tool = ToolCatalog.Get(toolName);
        var policy = BasePolicy() with
        {
            SchemaVersion = 2,
            AllowedTools = allowedTools ?? new[] { toolName },
            Rules = rules,
        };
        return BaseContext() with
        {
            Tool = tool,
            AgentAllowedTools = new[] { toolName },
            Policy = policy,
            ConstrainedArguments = arguments is null
                ? null
                : ToolConstraintArguments.Extract(tool, JsonSerializer.SerializeToElement(arguments)),
        };
    }

    public static PolicyRule SendInternalOnly(params string[] domains) => new()
    {
        Id = "send-internal",
        Effect = RuleEffect.Allow,
        Tools = ["m365_send_email"],
        Operations = [ToolOperation.Write],
        Constraints = new Dictionary<string, ArgumentConstraint>
        {
            ["to"] = new ArgumentConstraint { Domains = domains },
        },
    };

    public static object Mail(params string[] to) => new { to, subject = "Policy fixture", body_text = "Synthetic policy fixture." };

    public static object Meeting(params string[] attendees) => new { subject = "Policy fixture", attendees, start = "2027-01-10T09:00:00Z", end = "2027-01-10T09:30:00Z" };

    public static object PlannerTaskFor(object planId) => new { plan_id = planId, title = "Policy fixture" };

    public static PolicyRule CalendarWeek() => new()
    {
        Id = "calendar-week",
        Effect = RuleEffect.Allow,
        Tools = ["m365_list_calendar_events"],
        Operations = [ToolOperation.Read],
        Constraints = new Dictionary<string, ArgumentConstraint>
        {
            ["start"] = new ArgumentConstraint { MaxDays = 7 },
        },
    };

    public static PolicyRule TeamsAllowList() => new()
    {
        Id = "teams-allow-list",
        Effect = RuleEffect.Allow,
        Tools = ["m365_post_teams_message"],
        Operations = [ToolOperation.Write],
        Constraints = new Dictionary<string, ArgumentConstraint>
        {
            ["team_id"] = new ArgumentConstraint { Allow = ["44444444-4444-4444-4444-444444444444"] },
            ["channel_id"] = new ArgumentConstraint { Allow = ["19:general@thread.tacv2"] },
        },
    };

    public static PolicyRule ProfileReview() => new()
    {
        Id = "profile-review",
        Effect = RuleEffect.RequireApproval,
        Tools = ["m365_user_profile"],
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

        // Schema v2: argument constraints (AGW-TOOL-003). Both engines must agree on every case.
        var internalOnly = SendInternalOnly("contoso.example");
        Add("recipient domain satisfied", ToolContext("m365_send_email", Mail("ALEX@Contoso.example"), [internalOnly]), PolicyOutcome.Allow, "allowed", "send-internal");
        Add("recipient external domain not satisfied", ToolContext("m365_send_email", Mail("alex@contoso.example", "x@external.test"), [internalOnly]), PolicyOutcome.Deny, "constraint_not_satisfied");
        Add("recipient subdomain is not an exact match", ToolContext("m365_send_email", Mail("alex@mail.contoso.example"), [internalOnly]), PolicyOutcome.Deny, "constraint_not_satisfied");
        Add("recipient display-name form is malformed", ToolContext("m365_send_email", Mail("Alex <alex@contoso.example>"), [internalOnly]), PolicyOutcome.Deny, "constraint_not_evaluable");
        Add("recipient with surrounding whitespace is malformed", ToolContext("m365_send_email", Mail(" alex@contoso.example"), [internalOnly]), PolicyOutcome.Deny, "constraint_not_evaluable");
        Add("recipient with a trailing newline is malformed", ToolContext("m365_send_email", Mail("alex@contoso.example\n"), [internalOnly]), PolicyOutcome.Deny, "constraint_not_evaluable");
        Add("recipient with homoglyph domain is malformed", ToolContext("m365_send_email", Mail("alex@cont\u043Eso.example"), [internalOnly]), PolicyOutcome.Deny, "constraint_not_evaluable");
        Add("malformed recipient is not rescued by an unconstrained allow", ToolContext("m365_send_email", Mail("Alex <alex@contoso.example>"), [internalOnly, new PolicyRule { Id = "send-any", Effect = RuleEffect.Allow, Tools = ["m365_send_email"], Operations = [ToolOperation.Write] }]), PolicyOutcome.Deny, "constraint_not_evaluable");
        Add("recipient list above max is not satisfied", ToolContext("m365_send_email", Mail("alex@contoso.example", "sam@contoso.example"), [new PolicyRule { Id = "send-one", Effect = RuleEffect.Allow, Tools = ["m365_send_email"], Operations = [ToolOperation.Write], Constraints = new Dictionary<string, ArgumentConstraint> { ["to"] = new ArgumentConstraint { Domains = ["contoso.example"], Max = 1 } } }]), PolicyOutcome.Deny, "constraint_not_satisfied");
        // AGW-TMO-006: meeting attendees are a Recipients argument, so the same domain rule applies to them.
        var attendeesInternal = new PolicyRule { Id = "meet-internal", Effect = RuleEffect.Allow, Tools = ["m365_create_meeting"], Operations = [ToolOperation.Write], Constraints = new Dictionary<string, ArgumentConstraint> { ["attendees"] = new ArgumentConstraint { Domains = ["contoso.example"] } } };
        Add("meeting attendees inside the constrained domain are satisfied", ToolContext("m365_create_meeting", Meeting("ALEX@Contoso.example"), [attendeesInternal]), PolicyOutcome.Allow, "allowed", "meet-internal");
        Add("meeting attendee outside the constrained domain is not satisfied", ToolContext("m365_create_meeting", Meeting("alex@contoso.example", "x@external.test"), [attendeesInternal]), PolicyOutcome.Deny, "constraint_not_satisfied");
        Add("meeting attendee display-name form is malformed", ToolContext("m365_create_meeting", Meeting("Alex <alex@contoso.example>"), [attendeesInternal]), PolicyOutcome.Deny, "constraint_not_evaluable");

        // AGW-GRAPH-008: the plan is an Identifier argument, so only the plans a policy names are satisfied.
        var planAllowList = new PolicyRule { Id = "plan-finance", Effect = RuleEffect.Allow, Tools = ["m365_create_planner_task"], Operations = [ToolOperation.Write], Constraints = new Dictionary<string, ArgumentConstraint> { ["plan_id"] = new ArgumentConstraint { Allow = ["plan-contoso-finance"] } } };
        Add("planner plan named in the allow list is satisfied", ToolContext("m365_create_planner_task", PlannerTaskFor("plan-contoso-finance"), [planAllowList]), PolicyOutcome.Allow, "allowed", "plan-finance");
        Add("planner plan not named in the allow list is not satisfied", ToolContext("m365_create_planner_task", PlannerTaskFor("plan-other-team"), [planAllowList]), PolicyOutcome.Deny, "constraint_not_satisfied");
        Add("planner plan identifier that is not a string is not evaluable", ToolContext("m365_create_planner_task", PlannerTaskFor(42), [planAllowList]), PolicyOutcome.Deny, "constraint_not_evaluable");
        Add("calendar span within maxDays", ToolContext("m365_list_calendar_events", new { start = "2026-12-18T00:00:00Z", end = "2026-12-25T00:00:00Z" }, [CalendarWeek()]), PolicyOutcome.Allow, "allowed", "calendar-week");
        Add("calendar span one tick over maxDays", ToolContext("m365_list_calendar_events", new { start = "2026-12-18T00:00:00Z", end = "2026-12-25T00:00:00.0000001Z" }, [CalendarWeek()]), PolicyOutcome.Deny, "constraint_not_satisfied");
        Add("calendar reversed span", ToolContext("m365_list_calendar_events", new { start = "2026-12-25T00:00:00Z", end = "2026-12-18T00:00:00Z" }, [CalendarWeek()]), PolicyOutcome.Deny, "constraint_not_satisfied");
        Add("calendar impossible date is malformed", ToolContext("m365_list_calendar_events", new { start = "2026-02-30T00:00:00Z", end = "2026-12-25T00:00:00Z" }, [CalendarWeek()]), PolicyOutcome.Deny, "constraint_not_evaluable");
        Add("calendar date without offset is malformed", ToolContext("m365_list_calendar_events", new { start = "2026-12-18T00:00:00", end = "2026-12-25T00:00:00Z" }, [CalendarWeek()]), PolicyOutcome.Deny, "constraint_not_evaluable");
        Add("calendar year beyond the supported range is malformed", ToolContext("m365_list_calendar_events", new { start = "2300-01-01T00:00:00Z", end = "2300-01-02T00:00:00Z" }, [CalendarWeek()]), PolicyOutcome.Deny, "constraint_not_evaluable");
        Add("calendar year before the supported range is malformed", ToolContext("m365_list_calendar_events", new { start = "1500-01-01T00:00:00Z", end = "1500-01-02T00:00:00Z" }, [CalendarWeek()]), PolicyOutcome.Deny, "constraint_not_evaluable");
        Add("calendar offset beyond fourteen hours is malformed", ToolContext("m365_list_calendar_events", new { start = "2026-12-18T00:00:00-14:30", end = "2026-12-19T00:00:00-14:30" }, [CalendarWeek()]), PolicyOutcome.Deny, "constraint_not_evaluable");
        Add("calendar offset of exactly fourteen hours is accepted", ToolContext("m365_list_calendar_events", new { start = "2026-12-18T00:00:00+14:00", end = "2026-12-19T00:00:00+14:00" }, [CalendarWeek()]), PolicyOutcome.Allow, "allowed", "calendar-week");
        Add("identifier allow-list match", ToolContext("m365_post_teams_message", new { team_id = "44444444-4444-4444-4444-444444444444", channel_id = "19:general@thread.tacv2", message_text = "x" }, [TeamsAllowList()]), PolicyOutcome.Allow, "allowed", "teams-allow-list");
        Add("identifier allow-list mismatch", ToolContext("m365_post_teams_message", new { team_id = "55555555-5555-5555-5555-555555555555", channel_id = "19:general@thread.tacv2", message_text = "x" }, [TeamsAllowList()]), PolicyOutcome.Deny, "constraint_not_satisfied");
        Add("identifier allow-list is exact and case-sensitive", ToolContext("m365_post_teams_message", new { team_id = "44444444-4444-4444-4444-444444444444", channel_id = "19:GENERAL@thread.tacv2", message_text = "x" }, [TeamsAllowList()]), PolicyOutcome.Deny, "constraint_not_satisfied");
        Add("identifier constraint without argument is malformed", ToolContext("m365_post_teams_message", new { channel_id = "19:general@thread.tacv2", message_text = "x" }, [TeamsAllowList()]), PolicyOutcome.Deny, "constraint_not_evaluable");
        Add("constraint on undeclared tool argument does not apply", ToolContext("m365_user_profile", new { }, [new PolicyRule { Id = "site-only", Effect = RuleEffect.Allow, Tools = ["*"], Operations = [ToolOperation.Read], Constraints = new Dictionary<string, ArgumentConstraint> { ["site_id"] = new ArgumentConstraint { Allow = ["site-contoso-finance"] } } }]), PolicyOutcome.Deny, "no_matching_allow_rule");

        // Schema v2: requireApproval (AGW-POL-003). It adds approval to a call an allow rule already permits.
        Add("require approval adds approval to an allowed read", ToolContext("m365_user_profile", new { }, [AllowReads(), ProfileReview()]), PolicyOutcome.RequireApproval, "approval_required_by_rule", "profile-review");
        Add("deny rule still beats require approval", ToolContext("m365_user_profile", new { }, [new PolicyRule { Id = "deny-profile", Effect = RuleEffect.Deny, Tools = ["m365_user_profile"] }, AllowReads(), ProfileReview()]), PolicyOutcome.Deny, "denied_by_rule", "deny-profile");
        Add("require approval alone grants no access", ToolContext("m365_user_profile", new { }, [ProfileReview()]), PolicyOutcome.Deny, "no_matching_allow_rule");
        Add("require approval for another tool is ignored", ToolContext("m365_user_profile", new { }, [AllowReads(), new PolicyRule { Id = "review-search", Effect = RuleEffect.RequireApproval, Tools = ["m365_search_files"] }]), PolicyOutcome.Allow, "allowed", "allow-reads");

        // Schema v3: Entra group targeting (AGW-POL-008). Groups come only from the validated token. Unknown groups (null)
        // fail closed: an allow rule with groups never matches, and a deny or requireApproval rule with groups matches.
        const string Engineering = "11111111-1111-1111-1111-111111111111";
        const string Finance = "22222222-2222-2222-2222-222222222222";
        var engineeringReads = AllowReads("allow-engineering") with { Groups = [Engineering] };
        var denyEngineering = new PolicyRule { Id = "deny-engineering", Effect = RuleEffect.Deny, Groups = [Engineering] };
        var approvalEngineering = new PolicyRule { Id = "approval-engineering", Effect = RuleEffect.RequireApproval, Groups = [Engineering] };
        Add("group allow rule matches a member", b with { UserGroups = [Engineering], Policy = b.Policy with { Rules = [engineeringReads] } }, PolicyOutcome.Allow, "allowed", "allow-engineering");
        Add("group allow rule matches a member case-insensitively", b with { UserGroups = [Engineering.ToUpperInvariant()], Policy = b.Policy with { Rules = [engineeringReads] } }, PolicyOutcome.Allow, "allowed", "allow-engineering");
        Add("group allow rule does not match a non-member", b with { UserGroups = [Finance], Policy = b.Policy with { Rules = [engineeringReads] } }, PolicyOutcome.Deny, "no_matching_allow_rule");
        Add("group allow rule does not match a caller with no groups", b with { UserGroups = [], Policy = b.Policy with { Rules = [engineeringReads] } }, PolicyOutcome.Deny, "no_matching_allow_rule");
        Add("group allow rule fails closed when groups are unknown", b with { UserGroups = null, Policy = b.Policy with { Rules = [engineeringReads] } }, PolicyOutcome.Deny, "no_matching_allow_rule");
        Add("group deny rule applies to a member", b with { UserGroups = [Engineering], Policy = b.Policy with { Rules = [AllowReads(), denyEngineering] } }, PolicyOutcome.Deny, "denied_by_rule", "deny-engineering");
        Add("group deny rule ignores a non-member", b with { UserGroups = [Finance], Policy = b.Policy with { Rules = [AllowReads(), denyEngineering] } }, PolicyOutcome.Allow, "allowed", "allow-reads");
        Add("group deny rule fails closed when groups are unknown", b with { UserGroups = null, Policy = b.Policy with { Rules = [AllowReads(), denyEngineering] } }, PolicyOutcome.Deny, "denied_by_rule", "deny-engineering");
        Add("group require approval applies to a member", b with { UserGroups = [Engineering], Policy = b.Policy with { Rules = [AllowReads(), approvalEngineering] } }, PolicyOutcome.RequireApproval, "approval_required_by_rule", "approval-engineering");
        Add("group require approval ignores a non-member", b with { UserGroups = [Finance], Policy = b.Policy with { Rules = [AllowReads(), approvalEngineering] } }, PolicyOutcome.Allow, "allowed", "allow-reads");
        Add("group require approval fails closed when groups are unknown", b with { UserGroups = null, Policy = b.Policy with { Rules = [AllowReads(), approvalEngineering] } }, PolicyOutcome.RequireApproval, "approval_required_by_rule", "approval-engineering");
        Add("unknown groups leave an unconstrained allow rule in force", b with { UserGroups = null, Policy = b.Policy with { Rules = [engineeringReads, AllowReads("allow-any")] } }, PolicyOutcome.Allow, "allowed", "allow-any");
        return cases;
    }
}
