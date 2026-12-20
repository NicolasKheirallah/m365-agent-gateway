using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using M365Gateway.Core.Policy;
using M365Gateway.Infrastructure.Configuration;

namespace M365Gateway.Infrastructure.Policy;

/// <summary>
/// Optional Open Policy Agent decision point. Any transport, timeout, HTTP, or parse failure
/// results in a deny; OPA can never cause a fail-open decision.
/// </summary>
public sealed class OpaPolicyEvaluator(
    IHttpClientFactory httpClientFactory,
    IOptions<GatewaySettings> settings,
    TimeProvider timeProvider,
    ILogger<OpaPolicyEvaluator> logger) : IPolicyEngine
{
    public const string HttpClientName = "opa";
    public const string EngineName = "opa";
    public string Name => EngineName;

    private PolicySettings Config => settings.Value.Policy;

    public async Task<PolicyDecision> EvaluateAsync(PolicyEvaluationContext context, CancellationToken cancellationToken)
    {
        var path = Config.OpaDecisionPath.Trim('/');
        var url = $"{Config.OpaBaseUrl.TrimEnd('/')}/v1/data/{path}";
        var payload = PolicyEvaluationInput.SerializeRequest(context);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Math.Clamp(Config.OpaTimeoutMilliseconds, 50, 30000));

        try
        {
            var client = httpClientFactory.CreateClient(HttpClientName);
            using var content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var response = await client.PostAsync(url, content, timeout.Token);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("OPA decision request failed with HTTP {StatusCode}; denying request.", (int)response.StatusCode);
                return OpaDeny("opa_unavailable", "The policy decision point returned an error.");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: timeout.Token);
            if (!document.RootElement.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Object)
            {
                return OpaDeny("opa_invalid_response", "The policy decision point returned an invalid response.");
            }

            var outcome = result.TryGetProperty("outcome", out var outcomeElement) && outcomeElement.ValueKind == JsonValueKind.String
                ? outcomeElement.GetString()
                : null;

            if (outcome == "allow")
            {
                // An older Rego file ignores constraints and requireApproval rules and would allow the call.
                var enforcedSchema = result.TryGetProperty("policy_schema", out var schemaElement) && schemaElement.ValueKind == JsonValueKind.Number && schemaElement.TryGetInt32(out var schema) ? schema : 1;
                if (enforcedSchema < PolicySchema.RequiredVersion(context.Policy))
                {
                    logger.LogError("OPA runs an outdated gateway policy (schema {EnforcedSchema}); denying a request whose policy document needs a newer one. Deploy the gateway.rego of this release.", enforcedSchema);
                    return OpaDeny("opa_policy_outdated", "The policy decision point does not support this policy's rules.");
                }
                var ruleId = result.TryGetProperty("matched_rule_id", out var ruleElement) && ruleElement.ValueKind == JsonValueKind.String
                    ? ruleElement.GetString()
                    : null;
                return PolicyDecision.Allow(EngineName, ruleId);
            }

            if (outcome == "require_approval")
            {
                // Approval can only be added. Without a rule id the response is not trusted (fail closed).
                var approvalRuleId = result.TryGetProperty("matched_rule_id", out var approvalRuleElement) && approvalRuleElement.ValueKind == JsonValueKind.String
                    ? approvalRuleElement.GetString()
                    : null;
                if (string.IsNullOrEmpty(approvalRuleId))
                {
                    return OpaDeny("opa_invalid_response", "The policy decision point returned an invalid response.");
                }
                return PolicyDecision.RequireApproval(EngineName, approvalRuleId);
            }

            if (outcome == "deny")
            {
                var code = result.TryGetProperty("reason_code", out var codeElement) && codeElement.ValueKind == JsonValueKind.String
                    ? codeElement.GetString() ?? "denied_by_policy"
                    : "denied_by_policy";
                var ruleId = result.TryGetProperty("matched_rule_id", out var ruleElement) && ruleElement.ValueKind == JsonValueKind.String
                    ? ruleElement.GetString()
                    : null;
                return PolicyDecision.Deny(code, "The request was denied by the external policy engine.", EngineName, ruleId);
            }

            return OpaDeny("opa_invalid_response", "The policy decision point returned an unrecognized decision.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning("OPA decision request timed out; denying request.");
            return OpaDeny("opa_timeout", "The policy decision point timed out.");
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning("OPA decision request failed ({ErrorType}); denying request.", ex.GetType().Name);
            return OpaDeny("opa_unavailable", "The policy decision point is unavailable.");
        }
        catch (JsonException)
        {
            logger.LogWarning("OPA decision response was not valid JSON; denying request.");
            return OpaDeny("opa_invalid_response", "The policy decision point returned an invalid response.");
        }
    }

    /// <summary>OPA returns the outcome, reason code and matched rule only, so no per-condition explanation is reconstructed.</summary>
    public async Task<PolicyEvaluation> ExplainAsync(PolicyEvaluationContext context, CancellationToken cancellationToken)
    {
        var decision = await EvaluateAsync(context, cancellationToken);
        return new PolicyEvaluation(decision, PolicyExplanation.Unavailable(EngineName,
            "The OPA engine returns the outcome, reason code and matched rule only. Per-condition explanations come from the built-in engine."));
    }

    public async Task<PolicyEngineHealth> CheckHealthAsync(CancellationToken cancellationToken)
    {
        var checkedAt = timeProvider.GetUtcNow();
        try
        {
            var client = httpClientFactory.CreateClient(HttpClientName);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(Math.Clamp(Config.OpaTimeoutMilliseconds, 50, 30000));
            using var response = await client.GetAsync($"{Config.OpaBaseUrl.TrimEnd('/')}/health", timeout.Token);
            return response.IsSuccessStatusCode
                ? new PolicyEngineHealth(true, "OPA is reachable. Decision failures still deny closed.", EngineName, checkedAt)
                : new PolicyEngineHealth(false, $"OPA health endpoint returned HTTP {(int)response.StatusCode}.", EngineName, checkedAt);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            return new PolicyEngineHealth(false, "OPA is unreachable; all requests will be denied until it recovers.", EngineName, checkedAt);
        }
    }

    private static PolicyDecision OpaDeny(string code, string reason) =>
        PolicyDecision.Deny(code, reason, EngineName);
}
