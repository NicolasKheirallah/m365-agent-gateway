using System.Text.Json;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Policy;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Security;
using M365Gateway.Infrastructure.Tools;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// AGW-TMO-005. <c>m365_get_free_busy</c> (<c>POST /me/calendar/getSchedule</c>, least privileged delegated
/// <c>Calendars.ReadBasic</c>) and <c>m365_suggest_meeting_times</c> (<c>POST /me/findMeetingTimes</c>, least privileged
/// delegated <c>Calendars.Read.Shared</c>) are reads only. Neither offers application mode, because Learn lists no
/// application permission for findMeetingTimes. Neither creates an event or sends an invitation. These tests pin the
/// catalog shape, the argument boundary, the output fields, the per-agent sign-in scope and the readiness states.
/// </summary>
[Trait("Category", "Security")]
public sealed class FreeBusyCatalogTests
{
    private const string FreeBusy = "m365_get_free_busy";
    private const string Suggest = "m365_suggest_meeting_times";

    private static readonly string[] OriginalTools =
    [
        "m365_user_profile", "m365_search_files", "m365_get_file_metadata", "m365_list_sites", "m365_get_site",
        "m365_list_drives", "m365_list_calendar_events", "m365_list_mail_metadata", "m365_get_message_metadata",
        "m365_send_email", "m365_post_teams_message",
    ];

    private static readonly AuthenticationMode[] DelegatedOnly =
    [
        AuthenticationMode.MockDelegated,
        AuthenticationMode.OnBehalfOf,
        AuthenticationMode.Delegated,
    ];

    [Fact]
    public void Catalog_contains_both_scheduling_tools_and_the_original_tools_are_still_present()
    {
        Assert.True(ToolCatalog.TryGet(FreeBusy, out _));
        Assert.True(ToolCatalog.TryGet(Suggest, out _));
        foreach (var name in OriginalTools)
        {
            Assert.True(ToolCatalog.TryGet(name, out _), $"{name} is missing from the catalog.");
        }
    }

    [Fact]
    public void Free_busy_requests_calendars_read_basic_and_suggestions_request_calendars_read_shared_and_neither_offers_application_mode()
    {
        var freeBusy = ToolCatalog.Get(FreeBusy);
        Assert.Equal(new[] { "Calendars.ReadBasic" }, freeBusy.RequiredDelegatedPermissions);
        Assert.Empty(freeBusy.RequiredApplicationPermissions);
        Assert.True(freeBusy.SupportedAuthenticationModes.ToHashSet().SetEquals(DelegatedOnly));

        var suggest = ToolCatalog.Get(Suggest);
        Assert.Equal(new[] { "Calendars.Read.Shared" }, suggest.RequiredDelegatedPermissions);
        Assert.Empty(suggest.RequiredApplicationPermissions);
        Assert.True(suggest.SupportedAuthenticationModes.ToHashSet().SetEquals(DelegatedOnly));

        foreach (var tool in new[] { freeBusy, suggest })
        {
            Assert.DoesNotContain(AuthenticationMode.Application, tool.SupportedAuthenticationModes);
            Assert.False(tool.SupportsSitesSelected);
        }
    }

    [Fact]
    public void Both_scheduling_tools_are_read_only_medium_risk_confidential_and_structured()
    {
        foreach (var name in new[] { FreeBusy, Suggest })
        {
            var tool = ToolCatalog.Get(name);

            Assert.Equal(ToolOperation.Read, tool.Operation);
            Assert.Equal(ToolRisk.Medium, tool.Risk);
            Assert.False(tool.RequiresApproval);
            Assert.Equal(DataSensitivity.Confidential, tool.DataSensitivity);
            Assert.Equal("read", tool.RateLimitCategory);
            Assert.Equal(ToolContentTrust.StructuredServiceMetadata, tool.ContentTrust);
            Assert.Equal(ToolCatalog.GraphProviderFamily, tool.Provider);
            Assert.Null(tool.ResourceArgument);
        }
    }

    [Fact]
    public void Both_scheduling_tools_declare_only_the_recipient_and_window_constraints()
    {
        Assert.Equal(
            new[] { ("addresses", ToolConstraintType.Recipients, (string?)null), ("start", ToolConstraintType.DateSpan, (string?)"end") },
            ToolCatalog.Get(FreeBusy).Constraints.Select(c => (c.Argument, c.Type, c.EndArgument)).ToArray());
        Assert.Equal(
            new[] { ("attendees", ToolConstraintType.Recipients, (string?)null), ("start", ToolConstraintType.DateSpan, (string?)"end") },
            ToolCatalog.Get(Suggest).Constraints.Select(c => (c.Argument, c.Type, c.EndArgument)).ToArray());
    }

