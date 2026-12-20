namespace M365Gateway.Infrastructure.Providers;

/// <summary>
/// Thresholds for <see cref="GraphCircuitBreaker"/> (AGW-PERF-005). Defaults: five consecutive outage failures open a
/// connection's circuit for 30 seconds. A probe that gets no verdict within 60 seconds is abandoned, so one stuck call
/// cannot keep a connection closed to traffic.
/// </summary>
public sealed record GraphCircuitBreakerOptions(int FailureThreshold, TimeSpan OpenFor, TimeSpan ProbeLease)
{
    public static GraphCircuitBreakerOptions Default { get; } = new(5, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60));
}

/// <summary>
/// Per-connection circuit breaker for Microsoft Graph outages (AGW-PERF-005). It counts only outage failures
/// (<c>provider_unavailable</c>, <c>provider_timeout</c>) and opens after consecutive ones. While open it refuses calls
/// before they are sent. When the open period ends it admits one probe; the probe's verdict closes or reopens the circuit.
/// Throttling, cancellation and other errors are neutral: they neither open nor close it. A result carries the state
/// epoch it was admitted under, so a result from before a transition cannot change the current state.
///
/// The state is per process. Another replica keeps its own circuit, which bounds the damage per replica but does not
/// coordinate them. Writes are never retried by this class; a refused write is not sent and its approval stays usable.
/// </summary>
public sealed class GraphCircuitBreaker(TimeProvider timeProvider, GraphCircuitBreakerOptions? options = null)
{
    private readonly GraphCircuitBreakerOptions _options = options ?? GraphCircuitBreakerOptions.Default;
    private readonly object _gate = new();
    private readonly Dictionary<string, Circuit> _circuits = new(StringComparer.Ordinal);

    /// <summary>True for the transient failure codes that mean Microsoft Graph did not answer. Throttling is not an outage.</summary>
    public static bool IsOutageCode(string code) => code is "provider_unavailable" or "provider_timeout";

    /// <summary>Asks to make one call on <paramref name="connectionId"/>. A refused permit has <see cref="GraphCircuitPermit.Allowed"/> false.</summary>
    public GraphCircuitPermit TryAcquire(string connectionId)
    {
        lock (_gate)
        {
            var now = timeProvider.GetUtcNow();
            if (!_circuits.TryGetValue(connectionId, out var circuit))
            {
                return GraphCircuitPermit.Admitted(this, connectionId, epoch: 0, probe: false);
            }

            switch (circuit.Status)
            {
                case CircuitStatus.Closed:
                    return GraphCircuitPermit.Admitted(this, connectionId, circuit.Epoch, probe: false);
                case CircuitStatus.Open when now < circuit.OpenUntil:
                    return GraphCircuitPermit.Refused(SecondsUntil(circuit.OpenUntil, now));
                case CircuitStatus.Open:
                    return StartProbe(connectionId, circuit, now);
                case CircuitStatus.HalfOpen when now < circuit.LeaseUntil:
                    return GraphCircuitPermit.Refused(SecondsUntil(circuit.LeaseUntil, now));
                default:
                    return StartProbe(connectionId, circuit, now);
            }
        }
    }

    private GraphCircuitPermit StartProbe(string connectionId, Circuit circuit, DateTimeOffset now)
    {
        circuit.Status = CircuitStatus.HalfOpen;
        circuit.Epoch++;
        circuit.LeaseUntil = now + _options.ProbeLease;
        return GraphCircuitPermit.Admitted(this, connectionId, circuit.Epoch, probe: true);
    }

