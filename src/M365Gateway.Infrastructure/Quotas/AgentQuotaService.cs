using Microsoft.EntityFrameworkCore;
using M365Gateway.Infrastructure.Data;

namespace M365Gateway.Infrastructure.Quotas;

/// <summary>The configured per-agent budgets. A null value means that period has no limit.</summary>
public sealed record AgentQuotaLimits(int? Daily, int? Monthly)
{
    public bool IsConfigured => Daily is not null || Monthly is not null;
}

/// <summary>The budget that refused a call, with the UTC time at which it resets.</summary>
public sealed record AgentQuotaRefusal(string Period, DateTimeOffset ResetsAt);

public sealed record AgentQuotaDecision(bool Allowed, AgentQuotaRefusal? Refusal)
{
    public static AgentQuotaDecision Ok { get; } = new(true, null);
}

/// <summary>
/// Persisted per-agent call budgets for UTC days and months (AGW-AGT-005). Counters survive restarts.
/// <see cref="ReserveAsync"/> checks and increments every configured period in one transaction, so concurrent calls
/// cannot exceed a limit and a refusal leaves every counter unchanged.
/// </summary>
public sealed class AgentQuotaService(GatewayDbContext db)
{
    /// <summary>
    /// Read-only check used before approval requests are created. It does not reserve anything: the reservation
    /// made by <see cref="ReserveAsync"/> is the authoritative decision.
    /// </summary>
    public async Task<AgentQuotaDecision> CheckAsync(string agentId, AgentQuotaLimits limits, DateTimeOffset nowUtc, CancellationToken cancellationToken)
    {
        if (!limits.IsConfigured) return AgentQuotaDecision.Ok;
        foreach (var period in PeriodsFor(limits, nowUtc))
        {
            var used = await db.AgentQuotaCounters.AsNoTracking()
                .Where(c => c.AgentId == agentId && c.Period == period.Name && c.PeriodKey == period.Key)
                .Select(c => c.CallCount)
                .SingleOrDefaultAsync(cancellationToken);
            if (used >= period.Limit) return new AgentQuotaDecision(false, new AgentQuotaRefusal(period.Label, period.ResetsAt));
        }
        return AgentQuotaDecision.Ok;
    }

    /// <summary>
    /// Atomically counts one call against every configured period. If any period is exhausted, the transaction is
    /// rolled back and no counter changes.
    /// </summary>
    public async Task<AgentQuotaDecision> ReserveAsync(string agentId, AgentQuotaLimits limits, DateTimeOffset nowUtc, CancellationToken cancellationToken)
    {
        if (!limits.IsConfigured) return AgentQuotaDecision.Ok;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        foreach (var period in PeriodsFor(limits, nowUtc))
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO AgentQuotaCounters (AgentId, Period, PeriodKey, CallCount) VALUES ({agentId}, {period.Name}, {period.Key}, 0) ON CONFLICT (AgentId, Period, PeriodKey) DO NOTHING",
                cancellationToken);
            // The limit is checked in the same statement as the increment, so no read-then-write race is possible.
            var updated = await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE AgentQuotaCounters SET CallCount = CallCount + 1 WHERE AgentId = {agentId} AND Period = {period.Name} AND PeriodKey = {period.Key} AND CallCount < {period.Limit}",
                cancellationToken);
            if (updated != 1)
            {
                await transaction.RollbackAsync(cancellationToken);
                return new AgentQuotaDecision(false, new AgentQuotaRefusal(period.Label, period.ResetsAt));
            }
        }
        await transaction.CommitAsync(cancellationToken);
        return AgentQuotaDecision.Ok;
    }

    /// <summary>
    /// Returns the call counted by <see cref="ReserveAsync"/> when the gateway then decides not to run the provider
    /// (for example because the approval it was reserved for could no longer be consumed).
    /// </summary>
    public async Task ReleaseAsync(string agentId, AgentQuotaLimits limits, DateTimeOffset reservedAtUtc, CancellationToken cancellationToken)
    {
        if (!limits.IsConfigured) return;
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        foreach (var period in PeriodsFor(limits, reservedAtUtc))
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE AgentQuotaCounters SET CallCount = CallCount - 1 WHERE AgentId = {agentId} AND Period = {period.Name} AND PeriodKey = {period.Key} AND CallCount > 0",
                cancellationToken);
        }
        await transaction.CommitAsync(cancellationToken);
    }

    private static IEnumerable<Period> PeriodsFor(AgentQuotaLimits limits, DateTimeOffset nowUtc)
    {
        if (limits.Daily is { } daily)
        {
            yield return new Period("day", AgentQuotaPeriods.DailyKey(nowUtc), daily, AgentQuotaPeriods.NextDailyReset(nowUtc));
        }
        if (limits.Monthly is { } monthly)
        {
            yield return new Period("month", AgentQuotaPeriods.MonthlyKey(nowUtc), monthly, AgentQuotaPeriods.NextMonthlyReset(nowUtc));
        }
    }

    private sealed record Period(string Name, string Key, int Limit, DateTimeOffset ResetsAt)
    {
        /// <summary>Name shown to clients in refusals ("daily" or "monthly"). Name is the stored period code.</summary>
        public string Label => Name == "day" ? "daily" : "monthly";
    }
}
