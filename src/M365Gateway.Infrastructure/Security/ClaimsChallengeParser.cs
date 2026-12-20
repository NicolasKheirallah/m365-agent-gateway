using System.Text.RegularExpressions;

namespace M365Gateway.Infrastructure.Security;

/// <summary>
/// Parses Microsoft Graph / Entra Continuous Access Evaluation (CAE, cp1) claims challenges from
/// WWW-Authenticate headers and produces safe downstream challenge parameters (AGW-AUTH-004).
/// </summary>
public static partial class ClaimsChallengeParser
{
    [GeneratedRegex(@"claims\s*=\s*""([^""]+)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ClaimsRegex();

    [GeneratedRegex(@"error\s*=\s*""([^""]+)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ErrorRegex();

    public sealed record ClaimsChallenge(string ClaimsBase64, string? Error);

    public static bool TryParse(string? wwwAuthenticateHeader, out ClaimsChallenge? challenge)
    {
        challenge = null;
        if (string.IsNullOrWhiteSpace(wwwAuthenticateHeader)) return false;
        if (!wwwAuthenticateHeader.Contains("Bearer", StringComparison.OrdinalIgnoreCase)) return false;

        var claimsMatch = ClaimsRegex().Match(wwwAuthenticateHeader);
        if (!claimsMatch.Success) return false;
        var claims = claimsMatch.Groups[1].Value.Trim();
        if (claims.Length is 0 or > 4096) return false;

        var errorMatch = ErrorRegex().Match(wwwAuthenticateHeader);
        var error = errorMatch.Success ? errorMatch.Groups[1].Value.Trim() : null;
        challenge = new ClaimsChallenge(claims, error);
        return true;
    }

    public static string FormatGatewayChallenge(ClaimsChallenge challenge, string? resourceMetadataUrl = null)
    {
        var parts = new List<string>
        {
            $"error=\"{Sanitize(challenge.Error ?? "insufficient_claims")}\"",
            $"claims=\"{Sanitize(challenge.ClaimsBase64)}\"",
        };
        if (!string.IsNullOrWhiteSpace(resourceMetadataUrl))
        {
            parts.Add($"resource_metadata=\"{Sanitize(resourceMetadataUrl)}\"");
        }
        return "Bearer " + string.Join(", ", parts);
    }

    private static string Sanitize(string value) =>
        value.Replace("\"", string.Empty, StringComparison.Ordinal)
            .Replace("\r", string.Empty, StringComparison.Ordinal)
            .Replace("\n", string.Empty, StringComparison.Ordinal);
}
