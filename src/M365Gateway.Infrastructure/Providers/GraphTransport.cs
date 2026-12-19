using System.Net;
using System.Net.Http.Headers;
using M365Gateway.Core.Providers;

namespace M365Gateway.Infrastructure.Providers;

/// <summary>
/// What one provider call observed on the wire: the client-request-id sent on every attempt, the
/// upstream request-id of the last response, attempt count and Retry-After. Holds no tokens or bodies.
/// </summary>
internal sealed class GraphCallTrace
{
    public const string ClientRequestIdHeader = "client-request-id";
    public const string RequestIdHeader = "request-id";

    public string ClientRequestId { get; } = Guid.NewGuid().ToString("D");
    public string? RequestId { get; private set; }
    public int Attempts { get; private set; }
    public int? RetryAfterSeconds { get; private set; }

    internal void RecordAttempt(int attempt, HttpResponseMessage response, DateTimeOffset now)
    {
        Attempts = attempt;
        RequestId = SafeIdentifier(response, RequestIdHeader);
        var retryAfter = GraphReadRetryHandler.RetryAfterOf(response, now);
        RetryAfterSeconds = retryAfter is { } wait ? (int)Math.Clamp(Math.Ceiling(wait.TotalSeconds), 0, int.MaxValue) : null;
    }

    public ProviderCallTrace Snapshot() => new(RequestId, ClientRequestId, Attempts);

    /// <summary>Accepts only short letter/digit/hyphen identifiers so header text can never reach audit or logs verbatim.</summary>
    private static string? SafeIdentifier(HttpResponseMessage response, string name)
    {
        if (!response.Headers.TryGetValues(name, out var values)) return null;
        var value = values.FirstOrDefault();
        return value is { Length: >= 1 and <= 64 } && value.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')
            ? value
            : null;
    }
}

/// <summary>
/// Retries Microsoft Graph reads (GET without a body) that return 429, 503 or 504. A Retry-After
/// header (seconds or HTTP-date) is honoured; without one a jittered exponential backoff is used.
/// The total wait is capped by <see cref="GraphRetryPolicy.MaxTotalDelay"/>. If the next wait would
/// exceed the cap, the throttled response is returned unchanged. Every other method (POST for
/// sendMail and channel messages) is sent exactly once, because a retried write could be applied twice.
/// </summary>
internal sealed class GraphReadRetryHandler(
    GraphRetryPolicy policy,
    TimeProvider timeProvider,
    Func<TimeSpan, CancellationToken, Task> delay,
    GraphCallTrace trace) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        // One client-request-id per gateway call, identical on every attempt, so Microsoft support can correlate retries.
        request.Headers.Remove(GraphCallTrace.ClientRequestIdHeader);
        request.Headers.TryAddWithoutValidation(GraphCallTrace.ClientRequestIdHeader, trace.ClientRequestId);
        var retryable = request.Method == HttpMethod.Get && request.Content is null;
        var waited = TimeSpan.Zero;
        var attemptRequest = request;
        for (var attempt = 1; ; attempt++)
        {
            var response = await base.SendAsync(attemptRequest, cancellationToken);
            var now = timeProvider.GetUtcNow();
            trace.RecordAttempt(attempt, response, now);
            if (!retryable || !IsRetryableStatus(response.StatusCode) || attempt > policy.MaxRetries)
            {
                return response;
            }

            var wait = NextWait(response, attempt, now);
            if (waited + wait > policy.MaxTotalDelay)
            {
                return response;
            }

            response.Dispose();
            await delay(wait, cancellationToken);
            waited += wait;
            attemptRequest = Clone(request);
        }
    }

    internal static bool IsRetryableStatus(HttpStatusCode status) =>
        status is HttpStatusCode.TooManyRequests or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout;

    internal static TimeSpan? RetryAfterOf(HttpResponseMessage response, DateTimeOffset now)
    {
        var header = response.Headers.RetryAfter;
        if (header is null) return null;
        if (header.Delta is { } delta) return delta;
        if (header.Date is { } date) return date - now;
        return null;
    }

    private TimeSpan NextWait(HttpResponseMessage response, int attempt, DateTimeOffset now)
    {
        var retryAfter = RetryAfterOf(response, now);
        if (retryAfter is { } explicitWait)
        {
            return explicitWait > TimeSpan.Zero ? explicitWait : TimeSpan.Zero;
        }
        var exponential = TimeSpan.FromTicks((long)(policy.BaseDelay.Ticks * Math.Pow(2, attempt - 1)));
        return exponential + TimeSpan.FromMilliseconds(Random.Shared.Next(0, 251));
    }

    private static HttpRequestMessage Clone(HttpRequestMessage original)
    {
        var clone = new HttpRequestMessage(original.Method, original.RequestUri) { Version = original.Version };
        foreach (var header in original.Headers)
        {
            clone.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }
        foreach (var option in original.Options)
        {
            clone.Options.Set(new HttpRequestOptionsKey<object?>(option.Key), option.Value);
        }
        return clone;
    }
}
