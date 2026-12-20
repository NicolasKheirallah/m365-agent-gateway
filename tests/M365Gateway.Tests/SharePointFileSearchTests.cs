using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Identity;
using M365Gateway.Core.Policy;
using M365Gateway.Core.Providers;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Providers;
using M365Gateway.Infrastructure.Security;
using M365Gateway.Infrastructure.Tools;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// AGW-GRAPH-004. <c>m365_search_sharepoint_files</c> searches SharePoint and OneDrive through the Microsoft Search
/// query endpoint (<c>POST /search/query</c>, entity type <c>driveItem</c>). It is a separate, delegated-only tool, so
/// <c>m365_search_files</c> keeps its OneDrive-only <c>/me/drive/root/search</c> contract and its <c>Files.Read</c>
/// scope. The requests are scripted, so no network access occurs.
/// </summary>
[Trait("Category", "Unit")]
public sealed class SharePointFileSearchTests
{
    private const string Tool = "m365_search_sharepoint_files";
    private const string LegacyTool = "m365_search_files";
    private const string GraphBase = "https://graph.microsoft.com/v1.0";
    private const string EmptyPage = """{"value":[{"hitsContainers":[{"hits":[],"total":0,"moreResultsAvailable":false}]}]}""";

    [Fact]
    public void New_search_is_a_delegated_read_of_all_files_with_untrusted_tenant_content_labels()
    {
        var tool = ToolCatalog.Get(Tool);

        Assert.Equal(new[] { "Files.Read.All" }, tool.RequiredDelegatedPermissions);
        Assert.Empty(tool.RequiredApplicationPermissions);
        Assert.DoesNotContain(AuthenticationMode.Application, tool.SupportedAuthenticationModes);
        Assert.Contains(AuthenticationMode.Delegated, tool.SupportedAuthenticationModes);
        Assert.Equal(ToolOperation.Read, tool.Operation);
        Assert.Equal(ToolRisk.Medium, tool.Risk);
        Assert.False(tool.RequiresApproval);
        Assert.Equal("search", tool.RateLimitCategory);
        Assert.Equal(DataSensitivity.Confidential, tool.DataSensitivity);
        Assert.Equal(ToolContentTrust.UntrustedTenantContent, tool.ContentTrust);
        Assert.Equal("1.0.0", tool.Version);
        Assert.Empty(tool.Constraints);
        Assert.Null(tool.ResourceArgument);
    }

    [Fact]
    public void Existing_onedrive_search_keeps_its_files_read_scope_and_version()
    {
        var legacy = ToolCatalog.Get(LegacyTool);

        Assert.Equal(new[] { "Files.Read" }, legacy.RequiredDelegatedPermissions);
        Assert.Empty(legacy.RequiredApplicationPermissions);
        Assert.Equal("1.0.0", legacy.Version);
        Assert.Equal(ToolContentTrust.UntrustedTenantContent, legacy.ContentTrust);
    }

    [Fact]
    public void Sign_in_requests_files_read_all_only_for_an_agent_assigned_the_new_search()
    {
        var (legacyAgent, connection, document) = Fixture([LegacyTool]);
        var legacyScopes = DelegatedOAuthService.ComputeEffectivePermissions(legacyAgent, connection, document);
        Assert.Contains("Files.Read", legacyScopes);
        Assert.DoesNotContain("Files.Read.All", legacyScopes);

        var (newAgent, _, _) = Fixture([Tool]);
        var newScopes = DelegatedOAuthService.ComputeEffectivePermissions(newAgent, connection, document);
        Assert.Equal(new[] { "Files.Read.All" }, newScopes);
    }

