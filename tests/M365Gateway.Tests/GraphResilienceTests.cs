using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Identity;
using M365Gateway.Core.Providers;
using M365Gateway.Infrastructure.Providers;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

[Trait("Category", "Security")]
public sealed class GraphResilienceTests
{
    private const string ProfileBody = """{"id":"user-1","displayName":"Synthetic User","userPrincipalName":"user@example.com"}""";

    private static IdentityContext Identity(string operation) => new()
    {
        RequestId = "req-resilience-test",
        AgentId = "agent-resilience-test",
        ConnectionId = "conn-resilience-test",
        TenantId = "tenant-resilience-test",
        UserObjectId = "user-resilience-test",
        ClientAppId = "client-resilience-test",
        AuthenticationMode = AuthenticationMode.OnBehalfOf,
        DownstreamResource = "graph",
        DownstreamBaseUrl = "https://graph.microsoft.com/v1.0",
        GrantedPermissions = new HashSet<string> { "User.Read", "Mail.Send", "ChannelMessage.Send", "Files.Read" },
        Operation = operation,
    };

    private static DownstreamCredential Credential() => new()
    {
        AccessToken = "synthetic-access-token",
        ExpiresOn = DateTimeOffset.UtcNow.AddMinutes(5),
    };

    private static GraphMicrosoft365Provider Provider(
        ScriptedGraphTransport transport,
        List<TimeSpan> delays,
        GraphRetryPolicy? policy = null,
        TimeProvider? clock = null) =>
        new(
            clock ?? TimeProvider.System,
            NullLogger<GraphMicrosoft365Provider>.Instance,
            transport,
            policy ?? new GraphRetryPolicy(MaxRetries: 2, MaxTotalDelay: TimeSpan.FromSeconds(10), BaseDelay: TimeSpan.FromMilliseconds(500)),
            (delay, _) =>
            {
                delays.Add(delay);
                return Task.CompletedTask;
            });

