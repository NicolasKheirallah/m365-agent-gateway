using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using M365Gateway.Core.Auth;
using M365Gateway.Infrastructure.Approvals;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// Operator reconciliation of an Indeterminate write (AGW-APR-009). An Approver or Administrator records the verified
/// outcome with a note. Reconciliation never executes anything, is audited, is final, and is refused to the requesting
/// user under the same rule as self-approval.
/// </summary>
[Trait("Category", "Security")]
public sealed class ApprovalReconciliationTests
{
    private const string Requester = "reconcile-requester";

    [Fact]
    [Trait("Category", "Security")]
    public async Task Confirmed_executed_is_recorded_with_the_operator_note_and_audited_and_keeps_the_failure_code()
    {
        using var factory = new TestGatewayFactory();
        using var scope = factory.Services.CreateScope();
        var approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var approvalId = await IndeterminateApprovalAsync(scope.ServiceProvider, "confirm-executed");

        var result = await approvals.ReconcileAsync(
            approvalId, "reconciler-one", ApprovalReconciliationOutcome.ConfirmedExecuted,
            "Checked the mailbox: the message is in Sent Items.", "reconcile-executed", CancellationToken.None);

        Assert.True(result.Success, result.ReasonCode);
        Assert.Equal("reconciled", result.ReasonCode);
        var stored = await db.Approvals.AsNoTracking().SingleAsync(a => a.Id == approvalId);
        Assert.Equal(ApprovalStatus.ConfirmedExecuted, stored.Status);
        Assert.Equal("reconciler-one", stored.ReconciledBy);
        Assert.NotNull(stored.ReconciledAt);
        Assert.Equal("Checked the mailbox: the message is in Sent Items.", stored.ReconciliationNote);
        Assert.Equal("write_outcome_indeterminate", stored.FailureCode);

        var audit = await db.AuditEvents.AsNoTracking().SingleAsync(e => e.EventType == "approval.reconciled" && e.ApprovalId == approvalId);
        Assert.Equal("confirmed_executed", audit.Outcome);
        Assert.Equal("operator_reconciled", audit.ReasonCode);
        Assert.Equal("reconciler-one", audit.ActorId);
        Assert.Equal("reconcile-executed", audit.CorrelationId);
        Assert.Contains("Sent Items", audit.MetadataJson);
        Assert.True((await scope.ServiceProvider.GetRequiredService<M365Gateway.Infrastructure.Audit.IAuditService>()
            .VerifyChainAsync(CancellationToken.None)).Valid);
    }

    [Fact]
    [Trait("Category", "Security")]
    public async Task Confirmed_not_executed_is_recorded_and_audited()
    {
        using var factory = new TestGatewayFactory();
        using var scope = factory.Services.CreateScope();
        var approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var approvalId = await IndeterminateApprovalAsync(scope.ServiceProvider, "confirm-not-executed");

        var result = await approvals.ReconcileAsync(
            approvalId, "reconciler-two", ApprovalReconciliationOutcome.ConfirmedNotExecuted,
            "The event does not exist in the calendar.", "reconcile-not-executed", CancellationToken.None);

        Assert.True(result.Success, result.ReasonCode);
        var stored = await db.Approvals.AsNoTracking().SingleAsync(a => a.Id == approvalId);
        Assert.Equal(ApprovalStatus.ConfirmedNotExecuted, stored.Status);
        Assert.Equal("reconciler-two", stored.ReconciledBy);
        var audit = await db.AuditEvents.AsNoTracking().SingleAsync(e => e.EventType == "approval.reconciled" && e.ApprovalId == approvalId);
        Assert.Equal("confirmed_not_executed", audit.Outcome);
    }

    [Fact]
    [Trait("Category", "Security")]
    public async Task A_note_is_required_and_limited_to_500_characters_and_a_refusal_changes_nothing()
    {
        using var factory = new TestGatewayFactory();
        using var scope = factory.Services.CreateScope();
        var approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var approvalId = await IndeterminateApprovalAsync(scope.ServiceProvider, "note-rules");

        foreach (var note in new[] { null, "", "   " })
        {
            var refused = await approvals.ReconcileAsync(approvalId, "reconciler-note", ApprovalReconciliationOutcome.ConfirmedExecuted, note, "reconcile-note", CancellationToken.None);
            Assert.False(refused.Success);
            Assert.Equal("reconciliation_note_required", refused.ReasonCode);
        }
        var tooLong = await approvals.ReconcileAsync(approvalId, "reconciler-note", ApprovalReconciliationOutcome.ConfirmedExecuted, new string('x', 501), "reconcile-note", CancellationToken.None);
        Assert.False(tooLong.Success);
        Assert.Equal("reconciliation_note_too_long", tooLong.ReasonCode);

        var exactlyMax = await approvals.ReconcileAsync(approvalId, "reconciler-note", ApprovalReconciliationOutcome.ConfirmedExecuted, new string('x', 500), "reconcile-note", CancellationToken.None);
        Assert.True(exactlyMax.Success, exactlyMax.ReasonCode);

        var stored = await db.Approvals.AsNoTracking().SingleAsync(a => a.Id == approvalId);
        Assert.Equal(ApprovalStatus.ConfirmedExecuted, stored.Status);
        Assert.Equal(500, stored.ReconciliationNote!.Length);
        Assert.Equal(1, await db.AuditEvents.CountAsync(e => e.EventType == "approval.reconciled" && e.ApprovalId == approvalId));
    }

