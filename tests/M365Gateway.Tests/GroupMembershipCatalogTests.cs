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
/// AGW-GRAPH-009. <c>m365_list_my_groups</c> lists the groups the signed-in user is a direct member of, through
/// <c>GET /me/memberOf</c>. It is a read with no approval. Its delegated permission is <c>GroupMember.Read.All</c>, which
/// the gateway requests only when an administrator assigns the tool. There is no application contract, and the tool takes
/// no argument that names another user. These tests pin the catalog shape, the input boundary, the output fields, the
/// per-agent sign-in scope and the readiness states.
/// </summary>
[Trait("Category", "Security")]
public sealed class GroupMembershipCatalogTests
{
    private const string ListGroups = "m365_list_my_groups";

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
    public void Catalog_contains_the_group_tool_and_the_original_tools_are_still_present()
    {
        Assert.True(ToolCatalog.TryGet(ListGroups, out _));
        foreach (var name in OriginalTools)
        {
            Assert.True(ToolCatalog.TryGet(name, out _), $"{name} is missing from the catalog.");
        }
    }

    [Fact]
    public void Group_tool_requests_only_group_member_read_all_and_is_offered_only_in_delegated_modes()
    {
        var tool = ToolCatalog.Get(ListGroups);

        Assert.Equal(new[] { "GroupMember.Read.All" }, tool.RequiredDelegatedPermissions);
        Assert.Empty(tool.RequiredApplicationPermissions);
        Assert.True(tool.SupportedAuthenticationModes.ToHashSet().SetEquals(DelegatedOnly));
        Assert.DoesNotContain(AuthenticationMode.Application, tool.SupportedAuthenticationModes);
    }

    [Fact]
    public void Group_tool_is_a_read_with_no_approval_medium_risk_confidential_data_and_untrusted_tenant_content()
    {
        var tool = ToolCatalog.Get(ListGroups);

        Assert.Equal(ToolOperation.Read, tool.Operation);
        Assert.Equal(ToolRisk.Medium, tool.Risk);
        Assert.False(tool.RequiresApproval);
        Assert.Equal(DataSensitivity.Confidential, tool.DataSensitivity);
        Assert.Equal("read", tool.RateLimitCategory);
        Assert.Equal(ToolContentTrust.UntrustedTenantContent, tool.ContentTrust);
        Assert.Equal(ToolCatalog.GraphProviderFamily, tool.Provider);
        Assert.Empty(tool.Constraints);
        Assert.Null(tool.ResourceArgument);
    }

    [Theory]
    [InlineData("{}", true)]
    [InlineData("""{"top":1}""", true)]
    [InlineData("""{"top":25}""", true)]
    [InlineData("""{"cursor":"sealed-cursor-value","top":10}""", true)]
    [InlineData("""{"top":0}""", false)]
    [InlineData("""{"top":26}""", false)]
    [InlineData("""{"top":1.5}""", false)]
    [InlineData("""{"cursor":""}""", false)]
    [InlineData("""{"user_id":"another-user"}""", false)]
    [InlineData("""{"group_id":"group-1"}""", false)]
    public void Group_tool_input_is_bounded_and_takes_no_argument_that_names_another_user(string arguments, bool valid)
    {
        using var document = JsonDocument.Parse(arguments);
        var result = JsonSchemaValidation.Validate(ToolCatalog.Get(ListGroups).InputSchema, document.RootElement);

        Assert.True(result.IsValid == valid, $"{arguments}: expected valid={valid}, got {result.Error}");
    }

    [Fact]
    public void Group_tool_output_declares_paged_groups_with_nullable_names_and_no_other_fields()
    {
        var tool = ToolCatalog.Get(ListGroups);
        using var output = JsonDocument.Parse(tool.OutputSchema!);
        var root = output.RootElement;

        Assert.Equal("object", root.GetProperty("type").GetString());
        Assert.Equal(new[] { "count", "groups" }, root.GetProperty("required").EnumerateArray().Select(e => e.GetString()!).ToArray());
        var properties = root.GetProperty("properties").EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "count", "groups", "hasMore", "nextCursor" }, properties);

        var group = root.GetProperty("properties").GetProperty("groups").GetProperty("items");
        Assert.Equal(new[] { "id" }, group.GetProperty("required").EnumerateArray().Select(e => e.GetString()!).ToArray());
        var groupProperties = group.GetProperty("properties").EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "displayName", "id", "mailEnabled", "securityEnabled" }, groupProperties);
    }

    [Fact]
    public void Sign_in_scope_for_an_agent_with_only_the_original_tools_does_not_request_group_member_read_all()
    {
        var (agent, connection, document) = Fixture(OriginalTools);

        var scopes = DelegatedOAuthService.ComputeEffectivePermissions(agent, connection, document);

        Assert.DoesNotContain("GroupMember.Read.All", scopes);
    }

    [Fact]
    public void Sign_in_scope_requests_group_member_read_all_only_when_the_group_tool_is_assigned()
    {
        var (agent, connection, document) = Fixture([.. OriginalTools, ListGroups]);

        var scopes = DelegatedOAuthService.ComputeEffectivePermissions(agent, connection, document);

        Assert.Contains("GroupMember.Read.All", scopes);
        var withoutGroups = DelegatedOAuthService.ComputeEffectivePermissions(Fixture(OriginalTools).Agent, connection, document);
        Assert.Equal(withoutGroups.Count + 1, scopes.Count);
    }

    [Fact]
    public void Readiness_marks_the_group_tool_not_supported_on_application_connections_and_unknown_when_delegated()
    {
        var application = ToolReadinessPreflight.FromApplicationRoles(["GroupMember.Read.All"]);
        var applicationEntry = application.Single(e => e.Name == ListGroups);
        Assert.Equal(ToolReadinessPreflight.StatusNotSupported, applicationEntry.Status);
        Assert.Empty(applicationEntry.RequiredPermissions);

        var delegated = ToolReadinessPreflight.Unverified(
            AuthenticationMode.OnBehalfOf,
            ToolReadinessPreflight.ReasonUserConsentNotVerifiable,
            "Consent is per user.");
        var delegatedEntry = delegated.Single(e => e.Name == ListGroups);
        Assert.Equal(ToolReadinessPreflight.StatusUnknown, delegatedEntry.Status);
        Assert.Equal(new[] { "GroupMember.Read.All" }, delegatedEntry.RequiredPermissions);

        var synthetic = ToolReadinessPreflight.Synthetic(AuthenticationMode.MockDelegated);
        Assert.Equal(ToolReadinessPreflight.StatusSynthetic, synthetic.Single(e => e.Name == ListGroups).Status);
    }

    /// <summary>An agent assigned the given tools under a policy that would allow every catalog tool, so only assignment decides scope.</summary>
    private static (AgentEntity Agent, ConnectionEntity Connection, PolicyDocument Document) Fixture(IEnumerable<string> tools)
    {
        var connection = new ConnectionEntity
        {
            Id = "conn-group-fixture",
            Name = "Group membership scope fixture",
            Provider = "graph",
            TenantId = "tenant-group-fixture",
            ClientId = "client-group-fixture",
            AuthenticationMode = AuthenticationMode.Delegated,
        };
        var agent = new AgentEntity
        {
            Id = "agt-group-fixture",
            Name = "Group membership scope agent",
            ConnectionId = connection.Id,
            PolicyId = "pol-group-fixture",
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
