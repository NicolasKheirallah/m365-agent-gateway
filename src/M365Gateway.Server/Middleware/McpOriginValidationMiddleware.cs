using System.Text.Json;
using Microsoft.Extensions.Options;
using M365Gateway.Infrastructure.Configuration;

namespace M365Gateway.Server.Middleware;

/// <summary>
/// Browser-originated MCP requests may only come from the request origin or the configured
/// canonical PublicBaseUrl origin. Non-browser clients omit Origin and continue to bearer auth.
/// </summary>
public sealed class McpOriginValidationMiddleware(RequestDelegate next, IOptions<GatewaySettings> settings)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (!context.Request.Path.StartsWithSegments("/mcp") ||
            !context.Request.Headers.TryGetValue("Origin", out var values))
        {
            await next(context);
            return;
        }
        string originHeader = values.ToString();
        if (!IsAllowedOrigin(originHeader, context))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            context.Response.ContentType = "application/json; charset=utf-8";
            context.Response.Headers.CacheControl = "no-store";
            await context.Response.WriteAsync(
                JsonSerializer.Serialize(new { error = "forbidden_origin", message = "The request origin is not allowed." }),
                context.RequestAborted);
            return;
        }
        await next(context);
    }

    private bool IsAllowedOrigin(string originHeader, HttpContext context)
    {
        if (string.IsNullOrWhiteSpace(originHeader) ||
            !Uri.TryCreate(originHeader, UriKind.Absolute, out var origin) ||
            (origin.Scheme != Uri.UriSchemeHttp && origin.Scheme != Uri.UriSchemeHttps) ||
            !string.IsNullOrEmpty(origin.UserInfo) ||
            !string.IsNullOrEmpty(origin.Query) ||
            !string.IsNullOrEmpty(origin.Fragment) ||
            origin.AbsolutePath != "/")
        {
            return false;
        }
        var normalized = origin.GetLeftPart(UriPartial.Authority);
        var requestOrigin = $"{context.Request.Scheme}://{context.Request.Host}";
        if (string.Equals(normalized, requestOrigin, StringComparison.OrdinalIgnoreCase)) return true;
        if (!Uri.TryCreate(settings.Value.PublicBaseUrl, UriKind.Absolute, out var publicBase) ||
            (publicBase.Scheme != Uri.UriSchemeHttp && publicBase.Scheme != Uri.UriSchemeHttps) ||
            !string.IsNullOrEmpty(publicBase.UserInfo) ||
            !string.IsNullOrEmpty(publicBase.Query) ||
            !string.IsNullOrEmpty(publicBase.Fragment) ||
            !(publicBase.AbsolutePath == "/" || publicBase.AbsolutePath.Length == 0))
        {
            return false;
        }
        return string.Equals(normalized, publicBase.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase);
    }
}
