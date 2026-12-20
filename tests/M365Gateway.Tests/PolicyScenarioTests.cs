using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Dev;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// Saved policy test scenarios (AGW-POL-005), policy impact analysis (AGW-INNO-002), version diff (AGW-POL-006)
/// and administrator-only decision explanations (AGW-POL-009), through the admin API.
/// The seeded demo policy pol_standard and agent agt_demo_standard are the fixture.
/// </summary>
[Trait("Category", "Policy")]
public sealed class PolicyScenarioTests
{
    private const string StandardPolicyId = "pol_standard";
    private const string StandardAgentId = DevDataSeeder.StandardAgentId;

    private static readonly string[] SendExampleTo = ["alex@contoso.example"];

    private static object ProfileScenario(string expectedOutcome = "allow", bool blocking = false, string name = "profile readable") => new
    {
        name,
        agentId = StandardAgentId,
        tool = "m365_user_profile",
        arguments = new { },
        expectedOutcome,
        blocking,
    };

    private static object[] ReadRules() => new object[]
    {
        new
        {
            id = "allow-reads",
            effect = "allow",
            tools = new[] { "*" },
            operations = new[] { "read" },
            riskLevels = new[] { "low", "medium" },
            dataSensitivities = new[] { "public", "internal", "confidential" },
        },
    };

    private static object[] WriteRules() => new object[]
    {
        new
        {
            id = "allow-approval-bound-writes",
            effect = "allow",
            tools = new[] { "m365_send_email", "m365_post_teams_message" },
            operations = new[] { "write" },
            riskLevels = new[] { "low", "medium", "high" },
            dataSensitivities = new[] { "public", "internal", "confidential" },
        },
    };

    private static async Task<(int Version, JsonElement Document)> ReadPolicyAsync(HttpClient admin, string id)
    {
        using var response = await admin.GetAsync($"/api/admin/policies/{id}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = doc.RootElement.Clone();
        return (root.GetProperty("version").GetInt32(), root.GetProperty("document").Clone());
    }

    /// <summary>The pol_standard document with the given rules; tenant and auth modes are copied from the seed.</summary>
    private static object DocumentWithRules(JsonElement current, object[] rules) => new
    {
        schemaVersion = 2,
        description = "Policy scenario test fixture.",
        allowedTools = current.GetProperty("allowedTools"),
        deniedTools = Array.Empty<string>(),
        allowedTenants = current.GetProperty("allowedTenants"),
        allowedAuthModes = current.GetProperty("allowedAuthModes"),
        rules,
        rateLimits = new { read = 60, search = 30, write = 10 },
        approvalTtlMinutes = 15,
    };

    private static async Task<HttpResponseMessage> SavePolicyAsync(HttpClient admin, int expectedVersion, object document, object[]? scenarios, string id = StandardPolicyId)
    {
        var body = new Dictionary<string, object?>
        {
            ["expectedVersion"] = expectedVersion,
            ["description"] = "Policy scenario test fixture.",
            ["document"] = document,
            ["changeNote"] = "policy scenario test",
        };
        if (scenarios is not null) body["scenarios"] = scenarios;
        return await admin.PutAsJsonAsync($"/api/admin/policies/{id}", body);
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.Clone();
    }

    private static async Task<int> AuditCountAsync(TestGatewayFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        return await db.AuditEvents.AsNoTracking().CountAsync();
    }

    [Fact]
    public async Task Create_with_a_passing_scenario_returns_its_result_and_stores_the_scenario()
    {
        using var factory = new TestGatewayFactory();
        using var admin = factory.CreateAdminClient();
        var (_, current) = await ReadPolicyAsync(admin, StandardPolicyId);
        var name = "scenario-pass-" + Guid.NewGuid().ToString("N")[..8];

        using var response = await admin.PostAsJsonAsync("/api/admin/policies", new
        {
            name,
            description = "Scenario fixture.",
            document = DocumentWithRules(current, ReadRules()),
            changeNote = "scenario create",
            scenarios = new[] { ProfileScenario() },
        });
        var body = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var result = Assert.Single(body.GetProperty("scenarioResults").EnumerateArray());
        Assert.True(result.GetProperty("passed").GetBoolean());
        Assert.Equal("allow", result.GetProperty("actualOutcome").GetString());
        Assert.Equal("profile readable", result.GetProperty("name").GetString());

        var id = body.GetProperty("policy").GetProperty("id").GetString()!;
        using var stored = await admin.GetAsync($"/api/admin/policies/{id}");
        var policy = await ReadJsonAsync(stored);
        var saved = Assert.Single(policy.GetProperty("scenarios").EnumerateArray());
        Assert.Equal("m365_user_profile", saved.GetProperty("tool").GetString());
        Assert.False(saved.GetProperty("blocking").GetBoolean());
    }

    [Fact]
    public async Task A_failing_non_blocking_scenario_is_reported_and_the_save_still_succeeds()
    {
        using var factory = new TestGatewayFactory();
        using var admin = factory.CreateAdminClient();
        var (version, current) = await ReadPolicyAsync(admin, StandardPolicyId);

        using var response = await SavePolicyAsync(admin, version, DocumentWithRules(current, ReadRules()), [ProfileScenario(expectedOutcome: "deny")]);
        var body = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(version + 1, body.GetProperty("policy").GetProperty("version").GetInt32());
        var result = Assert.Single(body.GetProperty("scenarioResults").EnumerateArray());
        Assert.False(result.GetProperty("passed").GetBoolean());
        Assert.False(result.GetProperty("blocking").GetBoolean());
        Assert.Contains(body.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()), w => w!.Contains("profile readable"));
    }

