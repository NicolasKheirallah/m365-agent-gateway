using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using M365Gateway.Infrastructure.Dev;
using M365Gateway.Infrastructure.Providers;
using M365Gateway.Infrastructure.Tools;
using M365Gateway.Tests.TestSupport;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// AGW-SPO-005 through the real MCP endpoint, on the synthetic mock connection. The tool is off unless
/// <c>Gateway:FileText:Enabled</c> is set; when it is on, an agent an administrator assigns the tool can read the
/// synthetic text in one call with no approval, the text is labelled untrusted tenant content, and the text never
/// reaches the audit log. The seeded standard agent never lists the tool.
/// </summary>
[Trait("Category", "Security")]
public sealed class FileTextEndToEndTests
{
    private const string ReadFileText = "m365_read_file_text";
    private const string SyntheticMarker = "Synthetic file text for the gateway tests";

    [Fact]
    public async Task While_disabled_the_assigned_tool_is_not_listed_and_a_call_is_refused()
    {
        using var factory = new TestGatewayFactory();
        using var admin = factory.CreateAdminClient();
        var apiKey = await CreateAgentAsync(admin, await CreatePolicyAsync(admin));
        await using var client = await ConnectAsync(factory, apiKey);

        Assert.Empty(await client.ListToolsAsync());

        var result = await CallAsync(client, ReadFileText, Arguments());

        Assert.False(result.GetProperty("ok").GetBoolean());
        Assert.Equal("denied", result.GetProperty("status").GetString());
        var error = result.GetProperty("error");
        Assert.Equal("policy_denied", error.GetProperty("code").GetString());
        Assert.Equal("file_text_disabled", error.GetProperty("details").GetProperty("reasonCode").GetString());
        Assert.DoesNotContain(SyntheticMarker, result.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task When_enabled_an_assigned_agent_reads_untrusted_text_with_no_approval()
    {
        using var factory = new TestGatewayFactory(extraConfig: new Dictionary<string, string?> { ["Gateway:FileText:Enabled"] = "true" });
        using var admin = factory.CreateAdminClient();
        var apiKey = await CreateAgentAsync(admin, await CreatePolicyAsync(admin));
        await using var client = await ConnectAsync(factory, apiKey);

        var listed = (await client.ListToolsAsync()).Select(t => t.Name).ToArray();
        Assert.Equal(new[] { ReadFileText }, listed);

        var result = await CallAsync(client, ReadFileText, Arguments());

        Assert.True(result.GetProperty("ok").GetBoolean(), result.ToString());
        Assert.Equal("completed", result.GetProperty("status").GetString());
        Assert.True(result.GetProperty("meta").GetProperty("isSynthetic").GetBoolean());
        Assert.Equal("untrusted", result.GetProperty("meta").GetProperty("contentTrust").GetProperty("level").GetString());
        Assert.Equal("tenant-content", result.GetProperty("meta").GetProperty("contentTrust").GetProperty("source").GetString());
        var data = result.GetProperty("data");
        Assert.Contains(SyntheticMarker, data.GetProperty("text").GetString(), StringComparison.Ordinal);
        Assert.False(data.GetProperty("truncated").GetBoolean());
    }

    [Fact]
    public async Task The_returned_text_is_not_written_to_the_audit_log()
    {
        using var factory = new TestGatewayFactory(extraConfig: new Dictionary<string, string?> { ["Gateway:FileText:Enabled"] = "true" });
        using var admin = factory.CreateAdminClient();
        var apiKey = await CreateAgentAsync(admin, await CreatePolicyAsync(admin));
        await using var client = await ConnectAsync(factory, apiKey);
        var result = await CallAsync(client, ReadFileText, Arguments());
        Assert.Contains(SyntheticMarker, result.GetProperty("data").GetProperty("text").GetString(), StringComparison.Ordinal);

        using var export = await admin.GetAsync("/api/admin/audit/export?limit=200");
        var audit = await export.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, export.StatusCode);
        Assert.Contains(ReadFileText, audit, StringComparison.Ordinal);
        Assert.DoesNotContain(SyntheticMarker, audit, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_seeded_standard_agent_never_lists_the_file_tool_even_when_enabled()
    {
        using var factory = new TestGatewayFactory(extraConfig: new Dictionary<string, string?> { ["Gateway:FileText:Enabled"] = "true" });
        await using var standard = await ConnectAsync(factory, factory.AgentKey);

        var listed = (await standard.ListToolsAsync()).Select(t => t.Name).ToArray();

        Assert.DoesNotContain(ReadFileText, listed);
    }

    private static Dictionary<string, object?> Arguments() => new()
    {
        ["drive_id"] = "drv-contoso-finance",
        ["item_id"] = MockMicrosoft365Provider.SyntheticTextItemId,
    };

    private static async Task<string> CreatePolicyAsync(HttpClient admin)
    {
        using var response = await admin.PostAsJsonAsync("/api/admin/policies", new
        {
            name = "read-file-text-" + Guid.NewGuid().ToString("N")[..8],
            description = "Synthetic fixture policy for the file text tool.",
            document = new
            {
                schemaVersion = 1,
                description = "File text tool fixture policy",
                allowedTools = new[] { ReadFileText },
                deniedTools = Array.Empty<string>(),
                allowedTenants = new[] { ToolCatalog.MockTenantId },
                allowedAuthModes = new[] { "MockDelegated" },
                rules = new object[]
                {
                    new
                    {
                        id = "allow-file-text-reads",
                        effect = "allow",
                        tools = new[] { "*" },
                        operations = new[] { "read" },
                        authModes = new[] { "MockDelegated" },
                        riskLevels = new[] { "high" },
                        dataSensitivities = new[] { "restricted" },
                        tenants = Array.Empty<string>(),
                        users = Array.Empty<string>(),
                        resourcePrefixes = Array.Empty<string>(),
                        timeWindowsUtc = Array.Empty<object>(),
                    },
                },
                rateLimits = new Dictionary<string, int> { ["read"] = 60, ["search"] = 30, ["write"] = 5 },
                approvalTtlMinutes = 15,
            },
            changeNote = "Created by the file text tool end-to-end fixture",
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
            name = "File text fixture agent",
            description = "Synthetic agent for the file text tool end-to-end fixture.",
            owner = "tests",
            clientType = "mcp-client",
            connectionId = DevDataSeeder.MockConnectionId,
            policyId,
            allowedTools = new[] { ReadFileText },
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
