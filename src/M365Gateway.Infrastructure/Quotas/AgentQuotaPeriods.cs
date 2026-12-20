using System.Globalization;

namespace M365Gateway.Infrastructure.Quotas;

/// <summary>
/// UTC period arithmetic for per-agent call budgets (AGW-AGT-005). Days and months are UTC calendar periods, so a
/// budget resets at 00:00:00 UTC on the next day or on the first day of the next month, independent of server time zone.
/// </summary>
public static class AgentQuotaPeriods
{
    /// <summary>Largest accepted budget. Zero on the API means "no limit".</summary>
    public const int MaxLimit = 10_000_000;

    public static DateTimeOffset NextDailyReset(DateTimeOffset nowUtc)
    {
        var utc = nowUtc.ToUniversalTime();
        return new DateTimeOffset(utc.Year, utc.Month, utc.Day, 0, 0, 0, TimeSpan.Zero).AddDays(1);
    }

    public static DateTimeOffset NextMonthlyReset(DateTimeOffset nowUtc)
    {
        var utc = nowUtc.ToUniversalTime();
        return new DateTimeOffset(utc.Year, utc.Month, 1, 0, 0, 0, TimeSpan.Zero).AddMonths(1);
    }

    public static string DailyKey(DateTimeOffset nowUtc) => nowUtc.ToUniversalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string MonthlyKey(DateTimeOffset nowUtc) => nowUtc.ToUniversalTime().ToString("yyyy-MM", CultureInfo.InvariantCulture);

    /// <summary>Reset time as a fixed UTC string, so clients and audit readers see the same value.</summary>
    public static string FormatReset(DateTimeOffset resetsAt) =>
        resetsAt.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    /// <summary>Whole seconds until the reset, rounded up and never less than one.</summary>
    public static int RetryAfterSeconds(DateTimeOffset resetsAt, DateTimeOffset nowUtc) =>
        Math.Max(1, (int)Math.Ceiling((resetsAt - nowUtc).TotalSeconds));
}
