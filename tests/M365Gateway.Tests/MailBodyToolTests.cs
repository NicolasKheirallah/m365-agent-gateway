using System.Net;
using System.Text.Json;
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
/// AGW-TMO-007 at the Graph provider and the synthetic mock. Requests are scripted, so no network access occurs. The provider
/// makes one <c>GET /me/messages/{id}</c> with <c>Prefer: outlook.body-content-type="text"</c> and refuses any reply whose body
/// is not text. It never converts HTML, returns only the documented fields, and cuts the text at the configured character cap
/// without splitting a surrogate pair. The sanitizer keeps the text field and still redacts bearer material.
/// </summary>
[Trait("Category", "Unit")]
public sealed class MailBodyToolTests
{
    private const string Body = "m365_read_mail_body";
    private const string GraphBase = "https://graph.microsoft.com/v1.0";
    private const string GraphToken = "graph-token-value";
    private const string PlainBodyJson = """{"id":"msg-1","body":{"contentType":"text","content":"Hello from a synthetic plain-text body."}}""";

    [Fact]
    public async Task The_body_is_requested_with_one_get_that_selects_the_body_and_prefers_text()
    {
        var prefers = new List<string>();
        var transport = Graph(HttpStatusCode.OK, PlainBodyJson, prefers);

        await Provider(transport).ExecuteAsync(Identity(), Json("""{"message_id":"msg-1"}"""), Credential(), CancellationToken.None);

        var request = Assert.Single(transport.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("/v1.0/me/messages/msg-1", request.Uri.AbsolutePath);
        Assert.Contains("$select=id,body", Uri.UnescapeDataString(request.Uri.Query), StringComparison.Ordinal);
        Assert.Equal("Bearer " + GraphToken, request.Authorization);
        Assert.Equal(new[] { "outlook.body-content-type=\"text\"" }, prefers);
    }

    [Fact]
    public async Task The_result_holds_the_text_and_its_bounds_and_nothing_else()
    {
        var transport = Graph(HttpStatusCode.OK, PlainBodyJson);

        var result = await Provider(transport).ExecuteAsync(Identity(), Json("""{"message_id":"msg-1"}"""), Credential(), CancellationToken.None);

        Assert.Equal("Hello from a synthetic plain-text body.", result.Data.GetProperty("text").GetString());
        Assert.Equal("text", result.Data.GetProperty("contentType").GetString());
        Assert.Equal("msg-1", result.Data.GetProperty("messageId").GetString());
        Assert.Equal("Hello from a synthetic plain-text body.".Length, result.Data.GetProperty("characterCount").GetInt32());
        Assert.False(result.Data.GetProperty("truncated").GetBoolean());
        Assert.Equal(new[] { "characterCount", "contentType", "messageId", "text", "truncated" }, PropertyNames(result.Data));
    }

    [Fact]
    public async Task An_html_body_is_refused_and_never_converted()
    {
        var transport = Graph(HttpStatusCode.OK, """{"id":"msg-1","body":{"contentType":"html","content":"<p>Hi</p>"}}""");

        var error = await Assert.ThrowsAsync<ProviderException>(() => Provider(transport).ExecuteAsync(Identity(), Json("""{"message_id":"msg-1"}"""), Credential(), CancellationToken.None));

        Assert.Equal("body_not_plain_text", error.Code);
    }

    [Fact]
    public async Task A_reply_without_a_body_is_refused()
    {
        var transport = Graph(HttpStatusCode.OK, """{"id":"msg-1"}""");

        var error = await Assert.ThrowsAsync<ProviderException>(() => Provider(transport).ExecuteAsync(Identity(), Json("""{"message_id":"msg-1"}"""), Credential(), CancellationToken.None));

        Assert.Equal("body_not_plain_text", error.Code);
    }

    [Fact]
    public async Task Text_longer_than_the_cap_is_cut_and_marked_truncated()
    {
        var transport = Graph(HttpStatusCode.OK, Message(new string('a', 40)));

        var result = await Provider(transport, new MailBodySettings { Enabled = true, MaxCharacters = 10 }).ExecuteAsync(Identity(), Json("""{"message_id":"msg-1"}"""), Credential(), CancellationToken.None);

        Assert.Equal(10, result.Data.GetProperty("text").GetString()!.Length);
        Assert.Equal(10, result.Data.GetProperty("characterCount").GetInt32());
        Assert.True(result.Data.GetProperty("truncated").GetBoolean());
    }

    [Fact]
    public async Task A_cut_never_leaves_half_of_a_surrogate_pair()
    {
        var transport = Graph(HttpStatusCode.OK, Message("ab\U0001F600c"));

        var result = await Provider(transport, new MailBodySettings { Enabled = true, MaxCharacters = 3 }).ExecuteAsync(Identity(), Json("""{"message_id":"msg-1"}"""), Credential(), CancellationToken.None);

        Assert.Equal("ab", result.Data.GetProperty("text").GetString());
        Assert.True(result.Data.GetProperty("truncated").GetBoolean());
    }

    [Theory]
    [InlineData("""{"message_id":".."}""")]
    [InlineData("""{"message_id":"."}""")]
    [InlineData("""{"message_id":""}""")]
    public async Task Dot_segments_and_empty_identifiers_are_refused_before_any_request(string arguments)
    {
        var transport = Graph(HttpStatusCode.OK, PlainBodyJson);

        var error = await Assert.ThrowsAsync<ProviderException>(() => Provider(transport).ExecuteAsync(Identity(), Json(arguments), Credential(), CancellationToken.None));

        Assert.Equal("invalid_arguments", error.Code);
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task A_missing_message_is_reported_as_not_found()
    {
        var transport = Graph(HttpStatusCode.NotFound, """{"error":{"code":"ErrorItemNotFound","message":"gone"}}""");

        var error = await Assert.ThrowsAsync<ProviderException>(() => Provider(transport).ExecuteAsync(Identity(), Json("""{"message_id":"msg-1"}"""), Credential(), CancellationToken.None));

        Assert.Equal("not_found", error.Code);
    }

    [Fact]
    public async Task The_sanitizer_keeps_the_text_and_still_redacts_bearer_material()
    {
        var transport = Graph(HttpStatusCode.OK, Message("Authorization: Bearer abc.def-ghi and plain words"));
        var result = await Provider(transport).ExecuteAsync(Identity(), Json("""{"message_id":"msg-1"}"""), Credential(), CancellationToken.None);

        var sanitized = ResponseSanitizer.Sanitize(result.Data, ToolCatalog.Get(Body).MaxOutputStringCharacters);

        var text = sanitized.GetProperty("text").GetString()!;
        Assert.Contains("plain words", text, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", text, StringComparison.Ordinal);
        Assert.DoesNotContain("abc.def-ghi", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_synthetic_mock_returns_a_plain_text_body_for_a_known_message_only()
    {
        var mock = new MockMicrosoft365Provider(TimeProvider.System, TestPaginationCursors.Create(null));
        var synthetic = Identity() with { TenantId = ToolCatalog.MockTenantId, UserObjectId = ToolCatalog.MockUserId, AuthenticationMode = AuthenticationMode.MockDelegated, DownstreamBaseUrl = null };

        var result = await mock.ExecuteAsync(synthetic, Json("""{"message_id":"msg-welcome-001"}"""), null, CancellationToken.None);

        Assert.True(result.IsSynthetic);
        Assert.StartsWith("Synthetic plain-text body", result.Data.GetProperty("text").GetString(), StringComparison.Ordinal);
        Assert.Equal("text", result.Data.GetProperty("contentType").GetString());
        var missing = await Assert.ThrowsAsync<ProviderException>(() => mock.ExecuteAsync(synthetic, Json("""{"message_id":"msg-unknown"}"""), null, CancellationToken.None));
        Assert.Equal("not_found", missing.Code);
    }

    // ---- helpers ----------------------------------------------------------------------------------------------

    private static string Message(string content) =>
        JsonSerializer.Serialize(new { id = "msg-1", body = new { contentType = "text", content } });

    private static ScriptedHttpTransport Graph(HttpStatusCode status, string body, List<string>? prefers = null) =>
        new(request =>
        {
            prefers?.Add(request.Headers.TryGetValues("Prefer", out var values) ? string.Join(",", values) : string.Empty);
            return ScriptedHttpTransport.Json(status, body);
        });

    private static GraphMicrosoft365Provider Provider(HttpMessageHandler transport, MailBodySettings? settings = null) =>
        new(
            TimeProvider.System,
            NullLogger<GraphMicrosoft365Provider>.Instance,
            TestPaginationCursors.Create(null),
            transport,
            GraphRetryPolicy.Default,
            (_, _) => Task.CompletedTask,
            mailBody: settings ?? new MailBodySettings { Enabled = true });

    private static IdentityContext Identity() => new()
    {
        RequestId = "req-body-test",
        AgentId = "agent-body",
        ConnectionId = "conn-body",
        TenantId = "tenant-body",
        UserObjectId = "user-body",
        ClientAppId = "client-body",
        AuthenticationMode = AuthenticationMode.OnBehalfOf,
        DownstreamResource = "graph",
        DownstreamBaseUrl = GraphBase,
        GrantedPermissions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Mail.ReadBasic" },
        Operation = Body,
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
