using System.Security.Cryptography;
using M365Gateway.Core.Auth;
using M365Gateway.Infrastructure.Audit;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace M365Gateway.Tests;

public sealed class AuditRetentionTests
{
    private static readonly TimeSpan OldAge = TimeSpan.FromDays(400);

    private static AuditRetentionService Retention(AuditChainHarness h, AuditRetentionSettings? settings = null) =>
        new(h.Db, h.Clock, h.Audit(), h.Chain, settings ?? new AuditRetentionSettings { Enabled = true, RetainDays = 365 });

    /// <summary>Appends <paramref name="old"/> events that are older than the retention window, then <paramref name="recent"/> new ones.</summary>
    private static async Task AppendOldAndRecentAsync(AuditChainHarness h, int old, int recent = 2)
    {
        await h.AppendAsync(old);
        h.Clock.Advance(OldAge);
        await h.AppendAsync(recent);
    }

    [Fact]
    public async Task Retention_is_off_by_default_and_the_run_changes_nothing()
    {
        using var h = new AuditChainHarness();
        await AppendOldAndRecentAsync(h, old: 3);

        Assert.False(new GatewaySettings().Audit.Retention.Enabled);
        var result = await Retention(h, new AuditRetentionSettings()).RunAsync();

        Assert.Equal("disabled", result.Outcome);
        Assert.Equal(5, await h.Db.AuditEvents.CountAsync());
        Assert.Empty(await h.Db.AuditCheckpoints.ToListAsync());
        Assert.False(Directory.Exists(h.Chain.ArchiveDirectory!));
    }

    [Fact]
    public async Task Prune_archives_the_old_prefix_records_a_checkpoint_and_the_chain_still_verifies()
    {
        using var h = new AuditChainHarness();
        await AppendOldAndRecentAsync(h, old: 3);

        var result = await Retention(h).RunAsync();

        Assert.Equal("pruned", result.Outcome);
        Assert.Equal(3, result.EventsArchived);
        Assert.Equal(1, result.FirstArchivedEventId);
        Assert.Equal(3, result.LastArchivedEventId);
        var remaining = await h.Db.AuditEvents.OrderBy(e => e.Id).ToListAsync();
        Assert.Equal([4L, 5L, 6L], remaining.Select(e => e.Id).ToArray());
        Assert.Equal("audit.retention_pruned", (await h.Db.AuditEvents.OrderByDescending(e => e.Id).FirstAsync()).EventType);

        var checkpoint = await h.Db.AuditCheckpoints.SingleAsync(c => c.Kind == "retention");
        Assert.Equal(3, checkpoint.LastEventId);
        Assert.Equal(3, checkpoint.ArchivedEventCount);
        Assert.Equal(1, checkpoint.FirstArchivedEventId);
        Assert.True(File.Exists(Path.Combine(h.Chain.ArchiveDirectory!, checkpoint.ArchiveFileName!)));

        var verification = await h.Audit().VerifyChainAsync();
        Assert.True(verification.Valid, verification.Summary);
        Assert.Equal(1, verification.ArchivesVerified);
    }

