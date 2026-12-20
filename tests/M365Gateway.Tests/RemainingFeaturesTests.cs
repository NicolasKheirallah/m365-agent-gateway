using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Identity;
using M365Gateway.Core.Providers;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Providers;
using M365Gateway.Infrastructure.Tools;
using M365Gateway.Tests.TestSupport;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace M365Gateway.Tests;

public sealed class RemainingFeaturesTests
{
    [Fact]
    public void ErrorCodeCatalog_contains_unique_stable_codes_with_remediation()
    {
        Assert.NotEmpty(ErrorCodeCatalog.All);
        Assert.Equal(ErrorCodeCatalog.All.Count, ErrorCodeCatalog.All.Select(c => c.Code).Distinct(StringComparer.Ordinal).Count());
        foreach (var entry in ErrorCodeCatalog.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(entry.Code));
            Assert.False(string.IsNullOrWhiteSpace(entry.Summary));
            Assert.False(string.IsNullOrWhiteSpace(entry.Remediation));
            Assert.True(ErrorCodeCatalog.TryGet(entry.Code, out var lookedUp));
            Assert.Equal(entry.Code, lookedUp.Code);
        }
    }

    [Fact]
    public void Every_catalog_tool_has_valid_semver_and_deterministic_fingerprint()
    {
        foreach (var tool in ToolCatalog.All)
        {
            Assert.True(ToolContractFingerprint.IsValidSemVer(tool.Version), $"Tool {tool.Name} has invalid SemVer '{tool.Version}'.");
            var first = ToolContractFingerprint.Compute(tool);
            var second = ToolContractFingerprint.Compute(tool);
            Assert.Equal(16, first.Length);
            Assert.Equal(first, second);
        }
    }

    [Theory]
    [InlineData("Authorization_RequestDenied", 403, "permission_denied")]
    [InlineData("ItemNotFound", 404, "not_found")]
    [InlineData("InvalidAuthenticationToken", 401, "downstream_authentication_failed")]
    [InlineData("ActivityLimitReached", 429, "throttled")]
    [InlineData("MailboxNotEnabledForRESTAPI", 404, "mailbox_not_enabled")]
    [InlineData("NameAlreadyExists", 409, "provider_conflict")]
    public void Graph_inner_error_codes_map_to_expected_safe_gateway_codes(string graphCode, int status, string expected)
    {
        var ex = GraphMicrosoft365Provider.MapGraphError(status, graphCode);
        Assert.Equal(expected, ex.Code);
    }

    [Fact]
    public async Task GraphBatchClient_executes_bounded_get_batch_and_rejects_traversal()
    {
        using var handler = new StubBatchHandler();
        using var invoker = new HttpMessageInvoker(handler);

        var responses = await GraphBatchClient.ExecuteGetBatchAsync(
            invoker,
            "https://graph.microsoft.com/v1.0",
            "fixture-token",
            [new GraphBatchSubRequest("1", "/me/drive/items/abc"), new GraphBatchSubRequest("2", "/sites/site1")],
            CancellationToken.None);

        Assert.Equal(2, responses.Count);
        Assert.Equal("1", responses[0].Id);
        Assert.Equal(200, responses[0].Status);

        await Assert.ThrowsAsync<ProviderException>(() => GraphBatchClient.ExecuteGetBatchAsync(
            invoker, "https://graph.microsoft.com/v1.0", "fixture-token",
            [new GraphBatchSubRequest("bad", "/sites/../me")], CancellationToken.None));
    }

    [Theory]
    [InlineData("403", "permission_denied", false)]
    [InlineData("404", "not_found", false)]
    [InlineData("429", "throttled", true)]
    [InlineData("timeout", "provider_timeout", true)]
    [InlineData("indeterminate", "provider_unavailable", true)]
    public async Task MockProvider_fault_injection_throws_configured_fault(string fault, string expectedCode, bool expectedTransient)
    {
        var settings = Options.Create(new GatewaySettings
        {
            MockFaults = new MockFaultSettings
            {
                Enabled = true,
                ToolFaults = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["m365_user_profile"] = fault,
                },
            },
        });
        var clock = new MutableTimeProvider(DateTimeOffset.UtcNow);
        var cursors = new PaginationCursorService(new PassThroughProtector(), clock);
        var provider = new MockMicrosoft365Provider(clock, cursors, settings);
        var tenantId = ToolCatalog.MockTenantId;
        var user = MockData.Build(tenantId, clock.GetUtcNow()).User;
        var identity = new IdentityContext
        {
            RequestId = "req-fault",
            AgentId = "agt-fault",
            ConnectionId = "conn-mock",
            TenantId = tenantId,
            UserObjectId = user.Id,
            ClientAppId = "client-1",
            AuthenticationMode = AuthenticationMode.MockDelegated,
            DownstreamResource = "Synthetic",
            GrantedPermissions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "User.Read" },
            Operation = "m365_user_profile",
        };
        var args = JsonSerializer.SerializeToElement(new { });

        var ex = await Assert.ThrowsAsync<ProviderException>(() => provider.ExecuteAsync(identity, args, null, CancellationToken.None));
        Assert.Equal(expectedCode, ex.Code);
        Assert.Equal(expectedTransient, ex.Transient);
    }

    [Fact]
    public async Task Mcp_resources_and_prompts_are_exposed_and_readable()
    {
        using var factory = new TestGatewayFactory();
        using var http = factory.CreateClient();
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri("http://localhost/mcp"),
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {factory.AgentKey}" },
        }, http);
        await using var client = await McpClient.CreateAsync(transport);

        var resources = await client.ListResourcesAsync();
        Assert.Contains(resources, r => r.Uri == "m365://gateway/error-codes");
        var readCodes = await client.ReadResourceAsync("m365://gateway/error-codes");
        var codesText = readCodes.Contents.OfType<TextResourceContents>().Single().Text;
        Assert.Contains("approval_required", codesText, StringComparison.Ordinal);

        var prompts = await client.ListPromptsAsync();
        Assert.Contains(prompts, p => p.Name == "summarize-unread-mail");
        var prompt = await client.GetPromptAsync("summarize-unread-mail", new Dictionary<string, object?> { ["top"] = "5" });
        Assert.Single(prompt.Messages);
    }

    private sealed class StubBatchHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.EndsWith("/$batch", request.RequestUri!.AbsolutePath, StringComparison.Ordinal);
            var json = """{"responses":[{"id":"1","status":200,"body":{"id":"abc"}},{"id":"2","status":200,"body":{"id":"site1"}}]}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            });
        }
    }

    private sealed class PassThroughProtector : M365Gateway.Infrastructure.Security.IPayloadProtector
    {
        public string Protect(string plaintext, string purpose) => plaintext;
        public string Unprotect(string protectedPayload, string purpose) => protectedPayload;
    }
}
