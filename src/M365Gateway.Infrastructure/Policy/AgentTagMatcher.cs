namespace M365Gateway.Infrastructure.Policy;

/// <summary>
/// Structured labels, groups, and trust tier metadata for policy targeting (AGW-AGT-006).
/// </summary>
public sealed record AgentTags(
    string TrustTier,
    IReadOnlyCollection<string> Groups,
    IReadOnlyDictionary<string, string> Labels);

/// <summary>
/// Deterministic matcher for policy rules targeting agents by trust tier, group membership, or key=value labels (AGW-AGT-006).
/// </summary>
public static class AgentTagMatcher
{
    public static bool Matches(
        AgentTags tags,
        string? requiredTrustTier = null,
        IReadOnlyCollection<string>? requiredGroups = null,
        IReadOnlyDictionary<string, string>? requiredLabels = null)
    {
        ArgumentNullException.ThrowIfNull(tags);
        if (!string.IsNullOrWhiteSpace(requiredTrustTier) &&
            !string.Equals(tags.TrustTier, requiredTrustTier.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        if (requiredGroups is { Count: > 0 })
        {
            var groupSet = new HashSet<string>(tags.Groups, StringComparer.OrdinalIgnoreCase);
            if (!requiredGroups.Any(g => groupSet.Contains(g.Trim())))
            {
                return false;
            }
        }
        if (requiredLabels is { Count: > 0 })
        {
            foreach (var (key, expected) in requiredLabels)
            {
                if (!tags.Labels.TryGetValue(key, out var actual) ||
                    !string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
        }
        return true;
    }
}
