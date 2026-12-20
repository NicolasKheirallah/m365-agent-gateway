using System.Net;
using System.Net.Http.Headers;
using Xunit;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Dev;
using M365Gateway.Infrastructure.Tools;
using M365Gateway.Tests.TestSupport;
using ModelContextProtocol.Client;

namespace M365Gateway.Tests;

/// <summary>
/// AGW-AUTH-006 over HTTP. An opted-in agent authenticates with a fresh private_key_jwt assertion per request. These tests
/// cover the MCP path, replay, forgery, audience, rotation, the refused key path and audit with no token material.
/// </summary>
[Trait("Category", "Security")]
public sealed class AgentAssertionEndToEndTests
{
    private const string ReadTool = "m365_user_profile";
    private const string Kid = "kid-current";

    [Fact]
    public async Task An_opted_in_agent_lists_its_tools_with_a_fresh_assertion_for_each_request()
    {
        using var factory = NewFactory();
        using var admin = factory.CreateAdminClient();
        var key = AgentTestKey.CreateRsa(Kid, "RS256");
        var agentId = await CreateAgentAsync(admin);
        await RegisterKeysAsync(admin, agentId, [Entry(key)]);

        await using var client = await ConnectWithAssertionsAsync(factory, () => Mint(factory, key, agentId, AgentAssertionTokens.Audience));

        var first = await client.ListToolsAsync();
        var second = await client.ListToolsAsync();

        Assert.Contains(first, tool => tool.Name == ReadTool);
        Assert.Contains(second, tool => tool.Name == ReadTool);
    }

    [Fact]
    public async Task A_replayed_assertion_is_refused_with_the_same_generic_response_as_a_forged_one()
    {
        using var factory = NewFactory();
        using var admin = factory.CreateAdminClient();
        var key = AgentTestKey.CreateRsa(Kid, "RS256");
        var agentId = await CreateAgentAsync(admin);
        await RegisterKeysAsync(admin, agentId, [Entry(key)]);

        var token = Mint(factory, key, agentId, AgentAssertionTokens.Audience);
        var forged = Mint(factory, AgentTestKey.CreateRsa(Kid, "RS256"), agentId, AgentAssertionTokens.Audience);

        using var http = factory.CreateClient();
        using var accepted = await PostMcpAsync(http, token);
        using var replayed = await PostMcpAsync(http, token);
        using var wrongSignature = await PostMcpAsync(http, forged);

        Assert.NotEqual(HttpStatusCode.Unauthorized, accepted.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, replayed.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, wrongSignature.StatusCode);
        var replayBody = await replayed.Content.ReadAsStringAsync();
        var forgedBody = await wrongSignature.Content.ReadAsStringAsync();
        Assert.Equal(forgedBody, replayBody);
        Assert.Equal("unauthorized", JsonDocument.Parse(replayBody).RootElement.GetProperty("error").GetString());
    }

