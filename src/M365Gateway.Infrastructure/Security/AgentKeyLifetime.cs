namespace M365Gateway.Infrastructure.Security;

/// <summary>
/// Per-key lifetime policy for local agent API keys (AGW-AUTH-005). Create and rotate choose a lifetime in
/// days; the gateway stores the resulting expiry on the agent. A configured Gateway:AgentKeys:MaxAgeDays is an
/// upper bound on every choice.
/// </summary>
public static class AgentKeyLifetime
{
    public const int DefaultDays = 90;
    public const int MinimumDays = 1;
    public const int MaximumDays = 3650;
    public const int ExpiringSoonDays = 14;

    /// <summary>The lifetime used when none is chosen. It is capped at the global limit when one is configured.</summary>
    public static int DefaultFor(int globalMaxAgeDays) =>
        globalMaxAgeDays > 0 ? Math.Min(DefaultDays, globalMaxAgeDays) : DefaultDays;

    /// <summary>The longest lifetime an administrator may choose: 3650 days, or the global limit when that is lower.</summary>
    public static int EffectiveMaximumFor(int globalMaxAgeDays) =>
        globalMaxAgeDays > 0 ? Math.Min(MaximumDays, globalMaxAgeDays) : MaximumDays;

    /// <summary>Returns a validation message for a chosen lifetime, or null when it is allowed.</summary>
    public static string? Validate(int days, int globalMaxAgeDays)
    {
        if (days is < MinimumDays or > MaximumDays)
        {
            return $"keyLifetimeDays must be between {MinimumDays} and {MaximumDays} days.";
        }
        if (globalMaxAgeDays > 0 && days > globalMaxAgeDays)
        {
            return $"keyLifetimeDays cannot exceed Gateway:AgentKeys:MaxAgeDays ({globalMaxAgeDays} days).";
        }
        return null;
    }
}
