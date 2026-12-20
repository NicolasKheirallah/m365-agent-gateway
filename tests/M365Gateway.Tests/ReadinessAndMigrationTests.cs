using System.Net;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Policy;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Policy;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

public sealed class ReadinessAndMigrationTests
{
    private sealed class ThrowingPolicyEngine : IPolicyEngine
    {
        public string Name => "throwing-fixture";
        public Task<PolicyDecision> EvaluateAsync(PolicyEvaluationContext context, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Simulated policy engine failure.");
        public Task<PolicyEngineHealth> CheckHealthAsync(CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Simulated policy health failure.");
    }

    [Fact]
    public async Task Readiness_returns_503_with_unavailable_policy_engine_when_health_check_throws()
    {
        using var factory = new TestGatewayFactory(services =>
        {
            services.RemoveAll<IPolicyEngine>();
            services.AddSingleton<IPolicyEngine, ThrowingPolicyEngine>();
        });
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("not_ready", body.RootElement.GetProperty("status").GetString());
        Assert.Equal("ok", body.RootElement.GetProperty("checks").GetProperty("database").GetString());
        Assert.Equal("unavailable", body.RootElement.GetProperty("checks").GetProperty("policyEngine").GetString());
        // Liveness stays independent of dependencies.
        using var live = await client.GetAsync("/health/live");
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
    }

    [Fact]
    public async Task Versioned_migrations_create_schema_enable_wal_and_are_idempotent()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"m365-migrations-{Guid.NewGuid():N}.db");
        try
        {
            var services = new ServiceCollection();
            services.AddDbContext<GatewayDbContext>(options =>
                options.UseSqlite($"Data Source={dbPath};Pooling=False;Foreign Keys=True;Default Timeout=30"));
            await using var provider = services.BuildServiceProvider();
            await using (var scope = provider.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
                await db.Database.MigrateAsync();
                Assert.Empty(await db.Database.GetPendingMigrationsAsync());
                var applied = (await db.Database.GetAppliedMigrationsAsync()).ToArray();
                Assert.Equal(18, applied.Length);
                Assert.EndsWith("_InitialCreate", applied[0]);
                Assert.EndsWith("_AddDelegatedOAuthSessions", applied[1]);
                Assert.EndsWith("_M1EmergencyControlsAndAgentCredentials", applied[2]);
                Assert.EndsWith("_RemoveAgentEnhancedAudit", applied[3]);
                Assert.EndsWith("_AddAgentKeyExpiry", applied[4]);
                Assert.EndsWith("_AddConnectionSitesSelected", applied[5]);
                Assert.EndsWith("_AddPolicyScenarios", applied[6]);
                Assert.EndsWith("_AddPolicyChangeReview", applied[7]);
                Assert.EndsWith("_AddAgentCallQuotas", applied[8]);
                Assert.EndsWith("_AddApprovalReconciliation", applied[9]);
                Assert.EndsWith("_AddAuditCheckpoints", applied[10]);
                Assert.EndsWith("_AddAuditSiemCursors", applied[11]);
                Assert.EndsWith("_AddTwoApproverRequirement", applied[12]);
                Assert.EndsWith("_AddAgentOwnerObjectIds", applied[13]);
                Assert.EndsWith("_AddRegistryVersionTriggers", applied[14]);
                Assert.EndsWith("_AddAuditUserObjectDigest", applied[15]);
                Assert.EndsWith("_AddAgentPrivateKeyJwt", applied[16]);
                Assert.EndsWith("_AddApprovalEscalation", applied[17]);

                await db.Database.OpenConnectionAsync();
                await using (var command = db.Database.GetDbConnection().CreateCommand())
                {
                    command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table'";
                    var tables = new HashSet<string>(StringComparer.Ordinal);
                    await using (var reader = await command.ExecuteReaderAsync())
                    {
                        while (await reader.ReadAsync()) tables.Add(reader.GetString(0));
                    }
                    foreach (var table in new[] { "AuditEvents", "Connections", "DelegatedSessions", "DelegatedOAuthRequests", "Policies", "Agents", "PolicyRevisions", "Approvals", "GatewayControlState", "PolicyChanges", "__EFMigrationsHistory" })
                    {
                        Assert.Contains(table, tables);
                    }
                    command.CommandText = "PRAGMA table_info('DelegatedSessions')";
                    var sessionColumns = new HashSet<string>(StringComparer.Ordinal);
                    await using (var columnReader = await command.ExecuteReaderAsync())
                    {
                        while (await columnReader.ReadAsync()) sessionColumns.Add(columnReader.GetString(1));
                    }
                    Assert.Contains("ProtectedTokenCache", sessionColumns);
                    Assert.Contains("MsalAccountId", sessionColumns);
                    Assert.Contains("LastRefreshedAt", sessionColumns);
                }
                await db.Database.CloseConnectionAsync();
            }

            // A second bootstrapper run (app restart/upgrade) is a no-op and preserves data.
            await GatewayDatabaseBootstrapper.MigrateAsync(provider);
            await using (var scope = provider.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
                Assert.Empty(await db.Database.GetPendingMigrationsAsync());
                await using var command = db.Database.GetDbConnection().CreateCommand();
                await db.Database.OpenConnectionAsync();
                command.CommandText = "PRAGMA journal_mode;";
                Assert.Equal("wal", (await command.ExecuteScalarAsync())?.ToString()?.ToLowerInvariant());
                await db.Database.CloseConnectionAsync();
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

    /// <summary>
    /// Inserts a connection with the columns an install has before AddConnectionSitesSelected. The current entity maps
    /// SitesSelected, so EF would write a column that the older schema does not have. Values are the InitialCreate
    /// defaults: mock mode and the active status are both zero.
    /// </summary>
    /// <summary>
    /// Inserts a policy with the columns an install has before AddPolicyScenarios. The current entity maps
    /// ScenariosJson, so saving it through EF would write a column that the older schema does not have.
    /// </summary>
    private static async Task InsertPolicyAtPreScenariosSchemaAsync(GatewayDbContext db, string id, string name)
    {
        await db.Database.OpenConnectionAsync();
        try
        {
            await using var command = db.Database.GetDbConnection().CreateCommand();
            command.CommandText = """
                INSERT INTO Policies (Id, Name, Description, Version, DocumentJson, IsActive, CreatedAt, CreatedBy, UpdatedAt, UpdatedBy)
                VALUES ($id, $name, '', 1, '{}', 1, 639317160000000000, 'tests', 639317160000000000, 'tests');
                """;
            command.Parameters.Add(new Microsoft.Data.Sqlite.SqliteParameter("$id", id));
            command.Parameters.Add(new Microsoft.Data.Sqlite.SqliteParameter("$name", name));
            await command.ExecuteNonQueryAsync();
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }

    private static async Task InsertConnectionAtPreSitesSelectedSchemaAsync(GatewayDbContext db, string id, string name)
    {
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = """
            INSERT INTO Connections (Id, Name, Description, Provider, TenantId, TenantName, ClientId, AuthenticationMode,
                CredentialReference, GraphBaseUrl, SimulatedDelegatedPermissionsJson, Status, CreatedAt, UpdatedAt)
            VALUES ($id, $name, '', 'mock', '11111111-1111-4111-8111-111111111111', '', '22222222-2222-4222-8222-222222222222', 0,
                '', 'https://graph.microsoft.com/v1.0', '[]', 0, 639317160000000000, 639317160000000000);
            """;
        var idParameter = command.CreateParameter();
        idParameter.ParameterName = "$id";
        idParameter.Value = id;
        command.Parameters.Add(idParameter);
        var nameParameter = command.CreateParameter();
        nameParameter.ParameterName = "$name";
        nameParameter.Value = name;
        command.Parameters.Add(nameParameter);
        await command.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task Upgrading_an_existing_agent_leaves_its_key_without_per_key_expiry()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"m365-key-expiry-upgrade-{Guid.NewGuid():N}.db");
        try
        {
            var services = new ServiceCollection();
            services.AddDbContext<GatewayDbContext>(options =>
                options.UseSqlite($"Data Source={dbPath};Pooling=False;Foreign Keys=True;Default Timeout=30"));
            await using var provider = services.BuildServiceProvider();

            // Stand at the schema an install has before per-key expiry existed, with an agent whose key was issued earlier.
            await using (var scope = provider.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
                await db.GetService<IMigrator>().MigrateAsync("20261220083657_RemoveAgentEnhancedAudit");
                await InsertPolicyAtPreScenariosSchemaAsync(db, "pol_key_upgrade_fixture", "Key upgrade fixture policy");

                await db.Database.OpenConnectionAsync();
                await InsertConnectionAtPreSitesSelectedSchemaAsync(db, "conn_key_upgrade_fixture", "Key upgrade fixture connection");
                await using (var command = db.Database.GetDbConnection().CreateCommand())
                {
                    command.CommandText = """
                        INSERT INTO Agents (Id, Name, Description, Owner, ClientType, ConnectionId, PolicyId,
                            AllowedToolsJson, AllowedTenantsJson, AllowedUserObjectIdsJson, EntraClientId,
                            KeyHash, KeyPrefix, Status, CreatedAt, UpdatedAt, LastUsedAt, KeyRotatedAt)
                        VALUES ('agt_key_upgrade_fixture', 'Key upgrade fixture agent', '', 'tests', 'mcp-client',
                            'conn_key_upgrade_fixture', 'pol_key_upgrade_fixture', '["m365_user_profile"]', '[]', '[]', NULL,
                            'hash-key-upgrade-fixture', 'm365agt_keyu', 0,
                            639317160000000000, 639317160000000000, NULL, NULL);
                        """;
                    await command.ExecuteNonQueryAsync();
                }
                await db.Database.CloseConnectionAsync();
            }

            // Upgrade exactly as startup does: versioned migrations, then WAL.
            await GatewayDatabaseBootstrapper.MigrateAsync(provider);

            await using (var scope = provider.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
                Assert.Empty(await db.Database.GetPendingMigrationsAsync());

                await db.Database.OpenConnectionAsync();
                await using (var command = db.Database.GetDbConnection().CreateCommand())
                {
                    command.CommandText = "SELECT KeyExpiresAt IS NULL, KeyHash, KeyPrefix, Status, CreatedAt FROM Agents WHERE Id = 'agt_key_upgrade_fixture'";
                    await using var reader = await command.ExecuteReaderAsync();
                    Assert.True(await reader.ReadAsync());
                    // The existing key gets no per-key expiry, so only the global Gateway:AgentKeys:MaxAgeDays limit applies to it.
                    Assert.Equal(1L, reader.GetInt64(0));
                    Assert.Equal("hash-key-upgrade-fixture", reader.GetString(1));
                    Assert.Equal("m365agt_keyu", reader.GetString(2));
                    Assert.Equal((long)AgentStatus.Active, reader.GetInt64(3));
                    Assert.Equal(639317160000000000L, reader.GetInt64(4));
                }
                await db.Database.CloseConnectionAsync();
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

    [Fact]
    public async Task Upgrading_an_existing_database_drops_enhanced_audit_and_keeps_other_agent_data()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"m365-upgrade-{Guid.NewGuid():N}.db");
        try
        {
            var services = new ServiceCollection();
            services.AddDbContext<GatewayDbContext>(options =>
                options.UseSqlite($"Data Source={dbPath};Pooling=False;Foreign Keys=True;Default Timeout=30"));
            await using var provider = services.BuildServiceProvider();

            // Stand at the schema an existing install has, holding an agent that set the removed flag.
            await using (var scope = provider.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
                await db.GetService<IMigrator>().MigrateAsync("20261219183623_M1EmergencyControlsAndAgentCredentials");
                await InsertPolicyAtPreScenariosSchemaAsync(db, "pol_upgrade_fixture", "Upgrade fixture policy");

                // Raw SQL: the current entity no longer maps EnhancedAudit, but the old column is still NOT NULL.
                await db.Database.OpenConnectionAsync();
                await InsertConnectionAtPreSitesSelectedSchemaAsync(db, "conn_upgrade_fixture", "Upgrade fixture connection");
                await using (var command = db.Database.GetDbConnection().CreateCommand())
                {
                    command.CommandText = """
                        INSERT INTO Agents (Id, Name, Description, Owner, ClientType, ConnectionId, PolicyId,
                            AllowedToolsJson, AllowedTenantsJson, AllowedUserObjectIdsJson, EntraClientId,
                            KeyHash, KeyPrefix, Status, EnhancedAudit, CreatedAt, UpdatedAt, LastUsedAt, KeyRotatedAt)
                        VALUES ('agt_upgrade_fixture', 'Upgrade fixture agent', '', 'tests', 'mcp-client',
                            'conn_upgrade_fixture', 'pol_upgrade_fixture', '["m365_user_profile"]', '[]', '[]', NULL,
                            'hash-upgrade-fixture', 'm365agt_upgr', 0, 1,
                            '2026-12-19 10:00:00.0000000+00:00', '2026-12-19 10:00:00.0000000+00:00', NULL, NULL);
                        """;
                    await command.ExecuteNonQueryAsync();
                }
                await db.Database.CloseConnectionAsync();
            }

            // Upgrade exactly as startup does: versioned migrations, then WAL.
            await GatewayDatabaseBootstrapper.MigrateAsync(provider);

            await using (var scope = provider.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
                Assert.Empty(await db.Database.GetPendingMigrationsAsync());
                var applied = (await db.Database.GetAppliedMigrationsAsync()).ToArray();
                Assert.EndsWith("_AddAgentKeyExpiry", applied[^14]);
                Assert.EndsWith("_AddConnectionSitesSelected", applied[^13]);
                Assert.EndsWith("_AddPolicyScenarios", applied[^12]);
                Assert.EndsWith("_AddPolicyChangeReview", applied[^11]);
                Assert.EndsWith("_AddAgentCallQuotas", applied[^10]);
                Assert.EndsWith("_AddApprovalReconciliation", applied[^9]);
                Assert.EndsWith("_AddAuditCheckpoints", applied[^8]);
                Assert.EndsWith("_AddAuditSiemCursors", applied[^7]);
                Assert.EndsWith("_AddTwoApproverRequirement", applied[^6]);
                Assert.EndsWith("_AddAgentOwnerObjectIds", applied[^5]);
                Assert.EndsWith("_AddRegistryVersionTriggers", applied[^4]);
                Assert.EndsWith("_AddAuditUserObjectDigest", applied[^3]);
                Assert.EndsWith("_AddAgentPrivateKeyJwt", applied[^2]);
                Assert.EndsWith("_AddApprovalEscalation", applied[^1]);

                await db.Database.OpenConnectionAsync();
                await using (var command = db.Database.GetDbConnection().CreateCommand())
                {
                    command.CommandText = "PRAGMA table_info('Agents')";
                    var columns = new HashSet<string>(StringComparer.Ordinal);
                    await using (var reader = await command.ExecuteReaderAsync())
                    {
                        while (await reader.ReadAsync()) columns.Add(reader.GetString(1));
                    }
                    Assert.DoesNotContain("EnhancedAudit", columns);
                    Assert.Contains("KeyHash", columns);
                    Assert.Contains("KeyExpiresAt", columns);
                }
                await db.Database.CloseConnectionAsync();

                var agent = await db.Agents.AsNoTracking().SingleAsync(a => a.Id == "agt_upgrade_fixture");
                Assert.Equal("Upgrade fixture agent", agent.Name);
                Assert.Equal("conn_upgrade_fixture", agent.ConnectionId);
                Assert.Equal("pol_upgrade_fixture", agent.PolicyId);
                Assert.Equal("[\"m365_user_profile\"]", agent.AllowedToolsJson);
                Assert.Equal("hash-upgrade-fixture", agent.KeyHash);
                Assert.Equal("m365agt_upgr", agent.KeyPrefix);
                Assert.Equal(AgentStatus.Active, agent.Status);
                Assert.Equal(1, await db.Connections.CountAsync(c => c.Id == "conn_upgrade_fixture"));
                // Existing connections keep Sites.Selected off after the upgrade (AGW-SPO-003 default).
                Assert.False((await db.Connections.AsNoTracking().SingleAsync(c => c.Id == "conn_upgrade_fixture")).SitesSelected);
                Assert.Equal(1, await db.Policies.CountAsync(p => p.Id == "pol_upgrade_fixture"));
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
}
