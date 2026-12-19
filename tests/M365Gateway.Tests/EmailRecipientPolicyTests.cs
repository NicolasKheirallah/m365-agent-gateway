using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Approvals;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Security;
using M365Gateway.Tests.TestSupport;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace M365Gateway.Tests;

[Trait("Category", "Security")]
public sealed class EmailRecipientPolicyTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static async Task<(McpClient Client, HttpClient Http)> ConnectAsync(TestGatewayFactory factory)
    {
        var http = factory.CreateClient();
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri("http://localhost/mcp"),
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {factory.AgentKey}" },
        }, http);
        return (await McpClient.CreateAsync(transport), http);
    }

    private static Dictionary<string, object?> EmailArgs(string to) => new()
    {
        ["to"] = new[] { to },
        ["subject"] = "Recipient policy fixture",
        ["body_text"] = "Synthetic policy test message. No email is sent.",
    };

    private static ToolResultEnvelope Envelope(CallToolResult raw)
    {
        var text = string.Join("", raw.Content.OfType<TextContentBlock>().Select(block => block.Text));
        return JsonSerializer.Deserialize<ToolResultEnvelope>(text, JsonOptions)
               ?? throw new InvalidOperationException("Missing gateway envelope.");
    }

    [Fact]
    public async Task Configured_recipient_allowlist_denies_external_before_approval_and_allows_exact_domain()
    {
        using var factory = new TestGatewayFactory(extraConfig: new Dictionary<string, string?>
        {
            ["Gateway:Email:AllowedRecipientDomains:0"] = "contoso.example",
        });
        var (client, http) = await ConnectAsync(factory);
        await using var _ = client;
        using var __ = http;

        var deniedRaw = await client.CallToolAsync("m365_send_email", EmailArgs("recipient@external.example"));
        Assert.True(deniedRaw.IsError);
        var denied = Envelope(deniedRaw);
        Assert.Equal(ToolResultStatuses.Denied, denied.Status);
        Assert.Equal("recipient_domain_not_allowed", denied.Error?.Code);
        Assert.Equal("policy", denied.Error?.Category);
        Assert.Null(denied.Approval);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            Assert.False(await db.Approvals.AsNoTracking().AnyAsync());
            Assert.True(await db.AuditEvents.AsNoTracking().AnyAsync(entry =>
                entry.EventType == "tool.invocation" &&
                entry.ToolName == "m365_send_email" &&
                entry.PolicyDecision == "deny" &&
                entry.ReasonCode == "recipient_domain_not_allowed"));
        }

        var allowedRaw = await client.CallToolAsync("m365_send_email", EmailArgs("recipient@CONTOSO.EXAMPLE"));
        Assert.False(allowedRaw.IsError);
        var allowed = Envelope(allowedRaw);
        Assert.Equal(ToolResultStatuses.ApprovalRequired, allowed.Status);
        Assert.NotNull(allowed.Approval);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            Assert.Equal(1, await db.Approvals.AsNoTracking().CountAsync());
        }

        // Even a preexisting approved binding for a now-disallowed recipient cannot execute through the guard.
        var externalArgs = EmailArgs("recipient@external.example");
        var canonical = ApprovalCanonicalizer.Canonicalize(JsonSerializer.SerializeToElement(externalArgs));
        string approvedExternalId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            var approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();
            var template = await db.Approvals.AsNoTracking().SingleAsync();
            var pending = await approvals.CreatePendingAsync(new ApprovalBinding(
                template.AgentId, template.PolicyId, template.PolicyVersion, template.ConnectionId,
                template.TenantId, template.UserObjectId, template.ClientAppId, template.AuthenticationMode,
                template.ToolName, template.ToolVersion, canonical.Hash), canonical.Json, 15,
                "email-guard-fixture", CancellationToken.None);
            var approved = await approvals.ApproveAsync(pending.Id, "different-fixture-approver",
                "Seed approval for guard regression", "email-guard-fixture", CancellationToken.None);
            Assert.True(approved.Success);
            approvedExternalId = pending.Id;
        }
        var guardedRaw = await client.CallToolAsync("m365_send_email", externalArgs);
        Assert.True(guardedRaw.IsError);
        Assert.Equal("recipient_domain_not_allowed", Envelope(guardedRaw).Error?.Code);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            var held = await db.Approvals.AsNoTracking().SingleAsync(a => a.Id == approvedExternalId);
            Assert.Equal(ApprovalStatus.Approved, held.Status);
            Assert.Null(held.ConsumedAt);
        }
    }

    [Fact]
    public async Task Default_empty_recipient_allowlist_keeps_external_allowed_and_invalid_domains_fail_startup()
    {
        using (var factory = new TestGatewayFactory())
        {
            var (client, http) = await ConnectAsync(factory);
            await using var _ = client;
            using var __ = http;
            var raw = await client.CallToolAsync("m365_send_email", EmailArgs("recipient@external.example"));
            Assert.False(raw.IsError);
            Assert.Equal(ToolResultStatuses.ApprovalRequired, Envelope(raw).Status);
        }

        foreach (var invalid in new[]
        {
            " contoso.com", "contoso.com ", "Contoso.COM", "-bad.com", "bad-.com",
            ".bad.com", "bad.com.", "bad..com", "localhost", "bad_domain.com",
        })
        {
            await using var factory = new TestGatewayFactory(extraConfig: new Dictionary<string, string?>
            {
                ["Gateway:Email:AllowedRecipientDomains:0"] = invalid,
            });
            var error = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
            Assert.Contains("AllowedRecipientDomains", error.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Recipient_helper_fails_closed_on_malformed_multiple_at_whitespace_and_trailing_dot()
    {
        string[] allowed = ["contoso.example"];
        static JsonElement Args(params string[] recipients) =>
            JsonSerializer.SerializeToElement(new { to = recipients });

        Assert.True(EmailRecipientPolicy.AllRecipientsAllowed(Args("a@contoso.example", "B@CONTOSO.EXAMPLE"), allowed));
        Assert.True(EmailRecipientPolicy.AllRecipientsAllowed(Args("external@elsewhere.example"), []));
        Assert.False(EmailRecipientPolicy.AllRecipientsAllowed(Args("a@b@contoso.example"), allowed));
        Assert.False(EmailRecipientPolicy.AllRecipientsAllowed(Args("a @contoso.example"), allowed));
        Assert.False(EmailRecipientPolicy.AllRecipientsAllowed(Args("a@contoso.example."), allowed));
        Assert.False(EmailRecipientPolicy.AllRecipientsAllowed(Args("@contoso.example"), allowed));
        Assert.False(EmailRecipientPolicy.AllRecipientsAllowed(Args("missing-at.contoso.example"), allowed));
        Assert.False(EmailRecipientPolicy.AllRecipientsAllowed(Args(), allowed));
        Assert.False(EmailRecipientPolicy.AllRecipientsAllowed(JsonSerializer.SerializeToElement(new { to = new[] { 1 } }), allowed));
    }
}
