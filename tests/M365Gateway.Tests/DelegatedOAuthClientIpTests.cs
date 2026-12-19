using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.Security;
using Xunit;

namespace M365Gateway.Tests;

[Trait("Category", "Security")]
public sealed class DelegatedOAuthClientIpTests
{
    private static ClientIpResolver Resolver(params string[] trustedProxies) =>
        new(Options.Create(new GatewaySettings
        {
            Http = new HttpSettings { TrustedProxies = trustedProxies },
        }));

    private static DefaultHttpContext Context(string remote, string? forwardedFor = null)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse(remote);
        if (forwardedFor is not null) context.Request.Headers["X-Forwarded-For"] = forwardedFor;
        return context;
    }

    [Fact]
    public void Forwarded_header_is_trusted_only_from_configured_proxy_or_cidr()
    {
        var resolver = Resolver("10.0.0.0/8", "192.168.1.10", "fd00::/8");

        // Untrusted clients cannot choose their bucket via a spoofed header.
        Assert.Equal("127.0.0.1", resolver.Resolve(Context("127.0.0.1", "203.0.113.5")));
        // A trusted single proxy uses the client address it appended.
        Assert.Equal("203.0.113.9", resolver.Resolve(Context("192.168.1.10", "198.51.100.99, 203.0.113.9")));
        // A trusted CIDR chain skips trusted hops right-to-left and finds the first untrusted client.
        Assert.Equal("198.51.100.7", resolver.Resolve(Context("10.1.2.3", "198.51.100.7, 10.9.8.7")));
        // Malformed entries are ignored; no trusted forwarded address falls back to the direct peer.
        Assert.Equal("10.1.2.3", resolver.Resolve(Context("10.1.2.3", "not-an-ip, 10.9.8.7")));
        // IPv4-mapped IPv6 normalizes to the same bucket as IPv4.
        Assert.Equal("203.0.113.9", resolver.Resolve(Context("::ffff:10.1.2.3", "::ffff:203.0.113.9")));
        // IPv6 CIDR trust works and boundaries are respected.
        Assert.Equal("2001:db8::5", resolver.Resolve(Context("fd00::1", "2001:db8::5, fd00::2")));
        // A non-trusted IPv6 peer cannot supply a forwarded address.
        Assert.Equal("2001:db8::1", resolver.Resolve(Context("2001:db8::1", "10.0.0.1")));
    }
}
