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
/// AGW-TMO-006. <c>m365_create_meeting</c> creates a calendar event with attendees through <c>POST /me/events</c>.
/// The least privileged delegated permission is <c>Calendars.ReadWrite</c>, and there is no application contract.
/// Every execution needs a human approval, and Microsoft 365 sends an invitation to each attendee. These tests pin the
/// catalog shape, the argument boundary, the recipient constraint on attendees, the output fields, the per-agent sign-in
/// scope and the readiness states.
/// </summary>
[Trait("Category", "Security")]
public sealed class MeetingCreateCatalogTests
{
    private const string Meeting = "m365_create_meeting";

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
    public void Catalog_contains_the_meeting_tool_and_the_original_tools_are_still_present()
    {
        Assert.True(ToolCatalog.TryGet(Meeting, out _));
        foreach (var name in OriginalTools)
        {
            Assert.True(ToolCatalog.TryGet(name, out _), $"{name} is missing from the catalog.");
        }
    }

    [Fact]
    public void Meeting_tool_requests_only_calendars_readwrite_and_is_offered_only_in_delegated_modes()
    {
        var tool = ToolCatalog.Get(Meeting);

        Assert.Equal(new[] { "Calendars.ReadWrite" }, tool.RequiredDelegatedPermissions);
        Assert.Empty(tool.RequiredApplicationPermissions);
        Assert.True(tool.SupportedAuthenticationModes.ToHashSet().SetEquals(DelegatedOnly));
        Assert.DoesNotContain(AuthenticationMode.Application, tool.SupportedAuthenticationModes);
        Assert.False(tool.SupportsSitesSelected);
    }

    [Fact]
    public void Meeting_tool_is_a_high_risk_approval_gated_write_with_confidential_data_and_structured_trust()
    {
        var tool = ToolCatalog.Get(Meeting);

        Assert.Equal(ToolOperation.Write, tool.Operation);
        Assert.Equal(ToolRisk.High, tool.Risk);
        Assert.True(tool.RequiresApproval);
        Assert.Equal(DataSensitivity.Confidential, tool.DataSensitivity);
        Assert.Equal("write", tool.RateLimitCategory);
        Assert.Equal(ToolContentTrust.StructuredServiceMetadata, tool.ContentTrust);
        Assert.Equal(ToolCatalog.GraphProviderFamily, tool.Provider);
        Assert.True(tool.TimeoutSeconds is > 0 and <= 120);
    }

    [Fact]
    public void Meeting_tool_declares_attendees_as_its_only_recipient_constraint_and_no_resource_argument()
    {
        var tool = ToolCatalog.Get(Meeting);

        Assert.Null(tool.ResourceArgument);
        var constraint = Assert.Single(tool.Constraints);
        Assert.Equal("attendees", constraint.Argument);
        Assert.Equal(ToolConstraintType.Recipients, constraint.Type);
        Assert.Null(constraint.EndArgument);
    }

    [Theory]
    [InlineData("""{"subject":"Planning","attendees":["alex@contoso.example"],"start":"2027-01-10T09:00:00Z","end":"2027-01-10T09:30:00Z"}""", true)]
    [InlineData("""{"subject":"Planning","attendees":["alex@contoso.example"],"start":"2027-01-10T09:00:00+01:00","end":"2027-01-10T09:30:00+01:00","body_text":"Agenda in plain text."}""", true)]
    [InlineData("""{"subject":"Planning","attendees":[],"start":"2027-01-10T09:00:00Z","end":"2027-01-10T09:30:00Z"}""", false)]
    [InlineData("""{"subject":"Planning","attendees":["a@b.c","d@e.f","g@h.i","j@k.l","m@n.o","p@q.r","s@t.u","v@w.x","y@z.aa","bb@cc.dd","ee@ff.gg"],"start":"2027-01-10T09:00:00Z","end":"2027-01-10T09:30:00Z"}""", false)]
    [InlineData("""{"subject":"Planning","attendees":["not-an-address"],"start":"2027-01-10T09:00:00Z","end":"2027-01-10T09:30:00Z"}""", false)]
    [InlineData("""{"subject":"","attendees":["alex@contoso.example"],"start":"2027-01-10T09:00:00Z","end":"2027-01-10T09:30:00Z"}""", false)]
    [InlineData("""{"subject":"Planning","attendees":["alex@contoso.example"],"start":"2027-01-10T09:00:00Z"}""", false)]
    [InlineData("""{"subject":"Planning","attendees":["alex@contoso.example"],"start":"2027-01-10T09:00:00Z","end":"2027-01-10T09:30:00Z","body":{"contentType":"HTML","content":"<b>x</b>"}}""", false)]
    [InlineData("""{"subject":"Planning","attendees":["alex@contoso.example"],"start":"2027-01-10T09:00:00Z","end":"2027-01-10T09:30:00Z","location":"Room 1"}""", false)]
    [InlineData("""{"subject":"Planning","attendees":["alex@contoso.example"],"start":"2027-01-10T09:00:00Z","end":"2027-01-10T09:30:00Z","isOnlineMeeting":true}""", false)]
    [InlineData("""{"subject":"Planning","attendees":["alex@contoso.example"],"start":"2027-01-10T09:00:00Z","end":"2027-01-10T09:30:00Z","sendNotifications":false}""", false)]
    public void Meeting_input_is_bounded_and_refuses_html_location_online_and_unknown_fields(string arguments, bool valid)
    {
        using var document = JsonDocument.Parse(arguments);
        var result = JsonSchemaValidation.Validate(ToolCatalog.Get(Meeting).InputSchema, document.RootElement);

        Assert.True(result.IsValid == valid, $"{arguments}: expected valid={valid}, got {result.Error}");
    }

