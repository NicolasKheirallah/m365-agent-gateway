using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using M365Gateway.Infrastructure.Data;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// Upgrade of an install at the schema before saved policy scenarios (AGW-POL-005). Existing policies and their
/// revisions must keep their documents and gain an empty scenario set.
/// </summary>
[Trait("Category", "Policy")]
public sealed class PolicyScenarioMigrationTests
{
    [Fact]
    public async Task Upgrading_an_install_before_scenarios_keeps_policies_and_gives_them_no_scenarios()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"m365-scenarios-upgrade-{Guid.NewGuid():N}.db");
        try
        {
            var services = new ServiceCollection();
            services.AddDbContext<GatewayDbContext>(options =>
                options.UseSqlite($"Data Source={dbPath};Pooling=False;Foreign Keys=True;Default Timeout=30"));
            await using var provider = services.BuildServiceProvider();
            const string document = """{"schemaVersion":1,"allowedTools":["m365_user_profile"]}""";

            await using (var scope = provider.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
                await db.GetService<IMigrator>().MigrateAsync("20261220102021_AddConnectionSitesSelected");
                await db.Database.OpenConnectionAsync();
                await using (var command = db.Database.GetDbConnection().CreateCommand())
                {
                    command.CommandText = """
                        INSERT INTO Policies (Id, Name, Description, Version, DocumentJson, IsActive, CreatedAt, CreatedBy, UpdatedAt, UpdatedBy)
                        VALUES ('pol_scenario_upgrade', 'scenario-upgrade-fixture', 'Upgrade fixture policy.', 2, $document, 1,
                            639317160000000000, 'tests', 639317160000000000, 'tests');
                        """;
                    command.Parameters.Add(new SqliteParameter("$document", document));
                    await command.ExecuteNonQueryAsync();
                }
                await using (var command = db.Database.GetDbConnection().CreateCommand())
                {
                    command.CommandText = """
                        INSERT INTO PolicyRevisions (PolicyId, Version, DocumentJson, CreatedAt, CreatedBy, ChangeNote)
                        VALUES ('pol_scenario_upgrade', 2, $document, 639317160000000000, 'tests', 'Upgrade fixture revision.');
                        """;
                    command.Parameters.Add(new SqliteParameter("$document", document));
                    await command.ExecuteNonQueryAsync();
                }
                await db.Database.CloseConnectionAsync();
            }

            await GatewayDatabaseBootstrapper.MigrateAsync(provider);

            await using (var scope = provider.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
                Assert.Empty(await db.Database.GetPendingMigrationsAsync());

                var policy = await db.Policies.AsNoTracking().SingleAsync(p => p.Id == "pol_scenario_upgrade");
                Assert.Equal(document, policy.DocumentJson);
                Assert.Equal(2, policy.Version);
                Assert.Equal("[]", policy.ScenariosJson);

                var revision = await db.PolicyRevisions.AsNoTracking().SingleAsync(r => r.PolicyId == "pol_scenario_upgrade");
                Assert.Equal(document, revision.DocumentJson);
                Assert.Equal("[]", revision.ScenariosJson);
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
