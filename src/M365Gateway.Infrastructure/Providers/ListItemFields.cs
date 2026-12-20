using System.Globalization;
using System.Text.Json;

namespace M365Gateway.Infrastructure.Providers;

/// <summary>
/// AGW-SPO-004. Projects SharePoint list field values to the values the list-item tool may return. Field values are
/// text written by people in the tenant, so only scalar values are kept, each text value is cut, and the number of
/// fields is bounded. Internal, system and people-valued fields are removed. Graph itself does not return hidden
/// columns' values by default (Learn, columnDefinition); the name rules below are a second, defensive filter whose
/// system field names are SharePoint built-in column names and are not documented on a Learn page.
/// </summary>
internal static class ListItemFields
{
    /// <summary>Most fields returned for one item.</summary>
    public const int MaxFields = 25;

    /// <summary>Most characters returned for one text value.</summary>
    public const int MaxTextLength = 256;

    private static readonly HashSet<string> SystemFieldNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "id", "ContentType", "ContentTypeId", "Created", "Modified", "Author", "Editor", "AppAuthor", "AppEditor",
        "Edit", "LinkTitle", "LinkTitleNoMenu", "DocIcon", "ItemChildCount", "FolderChildCount", "ComplianceAssetId",
    };

    /// <summary>
    /// Keeps scalar values only, in name order, at most <see cref="MaxFields"/> of them. The flag is true when a field
    /// was dropped for the count or a text value was cut.
    /// </summary>
    public static (Dictionary<string, object?> Fields, bool Truncated) Project(IEnumerable<KeyValuePair<string, object?>> values)
    {
        var kept = new SortedDictionary<string, object?>(StringComparer.Ordinal);
        var truncated = false;
        foreach (var (name, raw) in values)
        {
            if (!IsReturnable(name) || !TryScalar(raw, out var value, out var cut)) continue;
            truncated |= cut;
            kept[name] = value;
        }

        var fields = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (name, value) in kept.Take(MaxFields))
        {
            fields[name] = value;
        }
        truncated |= kept.Count > MaxFields;
        return (fields, truncated);
    }

    private static bool IsReturnable(string name) =>
        name.Length > 0
        && name[0] is not ('_' or '@')
        && !name.Contains('@', StringComparison.Ordinal)
        && !SystemFieldNames.Contains(name);

    private static bool TryScalar(object? raw, out object? value, out bool cut)
    {
        cut = false;
        value = null;
        switch (raw)
        {
            case null:
                return true;
            case string text:
                cut = text.Length > MaxTextLength;
                value = cut ? text[..MaxTextLength] : text;
                return true;
            case bool flag:
                value = flag;
                return true;
            case int or long or short or byte or decimal or double or float:
                value = raw;
                return true;
            case DateTimeOffset date:
                value = date.ToString("O", CultureInfo.InvariantCulture);
                return true;
            case JsonElement element:
                return TryJsonScalar(element, out value, out cut);
            default:
                return false;
        }
    }

    private static bool TryJsonScalar(JsonElement element, out object? value, out bool cut)
    {
        cut = false;
        value = null;
        switch (element.ValueKind)
        {
            case JsonValueKind.Null:
                return true;
            case JsonValueKind.String:
                var text = element.GetString() ?? string.Empty;
                cut = text.Length > MaxTextLength;
                value = cut ? text[..MaxTextLength] : text;
                return true;
            case JsonValueKind.True:
            case JsonValueKind.False:
                value = element.GetBoolean();
                return true;
            case JsonValueKind.Number:
                value = element.TryGetInt64(out var integer) ? integer : element.GetDouble();
                return true;
            default:
                return false;
        }
    }
}
