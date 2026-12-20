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
/// AGW-GRAPH-008. <c>m365_create_planner_task</c> creates a Planner task in an existing plan through <c>POST /planner/tasks</c>.
/// The least privileged delegated permission is <c>Tasks.ReadWrite</c>, and there is no application contract. Every
/// execution needs a human approval. The task is created unassigned, so no assignment notifies anyone. These tests pin the
/// catalog shape, the argument boundary, the plan identifier constraint, the output fields, the per-agent sign-in scope
/// and the readiness states.
/// </summary>
[Trait("Category", "Security")]
public sealed class PlannerTaskCreateCatalogTests
{
    private const string Create = "m365_create_planner_task";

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
    public void Catalog_contains_the_create_tool_and_the_original_tools_are_still_present()
    {
        Assert.True(ToolCatalog.TryGet(Create, out _));
        foreach (var name in OriginalTools)
        {
            Assert.True(ToolCatalog.TryGet(name, out _), $"{name} is missing from the catalog.");
        }
    }

    [Fact]
    public void Create_tool_requests_only_tasks_readwrite_and_is_offered_only_in_delegated_modes()
    {
        var tool = ToolCatalog.Get(Create);

        Assert.Equal(new[] { "Tasks.ReadWrite" }, tool.RequiredDelegatedPermissions);
        Assert.Empty(tool.RequiredApplicationPermissions);
        Assert.True(tool.SupportedAuthenticationModes.ToHashSet().SetEquals(DelegatedOnly));
        Assert.DoesNotContain(AuthenticationMode.Application, tool.SupportedAuthenticationModes);
        Assert.False(tool.SupportsSitesSelected);
    }

    [Fact]
    public void Create_tool_is_a_medium_risk_approval_gated_write_with_confidential_data_and_structured_trust()
    {
        var tool = ToolCatalog.Get(Create);

        Assert.Equal(ToolOperation.Write, tool.Operation);
        Assert.Equal(ToolRisk.Medium, tool.Risk);
        Assert.True(tool.RequiresApproval);
        Assert.Equal(DataSensitivity.Confidential, tool.DataSensitivity);
        Assert.Equal("write", tool.RateLimitCategory);
        Assert.Equal(ToolContentTrust.StructuredServiceMetadata, tool.ContentTrust);
        Assert.Equal(ToolCatalog.GraphProviderFamily, tool.Provider);
        Assert.True(tool.TimeoutSeconds is > 0 and <= 120);
    }

    [Fact]
    public void Create_tool_treats_the_plan_as_its_resource_and_constrains_only_the_plan_identifier()
    {
        var tool = ToolCatalog.Get(Create);

        Assert.Equal("plan_id", tool.ResourceArgument);
        var constraint = Assert.Single(tool.Constraints);
        Assert.Equal("plan_id", constraint.Argument);
        Assert.Equal(ToolConstraintType.Identifier, constraint.Type);
        Assert.Null(constraint.EndArgument);
    }

    [Theory]
    [InlineData("""{"plan_id":"xqQg5FS2LkCp935s-FIFm2QAFkHM","title":"Draft client list"}""", true)]
    [InlineData("""{"plan_id":"plan-1","bucket_id":"bucket-1","title":"Draft","due_date":"2027-01-30T17:00:00Z"}""", true)]
    [InlineData("""{"plan_id":"plan-1","title":""}""", false)]
    [InlineData("""{"plan_id":"plan-1"}""", false)]
    [InlineData("""{"title":"Draft"}""", false)]
    [InlineData("""{"plan_id":".","title":"Draft"}""", false)]
    [InlineData("""{"plan_id":"..","title":"Draft"}""", false)]
    [InlineData("""{"plan_id":"plan-1/../other","title":"Draft"}""", false)]
    [InlineData("""{"plan_id":"plan 1","title":"Draft"}""", false)]
    [InlineData("""{"plan_id":"plan-1","bucket_id":"bucket/1","title":"Draft"}""", false)]
    [InlineData("""{"plan_id":"plan-1","title":"Draft","assignments":{"user-1":{}}}""", false)]
    [InlineData("""{"plan_id":"plan-1","title":"Draft","description":"Long text"}""", false)]
    [InlineData("""{"plan_id":"plan-1","title":"Draft","checklist":[]}""", false)]
    [InlineData("""{"plan_id":"plan-1","title":"Draft","priority":1}""", false)]
    [InlineData("""{"plan_id":"plan-1","title":"Draft","percentComplete":100}""", false)]
    public void Create_tool_input_is_bounded_and_refuses_assignments_details_and_path_like_identifiers(string arguments, bool valid)
    {
        using var document = JsonDocument.Parse(arguments);
        var result = JsonSchemaValidation.Validate(ToolCatalog.Get(Create).InputSchema, document.RootElement);

        Assert.True(result.IsValid == valid, $"{arguments}: expected valid={valid}, got {result.Error}");
    }

