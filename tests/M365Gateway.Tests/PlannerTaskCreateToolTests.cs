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
/// AGW-GRAPH-008 at the Graph provider and the synthetic mock. Requests are scripted, so no network access occurs.
/// Each approved call sends one <c>POST /planner/tasks</c> with the plan, optional bucket, title and optional due date.
/// No assignments are sent. The call is never retried, and a transient failure is reported for the pipeline to record as
/// Indeterminate.
/// </summary>
[Trait("Category", "Unit")]
public sealed class PlannerTaskCreateToolTests
{
    private const string Create = "m365_create_planner_task";
    private const string GraphBase = "https://graph.microsoft.com/v1.0";
    private const string ValidArguments = """{"plan_id":"plan-contoso-1","bucket_id":"bucket-1","title":"Draft client list","due_date":"2027-01-30T17:00:00Z"}""";

    [Fact]
    public async Task Create_task_posts_one_planner_task_with_plan_bucket_title_and_due_date_and_no_assignments()
    {
        var transport = new ScriptedGraphTransport(Step("""{"id":"task-1","planId":"plan-contoso-1"}"""));

        var result = await Provider(transport).ExecuteAsync(Identity(), Json(ValidArguments), Credential(), CancellationToken.None);

        var request = Assert.Single(transport.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("/v1.0/planner/tasks", request.Uri.AbsolutePath);
        Assert.True(string.IsNullOrEmpty(request.Uri.Query));
        var body = JsonNode.Parse(Assert.Single(transport.Bodies)!)!.AsObject();
        Assert.Equal("plan-contoso-1", body["planId"]!.GetValue<string>());
        Assert.Equal("bucket-1", body["bucketId"]!.GetValue<string>());
        Assert.Equal("Draft client list", body["title"]!.GetValue<string>());
        Assert.Equal(DateTimeOffset.Parse("2027-01-30T17:00:00Z"), DateTimeOffset.Parse(body["dueDateTime"]!.GetValue<string>()));
        Assert.DoesNotContain("assignments", body.ToJsonString(), StringComparison.Ordinal);
        Assert.True(result.Data.GetProperty("accepted").GetBoolean());
        Assert.Equal("task-1", result.Data.GetProperty("taskId").GetString());
        Assert.Equal(new[] { "accepted", "submittedAt", "taskId" }, PropertyNames(result.Data));
    }

    [Fact]
    public async Task Create_task_sends_only_the_plan_and_title_when_the_optional_fields_are_absent()
    {
        var transport = new ScriptedGraphTransport(Step("""{"id":"task-2"}"""));

        await Provider(transport).ExecuteAsync(Identity(), Json("""{"plan_id":"plan-contoso-1","title":"Minimal"}"""), Credential(), CancellationToken.None);

        var body = JsonNode.Parse(Assert.Single(transport.Bodies)!)!.AsObject();
        Assert.Equal("plan-contoso-1", body["planId"]!.GetValue<string>());
        Assert.Equal("Minimal", body["title"]!.GetValue<string>());
        Assert.Null(body["bucketId"]);
        Assert.Null(body["dueDateTime"]);
        Assert.Null(body["assignments"]);
    }

    [Fact]
    public async Task Create_task_converts_an_explicit_due_offset_to_the_same_instant()
    {
        var transport = new ScriptedGraphTransport(Step("""{"id":"task-3"}"""));

        await Provider(transport).ExecuteAsync(
            Identity(),
            Json("""{"plan_id":"plan-contoso-1","title":"Offset","due_date":"2027-01-30T18:00:00+01:00"}"""),
            Credential(),
            CancellationToken.None);

        var body = JsonNode.Parse(Assert.Single(transport.Bodies)!)!.AsObject();
        Assert.Equal(DateTimeOffset.Parse("2027-01-30T17:00:00Z"), DateTimeOffset.Parse(body["dueDateTime"]!.GetValue<string>()));
    }

    [Theory]
    [InlineData("""{"plan_id":".","title":"Bad"}""")]
    [InlineData("""{"plan_id":"..","title":"Bad"}""")]
    [InlineData("""{"plan_id":"plan/1","title":"Bad"}""")]
    [InlineData("""{"plan_id":"plan 1","title":"Bad"}""")]
    [InlineData("""{"plan_id":"plan-1","bucket_id":"..","title":"Bad"}""")]
    [InlineData("""{"plan_id":"plan-1","title":""}""")]
    [InlineData("""{"plan_id":"plan-1","due_date":"2027-01-30T17:00:00Z","title":""}""")]
    [InlineData("""{"plan_id":"plan-1","title":"Bad","due_date":"2027-01-30T17:00:00"}""")]
    [InlineData("""{"title":"Bad"}""")]
    public async Task Create_task_refuses_invalid_or_path_like_arguments_before_any_graph_call(string arguments)
    {
        var transport = new ScriptedGraphTransport(Step("""{"id":"task-4"}"""));

        var error = await Assert.ThrowsAsync<ProviderException>(() =>
            Provider(transport).ExecuteAsync(Identity(), Json(arguments), Credential(), CancellationToken.None));

        Assert.Equal("invalid_arguments", error.Code);
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task Create_task_refuses_a_title_longer_than_200_characters_before_any_graph_call()
    {
        var transport = new ScriptedGraphTransport(Step("""{"id":"task-5"}"""));
        var title = new string('t', 201);

        var error = await Assert.ThrowsAsync<ProviderException>(() => Provider(transport).ExecuteAsync(
            Identity(),
            Json($$"""{"plan_id":"plan-1","title":"{{title}}"}"""),
            Credential(),
            CancellationToken.None));

        Assert.Equal("invalid_arguments", error.Code);
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task Create_task_is_never_retried_and_a_transient_error_is_reported_as_a_provider_error()
    {
        var transport = new ScriptedGraphTransport(new ScriptedGraphStep(HttpStatusCode.ServiceUnavailable, null, "1", null));

        var error = await Assert.ThrowsAsync<ProviderException>(() =>
            Provider(transport).ExecuteAsync(Identity(), Json(ValidArguments), Credential(), CancellationToken.None));

        Assert.Single(transport.Requests);
        Assert.Equal("provider_unavailable", error.Code);
    }

    [Fact]
    public async Task Create_task_maps_forbidden_to_permission_denied_after_one_request()
    {
        var transport = new ScriptedGraphTransport(new ScriptedGraphStep(HttpStatusCode.Forbidden, null, null, null));

        var error = await Assert.ThrowsAsync<ProviderException>(() =>
            Provider(transport).ExecuteAsync(Identity(), Json(ValidArguments), Credential(), CancellationToken.None));

        Assert.Single(transport.Requests);
        Assert.Equal("permission_denied", error.Code);
    }

    [Fact]
    public async Task Mock_create_task_is_synthetic_and_satisfies_the_declared_output_contract()
    {
        var provider = new MockMicrosoft365Provider(TimeProvider.System, TestPaginationCursors.Create(null));

        var result = await provider.ExecuteAsync(MockIdentity(), Json(ValidArguments), null, CancellationToken.None);

        Assert.True(result.IsSynthetic);
        Assert.Equal("synthetic-mock", result.DataSource);
        Assert.True(result.Data.GetProperty("accepted").GetBoolean());
        Assert.StartsWith("mock-planner-", result.Data.GetProperty("taskId").GetString(), StringComparison.Ordinal);
        JsonSchemaValidation.EnsureValidToolOutput(ToolCatalog.Get(Create), result.Data);
    }

    [Fact]
    public async Task Mock_create_task_refuses_any_mode_other_than_synthetic_delegated()
    {
        var provider = new MockMicrosoft365Provider(TimeProvider.System, TestPaginationCursors.Create(null));

        var error = await Assert.ThrowsAsync<ProviderException>(() => provider.ExecuteAsync(
            MockIdentity() with { AuthenticationMode = AuthenticationMode.OnBehalfOf },
            Json(ValidArguments),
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
        RequestId = "req-task-create-test",
        AgentId = "agent-task-create",
        ConnectionId = "conn-task-create",
        TenantId = "tenant-task-create",
        UserObjectId = "user-task-create",
        ClientAppId = "client-task-create",
        AuthenticationMode = AuthenticationMode.OnBehalfOf,
        DownstreamResource = "graph",
        DownstreamBaseUrl = GraphBase,
        GrantedPermissions = new HashSet<string> { "Tasks.ReadWrite" },
        Operation = Create,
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

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();
}
