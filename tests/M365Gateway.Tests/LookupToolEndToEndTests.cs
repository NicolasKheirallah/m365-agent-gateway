using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using M365Gateway.Infrastructure.Dev;
using M365Gateway.Infrastructure.Tools;
using M365Gateway.Tests.TestSupport;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// AGW-GRAPH-006 and AGW-TMO-004 through the real MCP endpoint. A new policy and agent are created through the
/// admin API, so the lookup tools are reachable only where an administrator assigns them. The seeded demo agents
/// keep the original tool set.
/// </summary>
[Trait("Category", "Security")]
public sealed class LookupToolEndToEndTests
{
    private static readonly string[] LookupTools = ["m365_find_people", "m365_list_joined_teams", "m365_list_team_channels"];

    private static readonly string[] OriginalTools =
    [
        "m365_user_profile", "m365_search_files", "m365_get_file_metadata", "m365_list_sites", "m365_get_site",
        "m365_list_drives", "m365_list_calendar_events", "m365_list_mail_metadata", "m365_get_message_metadata",
        "m365_send_email", "m365_post_teams_message",
    ];

    [Fact]
    public async Task An_agent_assigned_the_lookup_tools_lists_only_them_and_gets_synthetic_results()
    {
        using var factory = new TestGatewayFactory();
        using var admin = factory.CreateAdminClient();
        var policyId = await CreateLookupPolicyAsync(admin);
        var apiKey = await CreateAgentAsync(admin, policyId);
        await using var client = await ConnectAsync(factory, apiKey);

        var listed = (await client.ListToolsAsync()).Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Assert.Equal(LookupTools.OrderBy(n => n, StringComparer.Ordinal), listed);

        var people = await CallAsync(client, "m365_find_people", new Dictionary<string, object?> { ["query"] = "Alex" });
        Assert.True(people.GetProperty("ok").GetBoolean());
        Assert.Equal("completed", people.GetProperty("status").GetString());
        Assert.Equal("Alex Wilber", people.GetProperty("data").GetProperty("people")[0].GetProperty("displayName").GetString());
        Assert.True(people.GetProperty("meta").GetProperty("isSynthetic").GetBoolean());
        Assert.Equal("untrusted", people.GetProperty("meta").GetProperty("contentTrust").GetProperty("level").GetString());
        Assert.Equal("tenant-content", people.GetProperty("meta").GetProperty("contentTrust").GetProperty("source").GetString());

        var teams = await CallAsync(client, "m365_list_joined_teams", new Dictionary<string, object?>());
        Assert.True(teams.GetProperty("ok").GetBoolean());
        Assert.Equal(2, teams.GetProperty("data").GetProperty("count").GetInt32());

        var channels = await CallAsync(client, "m365_list_team_channels", new Dictionary<string, object?> { ["team_id"] = "44444444-4444-4444-4444-444444444444" });
        Assert.True(channels.GetProperty("ok").GetBoolean());
        Assert.Contains(
            channels.GetProperty("data").GetProperty("channels").EnumerateArray(),
            c => c.GetProperty("id").GetString() == "19:general@thread.tacv2");
    }

    [Fact]
    public async Task A_lookup_call_with_an_injected_query_is_refused_by_schema_before_policy_or_provider()
    {
        using var factory = new TestGatewayFactory();
        using var admin = factory.CreateAdminClient();
        var policyId = await CreateLookupPolicyAsync(admin);
        var apiKey = await CreateAgentAsync(admin, policyId);
        await using var client = await ConnectAsync(factory, apiKey);

        var refused = await CallAsync(client, "m365_find_people", new Dictionary<string, object?> { ["query"] = "x') or startswith(mail,'" });

        Assert.False(refused.GetProperty("ok").GetBoolean());
        Assert.Equal("validation_error", refused.GetProperty("status").GetString());
    }

    [Fact]
    public async Task The_seeded_standard_agent_still_lists_the_original_eleven_tools_and_none_of_the_lookup_tools()
    {
        using var factory = new TestGatewayFactory();
        await using var standard = await ConnectAsync(factory, factory.AgentKey);

        var listed = (await standard.ListToolsAsync()).Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();

        Assert.Equal(OriginalTools.OrderBy(n => n, StringComparer.Ordinal), listed);
        Assert.Empty(listed.Intersect(LookupTools));
    }

    private static async Task<string> CreateLookupPolicyAsync(HttpClient admin)
    {
        using var response = await admin.PostAsJsonAsync("/api/admin/policies", new
        {
            name = "lookup-" + Guid.NewGuid().ToString("N")[..8],
            description = "Synthetic fixture policy for the lookup tools.",
            document = new
            {
                schemaVersion = 1,
                description = "Lookup tools fixture policy",
                allowedTools = LookupTools,
                deniedTools = Array.Empty<string>(),
                allowedTenants = new[] { ToolCatalog.MockTenantId },
                allowedAuthModes = new[] { "MockDelegated" },
                rules = new object[]
                {
                    new
                    {
                        id = "allow-lookup-reads",
                        effect = "allow",
                        tools = new[] { "*" },
                        operations = new[] { "read" },
                        authModes = new[] { "MockDelegated" },
                        riskLevels = new[] { "low", "medium" },
                        dataSensitivities = new[] { "public", "internal", "confidential" },
                        tenants = Array.Empty<string>(),
                        users = Array.Empty<string>(),
                        resourcePrefixes = Array.Empty<string>(),
                        timeWindowsUtc = Array.Empty<object>(),
                    },
                },
                rateLimits = new Dictionary<string, int> { ["read"] = 60, ["search"] = 30, ["write"] = 5 },
                approvalTtlMinutes = 15,
            },
            changeNote = "Created by the lookup tool end-to-end fixture",
        });
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, text);
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.GetProperty("policy").GetProperty("id").GetString()!;
    }

    private static async Task<string> CreateAgentAsync(HttpClient admin, string policyId)
    {
        using var response = await admin.PostAsJsonAsync("/api/admin/agents", new
        {
            name = "Lookup fixture agent",
            description = "Synthetic agent for the lookup tool end-to-end fixture.",
            owner = "tests",
            clientType = "mcp-client",
            connectionId = DevDataSeeder.MockConnectionId,
            policyId,
            allowedTools = LookupTools,
            allowedTenants = new[] { ToolCatalog.MockTenantId },
            entraClientId = (string?)null,
        });
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, text);
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.GetProperty("apiKey").GetString()!;
    }

    private static async Task<McpClient> ConnectAsync(TestGatewayFactory factory, string apiKey)
    {
        var http = factory.CreateClient();
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri("http://localhost/mcp"),
            AdditionalHeaders = new Dictionary<string, string>
            {
                ["Authorization"] = $"Bearer {apiKey}",
            },
        }, http);
        return await McpClient.CreateAsync(transport);
    }

    private static async Task<JsonElement> CallAsync(McpClient client, string tool, IReadOnlyDictionary<string, object?> arguments)
    {
        var raw = await client.CallToolAsync(tool, arguments);
        var text = string.Join("", raw.Content.OfType<TextContentBlock>().Select(c => c.Text));
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }
}
