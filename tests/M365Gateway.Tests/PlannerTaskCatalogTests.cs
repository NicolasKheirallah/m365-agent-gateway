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
/// AGW-GRAPH-007. <c>m365_list_planner_tasks</c> lists the Planner tasks assigned to the signed-in user through
/// <c>GET /me/planner/tasks</c>. Least privileged delegated permission is <c>Tasks.Read</c>; there is no application
/// contract. These tests pin the catalog shape, the argument boundary, the output fields, the per-agent sign-in scope
/// and the readiness states.
/// </summary>
[Trait("Category", "Security")]
public sealed class PlannerTaskCatalogTests
{
    private const string Planner = "m365_list_planner_tasks";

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
    public void Catalog_contains_the_planner_tool_and_the_original_tools_are_still_present()
    {
        Assert.True(ToolCatalog.TryGet(Planner, out _));
        foreach (var name in OriginalTools)
        {
            Assert.True(ToolCatalog.TryGet(name, out _), $"{name} is missing from the catalog.");
        }
    }

    [Fact]
    public void Planner_tool_requests_only_tasks_read_and_is_offered_only_in_delegated_modes()
    {
        var tool = ToolCatalog.Get(Planner);

        Assert.Equal(new[] { "Tasks.Read" }, tool.RequiredDelegatedPermissions);
        Assert.Empty(tool.RequiredApplicationPermissions);
        Assert.True(tool.SupportedAuthenticationModes.ToHashSet().SetEquals(DelegatedOnly));
        Assert.DoesNotContain(AuthenticationMode.Application, tool.SupportedAuthenticationModes);
        Assert.False(tool.SupportsSitesSelected);
    }

    [Fact]
    public void Planner_tool_is_read_only_medium_risk_confidential_and_labels_task_text_untrusted()
    {
        var tool = ToolCatalog.Get(Planner);

        Assert.Equal(ToolOperation.Read, tool.Operation);
        Assert.Equal(ToolRisk.Medium, tool.Risk);
        Assert.False(tool.RequiresApproval);
        Assert.Equal(DataSensitivity.Confidential, tool.DataSensitivity);
        Assert.Equal("read", tool.RateLimitCategory);
        Assert.Equal(ToolContentTrust.UntrustedTenantContent, tool.ContentTrust);
        Assert.Equal(ToolCatalog.GraphProviderFamily, tool.Provider);
        Assert.True(tool.TimeoutSeconds is > 0 and <= 120);
    }

    [Fact]
    public void Planner_tool_declares_no_resource_or_constraint_argument()
    {
        var tool = ToolCatalog.Get(Planner);

        Assert.Null(tool.ResourceArgument);
        Assert.Empty(tool.Constraints);
    }

    [Theory]
    [InlineData("{}", true)]
    [InlineData("""{"top":25,"cursor":"c"}""", true)]
    [InlineData("""{"top":0}""", false)]
    [InlineData("""{"top":26}""", false)]
    [InlineData("""{"top":"5"}""", false)]
    [InlineData("""{"filter":"status eq 'completed'"}""", false)]
    [InlineData("""{"select":"id"}""", false)]
    [InlineData("""{"plan_id":"plan-1"}""", false)]
    public void Planner_tool_input_takes_paging_only_and_refuses_query_or_selection_arguments(string arguments, bool valid)
    {
        using var document = JsonDocument.Parse(arguments);
        var result = JsonSchemaValidation.Validate(ToolCatalog.Get(Planner).InputSchema, document.RootElement);

        Assert.True(result.IsValid == valid, $"{arguments}: expected valid={valid}, got {result.Error}");
    }

    [Fact]
    public void Planner_tool_output_declares_only_identifiers_titles_progress_and_dates()
    {
        var tool = ToolCatalog.Get(Planner);
        using var output = JsonDocument.Parse(tool.OutputSchema!);
        var root = output.RootElement;

        Assert.Equal("object", root.GetProperty("type").GetString());
        Assert.Equal(new[] { "count", "tasks" }, root.GetProperty("required").EnumerateArray().Select(e => e.GetString()!).ToArray());
        var taskProperties = root.GetProperty("properties").GetProperty("tasks").GetProperty("items").GetProperty("properties")
            .EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Assert.Equal(
            new[] { "bucketId", "completedDateTime", "createdDateTime", "dueDateTime", "hasDescription", "id", "percentComplete", "planId", "priority", "startDateTime", "title" },
            taskProperties);
        Assert.DoesNotContain("description", taskProperties);
        Assert.DoesNotContain("assignments", taskProperties);
        Assert.DoesNotContain("details", taskProperties);
    }

    [Fact]
    public void Sign_in_scope_for_an_agent_with_only_the_original_tools_does_not_request_tasks_read()
    {
        var (agent, connection, document) = Fixture(OriginalTools);

        var scopes = DelegatedOAuthService.ComputeEffectivePermissions(agent, connection, document);

        Assert.DoesNotContain("Tasks.Read", scopes);
    }

    [Fact]
    public void Sign_in_scope_requests_tasks_read_only_when_the_planner_tool_is_assigned()
    {
        var (agent, connection, document) = Fixture([.. OriginalTools, Planner]);

        var scopes = DelegatedOAuthService.ComputeEffectivePermissions(agent, connection, document);

        Assert.Contains("Tasks.Read", scopes);
        var withoutPlanner = DelegatedOAuthService.ComputeEffectivePermissions(Fixture(OriginalTools).Agent, connection, document);
        Assert.Equal(withoutPlanner.Count + 1, scopes.Count);
    }

    [Fact]
    public void Readiness_marks_the_planner_tool_not_supported_on_application_connections_and_unknown_when_delegated()
    {
        var application = ToolReadinessPreflight.FromApplicationRoles(["Tasks.Read.All"]);
        var applicationEntry = application.Single(e => e.Name == Planner);
        Assert.Equal(ToolReadinessPreflight.StatusNotSupported, applicationEntry.Status);
        Assert.Empty(applicationEntry.RequiredPermissions);

        var delegated = ToolReadinessPreflight.Unverified(
            AuthenticationMode.OnBehalfOf,
            ToolReadinessPreflight.ReasonUserConsentNotVerifiable,
            "Consent is per user.");
        var delegatedEntry = delegated.Single(e => e.Name == Planner);
        Assert.Equal(ToolReadinessPreflight.StatusUnknown, delegatedEntry.Status);
        Assert.Equal(new[] { "Tasks.Read" }, delegatedEntry.RequiredPermissions);

        var synthetic = ToolReadinessPreflight.Synthetic(AuthenticationMode.MockDelegated);
        Assert.Equal(ToolReadinessPreflight.StatusSynthetic, synthetic.Single(e => e.Name == Planner).Status);
    }

    /// <summary>An agent assigned the given tools under a policy that would allow every catalog tool, so only assignment decides scope.</summary>
    private static (AgentEntity Agent, ConnectionEntity Connection, PolicyDocument Document) Fixture(IEnumerable<string> tools)
    {
        var connection = new ConnectionEntity
        {
            Id = "conn-planner-fixture",
            Name = "Planner scope fixture",
            Provider = "graph",
            TenantId = "tenant-planner-fixture",
            ClientId = "client-planner-fixture",
            AuthenticationMode = AuthenticationMode.Delegated,
        };
        var agent = new AgentEntity
        {
            Id = "agt-planner-fixture",
            Name = "Planner scope agent",
            ConnectionId = connection.Id,
            PolicyId = "pol-planner-fixture",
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
