using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using M365Gateway.Core.Tools;

namespace M365Gateway.Infrastructure.Tools;

/// <summary>
/// Renders the tool reference (docs/TOOL_REFERENCE.md) from the reviewed tool catalogue (AGW-TOOL-010). The output is
/// deterministic: catalogue order, invariant culture, and JSON re-indented with the catalogue's own property order. The
/// test suite compares the committed file with this output, so a catalogue change without a regenerated reference fails
/// the build. The renderer only describes the catalogue; it changes no access, approval or schema behaviour.
/// </summary>
public static class ToolReferenceRenderer
{
    private const string Generator = "src/M365Gateway.Infrastructure/Tools/ToolReferenceRenderer.cs";

    private static readonly JsonSerializerOptions IndentedJson = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string Render(IReadOnlyList<ToolDefinition> tools)
    {
        ArgumentNullException.ThrowIfNull(tools);

        var sb = new StringBuilder();
        sb.Append("<!-- Generated from the tool catalogue by ").Append(Generator).Append(". Do not edit by hand. ");
        sb.Append("Regenerate with: M365_UPDATE_TOOL_REFERENCE=1 dotnet test M365AgentGateway.sln -c Release --filter ToolReferenceDocumentTests -->\n\n");
        sb.Append("# Tool reference\n\n");
        sb.Append($"The gateway catalogue has {tools.Count.ToString(CultureInfo.InvariantCulture)} tools. Each entry states the access, approval, provider and schema settings the gateway enforces. This page describes them; it does not change them. Permission names are the delegated or application permissions a token must carry for the call.").Append("\n\n");

        sb.Append("## Summary\n\n");
        sb.Append("| Tool | Operation | Risk | Data sensitivity | Approval | Auth modes | Feature gate | Deprecated |\n");
        sb.Append("|---|---|---|---|---|---|---|---|\n");
        foreach (var tool in tools)
        {
            sb.Append("| `").Append(tool.Name).Append("` | ")
                .Append(tool.Operation).Append(" | ")
                .Append(tool.Risk).Append(" | ")
                .Append(tool.DataSensitivity).Append(" | ")
                .Append(tool.RequiresApproval ? "Always" : "No").Append(" | ")
                .Append(Cell(AuthModes(tool))).Append(" | ")
                .Append(Cell(FeatureGate(tool))).Append(" | ")
                .Append(tool.Deprecation is null ? "No" : Cell($"Since {tool.Deprecation.DeprecatedInVersion}")).Append(" |\n");
        }
        sb.Append('\n');

        sb.Append("## Tools\n\n");
        foreach (var tool in tools)
        {
            AppendTool(sb, tool);
        }

        return sb.ToString();
    }

    private static void AppendTool(StringBuilder sb, ToolDefinition tool)
    {
        sb.Append("### `").Append(tool.Name).Append("`\n\n");
        sb.Append("**").Append(tool.Title).Append("**. ").Append(tool.Description).Append("\n\n");

        sb.Append("- Operation: ").Append(tool.Operation).Append('\n');
        sb.Append("- Risk: ").Append(tool.Risk).Append('\n');
        sb.Append("- Data sensitivity: ").Append(tool.DataSensitivity).Append('\n');
        sb.Append("- Requires approval: ").Append(tool.RequiresApproval ? "Always" : "No").Append('\n');
        sb.Append("- Provider: `").Append(tool.Provider).Append("`, version ").Append(tool.Version)
            .Append(", timeout ").Append(tool.TimeoutSeconds.ToString(CultureInfo.InvariantCulture)).Append(" s\n");
        sb.Append("- Rate limit category: `").Append(tool.RateLimitCategory).Append("`\n");
        sb.Append("- Content trust: ").Append(tool.ContentTrust.Level).Append(" (source: ").Append(tool.ContentTrust.Source).Append(")\n");
        sb.Append("- Delegated permissions: ").Append(CodeList(tool.RequiredDelegatedPermissions)).Append('\n');
        sb.Append("- Application permissions: ").Append(CodeList(tool.RequiredApplicationPermissions)).Append('\n');
        sb.Append("- Auth modes: ").Append(AuthModes(tool)).Append('\n');
        sb.Append("- Sites.Selected: ").Append(tool.SupportsSitesSelected ? "supported" : "not supported").Append('\n');
        sb.Append("- Feature gate: ").Append(FeatureGate(tool)).Append('\n');
        sb.Append("- Resource argument: ").Append(tool.ResourceArgument is null ? "none" : $"`{tool.ResourceArgument}`").Append('\n');
        sb.Append("- Constraints: ").Append(Constraints(tool)).Append('\n');
        if (tool.MaxOutputStringCharacters is { } maxChars)
        {
            sb.Append("- Maximum output string characters: ").Append(maxChars.ToString(CultureInfo.InvariantCulture)).Append('\n');
        }
        if (tool.Deprecation is { } deprecation)
        {
            sb.Append("- Deprecated in ").Append(deprecation.DeprecatedInVersion);
            sb.Append(deprecation.SunsetOn is { } sunset ? ", sunset on " + sunset.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : string.Empty);
            sb.Append(deprecation.ReplacedBy is null ? string.Empty : $", replaced by `{deprecation.ReplacedBy}`");
            sb.Append(". ").Append(deprecation.Reason).Append('\n');
        }
        sb.Append('\n');

        if (tool.ExampleArguments is { } example)
        {
            AppendJson(sb, "Example arguments", example);
        }
        AppendJson(sb, "Input schema", tool.InputSchema);
        if (tool.OutputSchema is { } output)
        {
            AppendJson(sb, "Output schema", output);
        }
    }

    private static void AppendJson(StringBuilder sb, string heading, string json)
    {
        sb.Append(heading).Append(":\n\n");
        sb.Append("```json\n").Append(Reindent(json)).Append("\n```\n\n");
    }

    /// <summary>Re-serialises a catalogue JSON string with indentation, keeping its property order.</summary>
    private static string Reindent(string json)
    {
        using var document = JsonDocument.Parse(json);
        return JsonSerializer.Serialize(document.RootElement, IndentedJson);
    }

    private static string AuthModes(ToolDefinition tool) =>
        tool.SupportedAuthenticationModes.Count == 0
            ? "none"
            : string.Join(", ", tool.SupportedAuthenticationModes.Select(m => m.ToString()));

    private static string FeatureGate(ToolDefinition tool)
    {
        if (tool.RequiresFileTextEnabled) return "`Gateway:FileText:Enabled`";
        if (tool.RequiresFileWriteEnabled) return "`Gateway:FileWrite:Enabled`";
        if (tool.RequiresMailBodyEnabled) return "`Gateway:MailBody:Enabled`";
        return "none";
    }

    private static string Constraints(ToolDefinition tool) =>
        tool.Constraints.Count == 0
            ? "none"
            : string.Join("; ", tool.Constraints.Select(c =>
                c.EndArgument is null
                    ? $"`{c.Argument}` ({c.Type})"
                    : $"`{c.Argument}` to `{c.EndArgument}` ({c.Type})"));

    private static string CodeList(IReadOnlyList<string> values) =>
        values.Count == 0 ? "none" : string.Join(", ", values.Select(v => $"`{v}`"));

    /// <summary>Escapes the characters that would break a Markdown table cell.</summary>
    private static string Cell(string text) => text.Replace("|", "\\|", StringComparison.Ordinal);

}
