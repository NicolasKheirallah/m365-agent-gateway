using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using M365Gateway.Core.Identity;
using M365Gateway.Core.Providers;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Providers;
using M365Gateway.Tests.TestSupport;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// Verifies that provider-level throttling reaches the MCP envelope. The seeded connection is the
/// synthetic mock, so the mock provider is wrapped to fail with a throttled read.
/// </summary>
[Trait("Category", "MCP")]
public sealed class GraphRetryEnvelopeTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task Throttled_read_reports_the_upstream_retry_after_in_envelope_error_details()
    {
        using var factory = new TestGatewayFactory(configureServices: services =>
        {
            services.RemoveAll<IMicrosoft365Provider>();
            services.AddSingleton<IMicrosoft365Provider>(sp => new ThrottlingProvider(sp.GetRequiredService<MockMicrosoft365Provider>()));
        });
        await using var client = await ConnectAsync(factory);

        var envelope = await CallAsync(client, "m365_user_profile");

        Assert.False(envelope.Ok);
        Assert.Equal("provider_error", envelope.Status);
        Assert.Equal("throttled", envelope.Error?.Code);
        Assert.Equal("7", envelope.Error?.Details?["retryAfterSeconds"]);
    }

    private static async Task<McpClient> ConnectAsync(TestGatewayFactory factory)
    {
        var http = factory.CreateClient();
        var transport = new ModelContextProtocol.Client.HttpClientTransport(new ModelContextProtocol.Client.HttpClientTransportOptions
        {
            Endpoint = new Uri("http://localhost/mcp"),
            AdditionalHeaders = new Dictionary<string, string>
            {
                ["Authorization"] = $"Bearer {factory.AgentKey}",
            },
        }, http);
        return await McpClient.CreateAsync(transport);
    }

    private static async Task<ToolResultEnvelope> CallAsync(McpClient client, string tool)
    {
        var raw = await client.CallToolAsync(tool, new Dictionary<string, object?>());
        var text = string.Join("", raw.Content.OfType<TextContentBlock>().Select(c => c.Text));
        return JsonSerializer.Deserialize<ToolResultEnvelope>(text, JsonOptions)
               ?? throw new InvalidOperationException("MCP tool result did not deserialize as a gateway envelope.");
    }

    private sealed class ThrottlingProvider(IMicrosoft365Provider inner) : IMicrosoft365Provider
    {
        public string ProviderId => inner.ProviderId;
        public string DataSource => inner.DataSource;
        public bool IsSynthetic => inner.IsSynthetic;

        public Task<ProviderResult> ExecuteAsync(IdentityContext identity, JsonElement arguments, DownstreamCredential? credential, CancellationToken cancellationToken) =>
            Task.FromException<ProviderResult>(new ProviderException("throttled", "Microsoft Graph throttled the request.", transient: true)
            {
                RetryAfterSeconds = 7,
            });

        public Task<ProviderHealth> CheckHealthAsync(string tenantId, CancellationToken cancellationToken) =>
            inner.CheckHealthAsync(tenantId, cancellationToken);
    }
}
