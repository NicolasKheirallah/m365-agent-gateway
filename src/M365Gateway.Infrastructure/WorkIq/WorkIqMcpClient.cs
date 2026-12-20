using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Configuration;

namespace M365Gateway.Infrastructure.WorkIq;

/// <summary>Supplies a delegated Work IQ access token for one scope. The token must never be returned to an agent.</summary>
public interface IWorkIqTokenSource
{
    Task<string?> GetAccessTokenAsync(string scope, CancellationToken cancellationToken);
}

/// <summary>A refusal or failure. The message is safe to show: it never carries a token, a response body or tenant text.</summary>
public sealed class WorkIqException(string code, string safeMessage) : Exception(safeMessage)
{
    public string Code { get; } = code;
}

/// <summary>The answer from Work IQ <c>ask</c>. Its text is grounded in tenant data and is untrusted.</summary>
public sealed record WorkIqAnswer(string Response, string? ConversationId, ToolContentTrust ContentTrust);

/// <summary>One grounding result from Work IQ <c>retrieve</c>. Its markdown is untrusted tenant content.</summary>
public sealed record WorkIqRetrievedItem(string Id, string Markdown, string? WebUrl);

/// <summary>
/// The results Work IQ <c>retrieve</c> returned with <c>contentProtection</c> exactly <c>allowed</c>, plus the number that
/// were withheld. Learn does not define the other values, so anything else is withheld rather than treated as allowed.
/// </summary>
public sealed record WorkIqRetrievalResult(IReadOnlyList<WorkIqRetrievedItem> Results, int WithheldCount, ToolContentTrust ContentTrust);

/// <summary>
/// AGW-WIQ-001: a client for the Work IQ MCP server. The endpoint, the delegated scope, the <c>ask</c> tool and its
/// result shape come from Microsoft Learn. The handshake (initialize, initialized, tools/call) and the required headers
/// follow MCP revision 2025-11-25, which Learn cites. Each call runs its own handshake, so no session outlives a call.
/// The client refuses redirects and any response that did not come from the fixed endpoint, and it sends the bearer token
/// only to that endpoint. It is not reachable from any tool or agent: no catalogue tool uses it yet.
/// </summary>
public sealed class WorkIqMcpClient
{
    public const string Endpoint = "https://workiq.svc.cloud.microsoft/mcp";
    public const string Scope = "api://workiq.svc.cloud.microsoft/WorkIQAgent.Ask";
    public const string ProtocolVersion = "2025-11-25";
    public const int MaxQuestionCharacters = 4000;
    public const int MaxResponseBytes = 1024 * 1024;

    private static readonly Uri EndpointUri = new(Endpoint, UriKind.Absolute);

    private readonly HttpClient _http;
    private readonly GatewaySettings _settings;
    private readonly IWorkIqTokenSource _tokens;

