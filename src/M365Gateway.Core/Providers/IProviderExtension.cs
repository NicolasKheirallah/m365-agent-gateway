using M365Gateway.Core.Tools;

namespace M365Gateway.Core.Providers;

/// <summary>
/// Public extension contract for third-party Microsoft providers (AGW-TOOL-009).
/// Extensions declare their reviewed tool definitions and execute only through the gateway pipeline;
/// they never bypass policy, approval, output sanitization, or audit.
/// </summary>
public interface IToolProviderExtension : IMicrosoft365Provider
{
    string ExtensionName { get; }
    string Version { get; }
    IReadOnlyList<ToolDefinition> Tools { get; }
}
