using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using M365Gateway.Core.Policy;
using M365Gateway.Infrastructure.Configuration;

namespace M365Gateway.Infrastructure.Policy;

/// <summary>Selects the configured policy engine; configuration mistakes fail closed.</summary>
public sealed class PolicyEngine(
    BuiltInPolicyEvaluator builtIn,
    OpaPolicyEvaluator opa,
    IOptions<GatewaySettings> settings,
    ILogger<PolicyEngine> logger) : IPolicyEngine
{
    private readonly string _configured = settings.Value.Policy.Engine?.Trim() ?? "BuiltIn";

    public string Name => _configured.ToLowerInvariant() switch
    {
        "builtin" or "built-in" => BuiltInPolicyEvaluator.EngineName,
        "opa" => OpaPolicyEvaluator.EngineName,
        _ => "invalid-configuration",
    };

    public Task<PolicyDecision> EvaluateAsync(PolicyEvaluationContext context, CancellationToken cancellationToken)
    {
        var selected = Name;
        return selected switch
        {
            BuiltInPolicyEvaluator.EngineName => builtIn.EvaluateAsync(context, cancellationToken),
            OpaPolicyEvaluator.EngineName => opa.EvaluateAsync(context, cancellationToken),
            _ => Task.FromResult(PolicyDecision.Deny(
                "policy_engine_not_configured",
                $"Unknown policy engine configuration '{_configured}'. Allowed values are BuiltIn and Opa.",
                "invalid-configuration")),
        };
    }

    public async Task<PolicyEvaluation> ExplainAsync(PolicyEvaluationContext context, CancellationToken cancellationToken)
    {
        var selected = Name;
        if (selected == BuiltInPolicyEvaluator.EngineName) return await builtIn.ExplainAsync(context, cancellationToken);
        if (selected == OpaPolicyEvaluator.EngineName) return await opa.ExplainAsync(context, cancellationToken);
        var decision = await EvaluateAsync(context, cancellationToken);
        return new PolicyEvaluation(decision, PolicyExplanation.Unavailable(selected, "The configured policy engine is not valid, so no decision was explained."));
    }

    public Task<PolicyEngineHealth> CheckHealthAsync(CancellationToken cancellationToken)
    {
        if (Name == BuiltInPolicyEvaluator.EngineName)
        {
            return builtIn.CheckHealthAsync(cancellationToken);
        }
        if (Name == OpaPolicyEvaluator.EngineName)
        {
            return opa.CheckHealthAsync(cancellationToken);
        }

        logger.LogError("Invalid policy engine configured: {Engine}", _configured);
        return Task.FromResult(new PolicyEngineHealth(false, $"Unknown policy engine '{_configured}'; requests fail closed.", "invalid-configuration", DateTimeOffset.UtcNow));
    }
}
