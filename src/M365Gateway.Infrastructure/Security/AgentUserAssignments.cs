using System.Text.Json;

namespace M365Gateway.Infrastructure.Security;

/// <summary>
/// Per-agent user assignment (object IDs only) for Mode A and on-behalf-of agents. An empty list keeps the
/// tenant-wide behaviour; Mode A is also governed by Gateway:DelegatedOAuth:AllowedUserObjectIds. A list that cannot be read (including an empty
/// string) denies every user.
/// </summary>
public static class AgentUserAssignments
{
    public static bool Permits(string? storedJson, string? userObjectId)
    {
        if (!TryReadList(storedJson, out var assigned))
        {
            return false;
        }
        if (assigned.Length == 0)
        {
            return true;
        }
        var user = NormalizeOrNull(userObjectId);
        return user is not null && assigned.Any(entry => string.Equals(NormalizeOrNull(entry), user, StringComparison.Ordinal));
    }

    /// <summary>
    /// Opt-in Mode A requirement (Gateway:DelegatedOAuth:RequireAgentUserAssignment). When <paramref name="requireAssignment"/>
    /// is true, an empty or unreadable list denies every user; otherwise this is <see cref="Permits(string?, string?)"/>.
    /// </summary>
    public static bool Permits(string? storedJson, string? userObjectId, bool requireAssignment)
    {
        if (requireAssignment && !HasAssignments(storedJson))
        {
            return false;
        }
        return Permits(storedJson, userObjectId);
    }

    /// <summary>True only when the stored list names at least one user. An unreadable list is not an assignment.</summary>
    public static bool HasAssignments(string? storedJson) =>
        TryReadList(storedJson, out var assigned) && assigned.Length > 0;

    /// <summary>
    /// True when the list is readable and empty, so the tenant-wide behaviour applies to the agent. An unreadable list
    /// is excluded: it denies every user and does not widen access.
    /// </summary>
    public static bool IsUnassigned(string? storedJson) =>
        TryReadList(storedJson, out var assigned) && assigned.Length == 0;

    public static string? NormalizeOrNull(string? value) =>
        Guid.TryParse(value?.Trim(), out var guid) && guid != Guid.Empty ? guid.ToString() : null;

    private static bool TryReadList(string? storedJson, out string[] assigned)
    {
        try
        {
            assigned = JsonSerializer.Deserialize<string[]>(storedJson ?? "[]")
                ?? throw new JsonException("Null assignment list.");
            return true;
        }
        catch (JsonException)
        {
            assigned = [];
            return false;
        }
    }
}
