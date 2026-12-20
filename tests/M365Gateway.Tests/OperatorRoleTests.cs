using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Security;
using M365Gateway.Infrastructure.Tools;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// Gateway.Operator may read agents and disable or enable an agent. Key rotation returns a usable credential, so it stays administrator-only. It has no policy,
/// connection, approval, audit or security access and no agent create, update or revoke access.
/// </summary>
[Trait("Category", "Security")]
public sealed class OperatorRoleTests : IDisposable
{
    private const string OtherTenant = "eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee";

    private readonly TestSigningAuthority _authority = new();
    private readonly TestEntraConfigurationSource _configSource;
    private readonly TestGatewayFactory _factory;

    public OperatorRoleTests()
    {
        _configSource = new TestEntraConfigurationSource(_authority);
        _factory = new TestGatewayFactory(ReplaceEntraConfiguration, new Dictionary<string, string?>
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

    private void ReplaceEntraConfiguration(IServiceCollection services)
    {
        services.RemoveAll<IEntraConfigurationSource>();
        services.AddSingleton<IEntraConfigurationSource>(_configSource);
    }

    private HttpClient ClientWith(TestGatewayFactory factory, string tenant, params string[] roles)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            _authority.CreateToken(tenant, TestGatewayFactory.TestAudience, TestGatewayFactory.TestClientId, roles: roles));
        return client;
    }

    private static async Task<HttpStatusCode> StatusOf(HttpClient client, HttpMethod method, string path, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
        using var response = await client.SendAsync(request);
        return response.StatusCode;
    }

    private static async Task<string> FirstAgentIdAsync(HttpClient client)
    {
        using var agents = JsonDocument.Parse(await client.GetStringAsync("/api/admin/agents"));
        return agents.RootElement.EnumerateArray().First().GetProperty("id").GetString()!;
    }

    private async Task<AuditEventEntity> AuditAsync(string eventType, string agentId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        return await db.AuditEvents.AsNoTracking().SingleAsync(entry => entry.EventType == eventType && entry.AgentId == agentId);
    }

    [Fact]
    public async Task Dedicated_operator_reads_agents_and_disables_and_enables_them_with_operator_audit()
    {
        using var operatorClient = ClientWith(_factory, ToolCatalog.MockTenantId, GatewayRoles.Operator);
        var agentId = await FirstAgentIdAsync(operatorClient);

        Assert.Equal(HttpStatusCode.OK, await StatusOf(operatorClient, HttpMethod.Get, $"/api/admin/agents/{agentId}"));
        Assert.Equal(HttpStatusCode.OK, await StatusOf(operatorClient, HttpMethod.Post, $"/api/admin/agents/{agentId}/disable"));
        Assert.Equal(HttpStatusCode.OK, await StatusOf(operatorClient, HttpMethod.Post, $"/api/admin/agents/{agentId}/enable"));

        foreach (var eventType in new[] { "agent.disabled", "agent.enabled" })
        {
            var audit = await AuditAsync(eventType, agentId);
            Assert.Equal("Operator", audit.ActorType);
            Assert.Equal("user-object-id-1", audit.ActorId);
        }
    }

