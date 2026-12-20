using Microsoft.Extensions.Options;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.Security;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>The bootstrap administrator is off unless an operator enables it explicitly.</summary>
[Trait("Category", "Security")]
public sealed class BootstrapAdminDefaultsTests : IDisposable
{
    private const string SyntheticAdminKey = "m365adm_" + "0123456789abcdef0123456789abcdef";
    private readonly string _dataDirectory = Path.Combine(
        Path.GetTempPath(), "m365-gateway-tests", "bootstrap-defaults-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dataDirectory)) Directory.Delete(_dataDirectory, recursive: true);
    }

    private GatewaySettings Settings(bool allowBootstrapKey, string? key = null)
    {
        var settings = new GatewaySettings { DataDirectory = _dataDirectory };
        settings.Admin.AllowBootstrapKey = allowBootstrapKey;
        settings.Admin.BootstrapKey = key;
        return settings;
    }

    private string LocalKeyPath => Path.Combine(_dataDirectory, "dev-admin-key");

    [Fact]
    public void Bootstrap_admin_is_disabled_by_default_in_code()
    {
        Assert.False(new GatewaySettings().Admin.AllowBootstrapKey);
    }

    [Fact]
    public void Development_without_explicit_enable_creates_no_local_key()
    {
        var provider = new BootstrapAdminProvider();
        provider.Initialize(new TestHostEnvironment("Development"), Options.Create(Settings(allowBootstrapKey: false)));

        Assert.False(provider.Enabled);
        Assert.Equal("disabled", provider.Source);
        Assert.False(File.Exists(LocalKeyPath));
    }

    [Fact]
    public void Development_with_explicit_enable_generates_a_local_key()
    {
        var provider = new BootstrapAdminProvider();
        provider.Initialize(new TestHostEnvironment("Development"), Options.Create(Settings(allowBootstrapKey: true)));

        Assert.True(provider.Enabled);
        Assert.Equal("local-development-file-generated", provider.Source);
        Assert.True(File.Exists(LocalKeyPath));
    }

    [Fact]
    public void Production_without_explicit_enable_has_no_bootstrap_admin()
    {
        var provider = new BootstrapAdminProvider();
        provider.Initialize(new TestHostEnvironment("Production"), Options.Create(Settings(allowBootstrapKey: false)));

        Assert.False(provider.Enabled);
        Assert.False(File.Exists(LocalKeyPath));
    }

    [Fact]
    public void Configured_key_without_explicit_enable_is_refused_at_runtime()
    {
        var provider = new BootstrapAdminProvider();
        Assert.Throws<InvalidOperationException>(() =>
            provider.Initialize(new TestHostEnvironment("Development"), Options.Create(Settings(allowBootstrapKey: false, key: SyntheticAdminKey))));
    }

    [Fact]
    public void Explicitly_enabled_production_key_stays_enabled_and_is_not_written_to_disk()
    {
        var provider = new BootstrapAdminProvider();
        provider.Initialize(new TestHostEnvironment("Production"), Options.Create(Settings(allowBootstrapKey: true, key: SyntheticAdminKey)));

        Assert.True(provider.Enabled);
        Assert.Equal("configured-secret", provider.Source);
        Assert.False(File.Exists(LocalKeyPath));
    }
}
