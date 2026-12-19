using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Approvals;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Security;
using M365Gateway.Infrastructure.Tools;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

[Trait("Category", "Security")]
public sealed class ApproverRoleTests : IDisposable
{
    private readonly TestSigningAuthority _authority = new();
    private readonly TestEntraConfigurationSource _configSource;
    private readonly TestGatewayFactory _factory;

    public ApproverRoleTests()
    {
        _configSource = new TestEntraConfigurationSource(_authority);
        _factory = new TestGatewayFactory(services =>
        {
            services.RemoveAll<IEntraConfigurationSource>();
            services.AddSingleton<IEntraConfigurationSource>(_configSource);
        }, new Dictionary<string, string?>
        {
            ["Gateway:Entra:AllowedTenants:0"] = ToolCatalog.MockTenantId,
        });
        _factory.Clock.Set(DateTimeOffset.UtcNow);
    }

    public void Dispose()
    {
        _factory.Dispose();
        _authority.Dispose();
    }

    private HttpClient ApproverClient()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            _authority.CreateToken(ToolCatalog.MockTenantId, TestGatewayFactory.TestAudience,
                TestGatewayFactory.TestClientId, roles: [GatewayRoles.Approver]));
        return client;
    }

    private async Task<string> CreatePendingAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();
        var agent = await db.Agents.AsNoTracking().FirstAsync();
        var policy = await db.Policies.AsNoTracking().FirstAsync(p => p.Id == agent.PolicyId);
        var pending = await approvals.CreatePendingAsync(new ApprovalBinding(
            agent.Id, agent.PolicyId, policy.Version, agent.ConnectionId, ToolCatalog.MockTenantId,
            "approver-fixture-initiator", "approver-fixture-client", AuthenticationMode.MockDelegated,
            "m365_send_email", "1.0.0", $"approver-fixture-{Guid.NewGuid():N}"), "{}", 15,
            "approver-fixture", CancellationToken.None);
        return pending.Id;
    }

    [Fact]
    public async Task Dedicated_approver_can_read_decrypted_detail_and_decide_but_cannot_mutate_policies_or_read_admin_security_views()
    {
        var approvalId = await CreatePendingAsync();
        using var approver = ApproverClient();
        using (var list = await approver.GetAsync("/api/admin/approvals?status=all"))
        {
            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        }
        using (var detail = await approver.GetAsync($"/api/admin/approvals/{approvalId}"))
        {
            Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
            using var json = JsonDocument.Parse(await detail.Content.ReadAsStringAsync());
            Assert.Equal(JsonValueKind.Object, json.RootElement.GetProperty("arguments").ValueKind);
        }
        using (var decide = await approver.PostAsJsonAsync($"/api/admin/approvals/{approvalId}/approve",
            new { comment = "Approved by dedicated approver role" }))
        {
            Assert.Equal(HttpStatusCode.OK, decide.StatusCode);
            using var json = JsonDocument.Parse(await decide.Content.ReadAsStringAsync());
            Assert.True(json.RootElement.GetProperty("success").GetBoolean());
            Assert.Equal("approved", json.RootElement.GetProperty("approval").GetProperty("status").GetString());
        }

        foreach (var path in new[]
        {
            "/api/admin/session", "/api/admin/security", "/api/admin/settings", "/api/admin/diagnostics",
            "/api/admin/agents", "/api/admin/policies", "/api/admin/audit", "/api/admin/overview",
        })
        {
            using var denied = await approver.GetAsync(path);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        }
        using (var createPolicy = await approver.PostAsJsonAsync("/api/admin/policies", new { }))
        {
            Assert.Equal(HttpStatusCode.Forbidden, createPolicy.StatusCode);
        }
        using (var rotate = await approver.PostAsync($"/api/admin/agents/{Guid.NewGuid():N}/rotate-key", null))
        {
            Assert.Equal(HttpStatusCode.Forbidden, rotate.StatusCode);
        }
    }

    [Fact]
    public async Task Approver_can_reject_action_initiated_by_a_distinct_user()
    {
        var approvalId = await CreatePendingAsync();
        using var approver = ApproverClient();
        // The seeded pending initiator is distinct from the token object ID, so rejection is allowed.
        using var reject = await approver.PostAsJsonAsync($"/api/admin/approvals/{approvalId}/reject",
            new { comment = "Rejected by dedicated approver" });
        Assert.Equal(HttpStatusCode.OK, reject.StatusCode);
        using var json = JsonDocument.Parse(await reject.Content.ReadAsStringAsync());
        Assert.Equal("rejected", json.RootElement.GetProperty("approval").GetProperty("status").GetString());
    }
}