    [Fact]
    [Trait("Category", "Security")]
    public async Task Only_indeterminate_approvals_can_be_reconciled()
    {
        using var factory = new TestGatewayFactory();
        using var scope = factory.Services.CreateScope();
        var approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var agent = await db.Agents.AsNoTracking().FirstAsync();
        var pendingBinding = new ApprovalBinding(agent.Id, agent.PolicyId, 1, agent.ConnectionId, "tenant-reconcile", "pending-user",
            "reconcile-client", AuthenticationMode.OnBehalfOf, "m365_send_email", "1.0.0", "reconcile-pending-hash");
        var pending = await approvals.CreatePendingAsync(pendingBinding, "{}", 15, "reconcile-pending", CancellationToken.None);

        var result = await approvals.ReconcileAsync(pending.Id, "reconciler-state", ApprovalReconciliationOutcome.ConfirmedNotExecuted, "Not a write that ran.", "reconcile-pending", CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal("approval_not_indeterminate", result.ReasonCode);
        Assert.Equal(ApprovalStatus.Pending, (await db.Approvals.AsNoTracking().SingleAsync(a => a.Id == pending.Id)).Status);
        Assert.Equal(0, await db.AuditEvents.CountAsync(e => e.EventType == "approval.reconciled" && e.ApprovalId == pending.Id));
    }

    [Fact]
    [Trait("Category", "Security")]
    public async Task The_requesting_user_cannot_reconcile_their_own_write_under_the_self_approval_rule()
    {
        using var factory = new TestGatewayFactory();
        using var scope = factory.Services.CreateScope();
        var approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var approvalId = await IndeterminateApprovalAsync(scope.ServiceProvider, "self-reconcile", requester: "Self-Reconcile-User");

        var denied = await approvals.ReconcileAsync(approvalId, "  SELF-RECONCILE-USER ", ApprovalReconciliationOutcome.ConfirmedExecuted, "Checked it myself.", "reconcile-self", CancellationToken.None);

        Assert.False(denied.Success);
        Assert.Equal("self_reconciliation_forbidden", denied.ReasonCode);
        var unchanged = await db.Approvals.AsNoTracking().SingleAsync(a => a.Id == approvalId);
        Assert.Equal(ApprovalStatus.Indeterminate, unchanged.Status);
        Assert.Null(unchanged.ReconciledBy);
        Assert.Contains(await db.AuditEvents.AsNoTracking().Where(e => e.ApprovalId == approvalId).ToListAsync(),
            e => e.EventType == "approval.self_reconciliation_denied" && e.Outcome == "denied" &&
                 e.ReasonCode == "self_reconciliation_forbidden" && e.ActorId == "  SELF-RECONCILE-USER ");

        var allowed = await approvals.ReconcileAsync(approvalId, "independent-reviewer", ApprovalReconciliationOutcome.ConfirmedExecuted, "Checked by a second person.", "reconcile-independent", CancellationToken.None);
        Assert.True(allowed.Success, allowed.ReasonCode);
    }

    [Fact]
    [Trait("Category", "Security")]
    public async Task A_reconciled_approval_is_final_and_cannot_be_reopened_or_reconciled_again()
    {
        using var factory = new TestGatewayFactory();
        using var scope = factory.Services.CreateScope();
        var approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var approvalId = await IndeterminateApprovalAsync(scope.ServiceProvider, "final");
        Assert.True((await approvals.ReconcileAsync(approvalId, "first-reconciler", ApprovalReconciliationOutcome.ConfirmedExecuted, "First verdict.", "reconcile-first", CancellationToken.None)).Success);

        var again = await approvals.ReconcileAsync(approvalId, "second-reconciler", ApprovalReconciliationOutcome.ConfirmedNotExecuted, "Changed my mind.", "reconcile-second", CancellationToken.None);
        Assert.False(again.Success);
        Assert.Equal("approval_not_indeterminate", again.ReasonCode);

        var stored = await db.Approvals.AsNoTracking().SingleAsync(a => a.Id == approvalId);
        Assert.Equal(ApprovalStatus.ConfirmedExecuted, stored.Status);
        Assert.Equal("first-reconciler", stored.ReconciledBy);
        Assert.Equal("First verdict.", stored.ReconciliationNote);

        var approve = await approvals.ApproveAsync(approvalId, "another-admin", "late", "reconcile-late-approve", CancellationToken.None);
        Assert.False(approve.Success);
        Assert.Equal("approval_not_pending", approve.ReasonCode);
        Assert.False(await approvals.TryConsumeAsync(approvalId, BindingOf(stored), CancellationToken.None));
        Assert.Null(await approvals.FindApprovedForExecutionAsync(BindingOf(stored), CancellationToken.None));
        Assert.Equal(1, await db.AuditEvents.CountAsync(e => e.EventType == "approval.reconciled" && e.ApprovalId == approvalId));
    }

    [Fact]
    [Trait("Category", "Security")]
    public async Task Reconciliation_never_reopens_the_write_and_a_retry_needs_a_new_approval()
    {
        using var factory = new TestGatewayFactory();
        using var scope = factory.Services.CreateScope();
        var approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var approvalId = await IndeterminateApprovalAsync(scope.ServiceProvider, "no-reexecute");
        var stored = await db.Approvals.AsNoTracking().SingleAsync(a => a.Id == approvalId);
        Assert.True((await approvals.ReconcileAsync(approvalId, "reviewer-x", ApprovalReconciliationOutcome.ConfirmedNotExecuted, "Nothing was sent.", "reconcile-retry", CancellationToken.None)).Success);

        var retry = await approvals.CreatePendingAsync(BindingOf(stored), "{}", 15, "reconcile-retry-request", CancellationToken.None);

        Assert.NotEqual(approvalId, retry.Id);
        Assert.Equal(ApprovalStatus.Pending, retry.Status);
        Assert.Equal(ApprovalStatus.ConfirmedNotExecuted, (await db.Approvals.AsNoTracking().SingleAsync(a => a.Id == approvalId)).Status);
    }

    [Fact]
    [Trait("Category", "Security")]
    public async Task Reconcile_endpoint_is_approver_only_maps_refusals_to_status_codes_and_shows_the_record()
    {
        using var factory = new TestGatewayFactory();
        string approvalId;
        using (var scope = factory.Services.CreateScope())
        {
            approvalId = await IndeterminateApprovalAsync(scope.ServiceProvider, "http-reconcile");
        }
        using var admin = factory.CreateAdminClient();
        using var agentHttp = factory.CreateAgentClient();

        using var byAgent = await agentHttp.PostAsJsonAsync($"/api/admin/approvals/{approvalId}/reconcile",
            new { outcome = "confirmedExecuted", note = "Agent trying to verify its own write." });
        Assert.Equal(HttpStatusCode.Forbidden, byAgent.StatusCode);

        using var invalidOutcome = await admin.PostAsJsonAsync($"/api/admin/approvals/{approvalId}/reconcile",
            new { outcome = "approved", note = "Not an outcome." });
        Assert.Equal(HttpStatusCode.BadRequest, invalidOutcome.StatusCode);
        Assert.Equal("invalid_reconciliation_outcome", await CodeAsync(invalidOutcome));

        using var noNote = await admin.PostAsJsonAsync($"/api/admin/approvals/{approvalId}/reconcile",
            new { outcome = "confirmedExecuted", note = " " });
        Assert.Equal(HttpStatusCode.BadRequest, noNote.StatusCode);
        Assert.Equal("reconciliation_note_required", (await ReadDecisionAsync(noNote)).GetProperty("reasonCode").GetString());

        using var ok = await admin.PostAsJsonAsync($"/api/admin/approvals/{approvalId}/reconcile",
            new { outcome = "confirmedNotExecuted", note = "Verified in the target system." });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var okBody = await ReadDecisionAsync(ok);
        Assert.True(okBody.GetProperty("success").GetBoolean());
        Assert.Equal("confirmedNotExecuted", okBody.GetProperty("approval").GetProperty("status").GetString());
        Assert.Equal("Verified in the target system.", okBody.GetProperty("approval").GetProperty("reconciliationNote").GetString());
        Assert.Equal("bootstrap-admin", okBody.GetProperty("approval").GetProperty("reconciledBy").GetString());

        using var again = await admin.PostAsJsonAsync($"/api/admin/approvals/{approvalId}/reconcile",
            new { outcome = "confirmedExecuted", note = "Second attempt." });
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("approval_not_indeterminate", (await ReadDecisionAsync(again)).GetProperty("reasonCode").GetString());

        using var detailJson = JsonDocument.Parse(await admin.GetStringAsync($"/api/admin/approvals/{approvalId}"));
        var detail = detailJson.RootElement.GetProperty("approval");
        Assert.Equal("confirmedNotExecuted", detail.GetProperty("status").GetString());
        Assert.Equal("Verified in the target system.", detail.GetProperty("reconciliationNote").GetString());
        Assert.NotEqual(JsonValueKind.Null, detail.GetProperty("reconciledAt").ValueKind);

        using var missing = await admin.PostAsJsonAsync("/api/admin/approvals/apr_missing/reconcile",
            new { outcome = "confirmedExecuted", note = "No such approval." });
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    [Trait("Category", "Security")]
    public async Task The_administrator_who_requested_the_write_is_refused_over_http_with_forbidden()
    {
        using var factory = new TestGatewayFactory();
        string approvalId;
        using (var scope = factory.Services.CreateScope())
        {
            // The bootstrap administrator's identity is "bootstrap-admin", the value the HTTP layer uses for it.
            approvalId = await IndeterminateApprovalAsync(scope.ServiceProvider, "http-self", requester: "bootstrap-admin");
        }
        using var admin = factory.CreateAdminClient();

        using var self = await admin.PostAsJsonAsync($"/api/admin/approvals/{approvalId}/reconcile",
            new { outcome = "confirmedExecuted", note = "Checked by the requester." });

        Assert.Equal(HttpStatusCode.Forbidden, self.StatusCode);
        Assert.Equal("self_reconciliation_forbidden", (await ReadDecisionAsync(self)).GetProperty("reasonCode").GetString());
    }

    [Fact]
    [Trait("Category", "Security")]
    public async Task Reconciliation_statuses_are_terminal_for_the_expiry_sweep_and_appear_in_history()
    {
        using var factory = new TestGatewayFactory();
        string approvalId;
        using (var scope = factory.Services.CreateScope())
        {
            var approvals = scope.ServiceProvider.GetRequiredService<ApprovalService>();
            approvalId = await IndeterminateApprovalAsync(scope.ServiceProvider, "history");
            Assert.True((await approvals.ReconcileAsync(approvalId, "history-reviewer", ApprovalReconciliationOutcome.ConfirmedExecuted, "Verified.", "reconcile-history", CancellationToken.None)).Success);
            factory.Clock.Advance(TimeSpan.FromDays(2));
            await approvals.ExpireDueAsync(CancellationToken.None);
        }
        using var admin = factory.CreateAdminClient();

        using var historyJson = JsonDocument.Parse(await admin.GetStringAsync("/api/admin/approvals?status=history"));
        Assert.Contains(historyJson.RootElement.EnumerateArray(), item =>
            item.GetProperty("id").GetString() == approvalId && item.GetProperty("status").GetString() == "confirmedExecuted");
        using var stillReconciled = JsonDocument.Parse(await admin.GetStringAsync($"/api/admin/approvals/{approvalId}"));
        Assert.Equal("confirmedExecuted", stillReconciled.RootElement.GetProperty("approval").GetProperty("status").GetString());
    }

    // ------------------------------------------------------------------ helpers

    private static ApprovalBinding BindingOf(ApprovalEntity approval) => new(
        approval.AgentId, approval.PolicyId, approval.PolicyVersion, approval.ConnectionId, approval.TenantId,
        approval.UserObjectId, approval.ClientAppId, approval.AuthenticationMode, approval.ToolName, approval.ToolVersion,
        approval.ArgumentsHash);

    /// <summary>Creates an approval, approves it by a different administrator, consumes it and records an Indeterminate failure.</summary>
    private static async Task<string> IndeterminateApprovalAsync(IServiceProvider services, string suffix, string requester = Requester)
    {
        var approvals = services.GetRequiredService<ApprovalService>();
        var db = services.GetRequiredService<GatewayDbContext>();
        var agent = await db.Agents.AsNoTracking().FirstAsync();
        var binding = new ApprovalBinding(
            agent.Id, agent.PolicyId, 1, agent.ConnectionId, "tenant-reconcile", requester,
            "reconcile-client", AuthenticationMode.OnBehalfOf, "m365_send_email", "1.0.0", "reconcile-hash-" + suffix);
        var pending = await approvals.CreatePendingAsync(binding, "{}", 15, "reconcile-create-" + suffix, CancellationToken.None);
        var approved = await approvals.ApproveAsync(pending.Id, "approver-" + suffix, "Reviewed.", "reconcile-approve-" + suffix, CancellationToken.None);
        Assert.True(approved.Success, approved.ReasonCode);
        Assert.True(await approvals.TryConsumeAsync(pending.Id, binding, CancellationToken.None));
        await approvals.MarkFailedAsync(approved.Approval!, ApprovalStatus.Indeterminate, "write_outcome_indeterminate", "reconcile-fail-" + suffix, CancellationToken.None);
        return pending.Id;
    }

    private static async Task<JsonElement> ReadDecisionAsync(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.Clone();
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("code").GetString();
    }
}
