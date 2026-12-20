using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Approvals;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Quotas;
using M365Gateway.Tests.TestSupport;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// Per-agent daily and monthly call budgets (AGW-AGT-005). Counters are persisted, UTC-based, and enforced atomically.
/// A refused call returns the existing rate_limited status with a safe reason and the reset time.
/// </summary>
[Trait("Category", "Security")]
public sealed class AgentCallQuotaTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private const string MockTenant = "11111111-1111-1111-1111-111111111111";

    [Fact]
    public void Quota_periods_reset_at_the_next_utc_midnight_and_the_next_utc_month()
    {
        var midEvening = new DateTimeOffset(2026, 12, 18, 21, 0, 0, TimeSpan.Zero);
        Assert.Equal(new DateTimeOffset(2026, 12, 19, 0, 0, 0, TimeSpan.Zero), AgentQuotaPeriods.NextDailyReset(midEvening));
        Assert.Equal(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero), AgentQuotaPeriods.NextMonthlyReset(midEvening));

        var lastSecond = new DateTimeOffset(2026, 12, 31, 23, 59, 59, TimeSpan.Zero);
        Assert.Equal(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero), AgentQuotaPeriods.NextDailyReset(lastSecond));
        Assert.Equal(new DateTimeOffset(2027, 1, 1, 0, 0, 0, TimeSpan.Zero), AgentQuotaPeriods.NextMonthlyReset(lastSecond));
        Assert.Equal("2026-12-31", AgentQuotaPeriods.DailyKey(lastSecond));
        Assert.Equal("2026-12", AgentQuotaPeriods.MonthlyKey(lastSecond));
    }

    [Fact]
    public async Task Quota_is_unset_by_default_and_can_be_set_and_cleared_through_the_admin_api()
    {
        using var factory = new TestGatewayFactory();
        using var admin = factory.CreateAdminClient();
        var policyId = await CreatePolicyAsync(admin, QuotaPolicy());

        using var unlimited = await admin.PostAsJsonAsync("/api/admin/agents", AgentBody(policyId, "quota-default"));
        Assert.Equal(HttpStatusCode.Created, unlimited.StatusCode);
        using var unlimitedJson = JsonDocument.Parse(await unlimited.Content.ReadAsStringAsync());
        var defaultAgent = unlimitedJson.RootElement.GetProperty("agent");
        Assert.Equal(JsonValueKind.Null, defaultAgent.GetProperty("dailyCallQuota").ValueKind);
        Assert.Equal(JsonValueKind.Null, defaultAgent.GetProperty("monthlyCallQuota").ValueKind);
        var agentId = defaultAgent.GetProperty("id").GetString()!;

        using var set = await admin.PutAsJsonAsync($"/api/admin/agents/{agentId}", UpdateBody(policyId, "quota-default", daily: 50, monthly: 1000));
        Assert.Equal(HttpStatusCode.OK, set.StatusCode);
        using var setJson = JsonDocument.Parse(await set.Content.ReadAsStringAsync());
        Assert.Equal(50, setJson.RootElement.GetProperty("dailyCallQuota").GetInt32());
        Assert.Equal(1000, setJson.RootElement.GetProperty("monthlyCallQuota").GetInt32());

        // A null field leaves the stored value unchanged; zero removes the limit.
        using var unchanged = await admin.PutAsJsonAsync($"/api/admin/agents/{agentId}", UpdateBody(policyId, "quota-default", daily: null, monthly: null));
        Assert.Equal(HttpStatusCode.OK, unchanged.StatusCode);
        using var unchangedJson = JsonDocument.Parse(await unchanged.Content.ReadAsStringAsync());
        Assert.Equal(50, unchangedJson.RootElement.GetProperty("dailyCallQuota").GetInt32());

        using var cleared = await admin.PutAsJsonAsync($"/api/admin/agents/{agentId}", UpdateBody(policyId, "quota-default", daily: 0, monthly: 0));
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        using var clearedJson = JsonDocument.Parse(await cleared.Content.ReadAsStringAsync());
        Assert.Equal(JsonValueKind.Null, clearedJson.RootElement.GetProperty("dailyCallQuota").ValueKind);
        Assert.Equal(JsonValueKind.Null, clearedJson.RootElement.GetProperty("monthlyCallQuota").ValueKind);
    }

    [Theory]
    [InlineData(-1, null)]
    [InlineData(10_000_001, null)]
    [InlineData(null, -5)]
    [InlineData(null, 10_000_001)]
    public async Task Quota_values_outside_the_allowed_range_are_refused_on_create(int? daily, int? monthly)
    {
        using var factory = new TestGatewayFactory();
        using var admin = factory.CreateAdminClient();
        var policyId = await CreatePolicyAsync(admin, QuotaPolicy());

        using var response = await admin.PostAsJsonAsync("/api/admin/agents", AgentBody(policyId, "quota-range", daily, monthly));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("validation_error", json.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Daily_quota_refuses_the_call_after_the_limit_with_rate_limited_status_reset_time_and_audit_reason()
    {
        using var factory = new TestGatewayFactory();
        factory.Clock.Set(new DateTimeOffset(2026, 12, 18, 21, 0, 0, TimeSpan.Zero));
        var (agentId, apiKey) = await CreateQuotaAgentAsync(factory, daily: 2, monthly: null);
        await using var agent = await ConnectAsync(factory, apiKey);

        Assert.Equal(ToolResultStatuses.Completed, (await CallAsync(agent, "m365_user_profile")).Envelope.Status);
        Assert.Equal(ToolResultStatuses.Completed, (await CallAsync(agent, "m365_user_profile")).Envelope.Status);
        var refused = await CallAsync(agent, "m365_user_profile");

        Assert.True(refused.Raw.IsError);
        Assert.Equal(ToolResultStatuses.RateLimited, refused.Envelope.Status);
        Assert.Equal("quota_exceeded", refused.Envelope.Error?.Code);
        Assert.Equal("daily", refused.Envelope.Error?.Details?["quota"]);
        Assert.Equal("2026-12-19T00:00:00Z", refused.Envelope.Error?.Details?["resetsAt"]);
        Assert.Equal("10800", refused.Envelope.Error?.Details?["retryAfterSeconds"]);
        Assert.DoesNotContain(agentId, refused.Text, StringComparison.Ordinal);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var audited = await db.AuditEvents.AsNoTracking()
            .Where(e => e.EventType == "tool.invocation" && e.AgentId == agentId && e.ReasonCode == "quota_exceeded")
            .ToListAsync();
        var entry = Assert.Single(audited);
        Assert.Equal("rate_limited", entry.Outcome);
        Assert.Equal("m365_user_profile", entry.ToolName);
    }

    [Fact]
    public async Task Daily_counter_restarts_at_the_next_utc_midnight()
    {
        using var factory = new TestGatewayFactory();
        factory.Clock.Set(new DateTimeOffset(2026, 12, 18, 21, 0, 0, TimeSpan.Zero));
        var (_, apiKey) = await CreateQuotaAgentAsync(factory, daily: 1, monthly: null);
        await using var agent = await ConnectAsync(factory, apiKey);

        Assert.Equal(ToolResultStatuses.Completed, (await CallAsync(agent, "m365_user_profile")).Envelope.Status);
        Assert.Equal(ToolResultStatuses.RateLimited, (await CallAsync(agent, "m365_user_profile")).Envelope.Status);

        factory.Clock.Advance(TimeSpan.FromHours(3));
        Assert.Equal(ToolResultStatuses.Completed, (await CallAsync(agent, "m365_user_profile")).Envelope.Status);
    }

    [Fact]
    public async Task Daily_and_monthly_limits_apply_together_and_a_refused_call_does_not_advance_either_counter()
    {
        using var factory = new TestGatewayFactory();
        factory.Clock.Set(new DateTimeOffset(2026, 12, 30, 21, 0, 0, TimeSpan.Zero));
        var (agentId, apiKey) = await CreateQuotaAgentAsync(factory, daily: 2, monthly: 3);
        await using var agent = await ConnectAsync(factory, apiKey);

        Assert.Equal(ToolResultStatuses.Completed, (await CallAsync(agent, "m365_user_profile")).Envelope.Status);
        Assert.Equal(ToolResultStatuses.Completed, (await CallAsync(agent, "m365_user_profile")).Envelope.Status);
        var dailyRefusal = await CallAsync(agent, "m365_user_profile");
        Assert.Equal("daily", dailyRefusal.Envelope.Error?.Details?["quota"]);
        Assert.Equal(2, await CounterAsync(factory, agentId, "day", "2026-12-30"));
        Assert.Equal(2, await CounterAsync(factory, agentId, "month", "2026-12"));

        // The next UTC day restores the daily budget, but the monthly budget has one call left.
        factory.Clock.Advance(TimeSpan.FromHours(3));
        Assert.Equal(ToolResultStatuses.Completed, (await CallAsync(agent, "m365_user_profile")).Envelope.Status);
        var monthlyRefusal = await CallAsync(agent, "m365_user_profile");
        Assert.Equal(ToolResultStatuses.RateLimited, monthlyRefusal.Envelope.Status);
        Assert.Equal("monthly", monthlyRefusal.Envelope.Error?.Details?["quota"]);
        Assert.Equal("2027-01-01T00:00:00Z", monthlyRefusal.Envelope.Error?.Details?["resetsAt"]);
        Assert.Equal(1, await CounterAsync(factory, agentId, "day", "2026-12-31"));
        Assert.Equal(3, await CounterAsync(factory, agentId, "month", "2026-12"));
    }

    [Fact]
    public async Task Concurrent_calls_cannot_exceed_the_quota()
    {
        using var factory = new TestGatewayFactory();
        factory.Clock.Set(new DateTimeOffset(2026, 12, 18, 21, 0, 0, TimeSpan.Zero));
        var (agentId, apiKey) = await CreateQuotaAgentAsync(factory, daily: 5, monthly: null);
        await using var client = await ConnectAsync(factory, apiKey);

        var calls = Enumerable.Range(0, 20)
            .Select(_ => client.CallToolAsync("m365_user_profile", new Dictionary<string, object?>()).AsTask())
            .ToArray();
        var raw = await Task.WhenAll(calls).WaitAsync(TimeSpan.FromSeconds(60));
        var envelopes = raw.Select(r => JsonSerializer.Deserialize<ToolResultEnvelope>(
            string.Join("", r.Content.OfType<TextContentBlock>().Select(c => c.Text)), JsonOptions)!).ToArray();

        Assert.Equal(5, envelopes.Count(e => e.Status == ToolResultStatuses.Completed));
        Assert.Equal(15, envelopes.Count(e => e.Status == ToolResultStatuses.RateLimited && e.Error?.Code == "quota_exceeded"));
        Assert.Equal(5, await CounterAsync(factory, agentId, "day", "2026-12-18"));
    }

    [Fact]
    public async Task Denied_and_approval_pending_calls_do_not_consume_quota_but_the_approved_execution_does()
    {
        using var factory = new TestGatewayFactory();
        factory.Clock.Set(new DateTimeOffset(2026, 12, 18, 21, 0, 0, TimeSpan.Zero));
        var (agentId, apiKey) = await CreateQuotaAgentAsync(factory, daily: 2, monthly: null);
        await using var agent = await ConnectAsync(factory, apiKey);
        var args = EmailArgs("Quota counting rules");

        // Not assigned to this agent: refused by policy before the quota is consulted.
        var denied = await CallAsync(agent, "m365_list_sites");
        Assert.Equal(ToolResultStatuses.Denied, denied.Envelope.Status);
        Assert.Equal(0, await CounterAsync(factory, agentId, "day", "2026-12-18"));

        // Approval-pending: the request is recorded but nothing reaches the provider, so no quota is used.
        var pending = await CallAsync(agent, "m365_send_email", args);
        Assert.Equal(ToolResultStatuses.ApprovalRequired, pending.Envelope.Status);
        var approvalId = Assert.IsType<string>(pending.Envelope.Approval?.ApprovalId);
        Assert.Equal(0, await CounterAsync(factory, agentId, "day", "2026-12-18"));

        using var admin = factory.CreateAdminClient();
        using var approve = await admin.PostAsJsonAsync($"/api/admin/approvals/{approvalId}/approve", new { comment = "Quota counting test." });
        Assert.Equal(HttpStatusCode.OK, approve.StatusCode);

        // The approved execution is the call that counts.
        Assert.Equal(ToolResultStatuses.Completed, (await CallAsync(agent, "m365_send_email", args)).Envelope.Status);
        Assert.Equal(1, await CounterAsync(factory, agentId, "day", "2026-12-18"));
    }

    [Fact]
    public async Task Exhausted_quota_refuses_a_write_before_any_approval_is_queued()
    {
        using var factory = new TestGatewayFactory();
        factory.Clock.Set(new DateTimeOffset(2026, 12, 18, 21, 0, 0, TimeSpan.Zero));
        var (_, apiKey) = await CreateQuotaAgentAsync(factory, daily: 1, monthly: null);
        await using var agent = await ConnectAsync(factory, apiKey);
        Assert.Equal(ToolResultStatuses.Completed, (await CallAsync(agent, "m365_user_profile")).Envelope.Status);

        var refused = await CallAsync(agent, "m365_send_email", EmailArgs("Queued after exhaustion"));

        Assert.Equal(ToolResultStatuses.RateLimited, refused.Envelope.Status);
        Assert.Equal("quota_exceeded", refused.Envelope.Error?.Code);
        Assert.Null(refused.Envelope.Approval);
        using var admin = factory.CreateAdminClient();
        using var pendingList = JsonDocument.Parse(await admin.GetStringAsync("/api/admin/approvals?status=pending"));
        Assert.Empty(pendingList.RootElement.EnumerateArray());
    }

    [Fact]
    public async Task Refused_execution_leaves_the_approval_unconsumed_so_it_runs_once_after_the_reset()
    {
        using var factory = new TestGatewayFactory();
        factory.Clock.Set(new DateTimeOffset(2026, 12, 18, 21, 0, 0, TimeSpan.Zero));
        // A four-hour approval window spans the UTC midnight reset used below.
        var (_, apiKey) = await CreateQuotaAgentAsync(factory, daily: 1, monthly: null, approvalTtlMinutes: 240);
        await using var agent = await ConnectAsync(factory, apiKey);
        var args = EmailArgs("Refused then executed once");

        var pending = await CallAsync(agent, "m365_send_email", args);
        var approvalId = Assert.IsType<string>(pending.Envelope.Approval?.ApprovalId);
        using var admin = factory.CreateAdminClient();
        using var approve = await admin.PostAsJsonAsync($"/api/admin/approvals/{approvalId}/approve", new { comment = "Reviewed before the budget was spent." });
        Assert.Equal(HttpStatusCode.OK, approve.StatusCode);
        Assert.Equal(ToolResultStatuses.Completed, (await CallAsync(agent, "m365_user_profile")).Envelope.Status);

        var refused = await CallAsync(agent, "m365_send_email", args);
        Assert.Equal(ToolResultStatuses.RateLimited, refused.Envelope.Status);
        Assert.Equal("quota_exceeded", refused.Envelope.Error?.Code);
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            Assert.Equal(ApprovalStatus.Approved, (await db.Approvals.AsNoTracking().SingleAsync(a => a.Id == approvalId)).Status);
        }

        factory.Clock.Advance(TimeSpan.FromHours(3));
        Assert.Equal(ToolResultStatuses.Completed, (await CallAsync(agent, "m365_send_email", args)).Envelope.Status);
        // The day's budget is spent again, so an identical replay cannot execute the approval a second time.
        var replay = await CallAsync(agent, "m365_send_email", args);
        Assert.Equal(ToolResultStatuses.RateLimited, replay.Envelope.Status);
        await using var finalScope = factory.Services.CreateAsyncScope();
        var finalDb = finalScope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        Assert.Equal(ApprovalStatus.Completed, (await finalDb.Approvals.AsNoTracking().SingleAsync(a => a.Id == approvalId)).Status);
    }

    [Fact]
    public async Task Counters_survive_a_gateway_restart()
    {
        using var first = new TestGatewayFactory();
        var start = new DateTimeOffset(2026, 12, 18, 21, 0, 0, TimeSpan.Zero);
        first.Clock.Set(start);
        var (_, apiKey) = await CreateQuotaAgentAsync(first, daily: 2, monthly: null);
        await using (var before = await ConnectAsync(first, apiKey))
        {
            Assert.Equal(ToolResultStatuses.Completed, (await CallAsync(before, "m365_user_profile")).Envelope.Status);
            Assert.Equal(ToolResultStatuses.Completed, (await CallAsync(before, "m365_user_profile")).Envelope.Status);
        }

        // A second host reads the same database file with fresh in-memory state. The first host is kept
        // alive until the end of the test so that its data directory is not removed underneath the database.
        var connectionString = $"Data Source={Path.Combine(first.DataDirectory, "gateway.db")};Pooling=False";
        using var second = new TestGatewayFactory(extraConfig: new Dictionary<string, string?> { ["ConnectionStrings:Gateway"] = connectionString });
        second.Clock.Set(start.AddMinutes(1));
        await using var after = await ConnectAsync(second, apiKey);
        var refused = await CallAsync(after, "m365_user_profile");

        Assert.Equal(ToolResultStatuses.RateLimited, refused.Envelope.Status);
        Assert.Equal("quota_exceeded", refused.Envelope.Error?.Code);
    }

    // ------------------------------------------------------------------ helpers

    private static object QuotaPolicy(int approvalTtlMinutes = 15) => new
    {
        schemaVersion = 1,
        description = "Call budget test policy",
        allowedTools = new[] { "m365_user_profile", "m365_send_email" },
        deniedTools = Array.Empty<string>(),
        allowedTenants = new[] { MockTenant },
        allowedAuthModes = new[] { "mockDelegated" },
        rules = new object[]
        {
            new
            {
                id = "allow-reads",
                effect = "allow",
                tools = new[] { "*" },
                operations = new[] { "read" },
                authModes = Array.Empty<string>(),
                riskLevels = new[] { "low", "medium" },
                dataSensitivities = new[] { "public", "internal", "confidential" },
                tenants = Array.Empty<string>(),
                users = Array.Empty<string>(),
                resourcePrefixes = Array.Empty<string>(),
                timeWindowsUtc = Array.Empty<object>(),
            },
            new
            {
                id = "allow-approval-bound-writes",
                effect = "allow",
                tools = new[] { "m365_send_email" },
                operations = new[] { "write" },
                authModes = Array.Empty<string>(),
                riskLevels = new[] { "low", "medium", "high" },
                dataSensitivities = new[] { "public", "internal", "confidential" },
                tenants = Array.Empty<string>(),
                users = Array.Empty<string>(),
                resourcePrefixes = Array.Empty<string>(),
                timeWindowsUtc = Array.Empty<object>(),
            },
        },
        rateLimits = new Dictionary<string, int> { ["read"] = 500, ["write"] = 500, ["search"] = 500 },
        approvalTtlMinutes,
    };

    private static async Task<string> CreatePolicyAsync(HttpClient admin, object document)
    {
        var name = "quota-" + Guid.NewGuid().ToString("N");
        using var response = await admin.PostAsJsonAsync("/api/admin/policies", new
        {
            name,
            description = "Call budget test policy",
            document,
            changeNote = "Created by call budget test",
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("policy").GetProperty("id").GetString()!;
    }

    private static object AgentBody(string policyId, string name, int? daily = null, int? monthly = null) => new
    {
        name,
        description = "Call budget test agent",
        owner = "tests",
        clientType = "test",
        connectionId = "conn_mock_contoso",
        policyId,
        allowedTools = new[] { "m365_user_profile", "m365_send_email" },
        allowedTenants = new[] { MockTenant },
        dailyCallQuota = daily,
        monthlyCallQuota = monthly,
    };

    private static object UpdateBody(string policyId, string name, int? daily, int? monthly) => new
    {
        name,
        description = "Call budget test agent",
        owner = "tests",
        clientType = "test",
        policyId,
        allowedTools = new[] { "m365_user_profile", "m365_send_email" },
        allowedTenants = new[] { MockTenant },
        dailyCallQuota = daily,
        monthlyCallQuota = monthly,
    };

    private static async Task<(string AgentId, string ApiKey)> CreateQuotaAgentAsync(
        TestGatewayFactory factory, int? daily, int? monthly, int approvalTtlMinutes = 15)
    {
        using var admin = factory.CreateAdminClient();
        var policyId = await CreatePolicyAsync(admin, QuotaPolicy(approvalTtlMinutes));
        using var response = await admin.PostAsJsonAsync("/api/admin/agents", AgentBody(policyId, "quota-" + Guid.NewGuid().ToString("N")[..8], daily, monthly));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return (json.RootElement.GetProperty("agent").GetProperty("id").GetString()!, json.RootElement.GetProperty("apiKey").GetString()!);
    }

    private static async Task<long> CounterAsync(TestGatewayFactory factory, string agentId, string period, string key)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        return await db.AgentQuotaCounters.AsNoTracking()
            .Where(c => c.AgentId == agentId && c.Period == period && c.PeriodKey == key)
            .Select(c => c.CallCount)
            .SingleOrDefaultAsync();
    }

    private static async Task<McpClient> ConnectAsync(TestGatewayFactory factory, string apiKey)
    {
        var http = factory.CreateClient();
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri("http://localhost/mcp"),
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {apiKey}" },
        }, http);
        return await McpClient.CreateAsync(transport);
    }

    private static object EmailArgs(string subject) => new
    {
        to = new[] { "alex.wilber@contoso.example" },
        subject,
        body_text = "Synthetic test message. No real email is sent.",
    };

    private sealed record CallOutcome(CallToolResult Raw, string Text, ToolResultEnvelope Envelope);

    private static async Task<CallOutcome> CallAsync(McpClient client, string tool, object? arguments = null)
    {
        IReadOnlyDictionary<string, object?>? args = arguments is null
            ? new Dictionary<string, object?>()
            : JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(arguments, JsonOptions), JsonOptions);
        var raw = await client.CallToolAsync(tool, args);
        var text = string.Join("", raw.Content.OfType<TextContentBlock>().Select(c => c.Text));
        var envelope = JsonSerializer.Deserialize<ToolResultEnvelope>(text, JsonOptions)
                       ?? throw new InvalidOperationException("MCP tool result did not deserialize as a gateway envelope.");
        return new CallOutcome(raw, text, envelope);
    }
}
