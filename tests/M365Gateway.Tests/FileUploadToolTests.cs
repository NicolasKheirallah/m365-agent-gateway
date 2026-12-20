using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Identity;
using M365Gateway.Core.Providers;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.Providers;
using M365Gateway.Infrastructure.Tools;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// AGW-SPO-006 at the Graph provider. Requests are scripted, so no network access occurs. A call creates an upload session
/// with <c>conflictBehavior: fail</c>, sends the whole text in one PUT to the session URL without a bearer token, and
/// never retries. The session URL must be https on port 443 with no credentials and an allow-listed host. Learn documents
/// <c>createUploadSession</c> and the PUT rules; the host allow-list is an inference, as it is for file reads (AGW-SPO-005).
/// </summary>
[Trait("Category", "Unit")]
public sealed class FileUploadToolTests
{
    private const string Upload = "m365_upload_text_file";
    private const string GraphBase = "https://graph.microsoft.com/v1.0";
    private const string SessionSuffix = "/drives/drv-1/items/fld-1:/notes.txt:/createUploadSession";
    private const string SessionUrl = "https://contoso.sharepoint.com/sites/x/_api/upload/session-1";
    private const string GraphToken = "graph-token-value";
    private const string ValidArguments = """{"drive_id":"drv-1","parent_id":"fld-1","file_name":"notes.txt","content_text":"Hello"}""";

    private static readonly string CreatedItem = """{"id":"itm-new-1","name":"notes.txt","size":5,"file":{}}""";

    // ---- happy path and request shape -------------------------------------------------------------------------

    [Fact]
    public async Task The_text_is_sent_once_as_its_exact_utf8_bytes_with_no_token_on_the_upload_hop()
    {
        var putBytes = new List<byte[]>();
        var transport = Graph([], put: request =>
        {
            putBytes.Add(request.Content!.ReadAsByteArrayAsync().GetAwaiter().GetResult());
            return ScriptedHttpTransport.Json(HttpStatusCode.Created, CreatedItem);
        });

        var result = await Provider(transport).ExecuteAsync(Identity(), Json(ValidArguments), Credential(), CancellationToken.None);

        Assert.Equal(
            new[] { (HttpMethod.Post, GraphBase + SessionSuffix), (HttpMethod.Put, SessionUrl) },
            transport.Requests.Select(r => (r.Method, r.Uri.AbsoluteUri)).ToArray());
        Assert.Equal($"Bearer {GraphToken}", transport.Requests[0].Authorization);
        Assert.Null(transport.Requests[1].Authorization);
        Assert.Equal(Encoding.UTF8.GetBytes("Hello"), Assert.Single(putBytes));
        Assert.True(result.Data.GetProperty("accepted").GetBoolean());
        Assert.Equal("itm-new-1", result.Data.GetProperty("itemId").GetString());
        Assert.Equal(5, result.Data.GetProperty("byteCount").GetInt32());
        Assert.Equal(new[] { "accepted", "byteCount", "itemId", "submittedAt" }, PropertyNames(result.Data));
    }

