using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using M365Gateway.Infrastructure.Audit;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// Identity minimisation and retention for audit events (AGW-SEC-011). Both are off by default. Pseudonymization stores a
/// keyed pseudonym instead of the directory identifier. Clearing keeps a SHA-256 digest of the stored value, so the hash
/// chain and archive verification still pass after the identifier is removed, and any change to a retained or cleared
/// identifier is detected.
/// </summary>
[Trait("Category", "Security")]
public sealed class AuditIdentityMinimisationTests
{
    private const string Raw = "6f1d2c3e-1111-4222-8333-444455556666";
    private static readonly byte[] Key = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
    private static readonly TimeSpan Old = TimeSpan.FromDays(40);

    private static AuditChainOptions Options(AuditChainHarness h, AuditIdentityOptions? identity = null) => new()
    {
        ArchiveDirectory = h.Chain.ArchiveDirectory,
        Identity = identity ?? new AuditIdentityOptions(),
    };

    private static AuditDraft Event(string? userObjectId = Raw) => new()
    {
        EventType = "identity.fixture",
        ActorType = "User",
        ActorId = "fixture",
        UserObjectId = userObjectId,
        Outcome = "completed",
    };

    private static string Sha256Digest(string value) =>
        "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    [Fact]
    public async Task Default_settings_store_the_raw_identifier_and_no_digest()
    {
        using var h = new AuditChainHarness();

        await h.Audit(Options(h)).AppendAsync(Event());

        var row = await h.Db.AuditEvents.SingleAsync();
        Assert.Equal(Raw, row.UserObjectId);
        Assert.Null(row.UserObjectDigest);
        Assert.False(new GatewaySettings().Audit.Identity.Pseudonymize);
        Assert.Equal(0, new GatewaySettings().Audit.Identity.ClearAfterDays);
    }

    [Fact]
    public async Task Pseudonymized_events_never_store_the_raw_identifier_in_any_column()
    {
        using var h = new AuditChainHarness();
        var options = Options(h, new AuditIdentityOptions { Pseudonymize = true, PseudonymKey = Key });

        await h.Audit(options).AppendAsync(Event());

        var row = await h.Db.AuditEvents.AsNoTracking().SingleAsync();
        Assert.Equal(AuditService.Pseudonym(Key, Raw), row.UserObjectId);
        Assert.StartsWith("hmac-sha256:", row.UserObjectId, StringComparison.Ordinal);
        Assert.DoesNotContain(Raw, JsonSerializer.Serialize(row), StringComparison.Ordinal);
    }

    [Fact]
    public void Pseudonyms_are_stable_for_one_key_and_differ_between_keys()
    {
        var otherKey = Enumerable.Range(100, 32).Select(i => (byte)i).ToArray();

        Assert.Equal(AuditService.Pseudonym(Key, Raw), AuditService.Pseudonym(Key, Raw));
        Assert.NotEqual(AuditService.Pseudonym(Key, Raw), AuditService.Pseudonym(otherKey, Raw));
        Assert.NotEqual(AuditService.Pseudonym(Key, Raw), AuditService.Pseudonym(Key, "other-user"));
    }

    [Fact]
    public async Task A_pseudonymized_chain_verifies()
    {
        using var h = new AuditChainHarness();
        var audit = h.Audit(Options(h, new AuditIdentityOptions { Pseudonymize = true, PseudonymKey = Key }));
        await audit.AppendAsync(Event());
        await audit.AppendAsync(Event("another-user"));

        var verification = await audit.VerifyChainAsync();

        Assert.True(verification.Valid, verification.Summary);
        Assert.Equal(2, verification.EventsVerified);
    }

    [Fact]
    public async Task Each_digest_event_records_the_sha256_of_its_stored_identifier()
    {
        using var h = new AuditChainHarness();
        var options = Options(h, new AuditIdentityOptions { ClearAfterDays = 30 });

        await h.Audit(options).AppendAsync(Event());

        var row = await h.Db.AuditEvents.AsNoTracking().SingleAsync();
        Assert.Equal(Raw, row.UserObjectId);
        Assert.Equal(Sha256Digest(Raw), row.UserObjectDigest);
    }

    [Fact]
    public async Task A_digest_event_verifies_before_and_after_its_identifier_is_cleared()
    {
        using var h = new AuditChainHarness();
        var options = Options(h, new AuditIdentityOptions { ClearAfterDays = 30 });
        var audit = h.Audit(options);
        await audit.AppendAsync(Event());
        Assert.True((await audit.VerifyChainAsync()).Valid);

        h.Clock.Advance(Old);
        var cleared = await new AuditIdentityRetention(h.Db, h.Clock, audit, options).RunAsync();

        Assert.Equal(1, cleared);
        // The first event is the identifier-bearing one; the second is the audit.identity_cleared record.
        var row = await h.Db.AuditEvents.AsNoTracking().OrderBy(e => e.Id).FirstAsync();
        Assert.Null(row.UserObjectId);
        Assert.Equal(Sha256Digest(Raw), row.UserObjectDigest);
        var verification = await audit.VerifyChainAsync();
        Assert.True(verification.Valid, verification.Summary);
    }

