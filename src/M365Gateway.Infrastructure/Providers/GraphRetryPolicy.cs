namespace M365Gateway.Infrastructure.Providers;

/// <summary>
/// Bounds for automatic retries of Microsoft Graph reads that were throttled (429) or are briefly
/// unavailable (503, 504). Writes are never retried. The total wait across retries is capped, so a
/// read never holds a tool call beyond its budget.
/// </summary>
public sealed record GraphRetryPolicy(int MaxRetries, TimeSpan MaxTotalDelay, TimeSpan BaseDelay)
{
    /// <summary>Two retries (three attempts) and at most ten seconds of waiting per read.</summary>
    public static GraphRetryPolicy Default { get; } = new(2, TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(500));
}
