namespace M365Gateway.Infrastructure.RateLimiting;

/// <summary>
/// Backing counter store for distributed fixed-window rate limiting across replicas (AGW-OPS-004).
/// Production multi-replica deployments bind this to Redis (INCR + EXPIRE).
/// </summary>
public interface IDistributedCounterStore
{
    long IncrementWithWindow(string key, TimeSpan windowTtl);
}

/// <summary>
/// Fail-closed distributed fixed-window rate limiter implementing <see cref="IRateLimiter"/> (AGW-OPS-004).
/// If the shared counter store is unreachable, requests are denied rather than bypassing limits.
/// </summary>
public sealed class DistributedFixedWindowRateLimiter(
    IDistributedCounterStore store,
    string keyPrefix = "m365gw:rl:") : IRateLimiter
{
    public RateLimitDecision Acquire(string key, int limitPerMinute, DateTimeOffset nowUtc)
    {
        if (limitPerMinute <= 0)
        {
            return new RateLimitDecision(false, 60, 0);
        }

        var minuteBucket = nowUtc.ToUnixTimeSeconds() / 60;
        var secondsIntoMinute = nowUtc.ToUnixTimeSeconds() % 60;
        var retry = (int)Math.Max(1, 60 - secondsIntoMinute);
        var fullKey = $"{keyPrefix}{key}:{minuteBucket}";

        try
        {
            var count = store.IncrementWithWindow(fullKey, TimeSpan.FromSeconds(120));
            if (count > limitPerMinute)
            {
                return new RateLimitDecision(false, retry, 0);
            }
            return new RateLimitDecision(true, 0, (int)Math.Max(0, limitPerMinute - count));
        }
        catch (Exception)
        {
            // Fail closed when the distributed store is unavailable.
            return new RateLimitDecision(false, retry, 0);
        }
    }
}
