using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using M365Gateway.Infrastructure.Audit;
using M365Gateway.Infrastructure.Data;

namespace M365Gateway.Infrastructure.Approvals;

/// <summary>
/// Startup recovery for approved writes that a crash or forced stop interrupted (AGW-FND-003). An approval is consumed
/// immediately before the provider call. If the process stops before that call's outcome is recorded, the approval stays
/// Consumed forever. At startup nothing in this process is running, so each such approval is recorded Indeterminate with
/// the code interrupted_by_restart. It is never executed again, and an operator settles it through AGW-APR-009.
/// Single-node SQLite deployments (ADR-0006) make this safe; a second process on the same database would see its own
/// in-flight writes marked Indeterminate, which is conservative and still never re-executes anything.
/// </summary>
public static class InterruptedApprovalRecovery
{
    public const string FailureCode = "interrupted_by_restart";

    /// <summary>Marks every Consumed approval Indeterminate, audits each change and returns how many changed. Idempotent.</summary>
    public static async Task<int> RecoverAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var audit = scope.ServiceProvider.GetRequiredService<IAuditService>();
        var time = scope.ServiceProvider.GetRequiredService<TimeProvider>();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(InterruptedApprovalRecovery));

        var recovered = await audit.ExecuteSerializedAsync(async ct =>
        {
            var stranded = await db.Approvals.AsNoTracking()
                .Where(a => a.Status == ApprovalStatus.Consumed)
                .ToListAsync(ct);
            if (stranded.Count == 0) return 0;

            var now = time.GetUtcNow();
            var changed = 0;
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            foreach (var approval in stranded)
            {
                var updated = await db.Approvals
                    .Where(a => a.Id == approval.Id && a.Status == ApprovalStatus.Consumed)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(a => a.Status, ApprovalStatus.Indeterminate)
                        .SetProperty(a => a.FailureCode, FailureCode)
                        .SetProperty(a => a.CompletedAt, now), ct);
                if (updated != 1) continue;

                changed++;
                await audit.AppendAsync(new AuditDraft
                {
                    EventType = "approval.execution_failed",
                    ActorType = "System",
                    ActorId = "approval-recovery",
                    AgentId = approval.AgentId,
                    TenantId = approval.TenantId,
                    UserObjectId = approval.UserObjectId,
                    ToolName = approval.ToolName,
                    Operation = "write",
                    AuthenticationMode = approval.AuthenticationMode.ToString(),
                    PolicyId = approval.PolicyId,
                    PolicyVersion = approval.PolicyVersion,
                    ApprovalId = approval.Id,
                    Outcome = "indeterminate",
                    ReasonCode = FailureCode,
                    Metadata = new Dictionary<string, string>
                    {
                        ["previousStatus"] = ApprovalStatus.Consumed.ToString().ToLowerInvariant(),
                        ["toolVersion"] = approval.ToolVersion,
                    },
                }, ct);
            }
            await transaction.CommitAsync(ct);
            return changed;
        }, cancellationToken);

        if (recovered > 0)
        {
            logger.LogWarning("{Count} approved write(s) were interrupted by a restart. They are recorded Indeterminate and will not run again.", recovered);
        }
        return recovered;
    }
}
