using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Audit;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Security;
using M365Gateway.Infrastructure.Tools;
using M365Gateway.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>Audit retention as seen by readers: the stream reports archived ranges and the verify endpoint has an incremental mode (AGW-OBS-004, AGW-OBS-002).</summary>
public sealed class AuditRetentionExportTests : IDisposable
{
    private const string StreamPath = "/api/admin/audit/export/stream";
    private const string VerifyPath = "/api/admin/audit/verify";

    private readonly TestSigningAuthority _authority = new();
    private readonly TestGatewayFactory _factory;

    public AuditRetentionExportTests()
    {
        var configSource = new TestEntraConfigurationSource(_authority);
        _factory = new TestGatewayFactory(services =>
        {
            services.RemoveAll<IEntraConfigurationSource>();
            services.AddSingleton<IEntraConfigurationSource>(configSource);
        }, new Dictionary<string, string?>
        {
            ["Gateway:Entra:AllowedTenants:0"] = ToolCatalog.MockTenantId,
        });
        _factory.Clock.Set(DateTimeOffset.UtcNow);
    }

    public void Dispose()
    {
        _factory.Dispose();
        _authority.Dispose();
    }

    [Fact]
    public async Task Stream_after_a_prune_reports_the_archived_range_as_a_gap_and_the_header_names_the_bounds()
    {
        var archivedThrough = await PruneOldEventsAsync();
        using var admin = _factory.CreateAdminClient();

        using var response = await admin.GetAsync(StreamPath + "?cursor=0");
        var lines = ParseLines(await response.Content.ReadAsStringAsync());

        Assert.Equal("header", lines[0].GetProperty("type").GetString());
        Assert.Equal(archivedThrough, lines[0].GetProperty("archivedThroughId").GetInt64());
        Assert.True(lines[0].GetProperty("retainedFromId").GetInt64() > archivedThrough);
        var gap = Assert.Single(lines, line => line.GetProperty("type").GetString() == "gap");
        Assert.Equal(1, gap.GetProperty("fromId").GetInt64());
        Assert.Equal(archivedThrough, gap.GetProperty("throughId").GetInt64());
        Assert.Equal("archived", gap.GetProperty("reason").GetString());
        var events = lines.Where(line => line.GetProperty("type").GetString() == "event").ToList();
        Assert.NotEmpty(events);
        Assert.All(events, line => Assert.True(line.GetProperty("event").GetProperty("id").GetInt64() > archivedThrough));
        Assert.Equal("trailer", lines[^1].GetProperty("type").GetString());
    }

    [Fact]
    public async Task Stream_from_a_cursor_at_or_after_the_archive_has_no_gap_line()
    {
        var archivedThrough = await PruneOldEventsAsync();
        using var admin = _factory.CreateAdminClient();

        using var response = await admin.GetAsync($"{StreamPath}?cursor={archivedThrough}");
        var lines = ParseLines(await response.Content.ReadAsStringAsync());

        Assert.DoesNotContain(lines, line => line.GetProperty("type").GetString() == "gap");
        Assert.Equal(archivedThrough, lines[0].GetProperty("archivedThroughId").GetInt64());
    }

    [Fact]
    public async Task Stream_without_any_retention_reports_no_archived_range()
    {
        using var admin = _factory.CreateAdminClient();

        using var response = await admin.GetAsync(StreamPath);
        var lines = ParseLines(await response.Content.ReadAsStringAsync());

        Assert.Equal(JsonValueKind.Null, lines[0].GetProperty("archivedThroughId").ValueKind);
        Assert.DoesNotContain(lines, line => line.GetProperty("type").GetString() == "gap");
    }

    [Fact]
    public async Task Verify_endpoint_runs_the_full_check_by_default_and_the_incremental_check_on_request()
    {
        using var admin = _factory.CreateAdminClient();

        var full = await admin.GetFromJsonAsync<JsonElement>(VerifyPath);
        var incremental = await admin.GetFromJsonAsync<JsonElement>(VerifyPath + "?mode=incremental");

        Assert.True(full.GetProperty("valid").GetBoolean());
        Assert.True(incremental.GetProperty("valid").GetBoolean());
        Assert.True(incremental.GetProperty("eventsVerified").GetInt64() <= full.GetProperty("eventsVerified").GetInt64());
    }

    [Fact]
    public async Task Verify_endpoint_rejects_an_unknown_mode()
    {
        using var admin = _factory.CreateAdminClient();

        using var response = await admin.GetAsync(VerifyPath + "?mode=everything");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>Makes three events older than the retention window, adds two recent ones, and prunes the old ones into an archive.</summary>
    private async Task<long> PruneOldEventsAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var audit = scope.ServiceProvider.GetRequiredService<AuditService>();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var seeded = await db.AuditEvents.CountAsync();
        for (var i = 0; i < 3; i++) await audit.AppendAsync(Draft());
        _factory.Clock.Advance(TimeSpan.FromDays(400));
        for (var i = 0; i < 2; i++) await audit.AppendAsync(Draft());

        var options = new AuditChainOptions { ArchiveDirectory = Path.Combine(_factory.DataDirectory, "audit-archive") };
        var result = await new AuditRetentionService(db, _factory.Clock, audit, options,
            new AuditRetentionSettings { Enabled = true, RetainDays = 365 }).RunAsync();

        Assert.Equal("pruned", result.Outcome);
        Assert.True(seeded + 3 >= result.EventsArchived);
        return result.LastArchivedEventId!.Value;
    }

    private static AuditDraft Draft() => new()
    {
        EventType = "fixture.retention_export",
        ActorType = "System",
        ActorId = "fixture",
    };

    private static List<JsonElement> ParseLines(string body) =>
        body.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => JsonDocument.Parse(line).RootElement.Clone())
            .ToList();
}
