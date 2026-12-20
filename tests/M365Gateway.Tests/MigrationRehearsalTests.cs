using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using M365Gateway.Infrastructure.Audit;
using M365Gateway.Infrastructure.Data;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// Schema upgrade and rollback rehearsals (AGW-FND-007). A populated install is walked through every migration:
/// each step is applied, rolled back and applied again. After each step the schema must equal the schema recorded
/// for that step, the audit rows must survive, and at the head the audit chain must still verify. The rehearsal
/// reads the migration list from the assembly, so a migration added later is rehearsed without editing this test.
/// </summary>
[Trait("Category", "Security")]
public sealed class MigrationRehearsalTests
{
    private static readonly DateTimeOffset FirstEvent = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Every_migration_rolls_back_and_reapplies_to_its_recorded_schema_without_losing_audit_rows()
    {
        await using var rehearsal = new MigrationRehearsal();
        var migrations = rehearsal.Migrations;
        Assert.True(migrations.Count > 1, "The rehearsal needs at least two migrations.");

        await rehearsal.MigrateToAsync(migrations[0]);
        await rehearsal.SeedAuditChainAsync(3);
        var schemas = new string[migrations.Count];
        schemas[0] = await rehearsal.SchemaAsync();

        for (var i = 1; i < migrations.Count; i++)
        {
            var step = migrations[i];

            await rehearsal.MigrateToAsync(step);
            schemas[i] = await rehearsal.SchemaAsync();
            Assert.Equal(3L, await rehearsal.AuditRowCountAsync());

            await rehearsal.MigrateToAsync(migrations[i - 1]);
            var rolledBack = await rehearsal.SchemaAsync();
            Assert.True(ExpectedAfterRollback(step, schemas[i - 1]) == rolledBack,
                $"Rolling back '{step}' did not restore the schema recorded before it. {Difference(schemas[i - 1], rolledBack)}");
            Assert.Equal(3L, await rehearsal.AuditRowCountAsync());

            await rehearsal.MigrateToAsync(step);
            var reapplied = await rehearsal.SchemaAsync();
            Assert.True(schemas[i] == reapplied,
                $"Re-applying '{step}' after a rollback did not reproduce its schema. {Difference(schemas[i], reapplied)}");
        }

        Assert.Empty(await rehearsal.PendingMigrationsAsync());
        var verification = await rehearsal.VerifyChainAsync();
        Assert.True(verification.Valid, verification.Summary);
        Assert.Equal(3L, verification.EventsVerified);
    }

    [Fact]
    public async Task A_populated_first_schema_upgrades_to_head_and_the_chain_verifies_across_a_full_rollback()
    {
        await using var rehearsal = new MigrationRehearsal();
        var first = rehearsal.Migrations[0];
        var head = rehearsal.Migrations[^1];

        await rehearsal.MigrateToAsync(first);
        await rehearsal.SeedAuditChainAsync(5);

        await rehearsal.MigrateToAsync(head);
        Assert.Empty(await rehearsal.PendingMigrationsAsync());
        Assert.True((await rehearsal.VerifyChainAsync()).Valid);

        await rehearsal.MigrateToAsync(first);
        Assert.Equal(5L, await rehearsal.AuditRowCountAsync());

        await rehearsal.MigrateToAsync(head);
        var verification = await rehearsal.VerifyChainAsync();
        Assert.True(verification.Valid, verification.Summary);
        Assert.Equal(5L, verification.EventsVerified);
    }

    /// <summary>
    /// Rollbacks whose restored schema differs from the recorded one on purpose. Each entry names the one schema line that
    /// changes and the reason. Any other difference fails the rehearsal. Do not add an entry to hide drift.
    /// </summary>
    private static readonly (string Migration, string Recorded, string RolledBack)[] KnownRollbackDeviations =
    [
        // SQLite cannot add a NOT NULL column without a default to a populated table, so the Down of this migration
        // restores EnhancedAudit with DEFAULT 0. The application before the migration always writes the column, so
        // its behaviour is unchanged. Rebuilding the Agents table to remove the default is not done: Agents is the
        // parent of several foreign keys, and a rebuild is the riskier change.
        ("20261220083657_RemoveAgentEnhancedAudit",
            "column|Agents|EnhancedAudit|INTEGER|1||0",
            "column|Agents|EnhancedAudit|INTEGER|1|0|0"),
    ];

