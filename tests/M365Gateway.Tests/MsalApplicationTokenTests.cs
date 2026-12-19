using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Identity.Client;
using M365Gateway.Core.Auth;
using M365Gateway.Infrastructure;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Security;
using System.Text;
using Xunit;

namespace M365Gateway.Tests;

[Trait("Category", "Security")]
public sealed class MsalApplicationTokenTests
{
    [Fact]
    public void Application_token_scope_uses_graph_default_not_an_individual_permission()
    {
        Assert.Equal(["https://graph.microsoft.com/.default"], MsalConnectionTokenService.ApplicationTokenScopes);
        Assert.DoesNotContain("Sites.Read.All", MsalConnectionTokenService.ApplicationTokenScopes);
        Assert.DoesNotContain("Files.Read.All", MsalConnectionTokenService.ApplicationTokenScopes);
    }

    [Fact]
    public void Msal_application_factory_is_singleton_and_reuses_one_client_app_per_connection()
    {
        var directory = Path.Combine(Path.GetTempPath(), "m365-msal-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var settings = new Dictionary<string, string?>
            {
                ["Gateway:DataDirectory"] = directory,
                ["Gateway:ConnectionCredentials:conn_reuse_test:Kind"] = "ClientSecret",
                ["Gateway:ConnectionCredentials:conn_reuse_test:ClientSecret"] = "fixture-only-not-a-real-secret",
            };
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
            var services = new ServiceCollection();
            services.AddGatewayInfrastructure(configuration, directory);
            Assert.Equal(ServiceLifetime.Singleton,
                services.Single(d => d.ServiceType == typeof(MsalClientApplicationFactory)).Lifetime);
            Assert.Equal(ServiceLifetime.Scoped,
                services.Single(d => d.ServiceType == typeof(MsalConnectionTokenService)).Lifetime);

            var factory = new MsalClientApplicationFactory(configuration, Options.Create(new GatewaySettings()));
            var connection = new ConnectionEntity
            {
                Id = "conn_reuse_test",
                Name = "Reuse fixture",
                Provider = "graph",
                TenantId = Guid.NewGuid().ToString(),
                ClientId = Guid.NewGuid().ToString(),
                AuthenticationMode = AuthenticationMode.OnBehalfOf,
            };
            var first = factory.GetOrCreate(connection);
            var second = factory.GetOrCreate(connection);
            Assert.Same(first, second);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Managed_identity_token_must_match_connection_tenant_and_client()
    {
        var tenant = "11111111-1111-1111-1111-111111111111";
        var client = "22222222-2222-2222-2222-222222222222";
        var other = "33333333-3333-4333-8333-333333333333";
        static string Segment(object value) => Convert.ToBase64String(Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(value)))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        static string Jwt(object claims) => $"{Segment(new { alg = "RS256", typ = "JWT" })}.{Segment(claims)}.fixture-signature";

        var matching = Jwt(new { tid = tenant.ToUpperInvariant(), appid = client });
        Assert.True(MsalConnectionTokenService.ManagedIdentityTokenMatchesConnection(matching, tenant, client));
        Assert.False(MsalConnectionTokenService.ManagedIdentityTokenMatchesConnection(Jwt(new { tid = other, appid = client }), tenant, client));
        Assert.False(MsalConnectionTokenService.ManagedIdentityTokenMatchesConnection(Jwt(new { tid = tenant, appid = other }), tenant, client));
        Assert.False(MsalConnectionTokenService.ManagedIdentityTokenMatchesConnection(Jwt(new { tid = tenant, roles = new[] { "Sites.Read.All" } }), tenant, client));
        Assert.False(MsalConnectionTokenService.ManagedIdentityTokenMatchesConnection("not-a-jwt", tenant, client));
        Assert.False(MsalConnectionTokenService.ManagedIdentityTokenMatchesConnection(null, tenant, client));
        Assert.False(MsalConnectionTokenService.ManagedIdentityTokenMatchesConnection(matching, "not-a-guid", client));
        Assert.True(MsalConnectionTokenService.ManagedIdentityTokenMatchesConnection(Jwt(new { tid = tenant, azp = client }), tenant, client));
    }

    [Fact]
    public void Msal_application_factory_does_not_cache_a_failed_configuration_build()
    {
        var settings = new Dictionary<string, string?>
        {
            ["Gateway:ConnectionCredentials:conn_retry_test:Kind"] = "ClientSecret",
        };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var factory = new MsalClientApplicationFactory(configuration, Options.Create(new GatewaySettings()));
        var connection = new ConnectionEntity
        {
            Id = "conn_retry_test",
            Name = "Retry fixture",
            Provider = "graph",
            TenantId = Guid.NewGuid().ToString(),
            ClientId = Guid.NewGuid().ToString(),
            AuthenticationMode = AuthenticationMode.OnBehalfOf,
        };

        Assert.Throws<MsalClientException>(() => factory.GetOrCreate(connection));
        configuration["Gateway:ConnectionCredentials:conn_retry_test:ClientSecret"] = "fixture-only-not-a-real-secret";
        var recovered = factory.GetOrCreate(connection);
        Assert.Same(recovered, factory.GetOrCreate(connection));
    }
}
