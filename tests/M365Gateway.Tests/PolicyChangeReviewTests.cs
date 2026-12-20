using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using M365Gateway.Core.Auth;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Dev;
using M365Gateway.Infrastructure.Security;
using M365Gateway.Infrastructure.Tools;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// Two-person review of policy changes (AGW-POL-004). With Gateway:Policy:TwoPersonReview on, a policy create,
/// a policy update and an agent reassignment to another policy are stored as pending changes and take effect only
/// after a different administrator approves them. The bootstrap administrator key is one identity ("bootstrap-admin");
/// the second administrator is an Entra administrator token with its own object id.
/// </summary>
[Trait("Category", "Policy")]
public sealed class PolicyChangeReviewTests
{
    private const string StandardPolicyId = "pol_standard";
    private const string StandardAgentId = DevDataSeeder.StandardAgentId;
    private const string ProposerIdentity = "bootstrap-admin";
    private const string ReviewerObjectId = "reviewer-admin-oid";

    private sealed class ReviewHarness(TestGatewayFactory factory, TestSigningAuthority authority) : IAsyncDisposable
    {
        public TestGatewayFactory Factory { get; } = factory;

        /// <summary>The bootstrap administrator key: identity "bootstrap-admin".</summary>
        public HttpClient Proposer() => Factory.CreateAdminClient();

        /// <summary>A second administrator, identified by an Entra object id distinct from the bootstrap key.</summary>
        public HttpClient Reviewer()
        {
            var client = Factory.CreateClient();
            var token = authority.CreateToken(
                ToolCatalog.MockTenantId,
                TestGatewayFactory.TestAudience,
                TestGatewayFactory.TestClientId,
                roles: [GatewayRoles.Administrator],
                objectId: ReviewerObjectId);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return client;
        }