    [Fact]
    public void Meeting_output_declares_only_the_acceptance_event_identifier_and_submission_time()
    {
        var tool = ToolCatalog.Get(Meeting);
        using var output = JsonDocument.Parse(tool.OutputSchema!);
        var root = output.RootElement;

        Assert.Equal("object", root.GetProperty("type").GetString());
        Assert.Equal(new[] { "accepted", "submittedAt" }, root.GetProperty("required").EnumerateArray().Select(e => e.GetString()!).ToArray());
        var properties = root.GetProperty("properties").EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "accepted", "eventId", "submittedAt" }, properties);
    }

    [Fact]
    public void Sign_in_scope_for_an_agent_with_only_the_original_tools_does_not_request_calendars_readwrite()
    {
        var (agent, connection, document) = Fixture(OriginalTools);

        var scopes = DelegatedOAuthService.ComputeEffectivePermissions(agent, connection, document);

        Assert.DoesNotContain("Calendars.ReadWrite", scopes);
    }

    [Fact]
    public void Sign_in_scope_requests_calendars_readwrite_only_when_the_meeting_tool_is_assigned()
    {
        var (agent, connection, document) = Fixture([.. OriginalTools, Meeting]);

        var scopes = DelegatedOAuthService.ComputeEffectivePermissions(agent, connection, document);

        Assert.Contains("Calendars.ReadWrite", scopes);
        var withoutMeeting = DelegatedOAuthService.ComputeEffectivePermissions(Fixture(OriginalTools).Agent, connection, document);
        Assert.Equal(withoutMeeting.Count + 1, scopes.Count);
    }

    [Fact]
    public void Readiness_marks_the_meeting_tool_not_supported_on_application_connections_and_unknown_when_delegated()
    {
        var application = ToolReadinessPreflight.FromApplicationRoles(["Calendars.ReadWrite"]);
        var applicationEntry = application.Single(e => e.Name == Meeting);
        Assert.Equal(ToolReadinessPreflight.StatusNotSupported, applicationEntry.Status);
        Assert.Empty(applicationEntry.RequiredPermissions);

        var delegated = ToolReadinessPreflight.Unverified(
            AuthenticationMode.OnBehalfOf,
            ToolReadinessPreflight.ReasonUserConsentNotVerifiable,
            "Consent is per user.");
        var delegatedEntry = delegated.Single(e => e.Name == Meeting);
        Assert.Equal(ToolReadinessPreflight.StatusUnknown, delegatedEntry.Status);
        Assert.Equal(new[] { "Calendars.ReadWrite" }, delegatedEntry.RequiredPermissions);

        var synthetic = ToolReadinessPreflight.Synthetic(AuthenticationMode.MockDelegated);
        Assert.Equal(ToolReadinessPreflight.StatusSynthetic, synthetic.Single(e => e.Name == Meeting).Status);
    }

    /// <summary>An agent assigned the given tools under a policy that would allow every catalog tool, so only assignment decides scope.</summary>
    private static (AgentEntity Agent, ConnectionEntity Connection, PolicyDocument Document) Fixture(IEnumerable<string> tools)
    {
        var connection = new ConnectionEntity
        {
            Id = "conn-meeting-fixture",
            Name = "Meeting scope fixture",
            Provider = "graph",
            TenantId = "tenant-meeting-fixture",
            ClientId = "client-meeting-fixture",
            AuthenticationMode = AuthenticationMode.Delegated,
        };
        var agent = new AgentEntity
        {
            Id = "agt-meeting-fixture",
            Name = "Meeting scope agent",
            ConnectionId = connection.Id,
            PolicyId = "pol-meeting-fixture",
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
