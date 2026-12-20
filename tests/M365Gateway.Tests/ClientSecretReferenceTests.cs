using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Microsoft.Identity.Client;
using M365Gateway.Core.Auth;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Security;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// Client secret references (AGW-AUTH-010). A connection's secret can name an environment variable or an absolute
/// file instead of carrying the value in configuration. Other secret stores are refused, because they would need a
/// cloud SDK this build does not reference. Every failure is closed and reports a fixed code.
/// </summary>
[Trait("Category", "Security")]
public sealed class ClientSecretReferenceTests
{
    [Fact]
    public void Environment_reference_resolves_to_the_variable_value()
    {
        var name = "M365GW_TEST_SECRET_" + Guid.NewGuid().ToString("N");
        using var variable = new EnvironmentVariable(name, "fixture-env-secret");

        var secret = ClientSecretReferences.Resolve(null, "env:" + name);

        Assert.Equal("fixture-env-secret", secret);
    }

    [Fact]
    public void File_reference_resolves_and_the_trailing_newline_is_dropped()
    {
        using var file = new TemporaryFile("fixture-file-secret\n");

        var secret = ClientSecretReferences.Resolve(null, "file:" + file.Path);

        Assert.Equal("fixture-file-secret", secret);
    }

    [Fact]
    public void Relative_file_reference_is_refused_as_invalid()
    {
        var error = Assert.Throws<ClientSecretReferenceException>(() => ClientSecretReferences.Resolve(null, "file:secrets/client-secret.txt"));

        Assert.Equal("secret_reference_invalid", error.Code);
    }

    [Fact]
    public void Missing_environment_variable_fails_closed_with_its_own_code()
    {
        var name = "M365GW_TEST_UNSET_" + Guid.NewGuid().ToString("N");

        var error = Assert.Throws<ClientSecretReferenceException>(() => ClientSecretReferences.Resolve(null, "env:" + name));

        Assert.Equal("secret_reference_unavailable", error.Code);
    }

    [Fact]
    public void Missing_file_fails_closed_with_the_unavailable_code()
    {
        var path = Path.Combine(Path.GetTempPath(), "m365-missing-" + Guid.NewGuid().ToString("N") + ".txt");

        var error = Assert.Throws<ClientSecretReferenceException>(() => ClientSecretReferences.Resolve(null, "file:" + path));

        Assert.Equal("secret_reference_unavailable", error.Code);
    }

    [Theory]
    [InlineData("keyvault:https://vault.example.invalid/secrets/client")]
    [InlineData("aws-sm:prod/client")]
    [InlineData("no-scheme-here")]
    public void Other_secret_stores_are_refused_because_no_cloud_sdk_is_referenced(string reference)
    {
        var error = Assert.Throws<ClientSecretReferenceException>(() => ClientSecretReferences.Resolve(null, reference));

        Assert.Equal("secret_store_not_supported", error.Code);
    }

    [Fact]
    public void A_literal_secret_and_a_reference_together_are_refused_as_ambiguous()
    {
        var error = Assert.Throws<ClientSecretReferenceException>(() =>
            ClientSecretReferences.Resolve("fixture-literal", "env:M365GW_TEST_ANY"));

        Assert.Equal("secret_source_ambiguous", error.Code);
    }

    [Fact]
    public void Literal_secret_still_resolves_unchanged()
    {
        Assert.Equal("fixture-literal", ClientSecretReferences.Resolve("fixture-literal", null));
    }

    [Fact]
    public void Oversized_secret_file_is_refused()
    {
        using var file = new TemporaryFile(new string('a', ClientSecretReferences.MaxFileBytes + 1));

        var error = Assert.Throws<ClientSecretReferenceException>(() => ClientSecretReferences.Resolve(null, "file:" + file.Path));

        Assert.Equal("secret_reference_invalid", error.Code);
    }

    [Fact]
    public void A_reference_counts_as_a_configured_client_secret()
    {
        var reference = new ConnectionCredentialSettings
        {
            Kind = ConnectionCredentialKind.ClientSecret,
            ClientSecretReference = "env:M365GW_TEST_ANY",
        };
        var blank = new ConnectionCredentialSettings
        {
            Kind = ConnectionCredentialKind.ClientSecret,
            ClientSecretReference = "   ",
        };

        Assert.True(reference.IsConfigured());
        Assert.False(blank.IsConfigured());
    }

    [Fact]
    public void Msal_factory_builds_from_an_environment_reference_and_reports_a_missing_variable_as_a_configuration_error()
    {
        var present = "M365GW_TEST_MSAL_" + Guid.NewGuid().ToString("N");
        var missing = "M365GW_TEST_MSAL_MISSING_" + Guid.NewGuid().ToString("N");
        using var variable = new EnvironmentVariable(present, "fixture-msal-secret");
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Gateway:ConnectionCredentials:conn_ref_ok:ClientSecretReference"] = "env:" + present,
            ["Gateway:ConnectionCredentials:conn_ref_missing:ClientSecretReference"] = "env:" + missing,
        }).Build();
        var factory = new MsalClientApplicationFactory(configuration, Options.Create(new GatewaySettings()));

        Assert.NotNull(factory.GetOrCreate(Connection("conn_ref_ok")));

        var error = Assert.Throws<MsalClientException>(() => factory.GetOrCreate(Connection("conn_ref_missing")));
        Assert.Equal("secret_reference_unavailable", error.ErrorCode);
    }

    [Fact]
    public void Credential_health_reports_an_unusable_reference_without_returning_a_value()
    {
        var missing = new ConnectionCredentialSettings
        {
            Kind = ConnectionCredentialKind.ClientSecret,
            ClientSecretReference = "env:M365GW_TEST_HEALTH_" + Guid.NewGuid().ToString("N"),
        };
        var name = "M365GW_TEST_HEALTH_PRESENT_" + Guid.NewGuid().ToString("N");
        using var variable = new EnvironmentVariable(name, "fixture-health-secret");
        var present = new ConnectionCredentialSettings
        {
            Kind = ConnectionCredentialKind.ClientSecret,
            ClientSecretReference = "env:" + name,
        };

        var finding = M365Gateway.Server.Endpoints.AdminEndpoints.BuildCredentialFileFinding("Health fixture", missing, DateTimeOffset.UtcNow);
        Assert.NotNull(finding);
        Assert.Equal("secret_reference_unavailable", finding!.Code);
        Assert.Equal("high", finding.Severity);
        Assert.DoesNotContain("fixture-health-secret", finding.Description + finding.Title + finding.Remediation);

        Assert.Null(M365Gateway.Server.Endpoints.AdminEndpoints.BuildCredentialFileFinding("Health fixture", present, DateTimeOffset.UtcNow));
    }

    private static ConnectionEntity Connection(string id) => new()
    {
        Id = id,
        Name = "Secret reference fixture",
        Provider = "graph",
        TenantId = "11111111-1111-1111-1111-111111111111",
        ClientId = "22222222-2222-2222-2222-222222222222",
        AuthenticationMode = AuthenticationMode.Application,
    };

    private sealed class EnvironmentVariable : IDisposable
    {
        private readonly string _name;

        public EnvironmentVariable(string name, string value)
        {
            _name = name;
            Environment.SetEnvironmentVariable(name, value);
        }

        public void Dispose() => Environment.SetEnvironmentVariable(_name, null);
    }

    private sealed class TemporaryFile : IDisposable
    {
        public TemporaryFile(string contents)
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "m365-secret-" + Guid.NewGuid().ToString("N") + ".txt");
            File.WriteAllText(Path, contents);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (File.Exists(Path)) File.Delete(Path);
        }
    }
}
