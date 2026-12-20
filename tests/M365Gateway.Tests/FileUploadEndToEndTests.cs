using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using M365Gateway.Infrastructure.Approvals;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Dev;
using M365Gateway.Infrastructure.Tools;
using M365Gateway.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// AGW-SPO-006 through the real MCP endpoint. The upload tool is off unless <c>Gateway:FileWrite:Enabled</c> is set, no
/// seeded agent or policy names it, and an administrator must assign it to an agent. Every call stops at a human approval
/// bound to the exact arguments, so changed content needs a new approval, and an approved upload runs once.
/// </summary>
[Trait("Category", "Security")]
public sealed class FileUploadEndToEndTests
{
    private const string Upload = "m365_upload_text_file";
    private const string EnabledSetting = "Gateway:FileWrite:Enabled";

    [Fact]
    public async Task The_seeded_standard_agent_does_not_list_the_upload_tool_while_it_is_off()
    {
        using var factory = new TestGatewayFactory();
        await using var standard = await ConnectAsync(factory, factory.AgentKey);

        var listed = (await standard.ListToolsAsync()).Select(t => t.Name).ToArray();

        Assert.DoesNotContain(Upload, listed);
    }

    [Fact]
    public async Task The_seeded_standard_agent_still_does_not_list_the_upload_tool_when_it_is_switched_on()
    {
        using var factory = new TestGatewayFactory(extraConfig: new Dictionary<string, string?> { [EnabledSetting] = "true" });
        await using var standard = await ConnectAsync(factory, factory.AgentKey);

        var listed = (await standard.ListToolsAsync()).Select(t => t.Name).ToArray();

        Assert.DoesNotContain(Upload, listed);
    }

    [Fact]
    public async Task While_the_setting_is_off_an_assigned_agent_is_denied_before_any_approval_is_created()
    {
        using var factory = new TestGatewayFactory();
        using var admin = factory.CreateAdminClient();
        var policyId = await CreatePolicyAsync(admin);
        var apiKey = await CreateAgentAsync(admin, policyId);
        await using var client = await ConnectAsync(factory, apiKey);

        var denied = await CallAsync(client, Upload, Arguments("Hello"));

        Assert.Equal("denied", denied.GetProperty("status").GetString());
        Assert.Equal("policy", denied.GetProperty("error").GetProperty("category").GetString());
        Assert.Equal("file_write_disabled", denied.GetProperty("error").GetProperty("details").GetProperty("reasonCode").GetString());
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        Assert.False(await db.Approvals.AsNoTracking().AnyAsync(a => a.ToolName == Upload));
    }

    [Fact]
    public async Task With_the_setting_on_an_assigned_upload_waits_for_approval_and_an_approved_upload_runs_once()
    {
        using var factory = new TestGatewayFactory(extraConfig: new Dictionary<string, string?> { [EnabledSetting] = "true" });
        using var admin = factory.CreateAdminClient();
        var policyId = await CreatePolicyAsync(admin);
        var apiKey = await CreateAgentAsync(admin, policyId);
        await using var client = await ConnectAsync(factory, apiKey);
        Assert.Equal(new[] { Upload }, (await client.ListToolsAsync()).Select(t => t.Name).ToArray());

        var arguments = Arguments("Hello");
        var pending = await CallAsync(client, Upload, arguments);
        Assert.False(pending.GetProperty("ok").GetBoolean());
        Assert.Equal("approval_required", pending.GetProperty("status").GetString());
        var approvalId = pending.GetProperty("approval").GetProperty("approvalId").GetString()!;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            Assert.Equal(1, await db.Approvals.AsNoTracking().CountAsync(a => a.ToolName == Upload && a.Status == ApprovalStatus.Pending));
        }

        using (var scope = factory.Services.CreateScope())
        {
            var approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();
            var approved = await approvals.ApproveAsync(approvalId, "upload-fixture-approver", "Synthetic approval", "upload-fixture", CancellationToken.None);
            Assert.True(approved.Success);
        }

        var executed = await CallAsync(client, Upload, arguments);
        Assert.True(executed.GetProperty("ok").GetBoolean());
        Assert.Equal("completed", executed.GetProperty("status").GetString());
        Assert.True(executed.GetProperty("meta").GetProperty("isSynthetic").GetBoolean());
        Assert.StartsWith("mock-file-", executed.GetProperty("data").GetProperty("itemId").GetString(), StringComparison.Ordinal);