    [Fact]
    public async Task Unresolved_approval_pins_the_prefix_so_events_from_it_onward_are_not_pruned()
    {
        using var h = new AuditChainHarness();
        await h.AppendAsync(1);
        h.Db.Connections.Add(new ConnectionEntity
        {
            Id = "conn-a",
            Name = "fixture connection",
            Provider = "mock",
            TenantId = "tenant-a",
            ClientId = "client-a",
            AuthenticationMode = AuthenticationMode.MockDelegated,
        });
        h.Db.Policies.Add(new PolicyEntity { Id = "policy-a", Name = "fixture policy", DocumentJson = "{}" });
        await h.Db.SaveChangesAsync();
        h.Db.Agents.Add(new AgentEntity
        {
            Id = "agent-a",
            Name = "fixture agent",
            ConnectionId = "conn-a",
            PolicyId = "policy-a",
            KeyHash = "hash",
            KeyPrefix = "m365agt_",
            CreatedAt = h.Clock.GetUtcNow(),
            UpdatedAt = h.Clock.GetUtcNow(),
        });
        h.Db.Approvals.Add(new ApprovalEntity
        {
            Id = "appr-pinned",
            AgentId = "agent-a",
            PolicyId = "policy-a",
            ConnectionId = "conn-a",
            TenantId = "tenant-a",
            UserObjectId = "user-a",
            ClientAppId = "client-a",
            AuthenticationMode = AuthenticationMode.Delegated,
            ToolName = "m365_send_email",
            ToolVersion = "1",
            ArgumentsHash = "hash",
            ProtectedArguments = "{}",
            Status = ApprovalStatus.Indeterminate,
            CreatedAt = h.Clock.GetUtcNow(),
            ExpiresAt = h.Clock.GetUtcNow().AddHours(1),
        });
        await h.Db.SaveChangesAsync();
        await h.Audit().AppendAsync(new AuditDraft { EventType = "approval.requested", ActorType = "System", ApprovalId = "appr-pinned" });
        await h.AppendAsync(1);
        h.Clock.Advance(OldAge);
        await h.AppendAsync(2);

        var result = await Retention(h).RunAsync();

        Assert.Equal("pruned", result.Outcome);
        Assert.Equal(1, result.EventsArchived);
        Assert.Equal(1, result.LastArchivedEventId);
        Assert.True(await h.Db.AuditEvents.AnyAsync(e => e.ApprovalId == "appr-pinned"));
    }

    [Fact]
    public async Task Tampered_chain_fails_closed_and_no_event_is_pruned()
    {
        using var h = new AuditChainHarness();
        await AppendOldAndRecentAsync(h, old: 3);
        await h.Db.Database.ExecuteSqlRawAsync("UPDATE AuditEvents SET Outcome = 'denied' WHERE Id = 2");

        var result = await Retention(h).RunAsync();

        Assert.Equal("failed", result.Outcome);
        Assert.Equal("chain_verification_failed", result.ReasonCode);
        Assert.Equal(3, await h.Db.AuditEvents.CountAsync(e => e.Id <= 3));
        Assert.Empty(await h.Db.AuditCheckpoints.Where(c => c.Kind == "retention").ToListAsync());
        Assert.False(Directory.Exists(h.Chain.ArchiveDirectory!) && Directory.EnumerateFiles(h.Chain.ArchiveDirectory!).Any());
    }

    [Fact]
    public async Task Archive_write_failure_fails_closed_and_no_event_is_pruned()
    {
        using var h = new AuditChainHarness();
        await AppendOldAndRecentAsync(h, old: 3);
        // A regular file where the archive directory should be makes the write impossible.
        var blocker = Path.Combine(h.Root, "not-a-directory");
        await File.WriteAllTextAsync(blocker, "blocker");
        var options = new AuditChainOptions { SigningKey = null, SigningKeyId = "test-key", ArchiveDirectory = blocker };

        var result = await new AuditRetentionService(h.Db, h.Clock, h.Audit(options), options,
            new AuditRetentionSettings { Enabled = true, RetainDays = 365 }).RunAsync();

        Assert.Equal("failed", result.Outcome);
        Assert.Equal("archive_write_failed", result.ReasonCode);
        Assert.Equal(3, await h.Db.AuditEvents.CountAsync(e => e.Id <= 3));
    }

