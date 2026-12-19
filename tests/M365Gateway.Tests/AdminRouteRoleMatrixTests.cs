using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using M365Gateway.Core.Auth;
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

    private static readonly string[] Roles =
    [
        GatewayRoles.Administrator, GatewayRoles.Approver, GatewayRoles.Auditor, GatewayRoles.Operator, GatewayRoles.Agent,
    ];

    /// <summary>The only roles allowed on each /api/admin route. Add an entry when adding a route.</summary>
    private static readonly IReadOnlyDictionary<string, string[]> ExpectedRoles = new Dictionary<string, string[]>(StringComparer.Ordinal)
    {
        ["GET /api/admin/session"] = AdministratorOnly,
        ["GET /api/admin/overview"] = AdministratorOnly,
        ["GET /api/admin/agents"] = AdministratorAndOperator,
        ["POST /api/admin/agents"] = AdministratorOnly,
        ["GET /api/admin/agents/{id}"] = AdministratorAndOperator,
        ["PUT /api/admin/agents/{id}"] = AdministratorOnly,
        ["POST /api/admin/agents/{id}/disable"] = AdministratorAndOperator,
        ["POST /api/admin/agents/{id}/enable"] = AdministratorAndOperator,
        ["POST /api/admin/agents/{id}/revoke"] = AdministratorOnly,
        ["POST /api/admin/agents/{id}/rotate-key"] = AdministratorOnly,
        ["GET /api/admin/connections"] = AdministratorOnly,
        ["POST /api/admin/connections"] = AdministratorOnly,
        ["PUT /api/admin/connections/{id}"] = AdministratorOnly,
        ["POST /api/admin/connections/{id}/disable"] = AdministratorOnly,
        ["POST /api/admin/connections/{id}/enable"] = AdministratorOnly,
        ["POST /api/admin/connections/{id}/test"] = AdministratorOnly,
        ["GET /api/admin/tools"] = AdministratorOnly,
        ["POST /api/admin/tools/{name}/validate"] = AdministratorOnly,
        ["GET /api/admin/policies"] = AdministratorOnly,
        ["POST /api/admin/policies"] = AdministratorOnly,
        ["GET /api/admin/policies/{id}"] = AdministratorOnly,
        ["GET /api/admin/policies/{id}/history"] = AdministratorOnly,
        ["PUT /api/admin/policies/{id}"] = AdministratorOnly,
        ["POST /api/admin/policies/simulate"] = AdministratorOnly,
        ["GET /api/admin/approvals"] = AdministratorApproverAuditor,
        ["GET /api/admin/approvals/{id}"] = AdministratorAndApprover,
        ["POST /api/admin/approvals/{id}/approve"] = AdministratorAndApprover,
        ["POST /api/admin/approvals/{id}/reject"] = AdministratorAndApprover,
        ["GET /api/admin/audit"] = AdministratorAndAuditor,
        ["GET /api/admin/audit/export"] = AdministratorAndAuditor,
        ["GET /api/admin/audit/verify"] = AdministratorAndAuditor,
        ["GET /api/admin/controls"] = AdministratorAndAuditor,
        ["PUT /api/admin/controls"] = AdministratorOnly,
        ["GET /api/admin/security"] = AdministratorOnly,
        ["GET /api/admin/delegated-sessions"] = AdministratorOnly,
        ["POST /api/admin/delegated-sessions/{id}/revoke"] = AdministratorOnly,
        ["GET /api/admin/diagnostics"] = AdministratorOnly,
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
