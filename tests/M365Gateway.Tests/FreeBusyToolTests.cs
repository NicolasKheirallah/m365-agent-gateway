using System.Globalization;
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
/// AGW-TMO-005 at the Graph provider and the synthetic mock. Requests are scripted, so no network access occurs.
/// Free/busy posts to <c>/me/calendar/getSchedule</c> and returns only time blocks and their status. Suggestions post to
/// <c>/me/findMeetingTimes</c> and return only times, order, confidence and availability. Every request is a POST to one
/// of those two paths, and no event is ever created. Locations, subjects and suggestion reasons are never returned.
/// </summary>
[Trait("Category", "Unit")]
public sealed class FreeBusyToolTests
{
    private const string FreeBusy = "m365_get_free_busy";
    private const string Suggest = "m365_suggest_meeting_times";
    private const string GraphBase = "https://graph.microsoft.com/v1.0";
    private const string Address = "alex@contoso.example";
    private const string Start = "2026-12-21T00:00:00Z";
    private const string End = "2026-12-22T00:00:00Z";

    [Fact]
    public async Task Free_busy_posts_the_addresses_and_a_utc_window_to_get_schedule_and_returns_only_status_and_times()
    {
        var body = """
            {"value":[{"scheduleId":"alex@contoso.example","availabilityView":"0022","error":null,
              "scheduleItems":[{"isPrivate":false,"status":"busy","subject":"SECRET-SUBJECT","location":"SECRET-ROOM",
                "start":{"dateTime":"2026-12-21T09:00:00.0000000","timeZone":"UTC"},
                "end":{"dateTime":"2026-12-21T10:00:00.0000000","timeZone":"UTC"}}]}]}
            """;
        var transport = new ScriptedGraphTransport(Step(body));

        var result = await Provider(transport).ExecuteAsync(Identity(FreeBusy), Json(FreeBusyArguments()), Credential(), CancellationToken.None);

        var request = Assert.Single(transport.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("/v1.0/me/calendar/getSchedule", request.Uri.AbsolutePath);
        var sent = JsonNode.Parse(Assert.Single(transport.Bodies)!)!.AsObject();
        Assert.Equal(Address, sent["schedules"]!.AsArray()[0]!.GetValue<string>());
        Assert.Equal("UTC", sent["startTime"]!["timeZone"]!.GetValue<string>());
        Assert.StartsWith("2026-12-21T00:00:00", sent["startTime"]!["dateTime"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.StartsWith("2026-12-22T00:00:00", sent["endTime"]!["dateTime"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal(30, sent["availabilityViewInterval"]!.GetValue<int>());

        var schedule = Assert.Single(result.Data.GetProperty("schedules").EnumerateArray());
        Assert.Equal(new[] { "address", "availabilityView", "items", "itemsTruncated", "status" }, PropertyNames(schedule));
        Assert.Equal(Address, schedule.GetProperty("address").GetString());
        Assert.Equal("ok", schedule.GetProperty("status").GetString());
        Assert.Equal("0022", schedule.GetProperty("availabilityView").GetString());
        var block = Assert.Single(schedule.GetProperty("items").EnumerateArray());
        Assert.Equal(new[] { "end", "start", "status" }, PropertyNames(block));
        Assert.Equal("busy", block.GetProperty("status").GetString());
        Assert.Equal("2026-12-21T09:00:00Z", block.GetProperty("start").GetString());
        Assert.Equal("2026-12-21T10:00:00Z", block.GetProperty("end").GetString());
        Assert.False(schedule.GetProperty("itemsTruncated").GetBoolean());
        Assert.DoesNotContain("SECRET-SUBJECT", result.Data.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET-ROOM", result.Data.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Free_busy_accepts_a_window_of_exactly_fourteen_days()
    {
        var transport = new ScriptedGraphTransport(Step("""{"value":[{"scheduleId":"alex@contoso.example","availabilityView":"0","scheduleItems":[]}]}"""));

        var result = await Provider(transport).ExecuteAsync(
            Identity(FreeBusy),
            Json("""{"addresses":["alex@contoso.example"],"start":"2026-12-07T00:00:00Z","end":"2026-12-21T00:00:00Z"}"""),
            Credential(),
            CancellationToken.None);

        Assert.Single(transport.Requests);
        Assert.Equal("ok", Assert.Single(result.Data.GetProperty("schedules").EnumerateArray()).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Free_busy_caps_each_schedule_at_100_blocks_and_says_so()
    {
        var blocks = string.Join(",", Enumerable.Range(0, 101).Select(i =>
        {
            var start = new DateTime(2026, 12, 21, 0, 0, 0, DateTimeKind.Utc).AddMinutes(30 * i);
            return "{\"status\":\"busy\",\"start\":{\"dateTime\":\"" + start.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture) + ".0000000\",\"timeZone\":\"UTC\"},\"end\":{\"dateTime\":\"" + start.AddMinutes(30).ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture) + ".0000000\",\"timeZone\":\"UTC\"}}";
        }));
        var transport = new ScriptedGraphTransport(Step($$"""{"value":[{"scheduleId":"alex@contoso.example","availabilityView":"2","scheduleItems":[{{blocks}}]}]}"""));

        var result = await Provider(transport).ExecuteAsync(Identity(FreeBusy), Json(FreeBusyArguments()), Credential(), CancellationToken.None);

        var schedule = Assert.Single(result.Data.GetProperty("schedules").EnumerateArray());
        Assert.Equal(100, schedule.GetProperty("items").GetArrayLength());
        Assert.True(schedule.GetProperty("itemsTruncated").GetBoolean());
    }

    [Fact]
    public async Task Free_busy_marks_a_schedule_unavailable_when_graph_reports_an_error_and_never_claims_free_time()
    {
        var transport = new ScriptedGraphTransport(Step("""
            {"value":[{"scheduleId":"alex@contoso.example","availabilityView":null,"scheduleItems":[],
              "error":{"message":"SECRET-ERROR-TEXT","responseCode":"ErrorItemNotFound"}}]}
            """));

        var result = await Provider(transport).ExecuteAsync(Identity(FreeBusy), Json(FreeBusyArguments()), Credential(), CancellationToken.None);

        var schedule = Assert.Single(result.Data.GetProperty("schedules").EnumerateArray());
        Assert.Equal("unavailable", schedule.GetProperty("status").GetString());
        Assert.Equal(0, schedule.GetProperty("items").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, schedule.GetProperty("availabilityView").ValueKind);
        Assert.DoesNotContain("SECRET-ERROR-TEXT", result.Data.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Free_busy_marks_a_schedule_unavailable_when_a_block_is_not_in_utc_rather_than_guess_its_time()
    {
        var transport = new ScriptedGraphTransport(Step("""
            {"value":[{"scheduleId":"alex@contoso.example","availabilityView":"2","scheduleItems":[
              {"status":"busy","start":{"dateTime":"2026-12-21T01:00:00.0000000","timeZone":"Pacific Standard Time"},
               "end":{"dateTime":"2026-12-21T02:00:00.0000000","timeZone":"Pacific Standard Time"}}]}]}
            """));

        var result = await Provider(transport).ExecuteAsync(Identity(FreeBusy), Json(FreeBusyArguments()), Credential(), CancellationToken.None);

        var schedule = Assert.Single(result.Data.GetProperty("schedules").EnumerateArray());
        Assert.Equal("unavailable", schedule.GetProperty("status").GetString());
        Assert.Equal(0, schedule.GetProperty("items").GetArrayLength());
    }

    [Theory]
    [InlineData("""{"addresses":[],"start":"2026-12-21T00:00:00Z","end":"2026-12-22T00:00:00Z"}""")]
    [InlineData("""{"addresses":["not-an-address"],"start":"2026-12-21T00:00:00Z","end":"2026-12-22T00:00:00Z"}""")]
    [InlineData("""{"addresses":["alex@contoso.example"],"start":"2026-12-22T00:00:00Z","end":"2026-12-21T00:00:00Z"}""")]
    [InlineData("""{"addresses":["alex@contoso.example"],"start":"2026-12-01T00:00:00Z","end":"2026-12-30T00:00:00Z"}""")]
    [InlineData("""{"addresses":["alex@contoso.example"],"start":"not-a-date","end":"2026-12-22T00:00:00Z"}""")]
    public async Task Free_busy_refuses_bad_addresses_or_windows_before_any_graph_call(string arguments)
    {
        var transport = new ScriptedGraphTransport(Step("""{"value":[]}"""));

        var error = await Assert.ThrowsAsync<ProviderException>(() =>
            Provider(transport).ExecuteAsync(Identity(FreeBusy), Json(arguments), Credential(), CancellationToken.None));

        Assert.Equal("invalid_arguments", error.Code);
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task Free_busy_refuses_more_than_ten_addresses_before_any_graph_call()
    {
        var eleven = string.Join(",", Enumerable.Range(0, 11).Select(i => $"\"user{i}@contoso.example\""));
        var transport = new ScriptedGraphTransport(Step("""{"value":[]}"""));

        var error = await Assert.ThrowsAsync<ProviderException>(() =>
            Provider(transport).ExecuteAsync(Identity(FreeBusy), Json($$"""{"addresses":[{{eleven}}],"start":"{{Start}}","end":"{{End}}"}"""), Credential(), CancellationToken.None));

        Assert.Equal("invalid_arguments", error.Code);
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task Free_busy_maps_forbidden_to_permission_denied()
    {
        var transport = new ScriptedGraphTransport(new ScriptedGraphStep(HttpStatusCode.Forbidden, null, null, null));

        var error = await Assert.ThrowsAsync<ProviderException>(() =>
            Provider(transport).ExecuteAsync(Identity(FreeBusy), Json(FreeBusyArguments()), Credential(), CancellationToken.None));

        Assert.Equal("permission_denied", error.Code);
    }

    [Fact]
    public async Task Suggestions_post_one_find_meeting_times_request_with_utc_slots_a_duration_and_no_event_creation()
    {
        var transport = new ScriptedGraphTransport(Step(SuggestionBody(1)));

        await Provider(transport).ExecuteAsync(Identity(Suggest), Json(SuggestArguments("""  "duration_minutes":45,"max_suggestions":3""")), Credential(), CancellationToken.None);

        var request = Assert.Single(transport.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("/v1.0/me/findMeetingTimes", request.Uri.AbsolutePath);
        Assert.All(transport.Requests, r => Assert.DoesNotContain("/events", r.Uri.AbsolutePath, StringComparison.Ordinal));
        var sent = JsonNode.Parse(Assert.Single(transport.Bodies)!)!.AsObject();
        var attendee = sent["attendees"]!.AsArray()[0]!;
        Assert.Equal(Address, attendee["emailAddress"]!["address"]!.GetValue<string>());
        Assert.Equal("required", attendee["type"]!.GetValue<string>());
        Assert.Equal("PT45M", sent["meetingDuration"]!.GetValue<string>());
        Assert.Equal(3, sent["maxCandidates"]!.GetValue<int>());
        Assert.Equal(100, sent["minimumAttendeePercentage"]!.GetValue<int>());
        Assert.Equal("work", sent["timeConstraint"]!["activityDomain"]!.GetValue<string>());
        var slot = sent["timeConstraint"]!["timeSlots"]!.AsArray()[0]!;
        Assert.Equal("UTC", slot["start"]!["timeZone"]!.GetValue<string>());
        Assert.Equal("UTC", slot["end"]!["timeZone"]!.GetValue<string>());
    }

    [Fact]
    public async Task Suggestions_return_only_times_order_confidence_and_availability_and_drop_locations_and_reasons()
    {
        var transport = new ScriptedGraphTransport(Step("""
            {"emptySuggestionsReason":"","meetingTimeSuggestions":[{
              "confidence":92.5,"order":1,"suggestionReason":"SECRET-REASON",
              "locations":[{"displayName":"SECRET-ROOM"}],
              "organizerAvailability":"free",
              "attendeeAvailability":[{"attendee":{"emailAddress":{"address":"alex@contoso.example"},"type":"required"},"availability":"busy"}],
              "meetingTimeSlot":{"start":{"dateTime":"2026-12-21T15:00:00.0000000","timeZone":"UTC"},"end":{"dateTime":"2026-12-21T15:30:00.0000000","timeZone":"UTC"}}
            }]}
            """));

        var result = await Provider(transport).ExecuteAsync(Identity(Suggest), Json(SuggestArguments()), Credential(), CancellationToken.None);

        Assert.True(result.Data.GetProperty("hasSuggestions").GetBoolean());
        Assert.Equal(1, result.Data.GetProperty("count").GetInt32());
        var suggestion = Assert.Single(result.Data.GetProperty("suggestions").EnumerateArray());
        Assert.Equal(new[] { "attendeeAvailability", "confidence", "end", "order", "organizerAvailability", "start" }, PropertyNames(suggestion));
        Assert.Equal("2026-12-21T15:00:00Z", suggestion.GetProperty("start").GetString());
        Assert.Equal("2026-12-21T15:30:00Z", suggestion.GetProperty("end").GetString());
        Assert.Equal(1, suggestion.GetProperty("order").GetInt32());
        Assert.Equal(92.5, suggestion.GetProperty("confidence").GetDouble());
        Assert.Equal("free", suggestion.GetProperty("organizerAvailability").GetString());
        var attendee = Assert.Single(suggestion.GetProperty("attendeeAvailability").EnumerateArray());
        Assert.Equal(new[] { "address", "availability" }, PropertyNames(attendee));
        Assert.Equal(Address, attendee.GetProperty("address").GetString());
        Assert.Equal("busy", attendee.GetProperty("availability").GetString());
        Assert.DoesNotContain("SECRET-REASON", result.Data.GetRawText(), StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET-ROOM", result.Data.GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Suggestions_drop_a_suggestion_whose_time_is_not_in_utc_and_report_none_when_nothing_remains()
    {
        var transport = new ScriptedGraphTransport(Step("""
            {"meetingTimeSuggestions":[{"confidence":50,"order":1,"organizerAvailability":"free","attendeeAvailability":[],
              "meetingTimeSlot":{"start":{"dateTime":"2026-12-21T15:00:00.0000000","timeZone":"Pacific Standard Time"},"end":{"dateTime":"2026-12-21T15:30:00.0000000","timeZone":"Pacific Standard Time"}}}]}
            """));

        var result = await Provider(transport).ExecuteAsync(Identity(Suggest), Json(SuggestArguments()), Credential(), CancellationToken.None);

        Assert.Equal(0, result.Data.GetProperty("count").GetInt32());
        Assert.False(result.Data.GetProperty("hasSuggestions").GetBoolean());
        Assert.Equal(0, result.Data.GetProperty("suggestions").GetArrayLength());
    }

    [Fact]
    public async Task Suggestions_return_no_more_than_max_suggestions_even_when_graph_returns_more()
    {
        var suggestions = string.Join(",", Enumerable.Range(1, 5).Select(i =>
        {
            var start = new DateTime(2026, 12, 21, 9, 0, 0, DateTimeKind.Utc).AddMinutes(30 * i);
            return "{\"confidence\":50,\"order\":" + i + ",\"organizerAvailability\":\"free\",\"attendeeAvailability\":[],\"meetingTimeSlot\":{\"start\":{\"dateTime\":\"" + start.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture) + ".0000000\",\"timeZone\":\"UTC\"},\"end\":{\"dateTime\":\"" + start.AddMinutes(30).ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture) + ".0000000\",\"timeZone\":\"UTC\"}}}";
        }));
        var transport = new ScriptedGraphTransport(Step($$"""{"meetingTimeSuggestions":[{{suggestions}}]}"""));

        var result = await Provider(transport).ExecuteAsync(Identity(Suggest), Json(SuggestArguments("""  "max_suggestions":3""")), Credential(), CancellationToken.None);

        Assert.Equal(3, result.Data.GetProperty("count").GetInt32());
        Assert.Equal(3, result.Data.GetProperty("suggestions").GetArrayLength());
    }

    [Theory]
    [InlineData("""  "duration_minutes":14""")]
    [InlineData("""  "duration_minutes":481""")]
    [InlineData("""  "max_suggestions":0""")]
    [InlineData("""  "max_suggestions":11""")]
    public async Task Suggestions_refuse_an_out_of_range_duration_or_count_before_any_graph_call(string extra)
    {
        var transport = new ScriptedGraphTransport(Step(SuggestionBody(1)));

        var error = await Assert.ThrowsAsync<ProviderException>(() =>
            Provider(transport).ExecuteAsync(Identity(Suggest), Json(SuggestArguments(extra)), Credential(), CancellationToken.None));

        Assert.Equal("invalid_arguments", error.Code);
        Assert.Empty(transport.Requests);
    }

    [Theory]
    [InlineData("""{"attendees":[],"start":"2026-12-21T00:00:00Z","end":"2026-12-22T00:00:00Z"}""")]
    [InlineData("""{"attendees":["not-an-address"],"start":"2026-12-21T00:00:00Z","end":"2026-12-22T00:00:00Z"}""")]
    [InlineData("""{"attendees":["alex@contoso.example"],"start":"2026-12-22T00:00:00Z","end":"2026-12-21T00:00:00Z"}""")]
    [InlineData("""{"attendees":["alex@contoso.example"],"start":"2026-12-01T00:00:00Z","end":"2026-12-30T00:00:00Z"}""")]
    public async Task Suggestions_refuse_bad_attendees_or_windows_before_any_graph_call(string arguments)
    {
        var transport = new ScriptedGraphTransport(Step(SuggestionBody(1)));

        var error = await Assert.ThrowsAsync<ProviderException>(() =>
            Provider(transport).ExecuteAsync(Identity(Suggest), Json(arguments), Credential(), CancellationToken.None));

        Assert.Equal("invalid_arguments", error.Code);
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task Suggestions_map_forbidden_to_permission_denied()
    {
        var transport = new ScriptedGraphTransport(new ScriptedGraphStep(HttpStatusCode.Forbidden, null, null, null));

        var error = await Assert.ThrowsAsync<ProviderException>(() =>
            Provider(transport).ExecuteAsync(Identity(Suggest), Json(SuggestArguments()), Credential(), CancellationToken.None));

        Assert.Equal("permission_denied", error.Code);
    }

    [Fact]
    public async Task Mock_free_busy_and_suggestions_are_synthetic_and_satisfy_the_declared_output_contracts()
    {
        var provider = new MockMicrosoft365Provider(TimeProvider.System, TestPaginationCursors.Create(null));

        var freeBusy = await provider.ExecuteAsync(MockIdentity(FreeBusy), Json(FreeBusyArguments()), null, CancellationToken.None);
        Assert.True(freeBusy.IsSynthetic);
        Assert.Equal("synthetic-mock", freeBusy.DataSource);
        Assert.Equal(1, freeBusy.Data.GetProperty("count").GetInt32());
        JsonSchemaValidation.EnsureValidToolOutput(ToolCatalog.Get(FreeBusy), freeBusy.Data);

        var suggest = await provider.ExecuteAsync(MockIdentity(Suggest), Json(SuggestArguments()), null, CancellationToken.None);
        Assert.True(suggest.IsSynthetic);
        Assert.True(suggest.Data.GetProperty("hasSuggestions").GetBoolean());
        JsonSchemaValidation.EnsureValidToolOutput(ToolCatalog.Get(Suggest), suggest.Data);
        Assert.DoesNotContain("location", suggest.Data.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Mock_scheduling_tools_refuse_any_mode_other_than_synthetic_delegated()
    {
        var provider = new MockMicrosoft365Provider(TimeProvider.System, TestPaginationCursors.Create(null));

        foreach (var tool in new[] { FreeBusy, Suggest })
        {
            var error = await Assert.ThrowsAsync<ProviderException>(() => provider.ExecuteAsync(
                MockIdentity(tool) with { AuthenticationMode = AuthenticationMode.OnBehalfOf },
                Json(tool == FreeBusy ? FreeBusyArguments() : SuggestArguments()),
                null,
                CancellationToken.None));

            Assert.Equal("mock_requires_synthetic_mode", error.Code);
        }
    }

    private static string FreeBusyArguments() => $$"""{"addresses":["{{Address}}"],"start":"{{Start}}","end":"{{End}}"}""";

    private static string SuggestArguments(string extra = "") =>
        extra.Length == 0
            ? $$"""{"attendees":["{{Address}}"],"start":"{{Start}}","end":"{{End}}"}"""
            : $$"""{"attendees":["{{Address}}"],"start":"{{Start}}","end":"{{End}}",{{extra}}}""";

    private static string SuggestionBody(int count)
    {
        var items = string.Join(",", Enumerable.Range(1, count).Select(i =>
            """{"confidence":50,"order":1,"organizerAvailability":"free","attendeeAvailability":[],"meetingTimeSlot":{"start":{"dateTime":"2026-12-21T15:00:00.0000000","timeZone":"UTC"},"end":{"dateTime":"2026-12-21T15:30:00.0000000","timeZone":"UTC"}}}"""));
        return $$"""{"meetingTimeSuggestions":[{{items}}]}""";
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
        RequestId = "req-free-busy-test",
        AgentId = "agent-free-busy",
        ConnectionId = "conn-free-busy",
        TenantId = "tenant-free-busy",
        UserObjectId = "user-free-busy",
        ClientAppId = "client-free-busy",
        AuthenticationMode = AuthenticationMode.OnBehalfOf,
        DownstreamResource = "graph",
        DownstreamBaseUrl = GraphBase,
        GrantedPermissions = operation == FreeBusy ? new HashSet<string> { "Calendars.ReadBasic" } : new HashSet<string> { "Calendars.Read.Shared" },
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

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();
}
