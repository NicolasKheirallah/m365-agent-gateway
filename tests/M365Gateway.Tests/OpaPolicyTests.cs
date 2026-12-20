using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using M365Gateway.Core.Policy;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.Policy;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

[Trait("Category", "OPA")]
public sealed class OpaPolicyTests
{
    private static OpaPolicyEvaluator CreateEvaluator(string baseUrl, int timeoutMs = 2000, IHttpClientFactory? factory = null)
    {
        var settings = Options.Create(new GatewaySettings
        {
            Policy = new PolicySettings
            {
                Engine = "Opa",
                OpaBaseUrl = baseUrl,
                OpaDecisionPath = "m365/gateway/decision",
                OpaTimeoutMilliseconds = timeoutMs,
            },
        });
        return new OpaPolicyEvaluator(factory ?? new SimpleHttpClientFactory(), settings, TimeProvider.System, NullLogger<OpaPolicyEvaluator>.Instance);
    }

    [Fact]
    public async Task Opa_decision_point_matches_in_process_reference_for_all_shared_cases()
    {
        await using var server = await OpaTestServer.StartAsync();
        var builtIn = new BuiltInPolicyEvaluator();
        var opa = CreateEvaluator(server.BaseUrl, 3000);
        var selected = new PolicyEngine(
            builtIn,
            opa,
            Options.Create(new GatewaySettings { Policy = new PolicySettings { Engine = "Opa", OpaBaseUrl = server.BaseUrl } }),
            NullLogger<PolicyEngine>.Instance);

        Assert.Equal("opa", selected.Name);
        foreach (var testCase in PolicyTestData.Cases())
        {
            var expected = await builtIn.EvaluateAsync(testCase.Context, CancellationToken.None);
            var actual = await opa.EvaluateAsync(testCase.Context, CancellationToken.None);
            // OPA is also held to the expected table, not only to agreement with the built-in engine.
            // Agreement alone would pass if both engines were wrong in the same way.
            Assert.True(testCase.ExpectedOutcome == actual.Outcome,
                $"{testCase.Name}: expected {testCase.ExpectedOutcome}, OPA returned {actual.Outcome} ({actual.ReasonCode})");
            Assert.True(testCase.ExpectedReasonCode == actual.ReasonCode,
                $"{testCase.Name}: expected reason {testCase.ExpectedReasonCode}, OPA returned {actual.ReasonCode}");
            Assert.True(testCase.ExpectedRuleId == actual.MatchedRuleId,
                $"{testCase.Name}: expected rule {testCase.ExpectedRuleId ?? "<null>"}, OPA returned {actual.MatchedRuleId ?? "<null>"}");
            Assert.True(expected.Outcome == actual.Outcome,
                $"{testCase.Name}: built-in={expected.Outcome}/{expected.ReasonCode}, OPA={actual.Outcome}/{actual.ReasonCode}");
            Assert.True(expected.ReasonCode == actual.ReasonCode,
                $"{testCase.Name}: built-in reason={expected.ReasonCode}, OPA reason={actual.ReasonCode}");
            Assert.True(expected.MatchedRuleId == actual.MatchedRuleId,
                $"{testCase.Name}: built-in rule={expected.MatchedRuleId ?? "<null>"}, OPA rule={actual.MatchedRuleId ?? "<null>"}");
            Assert.Equal("opa", actual.Engine);
        }

        var selectedDecision = await selected.EvaluateAsync(PolicyTestData.BaseContext(), CancellationToken.None);
        Assert.Equal(PolicyOutcome.Allow, selectedDecision.Outcome);
        Assert.Equal("opa", selectedDecision.Engine);
        var health = await selected.CheckHealthAsync(CancellationToken.None);
        Assert.True(health.Healthy, health.Summary);
    }

