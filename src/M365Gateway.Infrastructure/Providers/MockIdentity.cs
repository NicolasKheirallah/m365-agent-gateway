using System.Security.Cryptography;
using System.Text;
using M365Gateway.Core.Auth;
using M365Gateway.Infrastructure.Tools;

namespace M365Gateway.Infrastructure.Providers;

public sealed record MockUser(string Id, string DisplayName, string UserPrincipalName, string Mail, string JobTitle, string OfficeLocation);

public static class MockIdentity
{
    public static MockUser ResolveUser(string tenantId)
    {
        if (string.Equals(tenantId, ToolCatalog.MockTenantId, StringComparison.OrdinalIgnoreCase))
        {
            return new MockUser(
                ToolCatalog.MockUserId,
                "Adele Vance",
                "adele.vance@contoso.example",
                "adele.vance@contoso.example",
                "Finance Director",
                "Stockholm");
        }

        var prefix = TenantPrefix(tenantId);
        return new MockUser(
            DeterministicGuid(tenantId),
            "Synthetic User " + prefix,
            $"user@{prefix}.example",
            $"user@{prefix}.example",
            "Synthetic Operator",
            "Synthetic Office");
    }

    public static string TenantPrefix(string tenantId)
    {
        var normalized = tenantId.Trim().ToLowerInvariant();
        if (normalized.Length >= 8 && normalized.All(Uri.IsHexDigit)) return normalized[..8];
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return Convert.ToHexStringLower(hash)[..8];
    }

    private static string DeterministicGuid(string tenantId)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes("mock-user|" + tenantId.Trim().ToLowerInvariant()));
        var bytes = hash[..16];
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x50);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes).ToString();
    }
}
