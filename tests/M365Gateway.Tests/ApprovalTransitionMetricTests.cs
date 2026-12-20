using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Approvals;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Observability;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// Collection that runs without parallelization. GatewayTelemetry.Meter is process-wide, so these tests must not share
/// the process with other tests that record approval transitions while they read the counter.
/// </summary>
[CollectionDefinition(ApprovalTransitionMetricCollection.Name, DisableParallelization = true)]
public sealed class ApprovalTransitionMetricCollection
{
    public const string Name = "ApprovalTransitionMetrics";
}

/// <summary>
/// gateway.approval.transitions counts human approval transitions with one low-cardinality tag, transition, whose values
/// are approved, partially_approved, rejected and reconciled. It is recorded only after the transition commits. Refused
/// decisions, expiry and execution outcomes record nothing.
/// </summary>
[Collection(ApprovalTransitionMetricCollection.Name)]
[Trait("Category", "Security")]
public sealed class ApprovalTransitionMetricTests
{
    private const string MetricName = "gateway.approval.transitions";
    private const string Requester = "metric-requester";
    private const string ApproverA = "aaaaaaaa-1111-4000-8000-000000000001";
    private const string ApproverB = "aaaaaaaa-1111-4000-8000-000000000002";

    private sealed record PendingRequest(string Id, ApprovalBinding Binding);

    /// <summary>Captures every transition value published while it is open.</summary>
    private sealed class TransitionRecorder : IDisposable
    {
        private readonly MeterListener listener = new();
        private readonly ConcurrentQueue<string> values = new();

