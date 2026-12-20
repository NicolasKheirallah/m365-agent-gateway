using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using M365Gateway.Infrastructure.Audit;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// Concurrent audit appends (AGW-PERF-002). Ordinary appends no longer queue behind one global lock. They link optimistically
/// and the unique PreviousHash index refuses a fork, so a losing append retries. A serialized operation still excludes every
/// append, and the chain verifies after any interleaving.
/// </summary>
[Trait("Category", "Security")]
public sealed class AuditAppendConcurrencyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "m365-audit-concurrency-" + Guid.NewGuid().ToString("N"));

    public AuditAppendConcurrencyTests()
    {
        Directory.CreateDirectory(_root);
        // Created once here, so concurrent test contexts never race to create the schema.
        using var context = new GatewayDbContext(new DbContextOptionsBuilder<GatewayDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_root, "gateway.db")};Default Timeout=30;Pooling=False").Options);
        context.Database.EnsureCreated();
    }

    [Fact]
    public async Task Two_appends_that_read_the_same_tail_both_land_on_one_linear_chain()
    {
        // Both appends reach their INSERT before either one writes, so both read the same tail. The first write wins
        // and the second must retry against the new tail. A gate that held the first append until the second finished
        // would deadlock here, which the rendezvous timeout turns into a failure.
        var rendezvous = new Rendezvous(parties: 2);
        var gate = new AuditChainGate();
        await using var first = OpenContext(new RendezvousInterceptor(rendezvous));
        await using var second = OpenContext(new RendezvousInterceptor(rendezvous));
        var auditA = new AuditService(first, TimeProvider.System, gate, new AuditChainOptions());
        var auditB = new AuditService(second, TimeProvider.System, gate, new AuditChainOptions());

        var appends = await Task.WhenAll(
            auditA.AppendAsync(Draft("rendezvous.a")),
            auditB.AppendAsync(Draft("rendezvous.b"))).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(2, appends.Select(e => e.Id).Distinct().Count());
        await using var verifier = OpenContext();
        var verification = await new AuditService(verifier, TimeProvider.System, gate, new AuditChainOptions()).VerifyChainAsync();
        Assert.True(verification.Valid, verification.Summary);
        Assert.Equal(2L, verification.EventsVerified);
    }

    [Fact]
    public async Task Sixty_four_concurrent_appends_from_separate_contexts_produce_one_verifiable_chain()
    {
        var gate = new AuditChainGate();
        var appends = Enumerable.Range(0, 64).Select(async i =>
        {
            await using var context = OpenContext();
            var audit = new AuditService(context, TimeProvider.System, gate, new AuditChainOptions());
            return await audit.AppendAsync(Draft("stress." + i));
        }).ToArray();

        var written = await Task.WhenAll(appends).WaitAsync(TimeSpan.FromSeconds(120));

        Assert.Equal(64, written.Select(e => e.Id).Distinct().Count());
        await using var verifier = OpenContext();
        var verification = await new AuditService(verifier, TimeProvider.System, gate, new AuditChainOptions()).VerifyChainAsync();
        Assert.True(verification.Valid, verification.Summary);
        Assert.Equal(64L, verification.EventsVerified);
    }

    [Fact]
    public async Task A_serialized_operation_still_excludes_ordinary_appends_until_it_finishes()
    {
        var gate = new AuditChainGate();
        await using var owner = OpenContext();
        await using var other = OpenContext();
        var auditOwner = new AuditService(owner, TimeProvider.System, gate, new AuditChainOptions());
        var auditOther = new AuditService(other, TimeProvider.System, gate, new AuditChainOptions());
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var serialized = auditOwner.ExecuteSerializedAsync(async ct =>
        {
            await auditOwner.AppendAsync(Draft("serialized.inside"), ct);
            entered.SetResult();
            await release.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
            return 1;
        });
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(30));

        var ordinary = auditOther.AppendAsync(Draft("ordinary.waiting"));
        await Task.Delay(300);
        Assert.False(ordinary.IsCompleted, "An ordinary append ran inside a serialized operation.");

        release.SetResult();
        await serialized.WaitAsync(TimeSpan.FromSeconds(30));
        await ordinary.WaitAsync(TimeSpan.FromSeconds(30));

        await using var verifier = OpenContext();
        var verification = await new AuditService(verifier, TimeProvider.System, gate, new AuditChainOptions()).VerifyChainAsync();
        Assert.True(verification.Valid, verification.Summary);
        Assert.Equal(2L, verification.EventsVerified);
    }

    [Fact]
    public async Task Timestamps_never_decrease_along_the_chain_under_concurrency()
    {
        var gate = new AuditChainGate();
        var appends = Enumerable.Range(0, 48).Select(async i =>
        {
            await using var context = OpenContext();
            return await new AuditService(context, TimeProvider.System, gate, new AuditChainOptions()).AppendAsync(Draft("order." + i));
        }).ToArray();
        await Task.WhenAll(appends).WaitAsync(TimeSpan.FromSeconds(120));

        await using var reader = OpenContext();
        var stamps = await reader.AuditEvents.AsNoTracking().OrderBy(e => e.Id).Select(e => e.Timestamp).ToListAsync();
        for (var i = 1; i < stamps.Count; i++)
        {
            Assert.True(stamps[i] >= stamps[i - 1], $"Event {i + 1} is timestamped before event {i}.");
        }
    }

    [Fact]
    public async Task A_clock_that_steps_back_does_not_move_the_chain_timestamps_backwards()
    {
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero));
        var gate = new AuditChainGate();
        await using var context = OpenContext();
        var audit = new AuditService(context, clock, gate, new AuditChainOptions());

        for (var i = 0; i < 6; i++)
        {
            await audit.AppendAsync(Draft("clock." + i));
            clock.Advance(i % 2 == 0 ? TimeSpan.FromMinutes(-5) : TimeSpan.FromSeconds(7));
        }

        var stamps = await context.AuditEvents.AsNoTracking().OrderBy(e => e.Id).Select(e => e.Timestamp).ToListAsync();
        Assert.Equal(6, stamps.Count);
        for (var i = 1; i < stamps.Count; i++)
        {
            Assert.True(stamps[i] >= stamps[i - 1], $"Event {i + 1} is timestamped before event {i}.");
        }
    }

    [Fact]
    public async Task A_serialized_operation_cancelled_while_queued_does_not_leave_the_gate_held()
    {
        var gate = new AuditChainGate();
        await using var owner = OpenContext();
        await using var waiter = OpenContext();
        await using var ordinary = OpenContext();
        var auditOwner = new AuditService(owner, TimeProvider.System, gate, new AuditChainOptions());
        var auditWaiter = new AuditService(waiter, TimeProvider.System, gate, new AuditChainOptions());
        var auditOrdinary = new AuditService(ordinary, TimeProvider.System, gate, new AuditChainOptions());
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var holding = auditOwner.ExecuteSerializedAsync(async ct =>
        {
            entered.SetResult();
            await release.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
            return 1;
        });
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(30));

        using var cancelled = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        var queued = auditWaiter.ExecuteSerializedAsync(_ => Task.FromResult(2), cancelled.Token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queued).WaitAsync(TimeSpan.FromSeconds(30));

        release.SetResult();
        await holding.WaitAsync(TimeSpan.FromSeconds(30));

        var appended = await auditOrdinary.AppendAsync(Draft("after.cancelled")).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.True(appended.Id > 0);
    }

    private static AuditDraft Draft(string eventType) => new()
    {
        EventType = eventType,
        ActorType = "System",
        ActorId = "concurrency-test",
        Outcome = "completed",
    };

    private GatewayDbContext OpenContext(IInterceptor? interceptor = null)
    {
        var builder = new DbContextOptionsBuilder<GatewayDbContext>()
            .UseSqlite($"Data Source={Path.Combine(_root, "gateway.db")};Default Timeout=30;Pooling=False");
        if (interceptor is not null) builder.AddInterceptors(interceptor);
        return new GatewayDbContext(builder.Options);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        SqliteConnectionCleanup.TryDeleteDirectory(_root);
    }

    /// <summary>Releases all parties once each has arrived, or fails after a timeout so a deadlock shows up as a failed test.</summary>
    private sealed class Rendezvous(int parties)
    {
        private readonly TaskCompletionSource _all = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _arrived;

        public async Task ArriveAsync(CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _arrived) == parties) _all.TrySetResult();
            await _all.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
        }
    }

    /// <summary>Holds the first save of each context until the rendezvous is complete. Later saves pass straight through.</summary>
    private sealed class RendezvousInterceptor(Rendezvous rendezvous) : SaveChangesInterceptor
    {
        private int _waited;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Exchange(ref _waited, 1) == 0)
            {
                await rendezvous.ArriveAsync(cancellationToken);
            }
            return result;
        }
    }
}
