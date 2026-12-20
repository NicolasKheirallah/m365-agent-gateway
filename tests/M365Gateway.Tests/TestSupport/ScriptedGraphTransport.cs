using System.Net;
using System.Text;

namespace M365Gateway.Tests.TestSupport;

/// <summary>One scripted reply. <paramref name="Location"/> sets the Location header, for redirects such as a file download.</summary>
public sealed record ScriptedGraphStep(HttpStatusCode Status, string? Body, string? RetryAfter, string? RequestId, string? Location = null);

/// <summary>
/// Replays scripted Graph responses in order (the last step repeats) and records each request's method,
/// URI, client-request-id and Prefer header. No network access.
/// </summary>
public sealed class ScriptedGraphTransport(params ScriptedGraphStep[] script) : HttpMessageHandler
{
    private int _next;

    public List<(HttpMethod Method, Uri Uri, string? ClientRequestId, string? Prefer)> Requests { get; } = [];

    /// <summary>The ConsistencyLevel header of each request, in order; null when the request did not carry it.</summary>
    public List<string?> ConsistencyLevels { get; } = [];

    /// <summary>The body of each request, in order; null when the request carried no body.</summary>
    public List<string?> Bodies { get; } = [];

    /// <summary>The Authorization header of each request, in order; null when the request carried none.</summary>
    public List<string?> Authorizations { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var clientRequestId = request.Headers.TryGetValues("client-request-id", out var ids) ? ids.Single() : null;
        var prefer = request.Headers.TryGetValues("Prefer", out var preferValues) ? preferValues.Single() : null;
        Requests.Add((request.Method, request.RequestUri!, clientRequestId, prefer));
        Authorizations.Add(request.Headers.Authorization?.ToString());
        ConsistencyLevels.Add(request.Headers.TryGetValues("ConsistencyLevel", out var levels) ? levels.Single() : null);
        Bodies.Add(request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken));
        var step = script[Math.Min(_next, script.Length - 1)];
        _next++;
        var response = new HttpResponseMessage(step.Status)
        {
            Content = new StringContent(step.Body ?? """{"error":{"code":"synthetic","message":"synthetic"}}""", Encoding.UTF8, "application/json"),
        };
        if (step.RetryAfter is not null)
        {
            response.Headers.TryAddWithoutValidation("Retry-After", step.RetryAfter);
        }
        if (step.RequestId is not null)
        {
            response.Headers.TryAddWithoutValidation("request-id", step.RequestId);
        }
        if (step.Location is not null)
        {
            response.Headers.Location = new Uri(step.Location, UriKind.Absolute);
        }
        return response;
    }
}
