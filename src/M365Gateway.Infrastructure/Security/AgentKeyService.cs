using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace M365Gateway.Infrastructure.Security;

public static class AgentKeyService
{
    public const string AgentKeyPrefix = "m365agt_";
    public const string AdminKeyPrefix = "m365adm_";
    public const int MinimumAdminKeyLength = 32;

    public static string GenerateAgentKey() =>
        AgentKeyPrefix + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    public static string GenerateAdminKey() =>
        AdminKeyPrefix + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    public static string HashKey(string rawKey) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(rawKey)));

    public static string PrefixForDisplay(string rawKey)
    {
        // Prefix is not sufficient to brute-force the 256-bit secret, but keep it short.
        var take = Math.Min(rawKey.Length, AgentKeyPrefix.Length + 6);
        return rawKey[..take] + "…";
    }

    public static bool VerifyHash(string rawKey, string expectedSha256Hex)
    {
        var actual = SHA256.HashData(Encoding.UTF8.GetBytes(rawKey));
        byte[] expected;
        try
        {
            expected = Convert.FromHexString(expectedSha256Hex);
        }
        catch (FormatException)
        {
            return false;
        }
        return expected.Length == actual.Length && CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    public static bool IsPlausibleAdminKey(string? key) =>
        !string.IsNullOrEmpty(key) &&
        key.StartsWith(AdminKeyPrefix, StringComparison.Ordinal) &&
        key.Length >= MinimumAdminKeyLength + AdminKeyPrefix.Length &&
        key.Length <= 256;
}
