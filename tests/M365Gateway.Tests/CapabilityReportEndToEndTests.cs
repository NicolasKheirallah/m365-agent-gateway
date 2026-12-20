using System.Net;
using System.Text.Json;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// AGW-INNO-004 through the admin API. <c>GET /api/admin/capability-report</c> needs an administrator credential:
/// anonymous callers get 401 and agent keys get 403. The report shows each feature gate, whether its tool is available,
/// and the list of things the gateway does not check.
/// </summary>
[Trait("Category", "Security")]
public sealed class CapabilityReportEndToEndTests
{
    private const string ReportPath = "/api/admin/capability-report";

    [Fact]
    public async Task Anonymous_and_agent_callers_are_refused()
    {
        using var factory = new TestGatewayFactory();

        using (var anonymous = factory.CreateClient())
        using (var response = await anonymous.GetAsync(ReportPath))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
        using (var agent = factory.CreateAgentClient())
        using (var response = await agent.GetAsync(ReportPath))
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }
    }

    [Fact]
    public async Task On_a_default_gateway_every_gate_is_closed_and_its_tool_is_unavailable()
    {
        using var factory = new TestGatewayFactory();
        using var admin = factory.CreateAdminClient();

        var root = await ReadReportAsync(admin);

        Assert.All(root.GetProperty("gates").EnumerateArray(), gate => Assert.False(gate.GetProperty("enabled").GetBoolean()));
        var upload = ToolEntry(root, "m365_upload_text_file");
        Assert.False(upload.GetProperty("available").GetBoolean());
        Assert.Equal("Gateway:FileWrite:Enabled", upload.GetProperty("gateSetting").GetString());
        Assert.Equal(5, root.GetProperty("notChecked").GetArrayLength());
    }

    [Fact]
    public async Task With_the_upload_gate_enabled_the_report_shows_that_one_tool_available()
    {
        using var factory = new TestGatewayFactory(extraConfig: new Dictionary<string, string?> { ["Gateway:FileWrite:Enabled"] = "true" });
        using var admin = factory.CreateAdminClient();

        var root = await ReadReportAsync(admin);

        Assert.True(ToolEntry(root, "m365_upload_text_file").GetProperty("available").GetBoolean());
        Assert.False(ToolEntry(root, "m365_read_mail_body").GetProperty("available").GetBoolean());
    }

    private static async Task<JsonElement> ReadReportAsync(HttpClient admin)
    {
        using var response = await admin.GetAsync(ReportPath);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, text);
        using var document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    private static JsonElement ToolEntry(JsonElement root, string name) =>
        root.GetProperty("tools").EnumerateArray().Single(t => t.GetProperty("name").GetString() == name);
}
