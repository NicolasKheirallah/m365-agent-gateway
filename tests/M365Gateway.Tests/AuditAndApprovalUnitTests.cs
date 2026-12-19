using System.Text.Json;
using System.Net;
using System.Net.Http.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using M365Gateway.Core.Auth;
using M365Gateway.Infrastructure.Approvals;
using M365Gateway.Infrastructure.Audit;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.RateLimiting;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

public sealed class AuditAndApprovalUnitTests
{
    [Fact]
    [Trait("Category", "Security")]
    public void Approval_cannot_be_self_approved_by_matching_initiating_user_identity()
    {
        var approval = new ApprovalEntity
        {
            Id = "apr_self_check",
            AgentId = "agent-1",
            PolicyId = "policy-1",
            ConnectionId = "connection-1",
            TenantId = "tenant-1",
            UserObjectId = "  User-Object-GUID  ",
            ClientAppId = "client-1",
            AuthenticationMode = M365Gateway.Core.Auth.AuthenticationMode.OnBehalfOf,
            ToolName = "m365_send_email",
            ToolVersion = "1.0.0",
            ArgumentsHash = "hash",
            ProtectedArguments = "ciphertext",
        };

        Assert.True(M365Gateway.Infrastructure.Approvals.ApprovalService.IsSelfApproval(approval, "user-object-guid"));
        Assert.False(M365Gateway.Infrastructure.Approvals.ApprovalService.IsSelfApproval(approval, "different-admin-object-id"));
        Assert.False(M365Gateway.Infrastructure.Approvals.ApprovalService.IsSelfApproval(approval, "bootstrap-admin"));
        Assert.False(M365Gateway.Infrastructure.Approvals.ApprovalService.IsSelfApproval(approval, "  "));
    }

    [Fact]
    [Trait("Category", "Security")]
    public async Task Persisted_pending_approval_rejects_self_approval_with_audit_and_allows_different_admin()
    {
        using var factory = new TestGatewayFactory();
        using var _ = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();
        var agent = await db.Agents.AsNoTracking().FirstAsync();
        var binding = new ApprovalBinding(
            agent.Id,
            agent.PolicyId,
            1,
            agent.ConnectionId,
            "tenant-self-test",
            "self-test-user-object-id",
            "self-test-client",
            AuthenticationMode.OnBehalfOf,
            "m365_send_email",
            "1.0.0",
            "self-test-arguments-hash");
        var pending = await approvals.CreatePendingAsync(binding, "{}", 5, "self-test-request", CancellationToken.None);

        var denied = await approvals.ApproveAsync(
            pending.Id, " SELF-TEST-USER-OBJECT-ID ", "self", "self-test-denial", CancellationToken.None);

        Assert.False(denied.Success);
        Assert.Equal("self_approval_forbidden", denied.ReasonCode);
        var unchanged = await db.Approvals.AsNoTracking().SingleAsync(a => a.Id == pending.Id);
        Assert.Equal(ApprovalStatus.Pending, unchanged.Status);
        Assert.Null(unchanged.DecidedBy);
        Assert.Contains(await db.AuditEvents.AsNoTracking().Where(e => e.ApprovalId == pending.Id).ToListAsync(),
            e => e.EventType == "approval.self_approval_denied" &&
                 e.Outcome == "denied" &&
                 e.ReasonCode == "self_approval_forbidden" &&
                 e.ActorId == " SELF-TEST-USER-OBJECT-ID ");

        var allowed = await approvals.ApproveAsync(
            pending.Id, "different-admin-id", "reviewed", "self-test-approval", CancellationToken.None);
        Assert.True(allowed.Success, allowed.ReasonCode);
        var approved = await db.Approvals.AsNoTracking().SingleAsync(a => a.Id == pending.Id);
        Assert.Equal(ApprovalStatus.Approved, approved.Status);
        Assert.Equal("different-admin-id", approved.DecidedBy);

        using var adminHttp = factory.CreateAdminClient();
        var bootstrapBinding = binding with { UserObjectId = "bootstrap-admin", ArgumentsHash = "bootstrap-self-hash" };
        var bootstrapPending = await approvals.CreatePendingAsync(
            bootstrapBinding, "{}", 5, "self-test-http-request", CancellationToken.None);
        using var httpDenied = await adminHttp.PostAsJsonAsync(
            $"/api/admin/approvals/{bootstrapPending.Id}/approve", new { comment = "self through HTTP" });
        Assert.Equal(HttpStatusCode.Forbidden, httpDenied.StatusCode);
        using var body = JsonDocument.Parse(await httpDenied.Content.ReadAsStringAsync());
        Assert.False(body.RootElement.GetProperty("success").GetBoolean());
        Assert.Equal("self_approval_forbidden", body.RootElement.GetProperty("reasonCode").GetString());
        var stillPending = await db.Approvals.AsNoTracking().SingleAsync(a => a.Id == bootstrapPending.Id);
        Assert.Equal(ApprovalStatus.Pending, stillPending.Status);
        Assert.Null(stillPending.DecidedBy);
        Assert.Contains(await db.AuditEvents.AsNoTracking().Where(e => e.ApprovalId == bootstrapPending.Id).ToListAsync(),
            e => e.EventType == "approval.self_approval_denied" && e.ReasonCode == "self_approval_forbidden");
    }

