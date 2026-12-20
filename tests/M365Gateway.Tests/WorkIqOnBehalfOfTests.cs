using System.Reflection;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Providers;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Security;
using M365Gateway.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// AGW-WIQ-001: the on-behalf-of exchange for the Work IQ scope, against the real token service and the real database.
/// Every case here is refused before MSAL is reached, so no network call is made. A graph connection never obtains a Work IQ
/// token, and a Work IQ connection never obtains a Graph token. The scope is fixed in code and is not a parameter.
/// </summary>
[Trait("Category", "Security")]
public sealed class WorkIqOnBehalfOfTests
{
    private const string TenantA = "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa";
    private const string WorkIqConnectionId = "conn_workiq_test";
    private const string GraphConnectionId = "conn_graph_test";
    private const string Assertion = "eyJhbGciOiJSUzI1NiJ9.user-assertion-marker.signature";

    [Fact]
    public void The_fixed_work_iq_scope_is_the_form_learn_gives()
    {
        Assert.Equal("api://workiq.svc.cloud.microsoft/WorkIQAgent.Ask", MsalConnectionTokenService.WorkIqScope);
    }

    [Fact]
    public void The_work_iq_exchange_takes_no_scope_parameter_so_a_caller_cannot_choose_the_resource()
    {
        var method = typeof(IWorkIqOnBehalfOfTokenProvider).GetMethod(nameof(IWorkIqOnBehalfOfTokenProvider.ExchangeAsync));
        Assert.NotNull(method);
        Assert.DoesNotContain(method!.GetParameters(), p => p.Name is not null && p.Name.Contains("scope", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task A_graph_connection_never_obtains_a_work_iq_token()
    {
        using var factory = new TestGatewayFactory();
        await SeedConnectionsAsync(factory);
        using var scope = factory.Services.CreateScope();
        var workIq = scope.ServiceProvider.GetRequiredService<IWorkIqOnBehalfOfTokenProvider>();

        var result = await workIq.ExchangeAsync(GraphConnectionId, Assertion, CancellationToken.None);

        AssertRefused(result, "connection_unavailable");
    }

    [Fact]
    public async Task A_work_iq_connection_never_obtains_a_graph_token()
    {
        using var factory = new TestGatewayFactory();
        await SeedConnectionsAsync(factory);
        using var scope = factory.Services.CreateScope();
        var graph = scope.ServiceProvider.GetRequiredService<IOnBehalfOfTokenProvider>();

        var result = await graph.ExchangeAsync(WorkIqConnectionId, Assertion, ["Mail.Read"], CancellationToken.None);

        AssertRefused(result, "connection_unavailable");
    }

    [Fact]
    public async Task A_work_iq_exchange_refuses_a_connection_configured_for_graph_on_behalf_of()
    {
        using var factory = new TestGatewayFactory();
        await SeedConnectionsAsync(factory);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var connection = await db.Connections.FindAsync(WorkIqConnectionId);
        connection!.AuthenticationMode = AuthenticationMode.OnBehalfOf;
        await db.SaveChangesAsync();
        var workIq = scope.ServiceProvider.GetRequiredService<IWorkIqOnBehalfOfTokenProvider>();

        var result = await workIq.ExchangeAsync(WorkIqConnectionId, Assertion, CancellationToken.None);

        AssertRefused(result, "auth_mode_mismatch");
    }

    [Fact]
    public async Task A_work_iq_exchange_refuses_a_missing_user_assertion_and_an_inactive_connection()
    {
        using var factory = new TestGatewayFactory();
        await SeedConnectionsAsync(factory);
        using var scope = factory.Services.CreateScope();
        var workIq = scope.ServiceProvider.GetRequiredService<IWorkIqOnBehalfOfTokenProvider>();

        AssertRefused(await workIq.ExchangeAsync(WorkIqConnectionId, "  ", CancellationToken.None), "missing_user_assertion");

        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        (await db.Connections.FindAsync(WorkIqConnectionId))!.Status = ConnectionStatus.Disabled;
        await db.SaveChangesAsync();
        AssertRefused(await workIq.ExchangeAsync(WorkIqConnectionId, Assertion, CancellationToken.None), "connection_unavailable");
    }

    [Fact]
    public async Task Refusals_never_echo_the_user_assertion()
    {
        using var factory = new TestGatewayFactory();
        await SeedConnectionsAsync(factory);
        using var scope = factory.Services.CreateScope();
        var workIq = scope.ServiceProvider.GetRequiredService<IWorkIqOnBehalfOfTokenProvider>();
        var graph = scope.ServiceProvider.GetRequiredService<IOnBehalfOfTokenProvider>();

        var results = new[]
        {
            await workIq.ExchangeAsync(GraphConnectionId, Assertion, CancellationToken.None),
            await graph.ExchangeAsync(WorkIqConnectionId, Assertion, ["Mail.Read"], CancellationToken.None),
        };

        foreach (var result in results)
        {
            Assert.DoesNotContain(Assertion, result.SafeMessage, StringComparison.Ordinal);
            Assert.DoesNotContain(Assertion, result.ErrorCode, StringComparison.Ordinal);
        }
    }

    private static void AssertRefused(TokenAcquisitionResult result, string code)
    {
        Assert.False(result.Success);
        Assert.Null(result.Credential);
        Assert.Equal(code, result.ErrorCode);
    }

    private static async Task SeedConnectionsAsync(TestGatewayFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var now = DateTimeOffset.UtcNow;
        db.Connections.Add(new ConnectionEntity
        {
            Id = WorkIqConnectionId,
            Name = "Work IQ fixture",
            Provider = "workiq",
            TenantId = TenantA,
            ClientId = TestGatewayFactory.TestClientId,
            AuthenticationMode = AuthenticationMode.WorkIqDelegated,
            CreatedAt = now,
            UpdatedAt = now,
        });
        db.Connections.Add(new ConnectionEntity
        {
            Id = GraphConnectionId,
            Name = "Graph OBO fixture",
            Provider = "graph",
            TenantId = TenantA,
            ClientId = TestGatewayFactory.TestClientId,
            AuthenticationMode = AuthenticationMode.OnBehalfOf,
            CreatedAt = now,
            UpdatedAt = now,
        });
        await db.SaveChangesAsync();
    }
}
