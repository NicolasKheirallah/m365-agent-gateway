using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Approvals;
using M365Gateway.Infrastructure.Audit;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// Two-approver rule for high-risk tools (AGW-APR-008). Off by default. When enabled, a write whose risk is at or above
/// Gateway:Approvals:TwoApprover:MinimumRisk needs two approvals from two distinct approvers, neither of them the
/// requester. One rejection rejects. Both decisions are audited, and execution still needs one Approved record.
/// </summary>
[Trait("Category", "Security")]
public sealed class TwoApproverApprovalTests
{
    private const string ApproverA = "aaaaaaaa-0000-4000-8000-000000000001";
    private const string ApproverB = "aaaaaaaa-0000-4000-8000-000000000002";
    private const string ApproverC = "aaaaaaaa-0000-4000-8000-000000000003";
    private const string Requester = "two-approver-requester";

    private sealed record PendingRequest(string Id, ApprovalBinding Binding);

    private static TestGatewayFactory CreateFactory(string? minimumRisk = null)
    {
        var config = new Dictionary<string, string?> { ["Gateway:Approvals:TwoApprover:Enabled"] = "true" };
        if (minimumRisk is not null) config["Gateway:Approvals:TwoApprover:MinimumRisk"] = minimumRisk;
        return new TestGatewayFactory(extraConfig: config);
    }

    private static async Task<PendingRequest> CreatePendingAsync(IServiceProvider services, string suffix, ToolRisk risk, string requester = Requester)
    {
        var db = services.GetRequiredService<GatewayDbContext>();
        var approvals = services.GetRequiredService<ApprovalService>();
        var agent = await db.Agents.AsNoTracking().FirstAsync();
        var binding = new ApprovalBinding(
            agent.Id, agent.PolicyId, 1, agent.ConnectionId, "tenant-two-approver", requester,
            "two-approver-client", AuthenticationMode.OnBehalfOf, "m365_send_email", "1.0.0", "two-approver-hash-" + suffix);
        var pending = await approvals.CreatePendingAsync(binding, "{}", 15, "two-approver-create-" + suffix, CancellationToken.None, risk);
        return new PendingRequest(pending.Id, binding);
    }

    private static async Task<ApprovalOperationResult> ApproveFromOwnScopeAsync(TestGatewayFactory factory, string approvalId, string approver, string correlation)
    {
        using var scope = factory.Services.CreateScope();
        var approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();
        return await approvals.ApproveAsync(approvalId, approver, null, correlation, CancellationToken.None);
    }

    [Fact]
    public async Task Default_configuration_keeps_a_single_approval_for_high_risk_writes()
    {
        using var factory = new TestGatewayFactory();
        using var scope = factory.Services.CreateScope();
        var approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();
        var pending = await CreatePendingAsync(scope.ServiceProvider, "default-off", ToolRisk.High);

        var result = await approvals.ApproveAsync(pending.Id, ApproverA, null, "two-default", CancellationToken.None);

        Assert.True(result.Success, result.ReasonCode);
        Assert.Equal("approved", result.ReasonCode);
        Assert.True(await approvals.TryConsumeAsync(pending.Id, pending.Binding, CancellationToken.None));
    }

