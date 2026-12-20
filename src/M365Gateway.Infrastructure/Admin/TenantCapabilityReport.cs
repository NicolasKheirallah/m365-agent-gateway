using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.Tools;

namespace M365Gateway.Infrastructure.Admin;

/// <summary>One feature gate: the setting that controls it, whether it is on, and the catalog tools it covers.</summary>
public sealed record CapabilityGate(string Setting, bool Enabled, IReadOnlyList<string> Tools);

/// <summary>One catalog tool as the gateway declares it, with whether the current configuration makes it available.</summary>
public sealed record CapabilityTool(
    string Name,
    string Operation,
    string Risk,
    bool RequiresApproval,
    IReadOnlyList<string> DelegatedPermissions,
    IReadOnlyList<string> ApplicationPermissions,
    string? GateSetting,
    bool Available);

/// <summary>An area the gateway does not check, with the reason. Status is always "not_checked".</summary>
public sealed record CapabilityNotChecked(string Area, string Status, string Reason);

public sealed record TenantCapabilityReportModel(
    IReadOnlyList<CapabilityGate> Gates,
    IReadOnlyList<CapabilityTool> Tools,
    IReadOnlyList<CapabilityNotChecked> NotChecked);

/// <summary>
/// AGW-INNO-004. A tenant capability report built only from what the gateway knows without a Microsoft Graph call: its
/// feature gates, the permissions each catalog tool declares, and whether each gated tool is available. Pure: no I/O, no
/// tokens, no connection data. Everything else is listed in <c>NotChecked</c> with the reason it is not checked.
/// </summary>
public static class TenantCapabilityReport
{
    private sealed record GateDefinition(string Setting, bool Enabled, Func<ToolDefinition, bool> Covers);

    public static TenantCapabilityReportModel Build(GatewaySettings settings)
    {
        var gates = PreviewFeatures.ToolFeatures
            .Select(feature => new GateDefinition(
                PreviewFeatures.ConfigurationKey(feature),
                PreviewFeatures.IsEnabled(settings, feature),
                tool => PreviewFeatures.RequiresFeature(tool, feature)))
            .ToArray();

        // A tool can sit behind more than one gate (AGW-WIQ-001: retrieve needs the parent Work IQ flag and its own flag). It is
        // listed under every gate that covers it, and it is available only when all of them are on. Its GateSetting is the
        // first covering gate, as before. Each single-gate tool gives the same result as before.
        var tools = ToolCatalog.All.Select(tool =>
        {
            var covering = gates.Where(candidate => candidate.Covers(tool)).ToArray();
            return new CapabilityTool(
                tool.Name,
                tool.Operation.ToString().ToLowerInvariant(),
                tool.Risk.ToString().ToLowerInvariant(),
                tool.RequiresApproval,
                tool.RequiredDelegatedPermissions,
                tool.RequiredApplicationPermissions,
                covering.FirstOrDefault()?.Setting,
                covering.All(candidate => candidate.Enabled));
        }).ToArray();

        var gateEntries = gates.Select(gate => new CapabilityGate(
            gate.Setting,
            gate.Enabled,
            ToolCatalog.All.Where(tool => gate.Covers(tool)).Select(tool => tool.Name).ToArray())).ToArray();

        return new TenantCapabilityReportModel(gateEntries, tools, NotChecked);
    }

    private static readonly CapabilityNotChecked[] NotChecked =
    [
        new("user_consent", "not_checked", "The gateway does not read Microsoft Entra consent records. It can only see the scopes on a user token that reaches it."),
        new("licences", "not_checked", "The gateway does not look up Microsoft 365 licences for the tenant or for a user. A missing licence shows up only as a failed call."),
        new("work_iq_enablement", "not_checked", "The gateway does not check Work IQ enablement. No Microsoft Graph call for it is implemented or verified in this build."),
        new("sites_selected_grants", "not_checked", "Per-site grants on a Sites.Selected connection are checked only by a call to a granted site, so this report cannot confirm them."),
        new("connection_readiness", "not_checked", "Connection readiness is computed by the connection test with a live token and is not stored, so this report cannot show the last result."),
    ];
}
