using System.Text;
using System.Text.Json;
using M365Gateway.Infrastructure.Configuration;

namespace M365Gateway.Infrastructure.Admin;

public sealed record TokenDiagnosticCheck(string Name, string Status, string Detail);

public sealed record TokenInspectionReport(
    bool Decoded,
    string? Audience,
    string? Issuer,
    string? TenantId,
    string? ClientAppId,
    IReadOnlyList<string> Scopes,
    IReadOnlyList<string> Roles,
    bool IsGuest,
    DateTimeOffset? ExpiresAt,
    IReadOnlyList<TokenDiagnosticCheck> Checks);

/// <summary>
/// Safe offline JWT claim inspector for the authentication troubleshooter (AGW-ADM-004).
/// Never verifies or echoes the raw token or signature and never logs secrets.
/// </summary>
public static class TokenTroubleshooter
{
    public static TokenInspectionReport Inspect(string? rawToken, EntraSettings entra, DateTimeOffset nowUtc)
    {
        if (string.IsNullOrWhiteSpace(rawToken))
        {
            return Empty("Token is empty.");
        }
        var trimmed = rawToken.Trim();
        if (trimmed.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[7..].Trim();
        }
        var segments = trimmed.Split('.');
        if (segments.Length != 3)
        {
            return Empty("Token is not a 3-segment JWT.");
        }

        JsonDocument payload;
        try
        {
            var bytes = DecodeBase64Url(segments[1]);
            payload = JsonDocument.Parse(bytes);
        }
        catch (Exception)
        {
            return Empty("JWT payload could not be base64url-decoded as JSON.");
        }

        using (payload)
        {
            var root = payload.RootElement;
            var aud = ReadString(root, "aud");
            var iss = ReadString(root, "iss");
            var tid = ReadString(root, "tid");
            var clientId = ReadString(root, "azp") ?? ReadString(root, "appid");
            var upn = ReadString(root, "preferred_username") ?? ReadString(root, "upn");
            var acct = ReadString(root, "acct");
            var isGuest = string.Equals(acct, "1", StringComparison.Ordinal) ||
                          (!string.IsNullOrWhiteSpace(upn) && upn.Contains("#EXT#", StringComparison.OrdinalIgnoreCase));

            var scopes = (ReadString(root, "scp") ?? string.Empty)
                .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var roles = ReadStringArray(root, "roles");
            DateTimeOffset? exp = root.TryGetProperty("exp", out var expEl) && expEl.TryGetInt64(out var expSec)
                ? DateTimeOffset.FromUnixTimeSeconds(expSec)
                : null;

            var allowedAudiences = new List<string>();
            if (!string.IsNullOrWhiteSpace(entra.GatewayAudience)) allowedAudiences.Add(entra.GatewayAudience.Trim());
            allowedAudiences.AddRange(entra.GatewayAudienceAliases.Where(a => !string.IsNullOrWhiteSpace(a)).Select(a => a.Trim()));

            var checks = new List<TokenDiagnosticCheck>
            {
                new(
                    "Audience (aud)",
                    !string.IsNullOrWhiteSpace(aud) && allowedAudiences.Contains(aud, StringComparer.OrdinalIgnoreCase) ? "pass" : "fail",
                    allowedAudiences.Count == 0
                        ? "Gateway:Entra:GatewayAudience is not configured."
                        : $"Token aud='{aud ?? "(missing)"}'; expected one of [{string.Join(", ", allowedAudiences)}]."),
                new(
                    "Gateway scope (scp)",
                    scopes.Contains(entra.ApiScope, StringComparer.Ordinal) ? "pass" : "warn",
                    $"Required ApiScope='{entra.ApiScope}'; token scopes=[{string.Join(", ", scopes)}]."),
                new(
                    "Calling client (azp/appid)",
                    !string.IsNullOrWhiteSpace(clientId) && entra.AllowedClientIds.Contains(clientId, StringComparer.OrdinalIgnoreCase) ? "pass" : "fail",
                    $"Token client='{clientId ?? "(missing)"}'; configured AllowedClientIds count={entra.AllowedClientIds.Length}."),
                new(
                    "Token expiry (exp)",
                    exp is { } e && e > nowUtc ? "pass" : "fail",
                    exp is { } ex ? $"Expires at {ex:O}." : "Missing exp claim."),
                new(
                    "Guest policy (acct)",
                    !isGuest || entra.AllowGuestUsers ? "pass" : "fail",
                    isGuest ? (entra.AllowGuestUsers ? "Guest user allowed by config." : "Guest user blocked because AllowGuestUsers=false.") : "Member (non-guest) token."),
            };

            return new TokenInspectionReport(true, aud, iss, tid, clientId, scopes, roles, isGuest, exp, checks);
        }
    }

    private static TokenInspectionReport Empty(string reason) =>
        new(false, null, null, null, null, [], [], false, null, [new TokenDiagnosticCheck("JWT format", "fail", reason)]);

    private static byte[] DecodeBase64Url(string input)
    {
        var padded = input.Replace('-', '+').Replace('_', '/');
        padded = (padded.Length % 4) switch
        {
            2 => padded + "==",
            3 => padded + "=",
            _ => padded,
        };
        return Convert.FromBase64String(padded);
    }

    private static string? ReadString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() : null;

    private static string[] ReadStringArray(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var el)) return [];
        if (el.ValueKind == JsonValueKind.String) return [el.GetString() ?? string.Empty];
        if (el.ValueKind != JsonValueKind.Array) return [];
        return el.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!).ToArray();
    }
}
