using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.EntityFrameworkCore;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Approvals;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Dev;
using M365Gateway.Tests.TestSupport;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace M365Gateway.Tests;

[Trait("Category", "MCP")]
public sealed class McpProtocolTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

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

    private static object EmailArgs(string subject = "Quarterly review follow-up", string to = "alex.wilber@contoso.example") => new
    {
        to = new[] { to },
        subject,
        body_text = "Synthetic test message. No real email is sent.",
    };

    private sealed record CallOutcome(CallToolResult Raw, string Text, ToolResultEnvelope Envelope);

    private static async Task<CallOutcome> CallAsync(McpClient client, string tool, object? arguments = null)
    {
        IReadOnlyDictionary<string, object?>? args = arguments is null
            ? new Dictionary<string, object?>()
            : JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(arguments, JsonOptions), JsonOptions);
        var raw = await client.CallToolAsync(tool, args);
        var text = string.Join("", raw.Content.OfType<TextContentBlock>().Select(c => c.Text));
        var envelope = JsonSerializer.Deserialize<ToolResultEnvelope>(text, JsonOptions)
                       ?? throw new InvalidOperationException("MCP tool result did not deserialize as a gateway envelope.");
        return new CallOutcome(raw, text, envelope);
    }

    private static async Task<JsonElement> GetAdminJsonAsync(TestGatewayFactory factory, string path)
    {
        using var admin = factory.CreateAdminClient();
        using var response = await admin.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.Clone();
    }

    [Fact]
    public async Task Initialize_lists_per_agent_tools_and_completes_synthetic_profile_call()
    {
        using var factory = new TestGatewayFactory();
        await using var standard = await ConnectAsync(factory, factory.AgentKey);
        await using var readOnly = await ConnectAsync(factory, factory.ReadOnlyKey);

        var standardTools = (await standard.ListToolsAsync()).Select(t => t.Name).OrderBy(n => n).ToArray();
        var readOnlyTools = (await readOnly.ListToolsAsync()).Select(t => t.Name).OrderBy(n => n).ToArray();

        Assert.Equal(11, standardTools.Length);
        Assert.Equal(9, readOnlyTools.Length);
        Assert.Contains("m365_send_email", standardTools);
        Assert.DoesNotContain("m365_send_email", readOnlyTools);
        Assert.DoesNotContain("raw_graph_request", standardTools);

        // Root-local definitions in a tool's data contract are hoisted into the published
        // envelope output schema so SDK validators can resolve "#/$defs/..." references.
        var mailTool = (await standard.ListToolsAsync()).Single(t => t.Name == "m365_list_mail_metadata");
        var mailSchemaText = JsonSerializer.Serialize(mailTool.ProtocolTool.OutputSchema);
        using var mailSchema = JsonDocument.Parse(mailSchemaText);
        Assert.True(mailSchema.RootElement.TryGetProperty("$defs", out var rootDefs));
        Assert.True(rootDefs.TryGetProperty("mailMetadata", out _));
        Assert.False(mailSchema.RootElement.GetProperty("properties").GetProperty("data").TryGetProperty("$defs", out _));
        Assert.Contains("#/$defs/mailMetadata", mailSchemaText);

        var protocolTool = (await standard.ListToolsAsync()).Single(t => t.Name == "m365_user_profile");
        Assert.NotNull(protocolTool.ProtocolTool.OutputSchema);
        Assert.True(protocolTool.ProtocolTool.Annotations?.ReadOnlyHint);
        Assert.Equal("microsoftGraph", protocolTool.ProtocolTool.Meta?["m365-gateway/provider"]?.GetValue<string>());

        var profile = await CallAsync(standard, "m365_user_profile");
        Assert.False(profile.Raw.IsError);
        Assert.True(profile.Envelope.Ok);
        Assert.Equal(ToolResultStatuses.Completed, profile.Envelope.Status);
        Assert.Equal("synthetic-mock", profile.Envelope.Meta.DataSource);
        Assert.True(profile.Envelope.Meta.IsSynthetic);
        Assert.Equal("Adele Vance", profile.Envelope.Data?.GetProperty("displayName").GetString());
        Assert.DoesNotContain("access_token", profile.Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("refresh_token", profile.Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Bearer ", profile.Text, StringComparison.OrdinalIgnoreCase);
        Assert.True(profile.Raw.StructuredContent.HasValue);

        var search = await CallAsync(standard, "m365_search_files", new { query = "quarterly", top = 5 });
        Assert.True(search.Envelope.Ok);
        Assert.Equal(2, search.Envelope.Data?.GetProperty("count").GetInt32());
        Assert.Equal("2", search.Envelope.Data?.GetProperty("count").GetRawText());

        var mail = await CallAsync(standard, "m365_list_mail_metadata", new { top = 5, unread_only = false });
        Assert.True(mail.Envelope.Ok);
        var firstMail = mail.Envelope.Data?.GetProperty("messages")[0];
        Assert.False(firstMail?.TryGetProperty("body", out _));
        Assert.False(firstMail?.TryGetProperty("bodyPreview", out _));
    }

    [Fact]
    public async Task Invalid_arguments_and_unknown_tools_return_structured_errors_without_execution()
    {
        using var factory = new TestGatewayFactory();
        await using var client = await ConnectAsync(factory, factory.AgentKey);

        var missingQuery = await CallAsync(client, "m365_search_files", new { top = 5 });
        Assert.True(missingQuery.Raw.IsError);
        Assert.False(missingQuery.Envelope.Ok);
        Assert.Equal(ToolResultStatuses.ValidationError, missingQuery.Envelope.Status);
        Assert.Equal("validation_error", missingQuery.Envelope.Error?.Code);
        Assert.Contains("query", missingQuery.Envelope.Error?.Message, StringComparison.OrdinalIgnoreCase);

        var extra = await CallAsync(client, "m365_user_profile", new { unexpected = "value" });
        Assert.Equal(ToolResultStatuses.ValidationError, extra.Envelope.Status);

        var unknown = await CallAsync(client, "raw_graph_request", new { path = "/users" });
        Assert.True(unknown.Raw.IsError);
        Assert.Equal(ToolResultStatuses.ValidationError, unknown.Envelope.Status);
        Assert.Equal("unknown_tool", unknown.Envelope.Error?.Code);

        var denial = await CallAsync(client, "m365_get_site", new { site_id = "site-contoso-finance" });
        Assert.True(denial.Envelope.Ok);
        var missingSite = await CallAsync(client, "m365_get_site", new { site_id = "site-does-not-exist" });
        Assert.Equal(ToolResultStatuses.NotFound, missingSite.Envelope.Status);
        Assert.Equal("not_found", missingSite.Envelope.Error?.Code);

        var audit = await GetAdminJsonAsync(factory, "/api/admin/audit?limit=50");
        Assert.DoesNotContain(audit.GetProperty("items").EnumerateArray(), item =>
            item.GetProperty("outcome").GetString() == "provider_error" && item.GetProperty("reasonCode").GetString() == "completed");
        var verify = await GetAdminJsonAsync(factory, "/api/admin/audit/verify");
        Assert.True(verify.GetProperty("valid").GetBoolean());
    }

    [Fact]
    public async Task Unauthenticated_and_read_only_scoped_calls_are_rejected_before_tool_execution()
    {
        using var factory = new TestGatewayFactory();
        using var anonymous = factory.CreateClient();
        using var response = await anonymous.PostAsync("/mcp", new StringContent("{}", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Contains("Bearer", response.Headers.WwwAuthenticate.ToString());
        Assert.DoesNotContain("stack", await response.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);

        using var withBadKey = factory.CreateClient();
        withBadKey.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "m365agt_not-a-real-key");
        using var badResponse = await withBadKey.GetAsync("/api/admin/agents");
        Assert.Equal(HttpStatusCode.Unauthorized, badResponse.StatusCode);

        using var agentOnAdmin = factory.CreateAgentClient();
        using var forbidden = await agentOnAdmin.GetAsync("/api/admin/agents");
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        using var adminOnMcp = factory.CreateClient();
        adminOnMcp.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", factory.AdminKey);
        var transport = new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri("http://localhost/mcp") }, adminOnMcp);
        await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            await using var mcp = await McpClient.CreateAsync(transport);
            await mcp.ListToolsAsync();
        });
    }

    [Fact]
    public async Task Read_only_agent_cannot_escalate_to_write_tool()
    {
        using var factory = new TestGatewayFactory();
        await using var readOnly = await ConnectAsync(factory, factory.ReadOnlyKey);

        var result = await CallAsync(readOnly, "m365_send_email", EmailArgs());
        Assert.True(result.Raw.IsError);
        Assert.False(result.Envelope.Ok);
        Assert.Equal(ToolResultStatuses.Denied, result.Envelope.Status);
        Assert.Equal("policy_denied", result.Envelope.Error?.Code);
        Assert.Equal("tool_not_assigned_to_agent", result.Envelope.Error?.Details?["reasonCode"]);

        var pending = await GetAdminJsonAsync(factory, "/api/admin/approvals?status=pending");
        Assert.Empty(pending.EnumerateArray());
        var verify = await GetAdminJsonAsync(factory, "/api/admin/audit/verify");
        Assert.True(verify.GetProperty("valid").GetBoolean());
    }

    [Fact]
    public async Task Write_requires_human_approval_and_is_consumed_exactly_once_with_identical_arguments()
    {
        using var factory = new TestGatewayFactory();
        await using var agent = await ConnectAsync(factory, factory.AgentKey);
        var args = EmailArgs("Approval binding test");

        var first = await CallAsync(agent, "m365_send_email", args);
        Assert.False(first.Raw.IsError);
        Assert.False(first.Envelope.Ok);
        Assert.Equal(ToolResultStatuses.ApprovalRequired, first.Envelope.Status);
        var approvalId = Assert.IsType<string>(first.Envelope.Approval?.ApprovalId);
        Assert.StartsWith("apr_", approvalId);
        Assert.Equal("pending", first.Envelope.Approval?.Status);

        // A repeated request before approval reuses the pending request; no provider side effect.
        var repeated = await CallAsync(agent, "m365_send_email", args);
        Assert.Equal(ToolResultStatuses.ApprovalRequired, repeated.Envelope.Status);
        Assert.Equal(approvalId, repeated.Envelope.Approval?.ApprovalId);

        // The agent cannot approve its own request.
        using var agentHttp = factory.CreateAgentClient();
        using var selfApprove = await agentHttp.PostAsJsonAsync($"/api/admin/approvals/{approvalId}/approve", new { comment = "self" });
        Assert.Equal(HttpStatusCode.Forbidden, selfApprove.StatusCode);

        var pending = await GetAdminJsonAsync(factory, "/api/admin/approvals?status=pending");
        Assert.Single(pending.EnumerateArray());
        var detail = await GetAdminJsonAsync(factory, $"/api/admin/approvals/{approvalId}");
        Assert.Equal("Approval binding test", detail.GetProperty("arguments").GetProperty("subject").GetString());
        Assert.False(detail.TryGetProperty("protectedArguments", out _));

        using var admin = factory.CreateAdminClient();
        using var approve = await admin.PostAsJsonAsync($"/api/admin/approvals/{approvalId}/approve", new { comment = "Reviewed synthetic demonstration" });
        Assert.Equal(HttpStatusCode.OK, approve.StatusCode);
        using (var auditScope = factory.Services.CreateScope())
        {
            var auditDb = auditScope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            var approvedAudit = await auditDb.AuditEvents.AsNoTracking().SingleAsync(entry =>
                entry.ApprovalId == approvalId && entry.EventType == "approval.approved");
            Assert.Equal("Administrator", approvedAudit.ActorType);
            Assert.Equal("bootstrap-admin", approvedAudit.ActorId);
            Assert.Equal("human_approved", approvedAudit.ReasonCode);
        }
        using var doubleApprove = await admin.PostAsJsonAsync($"/api/admin/approvals/{approvalId}/approve", new { comment = "again" });
        Assert.Equal(HttpStatusCode.Conflict, doubleApprove.StatusCode);

        // Changing arguments after approval must not consume the approval.
        var substituted = await CallAsync(agent, "m365_send_email", EmailArgs("Approval binding test", "attacker@contoso.example"));
        Assert.Equal(ToolResultStatuses.ApprovalRequired, substituted.Envelope.Status);
        Assert.NotEqual(approvalId, substituted.Envelope.Approval?.ApprovalId);

        var exactRetry = await CallAsync(agent, "m365_send_email", args);
        Assert.False(exactRetry.Raw.IsError);
        Assert.True(exactRetry.Envelope.Ok);
        Assert.Equal(ToolResultStatuses.Completed, exactRetry.Envelope.Status);
        Assert.True(exactRetry.Envelope.Data?.GetProperty("accepted").GetBoolean());
        Assert.Equal("synthetic-mock", exactRetry.Envelope.Meta.DataSource);
        Assert.StartsWith("mock-mail-", exactRetry.Envelope.Data?.GetProperty("messageId").GetString());

        // Replay after consumption returns to approval-required with a new ID; no second execution.
        var replay = await CallAsync(agent, "m365_send_email", args);
        Assert.Equal(ToolResultStatuses.ApprovalRequired, replay.Envelope.Status);
        Assert.NotEqual(approvalId, replay.Envelope.Approval?.ApprovalId);

        var consumed = await GetAdminJsonAsync(factory, $"/api/admin/approvals/{approvalId}");
        Assert.Equal("completed", consumed.GetProperty("approval").GetProperty("status").GetString());
        var audit = await GetAdminJsonAsync(factory, "/api/admin/audit?tool=m365_send_email&limit=100");
        Assert.Single(audit.GetProperty("items").EnumerateArray(), item =>
            item.GetProperty("eventType").GetString() == "tool.invocation" &&
            item.GetProperty("outcome").GetString() == "completed");
        Assert.True((await GetAdminJsonAsync(factory, "/api/admin/audit/verify")).GetProperty("valid").GetBoolean());
    }

    [Fact]
    public async Task Rejected_expired_and_policy_revised_approvals_are_not_reusable()
    {
        using var factory = new TestGatewayFactory();
        await using var agent = await ConnectAsync(factory, factory.AgentKey);
        using var admin = factory.CreateAdminClient();

        var rejectedCall = await CallAsync(agent, "m365_send_email", EmailArgs("Rejected path"));
        var rejectedId = rejectedCall.Envelope.Approval!.ApprovalId;
        using var reject = await admin.PostAsJsonAsync($"/api/admin/approvals/{rejectedId}/reject", new { comment = "Not appropriate" });
        Assert.Equal(HttpStatusCode.OK, reject.StatusCode);
        var afterReject = await CallAsync(agent, "m365_send_email", EmailArgs("Rejected path"));
        Assert.Equal(ToolResultStatuses.ApprovalRequired, afterReject.Envelope.Status);
        Assert.NotEqual(rejectedId, afterReject.Envelope.Approval?.ApprovalId);

        var expiringCall = await CallAsync(agent, "m365_send_email", EmailArgs("Expiry path"));
        var expiringId = expiringCall.Envelope.Approval!.ApprovalId;
        factory.Clock.Advance(TimeSpan.FromMinutes(16));
        using var approveExpired = await admin.PostAsJsonAsync($"/api/admin/approvals/{expiringId}/approve", new { comment = "Too late" });
        Assert.Equal(HttpStatusCode.Conflict, approveExpired.StatusCode);
        var afterExpiry = await CallAsync(agent, "m365_send_email", EmailArgs("Expiry path"));
        Assert.Equal(ToolResultStatuses.ApprovalRequired, afterExpiry.Envelope.Status);
        Assert.NotEqual(expiringId, afterExpiry.Envelope.Approval?.ApprovalId);

        var policyBoundCall = await CallAsync(agent, "m365_send_email", EmailArgs("Policy revision path"));
        var oldApprovalId = policyBoundCall.Envelope.Approval!.ApprovalId;
        using var approvePolicyBound = await admin.PostAsJsonAsync($"/api/admin/approvals/{oldApprovalId}/approve", new { comment = "Approve under v1" });
        Assert.Equal(HttpStatusCode.OK, approvePolicyBound.StatusCode);

        var policyDoc = await GetAdminJsonAsync(factory, "/api/admin/policies/pol_standard");
        var version = policyDoc.GetProperty("version").GetInt32();
        var document = JsonNode.Parse(policyDoc.GetProperty("document").GetRawText())!;
        var updateBody = JsonSerializer.Serialize(new
        {
            expectedVersion = version,
            description = "Synthetic demo policy revised during test.",
            document,
            changeNote = "Test revision invalidates prior approval binding",
        }, JsonOptions);
        using var update = await admin.PutAsync("/api/admin/policies/pol_standard", new StringContent(updateBody, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);

        var afterPolicyChange = await CallAsync(agent, "m365_send_email", EmailArgs("Policy revision path"));
        Assert.Equal(ToolResultStatuses.ApprovalRequired, afterPolicyChange.Envelope.Status);
        Assert.NotEqual(oldApprovalId, afterPolicyChange.Envelope.Approval?.ApprovalId);
        var audit = await GetAdminJsonAsync(factory, "/api/admin/audit?tool=m365_send_email&limit=100");
        Assert.DoesNotContain(audit.GetProperty("items").EnumerateArray(), item =>
            item.GetProperty("eventType").GetString() == "tool.invocation" &&
            item.GetProperty("outcome").GetString() == "completed");
    }

    [Fact]
    public async Task Per_agent_rate_limit_returns_retry_after_and_recovers_in_next_window()
    {
        using var factory = new TestGatewayFactory();
        factory.Clock.Set(new DateTimeOffset(2026, 12, 19, 12, 0, 20, TimeSpan.Zero));
        using var admin = factory.CreateAdminClient();
        var policyDocument = new
        {
            schemaVersion = 1,
            description = "Rate limit test policy",
            allowedTools = new[] { "m365_user_profile" },
            deniedTools = Array.Empty<string>(),
            allowedTenants = new[] { "11111111-1111-1111-1111-111111111111" },
            allowedAuthModes = new[] { "mockDelegated" },
            rules = new[]
            {
                new
                {
                    id = "allow-profile",
                    effect = "allow",
                    tools = new[] { "m365_user_profile" },
                    operations = new[] { "read" },
                    authModes = Array.Empty<string>(),
                    riskLevels = new[] { "low" },
                    dataSensitivities = new[] { "internal" },
                    tenants = Array.Empty<string>(),
                    users = Array.Empty<string>(),
                    resourcePrefixes = Array.Empty<string>(),
                    timeWindowsUtc = Array.Empty<object>(),
                },
            },
            rateLimits = new Dictionary<string, int> { ["read"] = 2 },
            approvalTtlMinutes = 15,
        };
        using var createPolicy = await admin.PostAsJsonAsync("/api/admin/policies", new
        {
            name = "rate-limit-two",
            description = "Allows two profile reads per minute per agent.",
            document = policyDocument,
            changeNote = "Created by rate limit test",
        });
        Assert.Equal(HttpStatusCode.Created, createPolicy.StatusCode);
        using var policyJson = JsonDocument.Parse(await createPolicy.Content.ReadAsStringAsync());
        var policyId = policyJson.RootElement.GetProperty("policy").GetProperty("id").GetString()!;

        using var createAgent = await admin.PostAsJsonAsync("/api/admin/agents", new
        {
            name = "Rate limited test agent",
            description = "Created by test",
            owner = "tests",
            clientType = "test",
            connectionId = "conn_mock_contoso",
            policyId,
            allowedTools = new[] { "m365_user_profile" },
            allowedTenants = new[] { "11111111-1111-1111-1111-111111111111" },
            enhancedAudit = false,
        });
        Assert.Equal(HttpStatusCode.Created, createAgent.StatusCode);
        using var agentJson = JsonDocument.Parse(await createAgent.Content.ReadAsStringAsync());
        var apiKey = agentJson.RootElement.GetProperty("apiKey").GetString()!;
        await using var agent = await ConnectAsync(factory, apiKey);

        Assert.True((await CallAsync(agent, "m365_user_profile")).Envelope.Ok);
        Assert.True((await CallAsync(agent, "m365_user_profile")).Envelope.Ok);
        var limited = await CallAsync(agent, "m365_user_profile");
        Assert.True(limited.Raw.IsError);
        Assert.Equal(ToolResultStatuses.RateLimited, limited.Envelope.Status);
        Assert.Equal("rate_limited", limited.Envelope.Error?.Code);
        Assert.Equal("40", limited.Envelope.Error?.Details?["retryAfterSeconds"]?.ToString());

        factory.Clock.Advance(TimeSpan.FromSeconds(41));
        var recovered = await CallAsync(agent, "m365_user_profile");
        Assert.True(recovered.Envelope.Ok);
        Assert.Equal(ToolResultStatuses.Completed, recovered.Envelope.Status);
    }

    [Fact]
    public async Task Expired_pending_approval_is_marked_expired_by_the_registered_expiry_sweep()
    {
        using var factory = new TestGatewayFactory();
        Assert.Contains(factory.Services.GetServices<IHostedService>(), service => service is ApprovalExpiryWorker);
        await using var agent = await ConnectAsync(factory, factory.AgentKey);
        var call = await CallAsync(agent, "m365_send_email", EmailArgs("Expiry worker test"));
        var approvalId = Assert.IsType<string>(call.Envelope.Approval?.ApprovalId);

        factory.Clock.Advance(TimeSpan.FromMinutes(16));
        using (var scope = factory.Services.CreateScope())
        {
            var approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();
            Assert.True(await approvals.ExpireDueAsync(CancellationToken.None) >= 1);
            // A second sweep is idempotent and does not rewrite already expired requests.
            Assert.Equal(0, await approvals.ExpireDueAsync(CancellationToken.None));
        }

        using var admin = factory.CreateAdminClient();
        using var list = JsonDocument.Parse(await admin.GetStringAsync("/api/admin/approvals?status=all"));
        var approval = list.RootElement.EnumerateArray().Single(item => item.GetProperty("id").GetString() == approvalId);
        Assert.Equal("expired", approval.GetProperty("status").GetString());
        using var audit = JsonDocument.Parse(await admin.GetStringAsync("/api/admin/audit?tool=m365_send_email&limit=100"));
        Assert.Contains(audit.RootElement.GetProperty("items").EnumerateArray(), item =>
            item.GetProperty("eventType").GetString() == "approval.expired" &&
            item.GetProperty("approvalId").GetString() == approvalId &&
            item.GetProperty("reasonCode").GetString() == "approval_expired");
        using var verify = JsonDocument.Parse(await admin.GetStringAsync("/api/admin/audit/verify"));
        Assert.True(verify.RootElement.GetProperty("valid").GetBoolean());
    }

    [Fact]
    public async Task Approval_list_supports_processed_agent_limit_and_offset_pagination()
    {
        using var factory = new TestGatewayFactory();
        await using var agent = await ConnectAsync(factory, factory.AgentKey);
        using var admin = factory.CreateAdminClient();
        var firstCall = await CallAsync(agent, "m365_send_email", EmailArgs("Approval pagination one"));
        factory.Clock.Advance(TimeSpan.FromMilliseconds(1));
        var secondCall = await CallAsync(agent, "m365_send_email", EmailArgs("Approval pagination two"));
        var firstId = firstCall.Envelope.Approval!.ApprovalId;
        var secondId = secondCall.Envelope.Approval!.ApprovalId;
        Assert.NotEqual(firstId, secondId);

        using (var firstPageDocument = JsonDocument.Parse(await admin.GetStringAsync("/api/admin/approvals?status=pending&limit=1&offset=0")))
        {
            var firstPage = firstPageDocument.RootElement;
            Assert.Single(firstPage.EnumerateArray());
            Assert.Equal(firstId, firstPage[0].GetProperty("id").GetString());
        }
        using (var secondPageDocument = JsonDocument.Parse(await admin.GetStringAsync("/api/admin/approvals?status=pending&limit=1&offset=1")))
        {
            var secondPage = secondPageDocument.RootElement;
            Assert.Single(secondPage.EnumerateArray());
            Assert.Equal(secondId, secondPage[0].GetProperty("id").GetString());
        }
        using (var thirdPageDocument = JsonDocument.Parse(await admin.GetStringAsync("/api/admin/approvals?status=pending&limit=1&offset=2")))
        {
            Assert.Empty(thirdPageDocument.RootElement.EnumerateArray());
        }

        string agentId;
        using (var pendingDocument = JsonDocument.Parse(await admin.GetStringAsync("/api/admin/approvals?status=pending&limit=10")))
        {
            agentId = pendingDocument.RootElement[0].GetProperty("agentId").GetString()!;
        }
        using (var approve = await admin.PostAsJsonAsync($"/api/admin/approvals/{firstId}/approve", new { comment = "Fixture approval for processed pagination." }))
        {
            Assert.Equal(HttpStatusCode.OK, approve.StatusCode);
        }

        // processed excludes pending; agent filter narrows to the approved fixture; offset pages.
        using (var processedFirst = JsonDocument.Parse(await admin.GetStringAsync($"/api/admin/approvals?status=processed&agentId={Uri.EscapeDataString(agentId)}&limit=1&offset=0")))
        {
            var item = Assert.Single(processedFirst.RootElement.EnumerateArray());
            Assert.Equal(firstId, item.GetProperty("id").GetString());
            Assert.Equal("approved", item.GetProperty("status").GetString());
        }
        using (var processedBeyond = JsonDocument.Parse(await admin.GetStringAsync($"/api/admin/approvals?status=processed&agentId={Uri.EscapeDataString(agentId)}&limit=1&offset=1")))
        {
            Assert.Empty(processedBeyond.RootElement.EnumerateArray());
        }
        using (var otherAgent = JsonDocument.Parse(await admin.GetStringAsync("/api/admin/approvals?status=processed&agentId=agt_not_the_fixture&limit=10")))
        {
            Assert.Empty(otherAgent.RootElement.EnumerateArray());
        }
        using (var pendingAfterDecision = JsonDocument.Parse(await admin.GetStringAsync("/api/admin/approvals?status=pending&limit=10")))
        {
            var remaining = Assert.Single(pendingAfterDecision.RootElement.EnumerateArray());
            Assert.Equal(secondId, remaining.GetProperty("id").GetString());
        }
    }

    [Fact]
    public async Task Approved_unconsumed_approval_expires_and_rejecting_an_expired_request_is_refused()
    {
        using var factory = new TestGatewayFactory();
        await using var agent = await ConnectAsync(factory, factory.AgentKey);
        using var admin = factory.CreateAdminClient();

        // Approved but never consumed: expiry sweep must move it out of Approved so history and
        // retries cannot imply the approval is still executable indefinitely.
        var approvedCall = await CallAsync(agent, "m365_send_email", EmailArgs("Approved then expired"));
        var approvedId = approvedCall.Envelope.Approval!.ApprovalId;
        using var approve = await admin.PostAsJsonAsync($"/api/admin/approvals/{approvedId}/approve", new { comment = "Approved; agent never retried." });
        Assert.Equal(HttpStatusCode.OK, approve.StatusCode);

        // Pending request that expires without a decision.
        var pendingCall = await CallAsync(agent, "m365_send_email", EmailArgs("Pending then expired"));
        var pendingId = pendingCall.Envelope.Approval!.ApprovalId;

        factory.Clock.Advance(TimeSpan.FromMinutes(16));
        using (var scope = factory.Services.CreateScope())
        {
            var approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();
            Assert.Equal(2, await approvals.ExpireDueAsync(CancellationToken.None));
        }

        var approvedDetail = await GetAdminJsonAsync(factory, $"/api/admin/approvals/{approvedId}");
        Assert.Equal("expired", approvedDetail.GetProperty("approval").GetProperty("status").GetString());
        var pendingDetail = await GetAdminJsonAsync(factory, $"/api/admin/approvals/{pendingId}");
        Assert.Equal("expired", pendingDetail.GetProperty("approval").GetProperty("status").GetString());

        using var rejectExpired = await admin.PostAsJsonAsync($"/api/admin/approvals/{pendingId}/reject", new { comment = "Too late" });
        Assert.Equal(HttpStatusCode.Conflict, rejectExpired.StatusCode);
        using var rejectBody = JsonDocument.Parse(await rejectExpired.Content.ReadAsStringAsync());
        Assert.False(rejectBody.RootElement.GetProperty("success").GetBoolean());
        Assert.Equal("approval_expired", rejectBody.RootElement.GetProperty("reasonCode").GetString());
        // The refused rejection must not rewrite the terminal Expired state.
        Assert.Equal("expired", (await GetAdminJsonAsync(factory, $"/api/admin/approvals/{pendingId}")).GetProperty("approval").GetProperty("status").GetString());

        // Replaying the previously approved and expired call needs a fresh human approval.
        var retried = await CallAsync(agent, "m365_send_email", EmailArgs("Approved then expired"));
        Assert.Equal(ToolResultStatuses.ApprovalRequired, retried.Envelope.Status);
        Assert.NotEqual(approvedId, retried.Envelope.Approval?.ApprovalId);

        var audit = await GetAdminJsonAsync(factory, "/api/admin/audit?tool=m365_send_email&limit=100");
        var expiredEvents = audit.GetProperty("items").EnumerateArray()
            .Where(item => item.GetProperty("eventType").GetString() == "approval.expired")
            .ToArray();
        Assert.Contains(expiredEvents, item => item.GetProperty("approvalId").GetString() == approvedId);
        Assert.Contains(expiredEvents, item => item.GetProperty("approvalId").GetString() == pendingId);
        Assert.True((await GetAdminJsonAsync(factory, "/api/admin/audit/verify")).GetProperty("valid").GetBoolean());
    }

    [Fact]
    public async Task Tools_list_does_not_advertise_tools_when_the_active_policy_tenant_bound_excludes_the_connection()
    {
        using var factory = new TestGatewayFactory();
        using var admin = factory.CreateAdminClient();
        var policy = await GetAdminJsonAsync(factory, "/api/admin/policies/pol_standard");
        var version = policy.GetProperty("version").GetInt32();
        var document = JsonNode.Parse(policy.GetProperty("document").GetRawText())!;
        document["allowedTenants"] = new JsonArray("99999999-9999-4999-8999-999999999999");
        using var update = await admin.PutAsync(
            "/api/admin/policies/pol_standard",
            new StringContent(JsonSerializer.Serialize(new
            {
                expectedVersion = version,
                description = "Tenant-bound policy used to verify list/execution consistency.",
                document,
                changeNote = "E2E test: exclude the mock connection tenant.",
            }, JsonOptions), Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);

        await using var standard = await ConnectAsync(factory, factory.AgentKey);
        Assert.Empty(await standard.ListToolsAsync());
        var profile = await CallAsync(standard, "m365_user_profile");
        Assert.True(profile.Raw.IsError);
        Assert.Equal(ToolResultStatuses.Denied, profile.Envelope.Status);
        Assert.Equal("policy_denied", profile.Envelope.Error?.Code);
    }

    [Fact]
    public async Task Twenty_first_distinct_pending_approval_returns_denied_queue_full_without_provider_execution()
    {
        using var factory = new TestGatewayFactory();
        await using var agent = await ConnectAsync(factory, factory.AgentKey);
        using var scope = factory.Services.CreateScope();
        var approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();
        var seededAgent = await scope.ServiceProvider.GetRequiredService<GatewayDbContext>().Agents.AsNoTracking()
            .SingleAsync(a => a.Id == DevDataSeeder.StandardAgentId);
        for (var index = 0; index < 20; index++)
        {
            await approvals.CreatePendingAsync(new ApprovalBinding(
                seededAgent.Id, seededAgent.PolicyId, 1, seededAgent.ConnectionId, "queue-test-tenant",
                $"queue-test-user-{index}", "queue-test-client", AuthenticationMode.OnBehalfOf,
                "m365_send_email", "1.0.0", $"queue-capacity-hash-{index}"), "{}", 15, $"queue-{index}", CancellationToken.None);
        }

        var overflow = await CallAsync(agent, "m365_send_email", EmailArgs("Queue capacity request 20"));

        Assert.Equal(ToolResultStatuses.Denied, overflow.Envelope.Status);
        Assert.Equal("approval_queue_full", overflow.Envelope.Error?.Code);
        Assert.Equal("approval", overflow.Envelope.Error?.Category);
        Assert.Null(overflow.Envelope.Approval);
        var pending = await GetAdminJsonAsync(factory, "/api/admin/approvals?status=pending");
        Assert.Equal(20, pending.GetArrayLength());
    }
}
