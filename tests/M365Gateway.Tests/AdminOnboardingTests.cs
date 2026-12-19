using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using M365Gateway.Core.Auth;
using M365Gateway.Infrastructure.Security;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// A fresh Production-style database has no Graph connection yet. Configured tenant GUIDs permit
/// a role-bearing Entra administrator token to onboard the first connection without enabling the
/// static bootstrap administrator key. User/agent tokens gain nothing from this allowlist.
/// </summary>
[Trait("Category", "Security")]
public sealed class AdminOnboardingTests : IDisposable
{
    private const string TenantAllowed = "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa";
    private const string TenantConfiguredButNotAdmin = "bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb";
    private const string TenantNotAllowed = "cccccccc-cccc-4ccc-8ccc-cccccccccccc";
    private const string GatewayClient = "dddddddd-dddd-4ddd-8ddd-dddddddddddd";

    private readonly TestSigningAuthority _authority = new();
    private readonly TestEntraConfigurationSource _configSource;
    private readonly TestGatewayFactory _factory;

    public AdminOnboardingTests()
    {
        _configSource = new TestEntraConfigurationSource(_authority);
        _factory = new TestGatewayFactory(
            services =>
            {
                services.RemoveAll<IEntraConfigurationSource>();
                services.AddSingleton<IEntraConfigurationSource>(_configSource);
            },
            new Dictionary<string, string?>
            {
                ["Gateway:Admin:BootstrapKey"] = string.Empty,
                ["Gateway:Admin:AllowBootstrapKey"] = "false",
                ["Gateway:Entra:AllowedClientIds:0"] = GatewayClient,
                ["Gateway:Entra:AllowedTenants:0"] = TenantAllowed,
                ["Gateway:Entra:AllowedTenants:1"] = TenantConfiguredButNotAdmin,
                ["Gateway:Entra:AllowedTenants:2"] = "not-a-guid",
                ["Gateway:Entra:AdminTenantIds:0"] = $" {TenantAllowed} ",
            },
            environmentName: "Production");
        // Test JWTs are generated against the wall clock; align the injected gateway clock.
        _factory.Clock.Set(DateTimeOffset.UtcNow);
    }

    public void Dispose()
    {
        _factory.Dispose();
        _authority.Dispose();
    }

    private string Token(string tenant, string? client = GatewayClient, string[]? roles = null) =>
        _authority.CreateToken(tenant, TestGatewayFactory.TestAudience, client ?? GatewayClient, roles: roles);

    private HttpClient ClientWithToken(string token)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    [Fact]
    public async Task Entra_admin_in_configured_tenant_can_onboard_first_connection_without_bootstrap_enabled_or_existing_graph_connection()
    {
        using var admin = ClientWithToken(Token(TenantAllowed, roles: [GatewayRoles.Administrator]));
        using var session = JsonDocument.Parse(await admin.GetStringAsync("/api/admin/session"));
        Assert.Equal("entra-access-token", session.RootElement.GetProperty("authType").GetString());
        Assert.Equal(TenantAllowed, session.RootElement.GetProperty("tenantId").GetString());

        using var diagnostics = JsonDocument.Parse(await admin.GetStringAsync("/api/admin/diagnostics"));
        Assert.False(diagnostics.RootElement.GetProperty("authentication").GetProperty("bootstrapAdmin").GetProperty("enabled").GetBoolean());
        Assert.Equal("Production", diagnostics.RootElement.GetProperty("environmentName").GetString());

        // Production does not seed; the database starts with no connections at all.
        using var initialList = JsonDocument.Parse(await admin.GetStringAsync("/api/admin/connections"));
        Assert.Empty(initialList.RootElement.EnumerateArray());

        using var create = await admin.PostAsJsonAsync("/api/admin/connections", new
        {
            name = "First tenant connection",
            description = "Registered by an Entra administrator during onboarding; not live-validated.",
            provider = "graph",
            tenantId = TenantAllowed,
            tenantName = "Allowed tenant",
            clientId = GatewayClient,
            authenticationMode = AuthenticationMode.OnBehalfOf.ToString(),
        });
        var body = await create.Content.ReadAsStringAsync();
        Assert.True(create.StatusCode == HttpStatusCode.Created, body);
        using var created = JsonDocument.Parse(body);
        Assert.Equal(TenantAllowed, created.RootElement.GetProperty("tenantId").GetString());

        // With multiple active tenants, the explicit administrator tenant allowlist still pins
        // role-bearing admins to the designated tenant even though the second tenant is active.
        using var second = await admin.PostAsJsonAsync("/api/admin/connections", new
        {
            name = "Second tenant connection",
            description = "Registered to verify administrator tenant pinning with multiple active connections.",
            provider = "graph",
            tenantId = TenantConfiguredButNotAdmin,
            tenantName = "Second allowed tenant",
            clientId = "eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee",
            authenticationMode = AuthenticationMode.OnBehalfOf.ToString(),
        });
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);