    [Fact]
    public async Task High_risk_write_needs_two_distinct_approvers_and_then_executes_once()
    {
        using var factory = CreateFactory();
        using var scope = factory.Services.CreateScope();
        var approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var pending = await CreatePendingAsync(scope.ServiceProvider, "two-distinct", ToolRisk.High);

        var first = await approvals.ApproveAsync(pending.Id, ApproverA, "looks right", "two-first", CancellationToken.None);
        Assert.True(first.Success, first.ReasonCode);
        Assert.Equal("first_approval_recorded", first.ReasonCode);
        Assert.Equal(ApprovalStatus.Pending, (await db.Approvals.AsNoTracking().SingleAsync(a => a.Id == pending.Id)).Status);
        Assert.False(await approvals.TryConsumeAsync(pending.Id, pending.Binding, CancellationToken.None), "one approval must not execute the write");

        var second = await approvals.ApproveAsync(pending.Id, ApproverB, "second check", "two-second", CancellationToken.None);
        Assert.True(second.Success, second.ReasonCode);
        Assert.Equal("approved", second.ReasonCode);
        var stored = await db.Approvals.AsNoTracking().SingleAsync(a => a.Id == pending.Id);
        Assert.Equal(ApprovalStatus.Approved, stored.Status);
        Assert.Equal(ApproverB, stored.DecidedBy);

        Assert.True(await approvals.TryConsumeAsync(pending.Id, pending.Binding, CancellationToken.None));
        Assert.False(await approvals.TryConsumeAsync(pending.Id, pending.Binding, CancellationToken.None), "execution stays single-use");
    }

    [Fact]
    public async Task Writes_below_the_minimum_risk_keep_a_single_approval()
    {
        using var factory = CreateFactory();
        using var scope = factory.Services.CreateScope();
        var approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();
        var pending = await CreatePendingAsync(scope.ServiceProvider, "medium-risk", ToolRisk.Medium);

        var result = await approvals.ApproveAsync(pending.Id, ApproverA, null, "two-medium", CancellationToken.None);

        Assert.True(result.Success, result.ReasonCode);
        Assert.Equal("approved", result.ReasonCode);
    }

    [Fact]
    public async Task Minimum_risk_setting_moves_the_threshold_to_critical()
    {
        using var factory = CreateFactory(minimumRisk: "Critical");
        using var scope = factory.Services.CreateScope();
        var approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();
        var high = await CreatePendingAsync(scope.ServiceProvider, "high-under-critical", ToolRisk.High);
        var critical = await CreatePendingAsync(scope.ServiceProvider, "critical-threshold", ToolRisk.Critical);

        Assert.Equal("approved", (await approvals.ApproveAsync(high.Id, ApproverA, null, "two-high", CancellationToken.None)).ReasonCode);
        Assert.Equal("first_approval_recorded", (await approvals.ApproveAsync(critical.Id, ApproverA, null, "two-critical", CancellationToken.None)).ReasonCode);
    }

    [Fact]
    public async Task The_same_approver_cannot_supply_both_approvals_and_the_refusal_is_audited()
    {
        using var factory = CreateFactory();
        using var scope = factory.Services.CreateScope();
        var approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var pending = await CreatePendingAsync(scope.ServiceProvider, "same-approver", ToolRisk.High);
        Assert.Equal("first_approval_recorded", (await approvals.ApproveAsync(pending.Id, ApproverA, null, "same-first", CancellationToken.None)).ReasonCode);

        var repeat = await approvals.ApproveAsync(pending.Id, "  " + ApproverA.ToUpperInvariant() + " ", null, "same-repeat", CancellationToken.None);

        Assert.False(repeat.Success);
        Assert.Equal("distinct_approver_required", repeat.ReasonCode);
        Assert.Equal(ApprovalStatus.Pending, (await db.Approvals.AsNoTracking().SingleAsync(a => a.Id == pending.Id)).Status);
        Assert.False(await approvals.TryConsumeAsync(pending.Id, pending.Binding, CancellationToken.None));
        Assert.Contains(await db.AuditEvents.AsNoTracking().Where(e => e.ApprovalId == pending.Id).ToListAsync(),
            e => e.EventType == "approval.second_approval_denied" && e.Outcome == "denied" &&
                 e.ReasonCode == "distinct_approver_required" && e.CorrelationId == "same-repeat");
    }

