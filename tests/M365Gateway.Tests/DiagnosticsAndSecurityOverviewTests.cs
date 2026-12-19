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

    [Fact]
    public async Task Audit_export_is_an_attachment_with_bounded_metadata_and_filters()
    {
        using var factory = new TestGatewayFactory();
        using (var anonymous = factory.CreateClient())
        using (var anonymousResponse = await anonymous.GetAsync("/api/admin/audit/export"))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, anonymousResponse.StatusCode);
        }
        using (var agent = factory.CreateAgentClient())
        using (var agentResponse = await agent.GetAsync("/api/admin/audit/export"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, agentResponse.StatusCode);
        }
        using var admin = factory.CreateAdminClient();
        using var response = await admin.GetAsync("/api/admin/audit/export");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition?.DispositionType);
        Assert.Contains("m365-audit-export-", response.Content.Headers.ContentDisposition?.FileName);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = document.RootElement;
        Assert.Equal(1, root.GetProperty("formatVersion").GetInt32());
        Assert.Equal(5000, root.GetProperty("maxRows").GetInt32());
        Assert.False(root.GetProperty("truncated").GetBoolean());
        var total = root.GetProperty("totalMatching").GetInt32();
        var exported = root.GetProperty("exported").GetInt32();
        Assert.True(total >= 1);
        Assert.Equal(total, exported);
        Assert.Equal(exported, root.GetProperty("items").GetArrayLength());
        Assert.Contains(root.GetProperty("items").EnumerateArray(), item => item.GetProperty("eventType").GetString() == "system.demo_seeded");

        using var filtered = await admin.GetAsync("/api/admin/audit/export?tool=m365_get_site&outcome=not-a-real-outcome");
        Assert.Equal(HttpStatusCode.OK, filtered.StatusCode);
        using var filteredDocument = JsonDocument.Parse(await filtered.Content.ReadAsStringAsync());
        Assert.Equal(0, filteredDocument.RootElement.GetProperty("totalMatching").GetInt32());
        Assert.Equal(0, filteredDocument.RootElement.GetProperty("exported").GetInt32());
        Assert.Empty(filteredDocument.RootElement.GetProperty("items").EnumerateArray());
    }
}