    [Fact]
    public async Task Search_posts_one_drive_item_query_to_the_documented_endpoint_and_never_calls_onedrive_search()
    {
        var transport = new ScriptedGraphTransport(Step(EmptyPage));

        var result = await Provider(transport).ExecuteAsync(Identity(Tool), Json("""{"query":"quarterly","top":5}"""), Credential(), CancellationToken.None);

        var request = Assert.Single(transport.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("/v1.0/search/query", request.Uri.AbsolutePath);
        Assert.Equal(string.Empty, request.Uri.Query);
        Assert.DoesNotContain("/me/drive/root/search", request.Uri.AbsolutePath, StringComparison.Ordinal);

        var body = JsonNode.Parse(Assert.Single(transport.Bodies)!)!;
        var requests = body["requests"]!.AsArray();
        var search = Assert.Single(requests)!;
        Assert.Equal(new[] { "driveItem" }, search["entityTypes"]!.AsArray().Select(n => n!.GetValue<string>()).ToArray());
        Assert.Equal("quarterly", search["query"]!["queryString"]!.GetValue<string>());
        Assert.Equal(0, search["from"]!.GetValue<int>());
        Assert.Equal(5, search["size"]!.GetValue<int>());
        Assert.Equal(0, result.Data.GetProperty("count").GetInt32());
    }

    [Fact]
    public async Task Search_defaults_to_ten_results_per_page()
    {
        var transport = new ScriptedGraphTransport(Step(EmptyPage));

        await Provider(transport).ExecuteAsync(Identity(Tool), Json("""{"query":"quarterly"}"""), Credential(), CancellationToken.None);

        var search = JsonNode.Parse(Assert.Single(transport.Bodies)!)!["requests"]![0]!;
        Assert.Equal(10, search["size"]!.GetValue<int>());
    }

    [Theory]
    [InlineData("x') or startswith(name,'")]
    [InlineData("a\"b")]
    [InlineData("a\\b")]
    [InlineData("x&$top=1")]
    [InlineData("a/b#fragment")]
    [InlineData("quarterly OR (path:\"https://evil.example/\")")]
    public async Task Search_sends_query_text_only_as_one_json_string_and_never_in_the_url(string query)
    {
        var transport = new ScriptedGraphTransport(Step(EmptyPage));

        await Provider(transport).ExecuteAsync(Identity(Tool), JsonSerializer.SerializeToElement(new { query }), Credential(), CancellationToken.None);

        var request = Assert.Single(transport.Requests);
        Assert.Equal(string.Empty, request.Uri.Query);
        Assert.Equal(string.Empty, request.Uri.Fragment);
        var requests = JsonNode.Parse(Assert.Single(transport.Bodies)!)!["requests"]!.AsArray();
        var search = Assert.Single(requests)!;
        Assert.Equal(query, search["query"]!["queryString"]!.GetValue<string>());
        Assert.Equal(new[] { "queryString" }, search["query"]!.AsObject().Select(p => p.Key).ToArray());
    }

    [Theory]
    [InlineData("""{"query":""}""")]
    [InlineData("""{"query":"   "}""")]
    [InlineData("""{"query":"x","top":0}""")]
    [InlineData("""{"query":"x","top":26}""")]
    [InlineData("""{"query":"x","top":"10"}""")]
    [InlineData("""{"query":42}""")]
    public async Task Search_refuses_invalid_arguments_before_any_graph_call(string arguments)
    {
        var transport = new ScriptedGraphTransport(Step(EmptyPage));

        var error = await Assert.ThrowsAsync<ProviderException>(() =>
            Provider(transport).ExecuteAsync(Identity(Tool), Json(arguments), Credential(), CancellationToken.None));

        Assert.Equal("invalid_arguments", error.Code);
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task Search_refuses_a_query_longer_than_200_characters_before_any_graph_call()
    {
        var transport = new ScriptedGraphTransport(Step(EmptyPage));
        var arguments = JsonSerializer.SerializeToElement(new { query = new string('q', 201) });

        var error = await Assert.ThrowsAsync<ProviderException>(() =>
            Provider(transport).ExecuteAsync(Identity(Tool), arguments, Credential(), CancellationToken.None));

        Assert.Equal("invalid_arguments", error.Code);
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task Search_returns_metadata_only_and_drops_the_hit_summary_text()
    {
        const string page = """
            {"value":[{"hitsContainers":[{"total":1,"moreResultsAvailable":false,"hits":[
              {"hitId":"01ABC","rank":1,"summary":"CONFIDENTIAL-SNIPPET-TEXT",
               "resource":{"@odata.type":"#microsoft.graph.driveItem","id":"01ABC","name":"Q3 plan.docx",
                 "webUrl":"https://contoso.example/sites/finance/Shared%20Documents/Q3%20plan.docx","size":2048,
                 "lastModifiedDateTime":"2026-12-01T10:00:00Z",
                 "parentReference":{"driveId":"b!drive-1","siteId":"contoso.example,site-1,web-1"},
                 "file":{"mimeType":"application/vnd.openxmlformats-officedocument.wordprocessingml.document"}}}]}]}]}
            """;
        var transport = new ScriptedGraphTransport(Step(page));

        var result = await Provider(transport).ExecuteAsync(Identity(Tool), Json("""{"query":"plan"}"""), Credential(), CancellationToken.None);

        var item = Assert.Single(result.Data.GetProperty("results").EnumerateArray());
        Assert.Equal(
            new[] { "driveId", "id", "isFolder", "lastModifiedDateTime", "mimeType", "name", "siteId", "size", "webUrl" },
            PropertyNames(item));
        Assert.Equal("01ABC", item.GetProperty("id").GetString());
        Assert.Equal("Q3 plan.docx", item.GetProperty("name").GetString());
        Assert.Equal("b!drive-1", item.GetProperty("driveId").GetString());
        Assert.Equal("contoso.example,site-1,web-1", item.GetProperty("siteId").GetString());
        Assert.False(item.GetProperty("isFolder").GetBoolean());
        Assert.Equal(2048, item.GetProperty("size").GetInt64());
        Assert.DoesNotContain("CONFIDENTIAL-SNIPPET-TEXT", result.Data.GetRawText(), StringComparison.Ordinal);
        Assert.Equal(JsonValueKind.Null, result.Data.GetProperty("nextCursor").ValueKind);
        Assert.False(result.Data.GetProperty("hasMore").GetBoolean());
    }

    [Fact]
    public async Task Search_pages_with_from_and_size_and_a_cursor_that_is_bound_to_the_call()
    {
        const string firstPage = """
            {"value":[{"hitsContainers":[{"total":3,"moreResultsAvailable":true,"hits":[
              {"hitId":"a","resource":{"@odata.type":"#microsoft.graph.driveItem","id":"a","name":"A"}},
              {"hitId":"b","resource":{"@odata.type":"#microsoft.graph.driveItem","id":"b","name":"B"}}]}]}]}
            """;
        const string secondPage = """
            {"value":[{"hitsContainers":[{"total":3,"moreResultsAvailable":false,"hits":[
              {"hitId":"c","resource":{"@odata.type":"#microsoft.graph.driveItem","id":"c","name":"C"}}]}]}]}
            """;
        var transport = new ScriptedGraphTransport(Step(firstPage), Step(secondPage));
        var provider = Provider(transport);

        var first = await provider.ExecuteAsync(Identity(Tool), Json("""{"query":"plan","top":2}"""), Credential(), CancellationToken.None);
        Assert.Equal(2, first.Data.GetProperty("count").GetInt32());
        Assert.True(first.Data.GetProperty("hasMore").GetBoolean());
        var cursor = first.Data.GetProperty("nextCursor").GetString();
        Assert.False(string.IsNullOrEmpty(cursor));
        Assert.Equal(0, JsonNode.Parse(transport.Bodies[0]!)!["requests"]![0]!["from"]!.GetValue<int>());

        var second = await provider.ExecuteAsync(Identity(Tool), WithCursor("""{"query":"plan","top":2}""", cursor!), Credential(), CancellationToken.None);
        var secondSearch = JsonNode.Parse(transport.Bodies[1]!)!["requests"]![0]!;
        Assert.Equal(2, secondSearch["from"]!.GetValue<int>());
        Assert.Equal(2, secondSearch["size"]!.GetValue<int>());
        Assert.Equal(1, second.Data.GetProperty("count").GetInt32());
        Assert.Equal(JsonValueKind.Null, second.Data.GetProperty("nextCursor").ValueKind);
        Assert.False(second.Data.GetProperty("hasMore").GetBoolean());
    }

    [Fact]
    public async Task A_cursor_is_refused_for_different_arguments_or_for_another_tool_without_a_graph_call()
    {
        const string firstPage = """
            {"value":[{"hitsContainers":[{"total":3,"moreResultsAvailable":true,"hits":[
              {"hitId":"a","resource":{"@odata.type":"#microsoft.graph.driveItem","id":"a","name":"A"}}]}]}]}
            """;
        var transport = new ScriptedGraphTransport(Step(firstPage));
        var provider = Provider(transport);
        var first = await provider.ExecuteAsync(Identity(Tool), Json("""{"query":"plan","top":1}"""), Credential(), CancellationToken.None);
        var cursor = first.Data.GetProperty("nextCursor").GetString()!;

        var otherQuery = await Assert.ThrowsAsync<ProviderException>(() =>
            provider.ExecuteAsync(Identity(Tool), WithCursor("""{"query":"budget","top":1}""", cursor), Credential(), CancellationToken.None));
        Assert.Equal("invalid_cursor", otherQuery.Code);

        var otherTool = await Assert.ThrowsAsync<ProviderException>(() =>
            provider.ExecuteAsync(Identity(LegacyTool), WithCursor("""{"query":"plan","top":1}""", cursor), Credential(), CancellationToken.None));
        Assert.Equal("invalid_cursor", otherTool.Code);

        Assert.Single(transport.Requests);
    }

    [Fact]
    public async Task More_results_without_any_hit_returns_no_cursor_so_a_client_cannot_loop()
    {
        const string page = """{"value":[{"hitsContainers":[{"total":5,"moreResultsAvailable":true,"hits":[]}]}]}""";
        var transport = new ScriptedGraphTransport(Step(page));

        var result = await Provider(transport).ExecuteAsync(Identity(Tool), Json("""{"query":"plan"}"""), Credential(), CancellationToken.None);

        Assert.Equal(JsonValueKind.Null, result.Data.GetProperty("nextCursor").ValueKind);
        Assert.False(result.Data.GetProperty("hasMore").GetBoolean());
    }

    [Fact]
    public async Task Forbidden_from_search_maps_to_permission_denied_without_relaying_graph_text()
    {
        var transport = new ScriptedGraphTransport(new ScriptedGraphStep(
            HttpStatusCode.Forbidden, """{"error":{"code":"accessDenied","message":"secret-tenant-detail"}}""", null, null));

        var error = await Assert.ThrowsAsync<ProviderException>(() =>
            Provider(transport).ExecuteAsync(Identity(Tool), Json("""{"query":"plan"}"""), Credential(), CancellationToken.None));

        Assert.Equal("permission_denied", error.Code);
        Assert.DoesNotContain("secret-tenant-detail", error.SafeMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Mock_provider_answers_the_new_search_with_the_same_metadata_shape()
    {
        var mock = new MockMicrosoft365Provider(TimeProvider.System, TestPaginationCursors.Create(null));
        var identity = Identity(Tool) with { TenantId = ToolCatalog.MockTenantId, UserObjectId = ToolCatalog.MockUserId, AuthenticationMode = AuthenticationMode.MockDelegated, DownstreamBaseUrl = null };

        var result = await mock.ExecuteAsync(identity, Json("""{"query":"budget"}"""), null, CancellationToken.None);

        Assert.True(result.IsSynthetic);
        var results = result.Data.GetProperty("results").EnumerateArray().ToArray();
        var item = Assert.Single(results, i => i.GetProperty("name").GetString()!.Contains("Budget", StringComparison.Ordinal));
        Assert.Equal(
            new[] { "driveId", "id", "isFolder", "lastModifiedDateTime", "mimeType", "name", "siteId", "size", "webUrl" },
            PropertyNames(item));
        Assert.DoesNotContain("summary", result.Data.GetRawText(), StringComparison.Ordinal);
    }

    private static (AgentEntity Agent, ConnectionEntity Connection, PolicyDocument Document) Fixture(IEnumerable<string> tools)
    {
        var connection = new ConnectionEntity
        {
            Id = "conn-search-fixture",
            Name = "Search scope fixture",
            Provider = "graph",
            TenantId = "tenant-search-fixture",
            ClientId = "client-search-fixture",
            AuthenticationMode = AuthenticationMode.Delegated,
        };
        var agent = new AgentEntity
        {
            Id = "agt-search-fixture",
            Name = "Search scope agent",
            ConnectionId = connection.Id,
            PolicyId = "pol-search-fixture",
            AllowedToolsJson = JsonSerializer.Serialize(tools.Distinct(StringComparer.Ordinal).ToArray()),
            AllowedTenantsJson = JsonSerializer.Serialize(new[] { connection.TenantId }),
            KeyHash = "fixture-hash",
            KeyPrefix = "fixture",
        };
        var document = new PolicyDocument
        {
            SchemaVersion = 1,
            Description = "Search scope fixture",
            AllowedTools = ["*"],
            DeniedTools = [],
            AllowedTenants = [connection.TenantId],
            AllowedAuthModes = [AuthenticationMode.Delegated],
            Rules =
            [
                new PolicyRule
                {
                    Id = "allow-every-tool",
                    Effect = RuleEffect.Allow,
                    Tools = ["*"],
                },
            ],
            RateLimits = new Dictionary<string, int> { ["read"] = 60, ["search"] = 30, ["write"] = 5 },
            ApprovalTtlMinutes = 15,
        };
        return (agent, connection, document);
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
        RequestId = "req-search-test",
        AgentId = "agent-search",
        ConnectionId = "conn-search",
        TenantId = "tenant-search",
        UserObjectId = "user-search",
        ClientAppId = "client-search",
        AuthenticationMode = AuthenticationMode.OnBehalfOf,
        DownstreamResource = "graph",
        DownstreamBaseUrl = GraphBase,
        GrantedPermissions = new HashSet<string> { "Files.Read.All", "Files.Read" },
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
