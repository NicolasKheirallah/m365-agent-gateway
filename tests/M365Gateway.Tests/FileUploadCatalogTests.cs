using System.Text.Json;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Tools;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// AGW-SPO-006 at the catalog. <c>m365_upload_text_file</c> is a delegated write that needs a human approval for every
/// execution. It exists only while <c>Gateway:FileWrite:Enabled</c> is set, and no default agent or policy names it.
/// The input schema is the first line of defence for names and identifiers, so it is pinned here as well.
/// </summary>
[Trait("Category", "Unit")]
public sealed class FileUploadCatalogTests
{
    private const string Upload = "m365_upload_text_file";

    [Fact]
    public void The_tool_is_a_delegated_approval_bound_write_of_high_risk_and_feature_gated()
    {
        Assert.True(ToolCatalog.TryGet(Upload, out var tool));

        Assert.Equal(new[] { "Files.ReadWrite" }, tool.RequiredDelegatedPermissions);
        Assert.Empty(tool.RequiredApplicationPermissions);
        Assert.DoesNotContain(AuthenticationMode.Application, tool.SupportedAuthenticationModes);
        Assert.Empty(tool.RequiredPermissionsFor(AuthenticationMode.Application, sitesSelected: false));
        Assert.False(tool.SupportsSitesSelected);
        Assert.Equal(ToolOperation.Write, tool.Operation);
        Assert.True(tool.RequiresApproval);
        Assert.Equal(ToolRisk.High, tool.Risk);
        Assert.Equal(DataSensitivity.Confidential, tool.DataSensitivity);
        Assert.Equal("write", tool.RateLimitCategory);
        Assert.Equal("drive_id", tool.ResourceArgument);
        Assert.True(tool.RequiresFileWriteEnabled);
        Assert.False(tool.RequiresFileTextEnabled);
        Assert.Equal(ToolContentTrust.StructuredServiceMetadata, tool.ContentTrust);
    }

    [Fact]
    public void No_other_tool_is_gated_by_the_upload_setting()
    {
        Assert.All(ToolCatalog.All.Where(t => t.Name != Upload), t => Assert.False(t.RequiresFileWriteEnabled));
    }

    [Theory]
    [InlineData("""{"drive_id":"drv-1","parent_id":"fld-1","file_name":"notes.txt","content_text":"hello"}""", true)]
    [InlineData("""{"drive_id":"drv-1","parent_id":"fld-1","file_name":"Q1 plan_v2.md","content_text":"# Plan"}""", true)]
    [InlineData("""{"drive_id":"drv-1","parent_id":"fld-1","file_name":"data.csv","content_text":"a,b"}""", true)]
    [InlineData("""{"drive_id":"drv-1","parent_id":"fld-1","file_name":"data.json","content_text":"{}"}""", true)]
    [InlineData("""{"drive_id":"drv-1","parent_id":"fld-1","file_name":"notes.txt"}""", false)]
    [InlineData("""{"drive_id":"drv-1","parent_id":"fld-1","content_text":"hello"}""", false)]
    [InlineData("""{"drive_id":"drv-1","file_name":"notes.txt","content_text":"hello"}""", false)]
    [InlineData("""{"parent_id":"fld-1","file_name":"notes.txt","content_text":"hello"}""", false)]
    [InlineData("""{"drive_id":"drv-1","parent_id":"fld-1","file_name":"notes.txt","content_text":""}""", false)]
    [InlineData("""{"drive_id":"drv-1","parent_id":"fld-1","file_name":"notes.txt","content_text":"hello","overwrite":true}""", false)]
    [InlineData("""{"drive_id":"drv-1","parent_id":"fld-1","file_name":"notes.txt","content_text":"hello","conflictBehavior":"replace"}""", false)]
    [InlineData("""{"drive_id":"drv-1","parent_id":"fld-1","file_name":"notes.txt","content_text":"hello","url":"https://x.example"}""", false)]
    [InlineData("""{"drive_id":"drv-1","parent_id":"fld-1","file_name":"notes.exe","content_text":"hello"}""", false)]
    [InlineData("""{"drive_id":"drv-1","parent_id":"fld-1","file_name":"notes.html","content_text":"hello"}""", false)]
    [InlineData("""{"drive_id":"drv-1","parent_id":"fld-1","file_name":"notes.txt.exe","content_text":"hello"}""", false)]
    [InlineData("""{"drive_id":"drv-1","parent_id":"fld-1","file_name":"../notes.txt","content_text":"hello"}""", false)]
    [InlineData("""{"drive_id":"drv-1","parent_id":"fld-1","file_name":"a/b.txt","content_text":"hello"}""", false)]
    [InlineData("""{"drive_id":"drv-1","parent_id":"fld-1","file_name":"a\\b.txt","content_text":"hello"}""", false)]
    [InlineData("""{"drive_id":"drv-1","parent_id":"fld-1","file_name":"a:b.txt","content_text":"hello"}""", false)]
    [InlineData("""{"drive_id":"drv-1","parent_id":"fld-1","file_name":".hidden.txt","content_text":"hello"}""", false)]
    [InlineData("""{"drive_id":"drv-1","parent_id":"fld-1","file_name":"..txt","content_text":"hello"}""", false)]
    [InlineData("""{"drive_id":"drv 1","parent_id":"fld-1","file_name":"notes.txt","content_text":"hello"}""", false)]
    [InlineData("""{"drive_id":"drv-1","parent_id":"../root","file_name":"notes.txt","content_text":"hello"}""", false)]
    public void The_input_schema_accepts_only_the_declared_fields_and_plain_names(string arguments, bool valid)
    {
        var tool = ToolCatalog.Get(Upload);

        var result = JsonSchemaValidation.Validate(tool.InputSchema, Json(arguments));

        Assert.Equal(valid, result.IsValid);
    }

    [Fact]
    public void The_output_schema_holds_only_identifiers_counts_and_a_timestamp()
    {
        var tool = ToolCatalog.Get(Upload);
        using var schema = JsonDocument.Parse(tool.OutputSchema!);

        var properties = schema.RootElement.GetProperty("properties").EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();

        Assert.Equal(new[] { "accepted", "byteCount", "itemId", "submittedAt" }, properties);
    }

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();
}
