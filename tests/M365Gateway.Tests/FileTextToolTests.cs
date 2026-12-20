using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Identity;
using M365Gateway.Core.Providers;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.Providers;
using M365Gateway.Infrastructure.Tools;
using M365Gateway.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// AGW-SPO-005 at the catalog and at the Graph provider. Requests are scripted, so no network access occurs. The
/// provider reads the item, checks its type and size, checks its sensitivity label (AGW-SPO-007), and then streams
/// <c>GET .../content</c>. Learn documents that call as a 302 to a pre-authenticated URL that needs no Authorization
/// header, so the redirect is followed here by hand: only https, port 443, no credentials, and an allow-listed host,
/// with no token and no cookies. Learn does not list the hosts that serve those URLs; the allow-list is an inference.
/// </summary>
[Trait("Category", "Unit")]
public sealed class FileTextToolTests
{
    private const string Tool = "m365_read_file_text";
    private const string GraphBase = "https://graph.microsoft.com/v1.0";
    private const string ItemPath = "/v1.0/drives/drv-1/items/itm-1";
    private const string DownloadUrl = "https://contoso.sharepoint.com/sites/x/_layouts/download.aspx?tempauth=abc";
    private const string BlockedLabel = "6f1c3c2a-0b7e-4d8a-9a3e-1f2b3c4d5e6f";
    private const string GraphToken = "graph-token-value";

    // ---- catalog ----------------------------------------------------------------------------------------------

    [Fact]
    public void The_tool_is_catalogued_as_delegated_untrusted_restricted_and_feature_gated()
    {
        Assert.True(ToolCatalog.TryGet(Tool, out var tool));

        Assert.Equal(new[] { "Files.Read", "Files.Read.All" }, tool.RequiredDelegatedPermissions);
        Assert.Empty(tool.RequiredApplicationPermissions);
        Assert.Empty(tool.RequiredPermissionsFor(AuthenticationMode.Application, sitesSelected: false));
        Assert.DoesNotContain(AuthenticationMode.Application, tool.SupportedAuthenticationModes);
        Assert.False(tool.SupportsSitesSelected);
        Assert.True(tool.RequiresFileTextEnabled);
        Assert.Equal(ToolOperation.Read, tool.Operation);
        Assert.False(tool.RequiresApproval);
        Assert.Equal(ToolRisk.High, tool.Risk);
        Assert.Equal(DataSensitivity.Restricted, tool.DataSensitivity);
        Assert.Equal(ToolContentTrust.UntrustedTenantContent, tool.ContentTrust);
        Assert.Equal(FileTextSettings.MaxCharactersCeiling, tool.MaxOutputStringCharacters);
    }

    [Fact]
    public void The_tool_is_listed_and_no_other_tool_changes_its_bound()
    {
        Assert.Contains(Tool, ToolCatalog.Names);
        Assert.Null(ToolCatalog.Get("m365_get_file_metadata").MaxOutputStringCharacters);
    }

    [Theory]
    [InlineData("""{"drive_id":"drv-1","item_id":"itm-1"}""", true)]
    [InlineData("""{"drive_id":"drv-1"}""", false)]
    [InlineData("""{"drive_id":"drv-1","item_id":"itm-1","maxCharacters":5}""", false)]
    [InlineData("""{"drive_id":"drv-1","item_id":"itm-1","url":"https://x"}""", false)]
    public void The_input_schema_accepts_two_identifiers_and_nothing_else(string arguments, bool valid)
    {
        var tool = ToolCatalog.Get(Tool);

        var result = JsonSchemaValidation.Validate(tool.InputSchema, Json(arguments));

        Assert.Equal(valid, result.IsValid);
    }

    // ---- provider: happy path and request shape ----------------------------------------------------------------