    [Fact]
    public async Task Read_honours_retry_after_and_succeeds_on_a_later_attempt()
    {
        var transport = new ScriptedGraphTransport(
            Step(HttpStatusCode.TooManyRequests, retryAfter: "2"),
            Step(HttpStatusCode.OK, ProfileBody));
        var delays = new List<TimeSpan>();

        var result = await Provider(transport, delays).ExecuteAsync(
            Identity("m365_user_profile"), JsonSerializer.SerializeToElement(new { }), Credential(), CancellationToken.None);

        Assert.Equal("Synthetic User", result.Data.GetProperty("displayName").GetString());
        Assert.Equal(2, transport.Requests.Count);
        Assert.Equal([TimeSpan.FromSeconds(2)], delays);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    public async Task Read_retries_503_and_504_with_bounded_backoff_when_retry_after_is_absent(HttpStatusCode status)
    {
        var transport = new ScriptedGraphTransport(
            Step(status),
            Step(HttpStatusCode.GatewayTimeout),
            Step(HttpStatusCode.OK, ProfileBody));
        var delays = new List<TimeSpan>();

        var result = await Provider(transport, delays).ExecuteAsync(
            Identity("m365_user_profile"), JsonSerializer.SerializeToElement(new { }), Credential(), CancellationToken.None);

        Assert.Equal("Synthetic User", result.Data.GetProperty("displayName").GetString());
        Assert.Equal(3, transport.Requests.Count);
        Assert.Equal(2, delays.Count);
        Assert.All(delays, delay => Assert.True(delay > TimeSpan.Zero && delay <= TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task Read_stops_after_the_retry_limit_and_reports_a_transient_throttle()
    {
        var transport = new ScriptedGraphTransport(Enumerable.Range(0, 6).Select(_ => Step(HttpStatusCode.TooManyRequests, retryAfter: "1")).ToArray());
        var delays = new List<TimeSpan>();

        var error = await Assert.ThrowsAsync<ProviderException>(() => Provider(transport, delays).ExecuteAsync(
            Identity("m365_user_profile"), JsonSerializer.SerializeToElement(new { }), Credential(), CancellationToken.None));

        Assert.Equal("throttled", error.Code);
        Assert.True(error.Transient);
        Assert.Equal(3, transport.Requests.Count); // One attempt plus MaxRetries.
        Assert.Equal(2, delays.Count);
        Assert.Equal(1, error.RetryAfterSeconds);
    }

    [Fact]
    public async Task Read_does_not_wait_when_retry_after_exceeds_the_total_delay_budget()
    {
        var transport = new ScriptedGraphTransport(Step(HttpStatusCode.TooManyRequests, retryAfter: "60"));
        var delays = new List<TimeSpan>();

        var error = await Assert.ThrowsAsync<ProviderException>(() => Provider(transport, delays).ExecuteAsync(
            Identity("m365_user_profile"), JsonSerializer.SerializeToElement(new { }), Credential(), CancellationToken.None));

        Assert.Equal("throttled", error.Code);
        Assert.Single(transport.Requests);
        Assert.Empty(delays);
        Assert.Equal(60, error.RetryAfterSeconds);
    }

    [Fact]
    public async Task Read_total_delay_across_retries_is_bounded_by_the_policy_budget()
    {
        var transport = new ScriptedGraphTransport(
            Step(HttpStatusCode.TooManyRequests, retryAfter: "2"),
            Step(HttpStatusCode.TooManyRequests, retryAfter: "2"),
            Step(HttpStatusCode.OK, ProfileBody));
        var delays = new List<TimeSpan>();
        var policy = new GraphRetryPolicy(MaxRetries: 2, MaxTotalDelay: TimeSpan.FromSeconds(3), BaseDelay: TimeSpan.FromMilliseconds(500));

        var error = await Assert.ThrowsAsync<ProviderException>(() => Provider(transport, delays, policy).ExecuteAsync(
            Identity("m365_user_profile"), JsonSerializer.SerializeToElement(new { }), Credential(), CancellationToken.None));

        Assert.Equal("throttled", error.Code);
        Assert.Equal(2, transport.Requests.Count); // The second 2-second wait would exceed the 3-second budget.
        Assert.Equal([TimeSpan.FromSeconds(2)], delays);
    }

    [Fact]
    public async Task Retry_after_as_an_http_date_is_honoured_relative_to_the_gateway_clock()
    {
        var clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 18, 21, 0, 0, TimeSpan.Zero));
        var transport = new ScriptedGraphTransport(
            Step(HttpStatusCode.TooManyRequests, retryAfter: "Fri, 18 Dec 2026 21:00:03 GMT"),
            Step(HttpStatusCode.OK, ProfileBody));
        var delays = new List<TimeSpan>();

        await Provider(transport, delays, clock: clock).ExecuteAsync(
            Identity("m365_user_profile"), JsonSerializer.SerializeToElement(new { }), Credential(), CancellationToken.None);

        Assert.Equal([TimeSpan.FromSeconds(3)], delays);
    }

    [Fact]
    public async Task Read_retry_does_not_retry_statuses_outside_the_throttling_and_gateway_set()
    {
        var transport = new ScriptedGraphTransport(Step(HttpStatusCode.InternalServerError), Step(HttpStatusCode.OK, ProfileBody));
        var delays = new List<TimeSpan>();

        var error = await Assert.ThrowsAsync<ProviderException>(() => Provider(transport, delays).ExecuteAsync(
            Identity("m365_user_profile"), JsonSerializer.SerializeToElement(new { }), Credential(), CancellationToken.None));

        Assert.Equal("provider_unavailable", error.Code);
        Assert.Single(transport.Requests);
        Assert.Empty(delays);
    }

    [Fact]
    public async Task Cancellation_during_a_retry_wait_stops_promptly_without_another_attempt()
    {
        var transport = new ScriptedGraphTransport(
            Step(HttpStatusCode.TooManyRequests, retryAfter: "5"),
            Step(HttpStatusCode.OK, ProfileBody));
        var provider = new GraphMicrosoft365Provider(
            TimeProvider.System,
            NullLogger<GraphMicrosoft365Provider>.Instance,
            transport,
            new GraphRetryPolicy(MaxRetries: 2, MaxTotalDelay: TimeSpan.FromSeconds(10), BaseDelay: TimeSpan.FromMilliseconds(500)),
            (delay, token) => Task.Delay(delay, token));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        var started = DateTimeOffset.UtcNow;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.ExecuteAsync(
            Identity("m365_user_profile"), JsonSerializer.SerializeToElement(new { }), Credential(), cancellation.Token));

        Assert.True(DateTimeOffset.UtcNow - started < TimeSpan.FromSeconds(3));
        Assert.Single(transport.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, null)]
    [InlineData(HttpStatusCode.ServiceUnavailable, null)]
    [InlineData(HttpStatusCode.GatewayTimeout, null)]
    public async Task Send_email_write_is_attempted_exactly_once_on_throttling_and_gateway_failures(HttpStatusCode status, string? retryAfter)
    {
        var transport = new ScriptedGraphTransport(Step(status, retryAfter: retryAfter), Step(HttpStatusCode.Accepted));
        var delays = new List<TimeSpan>();
        var arguments = JsonSerializer.SerializeToElement(new
        {
            to = new[] { "recipient@example.com" },
            subject = "Synthetic subject",
            body_text = "Synthetic body",
        });

        var error = await Assert.ThrowsAsync<ProviderException>(() => Provider(transport, delays).ExecuteAsync(
            Identity("m365_send_email"), arguments, Credential(), CancellationToken.None));

        Assert.True(error.Transient);
        Assert.Single(transport.Requests);
        Assert.Equal(HttpMethod.Post, transport.Requests[0].Method);
        Assert.Empty(delays);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task Teams_message_write_is_attempted_exactly_once_on_throttling_and_gateway_failures(HttpStatusCode status)
    {
        var transport = new ScriptedGraphTransport(Step(status, retryAfter: "1"), Step(HttpStatusCode.Created, """{"id":"msg-1"}"""));
        var delays = new List<TimeSpan>();
        var arguments = JsonSerializer.SerializeToElement(new
        {
            team_id = "team-synthetic",
            channel_id = "channel-synthetic",
            message_text = "Synthetic message",
        });

        var error = await Assert.ThrowsAsync<ProviderException>(() => Provider(transport, delays).ExecuteAsync(
            Identity("m365_post_teams_message"), arguments, Credential(), CancellationToken.None));

        Assert.True(error.Transient);
        Assert.Single(transport.Requests);
        Assert.Equal(HttpMethod.Post, transport.Requests[0].Method);
        Assert.Empty(delays);
    }

    [Fact]
    public async Task Successful_read_reports_the_graph_request_id_and_the_client_request_id_it_sent()
    {
        var transport = new ScriptedGraphTransport(Step(HttpStatusCode.OK, ProfileBody, requestId: "3f1c9d2e-7a4b-4e8f-9c1d-2b3a4c5d6e7f"));

        var result = await Provider(transport, new List<TimeSpan>()).ExecuteAsync(
            Identity("m365_user_profile"), JsonSerializer.SerializeToElement(new { }), Credential(), CancellationToken.None);

        Assert.NotNull(result.CallTrace);
        Assert.Equal("3f1c9d2e-7a4b-4e8f-9c1d-2b3a4c5d6e7f", result.CallTrace.RequestId);
        Assert.True(Guid.TryParse(result.CallTrace.ClientRequestId, out _));
        Assert.Equal(result.CallTrace.ClientRequestId, transport.Requests.Single().ClientRequestId);
        Assert.Equal(1, result.CallTrace.Attempts);
    }

    [Fact]
    public async Task Retried_read_sends_one_client_request_id_on_every_attempt_and_reports_the_final_request_id()
    {
        var transport = new ScriptedGraphTransport(
            Step(HttpStatusCode.TooManyRequests, retryAfter: "1", requestId: "11111111-1111-4111-8111-111111111111"),
            Step(HttpStatusCode.OK, ProfileBody, requestId: "22222222-2222-4222-8222-222222222222"));

        var result = await Provider(transport, new List<TimeSpan>()).ExecuteAsync(
            Identity("m365_user_profile"), JsonSerializer.SerializeToElement(new { }), Credential(), CancellationToken.None);

        Assert.Equal(2, transport.Requests.Count);
        Assert.Single(transport.Requests.Select(request => request.ClientRequestId).Distinct());
        Assert.NotNull(result.CallTrace);
        Assert.Equal(result.CallTrace.ClientRequestId, transport.Requests[0].ClientRequestId);
        Assert.Equal("22222222-2222-4222-8222-222222222222", result.CallTrace.RequestId);
        Assert.Equal(2, result.CallTrace.Attempts);
    }

    [Fact]
    public async Task Failures_carry_the_request_id_but_never_the_response_body_or_the_token()
    {
        const string bodyMarker = "SECRET-BODY-MARKER-ffa1";
        var transport = new ScriptedGraphTransport(Step(
            HttpStatusCode.Forbidden,
            "{\"error\":{\"code\":\"Forbidden\",\"message\":\"" + bodyMarker + "\"}}",
            requestId: "33333333-3333-4333-8333-333333333333"));

        var error = await Assert.ThrowsAsync<ProviderException>(() => Provider(transport, new List<TimeSpan>()).ExecuteAsync(
            Identity("m365_user_profile"), JsonSerializer.SerializeToElement(new { }), Credential(), CancellationToken.None));

        Assert.Equal("permission_denied", error.Code);
        Assert.Equal("33333333-3333-4333-8333-333333333333", error.CallTrace?.RequestId);
        Assert.DoesNotContain(bodyMarker, error.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("synthetic-access-token", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Malformed_request_id_headers_are_dropped_rather_than_copied_into_the_trace()
    {
        var transport = new ScriptedGraphTransport(Step(HttpStatusCode.OK, ProfileBody, requestId: "bad value <script>"));

        var result = await Provider(transport, new List<TimeSpan>()).ExecuteAsync(
            Identity("m365_user_profile"), JsonSerializer.SerializeToElement(new { }), Credential(), CancellationToken.None);

        Assert.NotNull(result.CallTrace);
        Assert.Null(result.CallTrace.RequestId);
    }

    private static ScriptedStep Step(HttpStatusCode status, string? body = null, string? retryAfter = null, string? requestId = null) =>
        new(status, body, retryAfter, requestId);

    private sealed record ScriptedStep(HttpStatusCode Status, string? Body, string? RetryAfter, string? RequestId);

    /// <summary>Replays scripted Graph responses in order and records every request that was sent.</summary>
    private sealed class ScriptedGraphTransport(params ScriptedStep[] script) : HttpMessageHandler
    {
        private int _next;

        public List<(HttpMethod Method, Uri Uri, string? ClientRequestId)> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var clientRequestId = request.Headers.TryGetValues("client-request-id", out var values) ? values.Single() : null;
            Requests.Add((request.Method, request.RequestUri!, clientRequestId));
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
            return Task.FromResult(response);
        }
    }
}
