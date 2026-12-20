using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Dev;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>AGW-AUTH-005: every local agent key carries its own expiry, chosen at create and rotate.</summary>
[Trait("Category", "Security")]
public sealed class AgentKeyLifetimeTests
{
    private sealed record Created(string Id, string ApiKey, JsonElement Agent);

    private static async Task<Created> CreateAgentAsync(TestGatewayFactory factory, string name, int? keyLifetimeDays = null)
    {
        using var admin = factory.CreateAdminClient();
        using var response = await admin.PostAsJsonAsync("/api/admin/agents", new
        {
            name,
            description = "Synthetic agent for key lifetime tests.",
            owner = "tests",
            clientType = "mcp-client",
            connectionId = DevDataSeeder.MockConnectionId,
            policyId = "pol_read_only",
            allowedTools = new[] { "m365_user_profile" },
            allowedTenants = Array.Empty<string>(),
            entraClientId = (string?)null,
            keyLifetimeDays,
        });
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, text);
        using var doc = JsonDocument.Parse(text);
        var agent = doc.RootElement.GetProperty("agent").Clone();
        return new Created(agent.GetProperty("id").GetString()!, doc.RootElement.GetProperty("apiKey").GetString()!, agent);
    }

    private static DateTimeOffset KeyExpiresAt(JsonElement agent) =>
        DateTimeOffset.Parse(agent.GetProperty("keyExpiresAt").GetString()!, System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Authenticated agents reach the admin session route and get 403; a refused key gets the generic 401.</summary>
    private static async Task<HttpStatusCode> ProbeAsync(TestGatewayFactory factory, string apiKey)
    {
        using var client = factory.CreateAgentClient(apiKey);
        using var response = await client.GetAsync("/api/admin/session");
        return response.StatusCode;
    }

    [Fact]
    public async Task Created_key_expires_after_the_default_90_day_lifetime_and_is_refused_then_audited_as_expired()
    {
        using var factory = new TestGatewayFactory();
        var created = await CreateAgentAsync(factory, "Default lifetime agent");

        var expectedExpiry = factory.Clock.GetUtcNow().AddDays(90);
        Assert.Equal(expectedExpiry, KeyExpiresAt(created.Agent));

        Assert.Equal(HttpStatusCode.Forbidden, await ProbeAsync(factory, created.ApiKey));
        factory.Clock.Advance(TimeSpan.FromDays(89));
        Assert.Equal(HttpStatusCode.Forbidden, await ProbeAsync(factory, created.ApiKey));

        factory.Clock.Advance(TimeSpan.FromDays(2));
        using var agentHttp = factory.CreateAgentClient(created.ApiKey);
        using var expired = await agentHttp.GetAsync("/api/admin/session");
        Assert.Equal(HttpStatusCode.Unauthorized, expired.StatusCode);
        using var body = JsonDocument.Parse(await expired.Content.ReadAsStringAsync());
        Assert.Equal("unauthorized", body.RootElement.GetProperty("error").GetString());
        Assert.Equal("Authentication is required.", body.RootElement.GetProperty("message").GetString());

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        Assert.True(await db.AuditEvents.AnyAsync(e => e.EventType == "auth.failure" && e.ReasonCode == "agent_key_expired"));
    }

    [Fact]
    public async Task Create_and_rotate_accept_a_key_lifetime_and_rotation_starts_a_new_clock()
    {
        using var factory = new TestGatewayFactory();
        var created = await CreateAgentAsync(factory, "Seven day agent", keyLifetimeDays: 7);
        Assert.Equal(factory.Clock.GetUtcNow().AddDays(7), KeyExpiresAt(created.Agent));

        factory.Clock.Advance(TimeSpan.FromDays(6));
        Assert.Equal(HttpStatusCode.Forbidden, await ProbeAsync(factory, created.ApiKey));
        factory.Clock.Advance(TimeSpan.FromDays(2));
        Assert.Equal(HttpStatusCode.Unauthorized, await ProbeAsync(factory, created.ApiKey));

        using var admin = factory.CreateAdminClient();
        using var rotated = await admin.PostAsJsonAsync($"/api/admin/agents/{created.Id}/rotate-key", new { keyLifetimeDays = 30 });
        var rotatedText = await rotated.Content.ReadAsStringAsync();
        Assert.True(rotated.StatusCode == HttpStatusCode.OK, rotatedText);
        using var rotatedDoc = JsonDocument.Parse(rotatedText);
        var agent = rotatedDoc.RootElement.GetProperty("agent");
        Assert.Equal(factory.Clock.GetUtcNow().AddDays(30), KeyExpiresAt(agent));
        var freshKey = rotatedDoc.RootElement.GetProperty("apiKey").GetString()!;

        factory.Clock.Advance(TimeSpan.FromDays(29));
        Assert.Equal(HttpStatusCode.Forbidden, await ProbeAsync(factory, freshKey));
        factory.Clock.Advance(TimeSpan.FromDays(2));
        Assert.Equal(HttpStatusCode.Unauthorized, await ProbeAsync(factory, freshKey));
    }

    [Fact]
    public async Task Rotate_without_a_body_uses_the_default_lifetime()
    {
        using var factory = new TestGatewayFactory();
        var created = await CreateAgentAsync(factory, "Default rotation agent", keyLifetimeDays: 10);

        using var admin = factory.CreateAdminClient();
        using var rotated = await admin.PostAsync($"/api/admin/agents/{created.Id}/rotate-key", null);
        var text = await rotated.Content.ReadAsStringAsync();
        Assert.True(rotated.StatusCode == HttpStatusCode.OK, text);
        using var doc = JsonDocument.Parse(text);
        Assert.Equal(factory.Clock.GetUtcNow().AddDays(90), KeyExpiresAt(doc.RootElement.GetProperty("agent")));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(3651)]
    public async Task Key_lifetime_outside_1_to_3650_days_is_refused_on_create_and_rotate(int days)
    {
        using var factory = new TestGatewayFactory();
        using var admin = factory.CreateAdminClient();

        using var created = await admin.PostAsJsonAsync("/api/admin/agents", new
        {
            name = "Out of range agent",
            description = "Synthetic agent for key lifetime validation.",
            owner = "tests",
            clientType = "mcp-client",
            connectionId = DevDataSeeder.MockConnectionId,
            policyId = "pol_read_only",
            allowedTools = new[] { "m365_user_profile" },
            allowedTenants = Array.Empty<string>(),
            keyLifetimeDays = days,
        });
        var createdText = await created.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadRequest, created.StatusCode);
        Assert.Contains("keyLifetimeDays", createdText, StringComparison.Ordinal);

        using var rotated = await admin.PostAsJsonAsync($"/api/admin/agents/{DevDataSeeder.StandardAgentId}/rotate-key", new { keyLifetimeDays = days });
        Assert.Equal(HttpStatusCode.BadRequest, rotated.StatusCode);
    }

    [Fact]
    public async Task Configured_max_age_caps_the_default_and_refuses_longer_explicit_lifetimes()
    {
        using var factory = new TestGatewayFactory(extraConfig: new Dictionary<string, string?>
        {
            ["Gateway:AgentKeys:MaxAgeDays"] = "30",
        });
        using var admin = factory.CreateAdminClient();

        // The default of 90 days cannot exceed the configured limit, so it is capped to 30.
        var capped = await CreateAgentAsync(factory, "Capped default agent");
        Assert.Equal(factory.Clock.GetUtcNow().AddDays(30), KeyExpiresAt(capped.Agent));

        using var tooLong = await admin.PostAsJsonAsync("/api/admin/agents", new
        {
            name = "Too long agent",
            description = "Synthetic agent for the global cap.",
            owner = "tests",
            clientType = "mcp-client",
            connectionId = DevDataSeeder.MockConnectionId,
            policyId = "pol_read_only",
            allowedTools = new[] { "m365_user_profile" },
            allowedTenants = Array.Empty<string>(),
            keyLifetimeDays = 60,
        });
        var tooLongText = await tooLong.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        Assert.Contains("MaxAgeDays", tooLongText, StringComparison.Ordinal);

        using var rotateTooLong = await admin.PostAsJsonAsync($"/api/admin/agents/{capped.Id}/rotate-key", new { keyLifetimeDays = 31 });
        Assert.Equal(HttpStatusCode.BadRequest, rotateTooLong.StatusCode);

        using var rotateAtCap = await admin.PostAsJsonAsync($"/api/admin/agents/{capped.Id}/rotate-key", new { keyLifetimeDays = 30 });
        Assert.Equal(HttpStatusCode.OK, rotateAtCap.StatusCode);
    }

    [Fact]
    public async Task Security_overview_lists_keys_expiring_within_14_days_and_already_expired_keys()
    {
        using var factory = new TestGatewayFactory();
        await CreateAgentAsync(factory, "Expiring soon agent", keyLifetimeDays: 10);
        await CreateAgentAsync(factory, "Boundary agent", keyLifetimeDays: 14);
        await CreateAgentAsync(factory, "Far agent", keyLifetimeDays: 60);
        var revoked = await CreateAgentAsync(factory, "Revoked soon agent", keyLifetimeDays: 5);
        using (var admin = factory.CreateAdminClient())
        {
            using var revoke = await admin.PostAsync($"/api/admin/agents/{revoked.Id}/revoke", null);
            Assert.Equal(HttpStatusCode.OK, revoke.StatusCode);
        }

        var before = await SecurityFindingsAsync(factory);
        Assert.Contains(before, f => f.Code == "agent_key_expiring_soon" && f.Title.Contains("Expiring soon agent", StringComparison.Ordinal));
        Assert.Contains(before, f => f.Code == "agent_key_expiring_soon" && f.Title.Contains("Boundary agent", StringComparison.Ordinal));
        Assert.DoesNotContain(before, f => f.Title.Contains("Far agent", StringComparison.Ordinal));
        Assert.DoesNotContain(before, f => f.Title.Contains("Revoked soon agent", StringComparison.Ordinal));
        Assert.DoesNotContain(before, f => f.Code == "agent_key_expired");

        factory.Clock.Advance(TimeSpan.FromDays(11));
        var after = await SecurityFindingsAsync(factory);
        Assert.Contains(after, f => f.Code == "agent_key_expired" && f.Title.Contains("Expiring soon agent", StringComparison.Ordinal));
        Assert.DoesNotContain(after, f => f.Code == "agent_key_expiring_soon" && f.Title.Contains("Expiring soon agent", StringComparison.Ordinal));
        Assert.Contains(after, f => f.Code == "agent_key_expiring_soon" && f.Title.Contains("Boundary agent", StringComparison.Ordinal));
        Assert.DoesNotContain(after, f => f.Title.Contains("Far agent", StringComparison.Ordinal));
        Assert.DoesNotContain(after, f => f.Title.Contains("Revoked soon agent", StringComparison.Ordinal));
    }

    private sealed record Finding(string Code, string Title);

    private static async Task<List<Finding>> SecurityFindingsAsync(TestGatewayFactory factory)
    {
        using var admin = factory.CreateAdminClient();
        using var response = await admin.GetAsync("/api/admin/security");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("findings").EnumerateArray()
            .Select(item => new Finding(item.GetProperty("code").GetString()!, item.GetProperty("title").GetString()!))
            .ToList();
    }
}
