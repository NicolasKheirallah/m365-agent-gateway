using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Options;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.RateLimiting;
using M365Gateway.Infrastructure.Security;

namespace M365Gateway.Server.Middleware;

/// <summary>
/// AGW-SEC-012. Limits unauthenticated request floods per resolved client IP before any bearer or
/// agent-key work runs, on the MCP, admin API and delegated OAuth paths. The client key comes from
/// <see cref="ClientIpResolver"/>, which honours X-Forwarded-For only from configured trusted proxies.
/// Health endpoints are outside these prefixes and are never limited.
/// </summary>
public sealed class PreAuthenticationRateLimitMiddleware(RequestDelegate next)
{
    private static readonly string[] ProtectedPrefixes = ["/mcp", "/api/admin", "/oauth/delegated"];

    public async Task InvokeAsync(
        HttpContext context,
        IOptions<GatewaySettings> settings,
        ClientIpResolver resolver,
        PreAuthenticationRateLimiter limiter)
    {
        var limit = settings.Value.Http.PreAuthRequestsPerMinute;
        if (limit == 0 || !IsProtectedPath(context.Request.Path))
        {
            await next(context);
            return;
        }

        var decision = limiter.Acquire(ClientKey(resolver.Resolve(context)), limit);
        if (decision.Allowed)
        {
            await next(context);
            return;
        }

        context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        context.Response.Headers["Retry-After"] = decision.RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
        context.Response.Headers.CacheControl = "no-store";
        context.Response.ContentType = "application/json; charset=utf-8";
        await context.Response.WriteAsync(
            JsonSerializer.Serialize(new
            {
                error = "rate_limited",
                message = "Too many requests from this client. Wait for the Retry-After delay and try again.",
            }),
            context.RequestAborted);
    }

    /// <summary>One IPv6 client usually controls a whole /64, so a per-address key would be trivial to rotate past.</summary>
    private static string ClientKey(string clientIp)
    {
        if (!IPAddress.TryParse(clientIp, out var address) || address.AddressFamily != AddressFamily.InterNetworkV6) return clientIp;
        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return $"{new IPAddress(bytes)}/64";
    }

    private static bool IsProtectedPath(PathString path) =>
        ProtectedPrefixes.Any(prefix => path.StartsWithSegments(prefix, StringComparison.OrdinalIgnoreCase));
}