    [Fact]
    public async Task The_agents_old_key_stops_working_once_it_is_switched_to_assertion_auth()
    {
        using var factory = NewFactory();
        using var admin = factory.CreateAdminClient();
        var (agentId, apiKey) = await CreateAgentWithKeyAsync(admin);
        await RegisterKeysAsync(admin, agentId, [Entry(AgentTestKey.CreateRsa(Kid, "RS256"))]);

        using var http = factory.CreateClient();
        using var response = await PostMcpWithBearerAsync(http, apiKey);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task An_assertion_is_refused_for_an_agent_that_has_not_opted_in()
    {
        using var factory = NewFactory();
        using var admin = factory.CreateAdminClient();
        var key = AgentTestKey.CreateRsa(Kid, "RS256");
        var agentId = await CreateAgentAsync(admin);

        using var http = factory.CreateClient();
        using var response = await PostMcpAsync(http, Mint(factory, key, agentId, AgentAssertionTokens.Audience));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task An_assertion_for_another_audience_is_refused()
    {
        using var factory = NewFactory();
        using var admin = factory.CreateAdminClient();
        var key = AgentTestKey.CreateRsa(Kid, "RS256");
        var agentId = await CreateAgentAsync(admin);
        await RegisterKeysAsync(admin, agentId, [Entry(key)]);

        using var http = factory.CreateClient();
        using var response = await PostMcpAsync(http, Mint(factory, key, agentId, "urn:someone-else"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Rotation_replaces_the_registered_key_and_the_old_key_stops_working()
    {
        using var factory = NewFactory();
        using var admin = factory.CreateAdminClient();
        var oldKey = AgentTestKey.CreateRsa("kid-old", "RS256");
        var newKey = AgentTestKey.CreateEc("kid-new", System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        var agentId = await CreateAgentAsync(admin);
        await RegisterKeysAsync(admin, agentId, [Entry(oldKey)]);
        await RegisterKeysAsync(admin, agentId, [new { kid = newKey.Kid, alg = "ES256", publicKeyPem = newKey.PublicPem }]);

        using var http = factory.CreateClient();
        using var refused = await PostMcpAsync(http, Mint(factory, oldKey, agentId, AgentAssertionTokens.Audience));
        using var accepted = await PostMcpAsync(http, Mint(factory, newKey, agentId, AgentAssertionTokens.Audience));

        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.NotEqual(HttpStatusCode.Unauthorized, accepted.StatusCode);
    }

    [Fact]
    public async Task Rotating_an_assertion_agent_through_the_key_endpoint_is_refused()
    {
        using var factory = NewFactory();
        using var admin = factory.CreateAdminClient();
        var agentId = await CreateAgentAsync(admin);
        await RegisterKeysAsync(admin, agentId, [Entry(AgentTestKey.CreateRsa(Kid, "RS256"))]);

        using var response = await admin.PostAsync($"/api/admin/agents/{agentId}/rotate-key", JsonContent("{}"));
        var text = await response.Content.ReadAsStringAsync();

        Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("agent_uses_private_key_jwt", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_private_key_in_the_registration_is_refused()
    {
        using var factory = NewFactory();
        using var admin = factory.CreateAdminClient();
        var agentId = await CreateAgentAsync(admin);
        var key = AgentTestKey.CreateRsa(Kid, "RS256");
        var privatePem = ((RSA)key.Private).ExportPkcs8PrivateKeyPem();

        using var response = await admin.PutAsJsonAsync($"/api/admin/agents/{agentId}/assertion-keys",
            new { keys = new[] { new { kid = Kid, alg = "RS256", publicKeyPem = privatePem } } });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Refused_assertions_are_audited_without_the_token_or_its_signature()
    {
        using var factory = NewFactory();
        using var admin = factory.CreateAdminClient();
        var key = AgentTestKey.CreateRsa(Kid, "RS256");
        var agentId = await CreateAgentAsync(admin);
        await RegisterKeysAsync(admin, agentId, [Entry(key)]);

        var token = Mint(factory, AgentTestKey.CreateRsa(Kid, "RS256"), agentId, AgentAssertionTokens.Audience);
        using var http = factory.CreateClient();
        using var refused = await PostMcpAsync(http, token);
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);

        var export = await (await admin.GetAsync("/api/admin/audit/export?limit=200")).Content.ReadAsStringAsync();
        var signature = token.Split('.')[2];

        Assert.Contains("auth.failure", export, StringComparison.Ordinal);
        Assert.Contains("invalid_agent_assertion", export, StringComparison.Ordinal);
        Assert.DoesNotContain(token, export, StringComparison.Ordinal);
        Assert.DoesNotContain(signature, export, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_key_agent_still_authenticates_with_its_key()
    {
        using var factory = NewFactory();
        using var admin = factory.CreateAdminClient();
        var (_, apiKey) = await CreateAgentWithKeyAsync(admin);

        await using var client = await ConnectWithBearerAsync(factory, apiKey);
        var tools = await client.ListToolsAsync();

        Assert.Contains(tools, tool => tool.Name == ReadTool);
    }

    [Fact]
    public async Task A_verified_assertion_refused_by_the_source_check_is_still_spent()
    {
        // The allow-list excludes the test client, so the source check refuses a fully verified assertion. Its jti must
        // still be recorded, so the same assertion cannot be used again from an allowed source within its lifetime.
        using var factory = new TestGatewayFactory(extraConfig: new Dictionary<string, string?>
        {
            ["Gateway:AgentAssertions:Audience"] = AgentAssertionTokens.Audience,
            ["Gateway:AgentKeys:AllowedSourceCidrs:0"] = "203.0.113.0/24",
        });
        using var admin = factory.CreateAdminClient();
        var key = AgentTestKey.CreateRsa(Kid, "RS256");
        var agentId = await CreateAgentAsync(admin);
        await RegisterKeysAsync(admin, agentId, [Entry(key)]);

        using var http = factory.CreateClient();
        using var refused = await PostMcpAsync(http, Mint(factory, key, agentId, AgentAssertionTokens.Audience));

        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        Assert.Equal(1, await db.AgentAssertionReplays.CountAsync());
        var export = await (await admin.GetAsync("/api/admin/audit/export?limit=200")).Content.ReadAsStringAsync();
        Assert.Contains("agent_source_not_allowed", export, StringComparison.Ordinal);
    }

    private static TestGatewayFactory NewFactory() =>
        new(extraConfig: new Dictionary<string, string?> { ["Gateway:AgentAssertions:Audience"] = AgentAssertionTokens.Audience });

    private static object Entry(AgentTestKey key) => new { kid = key.Kid, alg = key.Alg, publicKeyPem = key.PublicPem };

    private static string Mint(TestGatewayFactory factory, AgentTestKey key, string agentId, string audience)
    {
        var now = factory.Clock.GetUtcNow();
        var claims = AgentAssertionTokens.Claims(agentId, agentId, audience, now.AddSeconds(-5), now.AddMinutes(2), Guid.NewGuid().ToString("N"));
        return AgentAssertionTokens.Sign(key, claims);
    }

    private static async Task<string> CreatePolicyAsync(HttpClient admin)
    {
        using var response = await admin.PostAsJsonAsync("/api/admin/policies", new
        {
            name = "agent-assertion-" + Guid.NewGuid().ToString("N")[..8],
            description = "Synthetic fixture policy for agent assertion tests.",
            document = new
            {
                schemaVersion = 1,
                description = "Agent assertion fixture policy",
                allowedTools = new[] { ReadTool },
                deniedTools = Array.Empty<string>(),
                allowedTenants = new[] { ToolCatalog.MockTenantId },
                allowedAuthModes = new[] { "MockDelegated" },
                rules = new object[]
                {
                    new
                    {
                        id = "allow-assertion-fixture-reads",
                        effect = "allow",
                        tools = new[] { "*" },
                        operations = new[] { "read" },
                        authModes = new[] { "MockDelegated" },
                        riskLevels = new[] { "low", "medium", "high" },
                        dataSensitivities = new[] { "public", "internal", "confidential", "restricted" },
                        tenants = Array.Empty<string>(),
                        users = Array.Empty<string>(),
                        resourcePrefixes = Array.Empty<string>(),
                        timeWindowsUtc = Array.Empty<object>(),
                    },
                },
                rateLimits = new Dictionary<string, int> { ["read"] = 600, ["search"] = 300, ["write"] = 5 },
                approvalTtlMinutes = 15,
            },
            changeNote = "Created by the agent assertion end-to-end fixture",
        });
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, text);
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.GetProperty("policy").GetProperty("id").GetString()!;
    }

    private static async Task<(string AgentId, string ApiKey)> CreateAgentWithKeyAsync(HttpClient admin)
    {
        var policyId = await CreatePolicyAsync(admin);
        using var response = await admin.PostAsJsonAsync("/api/admin/agents", new
        {
            name = "Agent assertion fixture",
            description = "Synthetic agent for the agent assertion end-to-end fixture.",
            owner = "tests",
            clientType = "mcp-client",
            connectionId = DevDataSeeder.MockConnectionId,
            policyId,
            allowedTools = new[] { ReadTool },
            allowedTenants = new[] { ToolCatalog.MockTenantId },
            entraClientId = (string?)null,
        });
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, text);
        using var doc = JsonDocument.Parse(text);
        return (doc.RootElement.GetProperty("agent").GetProperty("id").GetString()!, doc.RootElement.GetProperty("apiKey").GetString()!);
    }

    private static async Task<string> CreateAgentAsync(HttpClient admin) => (await CreateAgentWithKeyAsync(admin)).AgentId;

    private static async Task RegisterKeysAsync(HttpClient admin, string agentId, object[] keys)
    {
        using var response = await admin.PutAsJsonAsync($"/api/admin/agents/{agentId}/assertion-keys", new { keys });
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, text);
    }

    private static async Task<McpClient> ConnectWithAssertionsAsync(TestGatewayFactory factory, Func<string> mint)
    {
        var http = factory.CreateDefaultClient(new AssertionBearerHandler(mint));
        return await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri("http://localhost/mcp") }, http));
    }

    private static async Task<McpClient> ConnectWithBearerAsync(TestGatewayFactory factory, string apiKey)
    {
        var http = factory.CreateClient();
        return await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri("http://localhost/mcp"),
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {apiKey}" },
        }, http));
    }

    private static Task<HttpResponseMessage> PostMcpAsync(HttpClient http, string token) => PostMcpWithBearerAsync(http, token);

    private static Task<HttpResponseMessage> PostMcpWithBearerAsync(HttpClient http, string bearer)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = JsonContent("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\",\"params\":{}}"),
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        return http.SendAsync(request);
    }

    private static StringContent JsonContent(string json) => new(json, Encoding.UTF8, "application/json");

    /// <summary>Sets a fresh assertion on every outgoing request, so each MCP call carries a unique jti.</summary>
    private sealed class AssertionBearerHandler(Func<string> mint) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", mint());
            return base.SendAsync(request, cancellationToken);
        }
    }
}
