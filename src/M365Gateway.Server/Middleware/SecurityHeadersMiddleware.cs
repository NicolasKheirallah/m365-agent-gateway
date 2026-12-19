using Microsoft.Extensions.Options;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.Security;

namespace M365Gateway.Server.Middleware;

/// <summary>
/// Baseline browser and caching protections. The admin console never needs third-party
/// scripts or embedded frames; inline styles are required by Fluent UI's Griffel runtime.
/// </summary>
public sealed class SecurityHeadersMiddleware(RequestDelegate next, IOptions<GatewaySettings> settings)
{
    public const string ContentSecurityPolicy =
        "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; " +
        "font-src 'self' data:; connect-src 'self'; object-src 'none'; frame-ancestors 'none'; base-uri 'self'; form-action 'self'";

    public async Task InvokeAsync(HttpContext context)
    {
        var headers = context.Response.Headers;
        headers["X-Content-Type-Options"] = "nosniff";
        headers["X-Frame-Options"] = "DENY";
        headers["X-Robots-Tag"] = "noindex, nofollow";
        headers["X-Permitted-Cross-Domain-Policies"] = "none";
        headers["Referrer-Policy"] = "no-referrer";
        headers["Cross-Origin-Opener-Policy"] = "same-origin";
        headers["Cross-Origin-Resource-Policy"] = "same-origin";
        if (context.Request.IsHttps || IsTrustedForwardedHttps(context))
        {
            headers["Strict-Transport-Security"] = "max-age=31536000; includeSubDomains";
        }
        headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=(), payment=(), usb=()";
        headers["Content-Security-Policy"] = ContentSecurityPolicy;
        if (context.Request.Path.StartsWithSegments("/api") ||
            context.Request.Path.StartsWithSegments("/mcp") ||
            context.Request.Path.StartsWithSegments(OAuthProtectedResourceMetadata.EndpointPath) ||
            context.Request.Path.StartsWithSegments("/oauth") ||
            context.Request.Path.Equals("/admin", StringComparison.OrdinalIgnoreCase) ||
            context.Request.Path.Equals("/admin/", StringComparison.OrdinalIgnoreCase) ||
            context.Request.Path.Equals("/admin/index.html", StringComparison.OrdinalIgnoreCase))
        {
            headers.CacheControl = "no-store";
            headers.Pragma = "no-cache";
        }
        await next(context);
    }

    /// <summary>
    /// The supported TLS-terminating ingress forwards plain HTTP. Honour X-Forwarded-Proto only
    /// when the direct peer is explicitly trusted and the rightmost (proxy-appended) value is
    /// exactly https; untrusted peers and leading client-supplied values cannot force HSTS.
    /// </summary>
    private bool IsTrustedForwardedHttps(HttpContext context)
    {
        if (!ClientIpResolver.IsTrustedProxy(context.Connection.RemoteIpAddress, settings.Value.Http.TrustedProxies))
        {
            return false;
        }
        var header = context.Request.Headers["X-Forwarded-Proto"].ToString();
        if (string.IsNullOrWhiteSpace(header)) return false;
        var values = header.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return values.Length > 0 && values[^1].Equals("https", StringComparison.OrdinalIgnoreCase);
    }
}
