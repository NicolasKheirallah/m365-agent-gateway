using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Routing;
using M365Gateway.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>Generated OpenAPI document for /api/admin (AGW-DX-002): access, coverage and no credentials.</summary>
public sealed class AdminOpenApiTests : IDisposable
{
    private const string DocumentPath = "/api/admin/openapi.json";
    private const string DocumentRouteTemplate = "/api/admin/{documentName}.json";

    private readonly TestGatewayFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task The_document_is_refused_without_a_credential_and_to_agents()
    {
        using (var anonymous = _factory.CreateClient())
        using (var response = await anonymous.GetAsync(DocumentPath))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
        using (var agent = _factory.CreateAgentClient())
        using (var response = await agent.GetAsync(DocumentPath))
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
    }

    [Fact]
    public async Task The_document_is_openapi_3_for_the_admin_api_only()
    {
        using var admin = _factory.CreateAdminClient();
        using var response = await admin.GetAsync(DocumentPath);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;
        Assert.StartsWith("3.", root.GetProperty("openapi").GetString(), StringComparison.Ordinal);
        Assert.Equal("M365 Agent Gateway admin API", root.GetProperty("info").GetProperty("title").GetString());
        Assert.All(root.GetProperty("paths").EnumerateObject().Select(path => path.Name),
            path => Assert.StartsWith("/api/admin", path, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Every_admin_route_appears_in_the_document_under_its_method()
    {
        var routes = DescribeAdminRoutes();
        using var admin = _factory.CreateAdminClient();
        using var response = await admin.GetAsync(DocumentPath);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var paths = document.RootElement.GetProperty("paths");

        var missing = new List<string>();
        foreach (var (method, pattern) in routes)
        {
            // The document describes the admin API. It does not describe itself.
            if (pattern == DocumentRouteTemplate) continue;
            if (!paths.TryGetProperty(pattern, out var item) || !item.TryGetProperty(method.ToLowerInvariant(), out _))
            {
                missing.Add($"{method} {pattern}");
            }
        }
        Assert.NotEmpty(routes);
        Assert.Empty(missing);
        Assert.False(paths.TryGetProperty(DocumentRouteTemplate, out _), "The document should not describe its own route.");
    }

    [Fact]
    public async Task The_document_carries_no_credentials_and_no_example_values()
    {
        using var admin = _factory.CreateAdminClient();
        using var response = await admin.GetAsync(DocumentPath);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();

        Assert.DoesNotContain(_factory.AdminKey, body, StringComparison.Ordinal);
        Assert.DoesNotContain("\"example\"", body, StringComparison.Ordinal);
        Assert.DoesNotContain("\"examples\"", body, StringComparison.Ordinal);
    }

    private IReadOnlyList<(string Method, string Pattern)> DescribeAdminRoutes() =>
        _factory.Services.GetServices<EndpointDataSource>()
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.RoutePattern.RawText?.StartsWith("/api/admin", StringComparison.Ordinal) == true)
            .SelectMany(endpoint => (endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? [])
                .Select(method => (Method: method, Pattern: endpoint.RoutePattern.RawText!)))
            .Distinct()
            .ToList();
}
