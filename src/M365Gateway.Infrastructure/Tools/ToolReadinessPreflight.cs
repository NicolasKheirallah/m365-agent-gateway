using M365Gateway.Core.Auth;
using M365Gateway.Core.Tools;

namespace M365Gateway.Infrastructure.Tools;

/// <summary>
/// Readiness of one catalog tool for one connection, reported by the connection test (AGW-TOOL-005).
/// It states what can be known from configuration and the app-only token. It is not a Graph call
/// and does not prove that a call will succeed.
/// </summary>
public sealed record ToolReadinessEntry(
    string Name,
    string Status,
    IReadOnlyList<string> RequiredPermissions,
    IReadOnlyList<string> MissingPermissions,
    string ReasonCode,
    string Reason);

/// <summary>Builds the per-tool readiness list for a connection test. Pure: no I/O, no tokens kept.</summary>
public static class ToolReadinessPreflight
{
    public const string StatusReady = "ready";
    public const string StatusMissingPermission = "missing_permission";
    public const string StatusUnknown = "unknown";
    public const string StatusSynthetic = "synthetic";
    public const string StatusNotSupported = "not_supported";

    public const string ReasonApplicationRolesGranted = "application_roles_granted";
    public const string ReasonInsufficientApplicationPermissions = "insufficient_application_permissions";
    public const string ReasonNoApplicationPermissionContract = "no_application_permission_contract";
    public const string ReasonUserConsentNotVerifiable = "user_consent_not_verifiable";
    public const string ReasonConnectionDisabled = "connection_disabled";
    public const string ReasonCredentialNotConfigured = "credential_not_configured";
    public const string ReasonModeNotTestable = "mode_not_testable";
    public const string ReasonSyntheticProvider = "synthetic_provider";
    public const string ReasonAuthModeNotSupported = "auth_mode_not_supported";

    /// <summary>
    /// Every application permission the catalog declares for application-capable tools. The token
    /// is requested for Graph's <c>.default</c> scope, so this list is used only to show what the
    /// preflight checks; it does not change the token request.
    /// </summary>
    public static IReadOnlyList<string> ApplicationPermissionsToRequest() =>
        ToolCatalog.All
            .Where(tool => tool.SupportedAuthenticationModes.Contains(AuthenticationMode.Application))
            .SelectMany(tool => tool.RequiredApplicationPermissions)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(permission => permission, StringComparer.Ordinal)
            .ToArray();

    /// <summary>
    /// Application connections. A tool is ready only when every application permission it declares
    /// is in the token's <c>roles</c> claim. Role names match case-insensitively, as the execution
    /// pipeline matches them.
    /// </summary>
    public static IReadOnlyList<ToolReadinessEntry> FromApplicationRoles(IEnumerable<string> grantedRoles)
    {
        var granted = new HashSet<string>(grantedRoles, StringComparer.OrdinalIgnoreCase);
        return ForEachTool(AuthenticationMode.Application, tool =>
        {
            var required = tool.RequiredApplicationPermissions;
            if (required.Count == 0)
            {
                return new ToolReadinessEntry(tool.Name, StatusUnknown, required, [], ReasonNoApplicationPermissionContract,
                    "This tool declares no application permission, so readiness cannot be derived from app roles.");
            }
            var missing = required.Where(permission => !granted.Contains(permission)).ToArray();
            return missing.Length == 0
                ? new ToolReadinessEntry(tool.Name, StatusReady, required, [], ReasonApplicationRolesGranted,
                    "The app-only token carries every application permission this tool needs.")
                : new ToolReadinessEntry(tool.Name, StatusMissingPermission, required, missing, ReasonInsufficientApplicationPermissions,
                    $"The app-only token does not carry {string.Join(", ", missing)}. Grant admin consent for it in Microsoft Entra, then run this test again.");
        });
    }

    /// <summary>
    /// A connection whose readiness cannot be determined here. Delegated and On-Behalf-Of consent is
    /// per signed-in user, so those tools are unknown, never ready. Tools without a contract for the
    /// mode are not supported.
    /// </summary>
    public static IReadOnlyList<ToolReadinessEntry> Unverified(AuthenticationMode mode, string reasonCode, string reason) =>
        ForEachTool(mode, tool => new ToolReadinessEntry(tool.Name, StatusUnknown, tool.RequiredPermissionsFor(mode), [], reasonCode, reason));

    /// <summary>Mock connections. Permissions are simulated, so every supported tool is reported as synthetic.</summary>
    public static IReadOnlyList<ToolReadinessEntry> Synthetic(AuthenticationMode mode) =>
        ForEachTool(mode, tool => new ToolReadinessEntry(tool.Name, StatusSynthetic, tool.RequiredPermissionsFor(mode), [], ReasonSyntheticProvider,
            "Mock provider is synthetic. Its permissions are simulated, so no Microsoft 365 permission was checked."));

    private static IReadOnlyList<ToolReadinessEntry> ForEachTool(AuthenticationMode mode, Func<ToolDefinition, ToolReadinessEntry> readiness) =>
        ToolCatalog.All
            .OrderBy(tool => tool.Name, StringComparer.Ordinal)
            .Select(tool => tool.SupportedAuthenticationModes.Contains(mode)
                ? readiness(tool)
                : new ToolReadinessEntry(tool.Name, StatusNotSupported, tool.RequiredPermissionsFor(mode), [], ReasonAuthModeNotSupported,
                    $"This tool is not offered for {mode} connections, so no permission can make it ready on this connection."))
            .ToArray();
}
