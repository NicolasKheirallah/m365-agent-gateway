using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using M365Gateway.Infrastructure.Data;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// Upgrade of an install at the schema before two-person policy review (AGW-POL-004). Existing policies and their
/// revisions must keep their documents, and the new PolicyChanges table must exist and be empty.
/// </summary>
[Trait("Category", "Policy")]
public sealed class PolicyChangeMigrationTests
{
    [Fact]
    public async Task Upgrading_an_install_before_policy_review_keeps_policies_and_adds_an_empty_change_table()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"m365-policy-review-upgrade-{Guid.NewGuid():N}.db");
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
                await db.GetService<IMigrator>().MigrateAsync("20261220104251_AddPolicyScenarios");
                await db.Database.OpenConnectionAsync();
                await using (var command = db.Database.GetDbConnection().CreateCommand())
                {
                    command.CommandText = """
                        INSERT INTO Policies (Id, Name, Description, Version, DocumentJson, ScenariosJson, IsActive, CreatedAt, CreatedBy, UpdatedAt, UpdatedBy)
                        VALUES ('pol_review_upgrade', 'review-upgrade-fixture', 'Upgrade fixture policy.', 3, $document, '[]', 1,
                            639317160000000000, 'tests', 639317160000000000, 'tests');
                        """;
                    command.Parameters.Add(new SqliteParameter("$document", document));
                    await command.ExecuteNonQueryAsync();
                }
                await using (var command = db.Database.GetDbConnection().CreateCommand())
                {
                    command.CommandText = """
                        INSERT INTO PolicyRevisions (PolicyId, Version, DocumentJson, ScenariosJson, CreatedAt, CreatedBy, ChangeNote)
                        VALUES ('pol_review_upgrade', 3, $document, '[]', 639317160000000000, 'tests', 'Upgrade fixture revision.');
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

                var policy = await db.Policies.AsNoTracking().SingleAsync(p => p.Id == "pol_review_upgrade");
                Assert.Equal(document, policy.DocumentJson);
                Assert.Equal(3, policy.Version);

                var revision = await db.PolicyRevisions.AsNoTracking().SingleAsync(r => r.PolicyId == "pol_review_upgrade");
                Assert.Equal(document, revision.DocumentJson);

                await db.Database.OpenConnectionAsync();
                await using (var count = db.Database.GetDbConnection().CreateCommand())
                {
                    count.CommandText = "SELECT COUNT(*) FROM PolicyChanges;";
                    Assert.Equal(0L, (long)(await count.ExecuteScalarAsync())!);
                }
                await using (var insert = db.Database.GetDbConnection().CreateCommand())
                {
                    insert.CommandText = """
                        INSERT INTO PolicyChanges (Id, Kind, Status, PolicyId, TargetName, BaseVersion, Description, DocumentJson, ScenariosJson, ProposedBy, ProposedAt)
                        VALUES ('pch_upgrade_fixture', 'policy_update', 'pending', 'pol_review_upgrade', 'review-upgrade-fixture', 3,
                            'Upgrade fixture change.', $document, '[]', 'tests', 639317160000000000);
                        """;
                    insert.Parameters.Add(new SqliteParameter("$document", document));
                    Assert.Equal(1, await insert.ExecuteNonQueryAsync());
                }
                await using (var read = db.Database.GetDbConnection().CreateCommand())
                {
                    read.CommandText = "SELECT Status, BaseVersion FROM PolicyChanges WHERE Id = 'pch_upgrade_fixture';";
                    await using var reader = await read.ExecuteReaderAsync();
                    Assert.True(await reader.ReadAsync());
                    Assert.Equal("pending", reader.GetString(0));
                    Assert.Equal(3, reader.GetInt32(1));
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
}
