using System.Text.Json;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Policy;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Policy;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

[Trait("Category", "Policy")]
public sealed class PolicyTests
{
    [Fact]
    public async Task Builtin_evaluator_matches_all_deny_by_default_policy_cases()
    {
        var evaluator = new BuiltInPolicyEvaluator();
        foreach (var testCase in PolicyTestData.Cases())
        {
            var result = await evaluator.EvaluateAsync(testCase.Context, CancellationToken.None);
            Assert.True(testCase.ExpectedOutcome == result.Outcome,
                $"{testCase.Name}: expected {testCase.ExpectedOutcome}, got {result.Outcome} ({result.ReasonCode})");
            Assert.True(testCase.ExpectedReasonCode == result.ReasonCode,
                $"{testCase.Name}: expected reason {testCase.ExpectedReasonCode}, got {result.ReasonCode}");
            Assert.True(testCase.ExpectedRuleId == result.MatchedRuleId,
                $"{testCase.Name}: expected rule {testCase.ExpectedRuleId ?? "<null>"}, got {result.MatchedRuleId ?? "<null>"}");
        }
    }

    [Fact]
    public void Validator_accepts_seed_style_policy_and_returns_no_errors()
    {
        var result = PolicyValidator.Validate(PolicyTestData.BasePolicy());
        Assert.True(result.IsValid, string.Join(" | ", result.Errors));
        Assert.DoesNotContain(result.Warnings, w => w.Contains("shadowed", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Validator_rejects_null_rule_and_time_window_entries_as_validation_errors()
    {
        var nullRuleJson = """{"schemaVersion":1,"rules":[null]}""";
        var (nullRuleDocument, nullRuleValidation, nullRuleParseError) = M365Gateway.Infrastructure.Admin.RegistryService.ParseAndValidatePolicy(nullRuleJson);
        Assert.Null(nullRuleParseError);
        Assert.NotNull(nullRuleDocument);
        Assert.NotNull(nullRuleValidation);
        Assert.False(nullRuleValidation!.IsValid);
        Assert.Contains(nullRuleValidation.Errors, error => error.Contains("rules must not contain null entries", StringComparison.Ordinal));

        var nullWindowJson = """{"schemaVersion":1,"rules":[{"id":"r","effect":"allow","tools":["m365_user_profile"],"timeWindowsUtc":[null]}]}""";
        var nullWindowDocument = PolicyJson.Deserialize(nullWindowJson);
        var nullWindowResult = PolicyValidator.Validate(nullWindowDocument);
        Assert.False(nullWindowResult.IsValid);
        Assert.Contains(nullWindowResult.Errors, error => error.Contains("timeWindowsUtc must not contain null entries", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("tenant-wildcard")]
    [InlineData("unknown-tool")]
    [InlineData("missing-rate-limit")]
    [InlineData("invalid-time-window")]
    [InlineData("bad-pattern")]
    [InlineData("duplicate-rule")]
    [InlineData("invalid-ttl")]
    [InlineData("empty-auth-modes")]
    public void Validator_rejects_unsafe_or_malformed_documents(string mutation)
    {
        var doc = PolicyTestData.BasePolicy();
        doc = mutation switch
        {
            "tenant-wildcard" => doc with { AllowedTenants = ["*"] },
            "unknown-tool" => doc with { AllowedTools = ["raw_graph_request"] },
            "missing-rate-limit" => doc with { RateLimits = new Dictionary<string, int> { ["search"] = 30 } },
            "invalid-time-window" => doc with { Rules = [PolicyTestData.AllowReads() with { TimeWindowsUtc = [new TimeWindowUtc { Start = "17:00", End = "08:00" }] }] },
            "bad-pattern" => doc with { DeniedTools = ["m365*user"] },
            "duplicate-rule" => doc with { Rules = [PolicyTestData.AllowReads("same-id"), PolicyTestData.AllowReads("same-id")] },
            "invalid-ttl" => doc with { ApprovalTtlMinutes = 0 },
            "empty-auth-modes" => doc with { AllowedAuthModes = [] },
            _ => throw new ArgumentOutOfRangeException(nameof(mutation)),
        };
        var result = PolicyValidator.Validate(doc);
        Assert.False(result.IsValid);
        Assert.NotEmpty(result.Errors);
    }

    [Fact]
    public void Validator_warns_when_allow_rule_is_shadowed_by_deny_rule()
    {
        var doc = PolicyTestData.BasePolicy() with
        {
            Rules = [PolicyTestData.AllowReads(), new PolicyRule { Id = "deny-all", Effect = RuleEffect.Deny, Tools = ["*"] }],
        };
        var result = PolicyValidator.Validate(doc);
        Assert.True(result.IsValid);
        Assert.Contains(result.Warnings, w => w.Contains("shadowed", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Policy_json_is_strict_about_unknown_fields_and_enum_values()
    {
        var valid = PolicyJson.Serialize(PolicyTestData.BasePolicy());
        var parsed = PolicyJson.Deserialize(valid);
        Assert.Equal(1, parsed.SchemaVersion);
        Assert.Contains(AuthenticationMode.MockDelegated, parsed.AllowedAuthModes);

        var withUnknown = valid.TrimEnd('}') + ",\"defaultEffect\":\"allow\"}";
        Assert.Throws<JsonException>(() => PolicyJson.Deserialize(withUnknown));

        var withBadMode = valid.Replace("mockDelegated", "rootAccess", StringComparison.Ordinal);
        Assert.Throws<JsonException>(() => PolicyJson.Deserialize(withBadMode));
    }

    [Fact]
    public async Task Policy_engine_rejects_unknown_engine_configuration_fail_closed()
    {
        var settings = Microsoft.Extensions.Options.Options.Create(new M365Gateway.Infrastructure.Configuration.GatewaySettings
        {
            Policy = new M365Gateway.Infrastructure.Configuration.PolicySettings { Engine = "AllowEverything" },
        });
        var factory = new SimpleHttpClientFactory();
        var builtIn = new BuiltInPolicyEvaluator();
        var opa = new OpaPolicyEvaluator(factory, settings, TimeProvider.System, Microsoft.Extensions.Logging.Abstractions.NullLogger<OpaPolicyEvaluator>.Instance);
        var engine = new PolicyEngine(builtIn, opa, settings, Microsoft.Extensions.Logging.Abstractions.NullLogger<PolicyEngine>.Instance);

        var decision = await engine.EvaluateAsync(PolicyTestData.BaseContext(), CancellationToken.None);
        Assert.Equal(PolicyOutcome.Deny, decision.Outcome);
        Assert.Equal("policy_engine_not_configured", decision.ReasonCode);
        var health = await engine.CheckHealthAsync(CancellationToken.None);
        Assert.False(health.Healthy);
    }
}