    [Fact]
    public async Task The_requester_cannot_provide_either_approval()
    {
        using var factory = CreateFactory();
        using var scope = factory.Services.CreateScope();
        var approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var pending = await CreatePendingAsync(scope.ServiceProvider, "requester-approves", ToolRisk.High, requester: ApproverA);

        var requesterFirst = await approvals.ApproveAsync(pending.Id, ApproverA, null, "requester-first", CancellationToken.None);
        Assert.Equal("self_approval_forbidden", requesterFirst.ReasonCode);
        Assert.Equal("first_approval_recorded", (await approvals.ApproveAsync(pending.Id, ApproverB, null, "other-first", CancellationToken.None)).ReasonCode);

        var requesterSecond = await approvals.ApproveAsync(pending.Id, ApproverA, null, "requester-second", CancellationToken.None);
        Assert.False(requesterSecond.Success);
        Assert.Equal("self_approval_forbidden", requesterSecond.ReasonCode);
        Assert.Equal(ApprovalStatus.Pending, (await db.Approvals.AsNoTracking().SingleAsync(a => a.Id == pending.Id)).Status);

        var independent = await approvals.ApproveAsync(pending.Id, ApproverC, null, "independent-second", CancellationToken.None);
        Assert.True(independent.Success, independent.ReasonCode);
        Assert.Equal("approved", independent.ReasonCode);
    }

    [Fact]
    public async Task One_rejection_rejects_the_request_even_after_a_first_approval()
    {
        using var factory = CreateFactory();
        using var scope = factory.Services.CreateScope();
        var approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var pending = await CreatePendingAsync(scope.ServiceProvider, "reject-after-first", ToolRisk.High);
        Assert.Equal("first_approval_recorded", (await approvals.ApproveAsync(pending.Id, ApproverA, null, "reject-first", CancellationToken.None)).ReasonCode);

        var rejected = await approvals.RejectAsync(pending.Id, ApproverB, "Not this change.", "reject-second", CancellationToken.None);

        Assert.True(rejected.Success, rejected.ReasonCode);
        Assert.Equal(ApprovalStatus.Rejected, (await db.Approvals.AsNoTracking().SingleAsync(a => a.Id == pending.Id)).Status);
        Assert.Equal("approval_not_pending", (await approvals.ApproveAsync(pending.Id, ApproverC, null, "after-reject", CancellationToken.None)).ReasonCode);
        Assert.False(await approvals.TryConsumeAsync(pending.Id, pending.Binding, CancellationToken.None));
    }

    [Fact]
    public async Task Each_decision_is_audited_with_its_approver_and_the_chain_stays_valid()
    {
        using var factory = CreateFactory();
        using var scope = factory.Services.CreateScope();
        var approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var pending = await CreatePendingAsync(scope.ServiceProvider, "audited-decisions", ToolRisk.High);
        Assert.True((await approvals.ApproveAsync(pending.Id, ApproverA, null, "audit-first", CancellationToken.None)).Success);
        Assert.True((await approvals.ApproveAsync(pending.Id, ApproverB, null, "audit-second", CancellationToken.None)).Success);

        var events = await db.AuditEvents.AsNoTracking().Where(e => e.ApprovalId == pending.Id).ToListAsync();
        var first = Assert.Single(events, e => e.EventType == "approval.first_approved");
        Assert.Equal(ApproverA, first.ActorId);
        Assert.Equal("pending_second_approval", first.Outcome);
        var final = Assert.Single(events, e => e.EventType == "approval.approved");
        Assert.Equal(ApproverB, final.ActorId);
        Assert.Equal("approved", final.Outcome);
        Assert.True((await scope.ServiceProvider.GetRequiredService<IAuditService>().VerifyChainAsync(CancellationToken.None)).Valid);
    }

