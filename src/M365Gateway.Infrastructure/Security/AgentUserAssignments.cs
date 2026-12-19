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
        string[] assigned;
        try
        {
            assigned = JsonSerializer.Deserialize<string[]>(storedJson ?? "[]")
                ?? throw new JsonException("Null assignment list.");
        }
        catch (JsonException)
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

    public static string? NormalizeOrNull(string? value) =>
        Guid.TryParse(value?.Trim(), out var guid) && guid != Guid.Empty ? guid.ToString() : null;
}
