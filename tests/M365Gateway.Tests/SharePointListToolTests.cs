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
/// AGW-SPO-004 at the Graph provider and the synthetic mock. Requests are scripted, so no network access occurs.
/// Lists request a narrow <c>$select</c>; list items request <c>$expand=fields</c>. Neither sends <c>$top</c>, because
/// Learn documents none for these endpoints, so pages are followed and then paged locally with sealed offsets. Item
/// field values are untrusted tenant content: only scalar values are returned, each text value is cut at 256
/// characters, and at most 25 fields are returned per item. Hidden, system and internal fields are not returned.
/// </summary>
[Trait("Category", "Unit")]
public sealed class SharePointListToolTests
{
    private const string Lists = "m365_list_sharepoint_lists";
    private const string Items = "m365_list_sharepoint_list_items";
    private const string GraphBase = "https://graph.microsoft.com/v1.0";
    private const string SiteId = "site-contoso-finance";
    private const string ListId = "9d1a0c3e-1111-4a4b-9a10-000000000001";

    [Fact]
    public async Task Lists_call_the_site_lists_collection_with_a_narrow_select_and_no_top()
    {
        var body = """
            {"value":[{
              "id":"list-1","name":"Vendors","displayName":"Vendors",
              "webUrl":"https://contoso.sharepoint.example/sites/finance/Lists/Vendors",
              "description":"SECRET-LIST-TEXT","createdBy":{"user":{"id":"user-9"}},
              "list":{"template":"genericList","hidden":false}
            }]}
            """;
        var transport = new ScriptedGraphTransport(Step(body));

        var result = await Provider(transport).ExecuteAsync(Identity(Lists), Json($$"""{"site_id":"{{SiteId}}"}"""), Credential(), CancellationToken.None);

        var request = Assert.Single(transport.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal($"/v1.0/sites/{SiteId}/lists", request.Uri.AbsolutePath);
        var query = Uri.UnescapeDataString(request.Uri.Query);
        Assert.DoesNotContain("$top", query, StringComparison.Ordinal);
        Assert.DoesNotContain("$filter", query, StringComparison.Ordinal);
        Assert.DoesNotContain("$expand", query, StringComparison.Ordinal);
        var select = query.Split("$select=", 2)[1].Split('&')[0].Split(',').OrderBy(s => s, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "displayName", "id", "name", "webUrl" }, select);

        var list = Assert.Single(result.Data.GetProperty("lists").EnumerateArray());
        Assert.Equal(new[] { "displayName", "id", "name", "webUrl" }, PropertyNames(list));
        Assert.Equal("Vendors", list.GetProperty("name").GetString());
        Assert.DoesNotContain("SECRET-LIST-TEXT", result.Data.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("user-9", result.Data.GetRawText(), StringComparison.Ordinal);
        Assert.Equal(1, result.Data.GetProperty("count").GetInt32());
        Assert.Equal(JsonValueKind.Null, result.Data.GetProperty("nextCursor").ValueKind);
        Assert.False(result.Data.GetProperty("hasMore").GetBoolean());
    }

    [Fact]
    public async Task Lists_never_return_a_system_list_even_when_the_response_carries_one()
    {
        var transport = new ScriptedGraphTransport(Step("""
            {"value":[
              {"id":"list-sys","name":"Workflow History","displayName":"Workflow History","system":{}},
              {"id":"list-1","name":"Vendors","displayName":"Vendors"}
            ]}
            """));

        var result = await Provider(transport).ExecuteAsync(Identity(Lists), Json($$"""{"site_id":"{{SiteId}}"}"""), Credential(), CancellationToken.None);

        var list = Assert.Single(result.Data.GetProperty("lists").EnumerateArray());
        Assert.Equal("list-1", list.GetProperty("id").GetString());
        Assert.Equal(1, result.Data.GetProperty("count").GetInt32());
        Assert.DoesNotContain("Workflow History", result.Data.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Lists_follow_only_the_validated_next_link_and_page_the_result_locally()
    {
        var nextLink = $"{GraphBase}/sites/{SiteId}/lists?$skiptoken=LIST-SKIP-1";
        var transport = new ScriptedGraphTransport(
            Step($$"""{"value":[{"id":"l-1","name":"One"},{"id":"l-2","name":"Two"}],"@odata.nextLink":"{{nextLink}}"}"""),
            Step("""{"value":[{"id":"l-3","name":"Three"}]}"""));

        var result = await Provider(transport).ExecuteAsync(Identity(Lists), Json($$"""{"site_id":"{{SiteId}}","top":10}"""), Credential(), CancellationToken.None);

        Assert.Equal(2, transport.Requests.Count);
        Assert.Equal(nextLink, transport.Requests[1].Uri.AbsoluteUri);
        Assert.Equal(3, result.Data.GetProperty("count").GetInt32());
        Assert.False(result.Data.GetProperty("hasMore").GetBoolean());
        Assert.DoesNotContain("LIST-SKIP-1", result.Data.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Lists_report_the_list_as_incomplete_when_a_next_link_is_not_followed()
    {
        var transport = new ScriptedGraphTransport(Step("""{"value":[{"id":"l-1","name":"One"}],"@odata.nextLink":"https://evil.example/v1.0/sites/x/lists?$skiptoken=x"}"""));

        var result = await Provider(transport).ExecuteAsync(Identity(Lists), Json($$"""{"site_id":"{{SiteId}}"}"""), Credential(), CancellationToken.None);

        Assert.Single(transport.Requests);
        Assert.Equal(1, result.Data.GetProperty("count").GetInt32());
        Assert.Equal(JsonValueKind.Null, result.Data.GetProperty("nextCursor").ValueKind);
        Assert.True(result.Data.GetProperty("hasMore").GetBoolean());
    }

    [Fact]
    public async Task Lists_are_bounded_to_500_and_report_the_list_as_incomplete()
    {
        var items = string.Join(",", Enumerable.Range(0, 501).Select(i => $$"""{"id":"list-{{i:D4}}","name":"List {{i:D4}}"}"""));
        var transport = new ScriptedGraphTransport(Step($$"""{"value":[{{items}}]}"""));
        var provider = Provider(transport);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? cursor = null;
        var pages = 0;
        var hasMoreOnLastPage = false;
        do
        {
            var arguments = cursor is null ? Json($$"""{"site_id":"{{SiteId}}","top":25}""") : WithCursor($$"""{"site_id":"{{SiteId}}","top":25}""", cursor);
            var page = await provider.ExecuteAsync(Identity(Lists), arguments, Credential(), CancellationToken.None);
            foreach (var list in page.Data.GetProperty("lists").EnumerateArray())
            {
                Assert.True(seen.Add(list.GetProperty("id").GetString()!));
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
    public async Task Lists_map_forbidden_to_permission_denied()
    {
        var transport = new ScriptedGraphTransport(new ScriptedGraphStep(HttpStatusCode.Forbidden, null, null, null));

        var error = await Assert.ThrowsAsync<ProviderException>(() =>
            Provider(transport).ExecuteAsync(Identity(Lists), Json($$"""{"site_id":"{{SiteId}}"}"""), Credential(), CancellationToken.None));

        Assert.Equal("permission_denied", error.Code);
    }

    [Fact]
    public async Task Items_call_the_list_items_collection_with_expand_fields_and_no_top()
    {
        var transport = new ScriptedGraphTransport(Step("""{"value":[]}"""));

        await Provider(transport).ExecuteAsync(Identity(Items), Json($$"""{"site_id":"{{SiteId}}","list_id":"{{ListId}}"}"""), Credential(), CancellationToken.None);

        var request = Assert.Single(transport.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal($"/v1.0/sites/{SiteId}/lists/{ListId}/items", request.Uri.AbsolutePath);
        var query = Uri.UnescapeDataString(request.Uri.Query);
        Assert.Contains("$expand=fields", query, StringComparison.Ordinal);
        Assert.DoesNotContain("$top", query, StringComparison.Ordinal);
        Assert.DoesNotContain("$select", query, StringComparison.Ordinal);
        Assert.DoesNotContain("$filter", query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Items_return_only_scalar_field_values_and_drop_people_objects_arrays_internal_and_system_fields()
    {
        var body = """
            {"value":[{
              "id":"1","webUrl":"https://contoso.sharepoint.example/sites/finance/Lists/Vendors/DispForm.aspx?ID=1",
              "createdDateTime":"2026-12-10T08:00:00Z","lastModifiedDateTime":"2026-12-11T08:00:00Z",
              "fields":{
                "id":"1","Title":"Northwind Traders","Amount":128500,"Approved":true,"Notes":"Renewal due in Q1",
                "Reviewer":null,"Author":{"email":"owner@contoso.example"},"Editor":{"displayName":"Dana"},
                "Tags":["SECRET-TAG-VALUE"],"Created":"2026-12-10T08:00:00Z","Modified":"2026-12-11T08:00:00Z",
                "ContentType":"Item","_UIVersionString":"3.0","_ComplianceFlags":0,"@odata.etag":"\"1\""
              }
            }]}
            """;
        var transport = new ScriptedGraphTransport(Step(body));

        var result = await Provider(transport).ExecuteAsync(Identity(Items), Json($$"""{"site_id":"{{SiteId}}","list_id":"{{ListId}}"}"""), Credential(), CancellationToken.None);

        var item = Assert.Single(result.Data.GetProperty("items").EnumerateArray());
        Assert.Equal(new[] { "createdDateTime", "fields", "fieldsTruncated", "id", "lastModifiedDateTime", "webUrl" }, PropertyNames(item));
        var fields = item.GetProperty("fields");
        Assert.Equal(new[] { "Amount", "Approved", "Notes", "Reviewer", "Title" }, PropertyNames(fields));
        Assert.Equal("Northwind Traders", fields.GetProperty("Title").GetString());
        Assert.Equal(128500, fields.GetProperty("Amount").GetInt64());
        Assert.True(fields.GetProperty("Approved").GetBoolean());
        Assert.Equal(JsonValueKind.Null, fields.GetProperty("Reviewer").ValueKind);
        Assert.False(item.GetProperty("fieldsTruncated").GetBoolean());
        Assert.DoesNotContain("owner@contoso.example", result.Data.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("Dana", result.Data.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET-TAG-VALUE", result.Data.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Items_cut_each_text_value_at_256_characters_and_say_so()
    {
        var longText = new string('x', 300);
        var transport = new ScriptedGraphTransport(Step("{\"value\":[{\"id\":\"1\",\"fields\":{\"Notes\":\"" + longText + "\"}}]}"));

        var result = await Provider(transport).ExecuteAsync(Identity(Items), Json($$"""{"site_id":"{{SiteId}}","list_id":"{{ListId}}"}"""), Credential(), CancellationToken.None);

        var item = Assert.Single(result.Data.GetProperty("items").EnumerateArray());
        Assert.Equal(256, item.GetProperty("fields").GetProperty("Notes").GetString()!.Length);
        Assert.True(item.GetProperty("fieldsTruncated").GetBoolean());
    }

    [Fact]
    public async Task Items_return_at_most_25_fields_per_item_in_name_order_and_say_so()
    {
        var fields = string.Join(",", Enumerable.Range(0, 30).Select(i => $"\"F{i:D2}\":{i}"));
        var transport = new ScriptedGraphTransport(Step("{\"value\":[{\"id\":\"1\",\"fields\":{" + fields + "}}]}"));

        var result = await Provider(transport).ExecuteAsync(Identity(Items), Json($$"""{"site_id":"{{SiteId}}","list_id":"{{ListId}}"}"""), Credential(), CancellationToken.None);

        var item = Assert.Single(result.Data.GetProperty("items").EnumerateArray());
        var kept = PropertyNames(item.GetProperty("fields"));
        Assert.Equal(25, kept.Length);
        Assert.Equal(Enumerable.Range(0, 25).Select(i => $"F{i:D2}").ToArray(), kept);
        Assert.True(item.GetProperty("fieldsTruncated").GetBoolean());
    }

    [Fact]
    public async Task Items_follow_only_the_validated_next_link_and_page_locally_with_a_cursor()
    {
        var nextLink = $"{GraphBase}/sites/{SiteId}/lists/{ListId}/items?$skiptoken=ITEM-SKIP-1";
        // A cursor call collects the bounded list again, so the two Graph pages are scripted once per call.
        var firstPage = "{\"value\":[{\"id\":\"1\",\"fields\":{\"Title\":\"One\"}},{\"id\":\"2\",\"fields\":{\"Title\":\"Two\"}}],\"@odata.nextLink\":\"" + nextLink + "\"}";
        var secondPage = """{"value":[{"id":"3","fields":{"Title":"Three"}}]}""";
        var transport = new ScriptedGraphTransport(Step(firstPage), Step(secondPage), Step(firstPage), Step(secondPage));
        var provider = Provider(transport);

        var first = await provider.ExecuteAsync(Identity(Items), Json($$"""{"site_id":"{{SiteId}}","list_id":"{{ListId}}","top":2}"""), Credential(), CancellationToken.None);
        Assert.Equal(2, first.Data.GetProperty("count").GetInt32());
        Assert.True(first.Data.GetProperty("hasMore").GetBoolean());
        var cursor = first.Data.GetProperty("nextCursor").GetString();
        Assert.False(string.IsNullOrEmpty(cursor));
        Assert.Equal(nextLink, transport.Requests[1].Uri.AbsoluteUri);
        Assert.DoesNotContain("ITEM-SKIP-1", first.Data.GetRawText(), StringComparison.Ordinal);

        var second = await provider.ExecuteAsync(
            Identity(Items),
            WithCursor($$"""{"site_id":"{{SiteId}}","list_id":"{{ListId}}","top":2}""", cursor!),
            Credential(),
            CancellationToken.None);

        var last = Assert.Single(second.Data.GetProperty("items").EnumerateArray());
        Assert.Equal("3", last.GetProperty("id").GetString());
        Assert.Equal(JsonValueKind.Null, second.Data.GetProperty("nextCursor").ValueKind);
        Assert.False(second.Data.GetProperty("hasMore").GetBoolean());
    }

    [Fact]
    public async Task Items_are_bounded_to_500_and_report_the_list_as_incomplete()
    {
        var items = string.Join(",", Enumerable.Range(0, 501).Select(i => "{\"id\":\"" + i + "\",\"fields\":{\"Title\":\"Item " + i + "\"}}"));
        var transport = new ScriptedGraphTransport(Step($$"""{"value":[{{items}}]}"""));
        var provider = Provider(transport);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? cursor = null;
        var pages = 0;
        var hasMoreOnLastPage = false;
        do
        {
            var arguments = cursor is null ? Json($$"""{"site_id":"{{SiteId}}","list_id":"{{ListId}}","top":25}""") : WithCursor($$"""{"site_id":"{{SiteId}}","list_id":"{{ListId}}","top":25}""", cursor);
            var page = await provider.ExecuteAsync(Identity(Items), arguments, Credential(), CancellationToken.None);
            foreach (var item in page.Data.GetProperty("items").EnumerateArray())
            {
                Assert.True(seen.Add(item.GetProperty("id").GetString()!));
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
    [InlineData("..", ListId)]
    [InlineData(".", ListId)]
    [InlineData(SiteId, "..")]
    [InlineData(SiteId, ".")]
    public async Task Items_refuse_dot_path_segments_before_any_graph_call(string siteId, string listId)
    {
        var transport = new ScriptedGraphTransport(Step("""{"value":[]}"""));

        var error = await Assert.ThrowsAsync<ProviderException>(() =>
            Provider(transport).ExecuteAsync(
                Identity(Items),
                Json($$"""{"site_id":"{{siteId}}","list_id":"{{listId}}"}"""),
                Credential(),
                CancellationToken.None));

        Assert.Equal("invalid_arguments", error.Code);
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task Items_map_forbidden_to_permission_denied()
    {
        var transport = new ScriptedGraphTransport(new ScriptedGraphStep(HttpStatusCode.Forbidden, null, null, null));

        var error = await Assert.ThrowsAsync<ProviderException>(() =>
            Provider(transport).ExecuteAsync(Identity(Items), Json($$"""{"site_id":"{{SiteId}}","list_id":"{{ListId}}"}"""), Credential(), CancellationToken.None));

        Assert.Equal("permission_denied", error.Code);
    }

    [Fact]
    public async Task Mock_lists_and_items_are_synthetic_pageable_and_satisfy_the_declared_output_contracts()
    {
        var provider = new MockMicrosoft365Provider(TimeProvider.System, TestPaginationCursors.Create(null));

        var lists = await provider.ExecuteAsync(MockIdentity(Lists), Json($$"""{"site_id":"{{SiteId}}"}"""), null, CancellationToken.None);
        Assert.True(lists.IsSynthetic);
        Assert.Equal("synthetic-mock", lists.DataSource);
        Assert.True(lists.Data.GetProperty("count").GetInt32() > 0);
        JsonSchemaValidation.EnsureValidToolOutput(ToolCatalog.Get(Lists), lists.Data);

        var unknownSite = await provider.ExecuteAsync(MockIdentity(Lists), Json("""{"site_id":"site-not-in-the-mock"}"""), null, CancellationToken.None);
        Assert.Equal(0, unknownSite.Data.GetProperty("count").GetInt32());

        var first = await provider.ExecuteAsync(MockIdentity(Items), Json($$"""{"site_id":"{{SiteId}}","list_id":"{{ListId}}","top":1}"""), null, CancellationToken.None);
        Assert.True(first.IsSynthetic);
        Assert.Equal(1, first.Data.GetProperty("count").GetInt32());
        Assert.True(first.Data.GetProperty("hasMore").GetBoolean());
        var second = await provider.ExecuteAsync(
            MockIdentity(Items),
            WithCursor($$"""{"site_id":"{{SiteId}}","list_id":"{{ListId}}","top":1}""", first.Data.GetProperty("nextCursor").GetString()!),
            null,
            CancellationToken.None);
        Assert.False(second.Data.GetProperty("hasMore").GetBoolean());
        JsonSchemaValidation.EnsureValidToolOutput(ToolCatalog.Get(Items), first.Data);
        JsonSchemaValidation.EnsureValidToolOutput(ToolCatalog.Get(Items), second.Data);
        Assert.DoesNotContain("owner@contoso.example", first.Data.GetRawText() + second.Data.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Mock_list_tools_refuse_any_mode_other_than_synthetic_delegated()
    {
        var provider = new MockMicrosoft365Provider(TimeProvider.System, TestPaginationCursors.Create(null));

        var error = await Assert.ThrowsAsync<ProviderException>(() => provider.ExecuteAsync(
            MockIdentity(Items) with { AuthenticationMode = AuthenticationMode.OnBehalfOf },
            Json($$"""{"site_id":"{{SiteId}}","list_id":"{{ListId}}"}"""),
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

    private static IdentityContext Identity(string operation) => new()
    {
        RequestId = "req-sharepoint-list-test",
        AgentId = "agent-sharepoint-list",
        ConnectionId = "conn-sharepoint-list",
        TenantId = "tenant-sharepoint-list",
        UserObjectId = "user-sharepoint-list",
        ClientAppId = "client-sharepoint-list",
        AuthenticationMode = AuthenticationMode.OnBehalfOf,
        DownstreamResource = "graph",
        DownstreamBaseUrl = GraphBase,
        GrantedPermissions = new HashSet<string> { "Sites.Read.All" },
        Operation = operation,
    };

    private static IdentityContext MockIdentity(string operation) => Identity(operation) with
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
