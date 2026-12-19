using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using M365Gateway.Infrastructure.Data;

namespace M365Gateway.Infrastructure.Controls;

/// <summary>Effective emergency-control state. Version 0 means no change has ever been saved.</summary>
public sealed record GatewayControlSnapshot(
    bool Frozen,
    bool ReadOnly,
    IReadOnlySet<string> DisabledTools,
    int Version,
    DateTimeOffset? UpdatedAt,
    string? UpdatedBy)
{
    public static GatewayControlSnapshot Unchanged { get; } =
        new(false, false, new HashSet<string>(StringComparer.Ordinal), 0, null, null);

    /// <summary>
    /// Converts a stored row. A row whose disabled-tool list cannot be parsed is read as frozen:
    /// an unreadable kill-switch list must never be interpreted as "nothing is disabled".
    /// </summary>
    public static GatewayControlSnapshot FromEntity(GatewayControlStateEntity row)
    {
        try
        {
            var names = JsonSerializer.Deserialize<string[]>(row.DisabledToolsJson) ?? throw new JsonException("Null tool list.");
            return new GatewayControlSnapshot(
                row.Frozen,
                row.ReadOnly,
                names.Where(n => !string.IsNullOrWhiteSpace(n)).ToHashSet(StringComparer.Ordinal),
                row.Version,
                row.UpdatedAt,
                row.UpdatedBy);
        }
        catch (JsonException)
        {
            return new GatewayControlSnapshot(true, row.ReadOnly, new HashSet<string>(StringComparer.Ordinal), row.Version, row.UpdatedAt, row.UpdatedBy);
        }
    }
}

/// <summary>
/// Process-wide cache of the single GatewayControlState row (AGW-AGT-009, AGW-POL-007). A change committed
/// in this process calls <see cref="Invalidate"/>. A change committed by another replica is picked up once
/// the cached snapshot is older than <see cref="MaxStaleness"/>, so cross-replica lag is bounded. A load that
/// started before an invalidation never repopulates the cache. Callers that cannot obtain a snapshot must
/// fail closed.
/// </summary>
public sealed class GatewayControlStateService(IServiceScopeFactory scopes, TimeProvider timeProvider)
{
    /// <summary>Longest time a snapshot is trusted without re-reading the database.</summary>
    public static readonly TimeSpan MaxStaleness = TimeSpan.FromSeconds(2);

    private readonly object _gate = new();
    private GatewayControlSnapshot? _cached;
    private DateTimeOffset _cachedAt;
    private long _generation;

    public async Task<GatewayControlSnapshot> GetAsync(CancellationToken cancellationToken)
    {
        long generation;
        lock (_gate)
        {
            if (_cached is not null && timeProvider.GetUtcNow() - _cachedAt < MaxStaleness) return _cached;
            generation = _generation;
        }

        var loaded = await LoadAsync(cancellationToken);
        var loadedAt = timeProvider.GetUtcNow();
        lock (_gate)
        {
            if (generation == _generation)
            {
                _cached = loaded;
                _cachedAt = loadedAt;
            }
        }
        return loaded;
    }

    public void Invalidate()
    {
        lock (_gate)
        {
            _cached = null;
            _generation++;
        }
    }

    private async Task<GatewayControlSnapshot> LoadAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var row = await db.GatewayControlStates.AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == GatewayControlStateEntity.SingletonId, cancellationToken);
        return row is null ? GatewayControlSnapshot.Unchanged : GatewayControlSnapshot.FromEntity(row);
    }
}
