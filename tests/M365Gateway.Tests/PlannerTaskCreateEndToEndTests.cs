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
/// AGW-GRAPH-008 through the real MCP endpoint. A new policy and agent are created through the admin API, so the create
/// tool is reachable only where an administrator assigns it. Every call stops at a human approval, the policy allows only
/// the plans it names, and an approval runs the exact approved arguments once.
/// </summary>
[Trait("Category", "Security")]
public sealed class PlannerTaskCreateEndToEndTests
{
    private const string Create = "m365_create_planner_task";
    private const string AllowedPlan = "plan-contoso-finance";

    private static readonly string[] OriginalTools =
    [
        "m365_user_profile", "m365_search_files", "m365_get_file_metadata", "m365_list_sites", "m365_get_site",
        "m365_list_drives", "m365_list_calendar_events", "m365_list_mail_metadata", "m365_get_message_metadata",
        "m365_send_email", "m365_post_teams_message",
    ];

    [Fact]
    public async Task An_agent_assigned_the_create_tool_lists_only_it_and_stops_at_human_approval()
    {
        using var factory = new TestGatewayFactory();
        using var admin = factory.CreateAdminClient();
        var policyId = await CreatePolicyAsync(admin, constraints: null);
        var apiKey = await CreateAgentAsync(admin, policyId);
        await using var client = await ConnectAsync(factory, apiKey);

        var listed = (await client.ListToolsAsync()).Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { Create }, listed);

        var pending = await CallAsync(client, Create, Arguments(AllowedPlan));
        Assert.False(pending.GetProperty("ok").GetBoolean());
        Assert.Equal("approval_required", pending.GetProperty("status").GetString());
        Assert.False(string.IsNullOrEmpty(pending.GetProperty("approval").GetProperty("approvalId").GetString()));
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        Assert.Equal(1, await db.Approvals.AsNoTracking().CountAsync(a => a.ToolName == Create && a.Status == ApprovalStatus.Pending));
    }

    [Fact]
    public async Task A_plan_the_policy_does_not_name_is_refused_before_any_approval()
    {
        using var factory = new TestGatewayFactory();
        using var admin = factory.CreateAdminClient();
        var policyId = await CreatePolicyAsync(admin, constraints: new { plan_id = new { allow = new[] { AllowedPlan } } });
        var apiKey = await CreateAgentAsync(admin, policyId);
        await using var client = await ConnectAsync(factory, apiKey);

        var denied = await CallAsync(client, Create, Arguments("plan-other-team"));
        Assert.Equal("denied", denied.GetProperty("status").GetString());
        Assert.Equal("policy", denied.GetProperty("error").GetProperty("category").GetString());
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            Assert.False(await db.Approvals.AsNoTracking().AnyAsync());
        }

        var allowed = await CallAsync(client, Create, Arguments(AllowedPlan));
        Assert.Equal("approval_required", allowed.GetProperty("status").GetString());
    }

    [Fact]
    public async Task An_approved_task_runs_once_with_the_approved_arguments_and_a_consumed_approval_cannot_run_again()
    {
        using var factory = new TestGatewayFactory();
        using var admin = factory.CreateAdminClient();
        var policyId = await CreatePolicyAsync(admin, constraints: null);
        var apiKey = await CreateAgentAsync(admin, policyId);
        await using var client = await ConnectAsync(factory, apiKey);
        var arguments = Arguments(AllowedPlan);

        var pending = await CallAsync(client, Create, arguments);
        var approvalId = pending.GetProperty("approval").GetProperty("approvalId").GetString()!;
        using (var scope = factory.Services.CreateScope())
        {
            var approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();
            var approved = await approvals.ApproveAsync(approvalId, "task-fixture-approver", "Synthetic approval", "task-create-fixture", CancellationToken.None);
            Assert.True(approved.Success);
        }

        var executed = await CallAsync(client, Create, arguments);
        Assert.True(executed.GetProperty("ok").GetBoolean());
        Assert.Equal("completed", executed.GetProperty("status").GetString());
        Assert.True(executed.GetProperty("meta").GetProperty("isSynthetic").GetBoolean());
        Assert.StartsWith("mock-planner-", executed.GetProperty("data").GetProperty("taskId").GetString(), StringComparison.Ordinal);

        var replay = await CallAsync(client, Create, arguments);
        Assert.Equal("approval_required", replay.GetProperty("status").GetString());
        using var check = factory.Services.CreateScope();
        var db = check.ServiceProvider.GetRequiredService<GatewayDbContext>();
        Assert.Equal(2, await db.Approvals.AsNoTracking().CountAsync(a => a.ToolName == Create));
        Assert.Equal(1, await db.Approvals.AsNoTracking().CountAsync(a => a.ToolName == Create && a.Status == ApprovalStatus.Completed));
        Assert.Equal(1, await db.Approvals.AsNoTracking().CountAsync(a => a.ToolName == Create && a.Status == ApprovalStatus.Pending));
    }

    [Fact]
    public async Task The_seeded_standard_agent_still_lists_the_original_tools_and_not_the_create_tool()
    {
        using var factory = new TestGatewayFactory();
        await using var standard = await ConnectAsync(factory, factory.AgentKey);

        var listed = (await standard.ListToolsAsync()).Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();

        Assert.Equal(OriginalTools.OrderBy(n => n, StringComparer.Ordinal), listed);
        Assert.DoesNotContain(Create, listed);
    }

    private static Dictionary<string, object?> Arguments(string planId) => new()
    {
        ["plan_id"] = planId,
        ["bucket_id"] = "bucket-synthetic-1",
        ["title"] = "Synthetic planner task",
        ["due_date"] = "2027-01-30T17:00:00Z",
    };

    private static async Task<string> CreatePolicyAsync(HttpClient admin, object? constraints)
    {
        using var response = await admin.PostAsJsonAsync("/api/admin/policies", new
        {
            name = "task-create-" + Guid.NewGuid().ToString("N")[..8],
            description = "Synthetic fixture policy for the Planner create tool.",
            document = new
            {
                schemaVersion = constraints is null ? 1 : 2,
                description = "Planner create tool fixture policy",
                allowedTools = new[] { Create },
                deniedTools = Array.Empty<string>(),
                allowedTenants = new[] { ToolCatalog.MockTenantId },
                allowedAuthModes = new[] { "MockDelegated" },
                rules = new object[]
                {
                    new
                    {
                        id = "allow-task-creates",
                        effect = "allow",
                        tools = new[] { "*" },
                        operations = new[] { "write" },
                        authModes = new[] { "MockDelegated" },
                        riskLevels = new[] { "medium" },
                        dataSensitivities = new[] { "confidential" },
                        tenants = Array.Empty<string>(),
                        users = Array.Empty<string>(),
                        resourcePrefixes = Array.Empty<string>(),
                        timeWindowsUtc = Array.Empty<object>(),
                        constraints,
                    },
                },
                rateLimits = new Dictionary<string, int> { ["read"] = 60, ["search"] = 30, ["write"] = 5 },
                approvalTtlMinutes = 15,
            },
            changeNote = "Created by the Planner create tool end-to-end fixture",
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
            name = "Planner create fixture agent",
            description = "Synthetic agent for the Planner create tool end-to-end fixture.",
            owner = "tests",
            clientType = "mcp-client",
            connectionId = DevDataSeeder.MockConnectionId,
            policyId,
            allowedTools = new[] { Create },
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
