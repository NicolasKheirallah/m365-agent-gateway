using M365Gateway.Infrastructure.Tools;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// AGW-TOOL-010. docs/TOOL_REFERENCE.md is rendered from the tool catalogue. These tests fail when the committed file no
/// longer matches the catalogue, so a catalogue change cannot ship with a stale reference. To regenerate the file, run
/// <c>M365_UPDATE_TOOL_REFERENCE=1 dotnet test M365AgentGateway.sln -c Release --filter ToolReferenceDocumentTests</c>.
/// </summary>
[Trait("Category", "Unit")]
public sealed class ToolReferenceDocumentTests
{
    private const string UpdateVariable = "M365_UPDATE_TOOL_REFERENCE";

    [Fact]
    public void Committed_tool_reference_matches_the_catalogue()
    {
        var rendered = ToolReferenceRenderer.Render(ToolCatalog.All);
        var path = Path.Combine(RepositoryRoot(), "docs", "TOOL_REFERENCE.md");

        if (Environment.GetEnvironmentVariable(UpdateVariable) == "1")
        {
            File.WriteAllText(path, rendered);
            return;
        }

        Assert.True(File.Exists(path), $"{path} is missing. Regenerate it with {UpdateVariable}=1.");
        var committed = File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.True(
            committed == rendered,
            $"docs/TOOL_REFERENCE.md is out of date with the tool catalogue. Regenerate it with {UpdateVariable}=1 and commit the result.");
    }

    [Fact]
    public void Every_catalogue_tool_has_a_summary_row_and_a_reference_section()
    {
        var rendered = ToolReferenceRenderer.Render(ToolCatalog.All);

        Assert.Contains($"{ToolCatalog.All.Count} tools", rendered, StringComparison.Ordinal);
        foreach (var tool in ToolCatalog.All)
        {
            Assert.Contains($"| `{tool.Name}` |", rendered, StringComparison.Ordinal);
            Assert.Contains($"### `{tool.Name}`", rendered, StringComparison.Ordinal);
        }
    }

    private static string RepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "M365AgentGateway.sln")))
            {
                return dir.FullName;
            }
        }
        throw new InvalidOperationException("The repository root (M365AgentGateway.sln) was not found above the test output.");
    }
}
