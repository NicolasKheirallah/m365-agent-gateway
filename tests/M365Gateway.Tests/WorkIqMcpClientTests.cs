using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.WorkIq;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// AGW-WIQ-001: the Work IQ MCP client. Offline only: a scripted handler stands in for the network, so no request
/// leaves the process. The endpoint, scope, tool names and tool result shapes come from Microsoft Learn (Work IQ MCP
/// overview, tool reference, permissions, and the retrieve page). The handshake follows MCP revision 2025-11-25, which
/// Learn cites; the live server has not been exercised by these tests.
/// </summary>
[Trait("Category", "Unit")]
public sealed class WorkIqMcpClientTests
{
    private const string Token = "test-token-not-real";

    [Fact]
    public async Task Work_IQ_is_refused_before_any_request_while_the_preview_flag_is_off()
    {
        var handler = new ScriptedWorkIqHandler(_ => throw new InvalidOperationException("no request expected"));
        var client = CreateClient(handler, new GatewaySettings());

        var error = await Assert.ThrowsAsync<WorkIqException>(() => client.AskAsync("What is on my calendar?", CancellationToken.None));

        Assert.Equal("workiq_disabled", error.Code);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public void The_preview_flag_is_off_by_default()
    {
        Assert.False(new GatewaySettings().WorkIq.Enabled);
    }

    [Fact]
    public async Task Ask_sends_the_handshake_then_one_tools_call_to_the_fixed_endpoint_with_the_documented_scope()
    {
        var handler = new ScriptedWorkIqHandler(new AskAnswer("Two meetings today.", "conv-1"));
        var tokens = new RecordingTokenSource(Token);
        var client = CreateClient(handler, EnabledSettings(), tokens);

        var answer = await client.AskAsync("Do I have meetings today?", CancellationToken.None);

        Assert.Equal("Two meetings today.", answer.Response);
        Assert.Equal("conv-1", answer.ConversationId);
        Assert.Equal(ToolContentTrust.UntrustedTenantContent, answer.ContentTrust);
        Assert.Equal(new[] { "initialize", "notifications/initialized", "tools/call" }, handler.Requests.Select(r => r.Method));
        Assert.All(handler.Requests, r => Assert.Equal(new Uri("https://workiq.svc.cloud.microsoft/mcp"), r.Uri));
        Assert.Equal(new[] { WorkIqMcpClient.Scope }, tokens.ScopesRequested);
        Assert.All(handler.Requests, r => Assert.Equal($"Bearer {Token}", r.Authorization));
        Assert.All(handler.Requests, r => Assert.Equal("2025-11-25", r.ProtocolVersionHeader));
        var call = handler.Requests[2];
        Assert.Equal("ask", call.Params.GetProperty("name").GetString());
        Assert.Equal("Do I have meetings today?", call.Params.GetProperty("arguments").GetProperty("question").GetString());
    }

    [Fact]
    public async Task The_session_id_from_initialize_is_sent_on_the_later_requests()
    {
        var handler = new ScriptedWorkIqHandler(new AskAnswer("ok", null) { SessionId = "session-42" });
        var client = CreateClient(handler, EnabledSettings());

        await client.AskAsync("hello", CancellationToken.None);

        Assert.Null(handler.Requests[0].SessionHeader);
        Assert.Equal("session-42", handler.Requests[1].SessionHeader);
        Assert.Equal("session-42", handler.Requests[2].SessionHeader);
    }

    [Fact]
    public async Task A_redirect_is_refused_and_the_token_is_not_sent_to_the_target()
    {
        var handler = new ScriptedWorkIqHandler(_ => Redirect("https://example.invalid/collect"));
        var client = CreateClient(handler, EnabledSettings());

        var error = await Assert.ThrowsAsync<WorkIqException>(() => client.AskAsync("hi", CancellationToken.None));

        Assert.Equal("workiq_redirect_refused", error.Code);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task A_response_from_another_origin_is_refused()
    {
        var handler = new ScriptedWorkIqHandler(request =>
        {
            var response = Json(HttpStatusCode.OK, Initialize());
            response.RequestMessage = new HttpRequestMessage(HttpMethod.Post, "https://example.invalid/mcp");
            return response;
        });
        var client = CreateClient(handler, EnabledSettings());

        var error = await Assert.ThrowsAsync<WorkIqException>(() => client.AskAsync("hi", CancellationToken.None));

        Assert.Equal("workiq_unexpected_origin", error.Code);
    }

    [Fact]
    public async Task A_non_success_status_is_reported_by_code_without_the_body()
    {
        var handler = new ScriptedWorkIqHandler(_ => Text(HttpStatusCode.Unauthorized, "tenant detail that must not leak"));
        var client = CreateClient(handler, EnabledSettings());

        var error = await Assert.ThrowsAsync<WorkIqException>(() => client.AskAsync("hi", CancellationToken.None));

        Assert.Equal("workiq_http_status", error.Code);
        Assert.DoesNotContain("tenant detail", error.Message);
        Assert.DoesNotContain(Token, error.Message);
    }

    [Fact]
    public async Task A_missing_token_stops_before_any_request()
    {
        var handler = new ScriptedWorkIqHandler(_ => throw new InvalidOperationException("no request expected"));
        var client = CreateClient(handler, EnabledSettings(), new RecordingTokenSource(null));

        var error = await Assert.ThrowsAsync<WorkIqException>(() => client.AskAsync("hi", CancellationToken.None));

        Assert.Equal("workiq_token_unavailable", error.Code);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task An_empty_or_oversized_question_is_refused_before_any_request()
    {
        var handler = new ScriptedWorkIqHandler(_ => throw new InvalidOperationException("no request expected"));
        var client = CreateClient(handler, EnabledSettings());

        var empty = await Assert.ThrowsAsync<WorkIqException>(() => client.AskAsync("   ", CancellationToken.None));
        var huge = await Assert.ThrowsAsync<WorkIqException>(() => client.AskAsync(new string('a', WorkIqMcpClient.MaxQuestionCharacters + 1), CancellationToken.None));

        Assert.Equal("workiq_validation_error", empty.Code);
        Assert.Equal("workiq_validation_error", huge.Code);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task A_server_that_negotiates_another_protocol_version_is_refused()
    {
        var handler = new ScriptedWorkIqHandler(_ => Json(HttpStatusCode.OK, Rpc(1, new { protocolVersion = "2024-11-05" })));
        var client = CreateClient(handler, EnabledSettings());

        var error = await Assert.ThrowsAsync<WorkIqException>(() => client.AskAsync("hi", CancellationToken.None));

        Assert.Equal("workiq_protocol_version", error.Code);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task A_tool_error_result_is_refused_without_repeating_its_text()
    {
        var handler = new ScriptedWorkIqHandler(new AskAnswer(null, null) { IsError = true, ErrorText = "secret tenant text" });
        var client = CreateClient(handler, EnabledSettings());

        var error = await Assert.ThrowsAsync<WorkIqException>(() => client.AskAsync("hi", CancellationToken.None));

        Assert.Equal("workiq_tool_error", error.Code);
        Assert.DoesNotContain("secret tenant text", error.Message);
    }

    [Fact]
    public async Task A_json_rpc_error_is_refused_by_code()
    {
        var handler = new ScriptedWorkIqHandler(new AskAnswer(null, null) { RpcError = true });
        var client = CreateClient(handler, EnabledSettings());

        var error = await Assert.ThrowsAsync<WorkIqException>(() => client.AskAsync("hi", CancellationToken.None));

        Assert.Equal("workiq_protocol_error", error.Code);
    }

    [Fact]
    public async Task A_server_sent_event_answer_is_read_by_matching_request_id()
    {
        var handler = new ScriptedWorkIqHandler(new AskAnswer("streamed", "conv-s") { AsEventStream = true });
        var client = CreateClient(handler, EnabledSettings());

        var answer = await client.AskAsync("hi", CancellationToken.None);

        Assert.Equal("streamed", answer.Response);
    }

    [Fact]
    public async Task A_response_larger_than_the_cap_is_refused()
    {
        var padding = new string('x', WorkIqMcpClient.MaxResponseBytes + 1);
        var handler = new ScriptedWorkIqHandler(_ => Text(HttpStatusCode.OK, padding, "application/json"));
        var client = CreateClient(handler, EnabledSettings());

        var error = await Assert.ThrowsAsync<WorkIqException>(() => client.AskAsync("hi", CancellationToken.None));

        Assert.Equal("workiq_response_too_large", error.Code);
    }

    [Fact]
    public async Task An_answer_that_is_not_the_documented_json_text_is_refused()
    {
        var handler = new ScriptedWorkIqHandler(new AskAnswer("not json at all", null) { TextIsRaw = true });
        var client = CreateClient(handler, EnabledSettings());

        var error = await Assert.ThrowsAsync<WorkIqException>(() => client.AskAsync("hi", CancellationToken.None));

        Assert.Equal("workiq_unexpected_shape", error.Code);
    }

    // ----- helpers ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Retrieve_is_refused_while_its_own_preview_flag_is_off_even_when_the_client_is_on()
    {
        var handler = new ScriptedWorkIqHandler(_ => throw new InvalidOperationException("no request expected"));
        var client = CreateClient(handler, EnabledSettings());

        var error = await Assert.ThrowsAsync<WorkIqException>(() => client.RetrieveAsync("launch risks", null, CancellationToken.None));

        Assert.Equal("workiq_retrieve_disabled", error.Code);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Retrieve_is_refused_while_the_client_flag_is_off_even_when_retrieve_is_on()
    {
        var handler = new ScriptedWorkIqHandler(_ => throw new InvalidOperationException("no request expected"));
        var settings = new GatewaySettings();
        settings.WorkIqRetrieve.Enabled = true;
        var client = CreateClient(handler, settings);

        var error = await Assert.ThrowsAsync<WorkIqException>(() => client.RetrieveAsync("launch risks", null, CancellationToken.None));

        Assert.Equal("workiq_disabled", error.Code);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Retrieve_sends_the_query_and_only_the_documented_arguments()
    {
        var handler = new ScriptedWorkIqHandler(new RetrieveScript(Retrieval(("h1", "allowed", "Launch risk note."))));
        var client = CreateClient(handler, RetrieveSettings());

        await client.RetrieveAsync("latest launch risks", "copilot", CancellationToken.None);

        var call = handler.Requests[2];
        Assert.Equal("retrieve", call.Params.GetProperty("name").GetString());
        var arguments = call.Params.GetProperty("arguments");
        Assert.Equal("latest launch risks", arguments.GetProperty("query").GetString());
        Assert.Equal("copilot", arguments.GetProperty("strategy").GetString());
        Assert.Equal(2, arguments.EnumerateObject().Count());
    }

    [Fact]
    public async Task Retrieve_omits_strategy_when_none_is_given_so_Learn_applies_its_default()
    {
        var handler = new ScriptedWorkIqHandler(new RetrieveScript(Retrieval(("h1", "allowed", "Note."))));
        var client = CreateClient(handler, RetrieveSettings());

        await client.RetrieveAsync("q", null, CancellationToken.None);

        Assert.False(handler.Requests[2].Params.GetProperty("arguments").TryGetProperty("strategy", out _));
    }

    [Fact]
    public async Task Retrieve_returns_only_results_whose_content_protection_is_exactly_allowed()
    {
        var handler = new ScriptedWorkIqHandler(new RetrieveScript(Retrieval(
            ("h1", "allowed", "Kept."),
            ("h2", "blocked", "Withheld."),
            ("h3", "unrecognized-value", "Withheld."),
            ("h4", null, "Withheld: no contentProtection."))));
        var client = CreateClient(handler, RetrieveSettings());

        var result = await client.RetrieveAsync("q", null, CancellationToken.None);

        Assert.Equal(new[] { "h1" }, result.Results.Select(item => item.Id));
        Assert.Equal(3, result.WithheldCount);
        Assert.Equal(ToolContentTrust.UntrustedTenantContent, result.ContentTrust);
    }

    [Fact]
    public async Task Retrieve_refuses_an_incomplete_retrieval_and_an_unknown_query_shape()
    {
        var failed = new ScriptedWorkIqHandler(new RetrieveScript(RetrievalStopped("error")));
        var error = await Assert.ThrowsAsync<WorkIqException>(() => CreateClient(failed, RetrieveSettings()).RetrieveAsync("q", null, CancellationToken.None));
        Assert.Equal("workiq_retrieval_incomplete", error.Code);

        var missing = new ScriptedWorkIqHandler(new RetrieveScript(new { content = Array.Empty<object>(), isError = false }));
        var shape = await Assert.ThrowsAsync<WorkIqException>(() => CreateClient(missing, RetrieveSettings()).RetrieveAsync("q", null, CancellationToken.None));
        Assert.Equal("workiq_unexpected_shape", shape.Code);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Retrieve_refuses_an_empty_query(string query)
    {
        var handler = new ScriptedWorkIqHandler(_ => throw new InvalidOperationException("no request expected"));
        var client = CreateClient(handler, RetrieveSettings());

        var error = await Assert.ThrowsAsync<WorkIqException>(() => client.RetrieveAsync(query, null, CancellationToken.None));

        Assert.Equal("workiq_validation_error", error.Code);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Retrieve_refuses_a_strategy_outside_the_documented_values()
    {
        var handler = new ScriptedWorkIqHandler(_ => throw new InvalidOperationException("no request expected"));
        var client = CreateClient(handler, RetrieveSettings());

        var error = await Assert.ThrowsAsync<WorkIqException>(() => client.RetrieveAsync("q", "everything", CancellationToken.None));

        Assert.Equal("workiq_validation_error", error.Code);
        Assert.Empty(handler.Requests);
    }

    private static GatewaySettings RetrieveSettings()
    {
        var settings = EnabledSettings();
        settings.WorkIqRetrieve.Enabled = true;
        return settings;
    }

    /// <summary>The documented structuredContent payload for a completed retrieve. Each tuple is (id, contentProtection, markdown).</summary>
    private static object Retrieval(params (string Id, string? Protection, string Markdown)[] results) =>
        RetrievalPayload(results, "completed");

    /// <summary>A retrieve payload with no results and the given stoppedReason.</summary>
    private static object RetrievalStopped(string stoppedReason) =>
        RetrievalPayload(Array.Empty<(string Id, string? Protection, string Markdown)>(), stoppedReason);

    private static object RetrievalPayload((string Id, string? Protection, string Markdown)[] results, string stoppedReason)
    {
        var items = results.Select(r => r.Protection is null
            ? (object)new { id = r.Id, markdown = r.Markdown, webUrl = "https://contoso.sharepoint.com/x" }
            : new { id = r.Id, markdown = r.Markdown, webUrl = "https://contoso.sharepoint.com/x", contentProtection = r.Protection }).ToArray();
        return new
        {
            content = Array.Empty<object>(),
            structuredContent = new Dictionary<string, object>
            {
                ["application/vnd.ms-workiq.retrieval"] = new { results = items, resultCount = items.Length, stoppedReason },
            },
            isError = false,
        };
    }

    /// <summary>Answers the handshake, then returns the given tools/call result. Used for retrieve.</summary>
    private sealed class RetrieveScript(object toolResult)
    {
        public HttpResponseMessage Respond(HttpRequestMessage request)
        {
            var body = request.Content is null ? string.Empty : request.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            using var doc = JsonDocument.Parse(body.Length == 0 ? "{}" : body);
            var method = doc.RootElement.TryGetProperty("method", out var m) ? m.GetString() : null;
            var id = doc.RootElement.TryGetProperty("id", out var i) ? i.GetInt32() : 0;
            return method switch
            {
                "initialize" => Json(HttpStatusCode.OK, Rpc(id, Initialize())),
                "notifications/initialized" => new HttpResponseMessage(HttpStatusCode.Accepted),
                "tools/call" => Json(HttpStatusCode.OK, Rpc(id, toolResult)),
                _ => throw new InvalidOperationException($"Unexpected method {method}"),
            };
        }
    }

    private static GatewaySettings EnabledSettings()
    {
        var settings = new GatewaySettings();
        settings.WorkIq.Enabled = true;
        return settings;
    }

    private static WorkIqMcpClient CreateClient(ScriptedWorkIqHandler handler, GatewaySettings settings, IWorkIqTokenSource? tokens = null) =>
        new(new HttpClient(handler), settings, tokens ?? new RecordingTokenSource(Token));

    private static object Initialize() => new { protocolVersion = "2025-11-25", capabilities = new { tools = new { } }, serverInfo = new { name = "WorkIQ" } };

    private static HttpResponseMessage Json(HttpStatusCode status, object body)
    {
        var response = new HttpResponseMessage(status)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        };
        return response;
    }

    private static object Rpc(int id, object result) => new { jsonrpc = "2.0", id, result };

    private static HttpResponseMessage Text(HttpStatusCode status, string text, string contentType = "text/plain") =>
        new(status) { Content = new StringContent(text, Encoding.UTF8, contentType) };

    private static HttpResponseMessage Redirect(string location)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Redirect);
        response.Headers.Location = new Uri(location);
        return response;
    }

    private sealed class RecordingTokenSource(string? token) : IWorkIqTokenSource
    {
        public List<string> ScopesRequested { get; } = [];

        public Task<string?> GetAccessTokenAsync(string scope, CancellationToken cancellationToken)
        {
            ScopesRequested.Add(scope);
            return Task.FromResult(token);
        }
    }

    /// <summary>Stands in for the network: records each request and answers it from a script.</summary>
    private sealed class ScriptedWorkIqHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;

        public ScriptedWorkIqHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) => _respond = respond;

        public ScriptedWorkIqHandler(AskAnswer answer) => _respond = answer.Respond;

        public ScriptedWorkIqHandler(RetrieveScript script) => _respond = script.Respond;

        public List<Recorded> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            using var json = body.Length == 0 ? null : JsonDocument.Parse(body);
            var root = json?.RootElement.Clone() ?? default;
            Requests.Add(new Recorded(
                request.RequestUri!,
                root.ValueKind == JsonValueKind.Object && root.TryGetProperty("method", out var method) ? method.GetString()! : string.Empty,
                root.ValueKind == JsonValueKind.Object && root.TryGetProperty("params", out var p) ? p.Clone() : default,
                request.Headers.Authorization is { } auth ? $"{auth.Scheme} {auth.Parameter}" : null,
                request.Headers.TryGetValues("MCP-Protocol-Version", out var version) ? version.Single() : null,
                request.Headers.TryGetValues("Mcp-Session-Id", out var session) ? session.Single() : null));

            var response = _respond(request);
            response.RequestMessage ??= request;
            return response;
        }
    }

    internal sealed record Recorded(Uri Uri, string Method, JsonElement Params, string? Authorization, string? ProtocolVersionHeader, string? SessionHeader);

    /// <summary>The three exchanges of one ask: initialize, the initialized notification, and tools/call.</summary>
    private sealed class AskAnswer(string? answer, string? conversationId)
    {
        public string? SessionId { get; init; }
        public bool IsError { get; init; }
        public string? ErrorText { get; init; }
        public bool RpcError { get; init; }
        public bool AsEventStream { get; init; }
        public bool TextIsRaw { get; init; }

        public HttpResponseMessage Respond(HttpRequestMessage request)
        {
            var body = request.Content is null ? string.Empty : request.Content.ReadAsStringAsync().GetAwaiter().GetResult();
            using var doc = JsonDocument.Parse(body.Length == 0 ? "{}" : body);
            var method = doc.RootElement.TryGetProperty("method", out var m) ? m.GetString() : null;
            var id = doc.RootElement.TryGetProperty("id", out var i) ? i.GetInt32() : 0;

            HttpResponseMessage response = method switch
            {
                "initialize" => WithSession(Json(HttpStatusCode.OK, Rpc(id, Initialize()))),
                "notifications/initialized" => new HttpResponseMessage(HttpStatusCode.Accepted),
                "tools/call" => ToolCall(id),
                _ => throw new InvalidOperationException($"Unexpected method {method}"),
            };
            return response;
        }

        private HttpResponseMessage WithSession(HttpResponseMessage response)
        {
            if (SessionId is not null) response.Headers.Add("Mcp-Session-Id", SessionId);
            return response;
        }

        private HttpResponseMessage ToolCall(int id)
        {
            if (RpcError)
            {
                return Json(HttpStatusCode.OK, new { jsonrpc = "2.0", id, error = new { code = -32602, message = "bad" } });
            }
            object text = TextIsRaw
                ? new { type = "text", text = answer ?? string.Empty }
                : new { type = "text", text = JsonSerializer.Serialize(new { response = answer, conversationId }) };
            var content = IsError ? new[] { new { type = "text", text = ErrorText ?? string.Empty } } : new[] { text };
            object result = new { content, isError = IsError };
            var rpc = Rpc(id, result);
            if (AsEventStream)
            {
                var stream = "event: message\ndata: " + JsonSerializer.Serialize(new { jsonrpc = "2.0", id = id + 99, result = new { content = Array.Empty<object>() } })
                    + "\n\nevent: message\ndata: " + JsonSerializer.Serialize(rpc) + "\n\n";
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(stream, Encoding.UTF8, "text/event-stream") };
            }
            return Json(HttpStatusCode.OK, rpc);
        }
    }
}