    [Fact]
    [Trait("Category", "Security")]
    public async Task Twenty_pending_approvals_per_agent_are_allowed_and_the_twenty_first_is_refused_while_reuse_still_works()
    {
        using var factory = new TestGatewayFactory();
        using var _ = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        var approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var agent = await db.Agents.AsNoTracking().FirstAsync();
        ApprovalBinding Binding(int index) => new(
            agent.Id, agent.PolicyId, 1, agent.ConnectionId, "tenant-queue-test", $"queue-user-{index}",
            "queue-client", AuthenticationMode.OnBehalfOf, "m365_send_email", "1.0.0", $"queue-hash-{index}");

        for (var index = 0; index < ApprovalService.MaxPendingPerAgent; index++)
        {
            await approvals.CreatePendingAsync(Binding(index), "{}", 15, $"queue-{index}", CancellationToken.None);
        }
        // Repeating an existing binding returns the pending request and does not consume capacity.
        var reused = await approvals.CreatePendingAsync(Binding(0), "{}", 15, "queue-reuse", CancellationToken.None);
        Assert.NotNull(reused);

        await Assert.ThrowsAsync<ApprovalCapacityExceededException>(() =>
            approvals.CreatePendingAsync(Binding(20), "{}", 15, "queue-overflow", CancellationToken.None));
        Assert.Equal(ApprovalService.MaxPendingPerAgent, await db.Approvals.CountAsync(a =>
            a.AgentId == agent.Id && a.Status == ApprovalStatus.Pending));

        // Capacity is enforced per agent, not globally across the gateway.
        var otherAgent = await db.Agents.AsNoTracking().SingleAsync(a => a.Id != agent.Id);
        var otherPending = await approvals.CreatePendingAsync(new ApprovalBinding(
            otherAgent.Id, otherAgent.PolicyId, 1, otherAgent.ConnectionId, "tenant-queue-other",
            "other-user", "other-client", AuthenticationMode.OnBehalfOf,
            "m365_send_email", "1.0.0", "other-agent-queue-hash"), "{}", 15, "queue-other", CancellationToken.None);
        Assert.Equal(1, await db.Approvals.CountAsync(a =>
            a.AgentId == otherAgent.Id && a.Id == otherPending.Id && a.Status == ApprovalStatus.Pending));
    }

