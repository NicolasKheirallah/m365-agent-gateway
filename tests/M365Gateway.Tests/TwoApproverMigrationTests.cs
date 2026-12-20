using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using M365Gateway.Infrastructure.Data;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// Upgrade of an install that already holds approvals (AGW-APR-008). Existing approvals need exactly one approval, so
/// they keep their status and gain an empty first-approval record. New rows default to one required approval.
/// </summary>
[Trait("Category", "Security")]
public sealed class TwoApproverMigrationTests
{
    private const string PreviousMigration = "20261220133735_AddAuditSiemCursors";

    [Fact]
    public async Task Upgrading_keeps_existing_approvals_single_approval_and_defaults_new_rows_to_one()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"m365-two-approver-upgrade-{Guid.NewGuid():N}.db");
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
                await db.GetService<IMigrator>().MigrateAsync(PreviousMigration);
                await db.Database.OpenConnectionAsync();
                await ExecuteAsync(db, """
                    INSERT INTO Connections (Id, Name, Description, Provider, TenantId, TenantName, ClientId, AuthenticationMode,
                        CredentialReference, GraphBaseUrl, SimulatedDelegatedPermissionsJson, SitesSelected, Status, CreatedAt, UpdatedAt)
                    VALUES ('conn_two_upgrade', 'Two approver upgrade fixture', 'Upgrade fixture connection.', 'mock',
                        '11111111-1111-1111-1111-111111111111', 'Synthetic tenant', 'two-approver-upgrade-client', 0, '',
                        'https://graph.microsoft.com/v1.0', '[]', 0, 0, $created, $created);
                    """, ("$created", created));
                await ExecuteAsync(db, """
                    INSERT INTO Policies (Id, Name, Description, Version, DocumentJson, IsActive, CreatedAt, CreatedBy, UpdatedAt, UpdatedBy)
                    VALUES ('pol_two_upgrade', 'two-approver-upgrade-fixture', 'Upgrade fixture policy.', 1, '{"schemaVersion":1}', 1,
                        $created, 'tests', $created, 'tests');
                    """, ("$created", created));
                await ExecuteAsync(db, """
                    INSERT INTO Agents (Id, Name, Description, Owner, ClientType, ConnectionId, PolicyId, AllowedToolsJson, AllowedTenantsJson,
                        AllowedUserObjectIdsJson, EntraClientId, KeyHash, KeyPrefix, Status, CreatedAt, UpdatedAt)
                    VALUES ('agt_two_upgrade', 'Two approver upgrade agent', '', 'tests', 'mcp-client', 'conn_two_upgrade',
                        'pol_two_upgrade', '["m365_send_email"]', '["11111111-1111-1111-1111-111111111111"]', '[]', NULL,
                        'two-approver-upgrade-hash', 'm365agt_two_up', 0, $created, $created);
                    """, ("$created", created));
                await ExecuteAsync(db, """
                    INSERT INTO Approvals (Id, AgentId, PolicyId, PolicyVersion, ConnectionId, TenantId, UserObjectId, ClientAppId,
                        AuthenticationMode, ToolName, ToolVersion, ArgumentsHash, ProtectedArguments, Status, CreatedAt, ExpiresAt)
                    VALUES ('apr_two_upgrade', 'agt_two_upgrade', 'pol_two_upgrade', 1, 'conn_two_upgrade',
                        '11111111-1111-1111-1111-111111111111', 'upgrade-requester', 'two-approver-upgrade-client', 0,
                        'm365_send_email', '1.0.0', 'two-approver-upgrade-arguments', 'ciphertext-fixture', 0, $created, $expires);
                    """, ("$created", created), ("$expires", expires));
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
                    var existing = await QueryAsync(db, "SELECT Status, RequiredApprovals, FirstApprovedBy, FirstApprovedAt, FirstApprovalComment FROM Approvals WHERE Id = 'apr_two_upgrade'");
                    Assert.Equal(0L, existing[0]);
                    Assert.Equal(1L, existing[1]);
                    Assert.Null(existing[2]);
                    Assert.Null(existing[3]);
                    Assert.Null(existing[4]);

                    await ExecuteAsync(db, """
                        INSERT INTO Approvals (Id, AgentId, PolicyId, PolicyVersion, ConnectionId, TenantId, UserObjectId, ClientAppId,
                            AuthenticationMode, ToolName, ToolVersion, ArgumentsHash, ProtectedArguments, Status, CreatedAt, ExpiresAt)
                        VALUES ('apr_two_default', 'agt_two_upgrade', 'pol_two_upgrade', 1, 'conn_two_upgrade',
                            '11111111-1111-1111-1111-111111111111', 'upgrade-requester', 'two-approver-upgrade-client', 0,
                            'm365_send_email', '1.0.0', 'two-approver-default-arguments', 'ciphertext-fixture', 0, $created, $expires);
                        """, ("$created", created), ("$expires", expires));
                    var defaulted = await QueryAsync(db, "SELECT RequiredApprovals FROM Approvals WHERE Id = 'apr_two_default'");
                    Assert.Equal(1L, defaulted[0]);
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
