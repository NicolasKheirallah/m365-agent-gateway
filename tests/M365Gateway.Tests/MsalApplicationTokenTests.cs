using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Identity.Client;
using M365Gateway.Core.Auth;
using M365Gateway.Infrastructure;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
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

    [Fact]
    public void On_behalf_of_applications_are_partitioned_per_user_assertion_and_reused_for_the_same_assertion()
    {
        var factory = FactoryWith(new GatewaySettings(), "conn_obo_partition");
        var connection = OnBehalfOfConnection("conn_obo_partition");

        var first = factory.GetOrCreateForOnBehalfOf(connection, "fixture-assertion-one");
        Assert.Same(first, factory.GetOrCreateForOnBehalfOf(connection, "fixture-assertion-one"));

        var second = factory.GetOrCreateForOnBehalfOf(connection, "fixture-assertion-two");
        Assert.NotSame(first, second);
        Assert.NotSame(factory.GetOrCreate(connection), first);
        Assert.Equal(2, factory.OnBehalfOfPartitionCount);
    }

    [Fact]
    public void On_behalf_of_partitions_are_bounded_and_evict_the_least_recently_used()
    {
        var settings = new GatewaySettings();
        settings.Entra.OboMaxPartitions = 2;
        var factory = FactoryWith(settings, "conn_obo_bound");
        var connection = OnBehalfOfConnection("conn_obo_bound");

        var a = factory.GetOrCreateForOnBehalfOf(connection, "fixture-assertion-a");
        var b = factory.GetOrCreateForOnBehalfOf(connection, "fixture-assertion-b");
        Assert.Same(a, factory.GetOrCreateForOnBehalfOf(connection, "fixture-assertion-a"));

        // Partition a was used most recently, so adding c evicts b.
        factory.GetOrCreateForOnBehalfOf(connection, "fixture-assertion-c");
        Assert.Equal(2, factory.OnBehalfOfPartitionCount);
        Assert.Same(a, factory.GetOrCreateForOnBehalfOf(connection, "fixture-assertion-a"));
        Assert.NotSame(b, factory.GetOrCreateForOnBehalfOf(connection, "fixture-assertion-b"));
        Assert.Equal(2, factory.OnBehalfOfPartitionCount);
    }

    [Fact]
    public void On_behalf_of_partition_count_never_exceeds_the_configured_bound()
    {
        var settings = new GatewaySettings();
        settings.Entra.OboMaxPartitions = 3;
        var factory = FactoryWith(settings, "conn_obo_many");
        var connection = OnBehalfOfConnection("conn_obo_many");

        for (var i = 0; i < 50; i++)
        {
            factory.GetOrCreateForOnBehalfOf(connection, "fixture-assertion-" + i);
            Assert.True(factory.OnBehalfOfPartitionCount <= 3);
        }
        Assert.Equal(3, factory.OnBehalfOfPartitionCount);
    }

    [Fact]
    public void Failed_on_behalf_of_partition_is_not_kept_in_the_bounded_cache()
    {
        var factory = new MsalClientApplicationFactory(new ConfigurationBuilder().Build(), Options.Create(new GatewaySettings()));

        Assert.Throws<MsalClientException>(() => factory.GetOrCreateForOnBehalfOf(OnBehalfOfConnection("conn_obo_unconfigured"), "fixture-assertion"));
        Assert.Equal(0, factory.OnBehalfOfPartitionCount);
    }

    [Fact]
    public void Rotated_client_secret_is_used_on_the_next_token_request_without_a_restart()
    {
        var values = new Dictionary<string, string?>
        {
            ["Gateway:ConnectionCredentials:conn_rotate_secret:Kind"] = "ClientSecret",
            ["Gateway:ConnectionCredentials:conn_rotate_secret:ClientSecret"] = "fixture-only-not-a-real-secret-one",
        };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var factory = new MsalClientApplicationFactory(configuration, Options.Create(new GatewaySettings()));
        var connection = OnBehalfOfConnection("conn_rotate_secret");
        var before = factory.GetOrCreate(connection);
        Assert.Same(before, factory.GetOrCreate(connection));
        var onBehalfOf = factory.GetOrCreateForOnBehalfOf(connection, "fixture-assertion");

        configuration["Gateway:ConnectionCredentials:conn_rotate_secret:ClientSecret"] = "fixture-only-not-a-real-secret-two";

        var after = factory.GetOrCreate(connection);
        Assert.NotSame(before, after);
        Assert.Same(after, factory.GetOrCreate(connection));
        Assert.NotSame(onBehalfOf, factory.GetOrCreateForOnBehalfOf(connection, "fixture-assertion"));
    }

    [Fact]
    public void Rotated_certificate_file_is_loaded_on_the_next_token_request_without_a_restart()
    {
        var directory = Path.Combine(Path.GetTempPath(), "m365-cert-rotation-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "client.pfx");
            const string password = "fixture-certificate-password";
            WriteSelfSignedPfx(path, password, "CN=M365GatewayRotationOne");
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Gateway:ConnectionCredentials:conn_rotate_cert:Kind"] = "ClientCertificate",
                ["Gateway:ConnectionCredentials:conn_rotate_cert:CertificatePath"] = path,
                ["Gateway:ConnectionCredentials:conn_rotate_cert:CertificatePassword"] = password,
            }).Build();
            var factory = new MsalClientApplicationFactory(configuration, Options.Create(new GatewaySettings()));
            var connection = OnBehalfOfConnection("conn_rotate_cert");
            var before = factory.GetOrCreate(connection);
            Assert.Same(before, factory.GetOrCreate(connection));

            WriteSelfSignedPfx(path, password, "CN=M365GatewayRotationTwo");

            var after = factory.GetOrCreate(connection);
            Assert.NotSame(before, after);
            Assert.Same(after, factory.GetOrCreate(connection));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Rotated_secret_reference_that_cannot_be_read_fails_closed_instead_of_reusing_the_old_application()
    {
        var present = "M365GW_TEST_ROTATE_" + Guid.NewGuid().ToString("N");
        var missing = "M365GW_TEST_ROTATE_MISSING_" + Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable(present, "fixture-rotate-secret");
        try
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Gateway:ConnectionCredentials:conn_rotate_bad:Kind"] = "ClientSecret",
                ["Gateway:ConnectionCredentials:conn_rotate_bad:ClientSecretReference"] = "env:" + present,
            }).Build();
            var factory = new MsalClientApplicationFactory(configuration, Options.Create(new GatewaySettings()));
            var connection = OnBehalfOfConnection("conn_rotate_bad");
            var before = factory.GetOrCreate(connection);

            configuration["Gateway:ConnectionCredentials:conn_rotate_bad:ClientSecretReference"] = "env:" + missing;
            var error = Assert.Throws<MsalClientException>(() => factory.GetOrCreate(connection));
            Assert.Equal("secret_reference_unavailable", error.ErrorCode);

            configuration["Gateway:ConnectionCredentials:conn_rotate_bad:ClientSecretReference"] = "env:" + present;
            Assert.Same(before, factory.GetOrCreate(connection));
        }
        finally
        {
            Environment.SetEnvironmentVariable(present, null);
        }
    }

    private static void WriteSelfSignedPfx(string path, string password, string subject)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(2));
        File.WriteAllBytes(path, certificate.Export(X509ContentType.Pfx, password));
    }

    private static MsalClientApplicationFactory FactoryWith(GatewaySettings settings, params string[] connectionIds)
    {
        var values = new Dictionary<string, string?>();
        foreach (var id in connectionIds)
        {
            values[$"Gateway:ConnectionCredentials:{id}:Kind"] = "ClientSecret";
            values[$"Gateway:ConnectionCredentials:{id}:ClientSecret"] = "fixture-only-not-a-real-secret";
        }
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        return new MsalClientApplicationFactory(configuration, Options.Create(settings));
    }

    private static ConnectionEntity OnBehalfOfConnection(string id) => new()
    {
        Id = id,
        Name = "Partition fixture",
        Provider = "graph",
        TenantId = "11111111-1111-4111-8111-111111111111",
        ClientId = "22222222-2222-4222-8222-222222222222",
        AuthenticationMode = AuthenticationMode.OnBehalfOf,
    };
}
