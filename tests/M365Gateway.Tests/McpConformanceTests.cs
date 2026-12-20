using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using M365Gateway.Core.Tools;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

// AGW-MCP-003 DRAFT. NOT COMPILED, NOT RUN. Every expectation here is untested until the project is built
// and the tests are executed. Tests whose name ends in _UNSURE, or that carry an UNSURE comment, rely on
// something the sources do not settle; their assertions are a best reading, not a verified fact.
//
// Scope: raw JSON-RPC over POST /mcp (stateless Streamable HTTP, bearer auth). Apart from anonymous 401 checks,
// McpProtocolTests reaches the endpoint only through the SDK client, so it cannot observe the wire shape, header
// validation, id echo, Origin handling, or the initialize path.
//
// Source tags used in the comments:
//   [SDK]     ModelContextProtocol and ModelContextProtocol.AspNetCore 2.5.0 XML documentation (Core and AspNetCore
//             assemblies). Read from the local NuGet cache earlier in the session; the DLLs and source were not inspected.
//   [BRIEF]   docs/research/MCP_SECURITY.md on feat/m1-integration. Secondary summary of the 2026-07-28 spec;
//             the spec pages were not re-fetched.
//   [CODE]    McpGatewayEndpoint.cs, McpOriginValidationMiddleware.cs, ToolCatalog.cs and ToolContracts.cs on feat/m1-integration.
//   [JSONRPC] JSON-RPC 2.0 sections 4, 4.1 and 5.1.
[Trait("Category", "MCP")]
public sealed class McpConformanceTests
{
    private const string ModernVersion = "2026-07-28";
    private const string LegacyVersion = "2025-11-25";
    private const string AcceptHeader = "application/json, text/event-stream";
    private const string GatewayName = "m365-agent-gateway";

    private sealed record RpcReply(
        HttpStatusCode Status,
        string? ContentType,
        string? CacheControl,
        bool HasSessionIdHeader,
        string RawBody,
        JsonElement Root);

    // ---- request construction -------------------------------------------------

    // [SDK] 2026-07-28 requests carry the protocol version in MCP-Protocol-Version and Mcp-Method on every POST;
    // Mcp-Name is required for tools/call. [SDK] McpHttpHeaders.Method and McpErrorCode.HeaderMismatch remarks.
    private static (string Name, string Value)[] ModernHeaders(string method, string? mcpName = null, string version = ModernVersion)
    {
        return mcpName is null
            ? new[] { ("MCP-Protocol-Version", version), ("Mcp-Method", method) }
            : new[] { ("MCP-Protocol-Version", version), ("Mcp-Method", method), ("Mcp-Name", mcpName) };
    }

