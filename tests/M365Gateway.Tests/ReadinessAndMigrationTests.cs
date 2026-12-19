using System.Net;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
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
                Assert.Equal(3, applied.Length);
                Assert.EndsWith("_InitialCreate", applied[0]);
                Assert.EndsWith("_AddDelegatedOAuthSessions", applied[1]);
                Assert.EndsWith("_M1EmergencyControlsAndAgentCredentials", applied[2]);

                await db.Database.OpenConnectionAsync();
                await using (var command = db.Database.GetDbConnection().CreateCommand())
                {
                    command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table'";
                    var tables = new HashSet<string>(StringComparer.Ordinal);
                    await using (var reader = await command.ExecuteReaderAsync())
                    {
                        while (await reader.ReadAsync()) tables.Add(reader.GetString(0));
                    }
                    foreach (var table in new[] { "AuditEvents", "Connections", "DelegatedSessions", "DelegatedOAuthRequests", "Policies", "Agents", "PolicyRevisions", "Approvals", "GatewayControlState", "__EFMigrationsHistory" })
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
}
