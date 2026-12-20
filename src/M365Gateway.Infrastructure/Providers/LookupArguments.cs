using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using M365Gateway.Core.Providers;

namespace M365Gateway.Infrastructure.Providers;

/// <summary>
/// Argument boundary for the lookup tools (AGW-GRAPH-006, AGW-TMO-004). The live and synthetic providers both call these
/// checks, so they refuse the same inputs. Directory query text is limited to name characters, and team identifiers to
/// letters, digits and hyphens, so no caller input can add OData clauses or path segments to a Graph request.
/// </summary>
internal static class LookupArguments
{
    private static readonly Regex DirectoryQuery = new(@"^[A-Za-z0-9 .'\u00C0-\u024F-]{1,100}\z", RegexOptions.CultureInvariant);
    private static readonly Regex TeamIdentifier = new(@"^[A-Za-z0-9-]{1,64}\z", RegexOptions.CultureInvariant);

    /// <summary>Trimmed directory query text. Only name characters; no quotes, backslashes, slashes, dollar signs or @ signs.</summary>
    public static string DirectoryQueryText(JsonElement args)
    {
        var text = RequiredText(args, "query").Trim();
        if (!DirectoryQuery.IsMatch(text))
        {
            throw Invalid("query must be 1-100 letters, digits, spaces, apostrophes, periods or hyphens.");
        }
        return text;
    }

    /// <summary>A Teams team identifier: letters, digits and hyphens only, so it cannot change the request path.</summary>
    public static string TeamId(JsonElement args)
    {
        var text = RequiredText(args, "team_id");
        if (!TeamIdentifier.IsMatch(text))
        {
            throw Invalid("team_id must contain only letters, digits and hyphens.");
        }
        return text;
    }

    public static int Top(JsonElement args)
    {
        if (!args.TryGetProperty("top", out var value)) return 10;
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var top) || top is < 1 or > 25)
        {
            throw Invalid("top must be 1-25.");
        }
        return top;
    }

    private static string RequiredText(JsonElement args, string name)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
        {
            throw Invalid($"{name} is required.");
        }
        return value.GetString() ?? throw Invalid($"{name} is required.");
    }

    private static ProviderException Invalid(string message) => new("invalid_arguments", message);
}