    [Fact]
    [Trait("Category", "Security")]
    public async Task Concurrent_pending_requests_across_dependency_scopes_cannot_exceed_twenty_per_agent()
    {
        using var factory = new TestGatewayFactory();
        using var _ = factory.CreateClient();
        using (var lookupScope = factory.Services.CreateScope())
        {
            var lookup = lookupScope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            var agent = await lookup.Agents.AsNoTracking().FirstAsync();
            var tasks = Enumerable.Range(0, 30).Select(async index =>
            {
                using var scope = factory.Services.CreateScope();
                var approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();
                try
                {
                    await approvals.CreatePendingAsync(new ApprovalBinding(
                        agent.Id, agent.PolicyId, 1, agent.ConnectionId, "tenant-concurrent-queue",
                        $"concurrent-user-{index}", "concurrent-client", AuthenticationMode.OnBehalfOf,
                        "m365_send_email", "1.0.0", $"concurrent-queue-hash-{index}"), "{}", 15,
                        $"concurrent-{index}", CancellationToken.None);
                    return true;
                }
                catch (ApprovalCapacityExceededException)
                {
                    return false;
                }
            }).ToArray();
            var results = await Task.WhenAll(tasks);
            Assert.Equal(ApprovalService.MaxPendingPerAgent, results.Count(created => created));
            Assert.Equal(10, results.Count(created => !created));
            Assert.Equal(ApprovalService.MaxPendingPerAgent, await lookup.Approvals.CountAsync(a =>
                a.AgentId == agent.Id && a.Status == ApprovalStatus.Pending));
        }
    }

    [Fact]
    [Trait("Category", "Security")]
    public async Task Expired_pending_approvals_do_not_hold_capacity_forever_but_remain_pending_for_audit()
    {
        using var factory = new TestGatewayFactory();
        using var _ = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();
        var agent = await db.Agents.AsNoTracking().FirstAsync();
        ApprovalBinding Binding(string suffix) => new(
            agent.Id, agent.PolicyId, 1, agent.ConnectionId, "tenant-expiry-queue",
            $"expiry-user-{suffix}", "expiry-client", AuthenticationMode.OnBehalfOf,
            "m365_send_email", "1.0.0", $"expiry-hash-{suffix}");

        for (var index = 0; index < ApprovalService.MaxPendingPerAgent; index++)
        {
            await approvals.CreatePendingAsync(Binding(index.ToString()), "{}", 15, $"expiry-{index}", CancellationToken.None);
        }
        await Assert.ThrowsAsync<ApprovalCapacityExceededException>(() =>
            approvals.CreatePendingAsync(Binding("blocked"), "{}", 15, "expiry-blocked", CancellationToken.None));

        factory.Clock.Advance(TimeSpan.FromMinutes(16));
        var afterExpiry = await approvals.CreatePendingAsync(Binding("after-expiry"), "{}", 15, "expiry-new", CancellationToken.None);

        Assert.NotNull(afterExpiry);
        Assert.Equal(1, await db.Approvals.CountAsync(a => a.AgentId == agent.Id &&
            a.Status == ApprovalStatus.Pending && a.ExpiresAt > factory.Clock.GetUtcNow()));
        // Expiry is enforced by time/status queries; old rows stay Pending until the expiry worker marks them.
        Assert.Equal(21, await db.Approvals.CountAsync(a => a.AgentId == agent.Id && a.Status == ApprovalStatus.Pending));
    }

    [Fact]
    [Trait("Category", "Security")]
    public async Task Per_user_pending_cap_refuses_the_eleventh_request_across_agents_and_leaves_other_users_unaffected()
    {
        using var factory = new TestGatewayFactory();
        using var _ = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        var approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var agent = await db.Agents.AsNoTracking().FirstAsync();
        var otherAgent = await db.Agents.AsNoTracking().SingleAsync(a => a.Id != agent.Id);
        ApprovalBinding Binding(AgentEntity target, string user, string suffix) => new(
            target.Id, target.PolicyId, 1, target.ConnectionId, "tenant-user-cap", user,
            "user-cap-client", AuthenticationMode.OnBehalfOf, "m365_send_email", "1.0.0", $"user-cap-{suffix}");

        for (var index = 0; index < 10; index++)
        {
            // The cap is per user, so one user's requests spread over two agents still count together.
            var target = index % 2 == 0 ? agent : otherAgent;
            await approvals.CreatePendingAsync(Binding(target, "cap-user", index.ToString()), "{}", 15, $"user-cap-{index}", CancellationToken.None);
        }
        await Assert.ThrowsAsync<ApprovalCapacityExceededException>(() =>
            approvals.CreatePendingAsync(Binding(agent, "cap-user", "overflow"), "{}", 15, "user-cap-overflow", CancellationToken.None));
        Assert.Equal(10, await db.Approvals.CountAsync(a => a.UserObjectId == "cap-user" && a.Status == ApprovalStatus.Pending));

        var otherUser = await approvals.CreatePendingAsync(Binding(agent, "cap-other-user", "other"), "{}", 15, "user-cap-other", CancellationToken.None);
        Assert.Equal("cap-other-user", otherUser.UserObjectId);
    }

