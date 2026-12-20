using System.Text.Json;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Policy;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Policy;
using M365Gateway.Infrastructure.Tools;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>AGW-TOOL-003 argument constraints and AGW-POL-003 requireApproval, built-in engine and validator.</summary>
[Trait("Category", "Policy")]
public sealed class PolicyConstraintTests
{
    private const string LegacyV1Document =
        """{"schemaVersion":1,"description":"Finance read-only","allowedTools":["m365_user_profile","m365_search_files"],"deniedTools":[],"allowedTenants":["11111111-1111-1111-1111-111111111111"],"allowedAuthModes":["mockDelegated"],"rules":[{"id":"allow-assigned-reads","effect":"allow","tools":["*"],"operations":["read"],"authModes":[],"riskLevels":["low","medium"],"dataSensitivities":["public","internal","confidential"],"tenants":[],"users":[],"resourcePrefixes":[],"timeWindowsUtc":[{"start":"08:00","end":"18:00"}]}],"rateLimits":{"read":60,"search":30,"write":5},"approvalTtlMinutes":15}""";

    private static Task<PolicyDecision> EvaluateAsync(PolicyEvaluationContext context) =>
        new BuiltInPolicyEvaluator().EvaluateAsync(context, CancellationToken.None);

    private static IReadOnlyList<string> ValidationErrors(params PolicyRule[] rules) =>
        PolicyValidator.Validate(PolicyTestData.BasePolicy() with
        {
            SchemaVersion = 2,
            AllowedTools =
            [
                "m365_send_email", "m365_post_teams_message", "m365_list_sites", "m365_get_site",
                "m365_list_drives", "m365_get_file_metadata", "m365_list_calendar_events", "m365_user_profile",
            ],
            Rules = rules,
        }).Errors;

    private static PolicyRule Constrain(string tool, string argument, ArgumentConstraint constraint, RuleEffect effect = RuleEffect.Allow) => new()
    {
        Id = "constrained",
        Effect = effect,
        Tools = [tool],
        Constraints = new Dictionary<string, ArgumentConstraint> { [argument] = constraint },
    };

    // ----- Catalogue declarations -------------------------------------------------------------

    [Fact]
    public void Declared_constraints_are_exactly_the_reviewed_arguments_and_exist_in_each_input_schema()
    {
        var expected = new Dictionary<string, (string Argument, ToolConstraintType Type, string? End)[]>(StringComparer.Ordinal)
        {
            ["m365_send_email"] = [("to", ToolConstraintType.Recipients, null)],
            ["m365_post_teams_message"] = [("team_id", ToolConstraintType.Identifier, null), ("channel_id", ToolConstraintType.Identifier, null)],
            ["m365_list_team_channels"] = [("team_id", ToolConstraintType.Identifier, null)],
            ["m365_get_site"] = [("site_id", ToolConstraintType.Identifier, null)],
            ["m365_list_drives"] = [("site_id", ToolConstraintType.Identifier, null)],
            ["m365_list_sharepoint_lists"] = [("site_id", ToolConstraintType.Identifier, null)],
            ["m365_list_sharepoint_list_items"] = [("site_id", ToolConstraintType.Identifier, null), ("list_id", ToolConstraintType.Identifier, null)],
            ["m365_get_free_busy"] = [("addresses", ToolConstraintType.Recipients, null), ("start", ToolConstraintType.DateSpan, "end")],
            ["m365_suggest_meeting_times"] = [("attendees", ToolConstraintType.Recipients, null), ("start", ToolConstraintType.DateSpan, "end")],
            ["m365_create_meeting"] = [("attendees", ToolConstraintType.Recipients, null)],
            ["m365_create_planner_task"] = [("plan_id", ToolConstraintType.Identifier, null)],
            ["m365_get_file_metadata"] = [("drive_id", ToolConstraintType.Identifier, null)],
            ["m365_read_file_text"] = [("drive_id", ToolConstraintType.Identifier, null)],
            ["m365_upload_text_file"] = [("drive_id", ToolConstraintType.Identifier, null)],
            ["m365_list_calendar_events"] = [("start", ToolConstraintType.DateSpan, "end")],
        };

        foreach (var tool in ToolCatalog.All)
        {
            var declared = tool.Constraints.Select(d => (d.Argument, d.Type, d.EndArgument)).ToArray();
            if (!expected.TryGetValue(tool.Name, out var reviewed))
            {
                Assert.Empty(declared);
                continue;
            }
            Assert.Equal(reviewed, declared);

            using var schema = JsonDocument.Parse(tool.InputSchema);
            var properties = schema.RootElement.GetProperty("properties");
            foreach (var descriptor in tool.Constraints)
            {
                Assert.True(properties.TryGetProperty(descriptor.Argument, out var property), $"{tool.Name}.{descriptor.Argument} is not in the input schema.");
                var jsonType = property.GetProperty("type").GetString();
                Assert.Equal(descriptor.Type == ToolConstraintType.Recipients ? "array" : "string", jsonType);
                if (descriptor.EndArgument is not null)
                {
                    Assert.True(properties.TryGetProperty(descriptor.EndArgument, out _), $"{tool.Name}.{descriptor.EndArgument} is not in the input schema.");
                }
            }
        }
        Assert.Equal(expected.Count, ToolCatalog.All.Count(t => t.Constraints.Count > 0));
    }

