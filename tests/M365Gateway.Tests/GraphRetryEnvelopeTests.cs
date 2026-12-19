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
/// Verifies that provider-level throttling and Graph support identifiers reach the MCP envelope and
/// the audit metadata. The seeded connection is the synthetic mock, so the mock provider is wrapped.
/// </summary>
[Trait("Category", "MCP")]
public sealed class GraphRetryEnvelopeTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task Throttled_read_reports_the_upstream_retry_after_in_envelope_error_details()
    {
        using var factory = CreateFactory(fail: true, new ProviderCallTrace("req-throttle-1", "client-throttle-1", 3));
        await using var client = await ConnectAsync(factory);

        var envelope = await CallAsync(client, "m365_user_profile");

        Assert.False(envelope.Ok);
        Assert.Equal("provider_error", envelope.Status);
        Assert.Equal("throttled", envelope.Error?.Code);
        Assert.Equal("7", envelope.Error?.Details?["retryAfterSeconds"]);
    }

    [Fact]
    public async Task Successful_read_reports_provider_request_ids_in_meta_and_audit_metadata()
    {
        using var factory = CreateFactory(fail: false, new ProviderCallTrace("req-prov-1", "client-prov-1", 1));
        await using var client = await ConnectAsync(factory);

        var envelope = await CallAsync(client, "m365_user_profile");

        Assert.True(envelope.Ok);
        Assert.Equal("req-prov-1", envelope.Meta.ProviderRequestId);
        Assert.Equal("client-prov-1", envelope.Meta.ProviderClientRequestId);
        var audit = await AuditMetadataAsync(factory, envelope.Meta.RequestId);
        Assert.Equal("req-prov-1", audit["providerRequestId"]);
        Assert.Equal("client-prov-1", audit["providerClientRequestId"]);
        Assert.Equal("1", audit["providerAttempts"]);
    }

    [Fact]
    public async Task Throttled_read_reports_provider_request_ids_and_attempts_in_meta_and_audit_metadata()
    {
        using var factory = CreateFactory(fail: true, new ProviderCallTrace("req-prov-2", "client-prov-2", 3));
        await using var client = await ConnectAsync(factory);

        var envelope = await CallAsync(client, "m365_user_profile");

        Assert.Equal("req-prov-2", envelope.Meta.ProviderRequestId);
        var audit = await AuditMetadataAsync(factory, envelope.Meta.RequestId);
        Assert.Equal("req-prov-2", audit["providerRequestId"]);
        Assert.Equal("client-prov-2", audit["providerClientRequestId"]);
        Assert.Equal("3", audit["providerAttempts"]);
    }

    private static TestGatewayFactory CreateFactory(bool fail, ProviderCallTrace trace) =>
        new(configureServices: services =>
        {
            services.RemoveAll<IMicrosoft365Provider>();
            services.AddSingleton<IMicrosoft365Provider>(sp => new StampingProvider(
                sp.GetRequiredService<MockMicrosoft365Provider>(), fail, trace));
        });

    private static async Task<Dictionary<string, string>> AuditMetadataAsync(TestGatewayFactory factory, string requestId)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var entity = await db.AuditEvents.AsNoTracking()
            .SingleAsync(e => e.RequestId == requestId && e.EventType == "tool.invocation");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(entity.MetadataJson, JsonOptions)
               ?? throw new InvalidOperationException("Audit metadata did not deserialize.");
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

    private sealed class StampingProvider(IMicrosoft365Provider inner, bool fail, ProviderCallTrace trace) : IMicrosoft365Provider
    {
        public string ProviderId => inner.ProviderId;
        public string DataSource => inner.DataSource;
        public bool IsSynthetic => inner.IsSynthetic;

        public async Task<ProviderResult> ExecuteAsync(IdentityContext identity, JsonElement arguments, DownstreamCredential? credential, CancellationToken cancellationToken)
        {
            if (fail)
            {
                throw new ProviderException("throttled", "Microsoft Graph throttled the request.", transient: true)
                {
                    RetryAfterSeconds = 7,
                    CallTrace = trace,
                };
            }
            var result = await inner.ExecuteAsync(identity, arguments, credential, cancellationToken);
            return result with { CallTrace = trace };
        }

        public Task<ProviderHealth> CheckHealthAsync(string tenantId, CancellationToken cancellationToken) =>
            inner.CheckHealthAsync(tenantId, cancellationToken);
    }
}