    [Fact]
    public async Task A_plain_text_file_is_read_after_the_label_check_and_the_download_carries_no_token()
    {
        var transport = Graph(download: _ => ScriptedHttpTransport.Bytes("Hello, plain text.\n"u8.ToArray()));

        var result = await Provider(transport).ExecuteAsync(Identity(), Args(), Credential(), CancellationToken.None);

        Assert.Equal("Hello, plain text.\n", result.Data.GetProperty("text").GetString());
        Assert.Equal("passed", result.Data.GetProperty("labelCheck").GetString());
        Assert.False(result.Data.GetProperty("truncated").GetBoolean());
        Assert.Equal(19, result.Data.GetProperty("characterCount").GetInt32());

        var paths = transport.Requests.Select(r => (r.Method.Method, r.Uri.AbsolutePath)).ToArray();
        Assert.Equal(
            new[]
            {
                ("GET", ItemPath),
                ("POST", ItemPath + "/extractSensitivityLabels"),
                ("GET", ItemPath + "/content"),
                ("GET", "/sites/x/_layouts/download.aspx"),
            },
            paths);
        Assert.Equal($"Bearer {GraphToken}", transport.Requests[0].Authorization);
        Assert.Equal($"Bearer {GraphToken}", transport.Requests[1].Authorization);
        Assert.Equal($"Bearer {GraphToken}", transport.Requests[2].Authorization);
        Assert.Null(transport.Requests[3].Authorization);
    }

    [Fact]
    public async Task A_blocked_label_refuses_before_any_content_is_requested()
    {
        var transport = Graph(labels: () => ScriptedHttpTransport.Json(HttpStatusCode.OK, Labels(BlockedLabel)));
        var settings = Enabled();
        settings.SensitivityLabels.BlockedLabelIds = [BlockedLabel.ToUpperInvariant()];

        var error = await Assert.ThrowsAsync<ProviderException>(() => Provider(transport, settings).ExecuteAsync(Identity(), Args(), Credential(), CancellationToken.None));

        Assert.Equal(SensitivityLabelGate.BlockedCode, error.Code);
        Assert.DoesNotContain(transport.Requests, r => r.Uri.AbsolutePath.EndsWith("/content", StringComparison.Ordinal));
        Assert.DoesNotContain(transport.Requests, r => r.Uri.Host != "graph.microsoft.com");
    }

    [Fact]
    public async Task A_label_that_cannot_be_determined_refuses_before_any_content_is_requested()
    {
        var transport = Graph(labels: () => ScriptedHttpTransport.Json(HttpStatusCode.Locked, """{"error":{"code":"fileDoubleKeyEncrypted"}}"""));

        var error = await Assert.ThrowsAsync<ProviderException>(() => Provider(transport).ExecuteAsync(Identity(), Args(), Credential(), CancellationToken.None));

        Assert.Equal(SensitivityLabelGate.UndeterminableCode, error.Code);
        Assert.DoesNotContain(transport.Requests, r => r.Uri.AbsolutePath.EndsWith("/content", StringComparison.Ordinal));
    }

    [Fact]
    public async Task With_label_enforcement_off_the_label_call_is_not_made_and_the_result_says_so()
    {
        var settings = Enabled();
        settings.SensitivityLabels.Enforce = false;
        var transport = Graph();

        var result = await Provider(transport, settings).ExecuteAsync(Identity(), Args(), Credential(), CancellationToken.None);

        Assert.Equal("not_enforced", result.Data.GetProperty("labelCheck").GetString());
        Assert.DoesNotContain(transport.Requests, r => r.Uri.AbsolutePath.EndsWith("/extractSensitivityLabels", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("application/pdf")]
    [InlineData("image/png")]
    [InlineData("application/vnd.openxmlformats-officedocument.wordprocessingml.document")]
    [InlineData(null)]
    public async Task Only_plain_text_types_are_read(string? mimeType)
    {
        var transport = Graph(metadata: () => ScriptedHttpTransport.Json(HttpStatusCode.OK, Item(mimeType: mimeType)));

        var error = await Assert.ThrowsAsync<ProviderException>(() => Provider(transport).ExecuteAsync(Identity(), Args(), Credential(), CancellationToken.None));

        Assert.Equal("unsupported_file_type", error.Code);
        Assert.Single(transport.Requests);
    }

    [Fact]
    public async Task A_folder_is_not_read()
    {
        var transport = Graph(metadata: () => ScriptedHttpTransport.Json(HttpStatusCode.OK, """{"id":"itm-1","name":"Docs","folder":{"childCount":2},"parentReference":{"driveId":"drv-1"}}"""));

        var error = await Assert.ThrowsAsync<ProviderException>(() => Provider(transport).ExecuteAsync(Identity(), Args(), Credential(), CancellationToken.None));

        Assert.Equal("not_a_file", error.Code);
        Assert.Single(transport.Requests);
    }

    [Fact]
    public async Task A_declared_size_over_the_byte_cap_is_refused_before_the_label_call_or_download()
    {
        var settings = Enabled();
        settings.MaxBytes = 100;
        var transport = Graph(metadata: () => ScriptedHttpTransport.Json(HttpStatusCode.OK, Item(size: 101)));

        var error = await Assert.ThrowsAsync<ProviderException>(() => Provider(transport, settings).ExecuteAsync(Identity(), Args(), Credential(), CancellationToken.None));

        Assert.Equal("file_too_large", error.Code);
        Assert.Single(transport.Requests);
    }

    [Fact]
    public async Task A_declared_length_over_the_cap_is_refused_without_reading_the_body()
    {
        var settings = Enabled();
        settings.MaxBytes = 100;
        var transport = Graph(download: _ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new UnreadableStream()) { Headers = { ContentLength = 5000 } },
        });

        var error = await Assert.ThrowsAsync<ProviderException>(() => Provider(transport, settings).ExecuteAsync(Identity(), Args(), Credential(), CancellationToken.None));

        Assert.Equal("file_too_large", error.Code);
    }

