using System.Security.Cryptography;

namespace M365Gateway.Infrastructure.Security;

/// <summary>
/// Gateway-issued opaque delegated session credentials (Mode A). Only SHA-256 hashes are stored.
/// The credential is shown once in the OAuth callback HTML and is never accepted for admin APIs.
/// </summary>
public static class DelegatedSessionTokens
{
    public const string Prefix = "m365dlg_";

    public static string GenerateSessionId() => "dls_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12));

    public static string GenerateToken() =>
        Prefix + Microsoft.IdentityModel.Tokens.Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));

    public static string HashToken(string rawToken) => AgentKeyService.HashKey(rawToken);

    public static bool IsPlausible(string? token) =>
        !string.IsNullOrEmpty(token) &&
        token.StartsWith(Prefix, StringComparison.Ordinal) &&
        token.Length is > 44 and <= 256;
}