    [Fact]
    public async Task Opa_http_error_invalid_json_missing_result_and_unknown_outcome_fail_closed()
    {
        async Task<PolicyDecision> EvaluateWith(HttpStatusCode status, string body, bool throwNetwork = false)
        {
            var handler = new DelegateHandler((_, _) =>
            {
                if (throwNetwork) throw new HttpRequestException("network down");
                return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
            });
            var factory = new SimpleHttpClientFactory(_ => new HttpClient(handler));
            var evaluator = CreateEvaluator("http://opa.invalid", 1000, factory);
            return await evaluator.EvaluateAsync(PolicyTestData.BaseContext(), CancellationToken.None);
        }

        var httpError = await EvaluateWith(HttpStatusCode.InternalServerError, "{}");
        Assert.Equal(PolicyOutcome.Deny, httpError.Outcome);
        Assert.Equal("opa_unavailable", httpError.ReasonCode);

        var network = await EvaluateWith(HttpStatusCode.OK, "{}", throwNetwork: true);
        Assert.Equal(PolicyOutcome.Deny, network.Outcome);
        Assert.Equal("opa_unavailable", network.ReasonCode);

        var malformed = await EvaluateWith(HttpStatusCode.OK, "not-json");
        Assert.Equal(PolicyOutcome.Deny, malformed.Outcome);
        Assert.Equal("opa_invalid_response", malformed.ReasonCode);

        var missingResult = await EvaluateWith(HttpStatusCode.OK, "{}");
        Assert.Equal(PolicyOutcome.Deny, missingResult.Outcome);
        Assert.Equal("opa_invalid_response", missingResult.ReasonCode);

        var unknownOutcome = await EvaluateWith(HttpStatusCode.OK, """{"result":{"outcome":"maybe"}}""");
        Assert.Equal(PolicyOutcome.Deny, unknownOutcome.Outcome);
        Assert.Equal("opa_invalid_response", unknownOutcome.ReasonCode);
    }

    [Fact]
    public async Task Opa_timeout_fails_closed_but_outer_cancellation_propagates()
    {
        var handler = new DelegateHandler(async (_, ct) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var factory = new SimpleHttpClientFactory(_ => new HttpClient(handler));
        var evaluator = CreateEvaluator("http://opa.invalid", 50, factory);

        var timedOut = await evaluator.EvaluateAsync(PolicyTestData.BaseContext(), CancellationToken.None);
        Assert.Equal(PolicyOutcome.Deny, timedOut.Outcome);
        Assert.Equal("opa_timeout", timedOut.ReasonCode);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            evaluator.EvaluateAsync(PolicyTestData.BaseContext(), cts.Token));
    }

    [Fact]
    public async Task Opa_valid_allow_and_deny_responses_are_mapped_without_trusting_extra_fields()
    {
        var handler = new DelegateHandler((request, _) =>
        {
            var path = request.RequestUri?.AbsolutePath;
            var body = path == "/v1/data/m365/gateway/decision"
                ? """{"result":{"outcome":"allow","matched_rule_id":"allow-x","extra":"ignored"}}"""
                : path == "/v1/data/deny"
                    ? """{"result":{"outcome":"deny","reason_code":"denied_by_rule","matched_rule_id":"deny-y"}}"""
                    : "{}";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        });
        var factory = new SimpleHttpClientFactory(_ => new HttpClient(handler));
        var allowEvaluator = CreateEvaluator("http://opa.invalid", 1000, factory);
        var allow = await allowEvaluator.EvaluateAsync(PolicyTestData.BaseContext(), CancellationToken.None);
        Assert.Equal(PolicyOutcome.Allow, allow.Outcome);
        Assert.Equal("allow-x", allow.MatchedRuleId);
        Assert.Equal("opa", allow.Engine);

        var settings = Options.Create(new GatewaySettings { Policy = new PolicySettings { Engine = "Opa", OpaBaseUrl = "http://opa.invalid", OpaDecisionPath = "deny" } });
        var denyEvaluator = new OpaPolicyEvaluator(factory, settings, TimeProvider.System, NullLogger<OpaPolicyEvaluator>.Instance);
        var deny = await denyEvaluator.EvaluateAsync(PolicyTestData.BaseContext(), CancellationToken.None);
        Assert.Equal(PolicyOutcome.Deny, deny.Outcome);
        Assert.Equal("denied_by_rule", deny.ReasonCode);
        Assert.Equal("deny-y", deny.MatchedRuleId);
    }

    [Theory]
    [InlineData("recipient domain satisfied")]
    [InlineData("recipient external domain not satisfied")]
    [InlineData("require approval adds approval to an allowed read")]
    [InlineData("group allow rule matches a member")]
    [InlineData("group deny rule applies to a member")]
    public async Task Allow_from_an_outdated_rego_policy_is_denied_when_the_document_uses_newer_schema_features(string caseName)
    {
        // The pre-v2 Rego ignores constraints and requireApproval rules and answers with a plain allow.
        var handler = new DelegateHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"result":{"outcome":"allow","reason_code":"allowed","matched_rule_id":"any"}}""", Encoding.UTF8, "application/json"),
        }));
        var evaluator = CreateEvaluator("http://opa.invalid", 1000, new SimpleHttpClientFactory(_ => new HttpClient(handler)));
        var context = PolicyTestData.Cases().Single(c => c.Name == caseName).Context;

        var decision = await evaluator.EvaluateAsync(context, CancellationToken.None);

        Assert.Equal(PolicyOutcome.Deny, decision.Outcome);
        Assert.Equal("opa_policy_outdated", decision.ReasonCode);
    }

    private sealed class DelegateHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            handler(request, cancellationToken);
    }
}
