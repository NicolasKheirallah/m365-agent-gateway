using System.Collections.Concurrent;

namespace M365Gateway.Infrastructure.RateLimiting;

public sealed record RateLimitDecision(bool Allowed, int RetryAfterSeconds, int Remaining);

public interface IRateLimiter
{
    RateLimitDecision Acquire(string key, int limitPerMinute, DateTimeOffset nowUtc);
}

/// <summary>
/// Process-local fixed-window limiter sufficient for the single-node local/self-hosted profile.
/// Multi-replica deployments must replace this with a distributed limiter; this is recorded as
/// a production-hardening requirement.
/// </summary>
public sealed class InMemoryRateLimiter : IRateLimiter
{
    private readonly ConcurrentDictionary<string, Window> _windows = new(StringComparer.Ordinal);
    private readonly object _cleanupLock = new();
    private long _nextCleanupTicks;

    public RateLimitDecision Acquire(string key, int limitPerMinute, DateTimeOffset nowUtc)
    {
        if (limitPerMinute <= 0)
        {
            return new RateLimitDecision(false, 60, 0);
        }

        var minute = nowUtc.ToUnixTimeSeconds() / 60;
        var window = _windows.GetOrAdd(key, _ => new Window(minute));

        RateLimitDecision decision;
        lock (window)
        {
            if (window.Minute != minute)
            {
                window.Minute = minute;
                window.Count = 0;
            }

            if (window.Count >= limitPerMinute)
            {
                var secondsIntoMinute = nowUtc.ToUnixTimeSeconds() % 60;
                var retry = (int)Math.Max(1, 60 - secondsIntoMinute);
                decision = new RateLimitDecision(false, retry, 0);
            }
            else
            {
                window.Count++;
                decision = new RateLimitDecision(true, 0, Math.Max(0, limitPerMinute - window.Count));
            }
        }
        // Never hold a window lock while taking the cleanup lock: cleanup iterates and locks
        // every window, so nesting them in opposite orders could deadlock two Acquire calls.
        if (decision.Allowed) CleanupOccasionally(nowUtc);
        return decision;
    }

    private void CleanupOccasionally(DateTimeOffset nowUtc)
    {
        var nowTicks = nowUtc.UtcTicks;
        var next = Interlocked.Read(ref _nextCleanupTicks);
        if (nowTicks < next) return;
        lock (_cleanupLock)
        {
            if (nowTicks < _nextCleanupTicks) return;
            _nextCleanupTicks = nowTicks + TimeSpan.FromMinutes(5).Ticks;
            var currentMinute = nowUtc.ToUnixTimeSeconds() / 60;
            foreach (var (key, window) in _windows)
            {
                lock (window)
                {
                    if (window.Minute < currentMinute - 1)
                    {
                        _windows.TryRemove(key, out _);
                    }
                }
            }
        }
    }

    private sealed class Window(long minute)
    {
        public long Minute = minute;
        public int Count;
    }
}