    [Fact]
    public async Task The_session_asks_for_conflict_behaviour_fail_so_an_existing_file_is_never_replaced_or_renamed()
    {
        var bodies = new List<string?>();
        var transport = Graph(bodies, put: _ => ScriptedHttpTransport.Json(HttpStatusCode.Created, CreatedItem));

        await Provider(transport).ExecuteAsync(Identity(), Json(ValidArguments), Credential(), CancellationToken.None);

        var session = JsonNode.Parse(bodies[0]!)!.AsObject();
        Assert.Equal("fail", session["item"]!["@microsoft.graph.conflictBehavior"]!.GetValue<string>());
        Assert.Equal("notes.txt", session["item"]!["name"]!.GetValue<string>());
        Assert.DoesNotContain("replace", bodies[0]!, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("rename", bodies[0]!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task The_put_declares_the_whole_text_as_one_byte_range()
    {
        var contentRanges = new List<string?>();
        var transport = new ScriptedHttpTransport(request =>
        {
            if (request.Method == HttpMethod.Post) return ScriptedHttpTransport.Json(HttpStatusCode.OK, Session());
            contentRanges.Add(request.Content!.Headers.ContentRange?.ToString());
            return ScriptedHttpTransport.Json(HttpStatusCode.Created, CreatedItem);
        });

        await Provider(transport).ExecuteAsync(Identity(), Json(ValidArguments), Credential(), CancellationToken.None);

        Assert.Equal(new[] { "bytes 0-4/5" }, contentRanges);
    }

    [Fact]
    public async Task A_completed_upload_answered_with_200_is_also_accepted()
    {
        var transport = Graph([], put: _ => ScriptedHttpTransport.Json(HttpStatusCode.OK, CreatedItem));

        var result = await Provider(transport).ExecuteAsync(Identity(), Json(ValidArguments), Credential(), CancellationToken.None);

        Assert.Equal("itm-new-1", result.Data.GetProperty("itemId").GetString());
    }

    // ---- refusals before any request ---------------------------------------------------------------------------

    [Theory]
    [InlineData("""{"drive_id":"drv-1","parent_id":"fld-1","file_name":"../notes.txt","content_text":"Hello"}""")]
    [InlineData("""{"drive_id":"drv-1","parent_id":"fld-1","file_name":"a/b.txt","content_text":"Hello"}""")]
    [InlineData("""{"drive_id":"drv-1","parent_id":"fld-1","file_name":"a\\b.txt","content_text":"Hello"}""")]
    [InlineData("""{"drive_id":"drv-1","parent_id":"fld-1","file_name":"a:b.txt","content_text":"Hello"}""")]
    [InlineData("""{"drive_id":"drv-1","parent_id":"fld-1","file_name":".hidden.txt","content_text":"Hello"}""")]
    [InlineData("""{"drive_id":"drv-1","parent_id":"fld-1","file_name":"..txt","content_text":"Hello"}""")]
    [InlineData("""{"drive_id":"drv-1","parent_id":"fld-1","file_name":"notes.exe","content_text":"Hello"}""")]
    [InlineData("""{"drive_id":"drv-1","parent_id":"fld-1","file_name":"notes.txt.exe","content_text":"Hello"}""")]
    [InlineData("""{"drive_id":"drv-1","parent_id":"fld-1","file_name":"notes.TXT","content_text":"Hello"}""")]
    [InlineData("""{"drive_id":"drv-1","parent_id":"fld-1","file_name":"","content_text":"Hello"}""")]
    [InlineData("""{"drive_id":"drv-1","parent_id":"fld-1","file_name":".txt","content_text":"Hello"}""")]
    [InlineData("""{"drive_id":"drv/1","parent_id":"fld-1","file_name":"notes.txt","content_text":"Hello"}""")]
    [InlineData("""{"drive_id":"drv-1","parent_id":"..","file_name":"notes.txt","content_text":"Hello"}""")]
    [InlineData("""{"drive_id":"drv-1","parent_id":"fld 1","file_name":"notes.txt","content_text":"Hello"}""")]
    [InlineData("""{"drive_id":"drv-1","parent_id":"fld-1","file_name":"notes.txt","content_text":""}""")]
    public async Task Unsafe_names_and_identifiers_are_refused_before_any_request(string arguments)
    {
        var transport = Graph([]);

        var error = await Assert.ThrowsAsync<ProviderException>(() => Provider(transport).ExecuteAsync(Identity(), Json(arguments), Credential(), CancellationToken.None));

        Assert.Equal("invalid_arguments", error.Code);
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task Text_over_the_byte_cap_is_refused_before_any_request()
    {
        var transport = Graph([]);
        var settings = Enabled();
        settings.MaxBytes = 4;

        var error = await Assert.ThrowsAsync<ProviderException>(() => Provider(transport, settings).ExecuteAsync(Identity(), Json(ValidArguments), Credential(), CancellationToken.None));

        Assert.Equal("file_too_large", error.Code);
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task The_cap_counts_utf8_bytes_not_characters()
    {
        var transport = Graph([]);
        var settings = Enabled();
        settings.MaxBytes = 5;
        // Three characters, six UTF-8 bytes.
        var arguments = Json("""{"drive_id":"drv-1","parent_id":"fld-1","file_name":"notes.txt","content_text":"\u00e9\u00e9\u00e9"}""");

        var error = await Assert.ThrowsAsync<ProviderException>(() => Provider(transport, settings).ExecuteAsync(Identity(), arguments, Credential(), CancellationToken.None));

        Assert.Equal("file_too_large", error.Code);
        Assert.Empty(transport.Requests);
    }

    // ---- the session URL is never trusted blindly -------------------------------------------------------------------

    [Theory]
    [InlineData("https://evil.example/upload/session-1")]
    [InlineData("http://contoso.sharepoint.com/upload/session-1")]
    [InlineData("https://user:secret@contoso.sharepoint.com/upload/session-1")]
    [InlineData("https://contoso.sharepoint.com:8443/upload/session-1")]
    [InlineData("https://sharepoint.com/upload/session-1")]
    public async Task A_session_url_outside_the_allowed_https_host_is_refused_and_the_text_is_never_sent(string uploadUrl)
    {
        var transport = new ScriptedHttpTransport(request => request.Method == HttpMethod.Post
            ? ScriptedHttpTransport.Json(HttpStatusCode.OK, Session(uploadUrl))
            : throw new InvalidOperationException("The text was sent to an unexpected URL."));

        var error = await Assert.ThrowsAsync<ProviderException>(() => Provider(transport).ExecuteAsync(Identity(), Json(ValidArguments), Credential(), CancellationToken.None));

        Assert.Equal("upload_host_not_allowed", error.Code);
        Assert.Single(transport.Requests);
    }

    [Fact]
    public async Task A_redirect_on_the_put_is_not_followed_and_is_reported_as_indeterminate()
    {
        var transport = Graph([], put: _ => ScriptedHttpTransport.Redirect("https://contoso.sharepoint.com/elsewhere"));

        var error = await Assert.ThrowsAsync<ProviderException>(() => Provider(transport).ExecuteAsync(Identity(), Json(ValidArguments), Credential(), CancellationToken.None));

        Assert.Equal("upload_redirect_refused", error.Code);
        Assert.True(error.Transient);
        Assert.Equal(2, transport.Requests.Count);
    }

    // ---- outcomes -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_name_conflict_is_reported_and_nothing_is_replaced()
    {
        var transport = Graph([], put: _ => ScriptedHttpTransport.Json(HttpStatusCode.Conflict,
            """{"error":{"code":"nameAlreadyExists","message":"Another file exists with the same name."}}"""));

        var error = await Assert.ThrowsAsync<ProviderException>(() => Provider(transport).ExecuteAsync(Identity(), Json(ValidArguments), Credential(), CancellationToken.None));

        Assert.Equal("provider_conflict", error.Code);
        Assert.False(error.Transient);
        Assert.Equal(2, transport.Requests.Count);
    }

    [Fact]
    public async Task A_transient_failure_on_the_session_is_never_retried()
    {
        var transport = new ScriptedHttpTransport(_ => ScriptedHttpTransport.Json(HttpStatusCode.ServiceUnavailable,
            """{"error":{"code":"serviceNotAvailable","message":"busy"}}"""));

        var error = await Assert.ThrowsAsync<ProviderException>(() => Provider(transport).ExecuteAsync(Identity(), Json(ValidArguments), Credential(), CancellationToken.None));

        Assert.Equal("provider_unavailable", error.Code);
        Assert.True(error.Transient);
        Assert.Single(transport.Requests);
    }

    [Fact]
    public async Task A_transient_failure_on_the_put_is_never_retried()
    {
        var transport = Graph([], put: _ => ScriptedHttpTransport.Json(HttpStatusCode.ServiceUnavailable,
            """{"error":{"code":"serviceNotAvailable","message":"busy"}}"""));

        var error = await Assert.ThrowsAsync<ProviderException>(() => Provider(transport).ExecuteAsync(Identity(), Json(ValidArguments), Credential(), CancellationToken.None));

        Assert.Equal("provider_unavailable", error.Code);
        Assert.True(error.Transient);
        Assert.Equal(2, transport.Requests.Count);
        Assert.Single(transport.Requests, r => r.Method == HttpMethod.Put);
    }

    [Fact]
    public async Task An_incomplete_upload_answered_with_202_is_not_success()
    {
        var transport = Graph([], put: _ => ScriptedHttpTransport.Json(HttpStatusCode.Accepted,
            """{"expirationDateTime":"2027-01-01T00:00:00Z","nextExpectedRanges":["5-"]}"""));

        var error = await Assert.ThrowsAsync<ProviderException>(() => Provider(transport).ExecuteAsync(Identity(), Json(ValidArguments), Credential(), CancellationToken.None));

        Assert.Equal("upload_incomplete", error.Code);
        Assert.True(error.Transient);
    }

    [Fact]
    public async Task A_session_without_an_upload_url_is_refused()
    {
        var transport = new ScriptedHttpTransport(_ => ScriptedHttpTransport.Json(HttpStatusCode.OK, """{"expirationDateTime":"2027-01-01T00:00:00Z"}"""));

        var error = await Assert.ThrowsAsync<ProviderException>(() => Provider(transport).ExecuteAsync(Identity(), Json(ValidArguments), Credential(), CancellationToken.None));

        Assert.Equal("invalid_provider_response", error.Code);
        Assert.Single(transport.Requests);
    }

    [Fact]
    public async Task A_created_item_without_an_identifier_is_refused()
    {
        var transport = Graph([], put: _ => ScriptedHttpTransport.Json(HttpStatusCode.Created, """{"name":"notes.txt"}"""));

        var error = await Assert.ThrowsAsync<ProviderException>(() => Provider(transport).ExecuteAsync(Identity(), Json(ValidArguments), Credential(), CancellationToken.None));

        Assert.Equal("invalid_provider_response", error.Code);
    }

    [Fact]
    public async Task The_name_is_escaped_into_the_session_path_and_cannot_add_segments()
    {
        var transport = Graph([]);
        var settings = Enabled();
        var arguments = Json("""{"drive_id":"drv-1","parent_id":"fld-1","file_name":"notes one.txt","content_text":"Hello"}""");

        await Provider(transport, settings).ExecuteAsync(Identity(), arguments, Credential(), CancellationToken.None);

        Assert.Contains("/items/fld-1:/notes%20one.txt:/createUploadSession", transport.Requests[0].Uri.AbsolutePath, StringComparison.Ordinal);
    }

    // ---- synthetic mock ----------------------------------------------------------------------------------------

    [Fact]
    public async Task The_synthetic_mock_applies_the_same_argument_rules_and_returns_a_mock_identifier()
    {
        var mock = new MockMicrosoft365Provider(TimeProvider.System, TestPaginationCursors.Create(null));
        var synthetic = Identity() with { TenantId = ToolCatalog.MockTenantId, UserObjectId = ToolCatalog.MockUserId, AuthenticationMode = AuthenticationMode.MockDelegated, DownstreamBaseUrl = null };

        var result = await mock.ExecuteAsync(synthetic, Json(ValidArguments), null, CancellationToken.None);

        Assert.True(result.IsSynthetic);
        Assert.StartsWith("mock-file-", result.Data.GetProperty("itemId").GetString(), StringComparison.Ordinal);
        Assert.Equal(5, result.Data.GetProperty("byteCount").GetInt32());
        await Assert.ThrowsAsync<ProviderException>(() => mock.ExecuteAsync(synthetic, Json("""{"drive_id":"drv-1","parent_id":"fld-1","file_name":"../x.txt","content_text":"a"}"""), null, CancellationToken.None));
    }

    // ---- helpers ----------------------------------------------------------------------------------------------

    private static FileWriteSettings Enabled() => new() { Enabled = true };

    private static GraphMicrosoft365Provider Provider(HttpMessageHandler transport, FileWriteSettings? settings = null) =>
        new(
            TimeProvider.System,
            NullLogger<GraphMicrosoft365Provider>.Instance,
            TestPaginationCursors.Create(null),
            transport,
            GraphRetryPolicy.Default,
            (_, _) => Task.CompletedTask,
            fileWrite: settings ?? Enabled());

    private static string Session(string uploadUrl = SessionUrl) =>
        JsonSerializer.Serialize(new { uploadUrl, expirationDateTime = "2027-01-01T00:00:00Z" });

    /// <summary>
    /// Answers the session POST with a session, the PUT with <paramref name="put"/>, and records every request body in
    /// <paramref name="bodies"/> in order. A POST body is recorded as text; a PUT body is not recorded here.
    /// </summary>
    private static ScriptedHttpTransport Graph(List<string?> bodies, Func<HttpRequestMessage, HttpResponseMessage>? put = null) =>
        new(request =>
        {
            if (request.Method == HttpMethod.Post)
            {
                bodies.Add(request.Content is null ? null : request.Content.ReadAsStringAsync().GetAwaiter().GetResult());
                return ScriptedHttpTransport.Json(HttpStatusCode.OK, Session());
            }
            if (request.Method == HttpMethod.Put)
            {
                return (put ?? (_ => ScriptedHttpTransport.Json(HttpStatusCode.Created, CreatedItem)))(request);
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

    private static IdentityContext Identity() => new()
    {
        RequestId = "req-upload-test",
        AgentId = "agent-upload",
        ConnectionId = "conn-upload",
        TenantId = "tenant-upload",
        UserObjectId = "user-upload",
        ClientAppId = "client-upload",
        AuthenticationMode = AuthenticationMode.OnBehalfOf,
        DownstreamResource = "graph",
        DownstreamBaseUrl = GraphBase,
        GrantedPermissions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Files.ReadWrite" },
        Operation = Upload,
    };

    private static DownstreamCredential Credential() => new()
    {
        AccessToken = GraphToken,
        ExpiresOn = DateTimeOffset.UtcNow.AddMinutes(5),
    };

    private static string[] PropertyNames(JsonElement element) =>
        element.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();
}
