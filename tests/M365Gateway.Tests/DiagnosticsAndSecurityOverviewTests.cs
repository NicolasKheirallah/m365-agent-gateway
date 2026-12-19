using System.Net;
using System.Text.Json;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

[Trait("Category", "Security")]
public sealed class DiagnosticsAndSecurityOverviewTests
{
    [Fact]
    public async Task Diagnostics_reports_reference_validation_not_this_deployments_live_validation()
    {
        using var factory = new TestGatewayFactory();
        using var admin = factory.CreateAdminClient();
        using var response = await admin.GetAsync("/api/admin/diagnostics");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;
        var authentication = root.GetProperty("authentication");
        foreach (var section in new[] { "entraTokenValidation", "delegatedInteractiveSessions" })
        {
            var value = authentication.GetProperty(section);
            Assert.False(value.GetProperty("liveValidationPerformed").GetBoolean());
            Assert.True(value.GetProperty("referenceLiveValidationRecorded").GetBoolean());
        }
        var statuses = root.GetProperty("validationMatrix").EnumerateArray()
            .Select(row => row.GetProperty("status").GetString() ?? string.Empty).ToArray();
        Assert.Contains("reference-live-validated", statuses);
        Assert.Contains("reference-partially-live-validated", statuses);
        Assert.DoesNotContain("live-verified", statuses);
        Assert.DoesNotContain("partially-live-verified", statuses);
    }

    [Fact]
    public async Task Production_security_overview_flags_enabled_bootstrap_administrator_as_high()
    {
        using var factory = new TestGatewayFactory(
            extraConfig: new Dictionary<string, string?>
            {
                ["Gateway:Admin:AllowBootstrapKey"] = "true",
            },
            environmentName: "Production");
        using var admin = factory.CreateAdminClient();
        using var response = await admin.GetAsync("/api/admin/security");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var finding = document.RootElement.GetProperty("findings").EnumerateArray()
            .SingleOrDefault(item => item.GetProperty("code").GetString() == "bootstrap_admin_production");
        Assert.Equal(JsonValueKind.Object, finding.ValueKind);
        Assert.Equal("high", finding.GetProperty("severity").GetString());
        Assert.Contains("Production", finding.GetProperty("title").GetString());
    }
}
