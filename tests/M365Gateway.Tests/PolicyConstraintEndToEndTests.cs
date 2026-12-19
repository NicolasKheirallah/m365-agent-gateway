using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Tools;
using M365Gateway.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// Policy v2 through the real MCP pipeline: constraints on declared arguments, requireApproval for a
/// read, validation on save, and structural write approval. The standard demo agent is used; its policy
/// (pol_standard) is replaced through the admin API so the save-time validator is exercised too.
/// </summary>
[Trait("Category", "Security")]
public sealed class PolicyConstraintEndToEndTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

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

    private static async Task<ToolResultEnvelope> CallAsync(McpClient client, string tool, object? arguments = null)
    {
        IReadOnlyDictionary<string, object?>? args = arguments is null
            ? new Dictionary<string, object?>()
            : JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(arguments, JsonOptions), JsonOptions);
        var raw = await client.CallToolAsync(tool, args);
        var text = string.Join("", raw.Content.OfType<TextContentBlock>().Select(c => c.Text));
        return JsonSerializer.Deserialize<ToolResultEnvelope>(text, JsonOptions)
               ?? throw new InvalidOperationException("MCP tool result did not deserialize as a gateway envelope.");
    }

    private static Dictionary<string, object?> EmailArgs(string[] to, string[]? cc = null, string[]? bcc = null)
    {
        var args = new Dictionary<string, object?>
        {
            ["to"] = to,
            ["subject"] = "Policy constraint fixture",
            ["body_text"] = "Synthetic policy fixture. No real email is sent.",
        };
        if (cc is not null) args["cc"] = cc;
        if (bcc is not null) args["bcc"] = bcc;
        return args;
    }

    private static async Task<(int Version, JsonElement Document)> ReadStandardPolicyAsync(TestGatewayFactory factory)
    {
        using var admin = factory.CreateAdminClient();
        using var response = await admin.GetAsync("/api/admin/policies/pol_standard");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = doc.RootElement.Clone();
        return (root.GetProperty("version").GetInt32(), root.GetProperty("document").Clone());
    }

    /// <summary>Saves a new pol_standard revision. Tenant and auth modes are copied from the seeded policy.</summary>
    private static async Task<HttpResponseMessage> SavePolicyAsync(TestGatewayFactory factory, string[] tools, object[] rules, int schemaVersion = 2)
    {
        var (version, current) = await ReadStandardPolicyAsync(factory);
        var document = new
        {
            schemaVersion,
            description = "Policy constraint test fixture.",
            allowedTools = tools,
            deniedTools = Array.Empty<string>(),
            allowedTenants = current.GetProperty("allowedTenants"),
            allowedAuthModes = current.GetProperty("allowedAuthModes"),
            rules,
            rateLimits = new { read = 60, search = 30, write = 10 },
            approvalTtlMinutes = 15,
        };
        using var admin = factory.CreateAdminClient();
        return await admin.PutAsJsonAsync("/api/admin/policies/pol_standard", new
        {
            expectedVersion = version,
            description = "Policy constraint test fixture.",
            document,
            changeNote = "policy constraint test",
        });
    }

    private static async Task SetStandardPolicyAsync(TestGatewayFactory factory, string[] tools, object[] rules)
    {
        using var response = await SavePolicyAsync(factory, tools, rules);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
    }

    private static async Task<List<JsonElement>> AuditItemsAsync(TestGatewayFactory factory)
    {
        using var admin = factory.CreateAdminClient();
        using var response = await admin.GetAsync("/api/admin/audit?limit=500");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("items").EnumerateArray().Select(e => e.Clone()).ToList();
    }

    private static string? Str(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static async Task<int> ApprovalCountAsync(TestGatewayFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        return await db.Approvals.AsNoTracking().CountAsync();
    }

    private static object InternalRecipientsRule() => new
    {
        id = "send-internal",
        effect = "allow",
        tools = new[] { "m365_send_email" },
        operations = new[] { "write" },
        constraints = new { to = new { domains = new[] { "contoso.example" } } },
    };

    [Fact]
    public async Task Recipient_constraint_denies_external_addresses_and_cc_or_bcc_never_reach_approval()
    {
        using var factory = new TestGatewayFactory();
        await SetStandardPolicyAsync(factory, ["m365_send_email"], [InternalRecipientsRule()]);
        await using var client = await ConnectAsync(factory, factory.AgentKey);

        var internalCall = await CallAsync(client, "m365_send_email", EmailArgs(["alex@contoso.example"]));
        Assert.Equal(ToolResultStatuses.ApprovalRequired, internalCall.Status);
        Assert.Equal(1, await ApprovalCountAsync(factory));

        var externalTo = await CallAsync(client, "m365_send_email", EmailArgs(["x@external.example"]));
        Assert.Equal(ToolResultStatuses.Denied, externalTo.Status);
        Assert.Equal("policy_denied", externalTo.Error?.Code);
        Assert.Equal("constraint_not_satisfied", externalTo.Error?.Details?["reasonCode"]);
        Assert.Null(externalTo.Approval);

        // cc and bcc are not declared arguments of m365_send_email. The input schema refuses them before policy.
        var externalCc = await CallAsync(client, "m365_send_email", EmailArgs(["alex@contoso.example"], cc: ["x@external.example"]));
        Assert.Equal(ToolResultStatuses.ValidationError, externalCc.Status);
        Assert.Null(externalCc.Approval);

        var externalBcc = await CallAsync(client, "m365_send_email", EmailArgs(["alex@contoso.example"], bcc: ["x@external.example"]));
        Assert.Equal(ToolResultStatuses.ValidationError, externalBcc.Status);
        Assert.Null(externalBcc.Approval);

        Assert.Equal(1, await ApprovalCountAsync(factory));
    }

    [Fact]
    public async Task Display_name_recipient_form_is_refused_without_creating_an_approval()
    {
        using var factory = new TestGatewayFactory();
        await SetStandardPolicyAsync(factory, ["m365_send_email"], [InternalRecipientsRule()]);
        await using var client = await ConnectAsync(factory, factory.AgentKey);

        var displayName = await CallAsync(client, "m365_send_email", EmailArgs(["Alex <alex@contoso.example>"]));
        Assert.NotEqual(ToolResultStatuses.ApprovalRequired, displayName.Status);
        Assert.Null(displayName.Approval);
        Assert.False(displayName.Ok);
        Assert.Equal(0, await ApprovalCountAsync(factory));
    }

    [Fact]
    public async Task Approval_required_for_a_read_runs_exactly_once_and_the_next_read_needs_a_new_approval()
    {
        using var factory = new TestGatewayFactory();
        await SetStandardPolicyAsync(factory, ["m365_user_profile"],
        [
            new { id = "allow-reads", effect = "allow", tools = new[] { "*" }, operations = new[] { "read" } },
            new { id = "profile-review", effect = "requireApproval", tools = new[] { "m365_user_profile" } },
        ]);
        await using var client = await ConnectAsync(factory, factory.AgentKey);

        var first = await CallAsync(client, "m365_user_profile");
        Assert.Equal(ToolResultStatuses.ApprovalRequired, first.Status);
        Assert.NotNull(first.Approval);
        var approvalId = first.Approval!.ApprovalId;

        // Retrying before a decision reuses the pending request and never runs the read.
        var pending = await CallAsync(client, "m365_user_profile");
        Assert.Equal(ToolResultStatuses.ApprovalRequired, pending.Status);
        Assert.Equal(approvalId, pending.Approval?.ApprovalId);
        Assert.DoesNotContain(await AuditItemsAsync(factory), e => Str(e, "eventType") == "tool.invocation" && Str(e, "outcome") == "completed");

        using (var admin = factory.CreateAdminClient())
        using (var approve = await admin.PostAsJsonAsync($"/api/admin/approvals/{approvalId}/approve", new { comment = "Reviewed synthetic read" }))
        {
            Assert.Equal(HttpStatusCode.OK, approve.StatusCode);
        }

        var approved = await CallAsync(client, "m365_user_profile");
        Assert.Equal(ToolResultStatuses.Completed, approved.Status);
        Assert.True(approved.Ok);
        Assert.NotNull(approved.Data);

        // The approval was consumed atomically with the execution. Replaying the call needs a new approval.
        var replay = await CallAsync(client, "m365_user_profile");
        Assert.Equal(ToolResultStatuses.ApprovalRequired, replay.Status);
        Assert.NotEqual(approvalId, replay.Approval?.ApprovalId);

        var completed = (await AuditItemsAsync(factory))
            .Where(e => Str(e, "eventType") == "tool.invocation" && Str(e, "toolName") == "m365_user_profile" && Str(e, "outcome") == "completed")
            .ToList();
        Assert.Single(completed);
        Assert.Equal(2, await ApprovalCountAsync(factory));
    }

    [Fact]
    public async Task An_allow_rule_cannot_remove_structural_approval_from_a_write()
    {
        using var factory = new TestGatewayFactory();
        await SetStandardPolicyAsync(factory, ["m365_send_email"],
        [
            new { id = "allow-all-email", effect = "allow", tools = new[] { "m365_send_email" } },
        ]);
        await using var client = await ConnectAsync(factory, factory.AgentKey);

        var write = await CallAsync(client, "m365_send_email", EmailArgs(["alex@contoso.example"]));
        Assert.Equal(ToolResultStatuses.ApprovalRequired, write.Status);
        Assert.NotNull(write.Approval);
        var audit = await AuditItemsAsync(factory);
        Assert.DoesNotContain(audit, e => Str(e, "toolName") == "m365_send_email" && Str(e, "outcome") == "completed");
    }

    [Fact]
    public async Task Save_rejects_constraints_on_undeclared_arguments_and_keeps_the_current_revision()
    {
        using var factory = new TestGatewayFactory();
        var (versionBefore, _) = await ReadStandardPolicyAsync(factory);

        using var undeclared = await SavePolicyAsync(factory, ["m365_send_email"],
        [
            new
            {
                id = "cc-internal",
                effect = "allow",
                tools = new[] { "m365_send_email" },
                operations = new[] { "write" },
                constraints = new { cc = new { domains = new[] { "contoso.example" } } },
            },
        ]);
        var body = await undeclared.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadRequest, undeclared.StatusCode);
        Assert.Contains("'cc'", body, StringComparison.Ordinal);

        using var wrongForm = await SavePolicyAsync(factory, ["m365_send_email"],
        [
            new
            {
                id = "team-allow",
                effect = "allow",
                tools = new[] { "m365_send_email" },
                operations = new[] { "write" },
                constraints = new { to = new { allow = new[] { "alex@contoso.example" } } },
            },
        ]);
        Assert.Equal(HttpStatusCode.BadRequest, wrongForm.StatusCode);

        using var v1WithApproval = await SavePolicyAsync(factory, ["m365_user_profile"],
        [
            new { id = "profile-review", effect = "requireApproval", tools = new[] { "m365_user_profile" } },
        ], schemaVersion: 1);
        Assert.Equal(HttpStatusCode.BadRequest, v1WithApproval.StatusCode);

        var (versionAfter, _) = await ReadStandardPolicyAsync(factory);
        Assert.Equal(versionBefore, versionAfter);
    }
}
