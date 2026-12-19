namespace M365Gateway.Infrastructure.Security;

/// <summary>
/// Process-wide keyed async lock for delegated session cache refresh. Registered as a singleton:
/// a lock instance held by a scoped token service would not serialize concurrent stateless MCP
/// requests for the same session. Entries are reference-counted and removed when idle.
/// </summary>
public sealed class DelegatedSessionRefreshLock
{
    private readonly object _sync = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    public async Task<IDisposable> AcquireAsync(string sessionId, CancellationToken cancellationToken)
    {
        Entry entry;
        lock (_sync)
        {
            if (!_entries.TryGetValue(sessionId, out entry!))
            {
                entry = new Entry();
                _entries[sessionId] = entry;
            }
            entry.References++;
        }

        try
        {
            await entry.Semaphore.WaitAsync(cancellationToken);
        }
        catch
        {
            ReleaseReference(sessionId, entry, releaseSemaphore: false);
            throw;
        }
        return new Lease(this, sessionId, entry);
    }

    private void ReleaseReference(string sessionId, Entry entry, bool releaseSemaphore)
    {
        if (releaseSemaphore) entry.Semaphore.Release();
        lock (_sync)
        {
            entry.References--;
            if (entry.References == 0)
            {
                if (_entries.TryGetValue(sessionId, out var current) && ReferenceEquals(current, entry))
                {
                    _entries.Remove(sessionId);
                }
                entry.Semaphore.Dispose();
            }
        }
    }

    private sealed class Entry
    {
        public SemaphoreSlim Semaphore { get; } = new(1, 1);
        public int References { get; set; }
    }

    private sealed class Lease(DelegatedSessionRefreshLock owner, string sessionId, Entry entry) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                owner.ReleaseReference(sessionId, entry, releaseSemaphore: true);
            }
        }
    }
}