        var replay = await CallAsync(client, Upload, arguments);
        Assert.Equal("approval_required", replay.GetProperty("status").GetString());
        using var check = factory.Services.CreateScope();
        var store = check.ServiceProvider.GetRequiredService<GatewayDbContext>();
        Assert.Equal(1, await store.Approvals.AsNoTracking().CountAsync(a => a.ToolName == Upload && a.Status == ApprovalStatus.Completed));
        Assert.Equal(1, await store.Approvals.AsNoTracking().CountAsync(a => a.ToolName == Upload && a.Status == ApprovalStatus.Pending));
    }

    [Fact]
    public async Task Changed_content_after_an_approval_needs_a_new_approval_and_the_old_one_does_not_run_it()
    {
        using var factory = new TestGatewayFactory(extraConfig: new Dictionary<string, string?> { [EnabledSetting] = "true" });
        using var admin = factory.CreateAdminClient();
        var policyId = await CreatePolicyAsync(admin);
        var apiKey = await CreateAgentAsync(admin, policyId);
        await using var client = await ConnectAsync(factory, apiKey);

        var first = await CallAsync(client, Upload, Arguments("Approved text"));
        using (var scope = factory.Services.CreateScope())
        {
            var approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();
            var approved = await approvals.ApproveAsync(first.GetProperty("approval").GetProperty("approvalId").GetString()!, "upload-fixture-approver", null, "upload-fixture", CancellationToken.None);
            Assert.True(approved.Success);
        }

        var swapped = await CallAsync(client, Upload, Arguments("Different text"));

        Assert.Equal("approval_required", swapped.GetProperty("status").GetString());
        Assert.NotEqual(first.GetProperty("approval").GetProperty("approvalId").GetString(), swapped.GetProperty("approval").GetProperty("approvalId").GetString());
        using var check = factory.Services.CreateScope();
        var db = check.ServiceProvider.GetRequiredService<GatewayDbContext>();
        Assert.Equal(0, await db.Approvals.AsNoTracking().CountAsync(a => a.ToolName == Upload && a.Status == ApprovalStatus.Completed));
    }

    private static Dictionary<string, object?> Arguments(string text) => new()
    {
        ["drive_id"] = "drv-synthetic-1",
        ["parent_id"] = "fld-synthetic-1",
        ["file_name"] = "synthetic-notes.txt",
        ["content_text"] = text,
    };

    private static async Task<string> CreatePolicyAsync(HttpClient admin)
    {
        using var response = await admin.PostAsJsonAsync("/api/admin/policies", new
        {
            name = "file-upload-" + Guid.NewGuid().ToString("N")[..8],
            description = "Synthetic fixture policy for the text upload tool.",
            document = new
            {
                schemaVersion = 1,
                description = "File upload tool fixture policy",
                allowedTools = new[] { Upload },
                deniedTools = Array.Empty<string>(),
                allowedTenants = new[] { ToolCatalog.MockTenantId },
                allowedAuthModes = new[] { "MockDelegated" },
                rules = new object[]
                {
                    new
                    {
                        id = "allow-text-uploads",
                        effect = "allow",
                        tools = new[] { "*" },
                        operations = new[] { "write" },
                        authModes = new[] { "MockDelegated" },
                        riskLevels = new[] { "high" },
                        dataSensitivities = new[] { "confidential" },
                        tenants = Array.Empty<string>(),
                        users = Array.Empty<string>(),
                        resourcePrefixes = Array.Empty<string>(),
                        timeWindowsUtc = Array.Empty<object>(),
                        constraints = (object?)null,
                    },
                },
                rateLimits = new Dictionary<string, int> { ["read"] = 60, ["search"] = 30, ["write"] = 5 },
                approvalTtlMinutes = 15,
            },
            changeNote = "Created by the file upload end-to-end fixture",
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
            name = "File upload fixture agent",
            description = "Synthetic agent for the text upload tool end-to-end fixture.",
            owner = "tests",
            clientType = "mcp-client",
            connectionId = DevDataSeeder.MockConnectionId,
            policyId,
            allowedTools = new[] { Upload },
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