    [Fact]
    public void Create_tool_output_declares_only_the_acceptance_task_identifier_and_submission_time()
    {
        var tool = ToolCatalog.Get(Create);
        using var output = JsonDocument.Parse(tool.OutputSchema!);
        var root = output.RootElement;

        Assert.Equal("object", root.GetProperty("type").GetString());
        Assert.Equal(new[] { "accepted", "submittedAt" }, root.GetProperty("required").EnumerateArray().Select(e => e.GetString()!).ToArray());
        var properties = root.GetProperty("properties").EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "accepted", "submittedAt", "taskId" }, properties);
    }

    [Fact]
    public void Sign_in_scope_for_an_agent_with_only_the_original_tools_does_not_request_tasks_readwrite()
    {
        var (agent, connection, document) = Fixture(OriginalTools);

        var scopes = DelegatedOAuthService.ComputeEffectivePermissions(agent, connection, document);

        Assert.DoesNotContain("Tasks.ReadWrite", scopes);
    }

    [Fact]
    public void Sign_in_scope_requests_tasks_readwrite_only_when_the_create_tool_is_assigned()
    {
        var (agent, connection, document) = Fixture([.. OriginalTools, Create]);

        var scopes = DelegatedOAuthService.ComputeEffectivePermissions(agent, connection, document);

        Assert.Contains("Tasks.ReadWrite", scopes);
        var withoutCreate = DelegatedOAuthService.ComputeEffectivePermissions(Fixture(OriginalTools).Agent, connection, document);
        Assert.Equal(withoutCreate.Count + 1, scopes.Count);
    }

    [Fact]
    public void Readiness_marks_the_create_tool_not_supported_on_application_connections_and_unknown_when_delegated()
    {
        var application = ToolReadinessPreflight.FromApplicationRoles(["Tasks.ReadWrite.All"]);
        var applicationEntry = application.Single(e => e.Name == Create);
        Assert.Equal(ToolReadinessPreflight.StatusNotSupported, applicationEntry.Status);
        Assert.Empty(applicationEntry.RequiredPermissions);

        var delegated = ToolReadinessPreflight.Unverified(
            AuthenticationMode.OnBehalfOf,
            ToolReadinessPreflight.ReasonUserConsentNotVerifiable,
            "Consent is per user.");
        var delegatedEntry = delegated.Single(e => e.Name == Create);
        Assert.Equal(ToolReadinessPreflight.StatusUnknown, delegatedEntry.Status);
        Assert.Equal(new[] { "Tasks.ReadWrite" }, delegatedEntry.RequiredPermissions);

        var synthetic = ToolReadinessPreflight.Synthetic(AuthenticationMode.MockDelegated);
        Assert.Equal(ToolReadinessPreflight.StatusSynthetic, synthetic.Single(e => e.Name == Create).Status);
    }

    /// <summary>An agent assigned the given tools under a policy that would allow every catalog tool, so only assignment decides scope.</summary>
    private static (AgentEntity Agent, ConnectionEntity Connection, PolicyDocument Document) Fixture(IEnumerable<string> tools)
    {
        var connection = new ConnectionEntity
        {
            Id = "conn-task-create-fixture",
            Name = "Planner create scope fixture",
            Provider = "graph",
            TenantId = "tenant-task-create-fixture",
            ClientId = "client-task-create-fixture",
            AuthenticationMode = AuthenticationMode.Delegated,
        };
        var agent = new AgentEntity
        {
            Id = "agt-task-create-fixture",
            Name = "Planner create scope agent",
            ConnectionId = connection.Id,
            PolicyId = "pol-task-create-fixture",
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
