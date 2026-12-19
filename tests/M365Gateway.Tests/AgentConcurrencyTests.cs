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

[Trait("Category", "Security")]
public sealed class AgentConcurrencyTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private sealed class BlockingProvider(
        IMicrosoft365Provider inner,
        TaskCompletionSource<bool> entered,
        TaskCompletionSource<bool> release) : IMicrosoft365Provider
    {
        private int _blockedOnce;
        public string ProviderId => inner.ProviderId;
        public string DataSource => inner.DataSource;
        public bool IsSynthetic => inner.IsSynthetic;

        public async Task<ProviderResult> ExecuteAsync(
            IdentityContext identity,
            JsonElement arguments,
            DownstreamCredential? credential,
            CancellationToken cancellationToken)
        {
            if (identity.Operation == "m365_user_profile" && Interlocked.CompareExchange(ref _blockedOnce, 1, 0) == 0)
            {
                entered.TrySetResult(true);
                await release.Task.WaitAsync(cancellationToken);
            }
            return await inner.ExecuteAsync(identity, arguments, credential, cancellationToken);
        }

        public Task<ProviderHealth> CheckHealthAsync(string tenantId, CancellationToken cancellationToken) =>
            inner.CheckHealthAsync(tenantId, cancellationToken);
    }

    private sealed class BlockingRegistry(IMicrosoft365Provider provider) : IProviderRegistry
    {
        public IMicrosoft365Provider? Resolve(string providerId) => providerId == MockMicrosoft365Provider.Id ? provider : null;
        public IReadOnlyCollection<IMicrosoft365Provider> All => [provider];
    }

    private static async Task<McpClient> ConnectAsync(TestGatewayFactory factory, string apiKey)
    {
        var http = factory.CreateClient();
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri("http://localhost/mcp"),
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {apiKey}" },
        }, http);
        return await McpClient.CreateAsync(transport);
    }

    private static async Task<ToolResultEnvelope> EnvelopeOfAsync(CallToolResult raw)
    {
        var text = string.Join("", raw.Content.OfType<TextContentBlock>().Select(block => block.Text));
        return JsonSerializer.Deserialize<ToolResultEnvelope>(text, JsonOptions)
               ?? throw new InvalidOperationException("Missing gateway envelope.");
    }

    [Fact]
    public async Task Per_agent_in_flight_limit_denies_second_call_with_retry_metadata_and_releases_after_completion()
    {
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var factory = new TestGatewayFactory(services =>
        {
            services.RemoveAll<IProviderRegistry>();
            services.AddSingleton<IProviderRegistry>(sp => new BlockingRegistry(
                new BlockingProvider(sp.GetRequiredService<MockMicrosoft365Provider>(), entered, release)));
        }, new Dictionary<string, string?>
        {
            ["Gateway:Concurrency:MaxInFlightPerAgent"] = "1",
        });
        await using var firstClient = await ConnectAsync(factory, factory.AgentKey);
        await using var secondClient = await ConnectAsync(factory, factory.AgentKey);
        await using var otherAgent = await ConnectAsync(factory, factory.ReadOnlyKey);
        var firstTask = firstClient.CallToolAsync("m365_user_profile", new Dictionary<string, object?>());
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            var limitedRaw = await secondClient.CallToolAsync("m365_user_profile", new Dictionary<string, object?>());
            Assert.True(limitedRaw.IsError);
            var limited = await EnvelopeOfAsync(limitedRaw);
            Assert.Equal(ToolResultStatuses.RateLimited, limited.Status);
            Assert.Equal("rate_limit", limited.Error?.Category);
            Assert.Equal("agent_concurrency_limited", limited.Error?.Code);
            Assert.Equal("1", limited.Error?.Details?["retryAfterSeconds"]);
            Assert.Equal("gateway", limited.Meta.DataSource);

            // The bound is per agent: another authenticated agent can still execute concurrently.
            var otherRaw = await otherAgent.CallToolAsync("m365_user_profile", new Dictionary<string, object?>());
            Assert.False(otherRaw.IsError);
            Assert.Equal(ToolResultStatuses.Completed, (await EnvelopeOfAsync(otherRaw)).Status);
        }
        finally
        {
            release.TrySetResult(true);
        }

        var firstRaw = await firstTask;
        Assert.False(firstRaw.IsError);
        Assert.Equal(ToolResultStatuses.Completed, (await EnvelopeOfAsync(firstRaw)).Status);
        var afterReleaseRaw = await secondClient.CallToolAsync("m365_user_profile", new Dictionary<string, object?>());
        Assert.False(afterReleaseRaw.IsError);
        Assert.Equal(ToolResultStatuses.Completed, (await EnvelopeOfAsync(afterReleaseRaw)).Status);
    }

    [Fact]
    public async Task Agent_in_flight_limit_out_of_range_configuration_fails_startup()
    {
        foreach (var invalid in new[] { "-1", "1001" })
        {
            await using var factory = new TestGatewayFactory(extraConfig: new Dictionary<string, string?>
            {
                ["Gateway:Concurrency:MaxInFlightPerAgent"] = invalid,
            });
            var error = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
            Assert.Contains("MaxInFlightPerAgent", error.Message, StringComparison.Ordinal);
        }
    }
}
