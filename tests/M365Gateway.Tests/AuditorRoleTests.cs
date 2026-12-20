using System.Net;
using System.Net.Http.Headers;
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
public sealed class AuditorRoleTests : IDisposable
{
    private readonly TestSigningAuthority _authority = new();
    private readonly TestEntraConfigurationSource _configSource;
    private readonly TestGatewayFactory _factory;

    public AuditorRoleTests()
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

    private string Token(params string[] roles) => _authority.CreateToken(
        ToolCatalog.MockTenantId, TestGatewayFactory.TestAudience, TestGatewayFactory.TestClientId, roles: roles);

    private HttpClient ClientWithToken(string token)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    [Fact]
    public async Task Auditor_reads_audit_and_approval_metadata_but_cannot_decrypt_approvals_or_mutate_or_read_other_admin_views()
    {
        string approvalId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            var approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();
            var agent = await db.Agents.AsNoTracking().FirstAsync();
            var policy = await db.Policies.AsNoTracking().FirstAsync(p => p.Id == agent.PolicyId);
            var pending = await approvals.CreatePendingAsync(new ApprovalBinding(
                agent.Id, agent.PolicyId, policy.Version, agent.ConnectionId, ToolCatalog.MockTenantId,
                "auditor-fixture-user", "auditor-fixture-client", AuthenticationMode.MockDelegated,
                "m365_send_email", "1.0.0", "auditor-fixture-binding-hash"), "{}", 15,
                "auditor-fixture", CancellationToken.None);
            approvalId = pending.Id;
        }

        using var auditor = ClientWithToken(Token(GatewayRoles.Auditor));
        using (var approvals = await auditor.GetAsync("/api/admin/approvals?status=all"))
        {
            Assert.Equal(HttpStatusCode.OK, approvals.StatusCode);
            using var json = JsonDocument.Parse(await approvals.Content.ReadAsStringAsync());
            var item = json.RootElement.EnumerateArray().Single(entry => entry.GetProperty("id").GetString() == approvalId);
            Assert.Equal("m365_send_email", item.GetProperty("toolName").GetString());
            Assert.False(item.TryGetProperty("argumentsJson", out _));
        }
        using (var audit = await auditor.GetAsync("/api/admin/audit?limit=10"))
        {
            Assert.Equal(HttpStatusCode.OK, audit.StatusCode);
        }
        using (var export = await auditor.GetAsync("/api/admin/audit/export"))
        {
            Assert.Equal(HttpStatusCode.OK, export.StatusCode);
        }
        using (var verify = await auditor.GetAsync("/api/admin/audit/verify"))
        {
            Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
        }

        // GET /session is readable by every admin role and reports the auditor's own role.
        using (var session = await auditor.GetAsync("/api/admin/session"))
        {
            Assert.Equal(HttpStatusCode.OK, session.StatusCode);
            using var identity = JsonDocument.Parse(await session.Content.ReadAsStringAsync());
            Assert.Equal(GatewayRoles.Auditor, identity.RootElement.GetProperty("role").GetString());
        }

        // Decrypted arguments and all mutation/configuration endpoints remain administrator-only.
        foreach (var path in new[]
        {
            $"/api/admin/approvals/{approvalId}", "/api/admin/security",
            "/api/admin/settings", "/api/admin/diagnostics", "/api/admin/agents", "/api/admin/policies",
        })
        {
            using var denied = await auditor.GetAsync(path);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        }
        using (var approve = await auditor.PostAsync($"/api/admin/approvals/{approvalId}/approve", null))
        {
            Assert.Equal(HttpStatusCode.Forbidden, approve.StatusCode);
        }
        using (var reject = await auditor.PostAsync($"/api/admin/approvals/{approvalId}/reject", null))
        {
            Assert.Equal(HttpStatusCode.Forbidden, reject.StatusCode);
        }

        using var admin = ClientWithToken(Token(GatewayRoles.Administrator));
        using var detail = await admin.GetAsync($"/api/admin/approvals/{approvalId}");
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            Assert.Equal(ApprovalStatus.Pending, (await db.Approvals.AsNoTracking().SingleAsync(a => a.Id == approvalId)).Status);
        }

        using var impostor = ClientWithToken(Token("Gateway.AuditorImpostor"));
        using var impostorResponse = await impostor.GetAsync("/api/admin/audit");
        Assert.Equal(HttpStatusCode.Unauthorized, impostorResponse.StatusCode);
    }

    [Fact]
    public async Task Custom_configured_admin_role_maps_to_canonical_admin_without_granting_auditor_only_tokens_admin_access()
    {
        await using var customFactory = new TestGatewayFactory(services =>
        {
            services.RemoveAll<IEntraConfigurationSource>();
            services.AddSingleton<IEntraConfigurationSource>(_configSource);
        }, new Dictionary<string, string?>
        {
            ["Gateway:Admin:AdministratorRole"] = "Contoso.GatewayAdministrator",
            ["Gateway:Entra:AllowedTenants:0"] = ToolCatalog.MockTenantId,
        });
        customFactory.Clock.Set(DateTimeOffset.UtcNow);
        using var admin = customFactory.CreateClient();
        admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            _authority.CreateToken(ToolCatalog.MockTenantId, TestGatewayFactory.TestAudience,
                TestGatewayFactory.TestClientId, roles: ["Contoso.GatewayAdministrator"]));
        using var session = await admin.GetAsync("/api/admin/session");
        Assert.Equal(HttpStatusCode.OK, session.StatusCode);

        using var auditor = customFactory.CreateClient();
        auditor.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token(GatewayRoles.Auditor));
        using var audit = await auditor.GetAsync("/api/admin/audit");
        Assert.Equal(HttpStatusCode.OK, audit.StatusCode);
        // The auditor-only token reads the session as an auditor, never as the custom administrator role.
        using var auditorSession = await auditor.GetAsync("/api/admin/session");
        Assert.Equal(HttpStatusCode.OK, auditorSession.StatusCode);
        using var auditorIdentity = JsonDocument.Parse(await auditorSession.Content.ReadAsStringAsync());
        Assert.Equal(GatewayRoles.Auditor, auditorIdentity.RootElement.GetProperty("role").GetString());
    }

    [Fact]
    public async Task Empty_or_reserved_configured_administrator_roles_fail_startup()
    {
        foreach (var role in new[]
        {
            "", " ", " Gateway.Administrator ", GatewayRoles.Agent, GatewayRoles.Auditor,
            GatewayRoles.Approver, GatewayRoles.Operator, "gateway.agent", "gateway.auditor", "gateway.approver",
            "gateway.operator",
        })
        {
            await using var factory = new TestGatewayFactory(extraConfig: new Dictionary<string, string?>
            {
                ["Gateway:Admin:AdministratorRole"] = role,
            });
            var error = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
            Assert.Contains("AdministratorRole", error.Message, StringComparison.Ordinal);
        }
    }
}
