using System.Text.Json;

namespace M365Gateway.Infrastructure.Policy;

/// <summary>
/// Line diff between two stored policy versions (AGW-POL-006). Both documents are written in canonical,
/// indented form, so a diff shows what an administrator changed and nothing else. The result lists every line
/// of the document, each marked same, added or removed. A pair too large for the bounded longest-common-subsequence
/// computation is reported as truncated, with no lines.
/// </summary>
public static class PolicyVersionDiff
{
    private static readonly JsonSerializerOptions IndentedOptions = new() { WriteIndented = true };

    /// <summary>Upper bound on the dynamic-programming table, after common leading and trailing lines are removed.</summary>
    public const int MaxCells = 1_000_000;

    public static PolicyVersionDiffResult Compare(string fromJson, string toJson)
    {
        var before = Canonical(fromJson);
        var after = Canonical(toJson);
        var identical = before.SequenceEqual(after, StringComparer.Ordinal);

        var prefix = 0;
        while (prefix < before.Length && prefix < after.Length && before[prefix] == after[prefix]) prefix++;
        var suffix = 0;
        while (suffix < before.Length - prefix && suffix < after.Length - prefix &&
               before[before.Length - 1 - suffix] == after[after.Length - 1 - suffix])
        {
            suffix++;
        }

        var middleBefore = before[prefix..(before.Length - suffix)];
        var middleAfter = after[prefix..(after.Length - suffix)];
        if ((long)middleBefore.Length * middleAfter.Length > MaxCells)
        {
            return new PolicyVersionDiffResult(identical, Truncated: true, Added: 0, Removed: 0, Lines: []);
        }

        var lines = new List<PolicyDiffLine>(before.Length + after.Length);
        for (var i = 0; i < prefix; i++) lines.Add(new PolicyDiffLine("same", before[i]));

        var n = middleBefore.Length;
        var m = middleAfter.Length;
        var common = new int[n + 1, m + 1];
        for (var i = n - 1; i >= 0; i--)
        {
            for (var j = m - 1; j >= 0; j--)
            {
                common[i, j] = middleBefore[i] == middleAfter[j]
                    ? common[i + 1, j + 1] + 1
                    : Math.Max(common[i + 1, j], common[i, j + 1]);
            }
        }

        var added = 0;
        var removed = 0;
        var x = 0;
        var y = 0;
        while (x < n && y < m)
        {
            if (middleBefore[x] == middleAfter[y])
            {
                lines.Add(new PolicyDiffLine("same", middleBefore[x]));
                x++;
                y++;
            }
            else if (common[x + 1, y] >= common[x, y + 1])
            {
                lines.Add(new PolicyDiffLine("removed", middleBefore[x]));
                removed++;
                x++;
            }
            else
            {
                lines.Add(new PolicyDiffLine("added", middleAfter[y]));
                added++;
                y++;
            }
        }
        for (; x < n; x++)
        {
            lines.Add(new PolicyDiffLine("removed", middleBefore[x]));
            removed++;
        }
        for (; y < m; y++)
        {
            lines.Add(new PolicyDiffLine("added", middleAfter[y]));
            added++;
        }

        for (var i = before.Length - suffix; i < before.Length; i++) lines.Add(new PolicyDiffLine("same", before[i]));

        return new PolicyVersionDiffResult(identical, Truncated: false, added, removed, lines);
    }

    private static string[] Canonical(string json)
    {
        using var document = JsonDocument.Parse(json);
        var text = JsonSerializer.Serialize(document.RootElement, IndentedOptions);
        return text.Split('\n');
    }
}

public sealed record PolicyVersionDiffResult(bool Identical, bool Truncated, int Added, int Removed, IReadOnlyList<PolicyDiffLine> Lines);

/// <summary>Kind is "same", "added" or "removed".</summary>
public sealed record PolicyDiffLine(string Kind, string Text);
