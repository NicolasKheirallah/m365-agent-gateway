using M365Gateway.Infrastructure.Audit;
using M365Gateway.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace M365Gateway.Tests.TestSupport;

/// <summary>A file-backed SQLite audit chain with a controllable clock, for checkpoint and retention tests.</summary>
public sealed class AuditChainHarness : IDisposable
{
    public const string Genesis = AuditService.GenesisHash;

    public AuditChainHarness(byte[]? signingKey = null)
    {
        Root = Path.Combine(Path.GetTempPath(), "m365-audit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
        var options = new DbContextOptionsBuilder<GatewayDbContext>()
            .UseSqlite($"Data Source={Path.Combine(Root, "gateway.db")};Pooling=False")
            .Options;
        Db = new GatewayDbContext(options);
        Db.Database.EnsureCreated();
        Clock = new MutableTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        Chain = new AuditChainOptions
        {
            SigningKey = signingKey,
            SigningKeyId = "test-key",
            ArchiveDirectory = Path.Combine(Root, "archive"),
        };
    }

    public string Root { get; }
    public GatewayDbContext Db { get; }
    public MutableTimeProvider Clock { get; }
    public AuditChainGate Gate { get; } = new();
    public AuditChainOptions Chain { get; }

    public AuditService Audit(AuditChainOptions? options = null) =>
        new(Db, Clock, Gate, options ?? Chain);

    public static AuditDraft Draft(string eventType = "fixture.event", string outcome = "completed") => new()
    {
        EventType = eventType,
        ActorType = "System",
        ActorId = "fixture",
        Outcome = outcome,
    };

    public async Task AppendAsync(int count, string eventType = "fixture.event")
    {
        var audit = Audit();
        for (var i = 0; i < count; i++) await audit.AppendAsync(Draft(eventType));
    }

    public void Dispose()
    {
        Db.Dispose();
        SqliteConnectionCleanup.TryDeleteDirectory(Root);
    }
}

internal static class SqliteConnectionCleanup
{
    public static void TryDeleteDirectory(string path)
    {
        try
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
            // Best effort: a temp directory left behind by the OS is not a test failure.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
