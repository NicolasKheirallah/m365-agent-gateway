using System.Globalization;
using System.Text.Json;
using M365Gateway.Core.Providers;

namespace M365Gateway.Infrastructure.Providers;

/// <summary>
/// AGW-TMO-005. Argument checks shared by the Graph provider and the synthetic mock, so both refuse the same inputs
/// before any Graph call or synthetic lookup. Addresses are bounded at ten and windows at 14 days, which keeps each
/// response small and each request to one bounded window.
/// </summary>
internal static class SchedulingArguments
{
    /// <summary>Most addresses one call may name.</summary>
    public const int MaxAddresses = 10;

    /// <summary>Longest window one call may ask about.</summary>
    public static readonly TimeSpan MaxWindow = TimeSpan.FromDays(14);

    /// <summary>Reads a required array of one to ten email addresses. Each entry must be a plausible address.</summary>
    public static List<string> Addresses(JsonElement args, string name)
    {
        if (!args.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array)
        {
            throw Invalid($"{name} must be an array of email addresses.");
        }

        var addresses = new List<string>();
        foreach (var element in value.EnumerateArray())
        {
            var address = element.ValueKind == JsonValueKind.String ? element.GetString() : null;
            if (!IsAddress(address)) throw Invalid($"{name} must contain only email addresses.");
            addresses.Add(address!);
        }

        if (addresses.Count is < 1 or > MaxAddresses) throw Invalid($"{name} must contain 1 to {MaxAddresses} addresses.");
        return addresses;
    }

    /// <summary>Reads the required <c>start</c> and <c>end</c>. The window must be positive and at most 14 days long.</summary>
    public static (DateTimeOffset Start, DateTimeOffset End) Window(JsonElement args)
    {
        var start = ParseUtc(args, "start");
        var end = ParseUtc(args, "end");
        if (end <= start) throw Invalid("end must be after start.");
        if (end - start > MaxWindow) throw Invalid("The requested window must not exceed 14 days.");
        return (start, end);
    }

    /// <summary>Reads an optional integer between <paramref name="min"/> and <paramref name="max"/>.</summary>
    public static int BoundedInt(JsonElement args, string name, int defaultValue, int min, int max)
    {
        if (!args.TryGetProperty(name, out var value)) return defaultValue;
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var number) || number < min || number > max)
        {
            throw Invalid($"{name} must be {min} to {max}.");
        }
        return number;
    }

    private static bool IsAddress(string? value) =>
        value is { Length: >= 3 and <= 254 }
        && value.Count(c => c == '@') == 1
        && !value.StartsWith('@')
        && !value.EndsWith('@')
        && !value.Any(char.IsWhiteSpace);

    private static DateTimeOffset ParseUtc(JsonElement args, string name)
    {
        if (!args.TryGetProperty(name, out var value)
            || value.ValueKind != JsonValueKind.String
            || !DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
        {
            throw Invalid($"{name} must be an ISO-8601 date-time.");
        }
        return parsed;
    }

    private static ProviderException Invalid(string message) => new("invalid_arguments", message);
}
