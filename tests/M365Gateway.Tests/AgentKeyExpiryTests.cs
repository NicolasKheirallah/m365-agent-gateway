using System.Net;
using System.Net.Http.Json;
using M365Gateway.Tests.TestSupport;
using M365Gateway.Infrastructure.Dev;
using Xunit;

namespace M365Gateway.Tests;

[Trait("Category", "Security")]
public sealed class AgentKeyExpiryTests
{
    [Fact]
    public async Task Configured_agent_key_max_age_expires_key_and_rotated_key_or_new_agent_remains_usable()
    {
        await using var factory = new TestGatewayFactory(extraConfig: new Dictionary<string, string?>
        {
            ["Gateway:AgentKeys:MaxAgeDays"] = "30",
        });
        using var agentHttp = factory.CreateAgentClient();
        using var beforeExpiry = await agentHttp.GetAsync("/api/admin/session");
        Assert.Equal(HttpStatusCode.Forbidden, beforeExpiry.StatusCode);

        factory.Clock.Advance(TimeSpan.FromDays(31));
        using var expired = await agentHttp.GetAsync("/api/admin/session");
        Assert.Equal(HttpStatusCode.Unauthorized, expired.StatusCode);

        // Rotating sets KeyRotatedAt to the current gateway time and gives the agent a fresh lifespan.
        using var admin = factory.CreateAdminClient();
        using var rotated = await admin.PostAsync($"/api/admin/agents/{DevDataSeeder.StandardAgentId}/rotate-key", null);
        Assert.Equal(HttpStatusCode.OK, rotated.StatusCode);
        using var rotatedBody = System.Text.Json.JsonDocument.Parse(await rotated.Content.ReadAsStringAsync());
        var freshKey = rotatedBody.RootElement.GetProperty("apiKey").GetString();
        Assert.False(string.IsNullOrWhiteSpace(freshKey));
        using var freshClient = factory.CreateAgentClient(freshKey);
        using var fresh = await freshClient.GetAsync("/api/admin/session");
        Assert.Equal(HttpStatusCode.Forbidden, fresh.StatusCode);
    }
}
