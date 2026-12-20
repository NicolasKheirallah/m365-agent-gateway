using StackExchange.Redis;

namespace M365Gateway.Infrastructure.RateLimiting;

/// <summary>
/// Redis-backed atomic fixed-window counter store for multi-replica rate limiting (AGW-OPS-004).
/// Uses a single Lua script so INCR and PEXPIRE execute atomically with no orphaned keys.
/// </summary>
public sealed class RedisDistributedCounterStore(IConnectionMultiplexer multiplexer) : IDistributedCounterStore
{
    public const string AtomicIncrementScript = """
        local current = redis.call('INCR', KEYS[1])
        if current == 1 then
            redis.call('PEXPIRE', KEYS[1], ARGV[1])
        end
        return current
        """;

    public long IncrementWithWindow(string key, TimeSpan windowTtl)
    {
        var db = multiplexer.GetDatabase();
        var ttlMs = Math.Max(1000L, (long)windowTtl.TotalMilliseconds);
        var result = db.ScriptEvaluate(AtomicIncrementScript, [(RedisKey)key], [(RedisValue)ttlMs]);
        return (long)result;
    }
}

/// <summary>
/// Redis-backed distributed mutex for Mode A delegated session refresh serialization across replicas (AGW-OPS-004).
/// Uses SET NX PX with a unique lease token and atomic compare-and-delete Lua release so one replica never releases another's lock.
/// </summary>
public sealed class RedisDistributedRefreshLock(
    IConnectionMultiplexer multiplexer,
    string keyPrefix = "m365gw:refresh-lock:",
    TimeSpan? leaseTtl = null)
{
    public const string CompareAndDeleteScript = """
        if redis.call('GET', KEYS[1]) == ARGV[1] then
            return redis.call('DEL', KEYS[1])
        end
        return 0
        """;

    private readonly TimeSpan _ttl = leaseTtl ?? TimeSpan.FromSeconds(30);

    public async Task<IAsyncDisposable?> TryAcquireAsync(string sessionId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var db = multiplexer.GetDatabase();
        var key = (RedisKey)(keyPrefix + sessionId);
        var token = (RedisValue)Guid.NewGuid().ToString("N");
        var acquired = await db.StringSetAsync(key, token, _ttl, When.NotExists);
        return acquired ? new Lease(db, key, token) : null;
    }

    private sealed class Lease(IDatabase db, RedisKey key, RedisValue token) : IAsyncDisposable
    {
        private int _released;

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _released, 1) != 0) return;
            try
            {
                await db.ScriptEvaluateAsync(CompareAndDeleteScript, [key], [token]);
            }
            catch (Exception)
            {
                // Lease TTL guarantees release even if Redis is briefly unreachable.
            }
        }
    }
}
