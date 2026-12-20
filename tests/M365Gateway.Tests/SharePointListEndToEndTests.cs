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
/// AGW-SPO-004 through the real MCP endpoint. A new policy and agent are created through the admin API, so the
/// SharePoint list tools are reachable only where an administrator assigns them. The seeded demo agents keep the original tool set.
/// </summary>
[Trait("Category", "Security")]
public sealed class SharePointListEndToEndTests
{
    private const string Lists = "m365_list_sharepoint_lists";
    private const string Items = "m365_list_sharepoint_list_items";
    private const string SiteId = "site-contoso-finance";
    private const string ListId = "9d1a0c3e-1111-4a4b-9a10-000000000001";

    private static readonly string[] OriginalTools =
    [
        "m365_user_profile", "m365_search_files", "m365_get_file_metadata", "m365_list_sites", "m365_get_site",
        "m365_list_drives", "m365_list_calendar_events", "m365_list_mail_metadata", "m365_get_message_metadata",
        "m365_send_email", "m365_post_teams_message",
    ];

    [Fact]
    public async Task An_agent_assigned_the_list_tools_lists_only_them_and_gets_synthetic_untrusted_lists_and_items()
    {
        using var factory = new TestGatewayFactory();
        using var admin = factory.CreateAdminClient();
        var policyId = await CreatePolicyAsync(admin);
        var apiKey = await CreateAgentAsync(admin, policyId);
        await using var client = await ConnectAsync(factory, apiKey);

        var listed = (await client.ListToolsAsync()).Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { Items, Lists }.OrderBy(n => n, StringComparer.Ordinal), listed);

        var lists = await CallAsync(client, Lists, new Dictionary<string, object?> { ["site_id"] = SiteId, ["top"] = 5 });
        Assert.True(lists.GetProperty("ok").GetBoolean());
        Assert.Equal("completed", lists.GetProperty("status").GetString());
        Assert.True(lists.GetProperty("meta").GetProperty("isSynthetic").GetBoolean());
        Assert.Equal("untrusted", lists.GetProperty("meta").GetProperty("contentTrust").GetProperty("level").GetString());
        Assert.Equal("tenant-content", lists.GetProperty("meta").GetProperty("contentTrust").GetProperty("source").GetString());
        Assert.True(lists.GetProperty("data").GetProperty("count").GetInt32() > 0);

        var items = await CallAsync(client, Items, new Dictionary<string, object?> { ["site_id"] = SiteId, ["list_id"] = ListId, ["top"] = 5 });
        Assert.True(items.GetProperty("ok").GetBoolean());
        Assert.Equal("completed", items.GetProperty("status").GetString());
        Assert.True(items.GetProperty("meta").GetProperty("isSynthetic").GetBoolean());
        Assert.Equal("untrusted", items.GetProperty("meta").GetProperty("contentTrust").GetProperty("level").GetString());
        Assert.True(items.GetProperty("data").GetProperty("count").GetInt32() > 0);
    }

    [Fact]
    public async Task A_list_item_call_asking_for_select_or_expand_is_refused_by_schema_before_policy_or_provider()
    {
        using var factory = new TestGatewayFactory();
        using var admin = factory.CreateAdminClient();
        var policyId = await CreatePolicyAsync(admin);
        var apiKey = await CreateAgentAsync(admin, policyId);
        await using var client = await ConnectAsync(factory, apiKey);

        var refused = await CallAsync(client, Items, new Dictionary<string, object?> { ["site_id"] = SiteId, ["list_id"] = ListId, ["select"] = "Title" });

        Assert.False(refused.GetProperty("ok").GetBoolean());
        Assert.Equal("validation_error", refused.GetProperty("status").GetString());
    }

    [Fact]
    public async Task The_seeded_standard_agent_still_lists_the_original_tools_and_not_the_list_tools()
    {
        using var factory = new TestGatewayFactory();
        await using var standard = await ConnectAsync(factory, factory.AgentKey);

        var listed = (await standard.ListToolsAsync()).Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();

        Assert.Equal(OriginalTools.OrderBy(n => n, StringComparer.Ordinal), listed);
        Assert.DoesNotContain(Lists, listed);
        Assert.DoesNotContain(Items, listed);
    }

    private static async Task<string> CreatePolicyAsync(HttpClient admin)
    {
        using var response = await admin.PostAsJsonAsync("/api/admin/policies", new
        {
            name = "sharepoint-lists-" + Guid.NewGuid().ToString("N")[..8],
            description = "Synthetic fixture policy for the SharePoint list tools.",
            document = new
            {
                schemaVersion = 1,
                description = "SharePoint list tool fixture policy",
                allowedTools = new[] { Lists, Items },
                deniedTools = Array.Empty<string>(),
                allowedTenants = new[] { ToolCatalog.MockTenantId },
                allowedAuthModes = new[] { "MockDelegated" },
                rules = new object[]
                {
                    new
                    {
                        id = "allow-sharepoint-list-reads",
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
            changeNote = "Created by the SharePoint list tool end-to-end fixture",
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
            name = "SharePoint list fixture agent",
            description = "Synthetic agent for the SharePoint list tool end-to-end fixture.",
            owner = "tests",
            clientType = "mcp-client",
            connectionId = DevDataSeeder.MockConnectionId,
            policyId,
            allowedTools = new[] { Lists, Items },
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
