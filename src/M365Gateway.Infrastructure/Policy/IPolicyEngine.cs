using M365Gateway.Core.Policy;

namespace M365Gateway.Infrastructure.Policy;

public sealed record PolicyEngineHealth(bool Healthy, string Summary, string Engine, DateTimeOffset CheckedAt);

public interface IPolicyEngine
{
    string Name { get; }
    Task<PolicyDecision> EvaluateAsync(PolicyEvaluationContext context, CancellationToken cancellationToken);
    Task<PolicyEngineHealth> CheckHealthAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Decision plus administrator explanation (AGW-POL-009). The default reports the decision as unexplained, so an
    /// engine that cannot explain says so. The built-in engine overrides it with per-condition detail.
    /// </summary>
    async Task<PolicyEvaluation> ExplainAsync(PolicyEvaluationContext context, CancellationToken cancellationToken)
    {
        var decision = await EvaluateAsync(context, cancellationToken);
        return new PolicyEvaluation(decision, PolicyExplanation.Unavailable(decision.Engine, "This engine does not return per-condition detail."));
    }
}
