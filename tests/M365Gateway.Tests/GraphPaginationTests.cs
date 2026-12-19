using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Identity;
using M365Gateway.Core.Providers;
using M365Gateway.Infrastructure.Providers;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// AGW-TOOL-006 at the Graph provider: gateway-issued cursors, Graph next links accepted only after validation,
/// and cursors that never reach Graph unless they are authentic and bound to the same caller.
/// </summary>
[Trait("Category", "Unit")]
public sealed class GraphPaginationTests
{
    private const string Mail = "m365_list_mail_metadata";
    private const string FirstNextLink = "https://graph.microsoft.com/v1.0/me/messages?$skiptoken=SKIP-SECRET-123&$top=1";

    private const string FirstPage = """{"value":[{"id":"m1","subject":"First"}],"@odata.nextLink":"https://graph.microsoft.com/v1.0/me/messages?$skiptoken=SKIP-SECRET-123&$top=1"}""";
    private const string LastPage = """{"value":[{"id":"m2","subject":"Second"}]}""";

    [Fact]
    public async Task First_page_returns_a_gateway_cursor_and_no_graph_link_or_skip_token()
    {
        var transport = new ScriptedGraphTransport(Step(FirstPage));

        var result = await Provider(transport).ExecuteAsync(Identity(Mail, "agent-a"), Json("""{"top":1}"""), Credential(), CancellationToken.None);

        Assert.False(string.IsNullOrEmpty(result.Data.GetProperty("nextCursor").GetString()));
        var text = result.Data.GetRawText();
        Assert.DoesNotContain("SKIP-SECRET", text, StringComparison.Ordinal);
        Assert.DoesNotContain("graph.microsoft.com", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Last_page_returns_a_null_cursor()
    {
        var transport = new ScriptedGraphTransport(Step(LastPage));

        var result = await Provider(transport).ExecuteAsync(Identity(Mail, "agent-a"), Json("""{"top":1}"""), Credential(), CancellationToken.None);

        Assert.Equal(JsonValueKind.Null, result.Data.GetProperty("nextCursor").ValueKind);
    }

    [Fact]
    public async Task Next_page_requests_exactly_the_validated_graph_link_and_returns_its_page()
    {
        var transport = new ScriptedGraphTransport(Step(FirstPage), Step(LastPage));
        var provider = Provider(transport);
        var first = await provider.ExecuteAsync(Identity(Mail, "agent-a"), Json("""{"top":1}"""), Credential(), CancellationToken.None);

        var second = await provider.ExecuteAsync(
            Identity(Mail, "agent-a"),
            WithCursor("""{"top":1}""", first.Data.GetProperty("nextCursor").GetString()!),
            Credential(),
            CancellationToken.None);

        Assert.Equal(2, transport.Requests.Count);
        Assert.Equal(FirstNextLink, transport.Requests[1].Uri.AbsoluteUri);
        Assert.Equal("m2", second.Data.GetProperty("messages")[0].GetProperty("id").GetString());
        Assert.Equal(JsonValueKind.Null, second.Data.GetProperty("nextCursor").ValueKind);
    }

    [Theory]
    [InlineData("https://evil.example/v1.0/me/messages?$skiptoken=x")]
    [InlineData("https://graph.microsoft.com/v1.0/users('user-1')/messages?$skiptoken=x")]
    public async Task An_unexpected_next_link_is_never_followed_but_the_page_is_returned_and_marked_incomplete(string nextLink)
    {
        var transport = new ScriptedGraphTransport(Step($$"""{"value":[{"id":"m1","subject":"First"}],"@odata.nextLink":"{{nextLink}}"}"""));

        var result = await Provider(transport).ExecuteAsync(Identity(Mail, "agent-a"), Json("""{"top":1}"""), Credential(), CancellationToken.None);

        Assert.Equal("m1", result.Data.GetProperty("messages")[0].GetProperty("id").GetString());
        Assert.Equal(JsonValueKind.Null, result.Data.GetProperty("nextCursor").ValueKind);
        Assert.True(result.Data.GetProperty("hasMore").GetBoolean());
        Assert.Single(transport.Requests);
    }

    [Fact]
    public async Task Has_more_follows_the_presence_of_a_next_link()
    {
        var provider = Provider(new ScriptedGraphTransport(Step(FirstPage), Step(LastPage)));
        var first = await provider.ExecuteAsync(Identity(Mail, "agent-a"), Json("""{"top":1}"""), Credential(), CancellationToken.None);
        Assert.True(first.Data.GetProperty("hasMore").GetBoolean());
        var last = await provider.ExecuteAsync(Identity(Mail, "agent-a"), Json("""{"top":1}"""), Credential(), CancellationToken.None);
        Assert.False(last.Data.GetProperty("hasMore").GetBoolean());
    }

    [Fact]
    public async Task An_encoded_dot_in_the_query_string_does_not_stop_paging()
    {
        var transport = new ScriptedGraphTransport(Step("""{"value":[],"@odata.nextLink":"https://graph.microsoft.com/v1.0/me/messages?$skiptoken=a%2Eb"}"""));
        var result = await Provider(transport).ExecuteAsync(Identity(Mail, "agent-a"), Json("""{"top":1}"""), Credential(), CancellationToken.None);
        Assert.False(string.IsNullOrEmpty(result.Data.GetProperty("nextCursor").GetString()));
    }

    [Fact]
    public async Task A_tampered_cursor_is_refused_before_any_graph_request()
    {
        var transport = new ScriptedGraphTransport(Step(LastPage));

        var error = await Assert.ThrowsAsync<ProviderException>(() =>
            Provider(transport).ExecuteAsync(Identity(Mail, "agent-a"), WithCursor("""{"top":1}""", "AAAA-tampered-cursor"), Credential(), CancellationToken.None));

        Assert.Equal("invalid_cursor", error.Code);
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task A_cursor_redeemed_by_another_agent_is_refused_before_any_graph_request()
    {
        var cursors = TestPaginationCursors.Create(null);
        var transport = new ScriptedGraphTransport(Step(FirstPage), Step(LastPage));
        var provider = Provider(transport, cursors);
        var first = await provider.ExecuteAsync(Identity(Mail, "agent-a"), Json("""{"top":1}"""), Credential(), CancellationToken.None);

        var error = await Assert.ThrowsAsync<ProviderException>(() => provider.ExecuteAsync(
            Identity(Mail, "agent-b"),
            WithCursor("""{"top":1}""", first.Data.GetProperty("nextCursor").GetString()!),
            Credential(),
            CancellationToken.None));

        Assert.Equal("invalid_cursor", error.Code);
        Assert.Single(transport.Requests);
    }

    [Theory]
    [InlineData("m365_list_calendar_events", """{"start":"2026-12-19T00:00:00Z","end":"2026-12-20T00:00:00Z","top":1}""", "https://graph.microsoft.com/v1.0/me/calendarView?startDateTime=2026-12-19T00:00:00.0000000Z&endDateTime=2026-12-20T00:00:00.0000000Z&$top=1&$skiptoken=cal")]
    [InlineData("m365_list_sites", """{"query":"contoso","top":1}""", "https://graph.microsoft.com/v1.0/sites?search=contoso&$top=1&$skiptoken=sites")]
    [InlineData("m365_list_drives", """{"site_id":"contoso.sharepoint.com,site-guid,web-guid","top":1}""", "https://graph.microsoft.com/v1.0/sites/contoso.sharepoint.com,site-guid,web-guid/drives?$top=1&$skiptoken=drives")]
    [InlineData("m365_search_files", """{"query":"budget","top":1}""", "https://graph.microsoft.com/v1.0/me/drive/root/search(q='budget')?$top=1&$skiptoken=search")]
    public async Task Each_list_tool_pages_through_the_graph_link_it_was_given(string tool, string argumentsJson, string nextLink)
    {
        var firstPage = $$"""{"value":[],"@odata.nextLink":"{{nextLink}}"}""";
        var transport = new ScriptedGraphTransport(Step(firstPage), Step("""{"value":[]}"""));
        var provider = Provider(transport);
        var first = await provider.ExecuteAsync(Identity(tool, "agent-a"), Json(argumentsJson), Credential(), CancellationToken.None);

        var second = await provider.ExecuteAsync(
            Identity(tool, "agent-a"),
            WithCursor(argumentsJson, first.Data.GetProperty("nextCursor").GetString()!),
            Credential(),
            CancellationToken.None);

        Assert.Equal(nextLink, transport.Requests[1].Uri.AbsoluteUri);
        Assert.Equal(JsonValueKind.Null, second.Data.GetProperty("nextCursor").ValueKind);
    }

    [Fact]
    public async Task Calendar_next_page_keeps_the_utc_preference_header()
    {
        var nextLink = "https://graph.microsoft.com/v1.0/me/calendarView?startDateTime=2026-12-19T00:00:00.0000000Z&endDateTime=2026-12-20T00:00:00.0000000Z&$top=1&$skiptoken=cal";
        var arguments = """{"start":"2026-12-19T00:00:00Z","end":"2026-12-20T00:00:00Z","top":1}""";
        var transport = new ScriptedGraphTransport(Step($$"""{"value":[],"@odata.nextLink":"{{nextLink}}"}"""), Step("""{"value":[]}"""));
        var provider = Provider(transport);
        var first = await provider.ExecuteAsync(Identity("m365_list_calendar_events", "agent-a"), Json(arguments), Credential(), CancellationToken.None);

        await provider.ExecuteAsync(
            Identity("m365_list_calendar_events", "agent-a"),
            WithCursor(arguments, first.Data.GetProperty("nextCursor").GetString()!),
            Credential(),
            CancellationToken.None);

        Assert.Equal("outlook.timezone=\"UTC\"", transport.Requests[1].Prefer);
    }

    private static ScriptedGraphStep Step(string body) => new(HttpStatusCode.OK, body, null, null);

    private static GraphMicrosoft365Provider Provider(ScriptedGraphTransport transport, PaginationCursorService? cursors = null) =>
        new(
            TimeProvider.System,
            NullLogger<GraphMicrosoft365Provider>.Instance,
            cursors ?? TestPaginationCursors.Create(null),
            transport,
            GraphRetryPolicy.Default,
            (_, _) => Task.CompletedTask);

    private static IdentityContext Identity(string operation, string agentId) => new()
    {
        RequestId = "req-pagination-test",
        AgentId = agentId,
        ConnectionId = "conn-pagination-test",
        TenantId = "tenant-pagination-test",
        UserObjectId = "user-pagination-test",
        ClientAppId = "client-pagination-test",
        AuthenticationMode = AuthenticationMode.OnBehalfOf,
        DownstreamResource = "graph",
        DownstreamBaseUrl = "https://graph.microsoft.com/v1.0",
        GrantedPermissions = new HashSet<string> { "User.Read", "Mail.Read", "Calendars.Read", "Sites.Read.All", "Files.Read" },
        Operation = operation,
    };

    private static DownstreamCredential Credential() => new()
    {
        AccessToken = "synthetic-access-token",
        ExpiresOn = DateTimeOffset.UtcNow.AddMinutes(5),
    };

    private static JsonElement WithCursor(string argumentsJson, string cursor)
    {
        var node = JsonNode.Parse(argumentsJson)!.AsObject();
        node["cursor"] = cursor;
        return Json(node.ToJsonString());
    }

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();
}
