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
/// AGW-GRAPH-006 and AGW-TMO-004. The three read-only lookup tools are declared with the narrowest
/// delegated permission that the Microsoft documentation names, have no application contract, and are
/// absent from every existing agent. These tests pin the catalog shape, the argument boundary, the
/// unchanged contract of the original eleven tools, and the per-agent sign-in scope computation.
/// </summary>
[Trait("Category", "Security")]
public sealed class LookupToolCatalogTests
{
    private const string FindPeople = "m365_find_people";
    private const string JoinedTeams = "m365_list_joined_teams";
    private const string TeamChannels = "m365_list_team_channels";

    private static readonly string[] LookupTools = [FindPeople, JoinedTeams, TeamChannels];
    private const string SharePointSearchTool = "m365_search_sharepoint_files";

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

    private static readonly Dictionary<string, string> LookupPermission = new(StringComparer.Ordinal)
    {
        [FindPeople] = "User.ReadBasic.All",
        [JoinedTeams] = "Team.ReadBasic.All",
        [TeamChannels] = "Channel.ReadBasic.All",
    };

    /// <summary>
    /// Snapshot of the original eleven tools as shipped before this change: delegated permissions,
    /// application permissions, and whether application mode is offered. Any drift here changes the
    /// consent or readiness contract of existing agents and must be a deliberate, reviewed change.
    /// </summary>
    private static readonly Dictionary<string, (string Delegated, string Application, bool AppMode)> OriginalContract = new(StringComparer.Ordinal)
    {
        ["m365_user_profile"] = ("User.Read", "", false),
        ["m365_search_files"] = ("Files.Read", "", false),
        ["m365_get_file_metadata"] = ("Files.Read", "Files.Read.All", true),
        ["m365_list_sites"] = ("Sites.Read.All", "Sites.Read.All", true),
        ["m365_get_site"] = ("Sites.Read.All", "Sites.Read.All", true),
        ["m365_list_drives"] = ("Files.Read", "Files.Read.All", true),
        ["m365_list_calendar_events"] = ("Calendars.ReadBasic", "", false),
        ["m365_list_mail_metadata"] = ("Mail.ReadBasic", "", false),
        ["m365_get_message_metadata"] = ("Mail.ReadBasic", "", false),
        ["m365_send_email"] = ("Mail.Send", "", false),
        ["m365_post_teams_message"] = ("ChannelMessage.Send", "", false),
    };

    [Fact]
    public void Catalog_adds_exactly_the_three_lookup_tools_and_the_sharepoint_search_to_the_original_eleven()
    {
        // AGW-GRAPH-004 adds m365_search_sharepoint_files; see SharePointFileSearchTests.
        // AGW-GRAPH-007 adds m365_list_planner_tasks; see PlannerTaskCatalogTests.
        // AGW-SPO-004 adds m365_list_sharepoint_lists and m365_list_sharepoint_list_items; see SharePointListCatalogTests.
        // AGW-TMO-005 adds m365_get_free_busy and m365_suggest_meeting_times; see FreeBusyCatalogTests.
        // AGW-TMO-006 adds m365_create_meeting; see MeetingCreateCatalogTests.
        // AGW-GRAPH-008 adds m365_create_planner_task; see PlannerTaskCreateCatalogTests.
        // AGW-GRAPH-009 adds m365_list_my_groups; see GroupMembershipCatalogTests.
        // AGW-SPO-005 adds m365_read_file_text, which is hidden unless file text is enabled; see FileTextToolTests.
        // AGW-SPO-006 adds m365_upload_text_file, which is hidden unless file upload is enabled; see FileUploadCatalogTests.
        // AGW-TMO-007 adds m365_read_mail_body, which is hidden unless mail body retrieval is enabled; see MailBodyCatalogTests.
        // AGW-WIQ-001 adds m365_workiq_ask and m365_workiq_retrieve, which are hidden unless the Work IQ flags are set; see WorkIqToolWiringTests.
        Assert.Equal(31, ToolCatalog.All.Count);
        foreach (var name in OriginalTools.Concat(LookupTools).Append(SharePointSearchTool))
        {
            Assert.True(ToolCatalog.TryGet(name, out _), $"{name} is missing from the catalog.");
        }
        // The 14 remaining tools include m365_upload_text_file (AGW-SPO-006), m365_read_mail_body (AGW-TMO-007) and the two Work IQ
        // tools (AGW-WIQ-001). All of them are hidden unless their settings are enabled.
        Assert.Equal(OriginalTools.Length + LookupTools.Length + 17, ToolCatalog.Names.Count);
    }

    [Fact]
    public void Original_eleven_tools_keep_their_delegated_application_and_mode_contract()
    {
        foreach (var (name, expected) in OriginalContract)
        {
            var tool = ToolCatalog.Get(name);
            Assert.Equal(expected.Delegated, string.Join(",", tool.RequiredDelegatedPermissions));
            Assert.Equal(expected.Application, string.Join(",", tool.RequiredApplicationPermissions));
            Assert.Equal(expected.AppMode, tool.SupportedAuthenticationModes.Contains(AuthenticationMode.Application));
        }
    }