        // The onboarding allowlist also no longer admits another tenant's administrator, and the
        // explicit AdminTenantIds allowlist rejects the now-active second tenant's admin token.
        using var secondTenantAdmin = ClientWithToken(
            Token(TenantConfiguredButNotAdmin, roles: [GatewayRoles.Administrator]));
        using var rejected = await secondTenantAdmin.GetAsync("/api/admin/session");
        Assert.Equal(HttpStatusCode.Unauthorized, rejected.StatusCode);

        using var activeTenantSession = await admin.GetAsync("/api/admin/session");
        Assert.Equal(HttpStatusCode.OK, activeTenantSession.StatusCode);
    }

    [Fact]
    public async Task Pinned_home_tenant_without_its_own_connection_keeps_admin_access_after_another_tenant_becomes_active()
    {
        using var admin = ClientWithToken(Token(TenantAllowed, roles: [GatewayRoles.Administrator]));
        using var create = await admin.PostAsJsonAsync("/api/admin/connections", new
        {
            name = "Customer tenant connection",
            description = "The only active connection belongs to a tenant other than the administrator home tenant.",
            provider = "graph",
            tenantId = TenantConfiguredButNotAdmin,
            tenantName = "Customer tenant",
            clientId = GatewayClient,
            authenticationMode = AuthenticationMode.OnBehalfOf.ToString(),
        });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);

        using var afterActivation = await admin.GetAsync("/api/admin/session");
        Assert.Equal(HttpStatusCode.OK, afterActivation.StatusCode);

        // Pinning a tenant admits its administrators only: its ordinary users stay unauthenticated,
        // and the connected tenant still gains no administrator access.
        using var homeUser = ClientWithToken(Token(TenantAllowed));
        Assert.Equal(HttpStatusCode.Unauthorized, (await homeUser.GetAsync("/api/admin/session")).StatusCode);
        using var connectedTenantAdmin = ClientWithToken(Token(TenantConfiguredButNotAdmin, roles: [GatewayRoles.Administrator]));
        Assert.Equal(HttpStatusCode.Unauthorized, (await connectedTenantAdmin.GetAsync("/api/admin/session")).StatusCode);
    }

    [Fact]
    public async Task Configured_tenant_allowlist_does_not_authenticate_non_admin_or_agent_keys_for_an_unregistered_agent()
    {
        using var userClient = ClientWithToken(Token(TenantAllowed));
        // An allowed tenant without an administrator role must not become an agent through OBO
        // mapping unless a unique active agent/connection registration exists.
        using var adminResponse = await userClient.GetAsync("/api/admin/session");
        Assert.Equal(HttpStatusCode.Unauthorized, adminResponse.StatusCode);
        using var noAdmin = JsonDocument.Parse(await adminResponse.Content.ReadAsStringAsync());
        Assert.Equal("unauthorized", noAdmin.RootElement.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Token_from_tenant_outside_active_connections_and_configured_allowlist_is_rejected()
    {
        using var client = ClientWithToken(Token(TenantNotAllowed, roles: [GatewayRoles.Administrator]));
        using var response = await client.GetAsync("/api/admin/session");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("unauthorized", body.RootElement.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Disallowed_client_and_non_admin_role_are_rejected_even_in_configured_tenant()
    {
        using var disallowedClient = ClientWithToken(Token(TenantAllowed, client: "eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee", roles: [GatewayRoles.Administrator]));
        Assert.Equal(HttpStatusCode.Unauthorized, (await disallowedClient.GetAsync("/api/admin/session")).StatusCode);

        using var noRole = ClientWithToken(Token(TenantConfiguredButNotAdmin));
        Assert.Equal(HttpStatusCode.Unauthorized, (await noRole.GetAsync("/api/admin/session")).StatusCode);
        // Admin API only: a valid admin token is not accepted as an MCP agent credential.
        using var adminAsAgent = ClientWithToken(Token(TenantAllowed, roles: [GatewayRoles.Administrator]));
        using var mcpResponse = await adminAsAgent.PostAsJsonAsync("/mcp", new
        {
            jsonrpc = "2.0",
            id = 2,
            method = "tools/list",
            @params = new { },
        });
        Assert.Equal(HttpStatusCode.Forbidden, mcpResponse.StatusCode);
    }
}