    [Fact]
    public async Task A_failing_blocking_scenario_refuses_the_create_and_writes_nothing()
    {
        using var factory = new TestGatewayFactory();
        using var admin = factory.CreateAdminClient();
        var (_, current) = await ReadPolicyAsync(admin, StandardPolicyId);
        var name = "scenario-block-" + Guid.NewGuid().ToString("N")[..8];

        using var response = await admin.PostAsJsonAsync("/api/admin/policies", new
        {
            name,
            description = "Scenario fixture.",
            document = DocumentWithRules(current, WriteRules()),
            changeNote = "scenario create",
            scenarios = new[] { ProfileScenario(blocking: true) },
        });
        var body = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("scenario_blocked", body.GetProperty("code").GetString());
        var failing = Assert.Single(body.GetProperty("scenarioResults").EnumerateArray());
        Assert.False(failing.GetProperty("passed").GetBoolean());
        Assert.Equal("no_matching_allow_rule", failing.GetProperty("actualReasonCode").GetString());

        using var list = await admin.GetAsync("/api/admin/policies");
        using var listed = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
        Assert.DoesNotContain(listed.RootElement.EnumerateArray(), p => p.GetProperty("name").GetString() == name);
    }

    [Fact]
    public async Task A_failing_blocking_scenario_refuses_the_update_and_keeps_the_version()
    {
        using var factory = new TestGatewayFactory();
        using var admin = factory.CreateAdminClient();
        var (version, current) = await ReadPolicyAsync(admin, StandardPolicyId);

        using var response = await SavePolicyAsync(admin, version, DocumentWithRules(current, WriteRules()), [ProfileScenario(blocking: true)]);
        var body = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("scenario_blocked", body.GetProperty("code").GetString());
        var after = await ReadPolicyAsync(admin, StandardPolicyId);
        Assert.Equal(version, after.Version);
        Assert.Equal(current.GetProperty("rules").GetRawText(), after.Document.GetProperty("rules").GetRawText());
    }

    [Fact]
    public async Task An_update_without_scenarios_runs_the_stored_scenarios_against_the_new_document()
    {
        using var factory = new TestGatewayFactory();
        using var admin = factory.CreateAdminClient();
        var (version, current) = await ReadPolicyAsync(admin, StandardPolicyId);

        using (var saved = await SavePolicyAsync(admin, version, DocumentWithRules(current, ReadRules()), [ProfileScenario(blocking: true)]))
        {
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        }
        var (nextVersion, latest) = await ReadPolicyAsync(admin, StandardPolicyId);

        // No scenarios property: the stored blocking scenario must still gate this save.
        using var refused = await SavePolicyAsync(admin, nextVersion, DocumentWithRules(latest, WriteRules()), scenarios: null);
        var body = await ReadJsonAsync(refused);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        Assert.Equal("scenario_blocked", body.GetProperty("code").GetString());
        Assert.Equal(nextVersion, (await ReadPolicyAsync(admin, StandardPolicyId)).Version);
    }

    [Fact]
    public async Task Saving_records_the_scenarios_in_history_and_the_audit_trail()
    {
        using var factory = new TestGatewayFactory();
        using var admin = factory.CreateAdminClient();
        var (version, current) = await ReadPolicyAsync(admin, StandardPolicyId);

        using var response = await SavePolicyAsync(admin, version, DocumentWithRules(current, ReadRules()), [ProfileScenario(), ProfileScenario(expectedOutcome: "deny", name: "profile denied")]);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using var history = await admin.GetAsync($"/api/admin/policies/{StandardPolicyId}/history");
        var entries = (await ReadJsonAsync(history)).EnumerateArray().ToList();
        var newest = entries.First(entry => entry.GetProperty("version").GetInt32() == version + 1);
        Assert.Equal(2, newest.GetProperty("scenarios").GetArrayLength());

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var audit = await db.AuditEvents.AsNoTracking().Where(e => e.EventType == "policy.updated" && e.PolicyVersion == version + 1).SingleAsync();
        Assert.Contains("\"scenarioCount\":\"2\"", audit.MetadataJson);
        Assert.Contains("\"scenarioFailures\":\"1\"", audit.MetadataJson);
    }

