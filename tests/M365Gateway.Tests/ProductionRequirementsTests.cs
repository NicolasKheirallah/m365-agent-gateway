using System.Net;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>Production refuses to start without a pinned admin tenant, an encrypted key ring and agent key expiry.</summary>
[Trait("Category", "Security")]
public sealed class ProductionRequirementsTests
{
    private const string Tenant = "Gateway:Entra:AdminTenantIds:0";
    private const string KeyAge = "Gateway:AgentKeys:MaxAgeDays";
    private const string Certificate = "Gateway:DataProtection:CertificatePath";

    private static TestGatewayFactory Create(string environment, params (string Key, string? Value)[] overrides) =>
        new(extraConfig: overrides.ToDictionary(o => o.Key, o => o.Value), environmentName: environment);

    [Theory]
    [InlineData(Tenant, "", "Gateway__Entra__AdminTenantIds__0")]
    [InlineData(Tenant, " ", "Gateway__Entra__AdminTenantIds__0")]
    [InlineData(Tenant, "contoso.onmicrosoft.com", "Gateway__Entra__AdminTenantIds__0")]
    [InlineData(Tenant, "00000000-0000-0000-0000-000000000000", "Gateway__Entra__AdminTenantIds__0")]
    [InlineData(KeyAge, "0", "Gateway__AgentKeys__MaxAgeDays")]
    [InlineData(Certificate, "", "Gateway__DataProtection__CertificatePath")]
    public async Task Production_refuses_to_start_when_one_protection_is_missing(string key, string value, string expectedSetting)
    {
        await using var factory = Create("Production", (key, value));
        var error = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
        Assert.Contains(expectedSetting, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Production_reports_every_missing_protection_at_once()
    {
        await using var factory = Create("Production", (Tenant, ""), (KeyAge, "0"), (Certificate, ""));
        var error = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
        Assert.Contains("AdminTenantIds", error.Message, StringComparison.Ordinal);
        Assert.Contains("MaxAgeDays", error.Message, StringComparison.Ordinal);
        Assert.Contains("CertificatePath", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Production_refuses_a_valid_tenant_list_that_also_contains_an_invalid_entry()
    {
        await using var factory = Create("Production", ("Gateway:Entra:AdminTenantIds:1", "not-a-guid"));
        var error = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
        Assert.Contains("AdminTenantIds", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Production_starts_when_all_three_are_configured()
    {
        await using var factory = Create("Production");
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);
    }

    [Fact]
    public async Task Development_still_starts_without_them()
    {
        await using var factory = Create("Development");
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health/live")).StatusCode);
    }
}
