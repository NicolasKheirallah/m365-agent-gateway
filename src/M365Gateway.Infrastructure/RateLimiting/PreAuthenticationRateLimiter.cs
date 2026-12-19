namespace M365Gateway.Infrastructure.RateLimiting;

/// <summary>
/// Pre-authentication, per-client fixed-minute limiter for unauthenticated request floods. It runs
/// before any credential parsing, so the keys are resolved client IP addresses rather than identities.
/// Memory is bounded: at most <see cref="MaxTrackedClients"/> windows are kept. Expired windows are
/// purged (at most once per minute) when the table is full. A client that still cannot get a window
/// is counted in one shared overflow window with the same limit, so a flood from many addresses
/// cannot grow memory and still receives the limit in aggregate. Process-local, like the other limiters.
/// </summary>
public sealed class PreAuthenticationRateLimiter(TimeProvider timeProvider)
{
    public const int MaxTrackedClients = 10_000;

    private readonly object _sync = new();
    private readonly Dictionary<string, Window> _windows = new(StringComparer.Ordinal);
    private readonly Window _overflow = new(-1);
    private long _lastPurgeMinute = -1;

    public int TrackedClients
    {
        get
        {
            lock (_sync) return _windows.Count;
        }
    }

    public RateLimitDecision Acquire(string clientKey, int limitPerMinute)
    {
        ArgumentException.ThrowIfNullOrEmpty(clientKey);
        ArgumentOutOfRangeException.ThrowIfLessThan(limitPerMinute, 1);

        var now = timeProvider.GetUtcNow();
        var minute = now.ToUnixTimeSeconds() / 60;
        lock (_sync)
        {
            var window = WindowFor(clientKey, minute);
            if (window.Count >= limitPerMinute)
            {
                var retry = (int)Math.Max(1, 60 - now.ToUnixTimeSeconds() % 60);
                return new RateLimitDecision(false, retry, 0);
            }

            window.Count++;
            return new RateLimitDecision(true, 0, limitPerMinute - window.Count);
        }
    }

    private Window WindowFor(string clientKey, long minute)
    {
        if (_windows.TryGetValue(clientKey, out var existing))
        {
            if (existing.Minute != minute)
            {
                existing.Minute = minute;
                existing.Count = 0;
            }
            return existing;
        }

        if (_windows.Count >= MaxTrackedClients && _lastPurgeMinute != minute)
        {
            _lastPurgeMinute = minute;
            foreach (var key in _windows.Where(pair => pair.Value.Minute < minute).Select(pair => pair.Key).ToArray())
            {
                _windows.Remove(key);
            }
        }

        if (_windows.Count >= MaxTrackedClients)
        {
            if (_overflow.Minute != minute)
            {
                _overflow.Minute = minute;
                _overflow.Count = 0;
            }
            return _overflow;
        }

        var created = new Window(minute);
        _windows[clientKey] = created;
        return created;
    }

    private sealed class Window(long minute)
    {
        public long Minute = minute;
        public int Count;
    }
}