    [Fact]
    public async Task Dedicated_operator_cannot_mutate_policies_connections_or_agent_records_or_read_other_admin_views()
    {
        using var operatorClient = ClientWith(_factory, ToolCatalog.MockTenantId, GatewayRoles.Operator);
        var agentId = await FirstAgentIdAsync(operatorClient);

        // GET /session is readable by every admin role and reports the operator's own role.
        using (var session = await operatorClient.GetAsync("/api/admin/session"))
        {
            Assert.Equal(HttpStatusCode.OK, session.StatusCode);
            using var identity = JsonDocument.Parse(await session.Content.ReadAsStringAsync());
            Assert.Equal(GatewayRoles.Operator, identity.RootElement.GetProperty("role").GetString());
        }

        var denied = new (HttpMethod Method, string Path, object? Body)[]
        {
            (HttpMethod.Get, "/api/admin/overview", null),
            (HttpMethod.Get, "/api/admin/connections", null),
            (HttpMethod.Post, "/api/admin/connections", new { }),
            (HttpMethod.Put, "/api/admin/connections/conn_missing", new { }),
            (HttpMethod.Post, "/api/admin/connections/conn_missing/disable", null),
            (HttpMethod.Get, "/api/admin/policies", null),
            (HttpMethod.Post, "/api/admin/policies", new { }),
            (HttpMethod.Put, "/api/admin/policies/pol_missing", new { }),
            (HttpMethod.Post, "/api/admin/agents", new { }),
            (HttpMethod.Put, $"/api/admin/agents/{agentId}", new { }),
            (HttpMethod.Post, $"/api/admin/agents/{agentId}/revoke", null),
            (HttpMethod.Post, $"/api/admin/agents/{agentId}/rotate-key", null),
            (HttpMethod.Get, "/api/admin/audit", null),
            (HttpMethod.Get, "/api/admin/security", null),
            (HttpMethod.Get, "/api/admin/diagnostics", null),
            (HttpMethod.Get, "/api/admin/settings", null),
            (HttpMethod.Get, "/api/admin/approvals", null),
            (HttpMethod.Post, "/api/admin/approvals/apr_missing/approve", new { comment = "x" }),
            (HttpMethod.Post, "/api/admin/delegated-sessions/dls_missing/revoke", null),
            (HttpMethod.Post, "/mcp", new { }),
        };
        foreach (var (method, path, body) in denied)
        {
            Assert.True(await StatusOf(operatorClient, method, path, body) == HttpStatusCode.Forbidden, $"{method} {path} must be forbidden for an operator.");
        }
    }

    [Fact]
    public async Task Operator_token_from_a_non_pinned_tenant_is_refused_and_audited_as_administrator_tenant_not_allowed()
    {
        await using var pinnedFactory = new TestGatewayFactory(ReplaceEntraConfiguration, new Dictionary<string, string?>
        {
            ["Gateway:Entra:AllowedTenants:0"] = ToolCatalog.MockTenantId,
            ["Gateway:Entra:AllowedTenants:1"] = OtherTenant,
            ["Gateway:Entra:AdminTenantIds:0"] = ToolCatalog.MockTenantId,
        });
        pinnedFactory.Clock.Set(DateTimeOffset.UtcNow);

        using var otherOperator = ClientWith(pinnedFactory, OtherTenant, GatewayRoles.Operator);
        Assert.Equal(HttpStatusCode.Unauthorized, await StatusOf(otherOperator, HttpMethod.Get, "/api/admin/agents"));

        using var pinnedOperator = ClientWith(pinnedFactory, ToolCatalog.MockTenantId, GatewayRoles.Operator);
        Assert.Equal(HttpStatusCode.OK, await StatusOf(pinnedOperator, HttpMethod.Get, "/api/admin/agents"));

        using var scope = pinnedFactory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        Assert.Equal(1, await db.AuditEvents.AsNoTracking()
            .CountAsync(entry => entry.EventType == "auth.failure" && entry.ReasonCode == "administrator_tenant_not_allowed"));
    }

    [Fact]
    public async Task Operator_is_lowest_priority_so_a_mixed_token_gets_only_its_higher_scoped_role()
    {
        var agentId = await FirstAgentIdAsync(ClientWith(_factory, ToolCatalog.MockTenantId, GatewayRoles.Operator));

        // Auditor outranks Operator: the token reads audit but cannot disable agents.
        using var auditorAndOperator = ClientWith(_factory, ToolCatalog.MockTenantId, GatewayRoles.Auditor, GatewayRoles.Operator);
        Assert.Equal(HttpStatusCode.OK, await StatusOf(auditorAndOperator, HttpMethod.Get, "/api/admin/audit"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusOf(auditorAndOperator, HttpMethod.Post, $"/api/admin/agents/{agentId}/disable"));

        // Approver outranks Operator: the token decides approvals but cannot read agents.
        using var approverAndOperator = ClientWith(_factory, ToolCatalog.MockTenantId, GatewayRoles.Approver, GatewayRoles.Operator);
        Assert.Equal(HttpStatusCode.OK, await StatusOf(approverAndOperator, HttpMethod.Get, "/api/admin/approvals"));
        Assert.Equal(HttpStatusCode.Forbidden, await StatusOf(approverAndOperator, HttpMethod.Get, "/api/admin/agents"));
    }
}