    [Theory]
    [InlineData(FindPeople, "User.ReadBasic.All")]
    [InlineData(JoinedTeams, "Team.ReadBasic.All")]
    [InlineData(TeamChannels, "Channel.ReadBasic.All")]
    public void Each_lookup_tool_requests_exactly_one_delegated_permission_and_no_application_permission(string name, string permission)
    {
        var tool = ToolCatalog.Get(name);
        Assert.Equal(new[] { permission }, tool.RequiredDelegatedPermissions);
        Assert.Empty(tool.RequiredApplicationPermissions);
        Assert.Equal(permission, LookupPermission[name]);
        Assert.True(tool.SupportedAuthenticationModes.ToHashSet().SetEquals(DelegatedOnly));
        Assert.DoesNotContain(AuthenticationMode.Application, tool.SupportedAuthenticationModes);
    }

    [Theory]
    [InlineData(FindPeople)]
    [InlineData(JoinedTeams)]
    [InlineData(TeamChannels)]
    public void Lookup_tools_are_read_only_low_risk_internal_and_label_tenant_text_untrusted(string name)
    {
        var tool = ToolCatalog.Get(name);
        Assert.Equal(ToolOperation.Read, tool.Operation);
        Assert.Equal(ToolRisk.Low, tool.Risk);
        Assert.False(tool.RequiresApproval);
        Assert.Equal(DataSensitivity.Internal, tool.DataSensitivity);
        Assert.Equal(ToolContentTrust.UntrustedTenantContent, tool.ContentTrust);
        Assert.Equal(ToolCatalog.GraphProviderFamily, tool.Provider);
        Assert.True(tool.TimeoutSeconds is > 0 and <= 120);
    }

    [Fact]
    public void Lookup_tools_use_the_existing_rate_limit_categories_so_policy_validation_is_unchanged()
    {
        Assert.Equal("search", ToolCatalog.Get(FindPeople).RateLimitCategory);
        Assert.Equal("read", ToolCatalog.Get(JoinedTeams).RateLimitCategory);
        Assert.Equal("read", ToolCatalog.Get(TeamChannels).RateLimitCategory);
    }

    [Fact]
    public void Channel_listing_declares_team_id_as_the_resource_and_as_an_identifier_constraint()
    {
        var tool = ToolCatalog.Get(TeamChannels);
        Assert.Equal("team_id", tool.ResourceArgument);
        var expected = new[] { ("team_id", ToolConstraintType.Identifier, (string?)null) };
        Assert.Equal(expected, tool.Constraints.Select(d => (d.Argument, d.Type, d.EndArgument)).ToArray());
    }

    [Theory]
    [InlineData("""{"query":"Alex"}""", true)]
    [InlineData("""{"query":"Alex Wilber","top":25}""", true)]
    [InlineData("""{"query":"O'Brien-Smith.jr"}""", true)]
    [InlineData("""{"query":"Lena Kovács"}""", true)]
    [InlineData("""{"query":"x') or startswith(mail,'"}""", false)]
    [InlineData("""{"query":"a\"b"}""", false)]
    [InlineData("""{"query":"a\\b"}""", false)]
    [InlineData("""{"query":"a@b.example"}""", false)]
    [InlineData("""{"query":"a/../me"}""", false)]
    [InlineData("""{"query":"a$filter"}""", false)]
    [InlineData("""{"query":""}""", false)]
    [InlineData("""{"query":"x","top":26}""", false)]
    [InlineData("""{"query":"x","filter":"displayName eq 'x'"}""", false)]
    [InlineData("""{}""", false)]
    public void Find_people_schema_accepts_names_and_rejects_odata_and_path_syntax(string arguments, bool valid)
    {
        AssertSchema(FindPeople, arguments, valid);
    }

    [Theory]
    [InlineData("""{"team_id":"44444444-4444-4444-4444-444444444444"}""", true)]
    [InlineData("""{"team_id":"44444444-4444-4444-4444-444444444444","top":5,"cursor":"c"}""", true)]
    [InlineData("""{"team_id":"44444444-4444-4444-4444-444444444444/../../me"}""", false)]
    [InlineData("""{"team_id":"44444444-4444-4444-4444-444444444444?$top=1"}""", false)]
    [InlineData("""{"team_id":"x'y"}""", false)]
    [InlineData("""{"team_id":"19:general@thread.tacv2"}""", false)]
    [InlineData("""{"team_id":""}""", false)]
    [InlineData("""{}""", false)]
    public void Channel_listing_schema_accepts_team_identifiers_only(string arguments, bool valid)
    {
        AssertSchema(TeamChannels, arguments, valid);
    }

    [Theory]
    [InlineData("""{}""", true)]
    [InlineData("""{"top":25,"cursor":"c"}""", true)]
    [InlineData("""{"top":0}""", false)]
    [InlineData("""{"select":"id"}""", false)]
    public void Joined_teams_schema_takes_no_query_text(string arguments, bool valid)
    {
        AssertSchema(JoinedTeams, arguments, valid);
    }

