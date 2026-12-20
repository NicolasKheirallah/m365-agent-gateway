using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Approvals;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Notifications;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// Outbound approval notifications (AGW-APR-004). Off by default. When enabled, one signed HTTPS POST per new
/// approval request carries only the approval id, tool, agent, risk, expiry and console link. Delivery never blocks
/// or fails a tool call, retries are bounded, redirects are not followed, and private destinations are refused.
/// </summary>
public sealed class ApprovalWebhookTests
{
    private const string WebhookUrl = "https://hooks.example.test/gateway-approvals";
    private const string Secret = "approval-webhook-test-secret-0123456789";
    private const string RecipientMarker = "recipient-marker@example.test";
    private const string ArgumentMarker = "argument-marker-7731";
    private const string ArgumentsJson = "{\"to\":\"" + RecipientMarker + "\",\"body\":\"" + ArgumentMarker + "\"}";

    private sealed record CapturedRequest(string Method, Uri Uri, IReadOnlyDictionary<string, string> Headers, byte[] Body);

    /// <summary>Answers each attempt with the response chosen by its zero-based index. Records every request.</summary>
    private sealed class ScriptedWebhookHandler(Func<int, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        private readonly ConcurrentQueue<CapturedRequest> _requests = new();

        public IReadOnlyList<CapturedRequest> Requests => _requests.ToArray();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            byte[] body = request.Content is null ? Array.Empty<byte>() : await request.Content.ReadAsByteArrayAsync(cancellationToken);
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, values) in request.Headers) headers[name] = string.Join(",", values);
            if (request.Content is not null)
            {
                foreach (var (name, values) in request.Content.Headers) headers[name] = string.Join(",", values);
            }
            var index = _requests.Count;
            _requests.Enqueue(new CapturedRequest(request.Method.Method, request.RequestUri!, headers, body));
            return await respond(index, cancellationToken);
        }
    }

    private static Task<HttpResponseMessage> Status(HttpStatusCode code) => Task.FromResult(new HttpResponseMessage(code));

    private static TestGatewayFactory CreateFactory(ScriptedWebhookHandler handler, Dictionary<string, string?>? webhook = null)
    {
        var config = new Dictionary<string, string?>
        {
            ["Gateway:ApprovalWebhook:Enabled"] = "true",
            ["Gateway:ApprovalWebhook:Url"] = WebhookUrl,
            ["Gateway:ApprovalWebhook:Secret"] = Secret,
        };
        foreach (var (key, value) in webhook ?? new Dictionary<string, string?>()) config[key] = value;
        return new TestGatewayFactory(
            services => services.AddHttpClient(ApprovalWebhookSender.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => handler),
            config);
    }

    private static async Task<(string Id, string AgentName)> CreatePendingAsync(
        IServiceProvider services, string suffix, string arguments, ToolRisk risk = ToolRisk.High)
    {
        var db = services.GetRequiredService<GatewayDbContext>();
        var approvals = services.GetRequiredService<ApprovalService>();
        var agent = await db.Agents.AsNoTracking().FirstAsync();
        var binding = new ApprovalBinding(
            agent.Id, agent.PolicyId, 1, agent.ConnectionId, "tenant-webhook", "webhook-user-" + suffix,
            "webhook-client", AuthenticationMode.OnBehalfOf, "m365_send_email", "1.0.0", "webhook-hash-" + suffix);
        var pending = await approvals.CreatePendingAsync(binding, arguments, 15, "webhook-create-" + suffix, CancellationToken.None, risk);
        return (pending.Id, agent.Name);
    }

    private static async Task<IReadOnlyList<CapturedRequest>> WaitForRequestsAsync(ScriptedWebhookHandler handler, int count)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (handler.Requests.Count < count && DateTime.UtcNow < deadline) await Task.Delay(25);
        return handler.Requests;
    }

    private static async Task<ApprovalWebhookSnapshot> WaitForSnapshotAsync(TestGatewayFactory factory, Func<ApprovalWebhookSnapshot, bool> until)
    {
        var queue = factory.Services.GetRequiredService<ApprovalNotificationQueue>();
        var deadline = DateTime.UtcNow.AddSeconds(15);
        var snapshot = queue.Snapshot();
        while (!until(snapshot) && DateTime.UtcNow < deadline)
        {
            await Task.Delay(25);
            snapshot = queue.Snapshot();
        }
        return snapshot;
    }

    private static IEnumerable<Exception> Chain(Exception? exception)
    {
        for (var current = exception; current is not null; current = current.InnerException) yield return current;
    }

    [Fact]
    [Trait("Category", "Security")]
    public async Task Disabled_by_default_no_notification_is_sent_and_nothing_is_queued()
    {
        using var handler = new ScriptedWebhookHandler((_, _) => Status(HttpStatusCode.OK));
        using var factory = new TestGatewayFactory(
            services => services.AddHttpClient(ApprovalWebhookSender.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => handler));

        using (var scope = factory.Services.CreateScope())
        {
            await CreatePendingAsync(scope.ServiceProvider, "default-off", ArgumentsJson);
        }
        await Task.Delay(300);

        Assert.Empty(handler.Requests);
        var snapshot = factory.Services.GetRequiredService<ApprovalNotificationQueue>().Snapshot();
        Assert.False(snapshot.Enabled);
        Assert.Equal(0, snapshot.Queued);
        Assert.Equal(0, snapshot.Delivered);
        Assert.Equal(0, snapshot.Failed);
    }

    [Fact]
    [Trait("Category", "Security")]
    public async Task Enabled_posts_one_generic_json_payload_with_only_the_allowed_fields()
    {
        using var handler = new ScriptedWebhookHandler((_, _) => Status(HttpStatusCode.OK));
        using var factory = CreateFactory(handler);
        using var scope = factory.Services.CreateScope();

        var (id, agentName) = await CreatePendingAsync(scope.ServiceProvider, "generic", ArgumentsJson, ToolRisk.High);
        var requests = await WaitForRequestsAsync(handler, 1);

        var request = Assert.Single(requests);
        Assert.Equal("POST", request.Method);
        Assert.Equal(WebhookUrl, request.Uri.ToString());
        Assert.StartsWith("application/json", request.Headers["Content-Type"], StringComparison.Ordinal);
        var body = Encoding.UTF8.GetString(request.Body);
        Assert.DoesNotContain(RecipientMarker, body, StringComparison.Ordinal);
        Assert.DoesNotContain(ArgumentMarker, body, StringComparison.Ordinal);

        using var json = JsonDocument.Parse(request.Body);
        var root = json.RootElement;
        var names = root.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "agentName", "approvalId", "consoleUrl", "event", "expiresAt", "risk", "toolName" }, names);
        Assert.Equal("approval.requested", root.GetProperty("event").GetString());
        Assert.Equal(id, root.GetProperty("approvalId").GetString());
        Assert.Equal("m365_send_email", root.GetProperty("toolName").GetString());
        Assert.Equal(agentName, root.GetProperty("agentName").GetString());
        Assert.Equal("high", root.GetProperty("risk").GetString());
        Assert.EndsWith("/admin/approvals", root.GetProperty("consoleUrl").GetString()!, StringComparison.Ordinal);
        Assert.True(DateTimeOffset.TryParse(root.GetProperty("expiresAt").GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out _));
    }

    [Fact]
    [Trait("Category", "Security")]
    public async Task Two_approver_requests_name_the_required_approval_count_without_changing_the_default_payload()
    {
        using var handler = new ScriptedWebhookHandler((_, _) => Status(HttpStatusCode.OK));
        using var factory = CreateFactory(handler, new Dictionary<string, string?> { ["Gateway:Approvals:TwoApprover:Enabled"] = "true" });
        using var scope = factory.Services.CreateScope();

        await CreatePendingAsync(scope.ServiceProvider, "two-approver-webhook", ArgumentsJson, ToolRisk.High);
        var request = Assert.Single(await WaitForRequestsAsync(handler, 1));

        using var json = JsonDocument.Parse(request.Body);
        Assert.Equal(2, json.RootElement.GetProperty("requiredApprovals").GetInt32());
        Assert.Equal("approval.requested", json.RootElement.GetProperty("event").GetString());
    }

    [Fact]
    [Trait("Category", "Security")]
    public async Task Each_request_is_signed_with_hmac_sha256_over_timestamp_dot_body()
    {
        using var handler = new ScriptedWebhookHandler((_, _) => Status(HttpStatusCode.OK));
        using var factory = CreateFactory(handler);
        using var scope = factory.Services.CreateScope();
        await CreatePendingAsync(scope.ServiceProvider, "signature", ArgumentsJson);

        var request = Assert.Single(await WaitForRequestsAsync(handler, 1));

        Assert.Equal("approval.requested", request.Headers["X-Gateway-Event"]);
        Assert.True(Guid.TryParse(request.Headers["X-Gateway-Delivery"], out _));
        var timestamp = factory.Clock.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        Assert.Equal(timestamp, request.Headers["X-Gateway-Timestamp"]);
        byte[] message = [.. Encoding.UTF8.GetBytes(timestamp + "."), .. request.Body];
        var expected = "sha256=" + Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(Secret), message));
        Assert.Equal(expected, request.Headers["X-Gateway-Signature"]);
        Assert.Equal(expected, ApprovalWebhookPayload.Signature(Secret, timestamp, request.Body));
    }

    [Fact]
    [Trait("Category", "Security")]
    public async Task Teams_workflow_format_is_an_adaptive_card_envelope_with_the_same_fields_only()
    {
        using var handler = new ScriptedWebhookHandler((_, _) => Status(HttpStatusCode.OK));
        using var factory = CreateFactory(handler, new Dictionary<string, string?> { ["Gateway:ApprovalWebhook:Format"] = "teamsWorkflow" });
        using var scope = factory.Services.CreateScope();
        var (id, _) = await CreatePendingAsync(scope.ServiceProvider, "teams", ArgumentsJson);

        var request = Assert.Single(await WaitForRequestsAsync(handler, 1));
        var body = Encoding.UTF8.GetString(request.Body);
        Assert.DoesNotContain(RecipientMarker, body, StringComparison.Ordinal);
        Assert.DoesNotContain(ArgumentMarker, body, StringComparison.Ordinal);
        Assert.Contains(id, body, StringComparison.Ordinal);

        using var json = JsonDocument.Parse(request.Body);
        var root = json.RootElement;
        Assert.Equal("message", root.GetProperty("type").GetString());
        var attachment = root.GetProperty("attachments")[0];
        Assert.Equal("application/vnd.microsoft.card.adaptive", attachment.GetProperty("contentType").GetString());
        var card = attachment.GetProperty("content");
        Assert.Equal("AdaptiveCard", card.GetProperty("type").GetString());
        Assert.Equal("http://adaptivecards.io/schemas/adaptive-card.json", card.GetProperty("$schema").GetString());
    }

    [Fact]
    [Trait("Category", "Security")]
    public async Task Transient_failures_are_retried_and_the_same_delivery_id_is_reused()
    {
        using var handler = new ScriptedWebhookHandler((index, _) => Status(index < 2 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK));
        using var factory = CreateFactory(handler);
        using var scope = factory.Services.CreateScope();
        await CreatePendingAsync(scope.ServiceProvider, "retry", ArgumentsJson);

        var snapshot = await WaitForSnapshotAsync(factory, s => s.Delivered + s.Failed > 0);

        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal(1, snapshot.Delivered);
        Assert.Equal(0, snapshot.Failed);
        var deliveryIds = handler.Requests.Select(r => r.Headers["X-Gateway-Delivery"]).Distinct().ToArray();
        Assert.Single(deliveryIds);
    }

    [Fact]
    [Trait("Category", "Security")]
    public async Task Exhausted_retries_are_counted_and_visible_in_diagnostics_without_the_url_or_secret()
    {
        using var handler = new ScriptedWebhookHandler((_, _) => Status(HttpStatusCode.InternalServerError));
        using var factory = CreateFactory(handler, new Dictionary<string, string?> { ["Gateway:ApprovalWebhook:MaxAttempts"] = "2" });
        using var scope = factory.Services.CreateScope();
        await CreatePendingAsync(scope.ServiceProvider, "exhausted", ArgumentsJson);

        var snapshot = await WaitForSnapshotAsync(factory, s => s.Failed > 0);

        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal(1, snapshot.Failed);
        Assert.Equal("http_status", snapshot.LastFailureCategory);
        Assert.Equal(500, snapshot.LastFailureStatus);
        Assert.NotNull(snapshot.LastFailureAt);

        using var admin = factory.CreateAdminClient();
        var diagnostics = await admin.GetStringAsync("/api/admin/diagnostics");
        using var json = JsonDocument.Parse(diagnostics);
        var webhook = json.RootElement.GetProperty("approvalWebhook");
        Assert.True(webhook.GetProperty("enabled").GetBoolean());
        Assert.Equal(1, webhook.GetProperty("failed").GetInt64());
        Assert.Equal("http_status", webhook.GetProperty("lastFailureCategory").GetString());
        Assert.DoesNotContain("hooks.example.test", diagnostics, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, diagnostics, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Category", "Security")]
    public async Task A_redirect_is_not_followed_and_is_not_retried()
    {
        using var handler = new ScriptedWebhookHandler((_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Redirect);
            response.Headers.Location = new Uri("https://other.example.test/elsewhere");
            return Task.FromResult(response);
        });
        using var factory = CreateFactory(handler);
        using var scope = factory.Services.CreateScope();
        await CreatePendingAsync(scope.ServiceProvider, "redirect", ArgumentsJson);

        var snapshot = await WaitForSnapshotAsync(factory, s => s.Failed > 0);

        Assert.Single(handler.Requests);
        Assert.Equal(302, snapshot.LastFailureStatus);
        Assert.Equal(0, snapshot.Delivered);
    }

    [Fact]
    [Trait("Category", "Security")]
    public async Task A_slow_or_full_webhook_never_blocks_or_fails_the_approval_request()
    {
        using var handler = new ScriptedWebhookHandler(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        using var factory = CreateFactory(handler, new Dictionary<string, string?> { ["Gateway:ApprovalWebhook:QueueCapacity"] = "1" });
        var started = DateTime.UtcNow;

        for (var i = 0; i < 4; i++)
        {
            using var scope = factory.Services.CreateScope();
            var (id, _) = await CreatePendingAsync(scope.ServiceProvider, "full-" + i, ArgumentsJson.Replace(ArgumentMarker, "item-" + i, StringComparison.Ordinal));
            Assert.False(string.IsNullOrWhiteSpace(id));
        }

        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(10), "Approval creation waited for the webhook.");
        var snapshot = factory.Services.GetRequiredService<ApprovalNotificationQueue>().Snapshot();
        Assert.True(snapshot.Dropped >= 1, "A full queue must drop and count the notification instead of blocking.");
    }

    [Fact]
    [Trait("Category", "Security")]
    public async Task A_reused_pending_approval_is_notified_only_once()
    {
        using var handler = new ScriptedWebhookHandler((_, _) => Status(HttpStatusCode.OK));
        using var factory = CreateFactory(handler);
        using var scope = factory.Services.CreateScope();

        await CreatePendingAsync(scope.ServiceProvider, "reuse", ArgumentsJson);
        await CreatePendingAsync(scope.ServiceProvider, "reuse", ArgumentsJson);
        await WaitForRequestsAsync(handler, 1);
        await Task.Delay(300);

        Assert.Single(handler.Requests);
    }

    [Fact]
    [Trait("Category", "Security")]
    public void The_production_handler_never_follows_redirects_or_uses_a_proxy()
    {
        // A proxy would make the connection go to the proxy address, which is not the destination the policy checked.
        using var handler = WebhookAddressPolicy.CreateHandler(allowPrivate: false);
        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseProxy);
    }

    [Fact]
    [Trait("Category", "Security")]
    public async Task The_production_handler_refuses_a_loopback_destination_before_connecting()
    {
        using var handler = WebhookAddressPolicy.CreateHandler(allowPrivate: false);
        using var client = new HttpClient(handler);

        var exception = await Assert.ThrowsAnyAsync<HttpRequestException>(() => client.GetAsync("https://localhost:9/gateway"));

        Assert.Contains(Chain(exception), e => e is WebhookAddressRefusedException);
    }

    [Theory]
    [Trait("Category", "Security")]
    [InlineData("127.0.0.1", false, false)]
    [InlineData("10.1.2.3", false, false)]
    [InlineData("172.16.5.5", false, false)]
    [InlineData("192.168.1.1", false, false)]
    [InlineData("169.254.169.254", false, false)]
    [InlineData("100.64.0.1", false, false)]
    [InlineData("0.0.0.0", false, false)]
    [InlineData("224.0.0.1", false, false)]
    [InlineData("::1", false, false)]
    [InlineData("fe80::1", false, false)]
    [InlineData("fd00::1", false, false)]
    [InlineData("::ffff:10.0.0.1", false, false)]
    [InlineData("8.8.8.8", false, true)]
    [InlineData("2606:4700:4700::1111", false, true)]
    [InlineData("127.0.0.1", true, true)]
    [InlineData("10.1.2.3", true, true)]
    [InlineData("169.254.169.254", true, true)]
    [InlineData("::1", true, true)]
    [InlineData("0.0.0.0", true, false)]
    [InlineData("224.0.0.1", true, false)]
    [InlineData("8.8.8.8", true, true)]
    public void Address_policy_refuses_reserved_and_private_destinations_unless_allowed(string address, bool allowPrivate, bool expected)
    {
        Assert.Equal(expected, WebhookAddressPolicy.IsAllowed(IPAddress.Parse(address), allowPrivate));
    }

    [Fact]
    [Trait("Category", "Security")]
    public async Task Names_that_resolve_to_private_addresses_are_refused_unless_allowed()
    {
        await Assert.ThrowsAsync<WebhookAddressRefusedException>(() =>
            WebhookAddressPolicy.ResolveAllowedAsync("localhost", allowPrivate: false, CancellationToken.None));
        var allowed = await WebhookAddressPolicy.ResolveAllowedAsync("localhost", allowPrivate: true, CancellationToken.None);
        Assert.NotEmpty(allowed);
    }

    // AGW-APR-007. Escalation is a notification through the same webhook, sent at most once per pending request after a
    // configured interval. It changes nothing about the request: its status, approvers, approval count and decision rules
    // are the same before and after, and nothing is delegated.

    private const string EscalateAfterKey = "Gateway:ApprovalWebhook:EscalateAfterMinutes";

    [Fact]
    [Trait("Category", "Security")]
    public async Task Escalation_is_off_unless_an_interval_is_configured()
    {
        using var handler = new ScriptedWebhookHandler((_, _) => Status(HttpStatusCode.OK));
        using var factory = CreateFactory(handler);
        using var scope = factory.Services.CreateScope();
        var (id, _) = await CreatePendingAsync(scope.ServiceProvider, "escalate-off", ArgumentsJson);
        factory.Clock.Advance(TimeSpan.FromMinutes(14));

        var approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();
        Assert.Equal(0, await approvals.EscalateDueAsync(CancellationToken.None));
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        Assert.Null((await db.Approvals.AsNoTracking().FirstAsync(a => a.Id == id)).EscalatedAt);
    }

    [Fact]
    [Trait("Category", "Security")]
    public async Task A_pending_request_escalates_once_after_its_interval_with_the_escalated_event()
    {
        using var handler = new ScriptedWebhookHandler((_, _) => Status(HttpStatusCode.OK));
        using var factory = CreateFactory(handler, new Dictionary<string, string?> { [EscalateAfterKey] = "10" });
        using var scope = factory.Services.CreateScope();
        var (id, _) = await CreatePendingAsync(scope.ServiceProvider, "escalate-once", ArgumentsJson);
        var approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();

        factory.Clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(0, await approvals.EscalateDueAsync(CancellationToken.None));

        factory.Clock.Advance(TimeSpan.FromMinutes(6));
        Assert.Equal(1, await approvals.EscalateDueAsync(CancellationToken.None));
        Assert.Equal(0, await approvals.EscalateDueAsync(CancellationToken.None));

        await WaitForRequestsAsync(handler, 2);
        await Task.Delay(300);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal("approval.requested", handler.Requests[0].Headers["X-Gateway-Event"]);
        Assert.Equal("approval.escalated", handler.Requests[1].Headers["X-Gateway-Event"]);
        var body = JsonDocument.Parse(handler.Requests[1].Body).RootElement;
        Assert.Equal("approval.escalated", body.GetProperty("event").GetString());
        Assert.Equal(id, body.GetProperty("approvalId").GetString());
    }

    [Fact]
    [Trait("Category", "Security")]
    public async Task A_request_past_its_expiry_is_not_escalated()
    {
        using var handler = new ScriptedWebhookHandler((_, _) => Status(HttpStatusCode.OK));
        using var factory = CreateFactory(handler, new Dictionary<string, string?> { [EscalateAfterKey] = "10" });
        using var scope = factory.Services.CreateScope();
        await CreatePendingAsync(scope.ServiceProvider, "escalate-expired", ArgumentsJson);
        factory.Clock.Advance(TimeSpan.FromMinutes(16));

        var approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();
        Assert.Equal(0, await approvals.EscalateDueAsync(CancellationToken.None));
    }

    [Fact]
    [Trait("Category", "Security")]
    public async Task Escalation_changes_no_status_approver_or_decision_rule()
    {
        using var handler = new ScriptedWebhookHandler((_, _) => Status(HttpStatusCode.OK));
        using var factory = CreateFactory(handler, new Dictionary<string, string?> { [EscalateAfterKey] = "10" });
        using var scope = factory.Services.CreateScope();
        var (id, _) = await CreatePendingAsync(scope.ServiceProvider, "escalate-decision", ArgumentsJson);
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();
        var before = await db.Approvals.AsNoTracking().FirstAsync(a => a.Id == id);

        factory.Clock.Advance(TimeSpan.FromMinutes(11));
        Assert.Equal(1, await approvals.EscalateDueAsync(CancellationToken.None));

        var after = await db.Approvals.AsNoTracking().FirstAsync(a => a.Id == id);
        Assert.NotNull(after.EscalatedAt);
        Assert.Equal(before.Status, after.Status);
        Assert.Equal(before.RequiredApprovals, after.RequiredApprovals);
        Assert.Equal(before.FirstApprovedBy, after.FirstApprovedBy);
        Assert.Equal(before.DecidedAt, after.DecidedAt);
        Assert.Equal(before.DecidedBy, after.DecidedBy);
        Assert.True(await db.AuditEvents.AnyAsync(e => e.EventType == "approval.escalated"));

        // The ordinary decision path still decides the request. Escalation neither adds an approver nor removes a check.
        var decided = await approvals.ApproveAsync(id, "escalation-approver-admin", null, "escalation-decide", CancellationToken.None);
        Assert.True(decided.Success, decided.ReasonCode);
    }

    [Fact]
    public void Escalated_body_has_the_requested_fields_and_only_the_event_differs()
    {
        var requested = new ApprovalNotification(
            "approval-escalation-body", "m365_send_email", "Escalation agent", "high",
            DateTimeOffset.Parse("2027-01-01T00:00:00Z", CultureInfo.InvariantCulture),
            "https://gateway.example.test/admin/approvals");
        var escalated = requested with { Kind = ApprovalNotificationKind.Escalated };

        var requestedBody = JsonNode.Parse(ApprovalWebhookPayload.Build(requested, ApprovalWebhookSettings.GenericFormat))!.AsObject();
        var escalatedBody = JsonNode.Parse(ApprovalWebhookPayload.Build(escalated, ApprovalWebhookSettings.GenericFormat))!.AsObject();

        Assert.Equal("approval.requested", requestedBody["event"]!.GetValue<string>());
        Assert.Equal("approval.escalated", escalatedBody["event"]!.GetValue<string>());
        Assert.Equal(
            requestedBody.Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal),
            escalatedBody.Select(p => p.Key).OrderBy(k => k, StringComparer.Ordinal));
    }

    [Fact]
    public void Escalated_teams_card_says_the_request_is_still_pending()
    {
        var escalated = new ApprovalNotification(
            "approval-escalation-card", "m365_send_email", "Escalation agent", "high",
            DateTimeOffset.Parse("2027-01-01T00:00:00Z", CultureInfo.InvariantCulture),
            "https://gateway.example.test/admin/approvals",
            1,
            ApprovalNotificationKind.Escalated);

        var text = Encoding.UTF8.GetString(ApprovalWebhookPayload.Build(escalated, ApprovalWebhookSettings.TeamsWorkflowFormat));
        Assert.Contains("Approval still pending: m365_send_email", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Approval requested:", text, StringComparison.Ordinal);
    }
}
