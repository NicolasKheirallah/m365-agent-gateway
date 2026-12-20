using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using M365Gateway.Core.Auth;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Dev;
using M365Gateway.Infrastructure.Security;
using M365Gateway.Infrastructure.Tools;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// Route-role matrix for /api/admin. Every registered admin endpoint must carry an authorization policy,
/// and for each admin role the policies must allow exactly the roles in the expected table. A new route
/// without an entry, a route whose group changes, or a changed role set fails this test.
/// </summary>
[Trait("Category", "Security")]
public sealed class AdminRouteRoleMatrixTests : IDisposable
{
    private static readonly string[] AdministratorOnly = [GatewayRoles.Administrator];
    private static readonly string[] AdministratorAndOperator = [GatewayRoles.Administrator, GatewayRoles.Operator];
    private static readonly string[] AdministratorAndApprover = [GatewayRoles.Administrator, GatewayRoles.Approver];
    private static readonly string[] AdministratorApproverAuditor = [GatewayRoles.Administrator, GatewayRoles.Approver, GatewayRoles.Auditor];
    private static readonly string[] AdministratorAndAuditor = [GatewayRoles.Administrator, GatewayRoles.Auditor];
    private static readonly string[] AllAdministrativeRoles =
        [GatewayRoles.Administrator, GatewayRoles.Approver, GatewayRoles.Auditor, GatewayRoles.Operator];

    private static readonly string[] Roles =
    [
        GatewayRoles.Administrator, GatewayRoles.Approver, GatewayRoles.Auditor, GatewayRoles.Operator, GatewayRoles.Agent,
    ];