    [Fact]
    public async Task Two_distinct_approvers_racing_produce_one_first_approval_and_one_final_approval()
    {
        using var factory = CreateFactory();
        PendingRequest pending;
        using (var scope = factory.Services.CreateScope())
        {
            pending = await CreatePendingAsync(scope.ServiceProvider, "race-distinct", ToolRisk.High);
        }

        var results = await Task.WhenAll(
            ApproveFromOwnScopeAsync(factory, pending.Id, ApproverA, "race-a"),
            ApproveFromOwnScopeAsync(factory, pending.Id, ApproverB, "race-b"));

        Assert.All(results, r => Assert.True(r.Success, r.ReasonCode));
        Assert.Equal(new[] { "approved", "first_approval_recorded" }, results.Select(r => r.ReasonCode).OrderBy(c => c, StringComparer.Ordinal));
        using var verify = factory.Services.CreateScope();
        var db = verify.ServiceProvider.GetRequiredService<GatewayDbContext>();
        Assert.Equal(ApprovalStatus.Approved, (await db.Approvals.AsNoTracking().SingleAsync(a => a.Id == pending.Id)).Status);
        var events = await db.AuditEvents.AsNoTracking().Where(e => e.ApprovalId == pending.Id).ToListAsync();
        Assert.Equal(1, events.Count(e => e.EventType == "approval.first_approved"));
        Assert.Equal(1, events.Count(e => e.EventType == "approval.approved"));
    }

    [Fact]
    public async Task The_same_approver_racing_counts_once()
    {
        using var factory = CreateFactory();
        PendingRequest pending;
        using (var scope = factory.Services.CreateScope())
        {
            pending = await CreatePendingAsync(scope.ServiceProvider, "race-same", ToolRisk.High);
        }

        var results = await Task.WhenAll(
            ApproveFromOwnScopeAsync(factory, pending.Id, ApproverA, "same-race-a"),
            ApproveFromOwnScopeAsync(factory, pending.Id, ApproverA, "same-race-b"));

        Assert.Equal(new[] { "distinct_approver_required", "first_approval_recorded" }, results.Select(r => r.ReasonCode).OrderBy(c => c, StringComparer.Ordinal));
        using var verify = factory.Services.CreateScope();
        var db = verify.ServiceProvider.GetRequiredService<GatewayDbContext>();
        Assert.Equal(ApprovalStatus.Pending, (await db.Approvals.AsNoTracking().SingleAsync(a => a.Id == pending.Id)).Status);
        Assert.Equal(0, await db.AuditEvents.CountAsync(e => e.ApprovalId == pending.Id && e.EventType == "approval.approved"));
        Assert.Equal(1, await db.AuditEvents.CountAsync(e => e.ApprovalId == pending.Id && e.EventType == "approval.first_approved"));
    }

    [Fact]
    public async Task A_partly_approved_request_expires_and_cannot_execute()
    {
        using var factory = CreateFactory();
        using var scope = factory.Services.CreateScope();
        var approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var pending = await CreatePendingAsync(scope.ServiceProvider, "partly-expires", ToolRisk.High);
        Assert.Equal("first_approval_recorded", (await approvals.ApproveAsync(pending.Id, ApproverA, null, "expiry-first", CancellationToken.None)).ReasonCode);

        factory.Clock.Advance(TimeSpan.FromMinutes(16));
        await approvals.ExpireDueAsync(CancellationToken.None);

        Assert.Equal(ApprovalStatus.Expired, (await db.Approvals.AsNoTracking().SingleAsync(a => a.Id == pending.Id)).Status);
        Assert.Equal("approval_expired", (await approvals.ApproveAsync(pending.Id, ApproverB, null, "expiry-second", CancellationToken.None)).ReasonCode);
        Assert.False(await approvals.TryConsumeAsync(pending.Id, pending.Binding, CancellationToken.None));
    }

    [Fact]
    public async Task Invalid_minimum_risk_refuses_startup()
    {
        var factory = CreateFactory(minimumRisk: "Low");
        var error = await Assert.ThrowsAnyAsync<Exception>(() => Task.Run(() => factory.CreateClient()));
        Assert.Contains("Gateway:Approvals:TwoApprover:MinimumRisk", error.ToString(), StringComparison.Ordinal);
        factory.Dispose();
    }
}