    [Fact]
    public async Task Tampering_with_an_archive_is_detected_by_full_verification()
    {
        using var h = new AuditChainHarness();
        await AppendOldAndRecentAsync(h, old: 3);
        await Retention(h).RunAsync();
        var checkpoint = await h.Db.AuditCheckpoints.SingleAsync(c => c.Kind == "retention");
        var path = Path.Combine(h.Chain.ArchiveDirectory!, checkpoint.ArchiveFileName!);
        await File.AppendAllTextAsync(path, "{\"type\":\"event\"}\n");

        var verification = await h.Audit().VerifyChainAsync();

        Assert.False(verification.Valid);
        Assert.Contains("archive", verification.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Appending_after_a_prune_links_to_the_retained_tip()
    {
        using var h = new AuditChainHarness();
        await AppendOldAndRecentAsync(h, old: 3);
        await Retention(h).RunAsync();
        var tipBefore = (await h.Db.AuditEvents.OrderByDescending(e => e.Id).FirstAsync()).EventHash;

        var appended = await h.Audit().AppendAsync(BaseDraft());

        Assert.Equal(tipBefore, appended.PreviousHash);
        var verification = await h.Audit().VerifyChainAsync();
        Assert.True(verification.Valid, verification.Summary);
    }

    [Fact]
    public async Task The_newest_event_is_never_pruned()
    {
        using var h = new AuditChainHarness();
        await h.AppendAsync(3);
        h.Clock.Advance(OldAge);

        var result = await Retention(h, new AuditRetentionSettings { Enabled = true, RetainDays = 365 }).RunAsync();

        Assert.Equal("pruned", result.Outcome);
        Assert.Equal(2, result.EventsArchived);
        Assert.True(await h.Db.AuditEvents.AnyAsync(e => e.Id == 3));
    }

    [Fact]
    public async Task Verification_with_a_retention_checkpoint_but_no_archive_directory_fails()
    {
        using var h = new AuditChainHarness();
        await AppendOldAndRecentAsync(h, old: 2);
        await Retention(h).RunAsync();

        var noArchive = new AuditChainOptions { SigningKey = null, SigningKeyId = "test-key", ArchiveDirectory = null };
        var verification = await h.Audit(noArchive).VerifyChainAsync();

        Assert.False(verification.Valid);
        Assert.Contains("archive", verification.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Retention_and_checkpoint_settings_have_safe_defaults()
    {
        var audit = new GatewaySettings().Audit;

        Assert.False(audit.Retention.Enabled);
        Assert.True(audit.Checkpoints.Enabled);
        Assert.Null(audit.Checkpoints.SigningKeyFile);
        Assert.Equal(365, audit.Retention.RetainDays);
    }

    [Fact]
    public void A_missing_signing_key_file_stops_option_creation_without_naming_any_key()
    {
        var settings = new AuditSettings();
        settings.Checkpoints.SigningKeyFile = Path.Combine(Path.GetTempPath(), "m365-missing-" + Guid.NewGuid().ToString("N") + ".key");

        var error = Assert.Throws<InvalidOperationException>(() => AuditChainOptionsFactory.Create(settings, Path.GetTempPath()));

        Assert.Contains("SigningKeyFile", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_short_signing_key_stops_option_creation()
    {
        var path = Path.Combine(Path.GetTempPath(), "m365-short-" + Guid.NewGuid().ToString("N") + ".key");
        await File.WriteAllTextAsync(path, Convert.ToBase64String(new byte[16]));
        try
        {
            var settings = new AuditSettings();
            settings.Checkpoints.SigningKeyFile = path;

            var error = Assert.Throws<InvalidOperationException>(() => AuditChainOptionsFactory.Create(settings, Path.GetTempPath()));

            Assert.Contains("32 bytes", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task A_valid_signing_key_file_yields_the_key_and_id()
    {
        var path = Path.Combine(Path.GetTempPath(), "m365-valid-" + Guid.NewGuid().ToString("N") + ".key");
        var key = RandomNumberGenerator.GetBytes(32);
        await File.WriteAllTextAsync(path, Convert.ToBase64String(key) + "\n");
        try
        {
            var settings = new AuditSettings();
            settings.Checkpoints.SigningKeyFile = path;
            settings.Checkpoints.SigningKeyId = "2026-q4";

            var options = AuditChainOptionsFactory.Create(settings, Path.GetTempPath());

            Assert.Equal(key, options.SigningKey);
            Assert.Equal("2026-q4", options.SigningKeyId);
            Assert.Null(options.ArchiveDirectory);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static AuditDraft BaseDraft() => new()
    {
        EventType = "fixture.after_prune",
        ActorType = "System",
        ActorId = "fixture",
    };
}