    private static HttpRequestMessage Post(
        string json,
        string? accept = AcceptHeader,
        string contentType = "application/json",
        params (string Name, string Value)[] headers)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent(json, Encoding.UTF8, contentType),
        };
        if (accept is not null)
        {
            _ = request.Headers.TryAddWithoutValidation("Accept", accept);
        }

        foreach (var (name, value) in headers)
        {
            _ = request.Headers.TryAddWithoutValidation(name, value);
        }

        return request;
    }

    // [CODE] and [SDK]: per-request _meta carries io.modelcontextprotocol/protocolVersion and
    // io.modelcontextprotocol/clientCapabilities. UNSURE: placed under params._meta, the MCP convention; the
    // SDK reader path was not inspected.
    private static JsonObject WithMeta(
        JsonObject? parameters,
        string version = ModernVersion,
        bool includeClientCapabilities = true,
        JsonNode? clientCapabilities = null)
    {
        var meta = new JsonObject { ["io.modelcontextprotocol/protocolVersion"] = version };
        if (includeClientCapabilities)
        {
            meta["io.modelcontextprotocol/clientCapabilities"] = clientCapabilities ?? new JsonObject();
        }

        var result = parameters ?? new JsonObject();
        result["_meta"] = meta;
        return result;
    }

    private static JsonObject Rpc(string method, JsonNode? id, JsonObject? parameters)
    {
        var body = new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method };
        if (id is not null)
        {
            body["id"] = id;
        }

        if (parameters is not null)
        {
            body["params"] = parameters;
        }

        return body;
    }

    private static JsonObject ToolCall(string name, JsonObject? arguments = null) => new()
    {
        ["name"] = name,
        ["arguments"] = arguments ?? new JsonObject(),
    };

    private static JsonObject EmailArguments(string subject) => new()
    {
        ["to"] = new JsonArray("alex.wilber@contoso.example"),
        ["subject"] = subject,
        ["body_text"] = "Synthetic test message. No real email is sent.",
    };

    private static JsonObject InitializeBody(JsonNode? id, string protocolVersion) =>
        Rpc("initialize", id, new JsonObject
        {
            ["protocolVersion"] = protocolVersion,
            ["capabilities"] = new JsonObject(),
            ["clientInfo"] = new JsonObject { ["name"] = "mcp-conformance-draft", ["version"] = "0.0.0" },
        });

    // Builds a fully-specified 2026-07-28 request (version header, Mcp-Method, optional Mcp-Name, _meta) and sends it.
    private static Task<RpcReply> ModernAsync(HttpClient client, string method, JsonNode? id, JsonObject? parameters, string? mcpName = null)
    {
        var body = Rpc(method, id, WithMeta(parameters));
        return ExecuteAsync(client, Post(body.ToJsonString(), headers: ModernHeaders(method, mcpName)));
    }

    // ---- transport and response reading ---------------------------------------

    private static async Task<RpcReply> ExecuteAsync(HttpClient client, HttpRequestMessage request)
    {
        using var response = await client.SendAsync(request);
        var raw = await response.Content.ReadAsStringAsync();
        var mediaType = response.Content.Headers.ContentType?.MediaType;
        var payload = mediaType == "text/event-stream" ? LastSseData(raw) : raw;

        var root = default(JsonElement);
        try
        {
            using var document = JsonDocument.Parse(payload);
            root = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            // Non-JSON bodies leave Root undefined; the assertions in each test report the raw body.
        }

        return new RpcReply(
            response.StatusCode,
            mediaType,
            response.Headers.CacheControl?.ToString(),
            response.Headers.Contains("Mcp-Session-Id"),
            raw,
            root);
    }

    // UNSURE: assumes the final JSON-RPC response is the last "data:" line of the SSE body ([BRIEF] section 2
    // says progress notifications precede the final response on a request-scoped stream).
    private static string LastSseData(string raw)
    {
        var dataLines = raw.Split('\n')
            .Where(line => line.StartsWith("data:", StringComparison.Ordinal))
            .ToArray();
        return dataLines.Length == 0 ? string.Empty : dataLines[^1]["data:".Length..].Trim();
    }

    private static void AssertJsonRpcResult(RpcReply reply)
    {
        Assert.Equal(JsonValueKind.Object, reply.Root.ValueKind);
        Assert.False(reply.Root.TryGetProperty("error", out _));
    }

    private static JsonElement ResultOf(RpcReply reply)
    {
        AssertJsonRpcResult(reply);
        return reply.Root.GetProperty("result");
    }

    private static JsonElement ErrorOf(RpcReply reply)
    {
        Assert.Equal(JsonValueKind.Object, reply.Root.ValueKind);
        Assert.True(reply.Root.TryGetProperty("error", out var error));
        return error;
    }

    // ---- version negotiation and discovery ------------------------------------

    [Fact]
    public async Task Server_discover_with_2026_07_28_metadata_advertises_only_per_request_versions_and_tools()
    {
        // [SDK] ConfigureDiscover and DiscoverResult.SupportedVersions remarks: a successful server/discover advertises
        // only per-request-metadata versions, currently 2026-07-28; initialize-only versions are not listed.
        // [BRIEF] section 1: servers MUST implement server/discover.
        // UNSURE: the JSON name "supportedVersions" is inferred from the C# property name.
        using var factory = new TestGatewayFactory();
        using var client = factory.CreateAgentClient();

        var reply = await ModernAsync(client, "server/discover", JsonValue.Create(1), null);

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        var result = ResultOf(reply);
        var versions = result.GetProperty("supportedVersions").EnumerateArray().Select(v => v.GetString()).ToArray();
        Assert.Contains(ModernVersion, versions);
        Assert.DoesNotContain(LegacyVersion, versions);
        // [CODE] ConfigureDiscover is registered by the SDK; ListTools and CallTool handlers are set in
        // McpGatewayEndpoint.AddGatewayMcp, so a tools capability is expected.
        Assert.True(result.GetProperty("capabilities").TryGetProperty("tools", out _));
        Assert.False(reply.HasSessionIdHeader);
    }

    [Fact]
    public async Task Server_discover_without_version_metadata_is_refused_as_invalid_params()
    {
        // The SDK requires per-request metadata declaring a supported protocol version, also on discover.
        using var factory = new TestGatewayFactory();
        using var client = factory.CreateAgentClient();

        var body = Rpc("server/discover", JsonValue.Create(2), new JsonObject());
        var reply = await ExecuteAsync(client, Post(body.ToJsonString()));

        Assert.Equal(-32602, ErrorOf(reply).GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task Server_discover_result_carries_ttl_and_cache_scope_defaults_UNSURE()
    {
        // [SDK] DiscoverResult.TimeToLive and CacheScope remarks: both are required by spec PR #2855 and the SDK
        // emits 0 and "private" when the application sets nothing.
        // UNSURE: the wire names "ttlMs" and "cacheScope" are inferred, not checked on the wire.
        using var factory = new TestGatewayFactory();
        using var client = factory.CreateAgentClient();

        var reply = await ModernAsync(client, "server/discover", JsonValue.Create(3), null);

        var result = ResultOf(reply);
        Assert.Equal(0, result.GetProperty("ttlMs").GetInt32());
        Assert.Equal("private", result.GetProperty("cacheScope").GetString());
    }

    [Fact]
    public async Task Unsupported_protocol_version_in_header_and_meta_returns_400_with_minus_32022_and_supported_list()
    {
        // [SDK] McpErrorCode.UnsupportedProtocolVersion remarks: HTTP 400, data carries supported[] and requested.
        // [SDK] StreamableHttpHandler.ValidateProtocolVersionHeader remarks: an invalid or unsupported header is a 400.
        // [BRIEF] section 1 and R-01: unsupported version gets 400 and -32022.
        // [JSONRPC] section 5: the id is echoed when it can be read.
        // UNSURE: the data field names "supported" and "requested" are assumed camelCase.
        using var factory = new TestGatewayFactory();
        using var client = factory.CreateAgentClient();
        const string unknown = "1999-01-01";

        var body = Rpc("tools/list", JsonValue.Create(11), WithMeta(null, unknown));
        var reply = await ExecuteAsync(client, Post(body.ToJsonString(), headers: ModernHeaders("tools/list", null, unknown)));

        Assert.Equal(HttpStatusCode.BadRequest, reply.Status);
        var error = ErrorOf(reply);
        Assert.Equal(-32022, error.GetProperty("code").GetInt32());
        Assert.Equal(11, reply.Root.GetProperty("id").GetInt32());
        var data = error.GetProperty("data");
        var supported = data.GetProperty("supported").EnumerateArray().Select(v => v.GetString()).ToArray();
        Assert.Contains(ModernVersion, supported);
        Assert.Equal(unknown, data.GetProperty("requested").GetString());
    }

    [Fact]
    public async Task Header_and_meta_protocol_version_mismatch_returns_400_with_minus_32020_UNSURE()
    {
        // [BRIEF] T-01 lists a _meta/HTTP-header mismatch among the header failures, expected as 400 with -32020.
        // [SDK] StreamableHttpHandler.ValidateProtocolVersionEnvelope remarks: header and body must agree.
        // [SDK] McpErrorCode.HeaderMismatch remarks: a header value that differs from the body is a HeaderMismatch.
        // UNSURE: the SDK may use a different error code for a version mismatch; only the status is firmly sourced.
        using var factory = new TestGatewayFactory();
        using var client = factory.CreateAgentClient();

        var body = Rpc("tools/list", JsonValue.Create(12), WithMeta(null, LegacyVersion));
        var reply = await ExecuteAsync(client, Post(body.ToJsonString(), headers: ModernHeaders("tools/list")));

        Assert.Equal(HttpStatusCode.BadRequest, reply.Status);
        Assert.Equal(-32020, ErrorOf(reply).GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task Initialize_with_2025_11_25_negotiates_that_version_and_returns_no_session_id_UNSURE()
    {
        // [SDK] McpClientOptions.ProtocolVersion remarks: for initialize-handshake clients the server returns the
        // requested initialize-capable version when supported; the gateway sets no ProtocolVersion pin, so the default applies.
        // [SDK] HttpServerTransportOptions.SessionMode remarks: in Stateless mode no Mcp-Session-Id header is used.
        // UNSURE: whether initialize is served at all in pure Stateless mode; the SDK remarks suggest it is.
        // NOTE: [BRIEF] R-01 asks for legacy initialize to be default-off. This test pins the SDK default instead,
        // so it documents a gap against R-01 rather than an intended behaviour.
        using var factory = new TestGatewayFactory();
        using var client = factory.CreateAgentClient();

        var reply = await ExecuteAsync(client, Post(InitializeBody(JsonValue.Create(21), LegacyVersion).ToJsonString()));

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        var result = ResultOf(reply);
        Assert.Equal(LegacyVersion, result.GetProperty("protocolVersion").GetString());
        Assert.Equal(GatewayName, result.GetProperty("serverInfo").GetProperty("name").GetString());
        Assert.True(result.GetProperty("capabilities").TryGetProperty("tools", out _));
        Assert.False(reply.HasSessionIdHeader);
    }

    [Fact]
    public async Task Initialize_with_an_unknown_version_negotiates_2025_11_25_UNSURE()
    {
        // [SDK] McpClientOptions.ProtocolVersion remarks: otherwise the server returns 2025-11-25.
        // UNSURE: the remarks sit on the client options; the server-side fallback was not verified at runtime.
        using var factory = new TestGatewayFactory();
        using var client = factory.CreateAgentClient();

        var reply = await ExecuteAsync(client, Post(InitializeBody(JsonValue.Create(23), "1999-01-01").ToJsonString()));

        Assert.Equal(LegacyVersion, ResultOf(reply).GetProperty("protocolVersion").GetString());
    }

    [Fact]
    public async Task Initialize_with_2026_07_28_is_not_negotiated_as_a_session_UNSURE()
    {
        // [SDK] InitializeRequestParams.ProtocolVersion remarks: 2026-07-28 does not use initialize.
        // UNSURE: the SDK may answer -32022 or fall back to 2025-11-25. Either is accepted here, and no session id may appear.
        using var factory = new TestGatewayFactory();
        using var client = factory.CreateAgentClient();

        var reply = await ExecuteAsync(client, Post(InitializeBody(JsonValue.Create(22), ModernVersion).ToJsonString()));

        Assert.Equal(JsonValueKind.Object, reply.Root.ValueKind);
        Assert.False(reply.HasSessionIdHeader);
        if (reply.Root.TryGetProperty("error", out var error))
        {
            Assert.Equal(-32022, error.GetProperty("code").GetInt32());
        }
        else
        {
            Assert.Equal(LegacyVersion, ResultOf(reply).GetProperty("protocolVersion").GetString());
        }
    }

    [Fact]
    public async Task Initialized_notification_after_legacy_initialize_is_accepted_with_202_and_no_body_UNSURE()
    {
        // [BRIEF] sections 1 and 2: notifications are accepted with 202 and no body.
        // UNSURE: a stateless server may treat the legacy notification differently.
        using var factory = new TestGatewayFactory();
        using var client = factory.CreateAgentClient();

        var body = Rpc("notifications/initialized", null, null);
        var reply = await ExecuteAsync(client, Post(body.ToJsonString(), headers: new[] { ("MCP-Protocol-Version", LegacyVersion) }));

        Assert.Equal(HttpStatusCode.Accepted, reply.Status);
        Assert.Equal("", reply.RawBody);
    }

    // ---- header mirroring (2026-07-28 only) -----------------------------------

    [Fact]
    public async Task Missing_Mcp_Method_header_on_a_2026_07_28_request_returns_400_with_minus_32020()
    {
        // [SDK] McpErrorCode.HeaderMismatch remarks: a missing required standard header (Mcp-Method, Mcp-Name) is a HeaderMismatch.
        // [SDK] StreamableHttpHandler.ValidateMcpHeaders remarks: validated for HTTP-standardized versions.
        // [BRIEF] T-01: 400 with -32020 for header failures.
        using var factory = new TestGatewayFactory();
        using var client = factory.CreateAgentClient();

        var body = Rpc("tools/list", JsonValue.Create(31), WithMeta(null));
        var reply = await ExecuteAsync(client, Post(body.ToJsonString(), headers: new[] { ("MCP-Protocol-Version", ModernVersion) }));

        Assert.Equal(HttpStatusCode.BadRequest, reply.Status);
        Assert.Equal(-32020, ErrorOf(reply).GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task Mcp_Method_header_that_differs_from_the_body_method_returns_400_with_minus_32020()
    {
        // [SDK] McpErrorCode.HeaderMismatch remarks: a header value that does not match the body is a HeaderMismatch.
        using var factory = new TestGatewayFactory();
        using var client = factory.CreateAgentClient();

        var body = Rpc("tools/list", JsonValue.Create(32), WithMeta(null));
        var reply = await ExecuteAsync(client, Post(body.ToJsonString(), headers: ModernHeaders("tools/call")));

        Assert.Equal(HttpStatusCode.BadRequest, reply.Status);
        Assert.Equal(-32020, ErrorOf(reply).GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task Tools_call_without_Mcp_Name_header_returns_400_with_minus_32020()
    {
        // [SDK] McpHttpHeaders.Name remarks: Mcp-Name is required for tools/call and takes its value from params.name.
        using var factory = new TestGatewayFactory();
        using var client = factory.CreateAgentClient();

        var body = Rpc("tools/call", JsonValue.Create(33), WithMeta(ToolCall("m365_user_profile")));
        var reply = await ExecuteAsync(client, Post(body.ToJsonString(), headers: ModernHeaders("tools/call")));

        Assert.Equal(HttpStatusCode.BadRequest, reply.Status);
        Assert.Equal(-32020, ErrorOf(reply).GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task Mcp_Name_header_that_differs_from_params_name_returns_400_with_minus_32020()
    {
        // [SDK] McpErrorCode.HeaderMismatch remarks; [BRIEF] section 2: the JSON-RPC body is the source of truth.
        using var factory = new TestGatewayFactory();
        using var client = factory.CreateAgentClient();

        var body = Rpc("tools/call", JsonValue.Create(34), WithMeta(ToolCall("m365_user_profile")));
        var reply = await ExecuteAsync(client, Post(body.ToJsonString(), headers: ModernHeaders("tools/call", "m365_search_files")));

        Assert.Equal(HttpStatusCode.BadRequest, reply.Status);
        Assert.Equal(-32020, ErrorOf(reply).GetProperty("code").GetInt32());
    }

    [Fact]
    public async Task Meta_client_capabilities_missing_or_not_an_object_is_refused_with_400()
    {
        // [SDK] StreamableHttpHandler.ValidateRequiredPerRequestMeta remarks: clientCapabilities must be present and be a
        // JSON object; the rejection is made at the HTTP layer with 400.
        // UNSURE: the JSON-RPC error code is not asserted; the sources do not name it.
        using var factory = new TestGatewayFactory();
        using var client = factory.CreateAgentClient();

        var missing = Rpc("tools/list", JsonValue.Create(51), WithMeta(null, includeClientCapabilities: false));
        var missingReply = await ExecuteAsync(client, Post(missing.ToJsonString(), headers: ModernHeaders("tools/list")));
        Assert.Equal(HttpStatusCode.BadRequest, missingReply.Status);

        var notObject = Rpc("tools/list", JsonValue.Create(52), WithMeta(null, clientCapabilities: JsonValue.Create("not-an-object")));
        var notObjectReply = await ExecuteAsync(client, Post(notObject.ToJsonString(), headers: ModernHeaders("tools/list")));
        Assert.Equal(HttpStatusCode.BadRequest, notObjectReply.Status);
    }

    // ---- malformed JSON-RPC and ids -------------------------------------------

    [Fact]
    public async Task Malformed_json_is_refused_with_null_id_using_invalid_request()
    {
        // Known deviation: JSON-RPC 2.0 section 5.1 asks for -32700 (parse error), but the MCP SDK answers -32600.
        // This pins the current behaviour so that an SDK upgrade which changes it is noticed.
        using var factory = new TestGatewayFactory();
        using var client = factory.CreateAgentClient();

        var reply = await ExecuteAsync(client, Post("{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":\"tools/list\""));

        Assert.Equal(-32600, ErrorOf(reply).GetProperty("code").GetInt32());
        Assert.Equal(JsonValueKind.Null, reply.Root.GetProperty("id").ValueKind);
        Assert.True((int)reply.Status < 500);
    }

    [Fact]
    public async Task Empty_body_is_a_client_error_and_never_a_server_error()
    {
        // Robustness expectation: an empty POST body must not produce a 5xx. The exact code is not asserted.
        using var factory = new TestGatewayFactory();
        using var client = factory.CreateAgentClient();

        var reply = await ExecuteAsync(client, Post(string.Empty));

        Assert.True((int)reply.Status < 500);
    }

    [Fact]
    public async Task Missing_or_wrong_jsonrpc_member_is_an_invalid_request_minus_32600()
    {
        // [JSONRPC] section 5.1: -32600 Invalid Request. The SDK rejects the body before reading the id, so it is null.
        using var factory = new TestGatewayFactory();
        using var client = factory.CreateAgentClient();

        foreach (var json in new[]
        {
            "{\"id\":7,\"method\":\"tools/list\"}",
            "{\"jsonrpc\":\"1.0\",\"id\":7,\"method\":\"tools/list\"}",
        })
        {
            var reply = await ExecuteAsync(client, Post(json));

            Assert.Equal(-32600, ErrorOf(reply).GetProperty("code").GetInt32());
            Assert.Equal(JsonValueKind.Null, reply.Root.GetProperty("id").ValueKind);
        }
    }

    [Fact]
    public async Task Unknown_method_returns_minus_32601_and_echoes_the_numeric_id()
    {
        // [SDK] McpErrorCode.MethodNotFound remarks. The -32601 number is the JSON-RPC standard code, not an SDK remark.
        // [JSONRPC] section 5.1 and section 4: the id is echoed.
        // UNSURE: HTTP 404 is taken from [BRIEF] section 1 (spec changelog minor change 12), which was not checked against the spec text.
        using var factory = new TestGatewayFactory();
        using var client = factory.CreateAgentClient();

        var reply = await ModernAsync(client, "conformance/unknownMethod", JsonValue.Create(42), null);

        Assert.Equal(HttpStatusCode.NotFound, reply.Status);
        Assert.Equal(-32601, ErrorOf(reply).GetProperty("code").GetInt32());
        Assert.Equal(42, reply.Root.GetProperty("id").GetInt32());
    }

    [Fact]
    public async Task String_request_id_is_echoed_verbatim()
    {
        // [JSONRPC] section 4: the response carries the same id value as the request.
        using var factory = new TestGatewayFactory();
        using var client = factory.CreateAgentClient();

        var reply = await ModernAsync(client, "tools/list", JsonValue.Create("conf-string-id-1"), null);

        AssertJsonRpcResult(reply);
        var id = reply.Root.GetProperty("id");
        Assert.Equal(JsonValueKind.String, id.ValueKind);
        Assert.Equal("conf-string-id-1", id.GetString());
    }

    [Fact]
    public async Task Numeric_request_id_is_echoed_as_a_number()
    {
        // [JSONRPC] section 4: the response carries the same id value; a number must not come back as a string.
        using var factory = new TestGatewayFactory();
        using var client = factory.CreateAgentClient();

        var reply = await ModernAsync(client, "tools/list", JsonValue.Create(1234567), null);

        AssertJsonRpcResult(reply);
        var id = reply.Root.GetProperty("id");
        Assert.Equal(JsonValueKind.Number, id.ValueKind);
        Assert.Equal(1234567L, id.GetInt64());
    }

    [Fact]
    public async Task Requests_without_an_id_are_notifications_and_get_202_with_no_body()
    {
        // [JSONRPC] section 4.1: a notification gets no reply. [BRIEF] section 2: notifications are accepted with 202.
        using var factory = new TestGatewayFactory();
        using var client = factory.CreateAgentClient();

        var listNotification = await ModernAsync(client, "tools/list", null, null);
        Assert.Equal(HttpStatusCode.Accepted, listNotification.Status);
        Assert.Equal("", listNotification.RawBody);

        var unknownNotification = await ModernAsync(client, "notifications/conformance-unknown", null, null);
        Assert.Equal(HttpStatusCode.Accepted, unknownNotification.Status);
        Assert.Equal("", unknownNotification.RawBody);
    }

    // ---- content type and Origin ----------------------------------------------

    [Fact]
    public async Task Successful_post_response_uses_application_json_or_event_stream()
    {
        // [BRIEF] section 2: a request receives either one JSON response or a request-scoped SSE stream.
        using var factory = new TestGatewayFactory();
        using var client = factory.CreateAgentClient();

        var reply = await ModernAsync(client, "tools/list", JsonValue.Create(61), null);

        AssertJsonRpcResult(reply);
        Assert.True(reply.ContentType is "application/json" or "text/event-stream");
    }

    [Fact]
    public async Task Post_without_accept_header_is_not_a_server_error_UNSURE()
    {
        // [BRIEF] section 2: clients MUST send Accept. Server behaviour when it is omitted is not stated.
        // UNSURE: the exact status is not asserted; only the absence of a 5xx is.
        using var factory = new TestGatewayFactory();
        using var client = factory.CreateAgentClient();

        var body = Rpc("tools/list", JsonValue.Create(62), WithMeta(null));
        var reply = await ExecuteAsync(client, Post(body.ToJsonString(), accept: null, headers: ModernHeaders("tools/list")));

        Assert.True((int)reply.Status < 500);
    }

    [Fact]
    public async Task Post_with_text_plain_content_type_is_not_a_server_error_UNSURE()
    {
        // Robustness expectation: a mislabelled body must not produce a 5xx. The 415 vs 400 choice is not asserted.
        using var factory = new TestGatewayFactory();
        using var client = factory.CreateAgentClient();

        var body = Rpc("tools/list", JsonValue.Create(63), WithMeta(null));
        var reply = await ExecuteAsync(client, Post(body.ToJsonString(), contentType: "text/plain", headers: ModernHeaders("tools/list")));

        Assert.True((int)reply.Status < 500);
    }

    [Fact]
    public async Task Get_and_delete_on_mcp_return_405_in_stateless_mode()
    {
        // [SDK] HttpServerTransportOptions.SessionMode remarks: GET and DELETE are disabled in Stateless mode.
        // [SDK] StatefulForInitializeClients remarks: 2026-07-28 clients receive 405 for GET and DELETE.
        // [BRIEF] section 2: a server compatible only with 2026-07-28 SHOULD answer GET and DELETE with 405.
        using var factory = new TestGatewayFactory();
        using var client = factory.CreateAgentClient();

        using var get = await client.GetAsync("/mcp");
        Assert.Equal(HttpStatusCode.MethodNotAllowed, get.StatusCode);

        using var delete = await client.DeleteAsync("/mcp");
        Assert.Equal(HttpStatusCode.MethodNotAllowed, delete.StatusCode);
    }

    [Fact]
    public async Task Allowed_origin_with_valid_bearer_reaches_the_protocol_layer()
    {
        // [CODE] McpOriginValidationMiddleware allows the request origin http://localhost (the TestServer host).
        // HostFilteringTests stops at 401 without credentials; this test covers the authenticated path end to end.
        using var factory = new TestGatewayFactory();
        using var client = factory.CreateAgentClient();

        var body = Rpc("tools/list", JsonValue.Create(71), WithMeta(null));
        var headers = ModernHeaders("tools/list").Append(("Origin", "http://localhost")).ToArray();
        var reply = await ExecuteAsync(client, Post(body.ToJsonString(), headers: headers));

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        Assert.NotEmpty(ResultOf(reply).GetProperty("tools").EnumerateArray());
    }

    [Fact]
    public async Task Disallowed_origin_with_valid_bearer_is_refused_with_403_json_and_no_store()
    {
        // [CODE] McpOriginValidationMiddleware: 403, body error "forbidden_origin", Content-Type application/json,
        // Cache-Control no-store. The middleware runs before UseAuthentication and MapMcp, so a valid bearer does not bypass it.
        using var factory = new TestGatewayFactory();
        using var client = factory.CreateAgentClient();

        var body = Rpc("tools/call", JsonValue.Create(72), WithMeta(ToolCall("m365_user_profile")));
        var headers = ModernHeaders("tools/call", "m365_user_profile").Append(("Origin", "https://attacker.example")).ToArray();
        var reply = await ExecuteAsync(client, Post(body.ToJsonString(), headers: headers));

        Assert.Equal(HttpStatusCode.Forbidden, reply.Status);
        Assert.Equal("application/json", reply.ContentType);
        Assert.Equal("no-store", reply.CacheControl);
        Assert.Equal(JsonValueKind.Object, reply.Root.ValueKind);
        Assert.Equal("forbidden_origin", reply.Root.GetProperty("error").GetString());
        Assert.False(reply.Root.TryGetProperty("result", out _));
    }

    [Theory]
    [InlineData("ftp://localhost")]
    [InlineData("file:///")]
    [InlineData("https://localhost")]
    [InlineData("http://localhost:9999")]
    [InlineData("http://localhost/?x=1")]
    [InlineData("http://localhost/#fragment")]
    public async Task Origin_that_is_not_the_exact_request_or_configured_origin_is_refused(string origin)
    {
        // [CODE] McpOriginValidationMiddleware: non-http(s) scheme, query, fragment, port mismatch and scheme mismatch are refused.
        // The configured PublicBaseUrl (appsettings: http://localhost:5080) is not one of these values.
        // HostFilteringTests covers userinfo, a non-root path, a literal "null" and a multi-value Origin; these variants are not covered there.
        using var factory = new TestGatewayFactory();
        using var client = factory.CreateAgentClient();

        var body = Rpc("tools/list", JsonValue.Create(73), WithMeta(null));
        var headers = ModernHeaders("tools/list").Append(("Origin", origin)).ToArray();
        var reply = await ExecuteAsync(client, Post(body.ToJsonString(), headers: headers));

        Assert.Equal(HttpStatusCode.Forbidden, reply.Status);
        Assert.Equal("forbidden_origin", reply.Root.GetProperty("error").GetString());
    }

    // ---- stateless session header ---------------------------------------------

    [Fact]
    public async Task Client_supplied_Mcp_Session_Id_is_ignored_and_no_session_id_is_minted()
    {
        // [SDK] HttpServerTransportOptions.SessionMode remarks: on 2026-07-28 and later, a request carrying Mcp-Session-Id is
        // ignored in every mode, and the server must not mint or echo session ids for those revisions.
        // [BRIEF] section 2: there are no protocol sessions in 2026-07-28.
        using var factory = new TestGatewayFactory();
        using var client = factory.CreateAgentClient();

        var body = Rpc("tools/list", JsonValue.Create(81), WithMeta(null));
        var headers = ModernHeaders("tools/list").Append(("Mcp-Session-Id", "conformance-client-session")).ToArray();
        var reply = await ExecuteAsync(client, Post(body.ToJsonString(), headers: headers));

        AssertJsonRpcResult(reply);
        Assert.False(reply.HasSessionIdHeader);
    }

    // ---- tools/list shape -----------------------------------------------------

    [Fact]
    public async Task Tools_list_entries_have_wire_shape_annotations_output_envelope_and_gateway_metadata()
    {
        // [CODE] ToolCatalog: every inputSchema declares type object. McpGatewayEndpoint.ToProtocolTool: annotations and
        // m365-gateway/* _meta keys. BuildEnvelopeOutputSchema: outputSchema.required is ok, status, meta.
        // Tool field names (name, description, inputSchema, annotations, outputSchema, _meta) follow the MCP tool schema.
        using var factory = new TestGatewayFactory();
        using var client = factory.CreateAgentClient();

        var reply = await ModernAsync(client, "tools/list", JsonValue.Create(91), null);

        var tools = ResultOf(reply).GetProperty("tools").EnumerateArray().ToArray();
        Assert.NotEmpty(tools);
        var names = tools.Select(tool => tool.GetProperty("name").GetString()!).ToArray();
        Assert.Equal(names.Length, names.Distinct(StringComparer.Ordinal).Count());

        foreach (var tool in tools)
        {
            var name = tool.GetProperty("name").GetString()!;
            Assert.False(string.IsNullOrWhiteSpace(tool.GetProperty("description").GetString()), name);
            Assert.Equal("object", tool.GetProperty("inputSchema").GetProperty("type").GetString());

            var annotations = tool.GetProperty("annotations");
            Assert.True(annotations.GetProperty("readOnlyHint").ValueKind is JsonValueKind.True or JsonValueKind.False, name);
            Assert.True(annotations.GetProperty("destructiveHint").ValueKind is JsonValueKind.True or JsonValueKind.False, name);
            Assert.True(annotations.GetProperty("idempotentHint").ValueKind is JsonValueKind.True or JsonValueKind.False, name);
            Assert.True(annotations.GetProperty("openWorldHint").GetBoolean(), name);

            var outputRequired = tool.GetProperty("outputSchema").GetProperty("required").EnumerateArray().Select(v => v.GetString()).ToArray();
            Assert.Contains("ok", outputRequired);
            Assert.Contains("status", outputRequired);
            Assert.Contains("meta", outputRequired);

            var meta = tool.GetProperty("_meta");
            Assert.False(string.IsNullOrEmpty(meta.GetProperty("m365-gateway/operation").GetString()), name);
            Assert.True(meta.GetProperty("m365-gateway/requiresApproval").ValueKind is JsonValueKind.True or JsonValueKind.False, name);
            Assert.False(string.IsNullOrEmpty(meta.GetProperty("m365-gateway/provider").GetString()), name);
            Assert.True(meta.TryGetProperty("m365-gateway/toolVersion", out _), name);
        }
    }

    [Fact]
    public async Task Write_tools_are_destructive_and_approval_gated_while_read_tools_are_read_only_hinted()
    {
        // [CODE] McpGatewayEndpoint.ToProtocolTool: ReadOnlyHint = Read, DestructiveHint = Write, IdempotentHint = Read.
        // [CODE] ToolCatalog: write tools (m365_send_email, m365_post_teams_message) have RequiresApproval = true; read tools do not.
        using var factory = new TestGatewayFactory();
        using var client = factory.CreateAgentClient();

        var reply = await ModernAsync(client, "tools/list", JsonValue.Create(92), null);
        var tools = ResultOf(reply).GetProperty("tools").EnumerateArray().ToArray();

        var sawWrite = false;
        var sawRead = false;
        foreach (var tool in tools)
        {
            var name = tool.GetProperty("name").GetString()!;
            var meta = tool.GetProperty("_meta");
            var operation = meta.GetProperty("m365-gateway/operation").GetString();
            var requiresApproval = meta.GetProperty("m365-gateway/requiresApproval").GetBoolean();
            var annotations = tool.GetProperty("annotations");

            if (operation == "Write")
            {
                sawWrite = true;
                Assert.False(annotations.GetProperty("readOnlyHint").GetBoolean(), name);
                Assert.True(annotations.GetProperty("destructiveHint").GetBoolean(), name);
                Assert.False(annotations.GetProperty("idempotentHint").GetBoolean(), name);
                Assert.True(requiresApproval, name);
            }
            else
            {
                sawRead = true;
                Assert.Equal("Read", operation);
                Assert.True(annotations.GetProperty("readOnlyHint").GetBoolean(), name);
                Assert.False(annotations.GetProperty("destructiveHint").GetBoolean(), name);
                Assert.True(annotations.GetProperty("idempotentHint").GetBoolean(), name);
                Assert.False(requiresApproval, name);
            }
        }

        Assert.True(sawWrite);
        Assert.True(sawRead);
    }

    [Fact]
    public async Task Read_only_agent_tools_list_contains_no_write_operations_on_the_wire()
    {
        // [CODE] ListVisibleToolsAsync is filtered per principal. The SDK-client test already checks that send_email is absent;
        // this checks the wire representation of every entry.
        using var factory = new TestGatewayFactory();
        using var client = factory.CreateAgentClient(factory.ReadOnlyKey);

        var reply = await ModernAsync(client, "tools/list", JsonValue.Create(93), null);

        var tools = ResultOf(reply).GetProperty("tools").EnumerateArray().ToArray();
        Assert.NotEmpty(tools);
        Assert.All(tools, tool => Assert.Equal("Read", tool.GetProperty("_meta").GetProperty("m365-gateway/operation").GetString()));
    }

    [Fact]
    public async Task Request_without_version_metadata_cannot_list_write_tools_for_read_only_agent_UNSURE()
    {
        // [CODE] ListToolsAsync filters by the authenticated principal, whatever the protocol path.
        // UNSURE: whether a metadata-free request is accepted at all is not known. The assertion accepts either a 4xx
        // refusal or a 200 result that contains no write tools.
        using var factory = new TestGatewayFactory();
        using var client = factory.CreateAgentClient(factory.ReadOnlyKey);

        var body = Rpc("tools/list", JsonValue.Create(94), new JsonObject());
        var reply = await ExecuteAsync(client, Post(body.ToJsonString()));

        if (reply.Status == HttpStatusCode.OK)
        {
            var tools = ResultOf(reply).GetProperty("tools").EnumerateArray().ToArray();
            Assert.All(tools, tool => Assert.Equal("Read", tool.GetProperty("_meta").GetProperty("m365-gateway/operation").GetString()));
        }
        else
        {
            Assert.True((int)reply.Status is >= 400 and < 500);
        }
    }

    // ---- tools/call shape -----------------------------------------------------

    [Fact]
    public async Task Tools_call_success_returns_one_text_block_and_a_structuredContent_with_the_same_envelope()
    {
        // [CODE] ToCallToolResult: one TextContentBlock whose text is the envelope JSON, plus StructuredContent serialized from the
        // same envelope with the same options, so the two should match exactly. IsError is false for status completed.
        // UNSURE: the final raw-text comparison assumes both serializations use identical options and whitespace; not verified.
        // MCP CallToolResult fields (content, structuredContent, isError) per the tool schema.
        using var factory = new TestGatewayFactory();
        using var client = factory.CreateAgentClient();

        var body = Rpc("tools/call", JsonValue.Create(101), WithMeta(ToolCall("m365_user_profile")));
        var reply = await ExecuteAsync(client, Post(body.ToJsonString(), headers: ModernHeaders("tools/call", "m365_user_profile")));

        var result = ResultOf(reply);
        if (result.TryGetProperty("isError", out var isError))
        {
            Assert.False(isError.GetBoolean());
        }

        var content = result.GetProperty("content").EnumerateArray().ToArray();
        Assert.Single(content);
        Assert.Equal("text", content[0].GetProperty("type").GetString());

        var structured = result.GetProperty("structuredContent");
        Assert.Equal(ToolResultStatuses.Completed, structured.GetProperty("status").GetString());
        Assert.True(structured.GetProperty("ok").GetBoolean());

        using var text = JsonDocument.Parse(content[0].GetProperty("text").GetString()!);
        Assert.Equal(structured.GetRawText(), text.RootElement.GetRawText());
    }

    [Fact]
    public async Task Tools_call_with_invalid_arguments_is_isError_with_a_validation_error_envelope()
    {
        // [CODE] ToolCatalog m365_search_files: query is required and top is an integer from 1 to 25. The existing SDK-client
        // test checks a missing query; this checks the wire shape for a wrong type with the query missing.
        using var factory = new TestGatewayFactory();
        using var client = factory.CreateAgentClient();

        var args = new JsonObject { ["top"] = "five" };
        var body = Rpc("tools/call", JsonValue.Create(102), WithMeta(ToolCall("m365_search_files", args)));
        var reply = await ExecuteAsync(client, Post(body.ToJsonString(), headers: ModernHeaders("tools/call", "m365_search_files")));

        var result = ResultOf(reply);
        Assert.True(result.GetProperty("isError").GetBoolean());
        var structured = result.GetProperty("structuredContent");
        Assert.Equal(ToolResultStatuses.ValidationError, structured.GetProperty("status").GetString());
        Assert.False(structured.GetProperty("ok").GetBoolean());
        Assert.Equal("validation_error", structured.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task Tools_call_for_an_unknown_tool_is_reported_as_an_isError_result_UNSURE()
    {
        // [CODE] CallToolAsync maps the pipeline envelope (unknown_tool) to a CallToolResult with IsError = true.
        // The existing SDK-client test asserts the same through the client.
        // UNSURE: the MCP tools specification in 2025-11-25 describes unknown tools as JSON-RPC protocol errors, while this
        // gateway returns a result. This test pins the current code path. The reviewer must decide the intended behaviour.
        using var factory = new TestGatewayFactory();
        using var client = factory.CreateAgentClient();

        var body = Rpc("tools/call", JsonValue.Create(103), WithMeta(ToolCall("raw_graph_request")));
        var reply = await ExecuteAsync(client, Post(body.ToJsonString(), headers: ModernHeaders("tools/call", "raw_graph_request")));

        var result = ResultOf(reply);
        Assert.True(result.GetProperty("isError").GetBoolean());
        Assert.Equal("unknown_tool", result.GetProperty("structuredContent").GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task Approval_gated_write_returns_isError_false_with_an_approval_required_envelope()
    {
        // [CODE] ToCallToolResult: IsError = status is not completed or approval_required, so approval_required is not an error.
        // [CODE] ToolCatalog: m365_send_email has RequiresApproval = true.
        using var factory = new TestGatewayFactory();
        using var client = factory.CreateAgentClient();

        var body = Rpc("tools/call", JsonValue.Create(104), WithMeta(ToolCall("m365_send_email", EmailArguments("Conformance approval shape"))));
        var reply = await ExecuteAsync(client, Post(body.ToJsonString(), headers: ModernHeaders("tools/call", "m365_send_email")));

        var result = ResultOf(reply);
        if (result.TryGetProperty("isError", out var isError))
        {
            Assert.False(isError.GetBoolean());
        }

        var structured = result.GetProperty("structuredContent");
        Assert.Equal(ToolResultStatuses.ApprovalRequired, structured.GetProperty("status").GetString());
        var approval = structured.GetProperty("approval");
        Assert.StartsWith("apr_", approval.GetProperty("approvalId").GetString());
        Assert.Equal("pending", approval.GetProperty("status").GetString());
    }
}
