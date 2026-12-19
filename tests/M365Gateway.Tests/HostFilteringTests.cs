using System.Net;
using System.Text;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

[Trait("Category", "Security")]
public sealed class HostFilteringTests
{
    [Fact]
    public async Task Unlisted_host_header_is_rejected_and_loopback_host_is_accepted()
    {
        await using var factory = new TestGatewayFactory();
        using var client = factory.CreateClient();

        using var rejected = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        rejected.Headers.Host = "attacker.example";
        using var bad = await client.SendAsync(rejected);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        using var allowed = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        allowed.Headers.Host = "localhost:5080";
        using var good = await client.SendAsync(allowed);
        Assert.Equal(HttpStatusCode.OK, good.StatusCode);

        using var ipv6 = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        ipv6.Headers.Host = "[::1]:5080";
        using var ipv6Good = await client.SendAsync(ipv6);
        Assert.Equal(HttpStatusCode.OK, ipv6Good.StatusCode);

        // Untrusted forwarding headers cannot override the validated Host header.
        using var forwarded = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        forwarded.Headers.Host = "127.0.0.1:5080";
        forwarded.Headers.Add("X-Forwarded-Host", "attacker.example");
        using var stillGood = await client.SendAsync(forwarded);
        Assert.Equal(HttpStatusCode.OK, stillGood.StatusCode);
    }

    [Fact]
    public async Task Foreign_browser_origin_on_mcp_is_rejected_while_configured_or_request_origin_and_no_origin_reach_auth()
    {
        await using var factory = new TestGatewayFactory(extraConfig: new Dictionary<string, string?>
        {
            ["Gateway:PublicBaseUrl"] = "https://gateway.example.test",
        });
        using var client = factory.CreateClient();

        static HttpRequestMessage Mcp(string? origin)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json"),
            };
            if (origin is not null) request.Headers.Add("Origin", origin);
            return request;
        }

        using var foreign = await client.SendAsync(Mcp("https://attacker.example"));
        Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);
        using var body = System.Text.Json.JsonDocument.Parse(await foreign.Content.ReadAsStringAsync());
        Assert.Equal("forbidden_origin", body.RootElement.GetProperty("error").GetString());

        using var opaque = await client.SendAsync(Mcp("null"));
        Assert.Equal(HttpStatusCode.Forbidden, opaque.StatusCode);

        using var multi = await client.SendAsync(Mcp("https://gateway.example.test, https://attacker.example"));
        Assert.Equal(HttpStatusCode.Forbidden, multi.StatusCode);
        using var nonRoot = await client.SendAsync(Mcp("https://gateway.example.test/admin"));
        Assert.Equal(HttpStatusCode.Forbidden, nonRoot.StatusCode);
        using var withUserInfo = await client.SendAsync(Mcp("https://user:pass@gateway.example.test"));
        Assert.Equal(HttpStatusCode.Forbidden, withUserInfo.StatusCode);

        using var configured = await client.SendAsync(Mcp("https://gateway.example.test"));
        Assert.Equal(HttpStatusCode.Unauthorized, configured.StatusCode);

        using var explicitDefaultPort = await client.SendAsync(Mcp("HTTPS://GATEWAY.EXAMPLE.TEST:443"));
        Assert.Equal(HttpStatusCode.Unauthorized, explicitDefaultPort.StatusCode);

        using var requestOrigin = await client.SendAsync(Mcp("http://localhost"));
        Assert.Equal(HttpStatusCode.Unauthorized, requestOrigin.StatusCode);

        using var nonBrowser = await client.SendAsync(Mcp(null));
        Assert.Equal(HttpStatusCode.Unauthorized, nonBrowser.StatusCode);
    }

    [Fact]
    public async Task Production_refuses_wildcard_or_empty_allowed_hosts_at_startup()
    {
        await using var wildcard = new TestGatewayFactory(
            extraConfig: new Dictionary<string, string?> { ["AllowedHosts"] = "localhost;*" },
            environmentName: "Production");
        var wildcardError = Assert.Throws<InvalidOperationException>(() => wildcard.CreateClient());
        Assert.Contains("AllowedHosts", wildcardError.Message, StringComparison.Ordinal);

        await using var empty = new TestGatewayFactory(
            extraConfig: new Dictionary<string, string?> { ["AllowedHosts"] = " " },
            environmentName: "Production");
        var emptyError = Assert.Throws<InvalidOperationException>(() => empty.CreateClient());
        Assert.Contains("AllowedHosts", emptyError.Message, StringComparison.Ordinal);
    }
}
