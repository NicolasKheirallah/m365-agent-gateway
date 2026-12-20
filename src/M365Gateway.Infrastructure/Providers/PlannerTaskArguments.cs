using System.Text.Json;
using System.Text.RegularExpressions;
using M365Gateway.Core.Providers;

namespace M365Gateway.Infrastructure.Providers;

/// <summary>
/// AGW-GRAPH-008. Argument checks shared by the Graph provider and the synthetic mock, so both refuse the same inputs
/// before any Graph call or synthetic result. Identifiers are restricted to letters, digits, hyphen and underscore, which
/// excludes "/" and "." and so makes "." and ".." impossible as a plan or bucket identifier. The title is 1 to 200
/// characters, and the optional due date must carry an explicit offset.
/// </summary>
internal static class PlannerTaskArguments
{
    /// <summary>Longest title Planner tasks are created with here. This is a gateway bound, not a Graph limit.</summary>
    public const int MaxTitleLength = 200;

    private static readonly Regex Identifier = new(@"^[A-Za-z0-9_-]{1,64}\z", RegexOptions.CultureInvariant);

    /// <summary>The required plan identifier. It must name an existing plan; Graph rejects unknown plans.</summary>
    public static string PlanId(JsonElement args) => RequiredIdentifier(args, "plan_id");

    /// <summary>The optional bucket identifier. Null when absent. A bucket must belong to the plan.</summary>
    public static string? OptionalBucketId(JsonElement args) =>
        args.TryGetProperty("bucket_id", out _) ? RequiredIdentifier(args, "bucket_id") : null;

    /// <summary>The required title, 1 to 200 characters.</summary>
    public static string Title(JsonElement args)
    {
        if (!args.TryGetProperty("title", out var value) || value.ValueKind != JsonValueKind.String)
        {
            throw Invalid("title is required.");
        }
        var title = value.GetString() ?? throw Invalid("title is required.");
        if (title.Length is < 1 or > MaxTitleLength) throw Invalid($"title must be 1-{MaxTitleLength} characters.");
        return title;
    }

    private static string RequiredIdentifier(JsonElement args, string name)
    {
        if (!args.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
        {
            throw Invalid($"{name} is required.");
        }
        var text = value.GetString();
        if (text is null || text is "." or ".." || !Identifier.IsMatch(text))
        {
            throw Invalid($"{name} must be 1-64 letters, digits, hyphens or underscores.");
        }
        return text;
    }

    private static ProviderException Invalid(string message) => new("invalid_arguments", message);
}