    internal void Report(string connectionId, long epoch, bool probe, CallOutcome outcome)
    {
        lock (_gate)
        {
            if (!_circuits.TryGetValue(connectionId, out var circuit))
            {
                if (outcome != CallOutcome.Failure || epoch != 0) return;
                circuit = new Circuit();
                _circuits[connectionId] = circuit;
            }
            if (circuit.Epoch != epoch) return;

            var now = timeProvider.GetUtcNow();
            switch (outcome)
            {
                case CallOutcome.Success:
                    if (circuit.Status != CircuitStatus.Closed)
                    {
                        circuit.Status = CircuitStatus.Closed;
                        circuit.Epoch++;
                    }
                    circuit.Failures = 0;
                    break;

                case CallOutcome.Failure:
                    if (circuit.Status == CircuitStatus.Closed)
                    {
                        circuit.Failures++;
                        if (circuit.Failures >= _options.FailureThreshold) Open(circuit, now);
                    }
                    else if (circuit.Status == CircuitStatus.HalfOpen)
                    {
                        Open(circuit, now);
                    }
                    break;

                case CallOutcome.Neutral:
                    // A probe that ends without a verdict releases the probe slot so the next call may probe at once.
                    if (probe && circuit.Status == CircuitStatus.HalfOpen) circuit.LeaseUntil = DateTimeOffset.MinValue;
                    break;
            }
        }
    }

    private void Open(Circuit circuit, DateTimeOffset now)
    {
        circuit.Status = CircuitStatus.Open;
        circuit.Epoch++;
        circuit.Failures = 0;
        circuit.OpenUntil = now + _options.OpenFor;
    }

    private static int SecondsUntil(DateTimeOffset until, DateTimeOffset now) =>
        Math.Max(1, (int)Math.Ceiling((until - now).TotalSeconds));

    internal enum CallOutcome
    {
        Success,
        Failure,
        Neutral,
    }

    private enum CircuitStatus
    {
        Closed,
        Open,
        HalfOpen,
    }

    private sealed class Circuit
    {
        public CircuitStatus Status { get; set; }
        public int Failures { get; set; }
        public long Epoch { get; set; }
        public DateTimeOffset OpenUntil { get; set; }
        public DateTimeOffset LeaseUntil { get; set; }
    }
}

/// <summary>
/// The right to make one Graph call, or a refusal. Report the outcome once with <see cref="RecordSuccess"/> or
/// <see cref="RecordOutageFailure"/>. Disposing it without a report counts as neutral.
/// </summary>
public sealed class GraphCircuitPermit : IDisposable
{
    private readonly GraphCircuitBreaker? _owner;
    private readonly string _connectionId;
    private readonly long _epoch;
    private readonly bool _probe;
    private int _reported;

    private GraphCircuitPermit(GraphCircuitBreaker? owner, string connectionId, long epoch, bool probe, bool allowed, int retryAfterSeconds)
    {
        _owner = owner;
        _connectionId = connectionId;
        _epoch = epoch;
        _probe = probe;
        Allowed = allowed;
        RetryAfterSeconds = retryAfterSeconds;
    }

    public bool Allowed { get; }

    /// <summary>Whole seconds until the circuit may admit a call again. Meaningful only when refused.</summary>
    public int RetryAfterSeconds { get; }

    internal static GraphCircuitPermit Admitted(GraphCircuitBreaker owner, string connectionId, long epoch, bool probe) =>
        new(owner, connectionId, epoch, probe, allowed: true, retryAfterSeconds: 0);

    internal static GraphCircuitPermit Refused(int retryAfterSeconds) =>
        new(null, string.Empty, 0, probe: false, allowed: false, retryAfterSeconds);

    public void RecordSuccess() => Report(GraphCircuitBreaker.CallOutcome.Success);

    public void RecordOutageFailure() => Report(GraphCircuitBreaker.CallOutcome.Failure);

    public void Dispose() => Report(GraphCircuitBreaker.CallOutcome.Neutral);

    private void Report(GraphCircuitBreaker.CallOutcome outcome)
    {
        if (_owner is null || Interlocked.Exchange(ref _reported, 1) == 1) return;
        _owner.Report(_connectionId, _epoch, _probe, outcome);
    }
}
