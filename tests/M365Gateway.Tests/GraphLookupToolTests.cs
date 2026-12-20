using System.Net;
using System.Text;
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
/// AGW-GRAPH-006 and AGW-TMO-004 at the Graph provider. Requests are scripted, so no network access occurs.
/// These tests check the documented request shape (a display-name $search with the eventual consistency header,
/// no OData query on joinedTeams), the narrow $select, the argument boundary that runs before any Graph call,
/// nextLink handling, the 500-item bound, and that the output carries only the fields the tools promise.
/// </summary>
[Trait("Category", "Unit")]
public sealed partial class GraphLookupToolTests
{
    private const string FindPeople = "m365_find_people";
    private const string JoinedTeams = "m365_list_joined_teams";
    private const string TeamChannels = "m365_list_team_channels";
    private const string TeamId = "44444444-4444-4444-4444-444444444444";
    private const string GraphBase = "https://graph.microsoft.com/v1.0";

    [Fact]
    public async Task Find_people_sends_a_documented_display_name_search_with_eventual_consistency_and_a_narrow_select()
    {
        var body = """{"value":[{"id":"u-1","displayName":"Alex Wilber","mail":"alex.wilber@contoso.example","userPrincipalName":"alex.wilber@contoso.example","mobilePhone":"+46 000 000"}]}""";
        var transport = new ScriptedGraphTransport(Step(body));

        var result = await Provider(transport).ExecuteAsync(Identity(FindPeople), Json("""{"query":"Alex","top":5}"""), Credential(), CancellationToken.None);

        var request = Assert.Single(transport.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("/v1.0/users", request.Uri.AbsolutePath);
        var query = Uri.UnescapeDataString(request.Uri.Query);
        Assert.Contains("$search=\"displayName:Alex\"", query, StringComparison.Ordinal);
        Assert.Contains("$top=5", query, StringComparison.Ordinal);
        Assert.Contains("$orderby=displayName", query, StringComparison.Ordinal);
        Assert.Contains("$select=id,displayName,mail,userPrincipalName", query, StringComparison.Ordinal);
        Assert.Equal("eventual", Assert.Single(transport.ConsistencyLevels));

        var person = Assert.Single(result.Data.GetProperty("people").EnumerateArray());
        Assert.Equal("Alex Wilber", person.GetProperty("displayName").GetString());
        Assert.Equal(new[] { "displayName", "id", "mail", "userPrincipalName" }, PropertyNames(person));
        Assert.DoesNotContain("mobilePhone", result.Data.GetRawText(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("x') or startswith(mail,'")]
    [InlineData("a\"b")]
    [InlineData("a\\b")]
    [InlineData("a/b")]
    [InlineData("x&$top=1")]
    [InlineData("   ")]
    [InlineData("alex.wilber@contoso.example")]
    public async Task Find_people_refuses_query_text_that_could_change_the_request_without_calling_graph(string query)
    {
        var transport = new ScriptedGraphTransport(Step("""{"value":[]}"""));
        var arguments = JsonSerializer.SerializeToElement(new { query });

        var error = await Assert.ThrowsAsync<ProviderException>(() =>
            Provider(transport).ExecuteAsync(Identity(FindPeople), arguments, Credential(), CancellationToken.None));

        Assert.Equal("invalid_arguments", error.Code);
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task Find_people_follows_only_the_validated_next_link_and_keeps_the_consistency_header()
    {
        var nextLink = $"{GraphBase}/users?$search=%22displayName%3AAlex%22&$skiptoken=PEOPLE-SKIP-1";
        var transport = new ScriptedGraphTransport(
            Step($$"""{"value":[{"id":"u-1","displayName":"Alex Wilber"}],"@odata.nextLink":"{{nextLink}}"}"""),
            Step("""{"value":[{"id":"u-2","displayName":"Alex Stone"}]}"""));
        var provider = Provider(transport);

        var first = await provider.ExecuteAsync(Identity(FindPeople), Json("""{"query":"Alex","top":1}"""), Credential(), CancellationToken.None);
        var firstText = first.Data.GetRawText();
        Assert.DoesNotContain("PEOPLE-SKIP-1", firstText, StringComparison.Ordinal);
        Assert.DoesNotContain("graph.microsoft.com", firstText, StringComparison.Ordinal);
        var cursor = first.Data.GetProperty("nextCursor").GetString();
        Assert.False(string.IsNullOrEmpty(cursor));

        var second = await provider.ExecuteAsync(Identity(FindPeople), WithCursor("""{"query":"Alex","top":1}""", cursor!), Credential(), CancellationToken.None);

        Assert.Equal(2, transport.Requests.Count);
        Assert.Contains("PEOPLE-SKIP-1", Uri.UnescapeDataString(transport.Requests[1].Uri.AbsoluteUri), StringComparison.Ordinal);
        Assert.Equal(new[] { "eventual", "eventual" }, transport.ConsistencyLevels.Select(v => v!).ToArray());
        Assert.Equal("u-2", second.Data.GetProperty("people")[0].GetProperty("id").GetString());
        Assert.Equal(JsonValueKind.Null, second.Data.GetProperty("nextCursor").ValueKind);
    }

    [Fact]
    public async Task Find_people_maps_forbidden_to_permission_denied_without_returning_graph_text()
    {
        var transport = new ScriptedGraphTransport(new ScriptedGraphStep(HttpStatusCode.Forbidden, null, null, null));

        var error = await Assert.ThrowsAsync<ProviderException>(() =>
            Provider(transport).ExecuteAsync(Identity(FindPeople), Json("""{"query":"Alex"}"""), Credential(), CancellationToken.None));

        Assert.Equal("permission_denied", error.Code);
    }

    [Fact]
    public async Task Joined_teams_calls_me_joined_teams_with_no_query_options_and_returns_only_id_name_and_archived_state()
    {
        var body = """{"value":[{"id":"44444444-4444-4444-4444-444444444444","displayName":"Finance Planning","description":"SECRET-DESCRIPTION-TEXT","isArchived":false,"tenantId":"tenant-x"}]}""";
        var transport = new ScriptedGraphTransport(Step(body));

        var result = await Provider(transport).ExecuteAsync(Identity(JoinedTeams), Json("{}"), Credential(), CancellationToken.None);

        var request = Assert.Single(transport.Requests);
        Assert.Equal("/v1.0/me/joinedTeams", request.Uri.AbsolutePath);
        Assert.True(string.IsNullOrEmpty(request.Uri.Query));
        var team = Assert.Single(result.Data.GetProperty("teams").EnumerateArray());
        Assert.Equal(new[] { "displayName", "id", "isArchived" }, PropertyNames(team));
        Assert.DoesNotContain("SECRET-DESCRIPTION-TEXT", result.Data.GetRawText(), StringComparison.Ordinal);
        Assert.Equal(1, result.Data.GetProperty("count").GetInt32());
        Assert.Equal(JsonValueKind.Null, result.Data.GetProperty("nextCursor").ValueKind);
        Assert.False(result.Data.GetProperty("hasMore").GetBoolean());
    }

    [Fact]
    public async Task Joined_teams_pages_locally_with_cursors_bound_to_the_call()
    {
        var transport = new ScriptedGraphTransport(Step("""{"value":[{"id":"t-1","displayName":"One"},{"id":"t-2","displayName":"Two"},{"id":"t-3","displayName":"Three"}]}"""));
        var provider = Provider(transport);

        var first = await provider.ExecuteAsync(Identity(JoinedTeams), Json("""{"top":2}"""), Credential(), CancellationToken.None);
        Assert.Equal(2, first.Data.GetProperty("count").GetInt32());
        Assert.True(first.Data.GetProperty("hasMore").GetBoolean());
        var cursor = first.Data.GetProperty("nextCursor").GetString();
        Assert.False(string.IsNullOrEmpty(cursor));

        var second = await provider.ExecuteAsync(Identity(JoinedTeams), WithCursor("""{"top":2}""", cursor!), Credential(), CancellationToken.None);
        var last = Assert.Single(second.Data.GetProperty("teams").EnumerateArray());
        Assert.Equal("t-3", last.GetProperty("id").GetString());
        Assert.Equal(JsonValueKind.Null, second.Data.GetProperty("nextCursor").ValueKind);
        Assert.False(second.Data.GetProperty("hasMore").GetBoolean());
        Assert.All(transport.Requests, r => Assert.Equal("/v1.0/me/joinedTeams", r.Uri.AbsolutePath));
    }

    [Fact]
    public async Task Joined_teams_follows_graph_next_links_before_paging_locally()
    {
        var nextLink = $"{GraphBase}/me/joinedTeams?$skiptoken=TEAMS-SKIP";
        var transport = new ScriptedGraphTransport(
            Step($$"""{"value":[{"id":"t-1","displayName":"One"},{"id":"t-2","displayName":"Two"}],"@odata.nextLink":"{{nextLink}}"}"""),
            Step("""{"value":[{"id":"t-3","displayName":"Three"}]}"""));

        var result = await Provider(transport).ExecuteAsync(Identity(JoinedTeams), Json("""{"top":10}"""), Credential(), CancellationToken.None);

        Assert.Equal(2, transport.Requests.Count);
        Assert.Equal(nextLink, transport.Requests[1].Uri.AbsoluteUri);
        Assert.Equal(3, result.Data.GetProperty("count").GetInt32());
        Assert.False(result.Data.GetProperty("hasMore").GetBoolean());
    }

    [Fact]
    public async Task Joined_teams_marks_the_list_incomplete_when_a_next_link_is_not_followed()
    {
        var transport = new ScriptedGraphTransport(Step("""{"value":[{"id":"t-1","displayName":"One"}],"@odata.nextLink":"https://evil.example/v1.0/me/joinedTeams?$skiptoken=x"}"""));

        var result = await Provider(transport).ExecuteAsync(Identity(JoinedTeams), Json("{}"), Credential(), CancellationToken.None);

        Assert.Single(transport.Requests);
        Assert.Equal(1, result.Data.GetProperty("count").GetInt32());
        Assert.Equal(JsonValueKind.Null, result.Data.GetProperty("nextCursor").ValueKind);
        Assert.True(result.Data.GetProperty("hasMore").GetBoolean());
    }

    [Fact]
    public async Task Joined_teams_is_bounded_to_500_teams_and_reports_the_list_as_incomplete()
    {
        var items = string.Join(",", Enumerable.Range(0, 501).Select(i => $$"""{"id":"t-{{i:D4}}","displayName":"Team {{i:D4}}"}"""));
        var transport = new ScriptedGraphTransport(Step($$"""{"value":[{{items}}]}"""));
        var provider = Provider(transport);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? cursor = null;
        var pages = 0;
        var hasMoreOnLastPage = false;
        do
        {
            var arguments = cursor is null ? Json("""{"top":25}""") : WithCursor("""{"top":25}""", cursor);
            var page = await provider.ExecuteAsync(Identity(JoinedTeams), arguments, Credential(), CancellationToken.None);
            foreach (var team in page.Data.GetProperty("teams").EnumerateArray())
            {
                Assert.True(seen.Add(team.GetProperty("id").GetString()!));
            }
            cursor = page.Data.GetProperty("nextCursor").GetString();
            hasMoreOnLastPage = page.Data.GetProperty("hasMore").GetBoolean();
            pages++;
        }
        while (cursor is not null && pages < 100);

        Assert.Equal(500, seen.Count);
        Assert.Equal(20, pages);
        Assert.True(hasMoreOnLastPage);
    }

    [Fact]
    public async Task Team_channels_calls_the_team_channels_endpoint_with_select_only_and_no_top()
    {
        var body = """{"value":[{"id":"19:general@thread.tacv2","displayName":"General","membershipType":"standard","isArchived":false,"description":"SECRET-CHANNEL-TEXT"}]}""";
        var transport = new ScriptedGraphTransport(Step(body));

        var result = await Provider(transport).ExecuteAsync(Identity(TeamChannels), Json($$"""{"team_id":"{{TeamId}}"}"""), Credential(), CancellationToken.None);

        var request = Assert.Single(transport.Requests);
        Assert.Equal($"/v1.0/teams/{TeamId}/channels", request.Uri.AbsolutePath);
        var query = Uri.UnescapeDataString(request.Uri.Query);
        Assert.Contains("$select=", query, StringComparison.Ordinal);
        Assert.DoesNotContain("$top", query, StringComparison.Ordinal);
        Assert.DoesNotContain("$filter", query, StringComparison.Ordinal);
        var channel = Assert.Single(result.Data.GetProperty("channels").EnumerateArray());
        Assert.Equal("19:general@thread.tacv2", channel.GetProperty("id").GetString());
        Assert.Equal("standard", channel.GetProperty("membershipType").GetString());
        Assert.Equal(new[] { "displayName", "id", "isArchived", "membershipType" }, PropertyNames(channel));
        Assert.DoesNotContain("SECRET-CHANNEL-TEXT", result.Data.GetRawText(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("44444444-4444-4444-4444-444444444444/../../me")]
    [InlineData("44444444-4444-4444-4444-444444444444?$top=1")]
    [InlineData("a b")]
    [InlineData("x'y")]
    [InlineData("19:general@thread.tacv2")]
    [InlineData("")]
    public async Task Team_channels_refuses_team_identifiers_that_could_change_the_path_without_calling_graph(string teamId)
    {
        var transport = new ScriptedGraphTransport(Step("""{"value":[]}"""));
        var arguments = JsonSerializer.SerializeToElement(new { team_id = teamId });

        var error = await Assert.ThrowsAsync<ProviderException>(() =>
            Provider(transport).ExecuteAsync(Identity(TeamChannels), arguments, Credential(), CancellationToken.None));

        Assert.Equal("invalid_arguments", error.Code);
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task Team_channels_follows_graph_next_links_before_paging_locally()
    {
        var nextLink = $"{GraphBase}/teams/{TeamId}/channels?$skiptoken=CHANNEL-SKIP";
        var transport = new ScriptedGraphTransport(
            Step($$"""{"value":[{"id":"19:a@thread.tacv2","displayName":"A","membershipType":"standard","isArchived":false}],"@odata.nextLink":"{{nextLink}}"}"""),
            Step("""{"value":[{"id":"19:b@thread.tacv2","displayName":"B","membershipType":"private","isArchived":false}]}"""));

        var result = await Provider(transport).ExecuteAsync(Identity(TeamChannels), Json($$"""{"team_id":"{{TeamId}}","top":10}"""), Credential(), CancellationToken.None);

        Assert.Equal(2, transport.Requests.Count);
        Assert.Equal(nextLink, transport.Requests[1].Uri.AbsoluteUri);
        Assert.Equal(2, result.Data.GetProperty("count").GetInt32());
        Assert.False(result.Data.GetProperty("hasMore").GetBoolean());
    }

    [Fact]
    public async Task Lookup_calls_carry_one_client_request_id_and_report_the_graph_request_id()
    {
        var transport = new ScriptedGraphTransport(new ScriptedGraphStep(HttpStatusCode.OK, """{"value":[]}""", null, "req-lookup-1"));

        var result = await Provider(transport).ExecuteAsync(Identity(JoinedTeams), Json("{}"), Credential(), CancellationToken.None);

        var sent = Assert.Single(transport.Requests).ClientRequestId;
        Assert.False(string.IsNullOrEmpty(sent));
        Assert.Equal(sent, result.CallTrace!.ClientRequestId);
        Assert.Equal("req-lookup-1", result.CallTrace.RequestId);
    }

    private static string[] PropertyNames(JsonElement element) =>
        element.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();

    private static ScriptedGraphStep Step(string body) => new(HttpStatusCode.OK, body, null, null);

    private static GraphMicrosoft365Provider Provider(ScriptedGraphTransport transport) =>
        new(
            TimeProvider.System,
            NullLogger<GraphMicrosoft365Provider>.Instance,
            TestPaginationCursors.Create(null),
            transport,
            GraphRetryPolicy.Default,
            (_, _) => Task.CompletedTask);

    private static IdentityContext Identity(string operation) => new()
    {
        RequestId = "req-lookup-test",
        AgentId = "agent-lookup",
        ConnectionId = "conn-lookup",
        TenantId = "tenant-lookup",
        UserObjectId = "user-lookup",
        ClientAppId = "client-lookup",
        AuthenticationMode = AuthenticationMode.OnBehalfOf,
        DownstreamResource = "graph",
        DownstreamBaseUrl = GraphBase,
        GrantedPermissions = new HashSet<string> { "User.ReadBasic.All", "Team.ReadBasic.All", "Channel.ReadBasic.All" },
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
