using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using M365Gateway.Core.Identity;
using M365Gateway.Core.Providers;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Providers;
using M365Gateway.Tests.TestSupport;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// The circuit breaker in the tool pipeline (AGW-PERF-005). The upstream is a non-synthetic stand-in for Graph that
/// fails with a transient outage while it is unhealthy. A refused call never reaches it, is audited with its own reason,
/// and the circuit admits a probe once the open period has passed.
/// </summary>
[Trait("Category", "MCP")]
public sealed class GraphCircuitBreakerPipelineTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task Repeated_outages_open_the_circuit_and_later_calls_are_refused_before_the_upstream_is_reached()
    {
        var upstream = new UpstreamStandIn();
        using var factory = CreateFactory(upstream);
        await using var client = await ConnectAsync(factory);

        for (var i = 0; i < 5; i++)
        {
            var failed = await CallAsync(client, "m365_user_profile");
            Assert.Equal("provider_error", failed.Status);
            Assert.Equal("provider_unavailable", failed.Error?.Code);
        }
        Assert.Equal(5, upstream.Calls);

        var refused = await CallAsync(client, "m365_user_profile");

        Assert.Equal("provider_error", refused.Status);
        Assert.Equal("provider_circuit_open", refused.Error?.Code);
        Assert.True(int.Parse(refused.Error!.Details!["retryAfterSeconds"], System.Globalization.CultureInfo.InvariantCulture) > 0);
        Assert.Equal(5, upstream.Calls);
        Assert.Equal("graph_circuit_open", await ReasonCodeAsync(factory, refused.Meta.RequestId));
    }

    [Fact]
    public async Task The_circuit_admits_a_probe_after_the_open_period_and_closes_when_the_upstream_recovers()
    {
        var upstream = new UpstreamStandIn();
        using var factory = CreateFactory(upstream);
        await using var client = await ConnectAsync(factory);
        for (var i = 0; i < 5; i++)
        {
            await CallAsync(client, "m365_user_profile");
        }

        factory.Clock.Advance(TimeSpan.FromSeconds(31));
        upstream.Healthy = true;

        Assert.True((await CallAsync(client, "m365_user_profile")).Ok);
        Assert.True((await CallAsync(client, "m365_user_profile")).Ok);
        Assert.Equal(7, upstream.Calls);
    }

    private static TestGatewayFactory CreateFactory(UpstreamStandIn upstream) =>
        new(configureServices: services =>
        {
            services.RemoveAll<IMicrosoft365Provider>();
            services.AddSingleton<IMicrosoft365Provider>(sp => upstream.Bind(sp.GetRequiredService<MockMicrosoft365Provider>()));
        });

    private static async Task<string?> ReasonCodeAsync(TestGatewayFactory factory, string requestId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        return (await db.AuditEvents.AsNoTracking()
            .SingleAsync(e => e.RequestId == requestId && e.EventType == "tool.invocation")).ReasonCode;
    }

    private static async Task<McpClient> ConnectAsync(TestGatewayFactory factory)
    {
        var http = factory.CreateClient();
        var transport = new HttpClientTransport(new HttpClientTransportOptions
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

    /// <summary>
    /// Stands in for Microsoft Graph: it counts the calls that reach it, fails with a transient outage while unhealthy,
    /// and otherwise answers with the synthetic mock data relabelled as a real provider.
    /// </summary>
    private sealed class UpstreamStandIn
    {
        private IMicrosoft365Provider? _mock;

        public int Calls { get; private set; }

        public bool Healthy { get; set; }

        public IMicrosoft365Provider Bind(IMicrosoft365Provider mock)
        {
            _mock = mock;
            return new Provider(this);
        }

        private sealed class Provider(UpstreamStandIn owner) : IMicrosoft365Provider
        {
            public string ProviderId => "mock";
            public string DataSource => "test-upstream";
            public bool IsSynthetic => false;

            public async Task<ProviderResult> ExecuteAsync(IdentityContext identity, JsonElement arguments, DownstreamCredential? credential, CancellationToken cancellationToken)
            {
                owner.Calls++;
                if (!owner.Healthy)
                {
                    throw new ProviderException("provider_unavailable", "Microsoft Graph is temporarily unavailable.", transient: true);
                }
                var result = await owner._mock!.ExecuteAsync(identity, arguments, credential, cancellationToken);
                return result with { DataSource = DataSource, IsSynthetic = false };
            }

            public Task<ProviderHealth> CheckHealthAsync(string tenantId, CancellationToken cancellationToken) =>
                owner._mock!.CheckHealthAsync(tenantId, cancellationToken);
        }
    }
}
