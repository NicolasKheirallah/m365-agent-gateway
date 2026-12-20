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

    private async Task<string> CreatePendingAsync(string initiator = "approver-fixture-initiator")
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();
        var agent = await db.Agents.AsNoTracking().FirstAsync();
        var policy = await db.Policies.AsNoTracking().FirstAsync(p => p.Id == agent.PolicyId);
        var pending = await approvals.CreatePendingAsync(new ApprovalBinding(
            agent.Id, agent.PolicyId, policy.Version, agent.ConnectionId, ToolCatalog.MockTenantId,
            initiator, "approver-fixture-client", AuthenticationMode.MockDelegated,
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
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            var audit = await db.AuditEvents.AsNoTracking().SingleAsync(entry =>
                entry.ApprovalId == approvalId && entry.EventType == "approval.approved");
            Assert.Equal("Approver", audit.ActorType);
            Assert.Equal("user-object-id-1", audit.ActorId);
            Assert.Equal("human_approved", audit.ReasonCode);
        }

        // GET /session is readable by every admin role and reports the approver's own role.
        using (var session = await approver.GetAsync("/api/admin/session"))
        {
            Assert.Equal(HttpStatusCode.OK, session.StatusCode);
            using var identity = JsonDocument.Parse(await session.Content.ReadAsStringAsync());
            Assert.Equal(GatewayRoles.Approver, identity.RootElement.GetProperty("role").GetString());
        }

        foreach (var path in new[]
        {
            "/api/admin/security", "/api/admin/settings", "/api/admin/diagnostics",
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
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var audit = await db.AuditEvents.AsNoTracking().SingleAsync(entry =>
            entry.ApprovalId == approvalId && entry.EventType == "approval.rejected");
        Assert.Equal("Approver", audit.ActorType);
        Assert.Equal("human_rejected", audit.ReasonCode);
    }

    [Fact]
    public async Task Approver_token_object_id_cannot_approve_its_own_initiated_action()
    {
        // TestSigningAuthority emits oid=user-object-id-1 by default; use the same identity as initiator.
        var approvalId = await CreatePendingAsync(initiator: "user-object-id-1");
        using var approver = ApproverClient();
        using var response = await approver.PostAsJsonAsync($"/api/admin/approvals/{approvalId}/approve",
            new { comment = "Attempted self approval through approver role" });
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("self_approval_forbidden", json.RootElement.GetProperty("reasonCode").GetString());
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        Assert.Equal(ApprovalStatus.Pending, (await db.Approvals.AsNoTracking().SingleAsync(a => a.Id == approvalId)).Status);
        var denialAudit = await db.AuditEvents.AsNoTracking().SingleAsync(entry =>
            entry.ApprovalId == approvalId && entry.EventType == "approval.self_approval_denied");
        Assert.Equal("Approver", denialAudit.ActorType);
        Assert.Equal("user-object-id-1", denialAudit.ActorId);
    }

    [Fact]
    public async Task Mixed_approver_and_auditor_token_uses_highest_role_and_is_denied_audit_only_views()
    {
        var approvalId = await CreatePendingAsync();
        using var mixedClient = _factory.CreateClient();
        mixedClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            _authority.CreateToken(ToolCatalog.MockTenantId, TestGatewayFactory.TestAudience,
                TestGatewayFactory.TestClientId, roles: [GatewayRoles.Auditor, GatewayRoles.Approver]));

        using (var detail = await mixedClient.GetAsync($"/api/admin/approvals/{approvalId}"))
        {
            Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        }
        using (var audit = await mixedClient.GetAsync("/api/admin/audit"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, audit.StatusCode);
        }
        using (var security = await mixedClient.GetAsync("/api/admin/security"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, security.StatusCode);
        }
    }

    [Fact]
    public async Task Admin_tenant_pinning_rejects_approver_and_auditor_tokens_from_other_allowed_tenant()
    {
        const string otherTenant = "eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee";
        await using var pinnedFactory = new TestGatewayFactory(services =>
        {
            services.RemoveAll<IEntraConfigurationSource>();
            services.AddSingleton<IEntraConfigurationSource>(_configSource);
        }, new Dictionary<string, string?>
        {
            ["Gateway:Entra:AllowedTenants:0"] = ToolCatalog.MockTenantId,
            ["Gateway:Entra:AllowedTenants:1"] = otherTenant,
            ["Gateway:Entra:AdminTenantIds:0"] = ToolCatalog.MockTenantId,
        });
        pinnedFactory.Clock.Set(DateTimeOffset.UtcNow);

        using var otherApprover = pinnedFactory.CreateClient();
        otherApprover.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            _authority.CreateToken(otherTenant, TestGatewayFactory.TestAudience,
                TestGatewayFactory.TestClientId, roles: [GatewayRoles.Approver]));
        using var deniedApprovalList = await otherApprover.GetAsync("/api/admin/approvals");
        Assert.Equal(HttpStatusCode.Unauthorized, deniedApprovalList.StatusCode);

        using var otherAuditor = pinnedFactory.CreateClient();
        otherAuditor.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            _authority.CreateToken(otherTenant, TestGatewayFactory.TestAudience,
                TestGatewayFactory.TestClientId, roles: [GatewayRoles.Auditor]));
        using var deniedAudit = await otherAuditor.GetAsync("/api/admin/audit");
        Assert.Equal(HttpStatusCode.Unauthorized, deniedAudit.StatusCode);

        using var pinnedApprover = pinnedFactory.CreateClient();
        pinnedApprover.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            _authority.CreateToken(ToolCatalog.MockTenantId, TestGatewayFactory.TestAudience,
                TestGatewayFactory.TestClientId, roles: [GatewayRoles.Approver]));
        using var allowedApprovalList = await pinnedApprover.GetAsync("/api/admin/approvals");
        Assert.Equal(HttpStatusCode.OK, allowedApprovalList.StatusCode);
    }
}