    /// <summary>The schema a rollback of <paramref name="migration"/> must produce: the recorded schema with its documented deviations applied.</summary>
    private static string ExpectedAfterRollback(string migration, string recorded)
    {
        var expected = recorded;
        foreach (var (name, from, to) in KnownRollbackDeviations)
        {
            if (name != migration) continue;
            Assert.Contains(from, expected.Split('\n'));
            expected = string.Join("\n", expected.Split('\n').Select(line => line == from ? to : line));
        }
        return expected;
    }

    /// <summary>The first differing schema lines in each direction, so a failed rehearsal names the object that changed.</summary>
    private static string Difference(string expected, string actual)
    {
        var want = expected.Split('\n').ToHashSet(StringComparer.Ordinal);
        var have = actual.Split('\n').ToHashSet(StringComparer.Ordinal);
        var missing = want.Except(have).Take(5);
        var extra = have.Except(want).Take(5);
        return $"Missing: [{string.Join("; ", missing)}] Unexpected: [{string.Join("; ", extra)}]";
    }

    /// <summary>One file-backed SQLite install, opened with the production connection options for each step.</summary>
    private sealed class MigrationRehearsal : IAsyncDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "m365-rehearsal-" + Guid.NewGuid().ToString("N"));
        private readonly string _connectionString;

        public MigrationRehearsal()
        {
            Directory.CreateDirectory(_directory);
            _connectionString = $"Data Source={Path.Combine(_directory, "gateway.db")};Default Timeout=30;Foreign Keys=True";
            using var context = CreateContext();
            Migrations = context.Database.GetMigrations().ToArray();
        }

        public IReadOnlyList<string> Migrations { get; }

        public async Task MigrateToAsync(string target)
        {
            await using var context = CreateContext();
            await context.GetService<IMigrator>().MigrateAsync(target);
        }

        public async Task<IReadOnlyList<string>> PendingMigrationsAsync()
        {
            await using var context = CreateContext();
            return (await context.Database.GetPendingMigrationsAsync()).ToList();
        }

        /// <summary>Inserts a hash-linked chain through the same hash function the gateway uses, with the raw SQL of the first schema.</summary>
        public async Task SeedAuditChainAsync(int count)
        {
            await using var context = CreateContext();
            await context.Database.OpenConnectionAsync();
            try
            {
                var previous = AuditService.GenesisHash;
                for (var i = 0; i < count; i++)
                {
                    var entity = new AuditEventEntity
                    {
                        Timestamp = FirstEvent.AddSeconds(i),
                        CorrelationId = $"rehearsal{i:D8}",
                        EventType = "rehearsal.event",
                        ActorType = "System",
                        ActorId = "rehearsal",
                        MetadataJson = "{}",
                        PreviousHash = previous,
                        EventHash = string.Empty,
                    };
                    entity.EventHash = AuditService.ComputeHash(entity);
                    await ExecuteAsync(context, """
                        INSERT INTO AuditEvents (Timestamp, CorrelationId, EventType, ActorType, ActorId, MetadataJson, PreviousHash, EventHash)
                        VALUES ($timestamp, $correlation, $eventType, $actorType, $actorId, $metadata, $previous, $hash);
                        """,
                        ("$timestamp", entity.Timestamp.UtcTicks),
                        ("$correlation", entity.CorrelationId),
                        ("$eventType", entity.EventType),
                        ("$actorType", entity.ActorType),
                        ("$actorId", entity.ActorId),
                        ("$metadata", entity.MetadataJson),
                        ("$previous", entity.PreviousHash),
                        ("$hash", entity.EventHash));
                    previous = entity.EventHash;
                }
            }
            finally
            {
                await context.Database.CloseConnectionAsync();
            }
        }

        public async Task<long> AuditRowCountAsync()
        {
            await using var context = CreateContext();
            await context.Database.OpenConnectionAsync();
            try
            {
                return (long)(await Scalar(context, "SELECT COUNT(*) FROM AuditEvents") ?? 0L);
            }
            finally
            {
                await context.Database.CloseConnectionAsync();
            }
        }

        public async Task<AuditVerification> VerifyChainAsync()
        {
            await using var context = CreateContext();
            var audit = new AuditService(context, TimeProvider.System, new AuditChainGate(), new AuditChainOptions());
            return await audit.VerifyChainAsync();
        }

        /// <summary>
        /// A canonical text form of every table, column, index, view and trigger, excluding the migration history. Two
        /// schemas are equal exactly when their forms are equal, whatever order SQLite recorded the columns in.
        /// </summary>
        public async Task<string> SchemaAsync()
        {
            await using var context = CreateContext();
            await context.Database.OpenConnectionAsync();
            try
            {
                var lines = new List<string>();
                var tables = await Column(context,
                    "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' AND name <> '__EFMigrationsHistory'");
                foreach (var table in tables)
                {
                    foreach (var row in await Rows(context, $"PRAGMA table_info(\"{table}\")", 6))
                    {
                        lines.Add($"column|{table}|{row[1]}|{row[2]}|{row[3]}|{row[4]}|{row[5]}");
                    }
                    foreach (var index in await Rows(context, $"PRAGMA index_list(\"{table}\")", 5))
                    {
                        lines.Add($"index|{table}|{index[1]}|{index[2]}|{index[3]}|{index[4]}");
                        foreach (var part in await Rows(context, $"PRAGMA index_info(\"{index[1]}\")", 3))
                        {
                            lines.Add($"indexcolumn|{index[1]}|{part[0]}|{part[2]}");
                        }
                    }
                }
                foreach (var row in await Rows(context,
                    "SELECT type, name, COALESCE(sql, '') FROM sqlite_master WHERE type IN ('view', 'trigger') ORDER BY name", 3))
                {
                    lines.Add($"{row[0]}|{row[1]}|{row[2]}");
                }
                lines.Sort(StringComparer.Ordinal);
                return string.Join("\n", lines);
            }
            finally
            {
                await context.Database.CloseConnectionAsync();
            }
        }

        private GatewayDbContext CreateContext()
        {
            var options = new DbContextOptionsBuilder<GatewayDbContext>().UseSqlite(_connectionString).Options;
            return new GatewayDbContext(options);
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

        private static async Task<object?> Scalar(GatewayDbContext db, string sql)
        {
            await using var command = db.Database.GetDbConnection().CreateCommand();
            command.CommandText = sql;
            return await command.ExecuteScalarAsync();
        }

        private static async Task<List<string>> Column(GatewayDbContext db, string sql)
        {
            var values = new List<string>();
            foreach (var row in await Rows(db, sql, 1))
            {
                values.Add(row[0]!);
            }
            return values;
        }

        private static async Task<List<string?[]>> Rows(GatewayDbContext db, string sql, int width)
        {
            await using var command = db.Database.GetDbConnection().CreateCommand();
            command.CommandText = sql;
            var rows = new List<string?[]>();
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                var values = new string?[width];
                for (var i = 0; i < width; i++)
                {
                    values[i] = await reader.IsDBNullAsync(i) ? null : Convert.ToString(reader.GetValue(i), System.Globalization.CultureInfo.InvariantCulture);
                }
                rows.Add(values);
            }
            return rows;
        }

        public ValueTask DisposeAsync()
        {
            SqliteConnection.ClearAllPools();
            try
            {
                if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
            }
            catch (IOException)
            {
                // A locked file on a slow runner is left for the OS temp cleaner; the test result is unaffected.
            }
            return ValueTask.CompletedTask;
        }
    }
}