    // ----- Validation on save -----------------------------------------------------------------

    [Theory]
    [InlineData("m365_send_email", "cc")]
    [InlineData("m365_send_email", "bcc")]
    [InlineData("m365_send_email", "body_text")]
    [InlineData("m365_post_teams_message", "message_text")]
    [InlineData("m365_list_sites", "site_id")]
    [InlineData("m365_user_profile", "to")]
    public void Constraint_on_an_undeclared_argument_fails_validation(string tool, string argument)
    {
        var errors = ValidationErrors(Constrain(tool, argument, new ArgumentConstraint { Allow = ["anything"] }));
        Assert.Contains(errors, e => e.Contains($"'{argument}'", StringComparison.Ordinal) && e.Contains("declare", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("m365_send_email", "to", "allow", "recipients")]
    [InlineData("m365_send_email", "to", "maxDays", "recipients")]
    [InlineData("m365_post_teams_message", "team_id", "domains", "identifier")]
    [InlineData("m365_list_calendar_events", "start", "allow", "date span")]
    [InlineData("m365_get_site", "site_id", "maxDays", "identifier")]
    public void Constraint_with_the_wrong_form_for_its_argument_type_fails_validation(string tool, string argument, string form, string expectedType)
    {
        var constraint = form switch
        {
            "allow" => new ArgumentConstraint { Allow = ["x"] },
            "domains" => new ArgumentConstraint { Domains = ["contoso.example"] },
            "maxDays" => new ArgumentConstraint { MaxDays = 7 },
            _ => throw new ArgumentOutOfRangeException(nameof(form)),
        };
        var errors = ValidationErrors(Constrain(tool, argument, constraint));
        Assert.Contains(errors, e => e.Contains($"'{argument}'", StringComparison.Ordinal) && e.Contains(expectedType, StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("contoso")]
    [InlineData("contoso.example.")]
    [InlineData("contoso .example")]
    [InlineData("*.example")]
    [InlineData("Alex@contoso.example")]
    public void Recipient_domains_must_be_plain_domain_names(string domain)
    {
        var errors = ValidationErrors(Constrain("m365_send_email", "to", new ArgumentConstraint { Domains = [domain] }));
        Assert.Contains(errors, e => e.Contains("domain", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Constraint_bounds_and_empty_lists_are_validated()
    {
        Assert.Contains(ValidationErrors(Constrain("m365_send_email", "to", new ArgumentConstraint { Domains = [] })), e => e.Contains("'to'", StringComparison.Ordinal));
        Assert.Contains(ValidationErrors(Constrain("m365_send_email", "to", new ArgumentConstraint { Domains = ["contoso.example"], Max = 0 })), e => e.Contains("'to'", StringComparison.Ordinal));
        Assert.Contains(ValidationErrors(Constrain("m365_list_calendar_events", "start", new ArgumentConstraint { MaxDays = 0 })), e => e.Contains("'start'", StringComparison.Ordinal));
        Assert.Contains(ValidationErrors(Constrain("m365_post_teams_message", "team_id", new ArgumentConstraint { Allow = ["has space"] })), e => e.Contains("'team_id'", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(RuleEffect.Deny)]
    [InlineData(RuleEffect.RequireApproval)]
    public void Constraints_are_accepted_only_on_allow_rules(RuleEffect effect)
    {
        var errors = ValidationErrors(Constrain("m365_send_email", "to", new ArgumentConstraint { Domains = ["contoso.example"] }, effect));
        Assert.Contains(errors, e => e.Contains("only on allow rules", StringComparison.Ordinal));
    }

    [Fact]
    public void Schema_v1_documents_cannot_use_v2_features_and_v2_documents_validate_cleanly()
    {
        var v1 = PolicyTestData.BasePolicy() with
        {
            SchemaVersion = 1,
            AllowedTools = ["m365_user_profile"],
            Rules = [PolicyTestData.AllowReads(), PolicyTestData.ProfileReview()],
        };
        var v1Result = PolicyValidator.Validate(v1);
        Assert.Contains(v1Result.Errors, e => e.Contains("schemaVersion 2", StringComparison.Ordinal));

        var v2 = v1 with { SchemaVersion = 2 };
        var v2Result = PolicyValidator.Validate(v2);
        Assert.True(v2Result.IsValid, string.Join(" | ", v2Result.Errors));

        var constrained = PolicyTestData.BasePolicy() with
        {
            SchemaVersion = 2,
            AllowedTools = ["m365_send_email", "m365_post_teams_message", "m365_list_calendar_events"],
            Rules =
            [
                PolicyTestData.SendInternalOnly("contoso.example"),
                PolicyTestData.TeamsAllowList(),
                PolicyTestData.CalendarWeek(),
            ],
        };
        var constrainedResult = PolicyValidator.Validate(constrained);
        Assert.True(constrainedResult.IsValid, string.Join(" | ", constrainedResult.Errors));
    }

    [Fact]
    public void Constraint_on_a_tool_that_only_some_rule_tools_declare_warns_that_it_is_tool_specific()
    {
        var doc = PolicyTestData.BasePolicy() with
        {
            SchemaVersion = 2,
            AllowedTools = ["m365_send_email", "m365_user_profile"],
            Rules = [new PolicyRule
            {
                Id = "wide",
                Effect = RuleEffect.Allow,
                Tools = ["*"],
                Constraints = new Dictionary<string, ArgumentConstraint> { ["to"] = new ArgumentConstraint { Domains = ["contoso.example"] } },
            }],
        };
        var result = PolicyValidator.Validate(doc);
        Assert.True(result.IsValid, string.Join(" | ", result.Errors));
        Assert.Contains(result.Warnings, w => w.Contains("applies only to tools that declare", StringComparison.Ordinal));
    }

    // ----- Built-in evaluation: recipients (to), including bypass shapes ----------------------

    [Theory]
    [InlineData("alex@contoso.example", "allowed")]
    [InlineData("ALEX@CONTOSO.EXAMPLE", "allowed")]
    [InlineData("alex@external.test", "constraint_not_satisfied")]
    [InlineData("alex@mail.contoso.example", "constraint_not_satisfied")]
    [InlineData("alex@contoso.example.attacker.test", "constraint_not_satisfied")]
    [InlineData("alex@contoso-example.test", "constraint_not_satisfied")]
    [InlineData("Alex <alex@contoso.example>", "constraint_not_evaluable")]
    [InlineData("alex@contoso.example <evil@external.test>", "constraint_not_evaluable")]
    [InlineData("\"alex@contoso.example\"@external.test", "constraint_not_evaluable")]
    [InlineData("alex@contoso.example,evil@external.test", "constraint_not_evaluable")]
    [InlineData(" alex@contoso.example", "constraint_not_evaluable")]
    [InlineData("alex@contoso.example ", "constraint_not_evaluable")]
    [InlineData("alex@contoso.example\n", "constraint_not_evaluable")]
    [InlineData("alex@contoso.example.", "constraint_not_evaluable")]
    [InlineData("alex@contoso.example@external.test", "constraint_not_evaluable")]
    [InlineData("alex@contoso", "constraint_not_evaluable")]
    [InlineData("alex@cont\u043Eso.example", "constraint_not_evaluable")]
    [InlineData("", "constraint_not_evaluable")]
    [InlineData("alex", "constraint_not_evaluable")]
    public async Task Recipient_addresses_are_matched_exactly_by_domain_and_malformed_forms_deny(string address, string expectedReason)
    {
        var context = PolicyTestData.ToolContext("m365_send_email", PolicyTestData.Mail(address), [PolicyTestData.SendInternalOnly("contoso.example")]);
        var decision = await EvaluateAsync(context);
        if (expectedReason == "allowed")
        {
            Assert.Equal(PolicyOutcome.Allow, decision.Outcome);
            Assert.Equal("send-internal", decision.MatchedRuleId);
        }
        else
        {
            Assert.Equal(PolicyOutcome.Deny, decision.Outcome);
        }
        Assert.Equal(expectedReason, decision.ReasonCode);
    }

    [Fact]
    public async Task One_external_recipient_among_internal_ones_denies_the_whole_call()
    {
        var context = PolicyTestData.ToolContext("m365_send_email", PolicyTestData.Mail("alex@contoso.example", "x@external.test"), [PolicyTestData.SendInternalOnly("contoso.example")]);
        var decision = await EvaluateAsync(context);
        Assert.Equal(PolicyOutcome.Deny, decision.Outcome);
        Assert.Equal("constraint_not_satisfied", decision.ReasonCode);
    }

    [Fact]
    public async Task Recipient_count_above_max_is_not_satisfied_and_at_max_is_allowed()
    {
        var rule = Constrain("m365_send_email", "to", new ArgumentConstraint { Domains = ["contoso.example"], Max = 1 }) with { Operations = [ToolOperation.Write] };
        var over = await EvaluateAsync(PolicyTestData.ToolContext("m365_send_email", PolicyTestData.Mail("a@contoso.example", "b@contoso.example"), [rule]));
        Assert.Equal("constraint_not_satisfied", over.ReasonCode);
        var atMax = await EvaluateAsync(PolicyTestData.ToolContext("m365_send_email", PolicyTestData.Mail("a@contoso.example"), [rule]));
        Assert.Equal(PolicyOutcome.Allow, atMax.Outcome);
    }

    [Fact]
    public async Task Malformed_recipient_is_denied_even_when_an_unconstrained_allow_rule_also_matches()
    {
        var unconstrained = new PolicyRule { Id = "send-any", Effect = RuleEffect.Allow, Tools = ["m365_send_email"], Operations = [ToolOperation.Write] };
        var context = PolicyTestData.ToolContext("m365_send_email", PolicyTestData.Mail("Alex <alex@contoso.example>"), [PolicyTestData.SendInternalOnly("contoso.example"), unconstrained]);
        var decision = await EvaluateAsync(context);
        Assert.Equal(PolicyOutcome.Deny, decision.Outcome);
        Assert.Equal("constraint_not_evaluable", decision.ReasonCode);
    }

    [Fact]
    public async Task Missing_constrained_argument_is_denied_not_allowed()
    {
        var context = PolicyTestData.ToolContext("m365_send_email", null, [PolicyTestData.SendInternalOnly("contoso.example")]);
        var decision = await EvaluateAsync(context);
        Assert.Equal(PolicyOutcome.Deny, decision.Outcome);
        Assert.Equal("constraint_not_evaluable", decision.ReasonCode);
    }

    // ----- Built-in evaluation: date spans -----------------------------------------------------

    [Theory]
    [InlineData("2026-12-18T00:00:00Z", "2026-12-25T00:00:00Z", "allowed")]
    [InlineData("2026-12-18T01:00:00+01:00", "2026-12-25T00:00:00Z", "allowed")]
    [InlineData("2026-12-18T00:00:00Z", "2026-12-25T00:00:00.0000001Z", "constraint_not_satisfied")]
    [InlineData("2026-12-18T00:00:00Z", "2026-12-26T00:00:00Z", "constraint_not_satisfied")]
    [InlineData("2026-12-25T00:00:00Z", "2026-12-18T00:00:00Z", "constraint_not_satisfied")]
    [InlineData("2026-02-30T00:00:00Z", "2026-03-01T00:00:00Z", "constraint_not_evaluable")]
    [InlineData("2026-12-18T00:00:00", "2026-12-25T00:00:00Z", "constraint_not_evaluable")]
    [InlineData("2026-12-18 00:00:00Z", "2026-12-25T00:00:00Z", "constraint_not_evaluable")]
    [InlineData("2026-12-18T00:00:60Z", "2026-12-25T00:00:00Z", "constraint_not_evaluable")]
    [InlineData("2026-12-18T00:00:00+15:00", "2026-12-25T00:00:00Z", "constraint_not_evaluable")]
    [InlineData("0000-12-18T00:00:00Z", "2026-12-25T00:00:00Z", "constraint_not_evaluable")]
    [InlineData("2026-12-18T00:00:00Z", "not-a-date", "constraint_not_evaluable")]
    public async Task Calendar_span_is_capped_in_days_and_malformed_dates_deny(string start, string end, string expectedReason)
    {
        var context = PolicyTestData.ToolContext("m365_list_calendar_events", new { start, end }, [PolicyTestData.CalendarWeek()]);
        var decision = await EvaluateAsync(context);
        Assert.Equal(expectedReason == "allowed" ? PolicyOutcome.Allow : PolicyOutcome.Deny, decision.Outcome);
        Assert.Equal(expectedReason, decision.ReasonCode);
    }

    [Fact]
    public async Task Calendar_end_argument_missing_is_malformed()
    {
        var context = PolicyTestData.ToolContext("m365_list_calendar_events", new { start = "2026-12-18T00:00:00Z" }, [PolicyTestData.CalendarWeek()]);
        var decision = await EvaluateAsync(context);
        Assert.Equal("constraint_not_evaluable", decision.ReasonCode);
    }

    // ----- Built-in evaluation: identifiers ----------------------------------------------------

    [Theory]
    [InlineData("44444444-4444-4444-4444-444444444444", "19:general@thread.tacv2", "allowed")]
    [InlineData("44444444-4444-4444-4444-444444444444", "19:other@thread.tacv2", "constraint_not_satisfied")]
    [InlineData("55555555-5555-5555-5555-555555555555", "19:general@thread.tacv2", "constraint_not_satisfied")]
    [InlineData("44444444-4444-4444-4444-444444444444 ", "19:general@thread.tacv2", "constraint_not_satisfied")]
    [InlineData("", "19:general@thread.tacv2", "constraint_not_evaluable")]
    [InlineData("44444444-4444-4444-4444-444444444444", "", "constraint_not_evaluable")]
    public async Task Identifier_allow_lists_are_exact_and_empty_identifiers_are_malformed(string team, string channel, string expectedReason)
    {
        var context = PolicyTestData.ToolContext("m365_post_teams_message", new { team_id = team, channel_id = channel, message_text = "x" }, [PolicyTestData.TeamsAllowList()]);
        var decision = await EvaluateAsync(context);
        Assert.Equal(expectedReason == "allowed" ? PolicyOutcome.Allow : PolicyOutcome.Deny, decision.Outcome);
        Assert.Equal(expectedReason, decision.ReasonCode);
    }

    [Fact]
    public async Task Identifier_constraint_applies_only_to_the_tools_that_declare_it()
    {
        var siteRule = Constrain("m365_get_site", "site_id", new ArgumentConstraint { Allow = ["site-contoso-finance"] }) with { Operations = [ToolOperation.Read] };
        var allowed = await EvaluateAsync(PolicyTestData.ToolContext("m365_get_site", new { site_id = "site-contoso-finance" }, [siteRule]));
        Assert.Equal(PolicyOutcome.Allow, allowed.Outcome);

        var other = await EvaluateAsync(PolicyTestData.ToolContext("m365_get_site", new { site_id = "site-other" }, [siteRule]));
        Assert.Equal("constraint_not_satisfied", other.ReasonCode);

        // A tool that does not declare site_id is never matched by a rule that constrains it.
        var listSites = await EvaluateAsync(PolicyTestData.ToolContext("m365_list_sites", new { query = "finance" }, [siteRule with { Tools = ["*"] }]));
        Assert.Equal(PolicyOutcome.Deny, listSites.Outcome);
        Assert.Equal("no_matching_allow_rule", listSites.ReasonCode);
    }

    // ----- requireApproval ---------------------------------------------------------------------

    [Fact]
    public async Task Require_approval_adds_approval_to_an_otherwise_allowed_read()
    {
        var context = PolicyTestData.ToolContext("m365_user_profile", new { }, [PolicyTestData.AllowReads(), PolicyTestData.ProfileReview()]);
        var decision = await EvaluateAsync(context);
        Assert.Equal(PolicyOutcome.RequireApproval, decision.Outcome);
        Assert.Equal("approval_required_by_rule", decision.ReasonCode);
        Assert.Equal("profile-review", decision.MatchedRuleId);
        Assert.True(decision.IsAllowed);
    }

    [Fact]
    public async Task Require_approval_rule_cannot_grant_access_without_a_matching_allow_rule()
    {
        var decision = await EvaluateAsync(PolicyTestData.ToolContext("m365_user_profile", new { }, [PolicyTestData.ProfileReview()]));
        Assert.Equal(PolicyOutcome.Deny, decision.Outcome);
        Assert.Equal("no_matching_allow_rule", decision.ReasonCode);
    }

    [Fact]
    public async Task Deny_outranks_require_approval_and_require_approval_outranks_allow()
    {
        var deny = new PolicyRule { Id = "deny-profile", Effect = RuleEffect.Deny, Tools = ["m365_user_profile"] };
        var decision = await EvaluateAsync(PolicyTestData.ToolContext("m365_user_profile", new { }, [deny, PolicyTestData.AllowReads(), PolicyTestData.ProfileReview()]));
        Assert.Equal(PolicyOutcome.Deny, decision.Outcome);
        Assert.Equal("denied_by_rule", decision.ReasonCode);
    }

    [Fact]
    public void Require_approval_decision_is_not_a_silent_allow_for_the_pipeline()
    {
        var tool = ToolCatalog.Get("m365_user_profile");
        Assert.True(PolicyApprovalRules.RequiresHumanApproval(tool, PolicyOutcome.RequireApproval));
        Assert.False(PolicyApprovalRules.RequiresHumanApproval(tool, PolicyOutcome.Allow));
    }

    [Fact]
    public async Task No_policy_document_can_remove_structural_approval_from_a_write()
    {
        // Every write tool, under every single-rule shape that could produce an allow, still needs a human.
        var shapes = new Func<PolicyRule[]>[]
        {
            () => [new PolicyRule { Id = "allow-writes", Effect = RuleEffect.Allow, Tools = ["*"], Operations = [ToolOperation.Write] }],
            () => [new PolicyRule { Id = "allow-writes", Effect = RuleEffect.Allow, Tools = ["*"] }, new PolicyRule { Id = "review", Effect = RuleEffect.RequireApproval, Tools = ["*"] }],
            () => [new PolicyRule { Id = "allow-writes", Effect = RuleEffect.Allow, Tools = ["*"] }, new PolicyRule { Id = "nothing", Effect = RuleEffect.Deny, Tools = ["m365_none"] }],
        };
        var writeTools = ToolCatalog.All.Where(t => t.Operation == ToolOperation.Write);
        foreach (var tool in writeTools)
        {
            foreach (var shape in shapes)
            {
                var args = tool.Name == "m365_send_email"
                    ? (object)PolicyTestData.Mail("alex@contoso.example")
                    : new { team_id = "44444444-4444-4444-4444-444444444444", channel_id = "19:general@thread.tacv2", message_text = "x" };
                var decision = await EvaluateAsync(PolicyTestData.ToolContext(tool.Name, args, shape(), [tool.Name]));
                if (decision.Outcome == PolicyOutcome.Deny) continue;
                Assert.True(PolicyApprovalRules.RequiresHumanApproval(tool, decision.Outcome), $"{tool.Name} reached execution without approval under {decision.Outcome}.");
            }
        }
    }

    // ----- Compatibility -----------------------------------------------------------------------

    [Fact]
    public async Task Legacy_v1_document_serializes_byte_for_byte_and_evaluates_as_before()
    {
        var document = PolicyJson.Deserialize(LegacyV1Document);
        Assert.Equal(LegacyV1Document, PolicyJson.Serialize(document));
        Assert.True(PolicyValidator.Validate(document).IsValid);

        var context = PolicyTestData.BaseContext() with
        {
            Policy = document,
            Tool = ToolCatalog.Get("m365_user_profile"),
            AgentAllowedTools = ["m365_user_profile"],
            AgentAllowedTenants = ["11111111-1111-1111-1111-111111111111"],
            TenantId = "11111111-1111-1111-1111-111111111111",
            NowUtc = new DateTimeOffset(2026, 12, 18, 10, 0, 0, TimeSpan.Zero),
        };
        var decision = await EvaluateAsync(context);
        Assert.Equal(PolicyOutcome.Allow, decision.Outcome);
        Assert.Equal("allow-assigned-reads", decision.MatchedRuleId);
    }
}
