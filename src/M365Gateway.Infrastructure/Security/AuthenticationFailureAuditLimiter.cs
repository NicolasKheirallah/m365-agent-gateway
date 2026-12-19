namespace M365Gateway.Infrastructure.Security;

public readonly record struct AuthenticationFailureAuditDecision(bool Emit, long SuppressedBeforeThisEvent);

/// <summary>
/// Bounds durable audit writes for unauthenticated authentication failures. Every failure still
/// increments the bounded-cardinality metric and returns the same generic auth failure, but an
/// unauthenticated caller cannot grow the database without limit or monopolize the audit writer.
/// At most 5 events per resolved client and 60 events globally per UTC minute are persisted; the
/// count omitted since the last persisted event is attached to that event. Process-local, like
/// the rate limiter.
/// </summary>
public sealed class AuthenticationFailureAuditLimiter(TimeProvider timeProvider)
{
    public const int PerClientPerMinute = 5;
    public const int GlobalPerMinute = 60;
    private const int MaxClientBuckets = 1024;
    private readonly object _sync = new();
    private readonly Dictionary<string, Slot> _clients = new(StringComparer.Ordinal);
    private DateTimeOffset _globalWindow = DateTimeOffset.MinValue;
    private int _globalCount;
    private long _suppressed;

    public AuthenticationFailureAuditDecision ShouldAudit(string clientKey)
    {
        var now = timeProvider.GetUtcNow();
        var window = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0, TimeSpan.Zero);
        lock (_sync)
        {
            if (_globalWindow != window)
            {
                _globalWindow = window;
                _globalCount = 0;
            }
            if (_clients.Count > 0 && _clients.Count >= MaxClientBuckets && !_clients.ContainsKey(clientKey))
            {
                _clients.Clear();
            }
            var slot = _clients.TryGetValue(clientKey, out var existing) && existing.Window == window
                ? existing
                : new Slot(window, 0);
            if (_globalCount >= GlobalPerMinute || slot.Count >= PerClientPerMinute)
            {
                _suppressed++;
                _clients[clientKey] = slot with { Count = slot.Count + 1 };
                return new AuthenticationFailureAuditDecision(false, 0);
            }

            _globalCount++;
            _clients[clientKey] = slot with { Count = slot.Count + 1 };
            var suppressed = _suppressed;
            _suppressed = 0;
            return new AuthenticationFailureAuditDecision(true, suppressed);
        }
    }

    private readonly record struct Slot(DateTimeOffset Window, int Count);
}
