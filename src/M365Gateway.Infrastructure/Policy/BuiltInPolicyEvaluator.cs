using System.Globalization;
using M365Gateway.Core.Policy;
using M365Gateway.Core.Tools;

namespace M365Gateway.Infrastructure.Policy;

/// <summary>
/// Deny-by-default policy evaluation. This is the local reference implementation of the same
/// policy contract mirrored in policies/rego/gateway.rego; parity is verified by shared test cases.
/// </summary>
public sealed class BuiltInPolicyEvaluator : IPolicyEngine
{
    public const string EngineName = "builtin";
    public string Name => EngineName;

    public Task<PolicyDecision> EvaluateAsync(PolicyEvaluationContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Evaluate(context));
    }

    public Task<PolicyEngineHealth> CheckHealthAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new PolicyEngineHealth(true, "In-process deny-by-default evaluator is active.", EngineName, DateTimeOffset.UtcNow));

    public static PolicyDecision Evaluate(PolicyEvaluationContext c)
    {
        var tool = c.Tool;
        var policy = c.Policy;

        var agentTools = c.Policy.AllowedTools ?? [];
        if (!AnyMatch(c.AgentAllowedTools, tool.Name))
        {
            return Deny("tool_not_assigned_to_agent", "The tool is not enabled for this agent.");
        }

        if (!ContainsOrdinal(c.AgentAllowedTenants, c.TenantId))
        {
            return Deny("tenant_not_allowed_by_agent", "The tenant is not enabled for this agent.");
        }

        var allowedTenants = c.Policy.AllowedTenants ?? [];
        if (!ContainsOrdinal(allowedTenants, c.TenantId))
        {
            return Deny("tenant_not_allowed_by_policy", "The tenant is not allowed by the assigned policy.");
        }

        var deniedPatterns = c.Policy.DeniedTools ?? [];
        if (AnyMatch(deniedPatterns, tool.Name))
        {
            return Deny("tool_denied_by_policy", "The tool is explicitly denied by the assigned policy.");
        }

        if (!AnyMatch(agentTools, tool.Name))
        {
            return Deny("tool_not_allowed_by_policy", "The tool is not in the policy allow list.");
        }

        var allowedModes = c.Policy.AllowedAuthModes ?? [];
        if (!allowedModes.Contains(c.AuthenticationMode))
        {
            return Deny("auth_mode_not_allowed_by_policy", "The authentication mode is not allowed by the assigned policy.");
        }

        var rateLimits = c.Policy.RateLimits;
        if (rateLimits is null || !rateLimits.TryGetValue(tool.RateLimitCategory, out var limit) || limit <= 0)
        {
            return Deny("rate_limit_not_configured", "The policy does not define a valid rate limit for this operation.");
        }

        // Effect ordering (POLICY_ENGINE.md): deny outranks requireApproval, which outranks allow.
        // A requireApproval rule only adds approval to a call an allow rule already permits.
        var rules = c.Policy.Rules ?? [];
        var denied = rules.FirstOrDefault(r => r.Effect == RuleEffect.Deny && Matches(c, r));
        if (denied is not null)
        {
            return Deny("denied_by_rule", $"Denied by policy rule '{denied.Id}'.", denied.Id);
        }

        PolicyRule? allowed = null;
        var sawViolatedConstraint = false;
        foreach (var rule in rules)
        {
            if (rule.Effect != RuleEffect.Allow || !Matches(c, rule)) continue;
            switch (ArgumentConstraintEvaluator.Evaluate(tool, rule, c.ConstrainedArguments))
            {
                case ConstraintState.NotEvaluable:
                    // Fail closed: a malformed constrained argument cannot be rescued by another allow rule.
                    return Deny("constraint_not_evaluable", "A constrained argument is missing or malformed, so the call was denied.");
                case ConstraintState.Violated:
                    sawViolatedConstraint = true;
                    break;
                case ConstraintState.Satisfied:
                    allowed ??= rule;
                    break;
            }
        }

        if (allowed is null)
        {
            return sawViolatedConstraint
                ? Deny("constraint_not_satisfied", "A constrained argument is outside the allow rule's constraint.")
                : Deny("no_matching_allow_rule", "No allow rule matched this request.");
        }

        var approval = rules.FirstOrDefault(r => r.Effect == RuleEffect.RequireApproval && Matches(c, r));
        if (approval is not null)
        {
            return PolicyDecision.RequireApproval(EngineName, approval.Id);
        }

        return PolicyDecision.Allow(EngineName, allowed.Id);
    }

    private static PolicyDecision Deny(string code, string reason, string? ruleId = null) =>
        PolicyDecision.Deny(code, reason, EngineName, ruleId);

    private static bool Matches(PolicyEvaluationContext c, PolicyRule rule)
    {
        var tool = c.Tool;

        if (!IsEmpty(rule.Tools) && !AnyMatch(rule.Tools!, tool.Name)) return false;
        if (!IsEmpty(rule.Operations) && !rule.Operations!.Contains(tool.Operation)) return false;
        if (!IsEmpty(rule.AuthModes) && !rule.AuthModes!.Contains(c.AuthenticationMode)) return false;
        if (!IsEmpty(rule.RiskLevels) && !rule.RiskLevels!.Contains(tool.Risk)) return false;
        if (!IsEmpty(rule.DataSensitivities) && !rule.DataSensitivities!.Contains(tool.DataSensitivity)) return false;
        if (!IsEmpty(rule.Tenants) && !ContainsOrdinal(rule.Tenants!, c.TenantId)) return false;
        if (!IsEmpty(rule.Users) && !rule.Users!.Any(u => string.Equals(u, c.UserObjectId, StringComparison.OrdinalIgnoreCase))) return false;

        if (!IsEmpty(rule.ResourcePrefixes))
        {
            if (string.IsNullOrEmpty(c.ResourceValue)) return false;
            if (!rule.ResourcePrefixes!.Any(p => !string.IsNullOrEmpty(p) && c.ResourceValue.StartsWith(p, StringComparison.Ordinal)))
            {
                return false;
            }
        }

        if (!IsEmpty(rule.TimeWindowsUtc))
        {
            if (!rule.TimeWindowsUtc!.Any(w => TimeWindowMatches(w, c.NowUtc))) return false;
        }

        return true;
    }

    private static bool TimeWindowMatches(TimeWindowUtc window, DateTimeOffset nowUtc)
    {
        if (!TimeOnly.TryParseExact(window.Start, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start) ||
            !TimeOnly.TryParseExact(window.End, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var end))
        {
            return false;
        }

        var current = TimeOnly.FromDateTime(nowUtc.UtcDateTime);
        return start < end && current >= start && current < end;
    }

    private static bool AnyMatch(IEnumerable<string>? patterns, string value) =>
        patterns is not null && patterns.Any(p => PolicyToolPatterns.IsValidPattern(p) && PolicyToolPatterns.Matches(p, value));

    private static bool ContainsOrdinal(IEnumerable<string>? values, string target) =>
        values is not null && values.Any(v => string.Equals(v, target, StringComparison.Ordinal));

    private static bool IsEmpty<T>(IReadOnlyList<T>? list) => list is null || list.Count == 0;
}
