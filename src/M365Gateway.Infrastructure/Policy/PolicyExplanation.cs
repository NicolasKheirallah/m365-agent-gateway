using M365Gateway.Core.Policy;

namespace M365Gateway.Infrastructure.Policy;

/// <summary>A decision together with its explanation. The decision is the one the engine enforces.</summary>
public sealed record PolicyEvaluation(PolicyDecision Decision, PolicyExplanation Explanation);

/// <summary>
/// Administrator-simulation explanation (AGW-POL-009). It is never part of a runtime response: agents receive only
/// the reason code they already received. An engine that cannot explain a decision says so in
/// <see cref="UnavailableReason"/> and reports no guards or rules.
/// </summary>
public sealed record PolicyExplanation
{
    public required bool Available { get; init; }
    public required string Engine { get; init; }
    public string? UnavailableReason { get; init; }

    /// <summary>Structural guards in the order they are checked. Stops at the first failing guard.</summary>
    public IReadOnlyList<PolicyGuardCheck> Guards { get; init; } = [];

    /// <summary>Every rule of the document, in document order, checked against this request.</summary>
    public IReadOnlyList<PolicyRuleCheck> Rules { get; init; } = [];

    /// <summary>The rule that decided the outcome, when a rule did.</summary>
    public string? DecisiveRuleId { get; init; }

    /// <summary>guard, deny_rule, constraint, no_allow_rule, approval_rule or allow_rule.</summary>
    public string? DecisiveStep { get; init; }

    public static PolicyExplanation Unavailable(string engine, string reason) => new()
    {
        Available = false,
        Engine = engine,
        UnavailableReason = reason,
    };
}

public sealed record PolicyGuardCheck(string Name, bool Passed, string Detail);

public sealed record PolicyRuleCheck(
    string RuleId,
    string Effect,
    bool ConditionsMet,
    bool Applies,
    IReadOnlyList<PolicyUnmetCondition> UnmetConditions,
    IReadOnlyList<PolicyConstraintCheck> Constraints);

/// <summary>One base condition of a rule that did not hold. Expected and actual are rule and request values.</summary>
public sealed record PolicyUnmetCondition(string Condition, string Expected, string Actual);

/// <summary>State of one constrained argument: satisfied, violated, malformed or not_applicable.</summary>
public sealed record PolicyConstraintCheck(string Argument, string Type, string State);
