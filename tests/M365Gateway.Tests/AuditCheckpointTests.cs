using System.Security.Cryptography;
using System.Text;
using M365Gateway.Infrastructure.Audit;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace M365Gateway.Tests;

public sealed class AuditCheckpointTests
{
    private static AuditCheckpointService Checkpoints(AuditChainHarness h, AuditChainOptions? options = null, int everyEvents = 10) =>
        new(h.Db, h.Clock, h.Audit(options), options ?? h.Chain, new AuditCheckpointSettings { EveryEvents = everyEvents });

    private static byte[] NewKey() => RandomNumberGenerator.GetBytes(32);

    [Fact]
    public async Task Checkpoint_pins_chain_head_and_full_verification_passes_without_a_key()
    {
        using var h = new AuditChainHarness();
        await h.AppendAsync(5);

        var checkpoint = await Checkpoints(h).CreateCheckpointAsync(force: true);

        Assert.NotNull(checkpoint);
        Assert.Equal(5, checkpoint.LastEventId);
        Assert.Null(checkpoint.Signature);
        var verification = await h.Audit().VerifyChainAsync();
        Assert.True(verification.Valid, verification.Summary);
        Assert.Equal(1, verification.CheckpointsVerified);
        Assert.Equal(5, verification.EventsVerified);
    }

    [Fact]
    public async Task Checkpoint_is_created_only_after_enough_new_events()
    {
        using var h = new AuditChainHarness();
        await h.AppendAsync(9);
        var service = Checkpoints(h, everyEvents: 10);

        Assert.Null(await service.CreateCheckpointAsync());
        await h.AppendAsync(1);
        var checkpoint = await service.CreateCheckpointAsync();

        Assert.NotNull(checkpoint);
        Assert.Equal(10, checkpoint.LastEventId);
        Assert.Null(await service.CreateCheckpointAsync());
    }

    [Fact]
    public async Task Content_change_before_a_checkpoint_is_still_detected_by_full_verification()
    {
        using var h = new AuditChainHarness();
        await h.AppendAsync(3);
        await Checkpoints(h).CreateCheckpointAsync(force: true);
        await h.AppendAsync(2);
        await h.Db.Database.ExecuteSqlRawAsync("UPDATE AuditEvents SET Outcome = 'denied' WHERE Id = 2");

        var verification = await h.Audit().VerifyChainAsync();

        Assert.False(verification.Valid);
        Assert.Equal(2, verification.FirstBrokenEventId);
    }

    [Fact]
    public async Task Rewriting_history_before_a_checkpoint_is_detected_by_the_pinned_hash()
    {
        using var h = new AuditChainHarness();
        await h.AppendAsync(5);
        await Checkpoints(h).CreateCheckpointAsync(force: true);

        // An attacker with database write access rewrites event 1 and recomputes every later hash,
        // so the chain links again. The checkpoint still pins the old hash of event 5.
        var events = await h.Db.AuditEvents.OrderBy(e => e.Id).ToListAsync();
        events[0].Outcome = "denied";
        var previous = Genesis();
        foreach (var e in events)
        {
            e.PreviousHash = previous;
            e.EventHash = AuditService.ComputeHash(e);
            previous = e.EventHash;
        }
        await h.Db.SaveChangesAsync();

        var verification = await h.Audit().VerifyChainAsync();

        Assert.False(verification.Valid);
        Assert.Contains("checkpoint", verification.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Altered_checkpoint_row_without_a_key_is_detected_by_the_live_event_it_pins()
    {
        using var h = new AuditChainHarness();
        await h.AppendAsync(4);
        await Checkpoints(h).CreateCheckpointAsync(force: true);
        var forged = new string('a', 64);
        await h.Db.Database.ExecuteSqlAsync($"UPDATE AuditCheckpoints SET LastEventHash = {forged}");

        var verification = await h.Audit().VerifyChainAsync();

        Assert.False(verification.Valid);
    }

    [Fact]
    public async Task Signed_checkpoint_verifies_when_the_configured_key_matches()
    {
        var key = NewKey();
        using var h = new AuditChainHarness(key);
        await h.AppendAsync(3);

        var checkpoint = await Checkpoints(h).CreateCheckpointAsync(force: true);

        Assert.NotNull(checkpoint?.Signature);
        Assert.Equal("test-key", checkpoint.SignatureKeyId);
        var verification = await h.Audit().VerifyChainAsync();
        Assert.True(verification.Valid, verification.Summary);
    }

    [Fact]
    public async Task With_a_key_configured_an_unsigned_checkpoint_fails_verification()
    {
        using var h = new AuditChainHarness();
        await h.AppendAsync(3);
        await Checkpoints(h).CreateCheckpointAsync(force: true);

        var keyed = new AuditChainOptions { SigningKey = NewKey(), SigningKeyId = "test-key", ArchiveDirectory = h.Chain.ArchiveDirectory };
        var verification = await h.Audit(keyed).VerifyChainAsync();

        Assert.False(verification.Valid);
        Assert.Contains("signature", verification.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task With_a_key_configured_a_rewritten_signed_checkpoint_is_detected()
    {
        using var h = new AuditChainHarness(NewKey());
        await h.AppendAsync(3);
        await Checkpoints(h).CreateCheckpointAsync(force: true);
        var forged = new string('b', 64);
        await h.Db.Database.ExecuteSqlAsync($"UPDATE AuditCheckpoints SET LastEventHash = {forged}");

        var verification = await h.Audit().VerifyChainAsync();

        Assert.False(verification.Valid);
        Assert.Contains("signature", verification.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Incremental_verification_checks_only_events_after_the_latest_checkpoint()
    {
        using var h = new AuditChainHarness();
        await h.AppendAsync(3);
        await Checkpoints(h).CreateCheckpointAsync(force: true);
        await h.AppendAsync(2);
        await h.Db.Database.ExecuteSqlRawAsync("UPDATE AuditEvents SET Outcome = 'denied' WHERE Id = 1");

        var full = await h.Audit().VerifyChainAsync();
        var incremental = await h.Audit().VerifyChainIncrementalAsync();

        Assert.False(full.Valid);
        Assert.True(incremental.Valid, incremental.Summary);
        Assert.Equal(2, incremental.EventsVerified);

        await h.Db.Database.ExecuteSqlRawAsync("UPDATE AuditEvents SET Outcome = 'denied' WHERE Id = 5");
        var afterCheckpoint = await h.Audit().VerifyChainIncrementalAsync();
        Assert.False(afterCheckpoint.Valid);
        Assert.Equal(5, afterCheckpoint.FirstBrokenEventId);
    }

    [Fact]
    public async Task Full_verification_without_checkpoints_matches_the_original_chain_check()
    {
        using var h = new AuditChainHarness();
        await h.AppendAsync(4);

        var verification = await h.Audit().VerifyChainAsync();

        Assert.True(verification.Valid, verification.Summary);
        Assert.Equal(0, verification.CheckpointsVerified);
        Assert.Equal(4, verification.EventsVerified);
    }

    private static string Genesis() => AuditChainHarness.Genesis;
}
