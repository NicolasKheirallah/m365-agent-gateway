using System.Net;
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

        // Untrusted forwarding headers cannot override the validated Host header.
        using var forwarded = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        forwarded.Headers.Host = "127.0.0.1:5080";
        forwarded.Headers.Add("X-Forwarded-Host", "attacker.example");
        using var stillGood = await client.SendAsync(forwarded);
        Assert.Equal(HttpStatusCode.OK, stillGood.StatusCode);
    }
}
