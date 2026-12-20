using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using M365Gateway.Infrastructure.Data;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// Upgrade of an install that already holds agents (AGW-AGT-004). Existing agents keep their free-text owner and gain
/// no object IDs. New columns are nullable, so nothing is required of an existing agent.
/// </summary>
[Trait("Category", "Security")]
public sealed class AgentOwnerBindingMigrationTests
{
    private const string PreviousMigration = "20261220144627_AddTwoApproverRequirement";

    [Fact]
    public async Task Upgrading_keeps_existing_agents_and_their_free_text_owner_and_adds_empty_object_id_columns()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"m365-owner-binding-upgrade-{Guid.NewGuid():N}.db");
        try
        {
            var services = new ServiceCollection();
            services.AddDbContext<GatewayDbContext>(options =>
                options.UseSqlite($"Data Source={dbPath};Pooling=False;Foreign Keys=True;Default Timeout=30"));
            await using var provider = services.BuildServiceProvider();
            const long created = 639317160000000000;

            await using (var scope = provider.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
                await db.GetService<IMigrator>().MigrateAsync(PreviousMigration);
                await db.Database.OpenConnectionAsync();
                await ExecuteAsync(db, """
                    INSERT INTO Connections (Id, Name, Description, Provider, TenantId, TenantName, ClientId, AuthenticationMode,
                        CredentialReference, GraphBaseUrl, SimulatedDelegatedPermissionsJson, SitesSelected, Status, CreatedAt, UpdatedAt)
                    VALUES ('conn_owner_upgrade', 'Owner upgrade fixture', 'Upgrade fixture connection.', 'mock',
                        '11111111-1111-1111-1111-111111111111', 'Synthetic tenant', 'owner-upgrade-client', 0, '',
                        'https://graph.microsoft.com/v1.0', '[]', 0, 0, $created, $created);
                    """, ("$created", created));
                await ExecuteAsync(db, """
                    INSERT INTO Policies (Id, Name, Description, Version, DocumentJson, IsActive, CreatedAt, CreatedBy, UpdatedAt, UpdatedBy)
                    VALUES ('pol_owner_upgrade', 'owner-upgrade-fixture', 'Upgrade fixture policy.', 1, '{"schemaVersion":1}', 1,
                        $created, 'tests', $created, 'tests');
                    """, ("$created", created));
                await ExecuteAsync(db, """
                    INSERT INTO Agents (Id, Name, Description, Owner, ClientType, ConnectionId, PolicyId, AllowedToolsJson, AllowedTenantsJson,
                        AllowedUserObjectIdsJson, EntraClientId, KeyHash, KeyPrefix, Status, CreatedAt, UpdatedAt)
                    VALUES ('agt_owner_upgrade', 'Owner upgrade agent', '', 'Legacy free-text owner', 'mcp-client', 'conn_owner_upgrade',
                        'pol_owner_upgrade', '["m365_user_profile"]', '["11111111-1111-1111-1111-111111111111"]', '[]', NULL,
                        'owner-upgrade-hash', 'm365agt_owner_', 0, $created, $created);
                    """, ("$created", created));
                await db.Database.CloseConnectionAsync();
            }

            await GatewayDatabaseBootstrapper.MigrateAsync(provider);

            await using (var scope = provider.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
                Assert.Empty(await db.Database.GetPendingMigrationsAsync());

                await db.Database.OpenConnectionAsync();
                try
                {
                    var existing = await QueryAsync(db, "SELECT Owner, OwnerObjectId, BackupOwnerObjectId FROM Agents WHERE Id = 'agt_owner_upgrade'");
                    Assert.Equal("Legacy free-text owner", existing[0]);
                    Assert.Null(existing[1]);
                    Assert.Null(existing[2]);
                }
                finally
                {
                    await db.Database.CloseConnectionAsync();
                }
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

    private static async Task<object?[]> QueryAsync(GatewayDbContext db, string sql)
    {
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        var values = new object?[reader.FieldCount];
        for (var i = 0; i < reader.FieldCount; i++)
        {
            values[i] = await reader.IsDBNullAsync(i) ? null : reader.GetValue(i);
        }
        return values;
    }
}
