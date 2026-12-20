using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Security;
using M365Gateway.Infrastructure.Tools;
using M365Gateway.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>Streaming NDJSON audit export (AGW-OBS-007): cursor, snapshot bound, paging, filters and access.</summary>
public sealed class AuditExportStreamTests : IDisposable
{
    private const string StreamPath = "/api/admin/audit/export/stream";
    private const string ExportPath = "/api/admin/audit/export";

    private readonly TestSigningAuthority _authority = new();
    private readonly TestEntraConfigurationSource _configSource;
    private readonly TestGatewayFactory _factory;

    public AuditExportStreamTests()
    {
        _configSource = new TestEntraConfigurationSource(_authority);
        _factory = new TestGatewayFactory(services =>
        {
            services.RemoveAll<IEntraConfigurationSource>();
            services.AddSingleton<IEntraConfigurationSource>(_configSource);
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
    public async Task Stream_is_ndjson_with_a_header_one_line_per_event_and_a_complete_trailer()
    {
        await AddEventsAsync(3, agentId: "agt_stream_shape");
        using var admin = _factory.CreateAdminClient();
        using var response = await admin.GetAsync(StreamPath);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/x-ndjson", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Contains("m365-audit-export-", response.Content.Headers.ContentDisposition?.FileName);

        var lines = ParseLines(await response.Content.ReadAsStringAsync());
        Assert.Equal("header", lines[0].GetProperty("type").GetString());
        Assert.Equal(1, lines[0].GetProperty("formatVersion").GetInt32());
        Assert.Equal("id_ascending", lines[0].GetProperty("order").GetString());
        var events = lines.Where(line => line.GetProperty("type").GetString() == "event").ToList();
        Assert.Equal(lines.Count - 2, events.Count);
        Assert.Equal(3, events.Count(line => line.GetProperty("event").GetProperty("agentId").GetString() == "agt_stream_shape"));

        var trailer = lines[^1];
        Assert.Equal("trailer", trailer.GetProperty("type").GetString());
        Assert.True(trailer.GetProperty("complete").GetBoolean());
        Assert.Equal(events.Count, trailer.GetProperty("exported").GetInt32());
        Assert.Equal(events.Count, (await ExportItemsAsync(admin, "")).Count);
    }

    [Fact]
    public async Task Each_event_line_is_the_same_redacted_view_as_the_json_export()
    {
        await AddEventsAsync(4, agentId: "agt_stream_redact");
        using var admin = _factory.CreateAdminClient();
        var streamed = await StreamEventsAsync(admin, "agentId=agt_stream_redact");
        var exported = await ExportItemsAsync(admin, "agentId=agt_stream_redact");

        Assert.Equal(exported.Keys.Order(), streamed.Keys.Order());
        foreach (var (id, json) in exported)
        {
            Assert.Equal(json, streamed[id]);
        }
        Assert.DoesNotContain("keyHash", string.Join('\n', streamed.Values), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("argumentsJson", string.Join('\n', streamed.Values), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Pages_of_two_return_every_event_once_in_id_order_and_match_the_default_page_size()
    {
        await AddEventsAsync(5, agentId: "agt_stream_pages");
        using var admin = _factory.CreateAdminClient();
        var small = await StreamIdsAsync(admin, "agentId=agt_stream_pages&pageSize=2");
        var large = await StreamIdsAsync(admin, "agentId=agt_stream_pages");

        Assert.Equal(5, small.Count);
        Assert.Equal(small.Order(), small);
        Assert.Equal(small.Distinct().Count(), small.Count);
        Assert.Equal(large, small);
    }

    [Fact]
    public async Task A_large_export_spans_several_batches_without_gaps_or_repeats()
    {
        await AddEventsAsync(1200, agentId: "agt_stream_bulk");
        using var admin = _factory.CreateAdminClient();
        var ids = await StreamIdsAsync(admin, "agentId=agt_stream_bulk");

        Assert.Equal(1200, ids.Count);
        Assert.Equal(ids.Order(), ids);
        Assert.Equal(ids.Distinct().Count(), ids.Count);
    }

    [Fact]
    public async Task A_cursor_resumes_after_the_last_event_delivered_with_the_same_filters()
    {
        await AddEventsAsync(6, agentId: "agt_stream_resume");
        using var admin = _factory.CreateAdminClient();
        var all = await StreamIdsAsync(admin, "agentId=agt_stream_resume&pageSize=2");
        var through = await HeaderThroughAsync(admin, "agentId=agt_stream_resume");

        var resumed = await StreamIdsAsync(admin, $"agentId=agt_stream_resume&pageSize=2&cursor={all[2]}&through={through}");

        Assert.Equal(all.Skip(3), resumed);
    }

    [Fact]
    public async Task Events_appended_after_the_snapshot_are_left_out_until_the_next_export()
    {
        await AddEventsAsync(3, agentId: "agt_stream_snapshot");
        using var admin = _factory.CreateAdminClient();
        var snapshot = await HeaderThroughAsync(admin, "");
        var before = await StreamIdsAsync(admin, $"through={snapshot}");

        await AddEventsAsync(2, agentId: "agt_stream_snapshot");
        var bounded = await StreamIdsAsync(admin, $"through={snapshot}");
        var latest = await StreamIdsAsync(admin, "");

        Assert.Equal(before, bounded);
        Assert.All(bounded, id => Assert.True(id <= snapshot));
        Assert.Equal(bounded.Count + 2, latest.Count);
        Assert.Equal(bounded, latest.Take(bounded.Count));
    }

    [Fact]
    public async Task Filters_select_the_same_events_as_the_json_export()
    {
        await AddEventsAsync(3, agentId: "agt_stream_filter_a", outcome: "denied");
        await AddEventsAsync(2, agentId: "agt_stream_filter_b", outcome: "recorded");
        using var admin = _factory.CreateAdminClient();
        const string query = "agentId=agt_stream_filter_a&outcome=denied";

        var streamed = await StreamIdsAsync(admin, query);
        var exported = (await ExportItemsAsync(admin, query)).Keys.Order().ToList();

        Assert.Equal(3, streamed.Count);
        Assert.Equal(exported, streamed.Order());
        Assert.Empty(await StreamIdsAsync(admin, "outcome=not-a-real-outcome"));
    }

    [Fact]
    public async Task The_stream_has_the_same_role_checks_as_the_json_export()
    {
        using (var anonymous = _factory.CreateClient())
        using (var response = await anonymous.GetAsync(StreamPath))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
        using (var agent = _factory.CreateAgentClient())
        using (var response = await agent.GetAsync(StreamPath))
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        using (var approver = ClientWithToken(Token(GatewayRoles.Approver)))
        using (var response = await approver.GetAsync(StreamPath))
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        using (var gatewayOperator = ClientWithToken(Token(GatewayRoles.Operator)))
        using (var response = await gatewayOperator.GetAsync(StreamPath))
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        using (var auditor = ClientWithToken(Token(GatewayRoles.Auditor)))
        using (var response = await auditor.GetAsync(StreamPath))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("application/x-ndjson", response.Content.Headers.ContentType?.MediaType);
        }
    }

    [Theory]
    [InlineData("cursor=abc", "invalid_cursor")]
    [InlineData("cursor=-1", "invalid_cursor")]
    [InlineData("cursor=5&through=2", "invalid_cursor")]
    [InlineData("pageSize=0", "invalid_page_size")]
    [InlineData("pageSize=1001", "invalid_page_size")]
    public async Task Invalid_cursor_or_page_size_is_refused_before_any_line_is_written(string query, string code)
    {
        using var admin = _factory.CreateAdminClient();
        using var response = await admin.GetAsync($"{StreamPath}?{query}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.NotEqual("application/x-ndjson", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains(code, await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_json_export_is_unchanged_and_still_capped_at_its_own_format()
    {
        using var admin = _factory.CreateAdminClient();
        using var response = await admin.GetAsync(ExportPath);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(1, document.RootElement.GetProperty("formatVersion").GetInt32());
        Assert.Equal(5000, document.RootElement.GetProperty("maxRows").GetInt32());
    }

    private async Task AddEventsAsync(int count, string? agentId = null, string outcome = "recorded")
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var start = _factory.Clock.GetUtcNow().AddSeconds(1);
        var suffix = Guid.NewGuid().ToString("N");
        db.AuditEvents.AddRange(Enumerable.Range(0, count).Select(index => new AuditEventEntity
        {
            Timestamp = start.AddMilliseconds(index),
            CorrelationId = $"stream-fixture-{suffix}-{index}",
            EventType = "fixture.stream",
            ActorType = "system",
            ActorId = "fixture",
            AgentId = agentId,
            Outcome = outcome,
            MetadataJson = "{}",
            PreviousHash = $"prev-stream-{suffix}-{index}",
            EventHash = $"hash-stream-{suffix}-{index}",
        }));
        await db.SaveChangesAsync();
    }

    private static List<JsonElement> ParseLines(string body) =>
        body.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => JsonDocument.Parse(line).RootElement.Clone())
            .ToList();

    private static async Task<string> StreamBodyAsync(HttpClient admin, string query)
    {
        using var response = await admin.GetAsync(string.IsNullOrEmpty(query) ? StreamPath : $"{StreamPath}?{query}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    private static async Task<List<long>> StreamIdsAsync(HttpClient admin, string query)
    {
        var lines = ParseLines(await StreamBodyAsync(admin, query));
        return lines.Where(line => line.GetProperty("type").GetString() == "event")
            .Select(line => line.GetProperty("event").GetProperty("id").GetInt64())
            .ToList();
    }

    private static async Task<Dictionary<long, string>> StreamEventsAsync(HttpClient admin, string query)
    {
        var lines = ParseLines(await StreamBodyAsync(admin, query));
        return lines.Where(line => line.GetProperty("type").GetString() == "event")
            .ToDictionary(line => line.GetProperty("event").GetProperty("id").GetInt64(),
                line => line.GetProperty("event").GetRawText());
    }

    private static async Task<long> HeaderThroughAsync(HttpClient admin, string query)
    {
        var header = ParseLines(await StreamBodyAsync(admin, query))[0];
        return header.GetProperty("through").GetInt64();
    }

    private static async Task<Dictionary<long, string>> ExportItemsAsync(HttpClient admin, string query)
    {
        using var response = await admin.GetAsync(string.IsNullOrEmpty(query) ? ExportPath : $"{ExportPath}?{query}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty("items").EnumerateArray()
            .ToDictionary(item => item.GetProperty("id").GetInt64(), item => item.GetRawText());
    }

    private string Token(params string[] roles) => _authority.CreateToken(
        ToolCatalog.MockTenantId, TestGatewayFactory.TestAudience, TestGatewayFactory.TestClientId, roles: roles);

    private HttpClient ClientWithToken(string token)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }
}
