using System.Text.Json;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.Tools;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// AGW-TMO-007 at the catalog. <c>m365_read_mail_body</c> returns one message body as plain text. It is a delegated read with
/// no approval, it exists only while <c>Gateway:MailBody:Enabled</c> is set, and no default agent or policy names it.
/// </summary>
[Trait("Category", "Unit")]
public sealed class MailBodyCatalogTests
{
    private const string Body = "m365_read_mail_body";

    [Fact]
    public void The_tool_is_a_delegated_untrusted_restricted_read_gated_by_the_setting()
    {
        Assert.True(ToolCatalog.TryGet(Body, out var tool));

        Assert.Equal(new[] { "Mail.ReadBasic" }, tool.RequiredDelegatedPermissions);
        Assert.Empty(tool.RequiredApplicationPermissions);
        Assert.DoesNotContain(AuthenticationMode.Application, tool.SupportedAuthenticationModes);
        Assert.Equal(ToolOperation.Read, tool.Operation);
        Assert.False(tool.RequiresApproval);
        Assert.Equal(ToolRisk.High, tool.Risk);
        Assert.Equal(DataSensitivity.Restricted, tool.DataSensitivity);
        Assert.Equal("read", tool.RateLimitCategory);
        Assert.Equal("message_id", tool.ResourceArgument);
        Assert.Equal(ToolContentTrust.UntrustedTenantContent, tool.ContentTrust);
        Assert.True(tool.RequiresMailBodyEnabled);
        Assert.False(tool.RequiresFileTextEnabled);
        Assert.False(tool.RequiresFileWriteEnabled);
        Assert.Equal(MailBodySettings.MaxCharactersCeiling, tool.MaxOutputStringCharacters);
    }

    [Fact]
    public void No_other_tool_is_gated_by_the_mail_body_setting()
    {
        Assert.All(ToolCatalog.All.Where(t => t.Name != Body), t => Assert.False(t.RequiresMailBodyEnabled));
    }

    [Theory]
    [InlineData("""{"message_id":"msg-welcome-001"}""", true)]
    [InlineData("""{"message_id":"AAMkAGVm=="}""", true)]
    [InlineData("""{}""", false)]
    [InlineData("""{"message_id":""}""", false)]
    [InlineData("""{"message_id":"msg-1","subject":"x"}""", false)]
    [InlineData("""{"message_id":"msg-1","format":"html"}""", false)]
    [InlineData("""{"message_id":"msg 1"}""", false)]
    public void The_input_schema_accepts_one_message_identifier_and_nothing_else(string arguments, bool valid)
    {
        var tool = ToolCatalog.Get(Body);

        var result = JsonSchemaValidation.Validate(tool.InputSchema, JsonDocument.Parse(arguments).RootElement.Clone());

        Assert.Equal(valid, result.IsValid);
    }

    [Fact]
    public void The_output_schema_holds_the_text_and_its_bounds_and_no_metadata()
    {
        var tool = ToolCatalog.Get(Body);
        using var schema = JsonDocument.Parse(tool.OutputSchema!);

        var properties = schema.RootElement.GetProperty("properties").EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();

        Assert.Equal(new[] { "characterCount", "contentType", "messageId", "text", "truncated" }, properties);
    }
}