    /// <summary>The only roles allowed on each /api/admin route. Add an entry when adding a route.</summary>
    private static readonly IReadOnlyDictionary<string, string[]> ExpectedRoles = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["GET /api/admin/session"] = AllAdministrativeRoles,
        ["GET /api/admin/overview"] = AdministratorOnly,
        ["GET /api/admin/agents"] = AdministratorAndOperator,
        ["POST /api/admin/agents"] = AdministratorOnly,
        ["GET /api/admin/agents/{id}"] = AdministratorAndOperator,
        ["GET /api/admin/agents/{id}/effective-access"] = AdministratorAndOperator,
        ["GET /api/admin/agents/{id}/recommendations"] = AdministratorOnly,
        ["PUT /api/admin/agents/{id}"] = AdministratorOnly,
        ["POST /api/admin/agents/{id}/disable"] = AdministratorAndOperator,
        ["POST /api/admin/agents/{id}/enable"] = AdministratorAndOperator,
        ["POST /api/admin/agents/{id}/revoke"] = AdministratorOnly,
        ["POST /api/admin/agents/{id}/rotate-key"] = AdministratorOnly,
        ["PUT /api/admin/agents/{id}/assertion-keys"] = AdministratorOnly,
        ["GET /api/admin/connections"] = AdministratorOnly,
        ["POST /api/admin/connections"] = AdministratorOnly,
        ["PUT /api/admin/connections/{id}"] = AdministratorOnly,
        ["POST /api/admin/connections/{id}/disable"] = AdministratorOnly,
        ["POST /api/admin/connections/{id}/enable"] = AdministratorOnly,
        ["POST /api/admin/connections/{id}/test"] = AdministratorOnly,
        ["GET /api/admin/tools"] = AdministratorOnly,
        ["POST /api/admin/tools/{name}/validate"] = AdministratorOnly,
        ["GET /api/admin/policies"] = AdministratorOnly,
        ["GET /api/admin/{documentName}.json"] = AdministratorOnly,
        ["POST /api/admin/policies"] = AdministratorOnly,
        ["GET /api/admin/policies/{id}"] = AdministratorOnly,
        ["GET /api/admin/policies/{id}/history"] = AdministratorOnly,
        ["PUT /api/admin/policies/{id}"] = AdministratorOnly,
        ["POST /api/admin/policies/simulate"] = AdministratorOnly,
        ["GET /api/admin/policies/{id}/diff"] = AdministratorOnly,
        ["POST /api/admin/policies/{id}/impact"] = AdministratorOnly,
        ["GET /api/admin/policy-changes"] = AdministratorOnly,
        ["GET /api/admin/policy-changes/{id}"] = AdministratorOnly,
        ["POST /api/admin/policy-changes/{id}/approve"] = AdministratorOnly,
        ["POST /api/admin/policy-changes/{id}/reject"] = AdministratorOnly,
        ["POST /api/admin/policy-changes/{id}/withdraw"] = AdministratorOnly,
        ["GET /api/admin/approvals"] = AdministratorApproverAuditor,
        ["GET /api/admin/approvals/{id}"] = AdministratorAndApprover,
        ["POST /api/admin/approvals/{id}/approve"] = AdministratorAndApprover,
        ["POST /api/admin/approvals/{id}/reject"] = AdministratorAndApprover,
        ["POST /api/admin/approvals/{id}/reconcile"] = AdministratorAndApprover,
        ["POST /api/admin/approvals/{id}/delegate"] = AdministratorAndApprover,
        ["GET /api/admin/audit"] = AdministratorAndAuditor,
        ["GET /api/admin/audit/export"] = AdministratorAndAuditor,
        ["GET /api/admin/audit/export/stream"] = AdministratorAndAuditor,
        ["GET /api/admin/audit/verify"] = AdministratorAndAuditor,
        ["GET /api/admin/audit/timeline/{correlationId}"] = AdministratorAndAuditor,
        ["GET /api/admin/controls"] = AdministratorAndAuditor,
        ["PUT /api/admin/controls"] = AdministratorOnly,
        ["GET /api/admin/security"] = AdministratorOnly,
        ["GET /api/admin/security/posture"] = AdministratorOnly,
        ["GET /api/admin/delegated-sessions"] = AdministratorOnly,
        ["POST /api/admin/delegated-sessions/{id}/revoke"] = AdministratorOnly,
        ["GET /api/admin/diagnostics"] = AdministratorOnly,
        ["POST /api/admin/diagnostics/inspect-token"] = AdministratorOnly,
        ["GET /api/admin/diagnostics/mcp-selftest"] = AdministratorOnly,
        ["GET /api/admin/workiq/usage"] = AdministratorOnly,
        ["GET /api/admin/capability-report"] = AdministratorOnly,
        ["GET /api/admin/settings"] = AdministratorOnly,
    };

    private readonly TestGatewayFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Every_admin_route_is_reachable_only_by_its_expected_roles()
    {
        var routes = DescribeAdminRoutes(_factory.Services);
        var authorization = _factory.Services.GetRequiredService<IAuthorizationService>();
        var problems = new List<string>();

        foreach (var (route, policies) in routes)
        {
            if (!ExpectedRoles.TryGetValue(route, out var expected))
            {
                problems.Add($"{route}: no role mapping in AdminRouteRoleMatrixTests; add its expected roles.");
                continue;
            }
            if (policies.Count == 0)
            {
                problems.Add($"{route}: no authorization policy, so the route is reachable without a role.");
                continue;
            }

            var allowed = new List<string>();
            foreach (var role in Roles)
            {
                if (await AllowedAsync(authorization, policies, PrincipalWithRole(role))) allowed.Add(role);
            }
            if (await AllowedAsync(authorization, policies, new ClaimsPrincipal(new ClaimsIdentity())))
            {
                problems.Add($"{route}: an unauthenticated caller is allowed.");
            }
            if (!allowed.Order().SequenceEqual(expected.Order()))
            {
                problems.Add($"{route}: allowed roles [{string.Join(", ", allowed.Order())}] differ from expected [{string.Join(", ", expected.Order())}].");
            }
        }

        foreach (var route in ExpectedRoles.Keys)
        {
            if (!routes.ContainsKey(route)) problems.Add($"{route}: mapped in the matrix but not registered (stale entry).");
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
        Assert.Equal(ExpectedRoles.Count, routes.Count);
    }

    /// <summary>
    /// GET /session is the one admin endpoint every scoped admin role may read. Each admin credential must report its
    /// own effective role, and every credential that carries none of the four admin roles must still be refused.
    /// The steps run in a fixed order: roleless Entra tokens are checked before the on-behalf-of agent exists, because
    /// a registered agent bound to the same client maps a roleless token to the Agent role.
    /// </summary>
    [Fact]
    public async Task Session_reports_each_admin_credentials_own_role_and_refuses_every_other_credential_type()
    {
        using var authority = new TestSigningAuthority();
        var configSource = new TestEntraConfigurationSource(authority);
        await using var factory = new TestGatewayFactory(services =>
        {
            services.RemoveAll<IEntraConfigurationSource>();
            services.AddSingleton<IEntraConfigurationSource>(configSource);
        }, new Dictionary<string, string?>
        {
            ["Gateway:Admin:AllowBootstrapKey"] = "true",
            ["Gateway:Entra:AllowedTenants:0"] = ToolCatalog.MockTenantId,
            ["Gateway:DelegatedOAuth:Enabled"] = "true",
            ["Gateway:DelegatedOAuth:RedirectUri"] = "http://127.0.0.1:5080/oauth/delegated/callback",
        });
        factory.Clock.Set(DateTimeOffset.UtcNow);
        var problems = new List<string>();

        HttpClient Bearer(string token)
        {
            var client = factory.CreateClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return client;
        }

        string EntraToken(params string[] roles) =>
            authority.CreateToken(ToolCatalog.MockTenantId, TestGatewayFactory.TestAudience, TestGatewayFactory.TestClientId, roles: roles);

        async Task Expect(string credential, Func<HttpClient> createClient, HttpStatusCode status, string? role = null)
        {
            using var client = createClient();
            using var response = await client.GetAsync("/api/admin/session");
            if (response.StatusCode != status)
            {
                problems.Add($"{credential}: expected HTTP {(int)status}, got {(int)response.StatusCode}.");
                return;
            }
            if (role is null) return;
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var actual = body.RootElement.GetProperty("role").GetString();
            if (actual != role) problems.Add($"{credential}: expected role {role}, got {actual}.");
        }

        // Every admin credential reports the role it holds. Mixed scoped roles resolve to the highest one.
        await Expect("bootstrap administrator key", () => factory.CreateAdminClient(), HttpStatusCode.OK, GatewayRoles.Administrator);
        await Expect("Entra administrator token", () => Bearer(EntraToken(GatewayRoles.Administrator)), HttpStatusCode.OK, GatewayRoles.Administrator);
        await Expect("Entra approver token", () => Bearer(EntraToken(GatewayRoles.Approver)), HttpStatusCode.OK, GatewayRoles.Approver);
        await Expect("Entra auditor token", () => Bearer(EntraToken(GatewayRoles.Auditor)), HttpStatusCode.OK, GatewayRoles.Auditor);
        await Expect("Entra operator token", () => Bearer(EntraToken(GatewayRoles.Operator)), HttpStatusCode.OK, GatewayRoles.Operator);
        await Expect("Entra token with operator and auditor roles", () => Bearer(EntraToken(GatewayRoles.Operator, GatewayRoles.Auditor)), HttpStatusCode.OK, GatewayRoles.Auditor);
        await Expect("Entra token with operator, approver and auditor roles", () => Bearer(EntraToken(GatewayRoles.Operator, GatewayRoles.Approver, GatewayRoles.Auditor)), HttpStatusCode.OK, GatewayRoles.Approver);

        // Refused: no credential, malformed or unknown credentials, and valid tokens without an admin role.
        await Expect("no credential", () => factory.CreateClient(), HttpStatusCode.Unauthorized);
        await Expect("malformed bearer value", () => Bearer("not-a-token"), HttpStatusCode.Unauthorized);
        await Expect("unregistered admin key", () => Bearer(AgentKeyService.GenerateAdminKey()), HttpStatusCode.Unauthorized);
        await Expect("valid Entra token with no gateway role", () => Bearer(EntraToken()), HttpStatusCode.Unauthorized);
        await Expect("valid Entra token with an unrelated role", () => Bearer(EntraToken("Gateway.Reader")), HttpStatusCode.Unauthorized);
        await Expect("agent API key", () => factory.CreateAgentClient(), HttpStatusCode.Forbidden);

        // A registered on-behalf-of agent: a user token from its client carries the Agent role, not an admin role.
        using var admin = factory.CreateAdminClient();
        var standardPolicyId = await StandardAgentPolicyIdAsync(admin);
        using var oboConnection = await admin.PostAsJsonAsync("/api/admin/connections", new
        {
            name = "Session matrix OBO",
            description = "Offline fixture: on-behalf-of connection for the session role matrix.",
            provider = "graph",
            tenantId = ToolCatalog.MockTenantId,
            tenantName = "Session matrix fixture tenant",
            clientId = TestGatewayFactory.TestClientId,
            authenticationMode = "onBehalfOf",
        });
        var oboConnectionId = (await CreatedAsync(oboConnection)).GetProperty("id").GetString()!;
        using var oboAgent = await admin.PostAsJsonAsync("/api/admin/agents", new
        {
            name = "Session matrix OBO agent",
            description = "Offline fixture agent for the session role matrix.",
            owner = "tests",
            clientType = "mcp-client",
            connectionId = oboConnectionId,
            policyId = standardPolicyId,
            allowedTools = new[] { "m365_user_profile" },
            allowedTenants = new[] { ToolCatalog.MockTenantId },
            entraClientId = TestGatewayFactory.TestClientId,
        });
        Assert.Equal(HttpStatusCode.Created, oboAgent.StatusCode);
        await Expect("on-behalf-of user token for a registered agent", () => Bearer(EntraToken()), HttpStatusCode.Forbidden);

        // A delegated (Mode A) session token: the session resolves to the Agent role and no admin role.
        const string delegatedTenantId = "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa";
        const string delegatedClientId = "bbbbbbbb-bbbb-4bbb-b8bb-bbbbbbbbbbbb";
        using var delegatedConnection = await admin.PostAsJsonAsync("/api/admin/connections", new
        {
            name = "Session matrix delegated",
            description = "Offline fixture: Mode A connection for the session role matrix; no live tenant.",
            provider = "graph",
            tenantId = delegatedTenantId,
            tenantName = "Session matrix delegated tenant",
            clientId = delegatedClientId,
            authenticationMode = "delegated",
        });
        var delegatedConnectionId = (await CreatedAsync(delegatedConnection)).GetProperty("id").GetString()!;
        using var delegatedPolicy = await admin.PostAsJsonAsync("/api/admin/policies", new
        {
            name = $"session-{Guid.NewGuid():N}"[..20],
            description = "Offline Mode A fixture policy for the session role matrix.",
            document = new
            {
                schemaVersion = 1,
                description = "Offline Mode A session fixture policy",
                allowedTools = new[] { "m365_user_profile" },
                deniedTools = Array.Empty<string>(),
                allowedTenants = new[] { delegatedTenantId },
                allowedAuthModes = new[] { "Delegated" },
                rules = new object[]
                {
                    new
                    {
                        id = "allow-session-reads",
                        effect = "allow",
                        tools = new[] { "*" },
                        operations = new[] { "read" },
                        authModes = new[] { "Delegated" },
                        riskLevels = new[] { "low", "medium" },
                        dataSensitivities = new[] { "public", "internal", "confidential" },
                        tenants = Array.Empty<string>(),
                        users = Array.Empty<string>(),
                        resourcePrefixes = Array.Empty<string>(),
                        timeWindowsUtc = Array.Empty<object>(),
                    },
                },
                rateLimits = new Dictionary<string, int> { ["read"] = 60, ["search"] = 30, ["write"] = 5 },
                approvalTtlMinutes = 15,
            },
            changeNote = "Created by the session role matrix fixture",
        });
        var delegatedPolicyId = (await CreatedAsync(delegatedPolicy)).GetProperty("policy").GetProperty("id").GetString()!;
        using var delegatedAgent = await admin.PostAsJsonAsync("/api/admin/agents", new
        {
            name = "Session matrix delegated agent",
            description = "Offline Mode A fixture agent for the session role matrix.",
            owner = "tests",
            clientType = "mcp-client",
            connectionId = delegatedConnectionId,
            policyId = delegatedPolicyId,
            allowedTools = new[] { "m365_user_profile" },
            allowedTenants = new[] { delegatedTenantId },
            entraClientId = (string?)null,
            allowedUserObjectIds = Array.Empty<string>(),
        });
        var delegatedAgentId = (await CreatedAsync(delegatedAgent)).GetProperty("agent").GetProperty("id").GetString()!;
        var delegatedToken = DelegatedSessionTokens.GenerateToken();
        var now = factory.Clock.GetUtcNow();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            db.DelegatedSessions.Add(new DelegatedSessionEntity
            {
                Id = DelegatedSessionTokens.GenerateSessionId(),
                TokenHash = DelegatedSessionTokens.HashToken(delegatedToken),
                AgentId = delegatedAgentId,
                ConnectionId = delegatedConnectionId,
                TenantId = delegatedTenantId,
                UserObjectId = "11111111-1111-4111-8111-111111111111",
                ClientAppId = delegatedClientId,
                CreatedAt = now,
                ExpiresAt = now.AddMinutes(15),
            });
            await db.SaveChangesAsync();
        }
        await Expect("delegated session token", () => Bearer(delegatedToken), HttpStatusCode.Forbidden);

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    private static async Task<string> StandardAgentPolicyIdAsync(HttpClient admin)
    {
        using var response = await admin.GetAsync($"/api/admin/agents/{DevDataSeeder.StandardAgentId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.GetProperty("policyId").GetString()!;
    }

    private static async Task<JsonElement> CreatedAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, text);
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    private static ClaimsPrincipal PrincipalWithRole(string role) =>
        new(new ClaimsIdentity([new Claim(ClaimTypes.Role, role)], "matrix"));

    private static async Task<bool> AllowedAsync(IAuthorizationService authorization, IReadOnlyList<string> policies, ClaimsPrincipal principal)
    {
        foreach (var policy in policies)
        {
            if (!(await authorization.AuthorizeAsync(principal, null, policy)).Succeeded) return false;
        }
        return true;
    }

    /// <summary>Method and pattern of each /api/admin endpoint, with the authorization policies it declares.</summary>
    private static IReadOnlyDictionary<string, IReadOnlyList<string>> DescribeAdminRoutes(IServiceProvider services)
    {
        var routes = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        var endpoints = services.GetServices<EndpointDataSource>()
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.RoutePattern.RawText?.StartsWith("/api/admin", StringComparison.Ordinal) == true);

        foreach (var endpoint in endpoints)
        {
            var methods = endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? [];
            var policies = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>()
                .OfType<AuthorizeAttribute>()
                .Select(authorize => authorize.Policy)
                .OfType<string>()
                .ToArray();
            foreach (var method in methods)
            {
                routes[$"{method} {endpoint.RoutePattern.RawText}"] = policies;
            }
        }
        return routes;
    }
}
