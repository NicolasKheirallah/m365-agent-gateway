using System.Globalization;
using Microsoft.EntityFrameworkCore;
using M365Gateway.Infrastructure.Data;

namespace M365Gateway.Infrastructure.Audit;

/// <summary>
/// Clears the stored user identifier of old audit events (AGW-SEC-011). Only events that carry a digest are cleared, and
/// only when the chain verifies in full. The digest stays, so the chain and any archive still verify. The clear and its
/// <c>audit.identity_cleared</c> event commit together. Off when <see cref="AuditIdentityOptions.ClearAfterDays"/> is 0.
/// </summary>
public sealed class AuditIdentityRetention(
    GatewayDbContext db,
    TimeProvider timeProvider,
    AuditService audit,
    AuditChainOptions options)
{
    /// <summary>Returns how many events had their identifier cleared. Returns 0 when clearing is off or the chain does not verify.</summary>
    public async Task<int> RunAsync(CancellationToken cancellationToken = default)
    {
        var days = options.Identity.ClearAfterDays;
        if (days <= 0) return 0;

        return await audit.ExecuteSerializedAsync(async ct =>
        {
            var verification = await audit.VerifyChainAsync(ct);
            if (!verification.Valid) return 0;

            var cutoff = timeProvider.GetUtcNow().ToUniversalTime().AddDays(-days);
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var cleared = await db.AuditEvents
                .Where(e => e.UserObjectDigest != null && e.UserObjectId != null && e.Timestamp < cutoff)
                .ExecuteUpdateAsync(setters => setters.SetProperty(e => e.UserObjectId, (string?)null), ct);
            if (cleared > 0)
            {
                await audit.AppendAsync(new AuditDraft
                {
                    EventType = "audit.identity_cleared",
                    ActorType = "System",
                    ActorId = "audit-maintenance",
                    Outcome = "completed",
                    Metadata = new Dictionary<string, string>
                    {
                        ["clearedEvents"] = cleared.ToString(CultureInfo.InvariantCulture),
                        ["clearAfterDays"] = days.ToString(CultureInfo.InvariantCulture),
                    },
                }, ct);
            }
            await transaction.CommitAsync(ct);
            return cleared;
        }, cancellationToken);
    }
}
