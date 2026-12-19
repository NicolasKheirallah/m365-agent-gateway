using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Dev;
using M365Gateway.Tests.TestSupport;
using ModelContextProtocol.Client;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>AGW-AGT-002: Agent.LastUsedAt is recorded on successful authentication, throttled, and never fails a request.</summary>
[Trait("Category", "Security")]
public sealed class AgentCredentialTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private sealed record CreatedAgent(string Id, string ApiKey, JsonElement Agent);

    private static async Task<CreatedAgent> CreateAgentAsync(TestGatewayFactory factory)
    {
        var payload = new Dictionary<string, object?>
        {
            ["name"] = "Credential lifecycle agent",
            ["description"] = "Synthetic agent for credential lifecycle tests.",
            ["owner"] = "tests",
            ["clientType"] = "mcp-client",
            ["connectionId"] = DevDataSeeder.MockConnectionId,
            ["policyId"] = "pol_read_only",
            ["allowedTools"] = new[] { "m365_user_profile", "m365_search_files" },
            ["allowedTenants"] = Array.Empty<string>(),
            ["entraClientId"] = null,
        };

        using var admin = factory.CreateAdminClient();
        using var response = await admin.PostAsJsonAsync("/api/admin/agents", payload);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, text);
        using var doc = JsonDocument.Parse(text);
        var agent = doc.RootElement.GetProperty("agent").Clone();
        return new CreatedAgent(agent.GetProperty("id").GetString()!, doc.RootElement.GetProperty("apiKey").GetString()!, agent);
    }

    private static async Task<JsonElement> GetAgentAsync(TestGatewayFactory factory, string agentId)
    {
        using var admin = factory.CreateAdminClient();
        using var response = await admin.GetAsync($"/api/admin/agents/{agentId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.Clone();
    }

    /// <summary>Any authenticated request reaches the agent authentication handler, so the body does not matter.</summary>
    private static async Task<HttpResponseMessage> AuthenticatedRequestAsync(TestGatewayFactory factory, string apiKey)
    {
        var http = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        return await http.SendAsync(request);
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

    [Fact]
    public async Task Last_used_at_is_written_on_authentication_and_throttled_to_once_per_five_minutes()
    {
        using var factory = new TestGatewayFactory();
        var created = await CreateAgentAsync(factory);
        Assert.Null(created.Agent.GetProperty("lastUsedAt").GetString());
        var start = factory.Clock.GetUtcNow();

        using (await AuthenticatedRequestAsync(factory, created.ApiKey))
        {
        }
        Assert.Equal(start, DateTimeOffset.Parse((await GetAgentAsync(factory, created.Id)).GetProperty("lastUsedAt").GetString()!));

        factory.Clock.Advance(TimeSpan.FromMinutes(4));
        using (await AuthenticatedRequestAsync(factory, created.ApiKey))
        {
        }
        Assert.Equal(start, DateTimeOffset.Parse((await GetAgentAsync(factory, created.Id)).GetProperty("lastUsedAt").GetString()!));

        factory.Clock.Advance(TimeSpan.FromMinutes(1));
        using (await AuthenticatedRequestAsync(factory, created.ApiKey))
        {
        }
        Assert.Equal(factory.Clock.GetUtcNow(), DateTimeOffset.Parse((await GetAgentAsync(factory, created.Id)).GetProperty("lastUsedAt").GetString()!));
    }

    [Fact]
    public async Task Failed_last_used_write_is_logged_and_never_fails_the_request()
    {
        var logs = new CapturingLoggerProvider();
        using var factory = new TestGatewayFactory(services => services.AddSingleton<ILoggerProvider>(logs));
        var created = await CreateAgentAsync(factory);

        // Make every LastUsedAt write fail inside SQLite. Only the touch is affected; authentication is not.
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            await db.Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER fail_agent_last_used BEFORE UPDATE OF LastUsedAt ON Agents BEGIN SELECT RAISE(ABORT, 'simulated write failure'); END;");
        }

        await using var client = await ConnectAsync(factory, created.ApiKey);
        var tools = await client.ListToolsAsync();
        Assert.Equal(2, tools.Count);

        Assert.Contains(logs.Entries, entry => entry.Level == LogLevel.Warning && entry.Message.Contains("LastUsedAt", StringComparison.Ordinal));
        Assert.Null((await GetAgentAsync(factory, created.Id)).GetProperty("lastUsedAt").GetString());
    }
}
