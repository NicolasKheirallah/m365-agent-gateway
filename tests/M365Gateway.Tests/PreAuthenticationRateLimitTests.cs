using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.RateLimiting;
using M365Gateway.Infrastructure.Security;
using M365Gateway.Server.Middleware;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

[Trait("Category", "Security")]
public sealed class PreAuthenticationRateLimitTests
{
    [Fact]
    public void Limiter_allows_the_configured_count_per_client_per_minute_then_refuses_with_retry_after_and_resets()
    {
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 18, 21, 0, 15, TimeSpan.Zero));
        var limiter = new PreAuthenticationRateLimiter(clock);

        for (var index = 0; index < 3; index++)
        {
            Assert.True(limiter.Acquire("203.0.113.5", 3).Allowed);
        }
        var denied = limiter.Acquire("203.0.113.5", 3);
        Assert.False(denied.Allowed);
        Assert.Equal(45, denied.RetryAfterSeconds); // 60 - 15 seconds already elapsed in this minute.
        Assert.True(limiter.Acquire("198.51.100.9", 3).Allowed); // Other clients keep their own budget.

        clock.Advance(TimeSpan.FromSeconds(45));
        Assert.True(limiter.Acquire("203.0.113.5", 3).Allowed);
    }

    [Fact]
    public void Tracked_clients_are_bounded_and_clients_beyond_the_bound_share_one_limited_bucket()
    {
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 18, 21, 0, 0, TimeSpan.Zero));
        var limiter = new PreAuthenticationRateLimiter(clock);
        for (var index = 0; index < PreAuthenticationRateLimiter.MaxTrackedClients; index++)
        {
            limiter.Acquire($"10.{(index >> 16) & 255}.{(index >> 8) & 255}.{index & 255}", 5);
        }
        Assert.Equal(PreAuthenticationRateLimiter.MaxTrackedClients, limiter.TrackedClients);

        // A flood of new client addresses within one minute cannot grow memory and is limited in aggregate.
        var allowed = Enumerable.Range(0, 100).Count(index => limiter.Acquire($"172.16.{index / 256}.{index % 256}", 5).Allowed);
        Assert.Equal(5, allowed);
        Assert.Equal(PreAuthenticationRateLimiter.MaxTrackedClients, limiter.TrackedClients);
    }

    [Fact]
    public void Expired_windows_are_purged_when_the_table_is_full_so_later_clients_get_their_own_bucket()
    {
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 18, 21, 0, 0, TimeSpan.Zero));
        var limiter = new PreAuthenticationRateLimiter(clock);
        for (var index = 0; index < PreAuthenticationRateLimiter.MaxTrackedClients; index++)
        {
            limiter.Acquire($"10.{(index >> 16) & 255}.{(index >> 8) & 255}.{index & 255}", 5);
        }

        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.True(limiter.Acquire("192.0.2.77", 1).Allowed);
        Assert.False(limiter.Acquire("192.0.2.77", 1).Allowed);
        Assert.Equal(1, limiter.TrackedClients);
    }

    [Fact]
    public async Task Middleware_limits_protected_paths_per_resolved_client_ip_and_never_limits_health()
    {
        var settings = Options.Create(new GatewaySettings
        {
            Http = new HttpSettings { PreAuthRequestsPerMinute = 2, TrustedProxies = ["10.0.0.0/8"] },
        });
        var resolver = new ClientIpResolver(settings);
        var limiter = new PreAuthenticationRateLimiter(TimeProvider.System);
        var downstreamCalls = 0;
        var middleware = new PreAuthenticationRateLimitMiddleware(context =>
        {
            downstreamCalls++;
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        });

        // Spoofed X-Forwarded-For from an untrusted peer cannot choose a fresh bucket.
        var first = Context("198.51.100.7", "/mcp", "203.0.113.1");
        var second = Context("198.51.100.7", "/mcp", "203.0.113.2");
        var third = Context("198.51.100.7", "/mcp", "203.0.113.3");
        await middleware.InvokeAsync(first, settings, resolver, limiter);
        await middleware.InvokeAsync(second, settings, resolver, limiter);
        await middleware.InvokeAsync(third, settings, resolver, limiter);
        Assert.Equal(2, downstreamCalls);
        Assert.Equal(StatusCodes.Status429TooManyRequests, third.Response.StatusCode);
        Assert.True(int.TryParse(third.Response.Headers["Retry-After"], out var retryAfter) && retryAfter is >= 1 and <= 60);
        third.Response.Body.Position = 0;
        using var body = JsonDocument.Parse(third.Response.Body);
        Assert.Equal("rate_limited", body.RootElement.GetProperty("error").GetString());

        // The budget is shared by every protected prefix for the same client.
        var admin = Context("198.51.100.7", "/api/admin/policies");
        await middleware.InvokeAsync(admin, settings, resolver, limiter);
        Assert.Equal(StatusCodes.Status429TooManyRequests, admin.Response.StatusCode);
        var oauth = Context("198.51.100.7", "/oauth/delegated/authorize");
        await middleware.InvokeAsync(oauth, settings, resolver, limiter);
        Assert.Equal(StatusCodes.Status429TooManyRequests, oauth.Response.StatusCode);
        Assert.Equal(2, downstreamCalls);

        // Health is exempt even for a client that is already limited.
        var health = Context("198.51.100.7", "/health/ready");
        await middleware.InvokeAsync(health, settings, resolver, limiter);
        Assert.Equal(3, downstreamCalls);
        Assert.Equal(StatusCodes.Status401Unauthorized, health.Response.StatusCode);

        // A trusted proxy's forwarded client is a separate bucket.
        var forwarded = Context("10.1.2.3", "/mcp", "203.0.113.50");
        await middleware.InvokeAsync(forwarded, settings, resolver, limiter);
        Assert.Equal(4, downstreamCalls);
    }

    [Fact]
    public async Task Ipv6_clients_are_limited_per_64_bit_network_because_one_client_controls_all_its_addresses()
    {
        var settings = Options.Create(new GatewaySettings { Http = new HttpSettings { PreAuthRequestsPerMinute = 2 } });
        var resolver = new ClientIpResolver(settings);
        var limiter = new PreAuthenticationRateLimiter(TimeProvider.System);
        var middleware = new PreAuthenticationRateLimitMiddleware(_ => Task.CompletedTask);

        var last = Context("2001:db8:1:1::3", "/mcp");
        await middleware.InvokeAsync(Context("2001:db8:1:1::1", "/mcp"), settings, resolver, limiter);
        await middleware.InvokeAsync(Context("2001:db8:1:1:ffff::2", "/mcp"), settings, resolver, limiter);
        await middleware.InvokeAsync(last, settings, resolver, limiter);
        Assert.Equal(StatusCodes.Status429TooManyRequests, last.Response.StatusCode);

        var otherNetwork = Context("2001:db8:1:2::1", "/mcp");
        await middleware.InvokeAsync(otherNetwork, settings, resolver, limiter);
        Assert.Equal(StatusCodes.Status200OK, otherNetwork.Response.StatusCode);
    }

    [Fact]
    public async Task Gateway_refuses_requests_over_the_pre_authentication_limit_on_protected_paths_only()
    {
        using var factory = new TestGatewayFactory(extraConfig: new Dictionary<string, string?>
        {
            ["Gateway:Http:PreAuthRequestsPerMinute"] = "3",
        });
        using var client = factory.CreateClient();

        for (var index = 0; index < 3; index++)
        {
            using var response = await client.GetAsync("/api/admin/policies");
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
        using var limited = await client.GetAsync("/api/admin/policies");
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.True(limited.Headers.TryGetValues("Retry-After", out var retryValues));
        Assert.True(int.TryParse(retryValues!.Single(), out var seconds) && seconds is >= 1 and <= 60);
        Assert.Equal("no-store", limited.Headers.CacheControl?.ToString());

        using var mcp = await client.PostAsync("/mcp", new StringContent("{}", System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.TooManyRequests, mcp.StatusCode);

        for (var index = 0; index < 5; index++)
        {
            using var health = await client.GetAsync("/health/live");
            Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        }
    }

    [Fact]
    public void Pre_authentication_limit_outside_0_to_100000_refuses_startup()
    {
        using var factory = new TestGatewayFactory(extraConfig: new Dictionary<string, string?>
        {
            ["Gateway:Http:PreAuthRequestsPerMinute"] = "-1",
        });
        var error = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
        Assert.Contains("PreAuthRequestsPerMinute", error.Message, StringComparison.Ordinal);
    }

    private static DefaultHttpContext Context(string peer, string path, string? forwardedFor = null)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse(peer);
        context.Request.Path = path;
        if (forwardedFor is not null) context.Request.Headers["X-Forwarded-For"] = forwardedFor;
        context.Response.Body = new MemoryStream();
        return context;
    }
}
