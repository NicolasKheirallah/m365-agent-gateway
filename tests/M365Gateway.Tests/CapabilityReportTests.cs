using System.Text.Json;
using M365Gateway.Infrastructure.Admin;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.Tools;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// AGW-INNO-004 at the builder. The tenant capability report is built only from what the gateway knows without a call
/// to Microsoft Graph: its feature gates, the catalog's declared permissions, and whether each gated tool is available
/// under the current configuration. Everything else is listed as not checked, with a reason.
/// </summary>
[Trait("Category", "Unit")]
public sealed class CapabilityReportTests
{
    private const string UploadGate = "Gateway:FileWrite:Enabled";
    private const string FileTextGate = "Gateway:FileText:Enabled";
    private const string MailBodyGate = "Gateway:MailBody:Enabled";
    private const string WorkIqGate = "Gateway:WorkIq:Enabled";
    private const string WorkIqRetrieveGate = "Gateway:WorkIqRetrieve:Enabled";

    [Fact]
    public void Every_catalog_tool_is_listed_once_with_its_declared_permissions()
    {
        var model = TenantCapabilityReport.Build(new GatewaySettings());

        var listed = model.Tools.Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Assert.Equal(ToolCatalog.All.Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray(), listed);
        foreach (var tool in ToolCatalog.All)
        {
            var entry = Assert.Single(model.Tools, t => t.Name == tool.Name);
            Assert.Equal(tool.RequiredDelegatedPermissions, entry.DelegatedPermissions);
            Assert.Equal(tool.RequiredApplicationPermissions, entry.ApplicationPermissions);
            Assert.Equal(tool.RequiresApproval, entry.RequiresApproval);
        }
    }

    [Fact]
    public void Feature_gates_are_closed_by_default_and_their_tools_are_unavailable()
    {
        var model = TenantCapabilityReport.Build(new GatewaySettings());

        Assert.All(model.Gates, gate => Assert.False(gate.Enabled, gate.Setting));
        foreach (var name in new[] { "m365_upload_text_file", "m365_read_file_text", "m365_read_mail_body" })
        {
            Assert.False(Assert.Single(model.Tools, t => t.Name == name).Available, name);
        }
        Assert.All(model.Tools.Where(t => t.GateSetting is null), t => Assert.True(t.Available, t.Name));
    }

    [Fact]
    public void Enabling_one_gate_opens_only_its_own_tool()
    {
        var settings = new GatewaySettings();
        settings.FileWrite.Enabled = true;

        var model = TenantCapabilityReport.Build(settings);

        Assert.True(Assert.Single(model.Tools, t => t.Name == "m365_upload_text_file").Available);
        Assert.False(Assert.Single(model.Tools, t => t.Name == "m365_read_file_text").Available);
        Assert.False(Assert.Single(model.Tools, t => t.Name == "m365_read_mail_body").Available);
        Assert.True(Assert.Single(model.Gates, g => g.Setting == UploadGate).Enabled);
    }

    [Fact]
    public void Each_gate_names_the_setting_that_controls_it_and_the_tools_behind_it()
    {
        var model = TenantCapabilityReport.Build(new GatewaySettings());

        Assert.Equal(
            new[] { FileTextGate, UploadGate, MailBodyGate, WorkIqGate, WorkIqRetrieveGate }.OrderBy(s => s, StringComparer.Ordinal).ToArray(),
            model.Gates.Select(g => g.Setting).OrderBy(s => s, StringComparer.Ordinal).ToArray());
        Assert.Equal(new[] { "m365_read_file_text" }, Assert.Single(model.Gates, g => g.Setting == FileTextGate).Tools);
        Assert.Equal(new[] { "m365_read_mail_body" }, Assert.Single(model.Gates, g => g.Setting == MailBodyGate).Tools);
        Assert.Equal(new[] { "m365_upload_text_file" }, Assert.Single(model.Gates, g => g.Setting == UploadGate).Tools);
        // AGW-WIQ-001: the parent Work IQ gate covers both tools, because retrieve also needs the parent flag. The retrieve gate covers retrieve only.
        Assert.Equal(new[] { "m365_workiq_ask", "m365_workiq_retrieve" }, Assert.Single(model.Gates, g => g.Setting == WorkIqGate).Tools);
        Assert.Equal(new[] { "m365_workiq_retrieve" }, Assert.Single(model.Gates, g => g.Setting == WorkIqRetrieveGate).Tools);
    }

    [Fact]
    public void What_the_gateway_cannot_know_is_listed_as_not_checked_with_a_reason()
    {
        var model = TenantCapabilityReport.Build(new GatewaySettings());

        Assert.Equal(
            new[] { "user_consent", "licences", "work_iq_enablement", "sites_selected_grants", "connection_readiness" },
            model.NotChecked.Select(n => n.Area).ToArray());
        Assert.All(model.NotChecked, item =>
        {
            Assert.False(string.IsNullOrWhiteSpace(item.Reason), item.Area);
            Assert.Equal("not_checked", item.Status);
        });
    }

    [Fact]
    public void The_report_carries_no_credential_or_connection_material()
    {
        var json = JsonSerializer.Serialize(TenantCapabilityReport.Build(new GatewaySettings()));

        Assert.DoesNotContain("AccessToken", json, StringComparison.Ordinal);
        Assert.DoesNotContain("ClientSecret", json, StringComparison.Ordinal);
        Assert.DoesNotContain("ConnectionCredentials", json, StringComparison.Ordinal);
        Assert.DoesNotContain("Bearer", json, StringComparison.Ordinal);
    }
}