    public WorkIqMcpClient(HttpClient http, GatewaySettings settings, IWorkIqTokenSource tokens)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _tokens = tokens ?? throw new ArgumentNullException(nameof(tokens));
    }

    public async Task<WorkIqAnswer> AskAsync(string question, CancellationToken cancellationToken)
    {
        RequireEnabled(PreviewFeature.WorkIq);
        if (string.IsNullOrWhiteSpace(question) || question.Length > MaxQuestionCharacters)
        {
            throw new WorkIqException("workiq_validation_error", $"The question must be 1 to {MaxQuestionCharacters} characters.");
        }

        var result = await CallToolAsync(WorkIqToolCatalog.Ask, new { question }, cancellationToken);
        var text = FirstTextContent(result);
        JsonDocument answer;
        try
        {
            answer = JsonDocument.Parse(text);
        }
        catch (JsonException)
        {
            throw new WorkIqException("workiq_unexpected_shape", "Work IQ returned an answer that is not the documented JSON.");
        }

        using (answer)
        {
            var root = answer.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("response", out var response) || response.ValueKind != JsonValueKind.String)
            {
                throw new WorkIqException("workiq_unexpected_shape", "Work IQ returned an answer without the documented response property.");
            }
            var conversationId = root.TryGetProperty("conversationId", out var id) && id.ValueKind == JsonValueKind.String ? id.GetString() : null;
            return new WorkIqAnswer(response.GetString()!, conversationId, ToolContentTrust.UntrustedTenantContent);
        }
    }

    /// <summary>
    /// AGW-WIQ-004. Public preview in Learn. Needs both Gateway:WorkIq:Enabled and Gateway:WorkIqRetrieve:Enabled. Sends only
    /// the documented query and an optional strategy (grounding or copilot). Results are filtered by contentProtection.
    /// </summary>
    public async Task<WorkIqRetrievalResult> RetrieveAsync(string query, string? strategy, CancellationToken cancellationToken)
    {
        RequireEnabled(PreviewFeature.WorkIq);
        if (!PreviewFeatures.IsEnabled(_settings, PreviewFeature.WorkIqRetrieve))
        {
            throw new WorkIqException("workiq_retrieve_disabled", $"Work IQ retrieve is off. An administrator must set {PreviewFeatures.ConfigurationKey(PreviewFeature.WorkIqRetrieve)}.");
        }
        if (string.IsNullOrWhiteSpace(query) || query.Length > MaxQuestionCharacters)
        {
            throw new WorkIqException("workiq_validation_error", $"The query must be 1 to {MaxQuestionCharacters} characters.");
        }
        if (strategy is not (null or "grounding" or "copilot"))
        {
            throw new WorkIqException("workiq_validation_error", "The strategy must be grounding or copilot, or omitted.");
        }

        var arguments = strategy is null ? (object)new { query } : new { query, strategy };
        var result = await CallToolAsync(WorkIqToolCatalog.Retrieve, arguments, cancellationToken);

        if (!result.TryGetProperty("structuredContent", out var structured) || structured.ValueKind != JsonValueKind.Object
            || !structured.TryGetProperty(RetrievalPayloadKey, out var payload) || payload.ValueKind != JsonValueKind.Object)
        {
            throw new WorkIqException("workiq_unexpected_shape", "Work IQ returned no retrieval payload in structuredContent.");
        }
        if (!payload.TryGetProperty("stoppedReason", out var stopped) || stopped.ValueKind != JsonValueKind.String || stopped.GetString() != "completed")
        {
            throw new WorkIqException("workiq_retrieval_incomplete", "Work IQ did not complete the retrieval, so no results are returned.");
        }
        if (!payload.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
        {
            throw new WorkIqException("workiq_unexpected_shape", "Work IQ returned a retrieval payload without a results array.");
        }

        var kept = new List<WorkIqRetrievedItem>();
        var withheld = 0;
        foreach (var item in results.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !TryGetString(item, "id", out var id) || !TryGetString(item, "markdown", out var markdown))
            {
                withheld++;
                continue;
            }
            if (!TryGetString(item, "contentProtection", out var protection) || protection != "allowed")
            {
                withheld++;
                continue;
            }
            TryGetString(item, "webUrl", out var webUrl);
            kept.Add(new WorkIqRetrievedItem(id!, markdown!, webUrl));
        }
        return new WorkIqRetrievalResult(kept, withheld, ToolContentTrust.UntrustedTenantContent);
    }

    private const string RetrievalPayloadKey = "application/vnd.ms-workiq.retrieval";

    private static bool TryGetString(JsonElement element, string property, out string? value)
    {
        if (element.TryGetProperty(property, out var found) && found.ValueKind == JsonValueKind.String)
        {
            value = found.GetString();
            return value is not null;
        }
        value = null;
        return false;
    }

    private void RequireEnabled(PreviewFeature feature)
    {
        if (!PreviewFeatures.IsEnabled(_settings, feature))
        {
            throw new WorkIqException("workiq_disabled", $"Work IQ is off. An administrator must set {PreviewFeatures.ConfigurationKey(feature)}.");
        }
    }

    internal async Task<JsonElement> CallToolAsync(string toolName, object arguments, CancellationToken cancellationToken)
    {
        if (!WorkIqToolCatalog.IsCallable(toolName))
        {
            throw new WorkIqException("workiq_tool_not_allowlisted", "That Work IQ tool is not on the reviewed allowlist.");
        }

        var token = await _tokens.GetAccessTokenAsync(Scope, cancellationToken);
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new WorkIqException("workiq_token_unavailable", "No delegated Work IQ token is available for this request.");
        }

        var initialize = await SendAsync(token, null, 1, new
        {
            jsonrpc = "2.0",
            id = 1,
            method = "initialize",
            @params = new { protocolVersion = ProtocolVersion, capabilities = new { }, clientInfo = new { name = "m365-agent-gateway" } },
        }, cancellationToken);
        var initialized = RpcResult(initialize.Message, 1);
        if (!initialized.TryGetProperty("protocolVersion", out var negotiated) || negotiated.ValueKind != JsonValueKind.String || negotiated.GetString() != ProtocolVersion)
        {
            throw new WorkIqException("workiq_protocol_version", "The Work IQ server did not negotiate the protocol revision this gateway uses.");
        }

        await SendAsync(token, initialize.SessionId, null, new { jsonrpc = "2.0", method = "notifications/initialized" }, cancellationToken);

        var call = await SendAsync(token, initialize.SessionId, 2, new
        {
            jsonrpc = "2.0",
            id = 2,
            method = "tools/call",
            @params = new { name = toolName, arguments },
        }, cancellationToken);
        var result = RpcResult(call.Message, 2);
        if (result.TryGetProperty("isError", out var isError) && isError.ValueKind == JsonValueKind.True)
        {
            throw new WorkIqException("workiq_tool_error", "Work IQ reported a tool error. The details are withheld.");
        }
        return result;
    }

    private sealed record Exchange(JsonElement? Message, string? SessionId);

    private async Task<Exchange> SendAsync(string token, string? sessionId, int? expectedId, object body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, EndpointUri)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        request.Headers.TryAddWithoutValidation("MCP-Protocol-Version", ProtocolVersion);
        if (sessionId is not null)
        {
            request.Headers.TryAddWithoutValidation("Mcp-Session-Id", sessionId);
        }

        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!EndpointUri.Equals(response.RequestMessage?.RequestUri))
        {
            throw new WorkIqException("workiq_unexpected_origin", "The response did not come from the fixed Work IQ endpoint.");
        }
        if ((int)response.StatusCode is >= 300 and < 400)
        {
            throw new WorkIqException("workiq_redirect_refused", "Work IQ tried to redirect the request. Redirects are refused.");
        }
        if (!response.IsSuccessStatusCode)
        {
            throw new WorkIqException("workiq_http_status", $"Work IQ answered HTTP {(int)response.StatusCode}.");
        }

        var newSessionId = response.Headers.TryGetValues("Mcp-Session-Id", out var values) ? values.FirstOrDefault() : sessionId;
        if (expectedId is null)
        {
            return new Exchange(null, newSessionId);
        }

        var text = response.Content is null ? string.Empty : await ReadBoundedAsync(response.Content, cancellationToken);
        var isStream = response.Content?.Headers.ContentType?.MediaType == "text/event-stream";
        return new Exchange(isStream ? FindStreamedMessage(text, expectedId.Value) : ParseMessage(text, expectedId.Value), newSessionId);
    }

    private static async Task<string> ReadBoundedAsync(HttpContent content, CancellationToken cancellationToken)
    {
        await using var stream = await content.ReadAsStreamAsync(cancellationToken);
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > MaxResponseBytes)
            {
                throw new WorkIqException("workiq_response_too_large", "The Work IQ response is larger than the gateway's limit.");
            }
            buffer.Write(chunk, 0, read);
        }
        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    private static JsonElement ParseMessage(string text, int expectedId)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(text);
        }
        catch (JsonException)
        {
            throw new WorkIqException("workiq_protocol_error", "Work IQ sent a reply that is not JSON-RPC.");
        }
        using (document)
        {
            if (document.RootElement.ValueKind == JsonValueKind.Object && IsReplyTo(document.RootElement, expectedId))
            {
                return document.RootElement.Clone();
            }
        }
        throw new WorkIqException("workiq_protocol_error", "Work IQ sent no reply to the request.");
    }

    /// <summary>Reads the server-sent events and returns the reply whose id matches the request. Other events are ignored.</summary>
    private static JsonElement FindStreamedMessage(string text, int expectedId)
    {
        var data = new StringBuilder();
        foreach (var line in text.Split('\n'))
        {
            var trimmed = line.TrimEnd('\r');
            if (trimmed.Length == 0)
            {
                var found = TryMatchEvent(data.ToString(), expectedId);
                if (found is not null) return found.Value;
                data.Clear();
            }
            else if (trimmed.StartsWith("data:", StringComparison.Ordinal))
            {
                if (data.Length > 0) data.Append('\n');
                data.Append(trimmed[5..].TrimStart());
            }
        }
        var last = TryMatchEvent(data.ToString(), expectedId);
        return last ?? throw new WorkIqException("workiq_protocol_error", "Work IQ sent no reply to the request.");
    }

    private static JsonElement? TryMatchEvent(string data, int expectedId)
    {
        if (data.Length == 0) return null;
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(data);
        }
        catch (JsonException)
        {
            return null;
        }
        using (document)
        {
            return document.RootElement.ValueKind == JsonValueKind.Object && IsReplyTo(document.RootElement, expectedId)
                ? document.RootElement.Clone()
                : null;
        }
    }

    private static bool IsReplyTo(JsonElement message, int expectedId) =>
        message.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number && id.TryGetInt32(out var value) && value == expectedId;

    private static JsonElement RpcResult(JsonElement? message, int expectedId)
    {
        if (message is not { } reply || !IsReplyTo(reply, expectedId))
        {
            throw new WorkIqException("workiq_protocol_error", "Work IQ sent no reply to the request.");
        }
        if (reply.TryGetProperty("error", out _))
        {
            throw new WorkIqException("workiq_protocol_error", "Work IQ returned a JSON-RPC error. The details are withheld.");
        }
        if (!reply.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Object)
        {
            throw new WorkIqException("workiq_protocol_error", "Work IQ returned a reply without a result object.");
        }
        return result;
    }

    private static string FirstTextContent(JsonElement result)
    {
        if (result.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in content.EnumerateArray())
            {
                if (item.TryGetProperty("type", out var type) && type.GetString() == "text"
                    && item.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
                {
                    return text.GetString()!;
                }
            }
        }
        throw new WorkIqException("workiq_unexpected_shape", "Work IQ returned no text content for the tool result.");
    }
}