    [Fact]
    public async Task A_body_without_a_declared_length_stops_being_read_at_the_cap()
    {
        var settings = Enabled();
        settings.MaxBytes = 4096;
        var body = new CountingStream(Enumerable.Repeat((byte)'a', 1_000_000).ToArray());
        var transport = Graph(download: _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) });

        var error = await Assert.ThrowsAsync<ProviderException>(() => Provider(transport, settings).ExecuteAsync(Identity(), Args(), Credential(), CancellationToken.None));

        Assert.Equal("file_too_large", error.Code);
        Assert.True(body.BytesRead <= 4096 + 8192, $"Read {body.BytesRead} bytes past a 4096-byte cap.");
    }

    [Theory]
    [InlineData("https://contoso.sharepoint.com/download?tempauth=a")]
    [InlineData("https://contoso-my.sharepoint.com/personal/x/_layouts/15/download.aspx?x=1")]
    [InlineData("https://files.1drv.com/y23vmag?download=1")]
    public async Task A_redirect_to_an_allow_listed_https_host_is_followed_without_the_token(string location)
    {
        var transport = Graph(content: () => ScriptedHttpTransport.Redirect(location));

        var result = await Provider(transport).ExecuteAsync(Identity(), Args(), Credential(), CancellationToken.None);

        Assert.Equal("Hello, plain text.\n", result.Data.GetProperty("text").GetString());
        var download = transport.Requests.Last();
        Assert.Equal(location.Split('?')[0], download.Uri.GetLeftPart(UriPartial.Path));
        Assert.Null(download.Authorization);
    }

    [Theory]
    [InlineData("https://evil.example/steal")]
    [InlineData("https://contoso.sharepoint.com.evil.example/x")]
    [InlineData("https://sharepoint.com.evil.example/x")]
    [InlineData("https://169.254.169.254/latest/meta-data")]
    [InlineData("http://contoso.sharepoint.com/x")]
    [InlineData("https://user:secret@contoso.sharepoint.com/x")]
    [InlineData("https://contoso.sharepoint.com:8443/x")]
    [InlineData("ftp://contoso.sharepoint.com/x")]
    public async Task A_redirect_outside_the_allow_list_is_refused_and_never_contacted(string location)
    {
        var transport = Graph(content: () => ScriptedHttpTransport.Redirect(location));

        var error = await Assert.ThrowsAsync<ProviderException>(() => Provider(transport).ExecuteAsync(Identity(), Args(), Credential(), CancellationToken.None));

        Assert.Equal("download_host_not_allowed", error.Code);
        Assert.DoesNotContain(transport.Requests, r => r.Uri.Host != "graph.microsoft.com" && r.Uri.Host != "contoso.sharepoint.com");
        Assert.DoesNotContain(transport.Requests, r => r.Uri.Host.Contains("evil", StringComparison.Ordinal) || r.Uri.Host.StartsWith("169.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_second_redirect_is_refused()
    {
        var transport = Graph(content: () => ScriptedHttpTransport.Redirect(DownloadUrl), download: _ => ScriptedHttpTransport.Redirect(DownloadUrl));

        var error = await Assert.ThrowsAsync<ProviderException>(() => Provider(transport).ExecuteAsync(Identity(), Args(), Credential(), CancellationToken.None));

        Assert.Equal("download_redirect_refused", error.Code);
        Assert.Equal(4, transport.Requests.Count);
    }

    [Fact]
    public async Task A_download_error_is_reported_as_a_provider_failure()
    {
        var transport = Graph(download: _ => new HttpResponseMessage(HttpStatusCode.InternalServerError));

        var error = await Assert.ThrowsAsync<ProviderException>(() => Provider(transport).ExecuteAsync(Identity(), Args(), Credential(), CancellationToken.None));

        Assert.Equal("provider_unavailable", error.Code);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "not_found")]
    [InlineData(HttpStatusCode.Forbidden, "permission_denied")]
    public async Task Graph_metadata_errors_map_to_the_usual_codes(HttpStatusCode status, string code)
    {
        var transport = Graph(metadata: () => ScriptedHttpTransport.Json(status, "{}"));

        var error = await Assert.ThrowsAsync<ProviderException>(() => Provider(transport).ExecuteAsync(Identity(), Args(), Credential(), CancellationToken.None));

        Assert.Equal(code, error.Code);
    }

    [Theory]
    [InlineData(new byte[] { 0x61, 0xFF, 0x62 })]
    [InlineData(new byte[] { 0x61, 0x00, 0x62 })]
    public async Task Bytes_that_are_not_strict_utf8_or_contain_nul_are_refused(byte[] bytes)
    {
        var transport = Graph(download: _ => ScriptedHttpTransport.Bytes(bytes));

        var error = await Assert.ThrowsAsync<ProviderException>(() => Provider(transport).ExecuteAsync(Identity(), Args(), Credential(), CancellationToken.None));

        Assert.Equal("unsupported_encoding", error.Code);
    }

    [Fact]
    public async Task A_utf8_byte_order_mark_is_not_returned_as_text()
    {
        var transport = Graph(download: _ => ScriptedHttpTransport.Bytes(new byte[] { 0xEF, 0xBB, 0xBF, (byte)'h', (byte)'i' }));

        var result = await Provider(transport).ExecuteAsync(Identity(), Args(), Credential(), CancellationToken.None);

        Assert.Equal("hi", result.Data.GetProperty("text").GetString());
    }

    [Fact]
    public async Task Text_longer_than_the_character_cap_is_cut_and_marked_truncated()
    {
        var transport = Graph(download: _ => ScriptedHttpTransport.Bytes(Enumerable.Repeat((byte)'a', 40000).ToArray()));

        var result = await Provider(transport).ExecuteAsync(Identity(), Args(), Credential(), CancellationToken.None);

        Assert.Equal(32768, result.Data.GetProperty("text").GetString()!.Length);
        Assert.True(result.Data.GetProperty("truncated").GetBoolean());
        Assert.Equal(32768, result.Data.GetProperty("characterCount").GetInt32());
    }

    [Fact]
    public async Task A_cut_never_leaves_half_of_a_surrogate_pair()
    {
        var settings = Enabled();
        settings.MaxCharacters = 2;
        var transport = Graph(download: _ => ScriptedHttpTransport.Bytes(Encoding.UTF8.GetBytes("a\U0001F600b")));

        var result = await Provider(transport, settings).ExecuteAsync(Identity(), Args(), Credential(), CancellationToken.None);

        Assert.Equal("a", result.Data.GetProperty("text").GetString());
        Assert.True(result.Data.GetProperty("truncated").GetBoolean());
    }

    [Fact]
    public async Task The_sanitizer_still_redacts_bearer_material_inside_file_text()
    {
        var transport = Graph(download: _ => ScriptedHttpTransport.Bytes(Encoding.UTF8.GetBytes("Authorization: Bearer abc.def-ghi")));
        var provider = Provider(transport);
        var result = await provider.ExecuteAsync(Identity(), Args(), Credential(), CancellationToken.None);

        var sanitized = ResponseSanitizer.Sanitize(result.Data, ToolCatalog.Get(Tool).MaxOutputStringCharacters);

        var text = sanitized.GetProperty("text").GetString()!;
        Assert.Contains("[REDACTED]", text, StringComparison.Ordinal);
        Assert.DoesNotContain("abc.def-ghi", text, StringComparison.Ordinal);
    }

    [Fact]
    public void The_sanitizer_bound_is_raised_only_when_a_tool_declares_it()
    {
        var longText = new string('x', 20000);
        var element = Json(JsonSerializer.Serialize(new { text = longText }));

        var defaultBound = ResponseSanitizer.Sanitize(element).GetProperty("text").GetString()!;
        var raised = ResponseSanitizer.Sanitize(element, FileTextSettings.MaxCharactersCeiling).GetProperty("text").GetString()!;

        Assert.Equal(8193, defaultBound.Length);
        Assert.Equal(20000, raised.Length);
    }

    [Theory]
    [InlineData(".")]
    [InlineData("..")]
    public async Task Dot_segments_are_refused_before_any_request(string itemId)
    {
        var transport = Graph();
        var arguments = Json($$"""{"drive_id":"drv-1","item_id":"{{itemId}}"}""");

        var error = await Assert.ThrowsAsync<ProviderException>(() => Provider(transport).ExecuteAsync(Identity(), arguments, Credential(), CancellationToken.None));

        Assert.Equal("invalid_arguments", error.Code);
        Assert.Empty(transport.Requests);
    }

    // ---- helpers ----------------------------------------------------------------------------------------------

    private static FileTextSettings Enabled() => new() { Enabled = true };

    private static GraphMicrosoft365Provider Provider(HttpMessageHandler transport, FileTextSettings? settings = null) =>
        new(
            TimeProvider.System,
            NullLogger<GraphMicrosoft365Provider>.Instance,
            TestPaginationCursors.Create(null),
            transport,
            GraphRetryPolicy.Default,
            (_, _) => Task.CompletedTask,
            settings ?? Enabled());

    /// <summary>Routes the Graph calls of one read. Anything addressed to another host is a download.</summary>
    private static ScriptedHttpTransport Graph(
        Func<HttpResponseMessage>? metadata = null,
        Func<HttpResponseMessage>? labels = null,
        Func<HttpResponseMessage>? content = null,
        Func<HttpRequestMessage, HttpResponseMessage>? download = null) =>
        new(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (request.RequestUri.Host != "graph.microsoft.com")
            {
                return (download ?? (_ => ScriptedHttpTransport.Bytes("Hello, plain text.\n"u8.ToArray())))(request);
            }
            if (path == ItemPath && request.Method == HttpMethod.Get) return (metadata ?? (() => ScriptedHttpTransport.Json(HttpStatusCode.OK, Item()))) ();
            if (path == ItemPath + "/extractSensitivityLabels") return (labels ?? (() => ScriptedHttpTransport.Json(HttpStatusCode.OK, Labels())))();
            if (path == ItemPath + "/content") return (content ?? (() => ScriptedHttpTransport.Redirect(DownloadUrl)))();
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

    private static string Item(long size = 19, string? mimeType = "text/plain") =>
        JsonSerializer.Serialize(new
        {
            id = "itm-1",
            name = "notes.txt",
            size,
            parentReference = new { driveId = "drv-1" },
            file = mimeType is null ? new { } : (object)new { mimeType },
        });

    private static string Labels(params string[] ids)
    {
        var labels = ids.Select(id => new { sensitivityLabelId = id, assignmentMethod = "standard", tenantId = "fed495cb-8c27-41ea-8749-00b0a084bc3d" });
        return JsonSerializer.Serialize(new { value = new { labels } });
    }

    private static IdentityContext Identity() => new()
    {
        RequestId = "req-file-test",
        AgentId = "agent-file",
        ConnectionId = "conn-file",
        TenantId = "tenant-file",
        UserObjectId = "user-file",
        ClientAppId = "client-file",
        AuthenticationMode = AuthenticationMode.OnBehalfOf,
        DownstreamResource = "graph",
        DownstreamBaseUrl = GraphBase,
        GrantedPermissions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Files.Read", "Files.Read.All" },
        Operation = Tool,
    };

    private static DownstreamCredential Credential() => new()
    {
        AccessToken = GraphToken,
        ExpiresOn = DateTimeOffset.UtcNow.AddMinutes(5),
    };

    private static JsonElement Args() => Json("""{"drive_id":"drv-1","item_id":"itm-1"}""");

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();
}