        public ValueTask DisposeAsync()
        {
            Factory.Dispose();
            authority.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>A gateway with review on (unless disabled) and an Entra tenant so a second administrator can sign in.</summary>
    private static ReviewHarness Create(bool review = true)
    {
        var authority = new TestSigningAuthority();
        var configSource = new TestEntraConfigurationSource(authority);
        var extra = new Dictionary<string, string?>
        {
            ["Gateway:Admin:AllowBootstrapKey"] = "true",
            ["Gateway:Entra:AllowedTenants:0"] = ToolCatalog.MockTenantId,
        };
        if (review) extra["Gateway:Policy:TwoPersonReview"] = "true";
        var factory = new TestGatewayFactory(services =>
        {
            services.RemoveAll<IEntraConfigurationSource>();
            services.AddSingleton<IEntraConfigurationSource>(configSource);
        }, extra);
        factory.Clock.Set(DateTimeOffset.UtcNow);
        return new ReviewHarness(factory, authority);
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }

    private static async Task<JsonElement> StandardPolicyAsync(HttpClient admin)
    {
        using var response = await admin.GetAsync($"/api/admin/policies/{StandardPolicyId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await ReadJsonAsync(response);
    }

    private static string NewName() => "review-" + Guid.NewGuid().ToString("N")[..10];

    private static object ReadRules() => new[]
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

    /// <summary>The standard policy's tenants and auth modes with read rules. A valid, different document.</summary>
    private static object DocumentFrom(JsonElement current, string description) => new
    {
        schemaVersion = 2,
        description,
        allowedTools = current.GetProperty("document").GetProperty("allowedTools"),
        deniedTools = Array.Empty<string>(),
        allowedTenants = current.GetProperty("document").GetProperty("allowedTenants"),
        allowedAuthModes = current.GetProperty("document").GetProperty("allowedAuthModes"),
        rules = ReadRules(),
        rateLimits = new { read = 60, search = 30, write = 10 },
        approvalTtlMinutes = 15,
    };

    private static object ProfileScenario(bool blocking) => new
    {
        name = "profile readable",
        agentId = StandardAgentId,
        tool = "m365_user_profile",
        arguments = new { },
        expectedOutcome = "allow",
        blocking,
    };

    private static async Task<JsonElement> ProposeCreateAsync(HttpClient admin, string name, JsonElement current)
    {
        using var response = await admin.PostAsJsonAsync("/api/admin/policies", new
        {
            name,
            description = "Two-person review fixture.",
            document = DocumentFrom(current, "Two-person review fixture"),
            changeNote = "review fixture create",
        });
        Assert.True(response.StatusCode == HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var body = await ReadJsonAsync(response);
        return body.GetProperty("pendingChange").Clone();
    }

    private static async Task<JsonElement> ProposeUpdateAsync(HttpClient admin, int expectedVersion, JsonElement current, object? scenarios = null, string description = "Two-person review update")
    {
        var body = new Dictionary<string, object?>
        {
            ["expectedVersion"] = expectedVersion,
            ["description"] = description,
            ["document"] = DocumentFrom(current, description),
            ["changeNote"] = "review fixture update",
        };
        if (scenarios is not null) body["scenarios"] = scenarios;
        using var response = await admin.PutAsJsonAsync($"/api/admin/policies/{StandardPolicyId}", body);
        Assert.True(response.StatusCode == HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        var json = await ReadJsonAsync(response);
        return json.GetProperty("pendingChange").Clone();
    }

    private static async Task<JsonElement> DetailAsync(HttpClient client, string changeId)
    {
        using var response = await client.GetAsync($"/api/admin/policy-changes/{changeId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await ReadJsonAsync(response);
    }

    private static async Task<HttpResponseMessage> DecideAsync(HttpClient client, string changeId, string decision) =>
        await client.PostAsJsonAsync($"/api/admin/policy-changes/{changeId}/{decision}", new { comment = $"{decision} from the review test" });

    private static async Task<JsonElement> PolicyAsync(HttpClient admin, string policyId)
    {
        using var response = await admin.GetAsync($"/api/admin/policies/{policyId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await ReadJsonAsync(response);
    }

    private static async Task<List<JsonElement>> AuditEventsAsync(TestGatewayFactory factory, string eventTypePrefix)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var rows = await db.AuditEvents.AsNoTracking()
            .Where(e => e.EventType.StartsWith(eventTypePrefix))
            .OrderBy(e => e.Id)
            .ToListAsync();
        return rows.Select(row => JsonSerializer.SerializeToElement(new
        {
            row.EventType,
            row.ActorId,
            row.ReasonCode,
            row.Outcome,
            row.PolicyId,
            Metadata = JsonDocument.Parse(row.MetadataJson).RootElement.Clone(),
        })).ToList();
    }

    [Fact]
    public async Task Review_is_off_by_default_so_a_policy_create_takes_effect_immediately()
    {
        await using var harness = Create(review: false);
        using var admin = harness.Proposer();
        var current = await StandardPolicyAsync(admin);
        var name = NewName();

        using var created = await admin.PostAsJsonAsync("/api/admin/policies", new
        {
            name,
            description = "Review off.",
            document = DocumentFrom(current, "Review off"),
            changeNote = "review off",
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        using var changes = await admin.GetAsync("/api/admin/policy-changes?status=all");
        Assert.Equal(HttpStatusCode.OK, changes.StatusCode);
        var body = await ReadJsonAsync(changes);
        Assert.False(body.GetProperty("reviewRequired").GetBoolean());
        Assert.Empty(body.GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task With_review_on_a_policy_create_is_pending_and_no_policy_exists_until_approval()
    {
        await using var harness = Create();
        using var admin = harness.Proposer();
        var current = await StandardPolicyAsync(admin);
        var name = NewName();

        var change = await ProposeCreateAsync(admin, name, current);

        Assert.Equal("pending", change.GetProperty("status").GetString());
        Assert.Equal("policy_create", change.GetProperty("kind").GetString());
        Assert.Equal(ProposerIdentity, change.GetProperty("proposedBy").GetString());
        using var policies = await admin.GetAsync("/api/admin/policies");
        var list = (await ReadJsonAsync(policies)).EnumerateArray().ToList();
        Assert.DoesNotContain(list, p => p.GetProperty("name").GetString() == name);

        using var pending = await admin.GetAsync("/api/admin/policy-changes");
        var body = await ReadJsonAsync(pending);
        Assert.True(body.GetProperty("reviewRequired").GetBoolean());
        Assert.Single(body.GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task With_review_on_a_policy_update_keeps_the_current_version_in_effect_until_a_different_administrator_approves()
    {
        await using var harness = Create();
        using var admin = harness.Proposer();
        var current = await StandardPolicyAsync(admin);
        var version = current.GetProperty("version").GetInt32();

        var change = await ProposeUpdateAsync(admin, version, current);
        var before = await PolicyAsync(admin, StandardPolicyId);
        Assert.Equal(version, before.GetProperty("version").GetInt32());

        using var approval = await harness.Reviewer().PostAsJsonAsync($"/api/admin/policy-changes/{change.GetProperty("id").GetString()}/approve", new { comment = "looks right" });
        Assert.Equal(HttpStatusCode.OK, approval.StatusCode);
        var decided = await ReadJsonAsync(approval);
        Assert.Equal("applied", decided.GetProperty("change").GetProperty("status").GetString());
        Assert.Equal(version + 1, decided.GetProperty("change").GetProperty("appliedVersion").GetInt32());

        var after = await PolicyAsync(admin, StandardPolicyId);
        Assert.Equal(version + 1, after.GetProperty("version").GetInt32());
    }

    [Fact]
    public async Task The_proposing_administrator_cannot_approve_their_own_change()
    {
        await using var harness = Create();
        using var admin = harness.Proposer();
        var current = await StandardPolicyAsync(admin);
        var name = NewName();
        var change = await ProposeCreateAsync(admin, name, current);
        var changeId = change.GetProperty("id").GetString()!;

        using var self = await admin.PostAsJsonAsync($"/api/admin/policy-changes/{changeId}/approve", new { comment = "self" });
        Assert.Equal(HttpStatusCode.Forbidden, self.StatusCode);
        Assert.Equal("self_approval_forbidden", (await ReadJsonAsync(self)).GetProperty("code").GetString());

        var detail = await DetailAsync(admin, changeId);
        Assert.Equal("pending", detail.GetProperty("change").GetProperty("status").GetString());
        using var policies = await admin.GetAsync("/api/admin/policies");
        Assert.DoesNotContain((await ReadJsonAsync(policies)).EnumerateArray(), p => p.GetProperty("name").GetString() == name);

        var refused = await AuditEventsAsync(harness.Factory, "policy.change_refused");
        var row = Assert.Single(refused);
        Assert.Equal("self_approval_forbidden", row.GetProperty("ReasonCode").GetString());
        Assert.Equal(ProposerIdentity, row.GetProperty("ActorId").GetString());
    }

    [Fact]
    public async Task A_different_administrator_approves_a_create_and_each_step_is_audited()
    {
        await using var harness = Create();
        using var admin = harness.Proposer();
        var current = await StandardPolicyAsync(admin);
        var name = NewName();
        var change = await ProposeCreateAsync(admin, name, current);
        var changeId = change.GetProperty("id").GetString()!;

        using var approval = await harness.Reviewer().PostAsJsonAsync($"/api/admin/policy-changes/{changeId}/approve", new { comment = "approved" });
        Assert.Equal(HttpStatusCode.OK, approval.StatusCode);
        var decided = (await ReadJsonAsync(approval)).GetProperty("change");
        Assert.Equal("applied", decided.GetProperty("status").GetString());
        Assert.Equal(ReviewerObjectId, decided.GetProperty("decidedBy").GetString());
        var policyId = decided.GetProperty("policyId").GetString()!;
        Assert.Equal(name, (await PolicyAsync(admin, policyId)).GetProperty("name").GetString());

        var proposed = Assert.Single(await AuditEventsAsync(harness.Factory, "policy.change_proposed"));
        Assert.Equal(ProposerIdentity, proposed.GetProperty("ActorId").GetString());
        Assert.Equal(changeId, proposed.GetProperty("Metadata").GetProperty("changeId").GetString());
        var approved = Assert.Single(await AuditEventsAsync(harness.Factory, "policy.change_approved"));
        Assert.Equal(ReviewerObjectId, approved.GetProperty("ActorId").GetString());
        Assert.Equal(changeId, approved.GetProperty("Metadata").GetProperty("changeId").GetString());
        Assert.Equal(ProposerIdentity, approved.GetProperty("Metadata").GetProperty("proposedBy").GetString());
    }

    [Fact]
    public async Task A_reviewer_can_reject_a_pending_change_and_the_policy_is_unchanged()
    {
        await using var harness = Create();
        using var admin = harness.Proposer();
        var current = await StandardPolicyAsync(admin);
        var version = current.GetProperty("version").GetInt32();
        var change = await ProposeUpdateAsync(admin, version, current);
        var changeId = change.GetProperty("id").GetString()!;

        using var rejected = await DecideAsync(harness.Reviewer(), changeId, "reject");
        Assert.Equal(HttpStatusCode.OK, rejected.StatusCode);
        Assert.Equal("rejected", (await ReadJsonAsync(rejected)).GetProperty("change").GetProperty("status").GetString());
        Assert.Equal(version, (await PolicyAsync(admin, StandardPolicyId)).GetProperty("version").GetInt32());

        var row = Assert.Single(await AuditEventsAsync(harness.Factory, "policy.change_rejected"));
        Assert.Equal(ReviewerObjectId, row.GetProperty("ActorId").GetString());

        using var again = await DecideAsync(harness.Reviewer(), changeId, "approve");
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
    }

    [Fact]
    public async Task Only_the_proposing_administrator_can_withdraw_a_change()
    {
        await using var harness = Create();
        using var admin = harness.Proposer();
        var current = await StandardPolicyAsync(admin);
        var change = await ProposeUpdateAsync(admin, current.GetProperty("version").GetInt32(), current);
        var changeId = change.GetProperty("id").GetString()!;

        using var byOther = await DecideAsync(harness.Reviewer(), changeId, "withdraw");
        Assert.Equal(HttpStatusCode.Forbidden, byOther.StatusCode);
        Assert.Equal("not_proposer", (await ReadJsonAsync(byOther)).GetProperty("code").GetString());

        using var byProposer = await DecideAsync(admin, changeId, "withdraw");
        Assert.Equal(HttpStatusCode.OK, byProposer.StatusCode);
        Assert.Equal("withdrawn", (await ReadJsonAsync(byProposer)).GetProperty("change").GetProperty("status").GetString());
        Assert.Single(await AuditEventsAsync(harness.Factory, "policy.change_withdrawn"));
    }

    [Fact]
    public async Task A_change_based_on_an_older_version_is_refused_at_approval_and_stays_pending()
    {
        await using var harness = Create();
        using var admin = harness.Proposer();
        var current = await StandardPolicyAsync(admin);
        var version = current.GetProperty("version").GetInt32();
        var first = await ProposeUpdateAsync(admin, version, current, description: "First proposal");
        var second = await ProposeUpdateAsync(admin, version, current, description: "Second proposal");
        var reviewer = harness.Reviewer();

        using var firstApproval = await DecideAsync(reviewer, first.GetProperty("id").GetString()!, "approve");
        Assert.Equal(HttpStatusCode.OK, firstApproval.StatusCode);
        Assert.Equal(version + 1, (await PolicyAsync(admin, StandardPolicyId)).GetProperty("version").GetInt32());

        using var stale = await DecideAsync(reviewer, second.GetProperty("id").GetString()!, "approve");
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("pending", (await DetailAsync(admin, second.GetProperty("id").GetString()!)).GetProperty("change").GetProperty("status").GetString());
        Assert.Equal(version + 1, (await PolicyAsync(admin, StandardPolicyId)).GetProperty("version").GetInt32());

        var refused = await AuditEventsAsync(harness.Factory, "policy.change_refused");
        Assert.Contains(refused, row => row.GetProperty("ReasonCode").GetString() == "version_conflict");
    }

    [Fact]
    public async Task A_blocking_scenario_that_fails_when_the_change_is_approved_refuses_it()
    {
        await using var harness = Create();
        using var admin = harness.Proposer();
        var current = await StandardPolicyAsync(admin);
        var version = current.GetProperty("version").GetInt32();
        var change = await ProposeUpdateAsync(admin, version, current, scenarios: new[] { ProfileScenario(blocking: true) });
        var changeId = change.GetProperty("id").GetString()!;

        // The saved scenario runs against the agent's live state, so a disabled agent makes the blocking check fail at approval.
        using var disabled = await admin.PostAsync($"/api/admin/agents/{StandardAgentId}/disable", null);
        Assert.Equal(HttpStatusCode.OK, disabled.StatusCode);

        using var approval = await DecideAsync(harness.Reviewer(), changeId, "approve");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, approval.StatusCode);
        Assert.Equal("scenario_blocked", (await ReadJsonAsync(approval)).GetProperty("code").GetString());
        Assert.Equal(version, (await PolicyAsync(admin, StandardPolicyId)).GetProperty("version").GetInt32());
        Assert.Equal("pending", (await DetailAsync(admin, changeId)).GetProperty("change").GetProperty("status").GetString());
    }

    [Fact]
    public async Task A_proposal_that_fails_a_blocking_scenario_is_refused_and_nothing_is_stored()
    {
        await using var harness = Create();
        using var admin = harness.Proposer();
        var current = await StandardPolicyAsync(admin);
        var version = current.GetProperty("version").GetInt32();
        var failing = new
        {
            name = "profile denied",
            agentId = StandardAgentId,
            tool = "m365_user_profile",
            arguments = new { },
            expectedOutcome = "deny",
            blocking = true,
        };

        using var response = await admin.PutAsJsonAsync($"/api/admin/policies/{StandardPolicyId}", new
        {
            expectedVersion = version,
            description = "Refused proposal",
            document = DocumentFrom(current, "Refused proposal"),
            scenarios = new[] { failing },
        });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("scenario_blocked", (await ReadJsonAsync(response)).GetProperty("code").GetString());
        using var list = await admin.GetAsync("/api/admin/policy-changes?status=all");
        Assert.Empty((await ReadJsonAsync(list)).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task A_proposal_with_a_stale_expected_version_or_an_existing_name_is_refused_at_once()
    {
        await using var harness = Create();
        using var admin = harness.Proposer();
        var current = await StandardPolicyAsync(admin);

        using var stale = await admin.PutAsJsonAsync($"/api/admin/policies/{StandardPolicyId}", new
        {
            expectedVersion = 99,
            description = "Stale",
            document = DocumentFrom(current, "Stale"),
        });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);

        using var duplicate = await admin.PostAsJsonAsync("/api/admin/policies", new
        {
            name = current.GetProperty("name").GetString(),
            description = "Duplicate",
            document = DocumentFrom(current, "Duplicate"),
        });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        Assert.Equal("policy_name_conflict", (await ReadJsonAsync(duplicate)).GetProperty("code").GetString());

        using var list = await admin.GetAsync("/api/admin/policy-changes?status=all");
        Assert.Empty((await ReadJsonAsync(list)).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task A_reviewer_sees_the_proposed_change_as_a_line_diff_against_the_current_version()
    {
        await using var harness = Create();
        using var admin = harness.Proposer();
        var current = await StandardPolicyAsync(admin);
        var change = await ProposeUpdateAsync(admin, current.GetProperty("version").GetInt32(), current, description: "Diff fixture");

        var detail = await DetailAsync(harness.Reviewer(), change.GetProperty("id").GetString()!);
        var diff = detail.GetProperty("diff");
        Assert.False(diff.GetProperty("identical").GetBoolean());
        Assert.True(diff.GetProperty("added").GetInt32() > 0 || diff.GetProperty("removed").GetInt32() > 0);
        Assert.NotEmpty(diff.GetProperty("lines").EnumerateArray());
    }

    [Fact]
    public async Task Reassigning_an_agent_to_another_policy_waits_for_a_different_administrator()
    {
        await using var harness = Create();
        using var admin = harness.Proposer();
        var current = await StandardPolicyAsync(admin);
        var created = await ProposeCreateAsync(admin, NewName(), current);
        using var createApproval = await DecideAsync(harness.Reviewer(), created.GetProperty("id").GetString()!, "approve");
        Assert.Equal(HttpStatusCode.OK, createApproval.StatusCode);
        var targetPolicyId = (await ReadJsonAsync(createApproval)).GetProperty("change").GetProperty("policyId").GetString()!;

        using var agent = await admin.GetAsync($"/api/admin/agents/{StandardAgentId}");
        var agentJson = await ReadJsonAsync(agent);
        var reassign = AgentUpdateBody(agentJson, targetPolicyId);
        using var response = await admin.PutAsJsonAsync($"/api/admin/agents/{StandardAgentId}", reassign);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var change = (await ReadJsonAsync(response)).GetProperty("pendingChange");
        Assert.Equal("agent_update", change.GetProperty("kind").GetString());

        using var still = await admin.GetAsync($"/api/admin/agents/{StandardAgentId}");
        Assert.Equal(StandardPolicyId, (await ReadJsonAsync(still)).GetProperty("policyId").GetString());

        using var approval = await DecideAsync(harness.Reviewer(), change.GetProperty("id").GetString()!, "approve");
        Assert.Equal(HttpStatusCode.OK, approval.StatusCode);
        using var moved = await admin.GetAsync($"/api/admin/agents/{StandardAgentId}");
        Assert.Equal(targetPolicyId, (await ReadJsonAsync(moved)).GetProperty("policyId").GetString());
        Assert.Single(await AuditEventsAsync(harness.Factory, "agent.updated"));
    }

    [Fact]
    public async Task An_agent_changed_after_the_reassignment_was_proposed_refuses_it_at_approval()
    {
        await using var harness = Create();
        using var admin = harness.Proposer();
        var current = await StandardPolicyAsync(admin);
        var created = await ProposeCreateAsync(admin, NewName(), current);
        using var createApproval = await DecideAsync(harness.Reviewer(), created.GetProperty("id").GetString()!, "approve");
        var targetPolicyId = (await ReadJsonAsync(createApproval)).GetProperty("change").GetProperty("policyId").GetString()!;

        using var agent = await admin.GetAsync($"/api/admin/agents/{StandardAgentId}");
        using var response = await admin.PutAsJsonAsync($"/api/admin/agents/{StandardAgentId}", AgentUpdateBody(await ReadJsonAsync(agent), targetPolicyId));
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var changeId = (await ReadJsonAsync(response)).GetProperty("pendingChange").GetProperty("id").GetString()!;

        using var disabled = await admin.PostAsync($"/api/admin/agents/{StandardAgentId}/disable", null);
        Assert.Equal(HttpStatusCode.OK, disabled.StatusCode);

        using var approval = await DecideAsync(harness.Reviewer(), changeId, "approve");
        Assert.Equal(HttpStatusCode.Conflict, approval.StatusCode);
        Assert.Equal("agent_changed", (await ReadJsonAsync(approval)).GetProperty("code").GetString());
        using var stillOld = await admin.GetAsync($"/api/admin/agents/{StandardAgentId}");
        Assert.Equal(StandardPolicyId, (await ReadJsonAsync(stillOld)).GetProperty("policyId").GetString());
    }

    [Fact]
    public async Task Changing_only_an_agent_name_is_not_a_policy_change_and_is_applied_at_once()
    {
        await using var harness = Create();
        using var admin = harness.Proposer();
        using var agent = await admin.GetAsync($"/api/admin/agents/{StandardAgentId}");
        var agentJson = await ReadJsonAsync(agent);
        var body = AgentUpdateBody(agentJson, agentJson.GetProperty("policyId").GetString()!);
        body["name"] = "Renamed without review";

        using var response = await admin.PutAsJsonAsync($"/api/admin/agents/{StandardAgentId}", body);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var stored = await admin.GetAsync($"/api/admin/agents/{StandardAgentId}");
        Assert.Equal("Renamed without review", (await ReadJsonAsync(stored)).GetProperty("name").GetString());
    }

    /// <summary>Full update body for PUT /agents/{id} copied from the current agent, with only the policy replaced.</summary>
    private static Dictionary<string, object?> AgentUpdateBody(JsonElement agent, string policyId) => new()
    {
        ["name"] = agent.GetProperty("name").GetString(),
        ["description"] = agent.GetProperty("description").GetString(),
        ["owner"] = agent.GetProperty("owner").GetString(),
        ["clientType"] = agent.GetProperty("clientType").GetString(),
        ["policyId"] = policyId,
        ["allowedTools"] = agent.GetProperty("allowedTools").EnumerateArray().Select(t => t.GetString()).ToArray(),
        ["allowedTenants"] = agent.GetProperty("allowedTenants").EnumerateArray().Select(t => t.GetString()).ToArray(),
        ["entraClientId"] = agent.GetProperty("entraClientId").GetString(),
        ["allowedUserObjectIds"] = agent.GetProperty("allowedUserObjectIds").EnumerateArray().Select(t => t.GetString()).ToArray(),
    };
}
