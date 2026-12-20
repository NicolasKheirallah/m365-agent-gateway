using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Policy;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Admin;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Dev;
using M365Gateway.Infrastructure.Security;
using M365Gateway.Infrastructure.Tools;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// AGW-ADM-005 and AGW-AGT-010. GET /api/admin/agents/{id}/effective-access lists every catalog tool for one agent with
/// its assignment, the policy decision on example arguments, whether a call needs approval, permission readiness that is
/// never "ready" without a consent read, and the single blocking reason. It is read-only: no provider call, no token
/// acquisition, no write.
/// </summary>
[Trait("Category", "Security")]
public sealed class AgentEffectiveAccessTests : IDisposable
{
    private const string TokenFixture = "app-fixture-access-token-never-returned";
    private const string SecretFixture = "fixture-only-not-a-real-secret";

    private readonly TestSigningAuthority _authority = new();
    private readonly TestEntraConfigurationSource _configSource;
    private readonly RecordingApplicationTokenProvider _app = new();
    private readonly TestGatewayFactory _factory;

    public AgentEffectiveAccessTests()
    {
        _configSource = new TestEntraConfigurationSource(_authority);
        _factory = new TestGatewayFactory(services =>
        {
            services.RemoveAll<IEntraConfigurationSource>();
            services.AddSingleton<IEntraConfigurationSource>(_configSource);
            services.RemoveAll<IApplicationTokenProvider>();
            services.AddSingleton<IApplicationTokenProvider>(_app);
        }, new Dictionary<string, string?>
        {
            ["Gateway:Entra:AllowedTenants:0"] = ToolCatalog.MockTenantId,
        });
        _factory.Clock.Set(DateTimeOffset.UtcNow);
    }

    public void Dispose()
    {
        _factory.Dispose();
        _authority.Dispose();
    }