    [Theory]
    [InlineData("""{"addresses":["alex@contoso.example"],"start":"2026-12-21T00:00:00Z","end":"2026-12-22T00:00:00Z"}""", true)]
    [InlineData("""{"addresses":[],"start":"2026-12-21T00:00:00Z","end":"2026-12-22T00:00:00Z"}""", false)]
    [InlineData("""{"start":"2026-12-21T00:00:00Z","end":"2026-12-22T00:00:00Z"}""", false)]
    [InlineData("""{"addresses":["not-an-address"],"start":"2026-12-21T00:00:00Z","end":"2026-12-22T00:00:00Z"}""", false)]
    [InlineData("""{"addresses":["alex@contoso.example"],"start":"2026-12-21T00:00:00Z"}""", false)]
    [InlineData("""{"addresses":["alex@contoso.example"],"start":"2026-12-21T00:00:00Z","end":"2026-12-22T00:00:00Z","subject":"Review"}""", false)]
    [InlineData("""{"addresses":["alex@contoso.example"],"start":"2026-12-21T00:00:00Z","end":"2026-12-22T00:00:00Z","timeZone":"Pacific Standard Time"}""", false)]
    public void Free_busy_input_takes_addresses_and_a_window_only(string arguments, bool valid)
    {
        using var document = JsonDocument.Parse(arguments);
        var result = JsonSchemaValidation.Validate(ToolCatalog.Get(FreeBusy).InputSchema, document.RootElement);

        Assert.True(result.IsValid == valid, $"{arguments}: expected valid={valid}, got {result.Error}");
    }

    [Theory]
    [InlineData("""{"attendees":["alex@contoso.example"],"start":"2026-12-21T00:00:00Z","end":"2026-12-22T00:00:00Z"}""", true)]
    [InlineData("""{"attendees":["alex@contoso.example"],"start":"2026-12-21T00:00:00Z","end":"2026-12-22T00:00:00Z","duration_minutes":15,"max_suggestions":10}""", true)]
    [InlineData("""{"attendees":["alex@contoso.example"],"start":"2026-12-21T00:00:00Z","end":"2026-12-22T00:00:00Z","duration_minutes":14}""", false)]
    [InlineData("""{"attendees":["alex@contoso.example"],"start":"2026-12-21T00:00:00Z","end":"2026-12-22T00:00:00Z","duration_minutes":481}""", false)]
    [InlineData("""{"attendees":["alex@contoso.example"],"start":"2026-12-21T00:00:00Z","end":"2026-12-22T00:00:00Z","max_suggestions":0}""", false)]
    [InlineData("""{"attendees":["alex@contoso.example"],"start":"2026-12-21T00:00:00Z","end":"2026-12-22T00:00:00Z","max_suggestions":11}""", false)]
    [InlineData("""{"attendees":[],"start":"2026-12-21T00:00:00Z","end":"2026-12-22T00:00:00Z"}""", false)]
    [InlineData("""{"attendees":["alex@contoso.example"],"start":"2026-12-21T00:00:00Z","end":"2026-12-22T00:00:00Z","create_event":true}""", false)]
    [InlineData("""{"attendees":["alex@contoso.example"],"start":"2026-12-21T00:00:00Z","end":"2026-12-22T00:00:00Z","location":"Room 4"}""", false)]
    [InlineData("""{"attendees":["alex@contoso.example"],"start":"2026-12-21T00:00:00Z","end":"2026-12-22T00:00:00Z","subject":"Review"}""", false)]
    public void Suggestion_input_takes_attendees_a_window_and_bounded_duration_and_count_only(string arguments, bool valid)
    {
        using var document = JsonDocument.Parse(arguments);
        var result = JsonSchemaValidation.Validate(ToolCatalog.Get(Suggest).InputSchema, document.RootElement);

        Assert.True(result.IsValid == valid, $"{arguments}: expected valid={valid}, got {result.Error}");
    }

    [Fact]
    public void Free_busy_input_bounds_the_number_of_addresses_at_ten()
    {
        var eleven = string.Join(",", Enumerable.Range(0, 11).Select(i => $"\"user{i}@contoso.example\""));
        using var document = JsonDocument.Parse($$"""{"addresses":[{{eleven}}],"start":"2026-12-21T00:00:00Z","end":"2026-12-22T00:00:00Z"}""");

        Assert.False(JsonSchemaValidation.Validate(ToolCatalog.Get(FreeBusy).InputSchema, document.RootElement).IsValid);
    }

    [Fact]
    public void Free_busy_output_declares_availability_blocks_only_and_no_subject_location_or_body()
    {
        using var output = JsonDocument.Parse(ToolCatalog.Get(FreeBusy).OutputSchema!);
        var root = output.RootElement;
        Assert.Equal(new[] { "count", "schedules" }, root.GetProperty("required").EnumerateArray().Select(e => e.GetString()!).ToArray());

        var schedule = root.GetProperty("properties").GetProperty("schedules").GetProperty("items");
        Assert.Equal(
            new[] { "address", "availabilityView", "items", "itemsTruncated", "status" },
            PropertyNames(schedule.GetProperty("properties")));
        var block = schedule.GetProperty("properties").GetProperty("items").GetProperty("items");
        Assert.Equal(new[] { "end", "start", "status" }, PropertyNames(block.GetProperty("properties")));
        Assert.Equal(100, schedule.GetProperty("properties").GetProperty("items").GetProperty("maxItems").GetInt32());
    }