    [Fact]
    public async Task Invalid_scenario_definitions_are_rejected_before_anything_is_saved()
    {
        using var factory = new TestGatewayFactory();
        using var admin = factory.CreateAdminClient();
        var (version, current) = await ReadPolicyAsync(admin, StandardPolicyId);
        var document = DocumentWithRules(current, ReadRules());

        var unknownTool = new { name = "x", agentId = StandardAgentId, tool = "m365_not_a_tool", arguments = new { }, expectedOutcome = "allow" };
        var badOutcome = new { name = "y", agentId = StandardAgentId, tool = "m365_user_profile", arguments = new { }, expectedOutcome = "maybe" };
        var duplicate = new[] { ProfileScenario(name: "same"), ProfileScenario(name: "same") };

        foreach (var scenarios in new object[][] { [unknownTool], [badOutcome], duplicate })
        {
            using var response = await SavePolicyAsync(admin, version, document, scenarios);
            var body = await ReadJsonAsync(response);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Equal("invalid_scenarios", body.GetProperty("code").GetString());
        }
        Assert.Equal(version, (await ReadPolicyAsync(admin, StandardPolicyId)).Version);
    }

    [Fact]
    public async Task Impact_reports_changed_decisions_and_writes_nothing()
    {
        using var factory = new TestGatewayFactory();
        using var admin = factory.CreateAdminClient();
        var (version, current) = await ReadPolicyAsync(admin, StandardPolicyId);
        var auditBefore = await AuditCountAsync(factory);

        using var response = await admin.PostAsJsonAsync($"/api/admin/policies/{StandardPolicyId}/impact", new
        {
            document = DocumentWithRules(current, WriteRules()),
            scenarios = new[] { ProfileScenario(blocking: true) },
        });
        var body = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(body.GetProperty("wouldBlockSave").GetBoolean());
        var scenario = Assert.Single(body.GetProperty("scenarios").EnumerateArray());
        Assert.False(scenario.GetProperty("passed").GetBoolean());
        var change = body.GetProperty("changes").EnumerateArray()
            .Single(c => c.GetProperty("tool").GetString() == "m365_user_profile" && c.GetProperty("agentId").GetString() == StandardAgentId);
        Assert.Equal("allow", change.GetProperty("before").GetProperty("outcome").GetString());
        Assert.Equal("deny", change.GetProperty("after").GetProperty("outcome").GetString());
        Assert.Equal("no_matching_allow_rule", change.GetProperty("after").GetProperty("reasonCode").GetString());

        Assert.Equal(version, (await ReadPolicyAsync(admin, StandardPolicyId)).Version);
        Assert.Equal(auditBefore, await AuditCountAsync(factory));
    }

    [Fact]
    public async Task Impact_of_an_unchanged_draft_reports_no_changes()
    {
        using var factory = new TestGatewayFactory();
        using var admin = factory.CreateAdminClient();
        var (_, current) = await ReadPolicyAsync(admin, StandardPolicyId);

        using var response = await admin.PostAsJsonAsync($"/api/admin/policies/{StandardPolicyId}/impact", new
        {
            document = current,
        });
        var body = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(body.GetProperty("changes").EnumerateArray());
        Assert.False(body.GetProperty("truncated").GetBoolean());
        Assert.True(body.GetProperty("unchangedCount").GetInt32() > 0);
        Assert.False(body.GetProperty("wouldBlockSave").GetBoolean());
    }

