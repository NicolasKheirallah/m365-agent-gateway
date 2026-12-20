using M365Gateway.Infrastructure.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace M365Gateway.Infrastructure.Security;

/// <summary>
/// Durable replay guard for private_key_jwt assertions (AGW-AUTH-006). The jti is stored as a SHA-256 hash, keyed by
/// agent, so a restart does not reopen a window. Only a verified assertion reaches this store, so unsigned input cannot
/// fill it. Rows are pruned only once they are past their expiry and the clock-skew window, because a token inside that
/// window is still accepted and must still be refused on replay.
/// </summary>
public static class AgentAssertionReplayStore
{
    /// <summary>SQLite's SQLITE_CONSTRAINT result code, which a duplicate composite key raises.</summary>
    private const int SqliteConstraintViolation = 19;

    /// <returns>True when the jti was new for this agent and is now recorded; false when it was already used.</returns>
    public static async Task<bool> TryRecordAsync(
        GatewayDbContext db,
        string agentId,
        string jwtId,
        DateTimeOffset expiresAt,
        DateTimeOffset now,
        TimeSpan clockSkew,
        CancellationToken ct)
    {
        var cutoff = now - clockSkew;
        await db.AgentAssertionReplays.Where(r => r.ExpiresAt < cutoff).ExecuteDeleteAsync(ct);

        var entity = new AgentAssertionReplayEntity
        {
            AgentId = agentId,
            JwtIdHash = AgentKeyService.HashKey(jwtId),
            ExpiresAt = expiresAt,
        };
        db.AgentAssertionReplays.Add(entity);
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqliteException { SqliteErrorCode: SqliteConstraintViolation })
        {
            return false;
        }
        finally
        {
            // The guard row is not an entity the caller uses. Detaching it keeps the context free of a second tracked copy of the same key.
            db.Entry(entity).State = EntityState.Detached;
        }
    }
}
