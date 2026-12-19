using System.Globalization;
using System.Net;
using System.Text;
using M365Gateway.Infrastructure.RateLimiting;
using M365Gateway.Infrastructure.Security;

namespace M365Gateway.Server.Endpoints;

/// <summary>
/// Opt-in Mode A authorization-code + PKCE browser endpoints. The callback uses Entra
/// response_mode=form_post so authorization codes and state never appear in URLs or request logs.
/// The upstream Microsoft token is never rendered; only a one-time gateway session credential is.
/// </summary>
public static class DelegatedOAuthEndpoints
{
    private const int AuthorizeRateLimitPerMinute = 30;
    private const int CallbackRateLimitPerMinute = 30;

    public static IEndpointRouteBuilder MapDelegatedOAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var oauth = app.MapGroup("/oauth/delegated");
        oauth.MapGet("/authorize", AuthorizeAsync);
        oauth.MapPost("/callback", CallbackAsync).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(16 * 1024));
        return app;
    }

    private static async Task<IResult> AuthorizeAsync(
        HttpContext http,
        DelegatedOAuthService oauth,
        IRateLimiter rateLimiter,
        ClientIpResolver clientIpResolver,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        if (!AllowRequest(http, rateLimiter, clientIpResolver, timeProvider, "delegated-authorize", AuthorizeRateLimitPerMinute))
        {
            return RateLimitedPage();
        }
        var agentIds = http.Request.Query["agentId"];
        var agentId = agentIds.Count == 1 ? agentIds[0] : null;
        var result = await oauth.StartAsync(agentId, cancellationToken);
        if (!result.Success || string.IsNullOrWhiteSpace(result.AuthorizationUrl))
        {
            return HtmlPage(
                StatusCodes.Status400BadRequest,
                "Delegated sign-in unavailable",
                result.SafeMessage ?? "Interactive delegated sign-in is unavailable.");
        }
        http.Response.StatusCode = StatusCodes.Status302Found;
        http.Response.Headers.Location = result.AuthorizationUrl;
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers.Pragma = "no-cache";
        return Results.Empty;
    }

    private static async Task<IResult> CallbackAsync(
        HttpContext http,
        DelegatedOAuthService oauth,
        IRateLimiter rateLimiter,
        ClientIpResolver clientIpResolver,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        if (!AllowRequest(http, rateLimiter, clientIpResolver, timeProvider, "delegated-callback", CallbackRateLimitPerMinute))
        {
            return RateLimitedPage();
        }
        if (!http.Request.HasFormContentType)
        {
            return HtmlPage(
                StatusCodes.Status400BadRequest,
                "Delegated sign-in failed",
                "Microsoft Entra did not return a form-post callback. Start a new delegated sign-in.");
        }
        IFormCollection form;
        try
        {
            form = await http.Request.ReadFormAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or BadHttpRequestException)
        {
            return HtmlPage(
                StatusCodes.Status400BadRequest,
                "Delegated sign-in failed",
                "The callback form could not be read. Start a new delegated sign-in.");
        }

        var stateValues = form["state"];
        var codeValues = form["code"];
        var errorValues = form["error"];
        if (stateValues.Count != 1 || codeValues.Count > 1 || errorValues.Count > 1)
        {
            return HtmlPage(
                StatusCodes.Status400BadRequest,
                "Delegated sign-in failed",
                "The delegated sign-in callback was malformed. Start a new sign-in.");
        }
        var result = await oauth.CompleteAsync(
            stateValues[0],
            codeValues.Count == 1 ? codeValues[0] : null,
            errorValues.Count == 1 ? errorValues[0] : null,
            cancellationToken);
        if (!result.Success || result.Session is null || string.IsNullOrWhiteSpace(result.GatewayToken))
        {
            return HtmlPage(
                StatusCodes.Status400BadRequest,
                "Delegated sign-in failed",
                result.SafeMessage ?? "Delegated sign-in failed. No session was issued.");
        }

        var token = WebUtility.HtmlEncode(result.GatewayToken);
        var agent = WebUtility.HtmlEncode(result.Session.AgentId);
        var user = WebUtility.HtmlEncode(result.Session.UserPrincipalName ?? result.Session.UserObjectId);
        var expires = WebUtility.HtmlEncode(result.Session.ExpiresAt.ToUniversalTime().ToString("u", CultureInfo.InvariantCulture));
        var html =
            "<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\">" +
            "<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">" +
            "<meta name=\"referrer\" content=\"no-referrer\"><title>Delegated session issued</title>" +
            "<style>body{font-family:system-ui,-apple-system,sans-serif;max-width:46rem;margin:3rem auto;padding:0 1.25rem;line-height:1.55;color:#1b1b1b}" +
            "code{display:block;padding:.85rem;background:#f3f2f1;border:1px solid #c8c6c4;border-radius:6px;word-break:break-all;font-size:.9rem}" +
            ".warn{border-left:4px solid #bc4b09;padding:.75rem 1rem;background:#fff4ce}h1{font-size:1.45rem}</style></head><body>" +
            "<h1>Delegated session issued</h1>" +
            $"<p>Signed-in user: <strong>{user}</strong> · Agent binding: <code style=\"display:inline;padding:.15rem .35rem\">{agent}</code></p>" +
            "<div class=\"warn\"><strong>Copy this gateway session credential now.</strong> It is shown once and cannot be recovered. " +
            "It is an opaque gateway credential for the MCP <code style=\"display:inline;padding:.1rem .3rem\">Authorization: Bearer</code> header, not a Microsoft Entra token, " +
            "and it cannot access the gateway admin API. Store it only in a protected client environment variable; never paste it into chat, source control, or logs.</div>" +
            $"<p><code id=\"delegated-session-token\">{token}</code></p>" +
            $"<p>Expires at <strong>{expires}</strong>. Write tools still require human approval. Revoke active sessions in the gateway admin API or console.</p>" +
            "</body></html>";
        return HtmlPage(StatusCodes.Status200OK, "Delegated session issued", html, rawHtml: true);
    }

    private static bool AllowRequest(
        HttpContext http,
        IRateLimiter rateLimiter,
        ClientIpResolver clientIpResolver,
        TimeProvider timeProvider,
        string bucket,
        int limitPerMinute)
    {
        var address = clientIpResolver.Resolve(http);
        var decision = rateLimiter.Acquire($"{bucket}:{address}", limitPerMinute, timeProvider.GetUtcNow());
        if (decision.Allowed) return true;
        http.Response.Headers.RetryAfter = decision.RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
        return false;
    }

    private static IResult RateLimitedPage() =>
        HtmlPage(
            StatusCodes.Status429TooManyRequests,
            "Too many delegated sign-in attempts",
            "Wait briefly before starting another delegated sign-in.");

    private static IResult HtmlPage(int statusCode, string title, string message, bool rawHtml = false)
    {
        string body;
        if (rawHtml)
        {
            body = message;
        }
        else
        {
            var encodedTitle = WebUtility.HtmlEncode(title);
            var encodedMessage = WebUtility.HtmlEncode(message);
            body =
                "<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\">" +
                "<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">" +
                "<meta name=\"referrer\" content=\"no-referrer\"><title>" + encodedTitle + "</title>" +
                "<style>body{font-family:system-ui,-apple-system,sans-serif;max-width:42rem;margin:3rem auto;padding:0 1.25rem;line-height:1.55;color:#1b1b1b}" +
                "h1{font-size:1.4rem}</style></head><body><h1>" + encodedTitle + "</h1><p>" + encodedMessage + "</p></body></html>";
        }
        return new HtmlResult(statusCode, body);
    }

    private sealed class HtmlResult(int statusCode, string html) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            httpContext.Response.StatusCode = statusCode;
            httpContext.Response.ContentType = "text/html; charset=utf-8";
            httpContext.Response.Headers.CacheControl = "no-store, private";
            httpContext.Response.Headers.Pragma = "no-cache";
            httpContext.Response.Headers["Referrer-Policy"] = "no-referrer";
            httpContext.Response.Headers.XContentTypeOptions = "nosniff";
            await httpContext.Response.WriteAsync(html, Encoding.UTF8, httpContext.RequestAborted);
        }
    }
}
