using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Identity;
using M365Gateway.Core.Providers;
using M365Gateway.Infrastructure.Providers;
using M365Gateway.Infrastructure.Tools;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// AGW-GRAPH-009 at the Graph provider and the synthetic mock. Requests are scripted, so no network access occurs. The
/// call is <c>GET /me/memberOf</c> with no query options, which Learn documents as direct, not transitive, membership. Only
/// entries whose type is a group are returned. Names may be absent when Graph returns only the identifier and type, and
/// they are then reported as null rather than filled in. Pages are followed within a bound, and the cursor is local.
/// </summary>
[Trait("Category", "Unit")]
public sealed class GroupMembershipToolTests
{
    private const string ListGroups = "m365_list_my_groups";
    private const string GraphBase = "https://graph.microsoft.com/v1.0";
    private const string GroupType = "#microsoft.graph.group";
    private const string RoleType = "#microsoft.graph.directoryRole";

    [Fact]
    public async Task Groups_call_me_member_of_with_no_query_options_and_return_only_group_entries()
    {
        var transport = new ScriptedGraphTransport(Step($$"""{"value":[{"@odata.type":"{{GroupType}}","id":"g-1","displayName":"Finance","mailEnabled":true,"securityEnabled":false},{"@odata.type":"{{RoleType}}","id":"r-1","displayName":"Role A"}]}"""));

        var result = await Provider(transport).ExecuteAsync(Identity(), Json("{}"), Credential(), CancellationToken.None);

        var request = Assert.Single(transport.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("/v1.0/me/memberOf", request.Uri.AbsolutePath);
        Assert.True(string.IsNullOrEmpty(request.Uri.Query));
        Assert.Equal(1, result.Data.GetProperty("count").GetInt32());
        var group = Assert.Single(result.Data.GetProperty("groups").EnumerateArray());
        Assert.Equal("g-1", group.GetProperty("id").GetString());
        Assert.Equal("Finance", group.GetProperty("displayName").GetString());
        Assert.True(group.GetProperty("mailEnabled").GetBoolean());
        Assert.False(group.GetProperty("securityEnabled").GetBoolean());
        Assert.Equal(new[] { "displayName", "id", "mailEnabled", "securityEnabled" }, PropertyNames(group));
    }

    [Fact]
    public async Task Groups_keep_null_names_when_graph_returns_only_the_identifier_and_type()
    {
        var transport = new ScriptedGraphTransport(Step($$"""{"value":[{"@odata.type":"{{GroupType}}","id":"g-2"}]}"""));

        var result = await Provider(transport).ExecuteAsync(Identity(), Json("{}"), Credential(), CancellationToken.None);

        var group = Assert.Single(result.Data.GetProperty("groups").EnumerateArray());
        Assert.Equal("g-2", group.GetProperty("id").GetString());
        Assert.Equal(JsonValueKind.Null, group.GetProperty("displayName").ValueKind);
        Assert.Equal(JsonValueKind.Null, group.GetProperty("mailEnabled").ValueKind);
        Assert.Equal(JsonValueKind.Null, group.GetProperty("securityEnabled").ValueKind);
    }

    [Fact]
    public async Task Groups_page_locally_with_cursors_bound_to_the_call()
    {
        var transport = new ScriptedGraphTransport(Step($$"""{"value":[{"@odata.type":"{{GroupType}}","id":"g-1","displayName":"One"},{"@odata.type":"{{GroupType}}","id":"g-2","displayName":"Two"},{"@odata.type":"{{GroupType}}","id":"g-3","displayName":"Three"}]}"""));
        var provider = Provider(transport);

        var first = await provider.ExecuteAsync(Identity(), Json("""{"top":2}"""), Credential(), CancellationToken.None);
        Assert.Equal(2, first.Data.GetProperty("count").GetInt32());
        Assert.True(first.Data.GetProperty("hasMore").GetBoolean());
        var cursor = first.Data.GetProperty("nextCursor").GetString();
        Assert.False(string.IsNullOrEmpty(cursor));

        var second = await provider.ExecuteAsync(Identity(), WithCursor("""{"top":2}""", cursor!), Credential(), CancellationToken.None);
        var last = Assert.Single(second.Data.GetProperty("groups").EnumerateArray());
        Assert.Equal("g-3", last.GetProperty("id").GetString());
        Assert.Equal(JsonValueKind.Null, second.Data.GetProperty("nextCursor").ValueKind);
        Assert.False(second.Data.GetProperty("hasMore").GetBoolean());
        Assert.All(transport.Requests, r => Assert.Equal("/v1.0/me/memberOf", r.Uri.AbsolutePath));
    }

    [Fact]
    public async Task Groups_follow_graph_next_links_before_paging_locally()
    {
        var nextLink = $"{GraphBase}/me/memberOf?$skiptoken=GROUPS-SKIP";
        var transport = new ScriptedGraphTransport(
            Step($$"""{"value":[{"@odata.type":"{{GroupType}}","id":"g-1","displayName":"One"},{"@odata.type":"{{GroupType}}","id":"g-2","displayName":"Two"}],"@odata.nextLink":"{{nextLink}}"}"""),
            Step($$"""{"value":[{"@odata.type":"{{GroupType}}","id":"g-3","displayName":"Three"}]}"""));

        var result = await Provider(transport).ExecuteAsync(Identity(), Json("""{"top":10}"""), Credential(), CancellationToken.None);

        Assert.Equal(2, transport.Requests.Count);
        Assert.Equal(nextLink, transport.Requests[1].Uri.AbsoluteUri);
        Assert.Equal(3, result.Data.GetProperty("count").GetInt32());
        Assert.False(result.Data.GetProperty("hasMore").GetBoolean());
    }

    [Fact]
    public async Task Groups_mark_the_list_incomplete_when_a_next_link_is_not_followed()
    {
        var transport = new ScriptedGraphTransport(Step($$"""{"value":[{"@odata.type":"{{GroupType}}","id":"g-1","displayName":"One"}],"@odata.nextLink":"https://evil.example/v1.0/me/memberOf?$skiptoken=x"}"""));

        var result = await Provider(transport).ExecuteAsync(Identity(), Json("{}"), Credential(), CancellationToken.None);

        Assert.Single(transport.Requests);
        Assert.Equal(1, result.Data.GetProperty("count").GetInt32());
        Assert.Equal(JsonValueKind.Null, result.Data.GetProperty("nextCursor").ValueKind);
        Assert.True(result.Data.GetProperty("hasMore").GetBoolean());
    }

    [Fact]
    public async Task Groups_are_bounded_to_500_directory_objects_and_reported_as_incomplete()
    {
        var items = string.Join(",", Enumerable.Range(0, 501).Select(i => $$"""{"@odata.type":"{{GroupType}}","id":"g-{{i:D4}}","displayName":"Group {{i:D4}}"}"""));
        var transport = new ScriptedGraphTransport(Step($$"""{"value":[{{items}}]}"""));
        var provider = Provider(transport);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? cursor = null;
        var pages = 0;
        var hasMoreOnLastPage = false;
        do
        {
            var arguments = cursor is null ? Json("""{"top":25}""") : WithCursor("""{"top":25}""", cursor);
            var page = await provider.ExecuteAsync(Identity(), arguments, Credential(), CancellationToken.None);
            foreach (var group in page.Data.GetProperty("groups").EnumerateArray())
            {
                Assert.True(seen.Add(group.GetProperty("id").GetString()!));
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

    [Theory]
    [InlineData("""{"top":0}""")]
    [InlineData("""{"top":26}""")]
    [InlineData("""{"top":"ten"}""")]
    [InlineData("""{"cursor":"not-a-sealed-cursor"}""")]
    public async Task Invalid_arguments_and_cursors_are_refused_before_any_graph_call(string arguments)
    {
        var transport = new ScriptedGraphTransport(Step("""{"value":[]}"""));

        var error = await Assert.ThrowsAsync<ProviderException>(() =>
            Provider(transport).ExecuteAsync(Identity(), Json(arguments), Credential(), CancellationToken.None));

        Assert.Contains(error.Code, new[] { "invalid_arguments", "invalid_cursor" });
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task Forbidden_maps_to_permission_denied_after_one_request()
    {
        var transport = new ScriptedGraphTransport(new ScriptedGraphStep(HttpStatusCode.Forbidden, null, null, null));

        var error = await Assert.ThrowsAsync<ProviderException>(() =>
            Provider(transport).ExecuteAsync(Identity(), Json("{}"), Credential(), CancellationToken.None));

        Assert.Single(transport.Requests);
        Assert.Equal("permission_denied", error.Code);
    }

    [Fact]
    public async Task Server_errors_on_this_read_are_retried_as_get_only_and_then_reported_as_provider_unavailable()
    {
        var transport = new ScriptedGraphTransport(new ScriptedGraphStep(HttpStatusCode.ServiceUnavailable, null, "1", null));

        var error = await Assert.ThrowsAsync<ProviderException>(() =>
            Provider(transport).ExecuteAsync(Identity(), Json("{}"), Credential(), CancellationToken.None));

        // GraphReadRetryHandler repeats only body-less GET requests. Every attempt is the same GET with the same request id.
        Assert.True(transport.Requests.Count > 1);
        Assert.All(transport.Requests, r => Assert.Equal(HttpMethod.Get, r.Method));
        Assert.Single(transport.Requests.Select(r => r.ClientRequestId).Distinct());
        Assert.Equal("provider_unavailable", error.Code);
    }

    [Fact]
    public async Task Mock_groups_are_synthetic_paged_and_satisfy_the_declared_output_contract()
    {
        var provider = new MockMicrosoft365Provider(TimeProvider.System, TestPaginationCursors.Create(null));

        var result = await provider.ExecuteAsync(MockIdentity(), Json("""{"top":2}"""), null, CancellationToken.None);

        Assert.True(result.IsSynthetic);
        Assert.Equal("synthetic-mock", result.DataSource);
        Assert.Equal(2, result.Data.GetProperty("count").GetInt32());
        Assert.True(result.Data.GetProperty("hasMore").GetBoolean());
        Assert.All(result.Data.GetProperty("groups").EnumerateArray(), g => Assert.StartsWith("mock-group-", g.GetProperty("id").GetString(), StringComparison.Ordinal));
        JsonSchemaValidation.EnsureValidToolOutput(ToolCatalog.Get(ListGroups), result.Data);
    }

    [Fact]
    public async Task Mock_groups_refuse_any_mode_other_than_synthetic_delegated()
    {
        var provider = new MockMicrosoft365Provider(TimeProvider.System, TestPaginationCursors.Create(null));

        var error = await Assert.ThrowsAsync<ProviderException>(() => provider.ExecuteAsync(
            MockIdentity() with { AuthenticationMode = AuthenticationMode.OnBehalfOf },
            Json("{}"),
            null,
            CancellationToken.None));

        Assert.Equal("mock_requires_synthetic_mode", error.Code);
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

    private static IdentityContext Identity() => new()
    {
        RequestId = "req-group-test",
        AgentId = "agent-group",
        ConnectionId = "conn-group",
        TenantId = "tenant-group",
        UserObjectId = "user-group",
        ClientAppId = "client-group",
        AuthenticationMode = AuthenticationMode.OnBehalfOf,
        DownstreamResource = "graph",
        DownstreamBaseUrl = GraphBase,
        GrantedPermissions = new HashSet<string> { "GroupMember.Read.All" },
        Operation = ListGroups,
    };

    private static IdentityContext MockIdentity() => Identity() with
    {
        TenantId = ToolCatalog.MockTenantId,
        UserObjectId = ToolCatalog.MockUserId,
        ClientAppId = ToolCatalog.MockClientId,
        AuthenticationMode = AuthenticationMode.MockDelegated,
        DownstreamResource = "Synthetic Microsoft 365 data",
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