    [Fact]
    public void Suggestion_output_declares_times_confidence_and_availability_only()
    {
        using var output = JsonDocument.Parse(ToolCatalog.Get(Suggest).OutputSchema!);
        var root = output.RootElement;
        Assert.Equal(new[] { "count", "hasSuggestions", "suggestions" }, root.GetProperty("required").EnumerateArray().Select(e => e.GetString()!).ToArray());

        var suggestion = root.GetProperty("properties").GetProperty("suggestions").GetProperty("items");
        Assert.Equal(
            new[] { "attendeeAvailability", "confidence", "end", "order", "organizerAvailability", "start" },
            PropertyNames(suggestion.GetProperty("properties")));
        var attendee = suggestion.GetProperty("properties").GetProperty("attendeeAvailability").GetProperty("items");
        Assert.Equal(new[] { "address", "availability" }, PropertyNames(attendee.GetProperty("properties")));
    }

    [Fact]
    public void Sign_in_scope_requests_calendars_read_basic_only_when_free_busy_is_assigned_and_read_shared_only_for_suggestions()
    {
        var connection = Fixture([]).Connection;

        var none = Fixture([]);
        var withoutScheduling = DelegatedOAuthService.ComputeEffectivePermissions(none.Agent, none.Connection, none.Document);
        Assert.DoesNotContain("Calendars.Read.Shared", withoutScheduling);

        var freeBusy = Fixture([FreeBusy]);
        Assert.Contains("Calendars.ReadBasic", DelegatedOAuthService.ComputeEffectivePermissions(freeBusy.Agent, connection, freeBusy.Document));

        var suggest = Fixture([Suggest]);
        var suggestScopes = DelegatedOAuthService.ComputeEffectivePermissions(suggest.Agent, connection, suggest.Document);
        Assert.Contains("Calendars.Read.Shared", suggestScopes);
        Assert.DoesNotContain("Calendars.ReadBasic", suggestScopes);
    }

    [Fact]
    public void Readiness_marks_both_scheduling_tools_not_supported_on_application_connections_and_unknown_when_delegated()
    {
        var application = ToolReadinessPreflight.FromApplicationRoles(["Calendars.ReadBasic", "Calendars.Read.Shared"]);
        foreach (var name in new[] { FreeBusy, Suggest })
        {
            var entry = application.Single(e => e.Name == name);
            Assert.Equal(ToolReadinessPreflight.StatusNotSupported, entry.Status);
            Assert.Empty(entry.RequiredPermissions);
        }

        var delegated = ToolReadinessPreflight.Unverified(
            AuthenticationMode.OnBehalfOf,
            ToolReadinessPreflight.ReasonUserConsentNotVerifiable,
            "Consent is per user.");
        Assert.Equal(new[] { "Calendars.ReadBasic" }, delegated.Single(e => e.Name == FreeBusy).RequiredPermissions);
        Assert.Equal(new[] { "Calendars.Read.Shared" }, delegated.Single(e => e.Name == Suggest).RequiredPermissions);

        var synthetic = ToolReadinessPreflight.Synthetic(AuthenticationMode.MockDelegated);
        Assert.Equal(ToolReadinessPreflight.StatusSynthetic, synthetic.Single(e => e.Name == FreeBusy).Status);
        Assert.Equal(ToolReadinessPreflight.StatusSynthetic, synthetic.Single(e => e.Name == Suggest).Status);
    }

    private static string[] PropertyNames(JsonElement properties) =>
        properties.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();

    /// <summary>An agent assigned the given tools under a policy that would allow every catalog tool, so only assignment decides scope.</summary>
    private static (AgentEntity Agent, ConnectionEntity Connection, PolicyDocument Document) Fixture(IEnumerable<string> tools)
    {
        var connection = new ConnectionEntity
        {
            Id = "conn-free-busy-fixture",
            Name = "Free busy scope fixture",
            Provider = "graph",
            TenantId = "tenant-free-busy-fixture",
            ClientId = "client-free-busy-fixture",
            AuthenticationMode = AuthenticationMode.Delegated,
        };
        var agent = new AgentEntity
        {
            Id = "agt-free-busy-fixture",
            Name = "Free busy scope agent",
            ConnectionId = connection.Id,
            PolicyId = "pol-free-busy-fixture",
            AllowedToolsJson = JsonSerializer.Serialize(tools.Distinct(StringComparer.Ordinal).ToArray()),
            AllowedTenantsJson = JsonSerializer.Serialize(new[] { connection.TenantId }),
            KeyHash = "fixture-hash",
            KeyPrefix = "fixture",
        };
        var document = new PolicyDocument
        {
            SchemaVersion = 1,
            Description = "Scope fixture",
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
}
