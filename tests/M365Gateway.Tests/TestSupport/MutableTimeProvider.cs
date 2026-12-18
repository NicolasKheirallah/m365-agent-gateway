namespace M365Gateway.Tests.TestSupport;

public sealed class MutableTimeProvider(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start.ToUniversalTime();
    private long _ticks = start.UtcTicks;

    public override DateTimeOffset GetUtcNow() => _now;

    public override long GetTimestamp() => _ticks;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public void Advance(TimeSpan delta)
    {
        _now = _now.Add(delta);
        _ticks += delta.Ticks;
    }

    public void Set(DateTimeOffset value)
    {
        _now = value.ToUniversalTime();
        _ticks = value.UtcTicks;
    }
}
