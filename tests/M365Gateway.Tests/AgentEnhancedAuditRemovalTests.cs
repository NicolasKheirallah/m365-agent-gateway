using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using M365Gateway.Infrastructure.Dev;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// AGW-AGT-003: the unused enhanced-audit switch was removed from the admin API. Admin request bodies
/// ignore unknown JSON properties, so a client that still sends <c>enhancedAudit</c> is accepted, the
/// property is discarded, and the response never contains it.
/// </summary>
public sealed class AgentEnhancedAuditRemovalTests
{
    [Fact]
    public async Task Create_and_update_accept_a_legacy_enhancedAudit_property_and_do_not_return_it()
    {
        using var factory = new TestGatewayFactory();
        using var admin = factory.CreateAdminClient();

        using var created = await admin.PostAsJsonAsync("/api/admin/agents", new
        {
            name = "Legacy client agent",
            description = "Synthetic agent created by a client that still sends the removed flag.",
            owner = "tests",
            clientType = "mcp-client",
            connectionId = DevDataSeeder.MockConnectionId,
            policyId = "pol_read_only",
            allowedTools = new[] { "m365_user_profile" },
            allowedTenants = Array.Empty<string>(),
            entraClientId = (string?)null,
            enhancedAudit = true,
        });
        var createdText = await created.Content.ReadAsStringAsync();
        Assert.True(created.StatusCode == HttpStatusCode.Created, createdText);
        using var createdDoc = JsonDocument.Parse(createdText);
        var agent = createdDoc.RootElement.GetProperty("agent");
        Assert.False(agent.TryGetProperty("enhancedAudit", out _));
        var agentId = agent.GetProperty("id").GetString()!;

        using var updated = await admin.PutAsJsonAsync($"/api/admin/agents/{agentId}", new
        {
            name = "Legacy client agent",
            description = "Synthetic agent created by a client that still sends the removed flag.",
            owner = "tests",
            clientType = "mcp-client",
            policyId = "pol_read_only",
            allowedTools = new[] { "m365_user_profile" },
            allowedTenants = Array.Empty<string>(),
            entraClientId = (string?)null,
            enhancedAudit = false,
        });
        var updatedText = await updated.Content.ReadAsStringAsync();
        Assert.True(updated.StatusCode == HttpStatusCode.OK, updatedText);
        using var updatedDoc = JsonDocument.Parse(updatedText);
        Assert.False(updatedDoc.RootElement.TryGetProperty("enhancedAudit", out _));

        using var detail = await admin.GetAsync($"/api/admin/agents/{agentId}");
        var detailText = await detail.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        using var detailDoc = JsonDocument.Parse(detailText);
        Assert.False(detailDoc.RootElement.TryGetProperty("enhancedAudit", out _));
    }
}