    [Fact]
    public async Task Impact_refuses_an_invalid_draft_without_evaluating_anything()
    {
        using var factory = new TestGatewayFactory();
        using var admin = factory.CreateAdminClient();
        var invalid = new { schemaVersion = 2, unknownField = true };

        using var response = await admin.PostAsJsonAsync($"/api/admin/policies/{StandardPolicyId}/impact", new { document = invalid });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Version_diff_reports_changed_lines_between_two_saved_versions()
    {
        using var factory = new TestGatewayFactory();
        using var admin = factory.CreateAdminClient();
        var (version, current) = await ReadPolicyAsync(admin, StandardPolicyId);
        var changed = new
        {
            schemaVersion = 2,
            description = "Policy scenario test fixture.",
            allowedTools = current.GetProperty("allowedTools"),
            deniedTools = Array.Empty<string>(),
            allowedTenants = current.GetProperty("allowedTenants"),
            allowedAuthModes = current.GetProperty("allowedAuthModes"),
            rules = ReadRules(),
            rateLimits = new { read = 60, search = 30, write = 10 },
            approvalTtlMinutes = 30,
        };
        using (var saved = await SavePolicyAsync(admin, version, changed, scenarios: null))
        {
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        }

        using var response = await admin.GetAsync($"/api/admin/policies/{StandardPolicyId}/diff?from={version}&to={version + 1}");
        var body = await ReadJsonAsync(response);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(body.GetProperty("identical").GetBoolean());
        Assert.True(body.GetProperty("added").GetInt32() > 0);
        Assert.True(body.GetProperty("removed").GetInt32() > 0);
        Assert.Contains(body.GetProperty("lines").EnumerateArray(), line => line.GetProperty("kind").GetString() == "added" && line.GetProperty("text").GetString()!.Contains("\"approvalTtlMinutes\": 30"));

        using var same = await admin.GetAsync($"/api/admin/policies/{StandardPolicyId}/diff?from={version}&to={version}");
        Assert.True((await ReadJsonAsync(same)).GetProperty("identical").GetBoolean());

        using var unknown = await admin.GetAsync($"/api/admin/policies/{StandardPolicyId}/diff?from=1&to=99");
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);

        using var malformed = await admin.GetAsync($"/api/admin/policies/{StandardPolicyId}/diff?from=abc&to=1");
        Assert.Equal(HttpStatusCode.BadRequest, malformed.StatusCode);
    }

    [Fact]
    public async Task Simulation_returns_guard_and_rule_explanations_to_administrators()
    {
        using var factory = new TestGatewayFactory();
        using var admin = factory.CreateAdminClient();

        using var response = await admin.PostAsJsonAsync("/api/admin/policies/simulate", new
        {
            agentId = StandardAgentId,
            tool = "m365_send_email",
            arguments = new { to = SendExampleTo, subject = "Scenario fixture", body_text = "Synthetic fixture." },
        });
        var body = await ReadJsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("require_approval", body.GetProperty("outcome").GetString());
        var explanation = body.GetProperty("explanation");
        Assert.True(explanation.GetProperty("available").GetBoolean());
        Assert.Equal("builtin", explanation.GetProperty("engine").GetString());
        Assert.Equal(7, explanation.GetProperty("guards").GetArrayLength());
        var rule = explanation.GetProperty("rules").EnumerateArray().Single(r => r.GetProperty("ruleId").GetString() == "allow-approval-bound-writes");
        Assert.True(rule.GetProperty("applies").GetBoolean());
        Assert.Empty(rule.GetProperty("unmetConditions").EnumerateArray());
    }

    [Fact]
    public async Task Runtime_denials_do_not_expose_explanations_to_agents()
    {
        using var factory = new TestGatewayFactory();
        using var admin = factory.CreateAdminClient();
        var (version, current) = await ReadPolicyAsync(admin, StandardPolicyId);
        using (var saved = await SavePolicyAsync(admin, version, DocumentWithRules(current, WriteRules()), scenarios: null))
        {
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        }

        await using var agent = await McpFixture.ConnectAsync(factory, factory.AgentKey);
        var envelope = await McpFixture.CallRawAsync(agent, "m365_user_profile", new { });

        Assert.DoesNotContain("unmetConditions", envelope);
        Assert.DoesNotContain("guards", envelope);
        Assert.DoesNotContain("explanation", envelope);
        Assert.Contains("no_matching_allow_rule", envelope);
    }

    private static class McpFixture
    {
        public static async Task<McpClient> ConnectAsync(TestGatewayFactory factory, string apiKey)
        {
            var http = factory.CreateClient();
            var transport = new HttpClientTransport(new HttpClientTransportOptions
            {
                Endpoint = new Uri("http://localhost/mcp"),
                AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {apiKey}" },
            }, http);
            return await McpClient.CreateAsync(transport);
        }

        public static async Task<string> CallRawAsync(McpClient client, string tool, object arguments)
        {
            var json = JsonSerializer.Serialize(arguments, JsonOptions);
            var args = JsonSerializer.Deserialize<Dictionary<string, object?>>(json, JsonOptions);
            var raw = await client.CallToolAsync(tool, args);
            return string.Join("", raw.Content.OfType<TextContentBlock>().Select(c => c.Text));
        }

        private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    }
}
