using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Identity;
using M365Gateway.Core.Providers;
using M365Gateway.Infrastructure.Providers;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

[Trait("Category", "Security")]
public sealed class GraphProviderHostTests
{
    private static IdentityContext Identity(string baseUrl) => new()
    {
        RequestId = "req-host-test",
        AgentId = "agent-host-test",
        ConnectionId = "conn-host-test",
        TenantId = "tenant-host-test",
        UserObjectId = "user-host-test",
        ClientAppId = "client-host-test",
        AuthenticationMode = AuthenticationMode.OnBehalfOf,
        DownstreamResource = "graph",
        DownstreamBaseUrl = baseUrl,
        GrantedPermissions = new HashSet<string> { "Sites.Read.All" },
        Operation = "read",
    };

    [Theory]
    [InlineData("https://graph.microsoft.us/v1.0")]
    [InlineData("https://dod-graph.microsoft.us/v1.0")]
    [InlineData("https://microsoftgraph.chinacloudapi.cn/v1.0")]
    [InlineData("https://graph.microsoft.com.evil.example/v1.0")]
    [InlineData("http://graph.microsoft.com/v1.0")]
    [InlineData("https://graph.microsoft.com/beta")]
    [InlineData("https://user@graph.microsoft.com/v1.0")]
    [InlineData("https://graph.microsoft.com/v1.0?x=1")]
    public async Task Non_global_malformed_or_unapproved_base_urls_are_refused_before_network(string baseUrl)
    {
        var provider = new GraphMicrosoft365Provider(TimeProvider.System, NullLogger<GraphMicrosoft365Provider>.Instance, TestPaginationCursors.Create(null));
        var credential = new DownstreamCredential
        {
            AccessToken = "not-a-real-token",
            ExpiresOn = DateTimeOffset.UtcNow.AddMinutes(5),
        };

        var error = await Assert.ThrowsAsync<ProviderException>(() =>
            provider.ExecuteAsync(Identity(baseUrl), JsonSerializer.SerializeToElement(new { }), credential, CancellationToken.None));

        Assert.Equal("provider_configuration_error", error.Code);
        Assert.Equal("The Microsoft Graph endpoint is not an approved HTTPS v1.0 endpoint.", error.SafeMessage);
    }
}
