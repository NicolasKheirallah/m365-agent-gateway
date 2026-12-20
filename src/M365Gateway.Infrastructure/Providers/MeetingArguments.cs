using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using M365Gateway.Core.Providers;

namespace M365Gateway.Infrastructure.Providers;

/// <summary>
/// AGW-TMO-006. Argument checks shared by the Graph provider and the synthetic mock, so both refuse the same inputs
/// before any Graph call or synthetic result. Attendees are bounded at ten, a meeting lasts 15 minutes to 24 hours, and
/// both times must carry an explicit offset, so the event is never placed in a time zone the caller did not state.
/// </summary>
internal static class MeetingArguments
{
    /// <summary>Most attendees one meeting may name.</summary>
    public const int MaxAttendees = 10;

    /// <summary>Shortest meeting that may be created.</summary>
    public static readonly TimeSpan MinLength = TimeSpan.FromMinutes(15);

    /// <summary>Longest meeting that may be created.</summary>
    public static readonly TimeSpan MaxLength = TimeSpan.FromHours(24);

    // RFC 3339 date-time with an explicit offset (Z or +/-HH:MM) and up to 7 fractional digits.
    private static readonly Regex OffsetDateTime = new(
        @"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d{1,7})?(Z|[+-]\d{2}:\d{2})\z",
        RegexOptions.CultureInvariant);

    // One '@', no whitespace, and no leading or trailing '@'.
    private static readonly Regex Address = new(@"^[^\s@]+@[^\s@]+\z", RegexOptions.CultureInvariant);

    /// <summary>The required subject, 1 to 200 characters.</summary>
    public static string Subject(JsonElement args)
    {
        var subject = RequiredString(args, "subject");
        if (subject.Length is < 1 or > 200) throw Invalid("subject must be 1-200 characters.");
        return subject;
    }

    /// <summary>The required attendee list: one to ten plausible email addresses, in the order given.</summary>
    public static List<string> Attendees(JsonElement args)
    {
        if (!args.TryGetProperty("attendees", out var value) || value.ValueKind != JsonValueKind.Array)
        {
            throw Invalid("attendees must be an array of email addresses.");
        }

        var attendees = new List<string>();
        foreach (var element in value.EnumerateArray())
        {
            var address = element.ValueKind == JsonValueKind.String ? element.GetString() : null;
            if (address is null || address.Length is < 3 or > 254 || !Address.IsMatch(address))
            {
                throw Invalid("attendees must contain only email addresses.");
            }
            attendees.Add(address);
        }

        if (attendees.Count is < 1 or > MaxAttendees) throw Invalid($"attendees must contain 1 to {MaxAttendees} addresses.");
        return attendees;
    }

    /// <summary>
    /// The required <c>start</c> and <c>end</c>. Each must carry an explicit offset, and the result is in UTC. The
    /// meeting must end after it starts and last between 15 minutes and 24 hours.
    /// </summary>
    public static (DateTimeOffset Start, DateTimeOffset End) Window(JsonElement args)
    {
        var start = OffsetTime(args, "start");
        var end = OffsetTime(args, "end");
        if (end <= start) throw Invalid("end must be after start.");
        var length = end - start;
        if (length < MinLength || length > MaxLength) throw Invalid("The meeting must last between 15 minutes and 24 hours.");
        return (start, end);
    }

    /// <summary>The optional plain-text body, 1 to 5000 characters. Null when absent.</summary>
    public static string? BodyText(JsonElement args)
    {
        if (!args.TryGetProperty("body_text", out var value)) return null;
        var text = value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        if (text is null || text.Length is < 1 or > 5000) throw Invalid("body_text must be 1-5000 characters.");
        return text;
    }

    private static DateTimeOffset OffsetTime(JsonElement args, string name)
    {
        var text = args.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        if (text is null
            || !OffsetDateTime.IsMatch(text)
            || !DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
        {
            throw Invalid($"{name} must be an ISO-8601 date-time with an explicit UTC offset.");
        }
        return parsed.ToUniversalTime();
    }

    private static string RequiredString(JsonElement args, string name)
    {
        if (!args.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
        {
            throw Invalid($"{name} is required.");
        }
        return value.GetString() ?? throw Invalid($"{name} is required.");
    }

    private static ProviderException Invalid(string message) => new("invalid_arguments", message);
}
