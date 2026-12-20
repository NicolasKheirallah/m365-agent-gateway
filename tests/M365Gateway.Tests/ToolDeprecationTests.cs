using M365Gateway.Core.Auth;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Tools;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>Tool deprecation and sunset metadata (AGW-TOOL-007). Metadata only: no tool is deprecated yet.</summary>
public sealed class ToolDeprecationTests
{
    private static ToolDefinition Tool(string name, string version = "1.0.0", ToolDeprecation? deprecation = null) => new()
    {
        Name = name,
        Title = name,
        Description = "Synthetic deprecation fixture.",
        InputSchema = """{"type":"object","additionalProperties":false}""",
        RequiredDelegatedPermissions = ["User.Read"],
        SupportedAuthenticationModes = [AuthenticationMode.OnBehalfOf],
        Operation = ToolOperation.Read,
        Risk = ToolRisk.Low,
        RateLimitCategory = "read",
        DataSensitivity = DataSensitivity.Internal,
        Provider = "graph",
        Version = version,
        ContentTrust = ToolContentTrust.StructuredServiceMetadata,
        Deprecation = deprecation,
    };

    private static ToolDeprecation Deprecation(string deprecatedIn = "1.0.0", DateOnly? sunsetOn = null, string? replacedBy = null, string reason = "Replaced by a newer contract.") => new()
    {
        DeprecatedInVersion = deprecatedIn,
        SunsetOn = sunsetOn,
        ReplacedBy = replacedBy,
        Reason = reason,
    };

    [Fact]
    public void Every_catalog_deprecation_is_valid()
    {
        foreach (var tool in ToolCatalog.All)
        {
            Assert.Empty(ToolDeprecation.Validate(tool, ToolCatalog.All));
        }
    }

    [Fact]
    public void Deprecation_names_the_tool_version_it_was_deprecated_in()
    {
        var tool = Tool("m365_fixture_old", version: "1.1.0", deprecation: Deprecation(deprecatedIn: "1.0.0"));

        var errors = ToolDeprecation.Validate(tool, [tool]);

        Assert.Contains("Deprecation of 'm365_fixture_old' must name its current version 1.1.0.", errors);
    }

    [Fact]
    public void Replacement_must_be_another_catalog_tool_that_is_not_deprecated()
    {
        var old = Tool("m365_fixture_old", deprecation: Deprecation(replacedBy: "m365_fixture_missing"));
        var selfReplaced = Tool("m365_fixture_self", deprecation: Deprecation(replacedBy: "m365_fixture_self"));
        var replacementDeprecated = Tool("m365_fixture_retired", deprecation: Deprecation(replacedBy: "m365_fixture_gone"));
        var gone = Tool("m365_fixture_gone", deprecation: Deprecation());

        Assert.Contains("Deprecation of 'm365_fixture_old' names replacement 'm365_fixture_missing', which is not in the catalogue.",
            ToolDeprecation.Validate(old, [old, gone]));
        Assert.Contains("Deprecation of 'm365_fixture_self' cannot name the tool itself as its replacement.",
            ToolDeprecation.Validate(selfReplaced, [selfReplaced]));
        Assert.Contains("Deprecation of 'm365_fixture_retired' names replacement 'm365_fixture_gone', which is itself deprecated.",
            ToolDeprecation.Validate(replacementDeprecated, [replacementDeprecated, gone]));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Deprecation_requires_a_reason(string reason)
    {
        var tool = Tool("m365_fixture_reason", deprecation: Deprecation(reason: reason));

        Assert.Contains("Deprecation of 'm365_fixture_reason' requires a reason.", ToolDeprecation.Validate(tool, [tool]));
    }

    [Fact]
    public void Deprecated_tool_without_sunset_or_replacement_is_valid()
    {
        var tool = Tool("m365_fixture_quiet", deprecation: Deprecation());

        Assert.Empty(ToolDeprecation.Validate(tool, [tool]));
    }

    [Fact]
    public void Metadata_carries_the_sunset_date_as_a_calendar_date_and_the_replacement()
    {
        var deprecation = Deprecation(sunsetOn: new DateOnly(2027, 6, 30), replacedBy: "m365_list_mail_metadata", reason: "Renamed for consistency.");

        var metadata = deprecation.ToMetadata();

        Assert.Equal("1.0.0", metadata["deprecatedInVersion"]);
        Assert.Equal("2027-06-30", metadata["sunsetOn"]);
        Assert.Equal("m365_list_mail_metadata", metadata["replacedBy"]);
        Assert.Equal("Renamed for consistency.", metadata["reason"]);
    }

    [Fact]
    public void Metadata_uses_null_for_an_unplanned_sunset_and_no_replacement()
    {
        var metadata = Deprecation().ToMetadata();

        Assert.Null(metadata["sunsetOn"]);
        Assert.Null(metadata["replacedBy"]);
    }
}
