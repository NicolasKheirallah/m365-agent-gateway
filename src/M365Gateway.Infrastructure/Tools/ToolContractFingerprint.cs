using System.Security.Cryptography;
using System.Text;
using M365Gateway.Core.Tools;

namespace M365Gateway.Infrastructure.Tools;

/// <summary>
/// Deterministic SHA-256 contract fingerprint for reviewed tool definitions (AGW-TOOL-002).
/// Used to verify that semantic tool versions advance whenever an input/output schema or
/// permission contract changes.
/// </summary>
public static class ToolContractFingerprint
{
    public static string Compute(ToolDefinition tool)
    {
        ArgumentNullException.ThrowIfNull(tool);
        var sb = new StringBuilder();
        sb.Append(tool.Name).Append('|')
          .Append(tool.Version).Append('|')
          .Append(tool.Operation).Append('|')
          .Append(tool.RequiresApproval).Append('|')
          .Append(string.Join(",", tool.RequiredDelegatedPermissions.OrderBy(p => p, StringComparer.Ordinal))).Append('|')
          .Append(string.Join(",", tool.RequiredApplicationPermissions.OrderBy(p => p, StringComparer.Ordinal))).Append('|')
          .Append(tool.InputSchema).Append('|')
          .Append(tool.OutputSchema ?? string.Empty);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())))[..16];
    }

    public static bool IsValidSemVer(string? version)
    {
        if (string.IsNullOrWhiteSpace(version)) return false;
        var parts = version.Split('.');
        return parts.Length == 3 && parts.All(p => p.Length > 0 && p.All(char.IsAsciiDigit));
    }
}
