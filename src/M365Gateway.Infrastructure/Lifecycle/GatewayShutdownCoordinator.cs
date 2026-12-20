namespace M365Gateway.Infrastructure.Lifecycle;

/// <summary>
/// Tracks tool calls in flight so shutdown can refuse new calls, wait for running calls inside a bounded budget, and
/// then cancel what remains (AGW-FND-003). A call is in flight from admission until its lease is disposed, which
/// happens only after its outcome has been recorded. Thread-safe.
/// </summary>
public sealed class GatewayShutdownCoordinator : IDisposable
{
    private readonly object _gate = new();
    private readonly CancellationTokenSource _forcedStop = new();
    private int _inFlight;
    private bool _draining;

    public bool IsDraining
    {
        get
        {
            lock (_gate) return _draining;
        }
    }

    public int InFlightCalls
    {
        get
        {
            lock (_gate) return _inFlight;
        }
    }

    /// <summary>Admits one call, or returns null once the drain has begun. The caller must dispose the lease.</summary>
    public CallLease? TryBeginCall()
    {
        lock (_gate)
        {
            if (_draining) return null;
            _inFlight++;
            return new CallLease(this, _forcedStop.Token);
        }
    }

    /// <summary>Refuses every call admitted from now on. Calls already in flight keep running.</summary>
    public void BeginDrain()
    {
        lock (_gate) _draining = true;
    }

    /// <summary>Begins the drain if needed and cancels the forced-stop token that every in-flight call observes.</summary>
    public void ForceStop()
    {
        BeginDrain();
        _forcedStop.Cancel();
    }

    /// <summary>Waits until no call is in flight. Returns false when the budget runs out first. Cancels nothing.</summary>
    public async Task<bool> WaitForIdleAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            if (InFlightCalls == 0) return true;
            var remaining = deadline - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero) return false;
            await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(25, remaining.TotalMilliseconds)), cancellationToken);
        }
    }

    private void Release()
    {
        lock (_gate) _inFlight--;
    }

    public void Dispose() => _forcedStop.Dispose();

    /// <summary>One admitted call. Disposing it marks the call finished. Disposing it twice has no further effect.</summary>
    public sealed class CallLease : IDisposable
    {
        private readonly GatewayShutdownCoordinator _owner;
        private int _disposed;

        internal CallLease(GatewayShutdownCoordinator owner, CancellationToken forcedStop)
        {
            _owner = owner;
            ForcedStop = forcedStop;
        }

        /// <summary>Cancelled when the shutdown deadline passes. A call still running then must end Indeterminate if it wrote.</summary>
        public CancellationToken ForcedStop { get; }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0) _owner.Release();
        }
    }
}