    [Theory]
    [InlineData(FindPeople)]
    [InlineData(JoinedTeams)]
    [InlineData(TeamChannels)]
    public void Lookup_tools_declare_valid_strict_input_and_output_schemas(string name)
    {
        var tool = ToolCatalog.Get(name);
        using var input = JsonDocument.Parse(tool.InputSchema);
        Assert.False(input.RootElement.GetProperty("additionalProperties").GetBoolean());
        Assert.NotNull(tool.OutputSchema);
        using var output = JsonDocument.Parse(tool.OutputSchema!);
        Assert.Equal("object", output.RootElement.GetProperty("type").GetString());
        Assert.False(string.IsNullOrWhiteSpace(tool.ExampleArguments));
    }

    [Fact]
    public void Sign_in_scope_for_an_agent_with_only_the_original_tools_is_unchanged_and_excludes_lookup_scopes()
    {
        var (agent, connection, document) = Fixture(OriginalTools);

        var scopes = DelegatedOAuthService.ComputeEffectivePermissions(agent, connection, document);

        var expected = OriginalTools
            .SelectMany(name => ToolCatalog.Get(name).RequiredDelegatedPermissions)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(expected, scopes.OrderBy(p => p, StringComparer.Ordinal).ToArray());
        Assert.DoesNotContain("User.ReadBasic.All", scopes);
        Assert.DoesNotContain("Team.ReadBasic.All", scopes);
        Assert.DoesNotContain("Channel.ReadBasic.All", scopes);
    }

    [Theory]
    [InlineData(FindPeople, "User.ReadBasic.All")]
    [InlineData(JoinedTeams, "Team.ReadBasic.All")]
    [InlineData(TeamChannels, "Channel.ReadBasic.All")]
    public void Sign_in_scope_requests_only_the_scope_of_the_lookup_tool_an_agent_is_assigned(string name, string permission)
    {
        var (agent, connection, document) = Fixture([.. OriginalTools, name]);

        var scopes = DelegatedOAuthService.ComputeEffectivePermissions(agent, connection, document);

        Assert.Contains(permission, scopes);
        Assert.Equal(
            OriginalTools.SelectMany(t => ToolCatalog.Get(t).RequiredDelegatedPermissions).Append(permission).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
            scopes.Count);
    }

    [Fact]
    public void Readiness_marks_lookup_tools_not_supported_for_application_connections_and_unknown_for_delegated_ones()
    {
        var application = ToolReadinessPreflight.FromApplicationRoles(["User.ReadBasic.All", "Team.ReadBasic.All", "Channel.ReadBasic.All"]);
        foreach (var name in LookupTools)
        {
            var entry = application.Single(e => e.Name == name);
            Assert.Equal(ToolReadinessPreflight.StatusNotSupported, entry.Status);
            Assert.Empty(entry.RequiredPermissions);
        }

        var delegated = ToolReadinessPreflight.Unverified(
            AuthenticationMode.OnBehalfOf,
            ToolReadinessPreflight.ReasonUserConsentNotVerifiable,
            "Consent is per user.");
        foreach (var name in LookupTools)
        {
            var entry = delegated.Single(e => e.Name == name);
            Assert.Equal(ToolReadinessPreflight.StatusUnknown, entry.Status);
            Assert.Equal(new[] { LookupPermission[name] }, entry.RequiredPermissions);
        }

        var synthetic = ToolReadinessPreflight.Synthetic(AuthenticationMode.MockDelegated);
        foreach (var name in LookupTools)
        {
            Assert.Equal(ToolReadinessPreflight.StatusSynthetic, synthetic.Single(e => e.Name == name).Status);
        }
    }

    [Fact]
    public void Application_permission_union_used_for_readiness_display_is_unchanged_by_lookup_tools()
    {
        Assert.Equal(
            new[] { "Files.Read.All", "Sites.Read.All" },
            ToolReadinessPreflight.ApplicationPermissionsToRequest().OrderBy(p => p, StringComparer.Ordinal).ToArray());
    }

    private static void AssertSchema(string toolName, string arguments, bool valid)
    {
        var tool = ToolCatalog.Get(toolName);
        using var document = JsonDocument.Parse(arguments);
        var result = JsonSchemaValidation.Validate(tool.InputSchema, document.RootElement);
        Assert.True(result.IsValid == valid, $"{toolName} with {arguments}: expected valid={valid}, got {result.Error}");
    }

    /// <summary>An agent assigned the given tools under a policy that would allow every catalog tool, so only assignment decides scope.</summary>
    private static (AgentEntity Agent, ConnectionEntity Connection, PolicyDocument Document) Fixture(IEnumerable<string> tools)
    {
        var connection = new ConnectionEntity
        {
            Id = "conn-lookup-fixture",
            Name = "Lookup scope fixture",
            Provider = "graph",
            TenantId = "tenant-lookup-fixture",
            ClientId = "client-lookup-fixture",
            AuthenticationMode = AuthenticationMode.Delegated,
        };
        var agent = new AgentEntity
        {
            Id = "agt-lookup-fixture",
            Name = "Lookup scope agent",
            ConnectionId = connection.Id,
            PolicyId = "pol-lookup-fixture",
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
