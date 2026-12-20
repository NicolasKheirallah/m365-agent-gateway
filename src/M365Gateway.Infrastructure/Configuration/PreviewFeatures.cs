using M365Gateway.Core.Tools;

namespace M365Gateway.Infrastructure.Configuration;

/// <summary>
/// A preview feature: an optional capability that is off unless an administrator sets its configuration key.
/// </summary>
public enum PreviewFeature
{
    /// <summary>Reads one plain-text file (AGW-SPO-005). Tool-gated.</summary>
    FileText,

    /// <summary>Uploads one plain-text file (AGW-SPO-006). Tool-gated.</summary>
    FileWrite,

    /// <summary>Reads one mail message body (AGW-TMO-007). Tool-gated.</summary>
    MailBody,

    /// <summary>Interactive delegated OAuth sign-in, Mode A. Session-gated, not tool-gated.</summary>
    DelegatedOAuth,

    /// <summary>
    /// Work IQ MCP client (AGW-WIQ-001). Off by default. Nothing reaches the client while it is off, and it is the parent
    /// of <see cref="WorkIqRetrieve"/>. Tool-gated: the Work IQ <c>ask</c> tool is hidden and refused while it is off (AGW-WIQ-001).
    /// </summary>
    WorkIq,

    /// <summary>Work IQ MCP <c>retrieve</c>, which Microsoft lists as public preview (AGW-WIQ-004). Off by default.</summary>
    WorkIqRetrieve,
}

/// <summary>
/// AGW-FND-008. The single model for preview features. It names each feature's configuration key, which catalogue tools
/// each tool-gating feature covers, and the refusal reason code used when a tool's feature is off. Gates ask this model
/// instead of reading their own setting property. Keys, defaults and reason codes are the ones the gates used before, so
/// this changes no behaviour. The model adds no new flags and reads no configuration of its own.
/// </summary>
public static class PreviewFeatures
{
    /// <summary>Every preview feature.</summary>
    public static IReadOnlyList<PreviewFeature> All { get; } =
    [
        PreviewFeature.FileText,
        PreviewFeature.FileWrite,
        PreviewFeature.MailBody,
        PreviewFeature.DelegatedOAuth,
        PreviewFeature.WorkIq,
        PreviewFeature.WorkIqRetrieve,
    ];

    /// <summary>The features that gate catalogue tools, in the order their refusals are checked.</summary>
    public static IReadOnlyList<PreviewFeature> ToolFeatures { get; } =
    [
        PreviewFeature.FileText,
        PreviewFeature.FileWrite,
        PreviewFeature.MailBody,
        PreviewFeature.WorkIq,
        PreviewFeature.WorkIqRetrieve,
    ];

    /// <summary>The configuration key that turns the feature on. It is also the binding path the gateway reads.</summary>
    public static string ConfigurationKey(PreviewFeature feature) => feature switch
    {
        PreviewFeature.FileText => "Gateway:FileText:Enabled",
        PreviewFeature.FileWrite => "Gateway:FileWrite:Enabled",
        PreviewFeature.MailBody => "Gateway:MailBody:Enabled",
        PreviewFeature.DelegatedOAuth => "Gateway:DelegatedOAuth:Enabled",
        PreviewFeature.WorkIq => "Gateway:WorkIq:Enabled",
        PreviewFeature.WorkIqRetrieve => "Gateway:WorkIqRetrieve:Enabled",
        _ => throw new ArgumentOutOfRangeException(nameof(feature), feature, "Unknown preview feature."),
    };

    /// <summary>Whether the feature is on in these settings.</summary>
    public static bool IsEnabled(GatewaySettings settings, PreviewFeature feature)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return feature switch
        {
            PreviewFeature.FileText => settings.FileText.Enabled,
            PreviewFeature.FileWrite => settings.FileWrite.Enabled,
            PreviewFeature.MailBody => settings.MailBody.Enabled,
            PreviewFeature.DelegatedOAuth => settings.DelegatedOAuth.Enabled,
            PreviewFeature.WorkIq => settings.WorkIq.Enabled,
            PreviewFeature.WorkIqRetrieve => settings.WorkIqRetrieve.Enabled,
            _ => throw new ArgumentOutOfRangeException(nameof(feature), feature, "Unknown preview feature."),
        };
    }

    /// <summary>True when the catalogue flags the tool as existing only while this tool-gating feature is on.</summary>
    public static bool RequiresFeature(ToolDefinition tool, PreviewFeature feature) => feature switch
    {
        PreviewFeature.FileText => tool.RequiresFileTextEnabled,
        PreviewFeature.FileWrite => tool.RequiresFileWriteEnabled,
        PreviewFeature.MailBody => tool.RequiresMailBodyEnabled,
        PreviewFeature.WorkIq => tool.RequiresWorkIqEnabled,
        PreviewFeature.WorkIqRetrieve => tool.RequiresWorkIqRetrieveEnabled,
        _ => false,
    };

    /// <summary>
    /// Whether a tool may be listed and run. A tool is unavailable while any tool-gating feature it requires is off.
    /// </summary>
    public static bool IsToolAvailable(GatewaySettings settings, ToolDefinition tool) =>
        FirstDisabledFeature(settings, tool) is null;

    /// <summary>The first tool-gating feature the tool requires that is off, or null when none is off.</summary>
    public static PreviewFeature? FirstDisabledFeature(GatewaySettings settings, ToolDefinition tool)
    {
        ArgumentNullException.ThrowIfNull(tool);
        foreach (var feature in ToolFeatures)
        {
            if (RequiresFeature(tool, feature) && !IsEnabled(settings, feature))
            {
                return feature;
            }
        }
        return null;
    }

    /// <summary>The refusal reason code for a tool whose feature is off. Unchanged from the code the gate used before.</summary>
    public static string DisabledReasonCode(PreviewFeature feature) => feature switch
    {
        PreviewFeature.FileText => "file_text_disabled",
        PreviewFeature.FileWrite => "file_write_disabled",
        PreviewFeature.MailBody => "mail_body_disabled",
        PreviewFeature.WorkIq => "workiq_disabled",
        PreviewFeature.WorkIqRetrieve => "workiq_retrieve_disabled",
        _ => throw new ArgumentOutOfRangeException(nameof(feature), feature, "Only tool-gating features have a refusal reason code."),
    };
}
