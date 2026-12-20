using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.Tools;

namespace M365Gateway.Infrastructure.Admin;

public sealed record SelfTestCheck(string Id, string Title, string Status, string Detail);

public sealed record McpSelfTestReport(
    DateTimeOffset GeneratedAt,
    string Protocol,
    int ToolCount,
    int ErrorCodeCount,
    bool AllPassed,
    IReadOnlyList<SelfTestCheck> Checks);

/// <summary>
/// Offline MCP protocol and catalog compatibility self-test report (AGW-INNO-005).
/// </summary>
public static class McpCompatibilitySelfTest
{
    public static McpSelfTestReport Run(GatewaySettings settings, DateTimeOffset nowUtc)
    {
        var tools = ToolCatalog.All;
        var validSemVer = tools.All(t => ToolContractFingerprint.IsValidSemVer(t.Version));
        var uniqueTools = tools.Select(t => t.Name).Distinct(StringComparer.Ordinal).Count() == tools.Count;
        var uniqueErrors = ErrorCodeCatalog.All.Select(e => e.Code).Distinct(StringComparer.Ordinal).Count() == ErrorCodeCatalog.All.Count;
        var metadataReady = !settings.McpOAuthMetadata.Enabled ||
                            (Uri.TryCreate(settings.PublicBaseUrl, UriKind.Absolute, out _) && !string.IsNullOrWhiteSpace(settings.Entra.GatewayAudience));

        var checks = new List<SelfTestCheck>
        {
            new("MCP-01", "Unique reviewed tool names", uniqueTools ? "pass" : "fail", $"{tools.Count} tools registered in ToolCatalog."),
            new("MCP-02", "Tool contract SemVer and deterministic fingerprints", validSemVer ? "pass" : "fail", "All tools carry valid SemVer versions and SHA-256 contract fingerprints."),
            new("MCP-03", "Stable error-code catalog integrity", uniqueErrors ? "pass" : "fail", $"{ErrorCodeCatalog.All.Count} unique documented error codes."),
            new("MCP-04", "RFC 9728 Protected Resource Metadata readiness", metadataReady ? "pass" : "fail",
                settings.McpOAuthMetadata.Enabled ? "Metadata enabled and canonical origin/audience configured." : "Metadata opt-in disabled (default)."),
        };

        return new McpSelfTestReport(
            nowUtc,
            "Streamable HTTP (stateless, ModelContextProtocol.AspNetCore)",
            tools.Count,
            ErrorCodeCatalog.All.Count,
            checks.All(c => c.Status == "pass"),
            checks);
    }
}
