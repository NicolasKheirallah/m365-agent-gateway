using Azure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using M365Gateway.Infrastructure;
using M365Gateway.Infrastructure.Audit;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.Data;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// Opt-in live Azure verification tests (run only when M365GW_LIVE_KV_URI or M365GW_LIVE_PG_CONN is set).
/// Skips silently during normal offline test runs.
/// </summary>
public sealed class LiveAzureValidationTests
{
    [Fact]
    public async Task Live_Azure_KeyVault_and_PostgreSQL_when_configured()
    {
        var kvRef = Environment.GetEnvironmentVariable("M365GW_LIVE_KV_REF");
        if (!string.IsNullOrWhiteSpace(kvRef))
        {
            var resolver = new AzureKeyVaultSecretResolver(new AzureCliCredential());
            var value = await resolver.ResolveAsync(kvRef);
            Assert.Equal("live-kv-verified-2026-12-20", value);
        }

        var pgConn = Environment.GetEnvironmentVariable("M365GW_LIVE_PG_CONN");
        if (!string.IsNullOrWhiteSpace(pgConn))
        {
            var tempDir = Path.Combine(Path.GetTempPath(), $"m365gw-live-pg-{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var config = new ConfigurationBuilder()
                    .AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Gateway:DataDirectory"] = tempDir,
                        ["Gateway:Storage:Provider"] = "PostgreSql",
                        ["Gateway:Storage:ConnectionString"] = pgConn,
                    })
                    .Build();
                var services = new ServiceCollection();
                services.AddLogging();
                services.AddSingleton(TimeProvider.System);
                services.AddGatewayInfrastructure(config, tempDir);
                await using var sp = services.BuildServiceProvider();
                using var scope = sp.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
                Assert.Equal("Npgsql.EntityFrameworkCore.PostgreSQL", db.Database.ProviderName);
                await db.Database.EnsureCreatedAsync();

                var audit = scope.ServiceProvider.GetRequiredService<IAuditService>();
                var appended = await audit.AppendAsync(new AuditDraft
                {
                    CorrelationId = "live-azure-pg-val",
                    EventType = "live.azure.postgres_check",
                    ActorType = "System",
                    ActorId = "live-validation",
                    Outcome = "completed",
                });
                Assert.True(appended.Id > 0);
                var verified = await audit.VerifyChainAsync();
                Assert.True(verified.Valid);
            }
            finally
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
