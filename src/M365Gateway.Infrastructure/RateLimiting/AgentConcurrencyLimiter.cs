using System.Collections.Concurrent;
using Microsoft.Extensions.Options;
using M365Gateway.Infrastructure.Configuration;

namespace M365Gateway.Infrastructure.RateLimiting;

/// <summary>Process-local, fail-fast per-agent in-flight call bound. Zero disables the bound.</summary>
public interface IAgentConcurrencyLimiter
{
    bool TryAcquire(string agentId, out IDisposable lease);
}

public sealed class InMemoryAgentConcurrencyLimiter(IOptions<GatewaySettings> settings) : IAgentConcurrencyLimiter
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new(StringComparer.Ordinal);
    private static readonly IDisposable NoopLease = new Lease(null);

    public bool TryAcquire(string agentId, out IDisposable lease)
    {
        var limit = settings.Value.Concurrency.MaxInFlightPerAgent;
        if (limit <= 0)
        {
            lease = NoopLease;
            return true;
        }
        var gate = _gates.GetOrAdd(agentId, _ => new SemaphoreSlim(limit, limit));
        if (!gate.Wait(0))
        {
            lease = NoopLease;
            return false;
        }
        lease = new Lease(gate);
        return true;
    }

    private sealed class Lease(SemaphoreSlim? gate) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (gate is not null && Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                gate.Release();
            }
        }
    }
}
