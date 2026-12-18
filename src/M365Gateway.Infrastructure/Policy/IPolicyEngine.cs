using M365Gateway.Core.Policy;

namespace M365Gateway.Infrastructure.Policy;

public sealed record PolicyEngineHealth(bool Healthy, string Summary, string Engine, DateTimeOffset CheckedAt);

public interface IPolicyEngine
{
    string Name { get; }
    Task<PolicyDecision> EvaluateAsync(PolicyEvaluationContext context, CancellationToken cancellationToken);
    Task<PolicyEngineHealth> CheckHealthAsync(CancellationToken cancellationToken);
}
