using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

public sealed class AuditChainValidationTests
{
    private const string PublicHost = "gateway.example.test";

    private static GatewaySettings Baseline() => new()
    {
        DeploymentMode = "SingleNode",
        PublicBaseUrl = $"https://{PublicHost}",
        Admin = new AdminSettings { AllowBootstrapKey = false, AdministratorRole = "Gateway.Administrator" },
        AgentKeys = new AgentKeyPolicySettings { MaxAgeDays = 90 },
        DataProtection = new DataProtectionSettings { CertificatePath = "/run/keyring/keyring.pfx" },
        Entra = new EntraSettings { AdminTenantIds = ["00000000-0000-4000-8000-000000000001"], GatewayAudience = "api://m365-gateway" },
    };

    private static IReadOnlyList<string> Validate(Action<GatewaySettings> change)
    {
        var settings = Baseline();
        change(settings);
        return GatewayConfigurationValidator.Validate(settings, new TestHostEnvironment("Development"), PublicHost);
    }

    [Fact]
    public void Default_audit_settings_are_valid()
    {
        Assert.Empty(Validate(_ => { }));
    }

    [Fact]
    public void Retention_enabled_without_an_archive_directory_is_refused()
    {
        var errors = Validate(s => s.Audit.Retention.Enabled = true);

        Assert.Contains(errors, e => e.Contains("Gateway:Audit:Retention:ArchiveDirectory", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3651)]
    public void Retain_days_outside_the_range_is_refused(int days)
    {
        var errors = Validate(s => s.Audit.Retention.RetainDays = days);

        Assert.Contains(errors, e => e.Contains("Gateway:Audit:Retention:RetainDays", StringComparison.Ordinal));
    }

    [Fact]
    public void Checkpoint_interval_below_the_minimum_is_refused()
    {
        var errors = Validate(s => s.Audit.Checkpoints.EveryEvents = 5);

        Assert.Contains(errors, e => e.Contains("Gateway:Audit:Checkpoints:EveryEvents", StringComparison.Ordinal));
    }

    [Fact]
    public void Signing_key_id_with_unsafe_characters_is_refused()
    {
        var errors = Validate(s => s.Audit.Checkpoints.SigningKeyId = "bad key/id");

        Assert.Contains(errors, e => e.Contains("Gateway:Audit:Checkpoints:SigningKeyId", StringComparison.Ordinal));
    }
}
