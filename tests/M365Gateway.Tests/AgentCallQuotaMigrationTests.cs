using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using M365Gateway.Infrastructure.Data;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// Upgrade of an install at the schema before per-agent call budgets (AGW-AGT-005). Existing agents must keep their
/// data and gain no limit; the counter table must exist and accept counters immediately after the upgrade.
/// </summary>
[Trait("Category", "Security")]
public sealed class AgentCallQuotaMigrationTests
{
    [Fact]
    public async Task Upgrading_an_install_before_call_quotas_keeps_agents_unlimited_and_creates_counters()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"m365-quota-upgrade-{Guid.NewGuid():N}.db");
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
                await db.GetService<IMigrator>().MigrateAsync("20261220111253_AddPolicyChangeReview");
                await db.Database.OpenConnectionAsync();
                await ExecuteAsync(db, """
                    INSERT INTO Connections (Id, Name, Description, Provider, TenantId, TenantName, ClientId, AuthenticationMode,
                        CredentialReference, GraphBaseUrl, SimulatedDelegatedPermissionsJson, SitesSelected, Status, CreatedAt, UpdatedAt)
                    VALUES ('conn_quota_upgrade', 'Quota upgrade fixture', 'Upgrade fixture connection.', 'mock', '11111111-1111-1111-1111-111111111111',
                        'Synthetic tenant', 'quota-upgrade-client', 0, '', 'https://graph.microsoft.com/v1.0', '[]', 0, 0, $created, $created);
                    """, ("$created", created));
                await ExecuteAsync(db, """
                    INSERT INTO Policies (Id, Name, Description, Version, DocumentJson, IsActive, CreatedAt, CreatedBy, UpdatedAt, UpdatedBy)
                    VALUES ('pol_quota_upgrade', 'quota-upgrade-fixture', 'Upgrade fixture policy.', 1, '{"schemaVersion":1}', 1,
                        $created, 'tests', $created, 'tests');
                    """, ("$created", created));
                await ExecuteAsync(db, """
                    INSERT INTO Agents (Id, Name, Description, Owner, ClientType, ConnectionId, PolicyId, AllowedToolsJson, AllowedTenantsJson,
                        AllowedUserObjectIdsJson, EntraClientId, KeyHash, KeyPrefix, Status, CreatedAt, UpdatedAt)
                    VALUES ('agt_quota_upgrade', 'Quota upgrade agent', '', 'tests', 'mcp-client', 'conn_quota_upgrade', 'pol_quota_upgrade',
                        '["m365_user_profile"]', '["11111111-1111-1111-1111-111111111111"]', '[]', NULL, 'quota-upgrade-hash', 'm365agt_quota',
                        0, $created, $created);
                    """, ("$created", created));
                await db.Database.CloseConnectionAsync();
            }

            await GatewayDatabaseBootstrapper.MigrateAsync(provider);

            await using (var scope = provider.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
                Assert.Empty(await db.Database.GetPendingMigrationsAsync());

                var agent = await db.Agents.AsNoTracking().SingleAsync(a => a.Id == "agt_quota_upgrade");
                Assert.Equal("Quota upgrade agent", agent.Name);
                Assert.Equal("[\"m365_user_profile\"]", agent.AllowedToolsJson);
                Assert.Null(agent.DailyCallQuota);
                Assert.Null(agent.MonthlyCallQuota);

                db.AgentQuotaCounters.Add(new AgentQuotaCounterEntity
                {
                    AgentId = "agt_quota_upgrade",
                    Period = "day",
                    PeriodKey = "2026-12-18",
                    CallCount = 3,
                });
                await db.SaveChangesAsync();
                var counter = await db.AgentQuotaCounters.AsNoTracking()
                    .SingleAsync(c => c.AgentId == "agt_quota_upgrade");
                Assert.Equal(3, counter.CallCount);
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
