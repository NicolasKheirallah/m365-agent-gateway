using System.Threading;

namespace M365Gateway.Infrastructure.Tools;

/// <summary>
/// Monotonic version tracker for visible-tool catalog changes (AGW-MCP-008).
/// Bumped whenever agent assignments, policies, or emergency controls change so stateless MCP clients
/// can detect tool-list changes via the <c>X-Mcp-Tools-Version</c> response header.
/// </summary>
public sealed class ToolListChangeTracker
{
    private long _version = 1;

    public long CurrentVersion => Volatile.Read(ref _version);

    public long NotifyChanged() => Interlocked.Increment(ref _version);
}