    private HttpClient ClientWith(string role)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            _authority.CreateToken(ToolCatalog.MockTenantId, TestGatewayFactory.TestAudience, TestGatewayFactory.TestClientId, roles: [role]));
        return client;
    }

    private async Task<JsonDocument> GetEffectiveAccessAsync(HttpClient client, string agentId)
    {
        using var response = await client.GetAsync($"/api/admin/agents/{agentId}/effective-access");
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, text);
        Assert.DoesNotContain(TokenFixture, text, StringComparison.Ordinal);
        Assert.DoesNotContain(SecretFixture, text, StringComparison.Ordinal);
        return JsonDocument.Parse(text);
    }

    private static Dictionary<string, JsonElement> ToolsByName(JsonElement root)
    {
        return root.GetProperty("tools").EnumerateArray()
            .ToDictionary(entry => entry.GetProperty("name").GetString()!, StringComparer.Ordinal);
    }

    private static string[] AssignedToolsOf(JsonElement agent) =>
        agent.GetProperty("allowedTools").EnumerateArray().Select(item => item.GetString()!).ToArray();

    private async Task<JsonElement> AgentRecordAsync(HttpClient admin, string agentId)
    {
        using var response = await admin.GetAsync($"/api/admin/agents/{agentId}");
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, text);
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private async Task<string> CreateGraphConnectionAsync(HttpClient admin, string authenticationMode)
    {
        using var response = await admin.PostAsJsonAsync("/api/admin/connections", new
        {
            name = $"Effective access {authenticationMode} {Guid.NewGuid():N}",
            description = "AGW-ADM-005 fixture; no live tenant.",
            provider = "graph",
            tenantId = Guid.NewGuid().ToString(),
            tenantName = "Effective access fixture tenant",
            clientId = Guid.NewGuid().ToString(),
            authenticationMode,
        });
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, text);
        using var created = JsonDocument.Parse(text);
        var connectionId = created.RootElement.GetProperty("id").GetString()!;
        var configuration = (IConfigurationRoot)_factory.Services.GetRequiredService<IConfiguration>();
        configuration[$"Gateway:ConnectionCredentials:{connectionId}:ClientSecret"] = SecretFixture;
        return connectionId;
    }

    private static JsonElement ExampleArgumentsOf(ToolDefinition tool) =>
        JsonSerializer.Deserialize<JsonElement>(tool.ExampleArguments ?? "{}");

    [Fact]
    public async Task Every_catalog_tool_appears_once_with_assignment_policy_approval_permission_and_one_blocker()
    {
        using var admin = _factory.CreateAdminClient();
        using var document = await GetEffectiveAccessAsync(admin, DevDataSeeder.StandardAgentId);
        var root = document.RootElement;
        var agent = await AgentRecordAsync(admin, DevDataSeeder.StandardAgentId);
        var assigned = AssignedToolsOf(agent);

        Assert.Equal(DevDataSeeder.StandardAgentId, root.GetProperty("agent").GetProperty("id").GetString());
        Assert.Equal("example_arguments", root.GetProperty("basis").GetString());
        Assert.Equal(
            ToolCatalog.Names.OrderBy(name => name, StringComparer.Ordinal),
            root.GetProperty("tools").EnumerateArray().Select(item => item.GetProperty("name").GetString()!).OrderBy(name => name, StringComparer.Ordinal));

        var tools = ToolsByName(root);
        foreach (var tool in ToolCatalog.All)
        {
            var entry = tools[tool.Name];
            Assert.Equal(assigned.Contains(tool.Name), entry.GetProperty("assigned").GetBoolean());
            Assert.True(entry.TryGetProperty("policy", out var policy), tool.Name);
            Assert.True(policy.TryGetProperty("allowed", out _), tool.Name);
            Assert.True(policy.TryGetProperty("reasonCode", out _), tool.Name);
            Assert.True(policy.TryGetProperty("argumentDependent", out _), tool.Name);
            Assert.True(entry.TryGetProperty("requiresApproval", out _), tool.Name);
            Assert.True(entry.TryGetProperty("permission", out _), tool.Name);
            Assert.True(entry.TryGetProperty("blockingReason", out _), tool.Name);
        }

        // Writes and tools flagged for approval always need a human approval when they are allowed.
        Assert.True(tools["m365_send_email"].GetProperty("requiresApproval").GetBoolean());
        Assert.False(tools["m365_user_profile"].GetProperty("requiresApproval").GetBoolean());
    }

    [Fact]
    public async Task Synthetic_connection_reports_permissions_as_synthetic_or_not_supported_and_never_ready()
    {
        using var admin = _factory.CreateAdminClient();
        using var document = await GetEffectiveAccessAsync(admin, DevDataSeeder.ReadOnlyAgentId);
        var tools = ToolsByName(document.RootElement);
        foreach (var tool in ToolCatalog.All)
        {
            var status = tools[tool.Name].GetProperty("permission").GetProperty("status").GetString();
            var supported = tool.SupportedAuthenticationModes.Contains(AuthenticationMode.MockDelegated);
            Assert.Equal(supported ? "synthetic" : "not_supported", status);
            Assert.NotEqual("ready", status);
        }
    }

    [Fact]
    public async Task Blocking_reason_and_policy_decision_agree_with_the_policy_simulation_for_every_tool()
    {
        using var admin = _factory.CreateAdminClient();
        foreach (var agentId in new[] { DevDataSeeder.StandardAgentId, DevDataSeeder.ReadOnlyAgentId })
        {
            using var document = await GetEffectiveAccessAsync(admin, agentId);
            var tools = ToolsByName(document.RootElement);
            var assigned = AssignedToolsOf(await AgentRecordAsync(admin, agentId));

            foreach (var tool in ToolCatalog.All)
            {
                using var simulation = await admin.PostAsJsonAsync("/api/admin/policies/simulate", new
                {
                    agentId,
                    tool = tool.Name,
                    arguments = ExampleArgumentsOf(tool),
                });
                var simulationText = await simulation.Content.ReadAsStringAsync();
                Assert.True(simulation.StatusCode == HttpStatusCode.OK, simulationText);
                using var sim = JsonDocument.Parse(simulationText);
                var entry = tools[tool.Name];
                var blocking = entry.GetProperty("blockingReason");

                if (assigned.Contains(tool.Name))
                {
                    Assert.Equal(sim.RootElement.GetProperty("allowed").GetBoolean(), entry.GetProperty("policy").GetProperty("allowed").GetBoolean());
                    Assert.Equal(sim.RootElement.GetProperty("outcome").GetString(), entry.GetProperty("policy").GetProperty("outcome").GetString());
                }

                if (sim.RootElement.GetProperty("allowed").GetBoolean())
                {
                    Assert.Equal(JsonValueKind.Null, blocking.ValueKind);
                }
                else
                {
                    // An unassigned tool is blocked by the assignment check, which the simulation reports as its own code.
                    Assert.Equal(sim.RootElement.GetProperty("reasonCode").GetString(), blocking.GetProperty("code").GetString());
                }
            }
        }
    }

    [Fact]
    public async Task Unassigned_tool_is_blocked_by_its_assignment_and_still_shows_the_policy_decision()
    {
        using var admin = _factory.CreateAdminClient();
        using var document = await GetEffectiveAccessAsync(admin, DevDataSeeder.ReadOnlyAgentId);
        var tools = ToolsByName(document.RootElement);
        var assigned = AssignedToolsOf(await AgentRecordAsync(admin, DevDataSeeder.ReadOnlyAgentId));
        var unassigned = ToolCatalog.All.First(tool => !assigned.Contains(tool.Name));

        var entry = tools[unassigned.Name];
        Assert.False(entry.GetProperty("assigned").GetBoolean());
        Assert.Equal("tool_not_assigned_to_agent", entry.GetProperty("blockingReason").GetProperty("code").GetString());
        Assert.False(string.IsNullOrWhiteSpace(entry.GetProperty("policy").GetProperty("outcome").GetString()));
    }

    [Fact]
    public async Task Disabled_agent_is_reported_before_assignment_for_every_tool()
    {
        using var admin = _factory.CreateAdminClient();
        using (var disable = await admin.PostAsync($"/api/admin/agents/{DevDataSeeder.StandardAgentId}/disable", null))
        {
            Assert.Equal(HttpStatusCode.OK, disable.StatusCode);
        }

        using var document = await GetEffectiveAccessAsync(admin, DevDataSeeder.StandardAgentId);
        foreach (var entry in document.RootElement.GetProperty("tools").EnumerateArray())
        {
            Assert.Equal("agent_inactive", entry.GetProperty("blockingReason").GetProperty("code").GetString());
        }
    }

    [Fact]
    public async Task Application_connection_is_never_ready_and_acquires_no_token()
    {
        using var admin = _factory.CreateAdminClient();
        var connectionId = await CreateGraphConnectionAsync(admin, "Application");
        var standard = await AgentRecordAsync(admin, DevDataSeeder.StandardAgentId);
        using (var created = await admin.PostAsJsonAsync("/api/admin/agents", new
        {
            name = "Effective access application agent",
            description = "AGW-ADM-005 fixture.",
            owner = "tests",
            clientType = "mcp-client",
            connectionId,
            policyId = standard.GetProperty("policyId").GetString(),
            allowedTools = new[] { "m365_list_sites", "m365_get_site" },
            allowedTenants = Array.Empty<string>(),
            entraClientId = (string?)null,
        }))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            using var agent = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
            var agentId = agent.RootElement.GetProperty("agent").GetProperty("id").GetString()!;

            using var document = await GetEffectiveAccessAsync(admin, agentId);
            foreach (var entry in document.RootElement.GetProperty("tools").EnumerateArray())
            {
                var permission = entry.GetProperty("permission");
                Assert.NotEqual("ready", permission.GetProperty("status").GetString());
            }

            var listSites = ToolsByName(document.RootElement)["m365_list_sites"].GetProperty("permission");
            Assert.Equal("unknown", listSites.GetProperty("status").GetString());
            Assert.Equal("application_roles_not_stored", listSites.GetProperty("reasonCode").GetString());
            Assert.Equal(0, _app.Calls);
        }
    }

    [Fact]
    public async Task Delegated_consent_is_reported_as_unknown_and_never_ready()
    {
        using var admin = _factory.CreateAdminClient();
        var connectionId = await CreateGraphConnectionAsync(admin, "OnBehalfOf");
        var standard = await AgentRecordAsync(admin, DevDataSeeder.StandardAgentId);
        using var created = await admin.PostAsJsonAsync("/api/admin/agents", new
        {
            name = "Effective access delegated agent",
            description = "AGW-ADM-005 fixture.",
            owner = "tests",
            clientType = "mcp-client",
            connectionId,
            policyId = standard.GetProperty("policyId").GetString(),
            allowedTools = new[] { "m365_user_profile" },
            allowedTenants = Array.Empty<string>(),
            entraClientId = Guid.NewGuid().ToString(),
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var agent = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var agentId = agent.RootElement.GetProperty("agent").GetProperty("id").GetString()!;

        using var document = await GetEffectiveAccessAsync(admin, agentId);
        var profile = ToolsByName(document.RootElement)["m365_user_profile"].GetProperty("permission");
        Assert.Equal("unknown", profile.GetProperty("status").GetString());
        Assert.Equal("user_consent_not_verifiable", profile.GetProperty("reasonCode").GetString());
        foreach (var entry in document.RootElement.GetProperty("tools").EnumerateArray())
        {
            Assert.NotEqual("ready", entry.GetProperty("permission").GetProperty("status").GetString());
        }
        Assert.Equal(0, _app.Calls);
    }

    [Fact]
    public async Task Read_makes_no_write_and_changes_no_record()
    {
        using var admin = _factory.CreateAdminClient();
        var before = await AgentRecordAsync(admin, DevDataSeeder.StandardAgentId);
        long auditBefore;
        using (var scope = _factory.Services.CreateScope())
        {
            auditBefore = await scope.ServiceProvider.GetRequiredService<GatewayDbContext>().AuditEvents.CountAsync();
        }

        using (await GetEffectiveAccessAsync(admin, DevDataSeeder.StandardAgentId))
        {
        }

        var after = await AgentRecordAsync(admin, DevDataSeeder.StandardAgentId);
        Assert.Equal(before.GetProperty("updatedAt").GetString(), after.GetProperty("updatedAt").GetString());
        Assert.Equal(before.GetProperty("allowedTools").GetRawText(), after.GetProperty("allowedTools").GetRawText());
        Assert.Equal(0, _app.Calls);
        using var verify = _factory.Services.CreateScope();
        Assert.Equal(auditBefore, await verify.ServiceProvider.GetRequiredService<GatewayDbContext>().AuditEvents.CountAsync());
    }

    [Fact]
    public async Task Unknown_agent_returns_not_found()
    {
        using var admin = _factory.CreateAdminClient();
        using var response = await admin.GetAsync("/api/admin/agents/agt_does_not_exist/effective-access");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("agent_not_found", body.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Operator_and_administrator_may_read_effective_access_and_approver_and_auditor_may_not()
    {
        var agentPath = $"/api/admin/agents/{DevDataSeeder.StandardAgentId}/effective-access";
        using (var admin = _factory.CreateAdminClient())
        using (var response = await admin.GetAsync(agentPath))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        using (var operatorClient = ClientWith(GatewayRoles.Operator))
        using (var response = await operatorClient.GetAsync(agentPath))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        using (var approver = ClientWith(GatewayRoles.Approver))
        using (var response = await approver.GetAsync(agentPath))
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        using (var auditor = ClientWith(GatewayRoles.Auditor))
        using (var response = await auditor.GetAsync(agentPath))
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
        using (var agentKey = _factory.CreateAgentClient())
        using (var response = await agentKey.GetAsync(agentPath))
        {
            Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
        }
    }

    [Fact]
    public void Argument_dependence_follows_constraints_and_resource_prefixes_on_matching_rules_only()
    {
        Assert.True(ToolCatalog.TryGet("m365_send_email", out var sendEmail));
        Assert.True(ToolCatalog.TryGet("m365_get_site", out var getSite));
        Assert.True(ToolCatalog.TryGet("m365_user_profile", out var profile));

        PolicyDocument Document(params PolicyRule[] rules) => new() { AllowedTools = ["*"], Rules = rules };

        var constrainsRecipients = new PolicyRule
        {
            Id = "recipients",
            Effect = RuleEffect.Allow,
            Tools = ["m365_send_email"],
            Constraints = new Dictionary<string, ArgumentConstraint> { ["to"] = new ArgumentConstraint { Domains = ["contoso.example"] } },
        };
        Assert.True(AgentEffectiveAccessService.DependsOnArguments(Document(constrainsRecipients), sendEmail));
        Assert.False(AgentEffectiveAccessService.DependsOnArguments(Document(constrainsRecipients), profile));

        var resourceRule = new PolicyRule { Id = "sites", Effect = RuleEffect.Allow, ResourcePrefixes = ["site-"] };
        Assert.True(AgentEffectiveAccessService.DependsOnArguments(Document(resourceRule), getSite));
        Assert.False(AgentEffectiveAccessService.DependsOnArguments(Document(resourceRule), profile));

        var plain = new PolicyRule { Id = "reads", Effect = RuleEffect.Allow, Tools = ["*"] };
        Assert.False(AgentEffectiveAccessService.DependsOnArguments(Document(plain), sendEmail));
    }
}
