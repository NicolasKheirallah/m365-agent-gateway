using System.Text.Json;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Tools;
using M365Gateway.Tests.TestSupport;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>AGW-TOOL-006 through the MCP surface: paging with gateway cursors, and refusals for tampered,
/// re-argued, cross-agent and client-supplied next links.</summary>
[Trait("Category", "MCP")]
public sealed class PaginationEnvelopeTests
{
    private const string MailTool = "m365_list_mail_metadata";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task Mail_list_walks_every_page_through_gateway_cursors_without_repeats()
    {
        using var factory = new TestGatewayFactory();
        await using var client = await ConnectAsync(factory, factory.AgentKey);
        var everything = await CallAsync(client, MailTool, new() { ["top"] = 25 });
        var total = everything.Data!.Value.GetProperty("count").GetInt32();

        var ids = new List<string>();
        string? cursor = null;
        var pages = 0;
        do
        {
            var arguments = new Dictionary<string, object?> { ["top"] = 2 };
            if (cursor is not null) arguments["cursor"] = cursor;
            var envelope = await CallAsync(client, MailTool, arguments);
            Assert.True(envelope.Ok);
            ids.AddRange(envelope.Data!.Value.GetProperty("messages").EnumerateArray().Select(m => m.GetProperty("id").GetString()!));
            cursor = envelope.Data.Value.GetProperty("nextCursor").GetString();
            pages++;
            Assert.True(pages <= total, "Paging did not terminate.");
        }
        while (cursor is not null);

        Assert.True(pages > 1, "The synthetic mailbox should span more than one page at top=2.");
        Assert.Equal(total, ids.Count);
        Assert.Equal(ids.Count, ids.Distinct().Count());
    }

    [Fact]
    public async Task A_tampered_cursor_is_refused_with_invalid_cursor()
    {
        using var factory = new TestGatewayFactory();
        await using var client = await ConnectAsync(factory, factory.AgentKey);
        var first = await CallAsync(client, MailTool, new() { ["top"] = 1 });
        var cursor = first.Data!.Value.GetProperty("nextCursor").GetString()!;

        var envelope = await CallAsync(client, MailTool, new() { ["top"] = 1, ["cursor"] = Tamper(cursor) });

        Assert.False(envelope.Ok);
        Assert.Equal("invalid_cursor", envelope.Error?.Code);
    }

    [Fact]
    public async Task A_cursor_reused_with_different_arguments_is_refused_with_invalid_cursor()
    {
        using var factory = new TestGatewayFactory();
        await using var client = await ConnectAsync(factory, factory.AgentKey);
        var first = await CallAsync(client, MailTool, new() { ["top"] = 1 });
        var cursor = first.Data!.Value.GetProperty("nextCursor").GetString()!;

        var envelope = await CallAsync(client, MailTool, new() { ["top"] = 2, ["cursor"] = cursor });

        Assert.False(envelope.Ok);
        Assert.Equal("invalid_cursor", envelope.Error?.Code);
    }

    [Fact]
    public async Task A_cursor_issued_to_one_agent_is_refused_for_another_agent()
    {
        using var factory = new TestGatewayFactory();
        await using var standard = await ConnectAsync(factory, factory.AgentKey);
        await using var readOnly = await ConnectAsync(factory, factory.ReadOnlyKey);
        var first = await CallAsync(standard, MailTool, new() { ["top"] = 1 });
        var cursor = first.Data!.Value.GetProperty("nextCursor").GetString()!;

        var envelope = await CallAsync(readOnly, MailTool, new() { ["top"] = 1, ["cursor"] = cursor });

        Assert.False(envelope.Ok);
        Assert.Equal("invalid_cursor", envelope.Error?.Code);
    }

    [Fact]
    public async Task A_client_supplied_next_link_is_refused_by_the_input_schema()
    {
        using var factory = new TestGatewayFactory();
        await using var client = await ConnectAsync(factory, factory.AgentKey);

        var envelope = await CallAsync(client, MailTool, new()
        {
            ["top"] = 1,
            ["nextLink"] = "https://evil.example/v1.0/me/messages?$skiptoken=x",
        });

        Assert.False(envelope.Ok);
        Assert.Equal("validation_error", envelope.Error?.Code);
    }

    [Theory]
    [InlineData("m365_search_files")]
    [InlineData("m365_list_sites")]
    [InlineData("m365_list_drives")]
    [InlineData("m365_list_calendar_events")]
    [InlineData("m365_list_mail_metadata")]
    public void Every_list_tool_accepts_an_opaque_cursor_and_no_client_next_link(string tool)
    {
        var definition = ToolCatalog.All.Single(t => t.Name == tool);
        var schema = definition.InputSchema;

        Assert.Contains("\"cursor\"", schema, StringComparison.Ordinal);
        Assert.DoesNotContain("nextLink", schema, StringComparison.Ordinal);
        Assert.Contains("\"maxLength\": 8192", schema, StringComparison.Ordinal);
    }

    private static string Tamper(string cursor)
    {
        var middle = cursor.Length / 2;
        return cursor[..middle] + (cursor[middle] == 'A' ? 'B' : 'A') + cursor[(middle + 1)..];
    }

    private static async Task<McpClient> ConnectAsync(TestGatewayFactory factory, string apiKey)
    {
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri("http://localhost/mcp"),
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {apiKey}" },
        }, factory.CreateClient());
        return await McpClient.CreateAsync(transport);
    }

    private static async Task<ToolResultEnvelope> CallAsync(McpClient client, string tool, Dictionary<string, object?> arguments)
    {
        var raw = await client.CallToolAsync(tool, arguments);
        var text = string.Join("", raw.Content.OfType<TextContentBlock>().Select(c => c.Text));
        return JsonSerializer.Deserialize<ToolResultEnvelope>(text, JsonOptions)
               ?? throw new InvalidOperationException("MCP tool result did not deserialize as a gateway envelope.");
    }
}
