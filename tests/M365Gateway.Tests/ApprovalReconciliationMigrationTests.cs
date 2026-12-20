using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using M365Gateway.Infrastructure.Data;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// Upgrade of an install that already holds an Indeterminate approval (AGW-APR-009). The approval keeps its status and
/// gains no reconciliation record; the new columns are empty until an operator records the outcome.
/// </summary>
[Trait("Category", "Security")]
public sealed class ApprovalReconciliationMigrationTests
{
    [Fact]
    public async Task Upgrading_keeps_indeterminate_approvals_unreconciled_and_adds_empty_reconciliation_fields()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"m365-reconcile-upgrade-{Guid.NewGuid():N}.db");
        try
        {
            var services = new ServiceCollection();
            services.AddDbContext<GatewayDbContext>(options =>
                options.UseSqlite($"Data Source={dbPath};Pooling=False;Foreign Keys=True;Default Timeout=30"));
            await using var provider = services.BuildServiceProvider();
            const long created = 639317160000000000;
            const long expires = 639317200000000000;

            await using (var scope = provider.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
                await db.GetService<IMigrator>().MigrateAsync("20261220120742_AddAgentCallQuotas");
                await db.Database.OpenConnectionAsync();
                await ExecuteAsync(db, """
                    INSERT INTO Connections (Id, Name, Description, Provider, TenantId, TenantName, ClientId, AuthenticationMode,
                        CredentialReference, GraphBaseUrl, SimulatedDelegatedPermissionsJson, SitesSelected, Status, CreatedAt, UpdatedAt)
                    VALUES ('conn_reconcile_upgrade', 'Reconcile upgrade fixture', 'Upgrade fixture connection.', 'mock',
                        '11111111-1111-1111-1111-111111111111', 'Synthetic tenant', 'reconcile-upgrade-client', 0, '',
                        'https://graph.microsoft.com/v1.0', '[]', 0, 0, $created, $created);
                    """, ("$created", created));
                await ExecuteAsync(db, """
                    INSERT INTO Policies (Id, Name, Description, Version, DocumentJson, IsActive, CreatedAt, CreatedBy, UpdatedAt, UpdatedBy)
                    VALUES ('pol_reconcile_upgrade', 'reconcile-upgrade-fixture', 'Upgrade fixture policy.', 1, '{"schemaVersion":1}', 1,
                        $created, 'tests', $created, 'tests');
                    """, ("$created", created));
                await ExecuteAsync(db, """
                    INSERT INTO Agents (Id, Name, Description, Owner, ClientType, ConnectionId, PolicyId, AllowedToolsJson, AllowedTenantsJson,
                        AllowedUserObjectIdsJson, EntraClientId, KeyHash, KeyPrefix, Status, CreatedAt, UpdatedAt)
                    VALUES ('agt_reconcile_upgrade', 'Reconcile upgrade agent', '', 'tests', 'mcp-client', 'conn_reconcile_upgrade',
                        'pol_reconcile_upgrade', '["m365_send_email"]', '["11111111-1111-1111-1111-111111111111"]', '[]', NULL,
                        'reconcile-upgrade-hash', 'm365agt_reconc', 0, $created, $created);
                    """, ("$created", created));
                // Status 8 is Indeterminate in the stored enum order.
                await ExecuteAsync(db, """
                    INSERT INTO Approvals (Id, AgentId, PolicyId, PolicyVersion, ConnectionId, TenantId, UserObjectId, ClientAppId,
                        AuthenticationMode, ToolName, ToolVersion, ArgumentsHash, ProtectedArguments, Status, CreatedAt, ExpiresAt,
                        ConsumedAt, FailureCode)
                    VALUES ('apr_reconcile_upgrade', 'agt_reconcile_upgrade', 'pol_reconcile_upgrade', 1, 'conn_reconcile_upgrade',
                        '11111111-1111-1111-1111-111111111111', 'upgrade-requester', 'reconcile-upgrade-client', 0,
                        'm365_send_email', '1.0.0', 'reconcile-upgrade-arguments', 'ciphertext-fixture', 8, $created, $expires,
                        $created, 'write_outcome_indeterminate');
                    """, ("$created", created), ("$expires", expires));
                await db.Database.CloseConnectionAsync();
            }

            await GatewayDatabaseBootstrapper.MigrateAsync(provider);

            await using (var scope = provider.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
                Assert.Empty(await db.Database.GetPendingMigrationsAsync());

                var approval = await db.Approvals.AsNoTracking().SingleAsync(a => a.Id == "apr_reconcile_upgrade");
                Assert.Equal(ApprovalStatus.Indeterminate, approval.Status);
                Assert.Equal("write_outcome_indeterminate", approval.FailureCode);
                Assert.Null(approval.ReconciledAt);
                Assert.Null(approval.ReconciledBy);
                Assert.Null(approval.ReconciliationNote);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                if (File.Exists(dbPath + suffix)) File.Delete(dbPath + suffix);
            }
        }
    }

    private static async Task ExecuteAsync(GatewayDbContext db, string sql, params (string Name, object Value)[] parameters)
    {
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.Add(new SqliteParameter(name, value));
        }
        await command.ExecuteNonQueryAsync();
    }
}
