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
/// AGW-GRAPH-007 at the Graph provider and the synthetic mock. Requests are scripted, so no network access occurs.
/// The tool sends no query options (Learn documents none for <c>GET /me/planner/tasks</c>), pages the tasks locally with
/// sealed offsets, and returns only the declared task fields. Task details, assignments and creator identities are never returned.
/// </summary>
[Trait("Category", "Unit")]
public sealed class PlannerTaskToolTests
{
    private const string Planner = "m365_list_planner_tasks";
    private const string GraphBase = "https://graph.microsoft.com/v1.0";

    [Fact]
    public async Task Planner_tasks_call_me_planner_tasks_with_no_query_options_and_return_only_declared_fields()
    {
        var body = """
            {"value":[{
              "id":"task-1","title":"Prepare budget review","planId":"plan-1","bucketId":"bucket-1",
              "percentComplete":50,"priority":3,"createdDateTime":"2026-12-10T08:00:00Z",
              "dueDateTime":"2026-12-30T17:00:00Z","hasDescription":true,
              "details":{"description":"SECRET-DETAIL-TEXT"},
              "assignments":{"user-1":{"assignedBy":{"user":{"id":"user-2"}}}},
              "createdBy":{"user":{"id":"user-3"}},"checklistItemCount":3
            }]}
            """;
        var transport = new ScriptedGraphTransport(Step(body));

        var result = await Provider(transport).ExecuteAsync(Identity(), Json("{}"), Credential(), CancellationToken.None);

        var request = Assert.Single(transport.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("/v1.0/me/planner/tasks", request.Uri.AbsolutePath);
        Assert.True(string.IsNullOrEmpty(request.Uri.Query));
        var task = Assert.Single(result.Data.GetProperty("tasks").EnumerateArray());
        Assert.Equal(
            new[] { "bucketId", "completedDateTime", "createdDateTime", "dueDateTime", "hasDescription", "id", "percentComplete", "planId", "priority", "startDateTime", "title" },
            PropertyNames(task));
        Assert.Equal("Prepare budget review", task.GetProperty("title").GetString());
        Assert.True(task.GetProperty("hasDescription").GetBoolean());
        Assert.DoesNotContain("SECRET-DETAIL-TEXT", result.Data.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("user-2", result.Data.GetRawText(), StringComparison.Ordinal);
        Assert.Equal(1, result.Data.GetProperty("count").GetInt32());
        Assert.Equal(JsonValueKind.Null, result.Data.GetProperty("nextCursor").ValueKind);
        Assert.False(result.Data.GetProperty("hasMore").GetBoolean());
    }

    [Theory]
    [InlineData("""{"top":0}""")]
    [InlineData("""{"top":26}""")]
    [InlineData("""{"top":"5"}""")]
    public async Task Planner_tasks_refuse_an_out_of_range_top_before_any_graph_call(string arguments)
    {
        var transport = new ScriptedGraphTransport(Step("""{"value":[]}"""));

        var error = await Assert.ThrowsAsync<ProviderException>(() =>
            Provider(transport).ExecuteAsync(Identity(), Json(arguments), Credential(), CancellationToken.None));

        Assert.Equal("invalid_arguments", error.Code);
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task Planner_tasks_follow_only_the_validated_next_link_and_page_the_result_locally()
    {
        var nextLink = $"{GraphBase}/me/planner/tasks?$skiptoken=PLANNER-SKIP-1";
        var transport = new ScriptedGraphTransport(
            Step($$"""{"value":[{"id":"task-1","title":"One"},{"id":"task-2","title":"Two"}],"@odata.nextLink":"{{nextLink}}"}"""),
            Step("""{"value":[{"id":"task-3","title":"Three"}]}"""));

        var result = await Provider(transport).ExecuteAsync(Identity(), Json("""{"top":10}"""), Credential(), CancellationToken.None);

        Assert.Equal(2, transport.Requests.Count);
        Assert.Equal(nextLink, transport.Requests[1].Uri.AbsoluteUri);
        Assert.Equal(3, result.Data.GetProperty("count").GetInt32());
        Assert.False(result.Data.GetProperty("hasMore").GetBoolean());
        Assert.DoesNotContain("PLANNER-SKIP-1", result.Data.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Planner_tasks_with_a_cursor_return_the_next_local_page_without_a_second_graph_call()
    {
        var transport = new ScriptedGraphTransport(Step("""{"value":[{"id":"task-1","title":"One"},{"id":"task-2","title":"Two"},{"id":"task-3","title":"Three"}]}"""));
        var provider = Provider(transport);

        var first = await provider.ExecuteAsync(Identity(), Json("""{"top":2}"""), Credential(), CancellationToken.None);
        Assert.Equal(2, first.Data.GetProperty("count").GetInt32());
        Assert.True(first.Data.GetProperty("hasMore").GetBoolean());
        var cursor = first.Data.GetProperty("nextCursor").GetString();
        Assert.False(string.IsNullOrEmpty(cursor));

        var second = await provider.ExecuteAsync(Identity(), WithCursor("""{"top":2}""", cursor!), Credential(), CancellationToken.None);

        var last = Assert.Single(second.Data.GetProperty("tasks").EnumerateArray());
        Assert.Equal("task-3", last.GetProperty("id").GetString());
        Assert.Equal(JsonValueKind.Null, second.Data.GetProperty("nextCursor").ValueKind);
        Assert.False(second.Data.GetProperty("hasMore").GetBoolean());
        // Each call collects the bounded list again, so every request goes to the same Graph collection.
        Assert.Equal(2, transport.Requests.Count);
        Assert.All(transport.Requests, r => Assert.Equal("/v1.0/me/planner/tasks", r.Uri.AbsolutePath));
    }

    [Fact]
    public async Task Planner_tasks_report_the_list_as_incomplete_when_a_next_link_is_not_followed()
    {
        var transport = new ScriptedGraphTransport(Step("""{"value":[{"id":"task-1","title":"One"}],"@odata.nextLink":"https://evil.example/v1.0/me/planner/tasks?$skiptoken=x"}"""));

        var result = await Provider(transport).ExecuteAsync(Identity(), Json("{}"), Credential(), CancellationToken.None);

        Assert.Single(transport.Requests);
        Assert.Equal(1, result.Data.GetProperty("count").GetInt32());
        Assert.Equal(JsonValueKind.Null, result.Data.GetProperty("nextCursor").ValueKind);
        Assert.True(result.Data.GetProperty("hasMore").GetBoolean());
    }

    [Fact]
    public async Task Planner_tasks_are_bounded_to_500_and_report_the_list_as_incomplete()
    {
        var items = string.Join(",", Enumerable.Range(0, 501).Select(i => $$"""{"id":"task-{{i:D4}}","title":"Task {{i:D4}}"}"""));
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
            foreach (var task in page.Data.GetProperty("tasks").EnumerateArray())
            {
                Assert.True(seen.Add(task.GetProperty("id").GetString()!));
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
    public async Task Planner_tasks_map_forbidden_to_permission_denied_without_returning_graph_text()
    {
        var transport = new ScriptedGraphTransport(new ScriptedGraphStep(HttpStatusCode.Forbidden, null, null, null));

        var error = await Assert.ThrowsAsync<ProviderException>(() =>
            Provider(transport).ExecuteAsync(Identity(), Json("{}"), Credential(), CancellationToken.None));

        Assert.Equal("permission_denied", error.Code);
    }

    [Fact]
    public async Task Mock_planner_tasks_are_synthetic_pageable_and_satisfy_the_declared_output_contract()
    {
        var provider = new MockMicrosoft365Provider(TimeProvider.System, TestPaginationCursors.Create(null));

        var first = await provider.ExecuteAsync(MockIdentity(), Json("""{"top":2}"""), null, CancellationToken.None);
        Assert.True(first.IsSynthetic);
        Assert.Equal("synthetic-mock", first.DataSource);
        Assert.Equal(2, first.Data.GetProperty("count").GetInt32());
        Assert.True(first.Data.GetProperty("hasMore").GetBoolean());
        var second = await provider.ExecuteAsync(
            MockIdentity(),
            WithCursor("""{"top":2}""", first.Data.GetProperty("nextCursor").GetString()!),
            null,
            CancellationToken.None);
        Assert.Equal(1, second.Data.GetProperty("count").GetInt32());
        Assert.False(second.Data.GetProperty("hasMore").GetBoolean());

        JsonSchemaValidation.EnsureValidToolOutput(ToolCatalog.Get(Planner), first.Data);
        JsonSchemaValidation.EnsureValidToolOutput(ToolCatalog.Get(Planner), second.Data);
    }

    [Fact]
    public async Task Mock_planner_tasks_refuse_any_mode_other_than_synthetic_delegated()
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
        RequestId = "req-planner-test",
        AgentId = "agent-planner",
        ConnectionId = "conn-planner",
        TenantId = "tenant-planner",
        UserObjectId = "user-planner",
        ClientAppId = "client-planner",
        AuthenticationMode = AuthenticationMode.OnBehalfOf,
        DownstreamResource = "graph",
        DownstreamBaseUrl = GraphBase,
        GrantedPermissions = new HashSet<string> { "Tasks.Read" },
        Operation = Planner,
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
