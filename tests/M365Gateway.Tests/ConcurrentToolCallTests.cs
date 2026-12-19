using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Audit;
using M365Gateway.Tests.TestSupport;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace M365Gateway.Tests;

[Trait("Category", "Security")]
public sealed class ConcurrentToolCallTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task Fifty_concurrent_read_calls_complete_with_distinct_requests_and_valid_audit_chain()
    {
        using var factory = new TestGatewayFactory();
        var http = factory.CreateClient();
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri("http://localhost/mcp"),
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {factory.AgentKey}" },
        }, http);
        await using var client = await McpClient.CreateAsync(transport);
        var started = Stopwatch.StartNew();
        var calls = Enumerable.Range(0, 50)
            .Select(_ => client.CallToolAsync("m365_user_profile", new Dictionary<string, object?>()).AsTask())
            .ToArray();
        var rawResults = await Task.WhenAll(calls).WaitAsync(TimeSpan.FromSeconds(30));
        var elapsed = started.Elapsed;

        var requestIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in rawResults)
        {
            Assert.False(raw.IsError);
            var text = string.Join("", raw.Content.OfType<TextContentBlock>().Select(block => block.Text));
            var envelope = JsonSerializer.Deserialize<ToolResultEnvelope>(text, JsonOptions)!;
            Assert.True(envelope.Ok);
            Assert.Equal(ToolResultStatuses.Completed, envelope.Status);
            Assert.Equal("Adele Vance", envelope.Data?.GetProperty("displayName").GetString());
            Assert.Equal("synthetic-mock", envelope.Meta.DataSource);
            Assert.True(requestIds.Add(envelope.Meta.RequestId));
            Assert.DoesNotContain("access_token", text, StringComparison.OrdinalIgnoreCase);
        }
        Assert.Equal(50, requestIds.Count);
        Assert.True(elapsed < TimeSpan.FromSeconds(30));

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        Assert.Equal(50, await db.AuditEvents.CountAsync(entry =>
            entry.EventType == "tool.invocation" && entry.ToolName == "m365_user_profile"));
        var audit = scope.ServiceProvider.GetRequiredService<IAuditService>();
        Assert.True((await audit.VerifyChainAsync(CancellationToken.None)).Valid);
    }
}
