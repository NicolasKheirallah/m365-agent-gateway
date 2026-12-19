using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.Security;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

[Trait("Category", "Security")]
public sealed class McpOAuthMetadataTests
{
    [Fact]
    public async Task Enabled_metadata_is_served_from_canonical_origin_and_true_mcp_challenge_advertises_it()
    {
        await using var factory = new TestGatewayFactory(extraConfig: new Dictionary<string, string?>
        {
            ["Gateway:McpOAuthMetadata:Enabled"] = "true",
            ["Gateway:PublicBaseUrl"] = "https://gateway.example.test/",
        });
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(OAuthProtectedResourceMetadata.EndpointPath);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = json.RootElement;
        Assert.Equal("https://gateway.example.test/mcp", root.GetProperty("resource").GetString());
        Assert.Equal("https://login.microsoftonline.com/organizations/v2.0",
            root.GetProperty("authorization_servers")[0].GetString());
        Assert.Equal("api://m365-gateway-tests/access_as_user",
            root.GetProperty("scopes_supported")[0].GetString());
        Assert.Equal("header", root.GetProperty("bearer_methods_supported")[0].GetString());
        Assert.Equal("M365 Agent Gateway", root.GetProperty("resource_name").GetString());

        using var mcp = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json"),
        };
        mcp.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var denied = await client.SendAsync(mcp);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        Assert.Contains(
            "resource_metadata=\"https://gateway.example.test/.well-known/oauth-protected-resource/mcp\"",
            denied.Headers.WwwAuthenticate.ToString());

        using var admin = await client.GetAsync("/api/admin/overview");
        Assert.Equal(HttpStatusCode.Unauthorized, admin.StatusCode);
        Assert.Equal("Bearer", admin.Headers.WwwAuthenticate.ToString());
    }

    [Fact]
    public async Task Metadata_is_absent_and_challenges_stay_plain_bearer_by_default()
    {
        await using var factory = new TestGatewayFactory();
        using var client = factory.CreateClient();
        using var metadata = await client.GetAsync(OAuthProtectedResourceMetadata.EndpointPath);
        Assert.Equal(HttpStatusCode.NotFound, metadata.StatusCode);

        using var mcp = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json"),
        };
        using var denied = await client.SendAsync(mcp);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        Assert.Equal("Bearer", denied.Headers.WwwAuthenticate.ToString());
    }

    [Fact]
    public void Metadata_rejects_insecure_or_noncanonical_origins_and_builds_guid_audience_scope()
    {
        var settings = new GatewaySettings
        {
            PublicBaseUrl = "http://gateway.example.test",
            McpOAuthMetadata = new McpOAuthMetadataSettings { Enabled = true },
            Entra = new EntraSettings { GatewayAudience = "aaaaaaaa-1111-4111-8111-aaaaaaaaaaaa", ApiScope = "access_as_user" },
        };
        Assert.Null(OAuthProtectedResourceMetadata.TryCreate(settings, allowLoopbackHttp: true, out _));

        settings.PublicBaseUrl = "http://127.0.0.1:5080";
        var loopbackMetadata = OAuthProtectedResourceMetadata.TryCreate(settings, allowLoopbackHttp: true, out _);
        Assert.NotNull(loopbackMetadata);
        Assert.Equal("http://127.0.0.1:5080/mcp", loopbackMetadata!.Resource);
        Assert.Equal("api://aaaaaaaa-1111-4111-8111-aaaaaaaaaaaa/access_as_user", loopbackMetadata.ScopesSupported[0]);
        Assert.Null(OAuthProtectedResourceMetadata.TryCreate(settings, allowLoopbackHttp: false, out _));

        settings.PublicBaseUrl = "https://user:pass@gateway.example.test/?x=1";
        Assert.Null(OAuthProtectedResourceMetadata.TryCreate(settings, allowLoopbackHttp: false, out _));
        settings.PublicBaseUrl = "https://gateway.example.test/base";
        Assert.Null(OAuthProtectedResourceMetadata.TryCreate(settings, allowLoopbackHttp: false, out _));

        settings.PublicBaseUrl = "https://gateway.example.test";
        settings.Entra.ApiScope = "access_as_user extra";
        Assert.Null(OAuthProtectedResourceMetadata.TryCreate(settings, allowLoopbackHttp: false, out _));
        settings.Entra.ApiScope = "access\"user";
        Assert.Null(OAuthProtectedResourceMetadata.TryCreate(settings, allowLoopbackHttp: false, out _));
    }

    [Fact]
    public async Task Enabled_metadata_with_unsafe_public_origin_fails_startup()
    {
        await using var factory = new TestGatewayFactory(extraConfig: new Dictionary<string, string?>
        {
            ["Gateway:McpOAuthMetadata:Enabled"] = "true",
            ["Gateway:PublicBaseUrl"] = "http://gateway.example.test",
        });
        var error = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
        Assert.Contains("McpOAuthMetadata", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Production_metadata_requires_https_canonical_origin_at_startup()
    {
        await using var factory = new TestGatewayFactory(
            extraConfig: new Dictionary<string, string?>
            {
                ["Gateway:McpOAuthMetadata:Enabled"] = "true",
                ["Gateway:PublicBaseUrl"] = "http://127.0.0.1:5080",
                ["AllowedHosts"] = "localhost;127.0.0.1;[::1]",
            },
            environmentName: "Production");
        var error = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
        Assert.Contains("McpOAuthMetadata", error.Message, StringComparison.Ordinal);
    }
}
