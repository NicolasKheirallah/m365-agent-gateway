using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using M365Gateway.Core.Providers;

namespace M365Gateway.Infrastructure.Providers;

/// <summary>
/// Date-time arguments for the write tools (AGW-TMO-006, AGW-GRAPH-008). A value must carry an explicit offset, <c>Z</c>
/// or <c>+/-HH:MM</c>, so that a write is never placed at a time the caller did not state. The result is in UTC.
/// </summary>
internal static class ArgumentTimes
{
    // RFC 3339 date-time with an explicit offset and up to 7 fractional digits.
    private static readonly Regex OffsetDateTime = new(
        @"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d{1,7})?(Z|[+-]\d{2}:\d{2})\z",
        RegexOptions.CultureInvariant);

    /// <summary>Reads a required date-time that carries an explicit offset, and returns it in UTC.</summary>
    public static DateTimeOffset RequiredOffsetUtc(JsonElement args, string name) =>
        OptionalOffsetUtc(args, name) ?? throw Invalid($"{name} is required.");

    /// <summary>Reads an optional date-time that carries an explicit offset, and returns it in UTC. Null when absent.</summary>
    public static DateTimeOffset? OptionalOffsetUtc(JsonElement args, string name)
    {
        if (!args.TryGetProperty(name, out var value)) return null;
        var text = value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        if (text is null
            || !OffsetDateTime.IsMatch(text)
            || !DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            throw Invalid($"{name} must be an ISO-8601 date-time with an explicit UTC offset.");
        }
        return parsed.ToUniversalTime();
    }

    private static ProviderException Invalid(string message) => new("invalid_arguments", message);
}
