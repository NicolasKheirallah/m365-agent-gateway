using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using M365Gateway.Core.Policy;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.Policy;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// Decision explanations (AGW-POL-009). The explanation is for administrator simulation only: it must
/// report the same decision as the evaluator, name every unmet condition, and say so when an engine
/// (OPA) cannot explain a decision rather than guess at one.
/// </summary>
[Trait("Category", "Policy")]
public sealed class PolicyExplanationTests
{
    [Fact]
    public async Task Explanation_reports_the_same_decision_as_evaluate_for_every_shared_parity_case()
    {
        IPolicyEngine engine = new BuiltInPolicyEvaluator();
        foreach (var testCase in PolicyTestData.Cases())
        {
            var evaluated = await engine.EvaluateAsync(testCase.Context, CancellationToken.None);
            var explained = await engine.ExplainAsync(testCase.Context, CancellationToken.None);

            Assert.Equal(evaluated.Outcome, explained.Decision.Outcome);
            Assert.Equal(evaluated.ReasonCode, explained.Decision.ReasonCode);
            Assert.Equal(evaluated.MatchedRuleId, explained.Decision.MatchedRuleId);
            Assert.True(explained.Explanation.Available, testCase.Name);
            Assert.Equal("builtin", explained.Explanation.Engine);
            Assert.Equal(testCase.ExpectedOutcome, explained.Decision.Outcome);
        }
    }

    [Fact]
    public async Task Unmet_conditions_name_each_failed_condition_of_a_rule_that_did_not_apply()
    {
        var context = PolicyTestData.BaseContext() with
        {
            Policy = PolicyTestData.BasePolicy() with
            {
                Rules =
                [
                    PolicyTestData.AllowReads(),
                    new PolicyRule
                    {
                        Id = "deny-other-tenant",
                        Effect = RuleEffect.Deny,
                        Tenants = ["tenant-z"],
                        Operations = [ToolOperation.Write],
                    },
                ],
            },
        };

        var result = await new BuiltInPolicyEvaluator().ExplainAsync(context, CancellationToken.None);

        Assert.Equal(PolicyOutcome.Allow, result.Decision.Outcome);
        Assert.Equal("allow-reads", result.Decision.MatchedRuleId);
        Assert.Equal("allow-reads", result.Explanation.DecisiveRuleId);
        Assert.Equal("allow_rule", result.Explanation.DecisiveStep);

        var denied = Assert.Single(result.Explanation.Rules, r => r.RuleId == "deny-other-tenant");
        Assert.False(denied.ConditionsMet);
        Assert.False(denied.Applies);
        Assert.Contains(denied.UnmetConditions, c => c.Condition == "tenants" && c.Expected == "tenant-z" && c.Actual == "tenant-a");
        Assert.Contains(denied.UnmetConditions, c => c.Condition == "operations" && c.Expected == "write" && c.Actual == "read");

        var allowed = Assert.Single(result.Explanation.Rules, r => r.RuleId == "allow-reads");
        Assert.True(allowed.ConditionsMet);
        Assert.True(allowed.Applies);
        Assert.Empty(allowed.UnmetConditions);
    }

    [Fact]
    public async Task Constraint_states_are_listed_per_argument_and_the_decision_names_the_constraint_step()
    {
        var context = PolicyTestData.ToolContext(
            "m365_send_email",
            PolicyTestData.Mail("someone@external.example"),
            [PolicyTestData.SendInternalOnly("contoso.example")]);

        var result = await new BuiltInPolicyEvaluator().ExplainAsync(context, CancellationToken.None);

        Assert.Equal(PolicyOutcome.Deny, result.Decision.Outcome);
        Assert.Equal("constraint_not_satisfied", result.Decision.ReasonCode);
        Assert.Equal("constraint", result.Explanation.DecisiveStep);
        var rule = Assert.Single(result.Explanation.Rules, r => r.RuleId == "send-internal");
        Assert.True(rule.ConditionsMet);
        Assert.False(rule.Applies);
        var check = Assert.Single(rule.Constraints);
        Assert.Equal("to", check.Argument);
        Assert.Equal("recipients", check.Type);
        Assert.Equal("violated", check.State);
    }

    [Fact]
    public async Task Guard_trace_stops_at_the_first_failing_guard_and_names_it()
    {
        var context = PolicyTestData.BaseContext() with { AgentAllowedTools = [] };

        var result = await new BuiltInPolicyEvaluator().ExplainAsync(context, CancellationToken.None);

        Assert.Equal("tool_not_assigned_to_agent", result.Decision.ReasonCode);
        Assert.Equal("guard", result.Explanation.DecisiveStep);
        var guard = Assert.Single(result.Explanation.Guards);
        Assert.Equal("agent_tool_assignment", guard.Name);
        Assert.False(guard.Passed);
        Assert.Empty(result.Explanation.Rules);
    }

    [Fact]
    public async Task Guards_that_pass_are_listed_before_the_rules_are_checked()
    {
        var result = await new BuiltInPolicyEvaluator().ExplainAsync(PolicyTestData.BaseContext(), CancellationToken.None);

        Assert.Equal(PolicyOutcome.Allow, result.Decision.Outcome);
        Assert.Equal(7, result.Explanation.Guards.Count);
        Assert.All(result.Explanation.Guards, guard => Assert.True(guard.Passed, guard.Name));
        Assert.Equal("agent_tool_assignment", result.Explanation.Guards[0].Name);
        Assert.Equal("rate_limit_configured", result.Explanation.Guards[^1].Name);
    }

    [Fact]
    public async Task Opa_decisions_are_marked_unexplained_instead_of_being_reconstructed()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                """{"result":{"outcome":"allow","reason_code":"allowed","matched_rule_id":"allow-reads","policy_schema":2}}""",
                Encoding.UTF8,
                "application/json"),
        });
        var settings = Options.Create(new GatewaySettings
        {
            Policy = new PolicySettings { Engine = "Opa", OpaBaseUrl = "http://opa.test", OpaDecisionPath = "m365/gateway/decision", OpaTimeoutMilliseconds = 2000 },
        });
        var opa = new OpaPolicyEvaluator(new SimpleHttpClientFactory(_ => new HttpClient(handler)), settings, TimeProvider.System, NullLogger<OpaPolicyEvaluator>.Instance);

        var result = await opa.ExplainAsync(PolicyTestData.BaseContext(), CancellationToken.None);

        Assert.Equal(PolicyOutcome.Allow, result.Decision.Outcome);
        Assert.Equal("allow-reads", result.Decision.MatchedRuleId);
        Assert.Equal("opa", result.Decision.Engine);
        Assert.False(result.Explanation.Available);
        Assert.Equal("opa", result.Explanation.Engine);
        Assert.Contains("built-in", result.Explanation.UnavailableReason);
        Assert.Empty(result.Explanation.Guards);
        Assert.Empty(result.Explanation.Rules);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }
}
