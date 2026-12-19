using System.Globalization;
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

        var decision = limiter.Acquire(resolver.Resolve(context), limit);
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

    private static bool IsProtectedPath(PathString path) =>
        ProtectedPrefixes.Any(prefix => path.StartsWithSegments(prefix, StringComparison.OrdinalIgnoreCase));
}
