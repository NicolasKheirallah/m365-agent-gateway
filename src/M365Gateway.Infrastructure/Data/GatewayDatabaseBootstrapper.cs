using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace M365Gateway.Infrastructure.Data;

/// <summary>
/// Applies versioned EF Core migrations at startup. Single-replica deployments are the only
/// supported runtime in this alpha, so startup migration is serialized by the host lifecycle.
/// SQLite switches to WAL for better reader/writer concurrency on the persistent volume.
/// </summary>
public static class GatewayDatabaseBootstrapper
{
    public static async Task MigrateAsync(IServiceProvider services, CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        await db.Database.MigrateAsync(cancellationToken);
        if (!db.Database.IsSqlite()) return;

        await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await using var command = db.Database.GetDbConnection().CreateCommand();
            command.CommandText = "PRAGMA journal_mode=WAL;";
            await command.ExecuteScalarAsync(cancellationToken);
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }
}