        public TransitionRecorder()
        {
            listener.InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == GatewayTelemetry.SourceName && instrument.Name == MetricName)
                {
                    l.EnableMeasurementEvents(instrument);
                }
            };
            listener.SetMeasurementEventCallback<long>((_, measurement, tags, _) =>
            {
                foreach (var tag in tags)
                {
                    if (tag.Key != "transition") continue;
                    for (var i = 0; i < measurement; i++) values.Enqueue(tag.Value?.ToString() ?? string.Empty);
                }
            });
            listener.Start();
        }

        public string[] Values => values.ToArray();

        public void Dispose() => listener.Dispose();
    }

    private static TestGatewayFactory CreateFactory(bool twoApprover)
    {
        var config = new Dictionary<string, string?>();
        if (twoApprover) config["Gateway:Approvals:TwoApprover:Enabled"] = "true";
        return new TestGatewayFactory(extraConfig: config);
    }

    private static async Task<PendingRequest> CreatePendingAsync(IServiceProvider services, string suffix, ToolRisk risk)
    {
        var approvals = services.GetRequiredService<ApprovalService>();
        var db = services.GetRequiredService<GatewayDbContext>();
        var agent = await db.Agents.AsNoTracking().FirstAsync();
        var binding = new ApprovalBinding(
            agent.Id, agent.PolicyId, 1, agent.ConnectionId, "tenant-metric", Requester,
            "metric-client", AuthenticationMode.OnBehalfOf, "m365_send_email", "1.0.0", "metric-hash-" + suffix);
        var pending = await approvals.CreatePendingAsync(binding, "{}", 15, "metric-create-" + suffix, CancellationToken.None, risk);
        return new PendingRequest(pending.Id, binding);
    }

    [Fact]
    public async Task A_single_approval_records_one_approved_transition()
    {
        using var factory = CreateFactory(twoApprover: false);
        using var scope = factory.Services.CreateScope();
        var approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();
        var pending = await CreatePendingAsync(scope.ServiceProvider, "single", ToolRisk.High);
        using var recorder = new TransitionRecorder();

        var result = await approvals.ApproveAsync(pending.Id, ApproverA, null, "metric-approve-single", CancellationToken.None);

        Assert.True(result.Success, result.ReasonCode);
        Assert.Equal(new[] { "approved" }, recorder.Values);
    }

    [Fact]
    public async Task A_two_approver_request_records_partially_approved_after_the_first_and_approved_after_the_second()
    {
        using var factory = CreateFactory(twoApprover: true);
        using var scope = factory.Services.CreateScope();
        var approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();
        var pending = await CreatePendingAsync(scope.ServiceProvider, "two", ToolRisk.High);
        using var recorder = new TransitionRecorder();

        var first = await approvals.ApproveAsync(pending.Id, ApproverA, null, "metric-approve-first", CancellationToken.None);
        Assert.True(first.Success, first.ReasonCode);
        Assert.Equal(new[] { "partially_approved" }, recorder.Values);

        var second = await approvals.ApproveAsync(pending.Id, ApproverB, null, "metric-approve-second", CancellationToken.None);
        Assert.True(second.Success, second.ReasonCode);
        Assert.Equal(new[] { "partially_approved", "approved" }, recorder.Values);
    }

    [Fact]
    public async Task A_rejection_records_one_rejected_transition()
    {
        using var factory = CreateFactory(twoApprover: true);
        using var scope = factory.Services.CreateScope();
        var approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();
        var pending = await CreatePendingAsync(scope.ServiceProvider, "reject", ToolRisk.High);
        using var recorder = new TransitionRecorder();

        var result = await approvals.RejectAsync(pending.Id, ApproverA, "Not this change.", "metric-reject", CancellationToken.None);

        Assert.True(result.Success, result.ReasonCode);
        Assert.Equal(new[] { "rejected" }, recorder.Values);
    }

    [Fact]
    public async Task A_reconciliation_records_one_reconciled_transition()
    {
        using var factory = CreateFactory(twoApprover: false);
        using var scope = factory.Services.CreateScope();
        var approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();
        var pending = await CreatePendingAsync(scope.ServiceProvider, "reconcile", ToolRisk.High);
        var approved = await approvals.ApproveAsync(pending.Id, ApproverA, null, "metric-reconcile-approve", CancellationToken.None);
        Assert.True(approved.Success, approved.ReasonCode);
        Assert.True(await approvals.TryConsumeAsync(pending.Id, pending.Binding, CancellationToken.None));
        await approvals.MarkFailedAsync(approved.Approval!, ApprovalStatus.Indeterminate, "write_outcome_indeterminate", "metric-reconcile-fail", CancellationToken.None);
        using var recorder = new TransitionRecorder();

        var result = await approvals.ReconcileAsync(
            pending.Id, ApproverB, ApprovalReconciliationOutcome.ConfirmedNotExecuted,
            "The event does not exist in the calendar.", "metric-reconcile", CancellationToken.None);

        Assert.True(result.Success, result.ReasonCode);
        Assert.Equal(new[] { "reconciled" }, recorder.Values);
    }

    [Fact]
    public async Task Refused_decisions_and_expiry_record_no_transition()
    {
        using var factory = CreateFactory(twoApprover: true);
        using var scope = factory.Services.CreateScope();
        var approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();
        var selfPending = await CreatePendingAsync(scope.ServiceProvider, "refused-self", ToolRisk.High);
        var repeatPending = await CreatePendingAsync(scope.ServiceProvider, "refused-repeat", ToolRisk.High);
        using var recorder = new TransitionRecorder();

        var selfApproval = await approvals.ApproveAsync(selfPending.Id, Requester, null, "metric-refused-self", CancellationToken.None);
        Assert.False(selfApproval.Success);
        Assert.Empty(recorder.Values);

        var firstOfRepeat = await approvals.ApproveAsync(repeatPending.Id, ApproverA, null, "metric-refused-first", CancellationToken.None);
        Assert.True(firstOfRepeat.Success, firstOfRepeat.ReasonCode);
        var repeated = await approvals.ApproveAsync(repeatPending.Id, ApproverA, null, "metric-refused-repeat", CancellationToken.None);
        Assert.False(repeated.Success);
        Assert.Equal("distinct_approver_required", repeated.ReasonCode);
        Assert.Equal(new[] { "partially_approved" }, recorder.Values);

        factory.Clock.Advance(TimeSpan.FromMinutes(20));
        var expired = await approvals.ExpireDueAsync(CancellationToken.None);
        Assert.True(expired >= 1, "Expected at least one approval to expire.");
        Assert.Equal(new[] { "partially_approved" }, recorder.Values);
    }
}