    [Fact]
    public async Task Clearing_is_off_by_default_and_changes_nothing()
    {
        using var h = new AuditChainHarness();
        var options = Options(h, new AuditIdentityOptions { ClearAfterDays = 0 });
        var audit = h.Audit(options);
        await audit.AppendAsync(Event());
        h.Clock.Advance(Old);

        var cleared = await new AuditIdentityRetention(h.Db, h.Clock, audit, options).RunAsync();

        Assert.Equal(0, cleared);
        Assert.Equal(Raw, (await h.Db.AuditEvents.AsNoTracking().SingleAsync()).UserObjectId);
    }

    [Fact]
    public async Task Clearing_leaves_recent_events_and_events_without_a_digest_alone()
    {
        using var h = new AuditChainHarness();
        // Written before clearing was enabled, so no digest: never cleared, even when old.
        var legacy = h.Audit(Options(h));
        await legacy.AppendAsync(Event("legacy-user"));
        h.Clock.Advance(Old);
        var options = Options(h, new AuditIdentityOptions { ClearAfterDays = 30 });
        var audit = h.Audit(options);
        await audit.AppendAsync(Event("recent-user"));

        var cleared = await new AuditIdentityRetention(h.Db, h.Clock, audit, options).RunAsync();

        Assert.Equal(0, cleared);
        var rows = await h.Db.AuditEvents.AsNoTracking().OrderBy(e => e.Id).ToListAsync();
        Assert.Equal("legacy-user", rows[0].UserObjectId);
        Assert.Equal("recent-user", rows[1].UserObjectId);
        Assert.True((await audit.VerifyChainAsync()).Valid);
    }

    [Fact]
    public async Task Changing_a_retained_identifier_is_detected()
    {
        using var h = new AuditChainHarness();
        var options = Options(h, new AuditIdentityOptions { ClearAfterDays = 30 });
        var audit = h.Audit(options);
        await audit.AppendAsync(Event());
        await h.Db.Database.ExecuteSqlAsync($"UPDATE AuditEvents SET UserObjectId = {"someone-else"}");

        var verification = await audit.VerifyChainAsync();

        Assert.False(verification.Valid);
        Assert.Contains("identity", verification.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Changing_an_identifier_after_it_was_cleared_is_detected()
    {
        using var h = new AuditChainHarness();
        var options = Options(h, new AuditIdentityOptions { ClearAfterDays = 30 });
        var audit = h.Audit(options);
        await audit.AppendAsync(Event());
        h.Clock.Advance(Old);
        await new AuditIdentityRetention(h.Db, h.Clock, audit, options).RunAsync();
        await h.Db.Database.ExecuteSqlAsync($"UPDATE AuditEvents SET UserObjectId = {"someone-else"}");

        var verification = await audit.VerifyChainAsync();

        Assert.False(verification.Valid);
        Assert.Contains("identity", verification.Summary, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Cleared_identifiers_still_verify_after_their_events_are_archived_and_pruned()
    {
        using var h = new AuditChainHarness();
        var options = Options(h, new AuditIdentityOptions { ClearAfterDays = 30 });
        var audit = h.Audit(options);
        await audit.AppendAsync(Event());
        await audit.AppendAsync(Event("second-user"));
        h.Clock.Advance(Old);
        await audit.AppendAsync(Event("recent-user"));
        await new AuditIdentityRetention(h.Db, h.Clock, audit, options).RunAsync();

        var result = await new AuditRetentionService(h.Db, h.Clock, audit, options,
            new AuditRetentionSettings { Enabled = true, RetainDays = 30, ArchiveDirectory = h.Chain.ArchiveDirectory }).RunAsync();

        Assert.Equal("pruned", result.Outcome);
        var verification = await audit.VerifyChainAsync();
        Assert.True(verification.Valid, verification.Summary);
        // Five events in all: two archived (the old prefix), and three live (recent, identity cleared, retention pruned).
        Assert.Equal(5, verification.EventsVerified);
    }

    [Fact]
    public void Pseudonymization_without_a_key_file_stops_option_creation()
    {
        var settings = new AuditSettings { Identity = new AuditIdentitySettings { Pseudonymize = true } };

        var ex = Assert.Throws<InvalidOperationException>(() => AuditChainOptionsFactory.Create(settings, Path.GetTempPath()));

        Assert.Contains("PseudonymKeyFile", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_short_pseudonym_key_stops_option_creation()
    {
        var root = Path.Combine(Path.GetTempPath(), "m365-identity-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "pseudonym.key"), Convert.ToBase64String(new byte[16]));
            var settings = new AuditSettings { Identity = new AuditIdentitySettings { Pseudonymize = true, PseudonymKeyFile = "pseudonym.key" } };

            var ex = Assert.Throws<InvalidOperationException>(() => AuditChainOptionsFactory.Create(settings, root));

            Assert.Contains("32 bytes", ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            SqliteConnectionCleanup.TryDeleteDirectory(root);
        }
    }

    [Fact]
    public void A_valid_pseudonym_key_is_loaded_when_pseudonymization_is_on()
    {
        var root = Path.Combine(Path.GetTempPath(), "m365-identity-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "pseudonym.key"), Convert.ToBase64String(Key));
            var settings = new AuditSettings { Identity = new AuditIdentitySettings { Pseudonymize = true, PseudonymKeyFile = "pseudonym.key" } };

            var options = AuditChainOptionsFactory.Create(settings, root);

            Assert.True(options.Identity.Pseudonymize);
            Assert.Equal(Key, options.Identity.PseudonymKey);
        }
        finally
        {
            SqliteConnectionCleanup.TryDeleteDirectory(root);
        }
    }
}
