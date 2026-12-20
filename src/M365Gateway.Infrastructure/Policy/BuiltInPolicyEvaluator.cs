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

    /// <summary>
    /// The decision and its explanation from the same evaluation. Administrator simulation only; the decision is
    /// identical to <see cref="EvaluateAsync"/> because both run the same code.
    /// </summary>
    public Task<PolicyEvaluation> ExplainAsync(PolicyEvaluationContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Explain(context));
    }

    public Task<PolicyEngineHealth> CheckHealthAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new PolicyEngineHealth(true, "In-process deny-by-default evaluator is active.", EngineName, DateTimeOffset.UtcNow));

    public static PolicyDecision Evaluate(PolicyEvaluationContext c) => Run(c, trace: null);

    public static PolicyEvaluation Explain(PolicyEvaluationContext c)
    {
        var trace = new ExplanationTrace();
        var decision = Run(c, trace);
        IReadOnlyList<PolicyRuleCheck> rules = trace.Step == "guard" ? [] : CheckRules(c);
        var explanation = new PolicyExplanation
        {
            Available = true,
            Engine = EngineName,
            Guards = trace.Guards,
            Rules = rules,
            DecisiveRuleId = decision.MatchedRuleId,
            DecisiveStep = trace.Step,
        };
        return new PolicyEvaluation(decision, explanation);
    }

    /// <summary>Records which guard or rule step decided the outcome, and the guard checks in order.</summary>
    private sealed class ExplanationTrace
    {
        public List<PolicyGuardCheck> Guards { get; } = [];
        public string? Step { get; set; }
    }

    private static PolicyDecision Run(PolicyEvaluationContext c, ExplanationTrace? trace)
    {
        var tool = c.Tool;
        var policy = c.Policy;

        var agentTools = c.Policy.AllowedTools ?? [];
        if (!Guard(trace, "agent_tool_assignment", AnyMatch(c.AgentAllowedTools, tool.Name), "The tool is enabled for this agent.", "The tool is not enabled for this agent."))
        {
            return Stop(trace, Deny("tool_not_assigned_to_agent", "The tool is not enabled for this agent."));
        }

        if (!Guard(trace, "agent_tenant_assignment", ContainsOrdinal(c.AgentAllowedTenants, c.TenantId), "The tenant is enabled for this agent.", "The tenant is not enabled for this agent."))
        {
            return Stop(trace, Deny("tenant_not_allowed_by_agent", "The tenant is not enabled for this agent."));
        }

        var allowedTenants = c.Policy.AllowedTenants ?? [];
        if (!Guard(trace, "policy_tenant_allow_list", ContainsOrdinal(allowedTenants, c.TenantId), "The tenant is on the policy allow list.", "The tenant is not on the policy allow list."))
        {
            return Stop(trace, Deny("tenant_not_allowed_by_policy", "The tenant is not allowed by the assigned policy."));
        }

        var deniedPatterns = c.Policy.DeniedTools ?? [];
        if (!Guard(trace, "policy_denied_tools", !AnyMatch(deniedPatterns, tool.Name), "The tool is not explicitly denied by the policy.", "The tool is explicitly denied by the policy."))
        {
            return Stop(trace, Deny("tool_denied_by_policy", "The tool is explicitly denied by the assigned policy."));
        }

        if (!Guard(trace, "policy_allowed_tools", AnyMatch(agentTools, tool.Name), "The tool is on the policy allow list.", "The tool is not on the policy allow list."))
        {
            return Stop(trace, Deny("tool_not_allowed_by_policy", "The tool is not in the policy allow list."));
        }

        var allowedModes = c.Policy.AllowedAuthModes ?? [];
        if (!Guard(trace, "policy_auth_modes", allowedModes.Contains(c.AuthenticationMode), "The authentication mode is allowed by the policy.", "The authentication mode is not allowed by the policy."))
        {
            return Stop(trace, Deny("auth_mode_not_allowed_by_policy", "The authentication mode is not allowed by the assigned policy."));
        }

        var rateLimits = c.Policy.RateLimits;
        var rateLimitValid = rateLimits is not null && rateLimits.TryGetValue(tool.RateLimitCategory, out var limit) && limit > 0;
        if (!Guard(trace, "rate_limit_configured", rateLimitValid, "The policy defines a valid rate limit for this operation.", "The policy does not define a valid rate limit for this operation."))
        {
            return Stop(trace, Deny("rate_limit_not_configured", "The policy does not define a valid rate limit for this operation."));
        }

        // Effect ordering (POLICY_ENGINE.md): deny outranks requireApproval, which outranks allow.
        // A requireApproval rule only adds approval to a call an allow rule already permits.
        var rules = c.Policy.Rules ?? [];
        var denied = rules.FirstOrDefault(r => r.Effect == RuleEffect.Deny && Matches(c, r));
        if (denied is not null)
        {
            return Stop(trace, Deny("denied_by_rule", $"Denied by policy rule '{denied.Id}'.", denied.Id), "deny_rule");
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
                    return Stop(trace, Deny("constraint_not_evaluable", "A constrained argument is missing or malformed, so the call was denied."), "constraint");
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
                ? Stop(trace, Deny("constraint_not_satisfied", "A constrained argument is outside the allow rule's constraint."), "constraint")
                : Stop(trace, Deny("no_matching_allow_rule", "No allow rule matched this request."), "no_allow_rule");
        }

        var approval = rules.FirstOrDefault(r => r.Effect == RuleEffect.RequireApproval && Matches(c, r));
        if (approval is not null)
        {
            return Stop(trace, PolicyDecision.RequireApproval(EngineName, approval.Id), "approval_rule");
        }

        return Stop(trace, PolicyDecision.Allow(EngineName, allowed.Id), "allow_rule");
    }

    /// <summary>Records a guard check when explaining. Returns the check result unchanged, so the decision is not affected.</summary>
    private static bool Guard(ExplanationTrace? trace, string name, bool passed, string passedDetail, string failedDetail)
    {
        trace?.Guards.Add(new PolicyGuardCheck(name, passed, passed ? passedDetail : failedDetail));
        return passed;
    }

    private static PolicyDecision Stop(ExplanationTrace? trace, PolicyDecision decision, string step = "guard")
    {
        if (trace is not null) trace.Step = step;
        return decision;
    }

    /// <summary>Every rule in document order, with its unmet base conditions and constraint states.</summary>
    private static IReadOnlyList<PolicyRuleCheck> CheckRules(PolicyEvaluationContext c)
    {
        var checks = new List<PolicyRuleCheck>();
        foreach (var rule in c.Policy.Rules ?? [])
        {
            var unmet = new List<PolicyUnmetCondition>();
            var conditionsMet = Matches(c, rule, unmet);
            var constraints = new List<PolicyConstraintCheck>();
            var applies = conditionsMet;
            if (rule.Effect == RuleEffect.Allow)
            {
                var state = ArgumentConstraintEvaluator.Evaluate(c.Tool, rule, c.ConstrainedArguments, constraints);
                applies = conditionsMet && state == ConstraintState.Satisfied;
            }
            checks.Add(new PolicyRuleCheck(rule.Id, EnumName(rule.Effect), conditionsMet, applies, unmet, constraints));
        }
        return checks;
    }

    private static PolicyDecision Deny(string code, string reason, string? ruleId = null) =>
        PolicyDecision.Deny(code, reason, EngineName, ruleId);

    private static bool Matches(PolicyEvaluationContext c, PolicyRule rule, List<PolicyUnmetCondition>? unmet = null)
    {
        var tool = c.Tool;
        var matches = true;

        if (!IsEmpty(rule.Tools) && !AnyMatch(rule.Tools!, tool.Name))
        {
            matches = false;
            unmet?.Add(new PolicyUnmetCondition("tools", JoinList(rule.Tools), tool.Name));
        }
        if (!IsEmpty(rule.Operations) && !rule.Operations!.Contains(tool.Operation))
        {
            matches = false;
            unmet?.Add(new PolicyUnmetCondition("operations", JoinList(rule.Operations!.Select(v => EnumName(v))), EnumName(tool.Operation)));
        }
        if (!IsEmpty(rule.AuthModes) && !rule.AuthModes!.Contains(c.AuthenticationMode))
        {
            matches = false;
            unmet?.Add(new PolicyUnmetCondition("authModes", JoinList(rule.AuthModes!.Select(v => EnumName(v))), EnumName(c.AuthenticationMode)));
        }
        if (!IsEmpty(rule.RiskLevels) && !rule.RiskLevels!.Contains(tool.Risk))
        {
            matches = false;
            unmet?.Add(new PolicyUnmetCondition("riskLevels", JoinList(rule.RiskLevels!.Select(v => EnumName(v))), EnumName(tool.Risk)));
        }
        if (!IsEmpty(rule.DataSensitivities) && !rule.DataSensitivities!.Contains(tool.DataSensitivity))
        {
            matches = false;
            unmet?.Add(new PolicyUnmetCondition("dataSensitivities", JoinList(rule.DataSensitivities!.Select(v => EnumName(v))), EnumName(tool.DataSensitivity)));
        }
        if (!IsEmpty(rule.Tenants) && !ContainsOrdinal(rule.Tenants!, c.TenantId))
        {
            matches = false;
            unmet?.Add(new PolicyUnmetCondition("tenants", JoinList(rule.Tenants), c.TenantId));
        }
        if (!IsEmpty(rule.Users) && !rule.Users!.Any(u => string.Equals(u, c.UserObjectId, StringComparison.OrdinalIgnoreCase)))
        {
            matches = false;
            unmet?.Add(new PolicyUnmetCondition("users", JoinList(rule.Users), c.UserObjectId));
        }
        if (!IsEmpty(rule.Groups) && !GroupsMatch(c, rule))
        {
            matches = false;
            unmet?.Add(new PolicyUnmetCondition("groups", JoinList(rule.Groups), c.UserGroups is null ? "(unknown)" : JoinList(c.UserGroups)));
        }

        if (!IsEmpty(rule.ResourcePrefixes))
        {
            if (string.IsNullOrEmpty(c.ResourceValue))
            {
                matches = false;
                unmet?.Add(new PolicyUnmetCondition("resourcePrefixes", JoinList(rule.ResourcePrefixes), "(no resource argument)"));
            }
            else if (!rule.ResourcePrefixes!.Any(p => !string.IsNullOrEmpty(p) && c.ResourceValue.StartsWith(p, StringComparison.Ordinal)))
            {
                matches = false;
                unmet?.Add(new PolicyUnmetCondition("resourcePrefixes", JoinList(rule.ResourcePrefixes), c.ResourceValue));
            }
        }

        if (!IsEmpty(rule.TimeWindowsUtc) && !rule.TimeWindowsUtc!.Any(w => TimeWindowMatches(w, c.NowUtc)))
        {
            matches = false;
            unmet?.Add(new PolicyUnmetCondition(
                "timeWindowsUtc",
                JoinList(rule.TimeWindowsUtc!.Select(w => $"{w.Start}-{w.End}")),
                c.NowUtc.UtcDateTime.ToString("HH:mm", CultureInfo.InvariantCulture)));
        }

        return matches;
    }

    /// <summary>
    /// Group targeting (AGW-POL-008). When the caller's groups are unknown, an allow rule with groups never matches, and a
    /// deny or requireApproval rule with groups does match. An unknown caller is therefore refused or sent to approval,
    /// and a group rule never admits it.
    /// </summary>
    private static bool GroupsMatch(PolicyEvaluationContext c, PolicyRule rule)
    {
        if (c.UserGroups is null) return rule.Effect != RuleEffect.Allow;
        return rule.Groups!.Any(g => c.UserGroups.Any(u => string.Equals(g, u, StringComparison.OrdinalIgnoreCase)));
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

    private static string JoinList(IEnumerable<string>? values) => string.Join(", ", values ?? []);

    /// <summary>camelCase name of an enum value, as written in policy documents.</summary>
    private static string EnumName<T>(T value) where T : struct, Enum
    {
        var text = value.ToString();
        return char.ToLowerInvariant(text[0]) + text[1..];
    }
}
