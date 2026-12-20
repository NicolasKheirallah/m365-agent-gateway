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
/// AGW-TMO-006 at the Graph provider and the synthetic mock. Requests are scripted, so no network access occurs.
/// Each approved call sends one <c>POST /me/events</c> with a plain-text body, UTC times and required attendees.
/// The call is never retried. A transient provider error (a 5xx here) is reported as <c>provider_unavailable</c>, which
/// the pipeline records as Indeterminate for a write, because the outcome is unknown.
/// </summary>
[Trait("Category", "Unit")]
public sealed class MeetingCreateToolTests
{
    private const string Meeting = "m365_create_meeting";
    private const string GraphBase = "https://graph.microsoft.com/v1.0";
    private const string ValidArguments = """{"subject":"Quarterly planning","attendees":["alex@contoso.example"],"start":"2027-01-10T09:00:00Z","end":"2027-01-10T09:30:00Z","body_text":"Synthetic agenda."}""";

    [Fact]
    public async Task Meeting_create_posts_one_event_to_me_events_with_utc_times_text_body_and_required_attendees()
    {
        var transport = new ScriptedGraphTransport(Step("""{"id":"event-1","subject":"Quarterly planning"}"""));

        var result = await Provider(transport).ExecuteAsync(Identity(), Json(ValidArguments), Credential(), CancellationToken.None);

        var request = Assert.Single(transport.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("/v1.0/me/events", request.Uri.AbsolutePath);
        Assert.True(string.IsNullOrEmpty(request.Uri.Query));
        var body = JsonNode.Parse(Assert.Single(transport.Bodies)!)!.AsObject();
        Assert.Equal("Quarterly planning", body["subject"]!.GetValue<string>());
        Assert.Equal("text", body["body"]!["contentType"]!.GetValue<string>());
        Assert.Equal("Synthetic agenda.", body["body"]!["content"]!.GetValue<string>());
        Assert.Equal("2027-01-10T09:00:00", body["start"]!["dateTime"]!.GetValue<string>());
        Assert.Equal("UTC", body["start"]!["timeZone"]!.GetValue<string>());
        Assert.Equal("2027-01-10T09:30:00", body["end"]!["dateTime"]!.GetValue<string>());
        Assert.Equal("UTC", body["end"]!["timeZone"]!.GetValue<string>());
        var attendee = Assert.Single(body["attendees"]!.AsArray());
        Assert.Equal("alex@contoso.example", attendee!["emailAddress"]!["address"]!.GetValue<string>());
        Assert.Equal("required", attendee["type"]!.GetValue<string>());
        Assert.DoesNotContain("isOnlineMeeting", body.ToJsonString(), StringComparison.Ordinal);
        Assert.True(result.Data.GetProperty("accepted").GetBoolean());
        Assert.Equal("event-1", result.Data.GetProperty("eventId").GetString());
        Assert.Equal(new[] { "accepted", "eventId", "submittedAt" }, PropertyNames(result.Data));
    }

    [Fact]
    public async Task Meeting_create_converts_an_explicit_offset_to_utc()
    {
        var transport = new ScriptedGraphTransport(Step("""{"id":"event-2"}"""));
        var arguments = Json("""{"subject":"Offset","attendees":["alex@contoso.example"],"start":"2027-01-10T10:00:00+01:00","end":"2027-01-10T10:30:00+01:00"}""");

        await Provider(transport).ExecuteAsync(Identity(), arguments, Credential(), CancellationToken.None);

        var body = JsonNode.Parse(Assert.Single(transport.Bodies)!)!.AsObject();
        Assert.Equal("2027-01-10T09:00:00", body["start"]!["dateTime"]!.GetValue<string>());
        Assert.Equal("2027-01-10T09:30:00", body["end"]!["dateTime"]!.GetValue<string>());
        Assert.Equal("UTC", body["start"]!["timeZone"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("""{"subject":"Bad","attendees":["alex@contoso.example"],"start":"2027-01-10T09:00:00","end":"2027-01-10T09:30:00Z"}""")]
    [InlineData("""{"subject":"Bad","attendees":["alex@contoso.example"],"start":"2027-01-10T09:30:00Z","end":"2027-01-10T09:00:00Z"}""")]
    [InlineData("""{"subject":"Bad","attendees":["alex@contoso.example"],"start":"2027-01-10T09:00:00Z","end":"2027-01-10T09:10:00Z"}""")]
    [InlineData("""{"subject":"Bad","attendees":["alex@contoso.example"],"start":"2027-01-10T09:00:00Z","end":"2027-01-11T09:00:01Z"}""")]
    [InlineData("""{"subject":"Bad","attendees":["not-an-address"],"start":"2027-01-10T09:00:00Z","end":"2027-01-10T09:30:00Z"}""")]
    [InlineData("""{"subject":"Bad","attendees":["alex wilber@contoso.example"],"start":"2027-01-10T09:00:00Z","end":"2027-01-10T09:30:00Z"}""")]
    [InlineData("""{"subject":"Bad","attendees":[],"start":"2027-01-10T09:00:00Z","end":"2027-01-10T09:30:00Z"}""")]
    [InlineData("""{"subject":"","attendees":["alex@contoso.example"],"start":"2027-01-10T09:00:00Z","end":"2027-01-10T09:30:00Z"}""")]
    [InlineData("""{"subject":"Bad","attendees":["alex@contoso.example"],"start":"2027-01-10T09:00:00Z","end":"2027-01-10T09:30:00Z","body_text":""}""")]
    public async Task Meeting_create_refuses_invalid_arguments_before_any_graph_call(string arguments)
    {
        var transport = new ScriptedGraphTransport(Step("""{"id":"event-3"}"""));

        var error = await Assert.ThrowsAsync<ProviderException>(() =>
            Provider(transport).ExecuteAsync(Identity(), Json(arguments), Credential(), CancellationToken.None));

        Assert.Equal("invalid_arguments", error.Code);
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task Meeting_create_refuses_more_than_ten_attendees_before_any_graph_call()
    {
        var attendees = string.Join(",", Enumerable.Range(0, 11).Select(i => $"\"person{i}@contoso.example\""));
        var transport = new ScriptedGraphTransport(Step("""{"id":"event-4"}"""));

        var error = await Assert.ThrowsAsync<ProviderException>(() => Provider(transport).ExecuteAsync(
            Identity(),
            Json($$"""{"subject":"Bad","attendees":[{{attendees}}],"start":"2027-01-10T09:00:00Z","end":"2027-01-10T09:30:00Z"}"""),
            Credential(),
            CancellationToken.None));

        Assert.Equal("invalid_arguments", error.Code);
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task Meeting_create_is_never_retried_and_a_server_error_is_reported_as_a_provider_error()
    {
        var transport = new ScriptedGraphTransport(new ScriptedGraphStep(HttpStatusCode.ServiceUnavailable, null, "1", null));

        var error = await Assert.ThrowsAsync<ProviderException>(() =>
            Provider(transport).ExecuteAsync(Identity(), Json(ValidArguments), Credential(), CancellationToken.None));

        Assert.Single(transport.Requests);
        Assert.Equal("provider_unavailable", error.Code);
    }

    [Fact]
    public async Task Meeting_create_maps_forbidden_to_permission_denied_after_one_request()
    {
        var transport = new ScriptedGraphTransport(new ScriptedGraphStep(HttpStatusCode.Forbidden, null, null, null));

        var error = await Assert.ThrowsAsync<ProviderException>(() =>
            Provider(transport).ExecuteAsync(Identity(), Json(ValidArguments), Credential(), CancellationToken.None));

        Assert.Single(transport.Requests);
        Assert.Equal("permission_denied", error.Code);
    }

    [Fact]
    public async Task Mock_meeting_create_is_synthetic_and_satisfies_the_declared_output_contract()
    {
        var provider = new MockMicrosoft365Provider(TimeProvider.System, TestPaginationCursors.Create(null));

        var result = await provider.ExecuteAsync(MockIdentity(), Json(ValidArguments), null, CancellationToken.None);

        Assert.True(result.IsSynthetic);
        Assert.Equal("synthetic-mock", result.DataSource);
        Assert.True(result.Data.GetProperty("accepted").GetBoolean());
        Assert.StartsWith("mock-event-", result.Data.GetProperty("eventId").GetString(), StringComparison.Ordinal);
        JsonSchemaValidation.EnsureValidToolOutput(ToolCatalog.Get(Meeting), result.Data);
    }

    [Fact]
    public async Task Mock_meeting_create_refuses_any_mode_other_than_synthetic_delegated()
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
        RequestId = "req-meeting-test",
        AgentId = "agent-meeting",
        ConnectionId = "conn-meeting",
        TenantId = "tenant-meeting",
        UserObjectId = "user-meeting",
        ClientAppId = "client-meeting",
        AuthenticationMode = AuthenticationMode.OnBehalfOf,
        DownstreamResource = "graph",
        DownstreamBaseUrl = GraphBase,
        GrantedPermissions = new HashSet<string> { "Calendars.ReadWrite" },
        Operation = Meeting,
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