    [Fact]
    [Trait("Category", "Security")]
    public async Task Per_user_pending_cap_is_released_by_a_decision_and_by_expiry()
    {
        using var factory = new TestGatewayFactory();
        using var _ = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        var approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var agent = await db.Agents.AsNoTracking().FirstAsync();
        ApprovalBinding Binding(string suffix) => new(
            agent.Id, agent.PolicyId, 1, agent.ConnectionId, "tenant-release-cap", "release-user",
            "release-client", AuthenticationMode.OnBehalfOf, "m365_send_email", "1.0.0", $"release-hash-{suffix}");

        var first = await approvals.CreatePendingAsync(Binding("0"), "{}", 15, "release-0", CancellationToken.None);
        for (var index = 1; index < 10; index++)
        {
            await approvals.CreatePendingAsync(Binding(index.ToString()), "{}", 15, $"release-{index}", CancellationToken.None);
        }
        await Assert.ThrowsAsync<ApprovalCapacityExceededException>(() =>
            approvals.CreatePendingAsync(Binding("blocked"), "{}", 15, "release-blocked", CancellationToken.None));

        var rejected = await approvals.RejectAsync(first.Id, "different-admin-id", "not needed", "release-reject", CancellationToken.None);
        Assert.True(rejected.Success, rejected.ReasonCode);
        var afterDecision = await approvals.CreatePendingAsync(Binding("after-decision"), "{}", 15, "release-after-decision", CancellationToken.None);
        Assert.NotNull(afterDecision);

        factory.Clock.Advance(TimeSpan.FromMinutes(16));
        var afterExpiry = await approvals.CreatePendingAsync(Binding("after-expiry"), "{}", 15, "release-after-expiry", CancellationToken.None);
        Assert.Equal("release-user", afterExpiry.UserObjectId);
    }

    [Fact]
    [Trait("Category", "Security")]
    public async Task Concurrent_requests_for_one_user_cannot_exceed_the_per_user_cap()
    {
        using var factory = new TestGatewayFactory();
        using var _ = factory.CreateClient();
        List<AgentEntity> agents;
        using (var lookupScope = factory.Services.CreateScope())
        {
            var lookup = lookupScope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            agents = await lookup.Agents.AsNoTracking().OrderBy(a => a.Id).Take(2).ToListAsync();
        }
        Assert.Equal(2, agents.Count);
        var tasks = Enumerable.Range(0, 30).Select(async index =>
        {
            using var scope = factory.Services.CreateScope();
            var approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();
            var agent = agents[index % 2];
            try
            {
                await approvals.CreatePendingAsync(new ApprovalBinding(
                    agent.Id, agent.PolicyId, 1, agent.ConnectionId, "tenant-concurrent-user-cap",
                    "concurrent-cap-user", "concurrent-client", AuthenticationMode.OnBehalfOf,
                    "m365_send_email", "1.0.0", $"concurrent-user-cap-hash-{index}"), "{}", 15,
                    $"concurrent-user-cap-{index}", CancellationToken.None);
                return true;
            }
            catch (ApprovalCapacityExceededException)
            {
                return false;
            }
        }).ToArray();
        var results = await Task.WhenAll(tasks);
        Assert.Equal(10, results.Count(created => created));
        Assert.Equal(20, results.Count(created => !created));
    }

