using Microsoft.EntityFrameworkCore.Storage;

namespace M365Gateway.Infrastructure.Data;

/// <summary>
/// Lets a write that may run inside a larger unit of work join it. The approval of a reviewed policy change applies the
/// change and records its decision in one transaction; the registry writes it calls must not open a second one.
/// </summary>
public static class GatewayTransactions
{
    /// <summary>
    /// Begins a transaction unless one is already open on the context. Returns null when joining: the caller that
    /// opened the transaction owns the commit and the rollback, so a joining caller must not commit or roll back.
    /// </summary>
    public static async Task<IDbContextTransaction?> BeginUnlessActiveAsync(GatewayDbContext db, CancellationToken cancellationToken) =>
        db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(cancellationToken) : null;
}