    [Fact]
    [Trait("Category", "Security")]
    public async Task Calls_without_a_user_identity_are_subject_only_to_the_per_agent_cap()
    {
        using var factory = new TestGatewayFactory();
        using var _ = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        var approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();
        var agent = await scope.ServiceProvider.GetRequiredService<GatewayDbContext>().Agents.AsNoTracking().FirstAsync();
        ApprovalBinding Binding(string userObjectId, AuthenticationMode mode, string suffix) => new(
            agent.Id, agent.PolicyId, 1, agent.ConnectionId, "tenant-no-user", userObjectId,
            "no-user-client", mode, "m365_send_email", "1.0.0", $"no-user-hash-{suffix}");

        // Twelve calls with an empty user and eight application-mode calls (synthetic principal) all
        // exceed a per-user cap of 10 if it were applied, yet all 20 fit under the per-agent cap.
        for (var index = 0; index < 12; index++)
        {
            await approvals.CreatePendingAsync(Binding(string.Empty, AuthenticationMode.OnBehalfOf, $"empty-{index}"), "{}", 15, $"no-user-{index}", CancellationToken.None);
        }
        for (var index = 0; index < 8; index++)
        {
            await approvals.CreatePendingAsync(Binding("application:" + agent.ConnectionId, AuthenticationMode.Application, $"app-{index}"), "{}", 15, $"app-{index}", CancellationToken.None);
        }
        await Assert.ThrowsAsync<ApprovalCapacityExceededException>(() =>
            approvals.CreatePendingAsync(Binding(string.Empty, AuthenticationMode.OnBehalfOf, "overflow"), "{}", 15, "no-user-overflow", CancellationToken.None));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("1001")]
    [Trait("Category", "Security")]
    public void Per_user_pending_cap_outside_1_to_1000_refuses_startup(string value)
    {
        using var factory = new TestGatewayFactory(extraConfig: new Dictionary<string, string?>
        {
            ["Gateway:Approvals:MaxPendingPerUser"] = value,
        });
        var error = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
        Assert.Contains("MaxPendingPerUser", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Category", "Security")]
    public async Task Per_user_pending_cap_is_configurable_under_gateway_approvals_settings()
    {
        using var factory = new TestGatewayFactory(extraConfig: new Dictionary<string, string?>
        {
            ["Gateway:Approvals:MaxPendingPerUser"] = "3",
        });
        using var _ = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        var approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();
        var agent = await scope.ServiceProvider.GetRequiredService<GatewayDbContext>().Agents.AsNoTracking().FirstAsync();
        ApprovalBinding Binding(int index) => new(
            agent.Id, agent.PolicyId, 1, agent.ConnectionId, "tenant-config-cap", "config-user",
            "config-client", AuthenticationMode.OnBehalfOf, "m365_send_email", "1.0.0", $"config-hash-{index}");

        for (var index = 0; index < 3; index++)
        {
            await approvals.CreatePendingAsync(Binding(index), "{}", 15, $"config-{index}", CancellationToken.None);
        }
        await Assert.ThrowsAsync<ApprovalCapacityExceededException>(() =>
            approvals.CreatePendingAsync(Binding(3), "{}", 15, "config-overflow", CancellationToken.None));
    }

    private sealed class FailOnceSaveInterceptor : SaveChangesInterceptor
    {
        public bool Fail { get; set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (Fail)
            {
                Fail = false;
                throw new DbUpdateException("Simulated audit persistence failure.");
            }
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    [Fact]
    public async Task Failed_audit_save_detaches_entity_so_retry_in_same_context_succeeds_without_duplicate()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"m365-audit-save-{Guid.NewGuid():N}.db");
        try
        {
            var interceptor = new FailOnceSaveInterceptor();
            var options = new DbContextOptionsBuilder<GatewayDbContext>()
                .UseSqlite($"Data Source={dbPath};Pooling=False")
                .AddInterceptors(interceptor)
                .Options;
            await using var db = new GatewayDbContext(options);
            await db.Database.EnsureCreatedAsync();
            var audit = new AuditService(db, TimeProvider.System, new AuditChainGate());
            interceptor.Fail = true;

            await Assert.ThrowsAsync<DbUpdateException>(() => audit.AppendAsync(new AuditDraft
            {
                EventType = "fixture.first_attempt",
                ActorType = "System",
                ActorId = "fixture",
            }));
            Assert.DoesNotContain(db.ChangeTracker.Entries<AuditEventEntity>(), entry => entry.State == EntityState.Added);
            Assert.Empty(await db.AuditEvents.AsNoTracking().ToListAsync());

            var persisted = await audit.AppendAsync(new AuditDraft
            {
                EventType = "fixture.retry",
                ActorType = "System",
                ActorId = "fixture",
            });
            Assert.True(persisted.Id > 0);
            var events = await db.AuditEvents.AsNoTracking().ToListAsync();
            Assert.Single(events);
            Assert.Equal("fixture.retry", events[0].EventType);
            Assert.True((await audit.VerifyChainAsync()).Valid);
        }
        finally
        {
            if (File.Exists(dbPath)) File.Delete(dbPath);
        }
    }

    [Fact]
    public void Canonical_approval_arguments_are_order_independent_but_value_and_array_order_sensitive()
    {
        static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();
        var a = ApprovalCanonicalizer.Canonicalize(J("""{"to":["a@example.com","b@example.com"],"subject":"Hello \u00e5","nested":{"z":1,"a":true},"top":2}"""));
        var b = ApprovalCanonicalizer.Canonicalize(J("""{"top":2,"nested":{"a":true,"z":1},"subject":"Hello \u00e5","to":["a@example.com","b@example.com"]}"""));
        Assert.Equal(a.Json, b.Json);
        Assert.Equal(a.Hash, b.Hash);
        Assert.Equal(64, a.Hash.Length);
        Assert.Equal(a.Hash.ToLowerInvariant(), a.Hash);

        var arrayOrder = ApprovalCanonicalizer.Canonicalize(J("""{"to":["b@example.com","a@example.com"]}"""));
        var different = ApprovalCanonicalizer.Canonicalize(J("""{"to":["a@example.com","b@example.com"]}"""));
        Assert.NotEqual(different.Hash, arrayOrder.Hash);

        var numberVariant = ApprovalCanonicalizer.Canonicalize(J("""{"top":2.0}"""));
        Assert.NotEqual(a.Hash, ApprovalCanonicalizer.Canonicalize(J("""{"to":["a@example.com","b@example.com"],"subject":"Hello \u00e5","nested":{"z":1,"a":true},"top":2.0}""")).Hash);
        Assert.NotEqual(ApprovalCanonicalizer.Canonicalize(J("""{"top":2}""")).Hash, numberVariant.Hash);
    }

    [Fact]
    public async Task Audit_chain_is_tamper_evident_and_reports_the_first_broken_event()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"m365-audit-{Guid.NewGuid():N}.db");
        try
        {
            var options = new DbContextOptionsBuilder<GatewayDbContext>().UseSqlite($"Data Source={dbPath};Pooling=False").Options;
            await using (var setup = new GatewayDbContext(options))
            {
                await setup.Database.EnsureCreatedAsync();
            }

            long firstId;
            long secondId;
            long thirdId;
            await using (var db = new GatewayDbContext(options))
            {
                var audit = new AuditService(db, TimeProvider.System, new AuditChainGate());
                var first = await audit.AppendAsync(new AuditDraft
                {
                    EventType = "tool.invocation",
                    ActorType = "Agent",
                    ActorId = "agt_test",
                    ToolName = "m365_user_profile",
                    Outcome = "completed",
                    CorrelationId = "correlation-1",
                    Metadata = new Dictionary<string, string> { ["b"] = "2", ["a"] = "1" },
                });
                var second = await audit.AppendAsync(new AuditDraft
                {
                    EventType = "tool.invocation",
                    ActorType = "Agent",
                    ActorId = "agt_test",
                    ToolName = "m365_user_profile",
                    Outcome = "denied",
                    ReasonCode = "policy_denied",
                });
                var third = await audit.AppendAsync(new AuditDraft { EventType = "auth.failure", ActorType = "Unknown", Outcome = "rejected", ReasonCode = "invalid_token" });
                firstId = first.Id;
                secondId = second.Id;
                thirdId = third.Id;
                Assert.Equal("{\"a\":\"1\",\"b\":\"2\"}", first.MetadataJson);
                Assert.Equal(AuditService.GenesisHash, first.PreviousHash);
                Assert.Equal(first.EventHash, second.PreviousHash);
                Assert.Equal(second.EventHash, third.PreviousHash);
                var ok = await audit.VerifyChainAsync();
                Assert.True(ok.Valid);
                Assert.Equal(3, ok.EventsVerified);
                Assert.Null(ok.FirstBrokenEventId);
            }

            // Tamper metadata after the fact without updating the recorded hash.
            await using (var db = new GatewayDbContext(options))
            {
                await db.AuditEvents.Where(e => e.Id == secondId)
                    .ExecuteUpdateAsync(s => s.SetProperty(e => e.MetadataJson, "{\"tampered\":\"true\"}"));
            }
            await using (var db = new GatewayDbContext(options))
            {
                var audit = new AuditService(db, TimeProvider.System, new AuditChainGate());
                var broken = await audit.VerifyChainAsync();
                Assert.False(broken.Valid);
                Assert.Equal(secondId, broken.FirstBrokenEventId);
                Assert.Equal(1, broken.EventsVerified);
                Assert.True(firstId < secondId);
            }

            // Recompute the second hash so its own content validates, then break linkage to the first.
            await using (var db = new GatewayDbContext(options))
            {
                var second = await db.AuditEvents.SingleAsync(e => e.Id == secondId);
                second.EventHash = AuditService.ComputeHash(second);
                await db.SaveChangesAsync();
                var audit = new AuditService(db, TimeProvider.System, new AuditChainGate());
                var broken = await audit.VerifyChainAsync();
                Assert.False(broken.Valid);
                Assert.Equal(thirdId, broken.FirstBrokenEventId);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { File.Delete(dbPath); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task In_memory_rate_limiter_is_per_key_fixed_window_and_retries_in_next_minute()
    {
        var limiter = new InMemoryRateLimiter();
        var now = new DateTimeOffset(2026, 12, 18, 21, 0, 15, TimeSpan.Zero);
        Assert.True(limiter.Acquire("agent-a:read", 2, now).Allowed);
        Assert.True(limiter.Acquire("agent-a:read", 2, now.AddSeconds(10)).Allowed);
        var denied = limiter.Acquire("agent-a:read", 2, now.AddSeconds(20));
        Assert.False(denied.Allowed);
        Assert.InRange(denied.RetryAfterSeconds, 1, 45);
        Assert.True(limiter.Acquire("agent-b:read", 2, now.AddSeconds(20)).Allowed);
        Assert.True(limiter.Acquire("agent-a:read", 2, now.AddSeconds(46)).Allowed);
        Assert.False(limiter.Acquire("agent-a:read", 0, now.AddSeconds(50)).Allowed);

        // Concurrent first acquisitions on different windows must not deadlock while cleanup
        // sweeps windows: Acquire releases its window lock before taking the cleanup lock.
        var concurrent = new InMemoryRateLimiter();
        var tasks = Enumerable.Range(0, 8).Select(worker => Task.Run(() =>
        {
            for (var i = 0; i < 250; i++)
            {
                concurrent.Acquire($"concurrent-{worker}-{i % 3}", 100, now);
            }
        })).ToArray();
        await Task.WhenAll(tasks).WaitAsync(TimeSpan.FromSeconds(5));
    }
}
