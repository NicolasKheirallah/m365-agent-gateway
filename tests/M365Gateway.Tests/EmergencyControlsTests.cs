using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Controls;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Security;
using M365Gateway.Infrastructure.Tools;
using M365Gateway.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// AGW-AGT-009 (gateway freeze, read-only mode) and AGW-POL-007 (tool kill switch). Controls are
/// checked before policy evaluation, so they hold even when the policy engine is unreachable.
/// </summary>
[Trait("Category", "Security")]
public sealed class EmergencyControlsTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static async Task<McpClient> ConnectAsync(TestGatewayFactory factory, string apiKey)
    {
        var http = factory.CreateClient();
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri("http://localhost/mcp"),
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {apiKey}" },
        }, http);
        return await McpClient.CreateAsync(transport);
    }

    private static object EmailArgs() => new
    {
        to = new[] { "alex.wilber@contoso.example" },
        subject = "Emergency control test",
        body_text = "Synthetic test message. No real email is sent.",
    };

    private static async Task<ToolResultEnvelope> CallAsync(McpClient client, string tool, object? arguments = null)
    {
        IReadOnlyDictionary<string, object?>? args = arguments is null
            ? new Dictionary<string, object?>()
            : JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(arguments, JsonOptions), JsonOptions);
        var raw = await client.CallToolAsync(tool, args);
        var text = string.Join("", raw.Content.OfType<TextContentBlock>().Select(c => c.Text));
        return JsonSerializer.Deserialize<ToolResultEnvelope>(text, JsonOptions)
               ?? throw new InvalidOperationException("MCP tool result did not deserialize as a gateway envelope.");
    }

    private static async Task<IReadOnlyList<string>> VisibleToolsAsync(McpClient client) =>
        (await client.ListToolsAsync()).Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();

    private static async Task<JsonElement> GetControlsAsync(TestGatewayFactory factory)
    {
        using var admin = factory.CreateAdminClient();
        using var response = await admin.GetAsync("/api/admin/controls");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.Clone();
    }

    /// <summary>Reads the current state, overlays the requested switches, and saves with the observed version.</summary>
    private static async Task<JsonElement> SetControlsAsync(
        TestGatewayFactory factory,
        bool? frozen = null,
        bool? readOnly = null,
        string[]? disabledTools = null)
    {
        var current = await GetControlsAsync(factory);
        using var admin = factory.CreateAdminClient();
        using var response = await admin.PutAsJsonAsync("/api/admin/controls", new
        {
            frozen = frozen ?? current.GetProperty("frozen").GetBoolean(),
            readOnly = readOnly ?? current.GetProperty("readOnly").GetBoolean(),
            disabledTools = disabledTools ?? current.GetProperty("disabledTools").EnumerateArray().Select(e => e.GetString()!).ToArray(),
            expectedVersion = current.GetProperty("version").GetInt32(),
        });
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.Clone();
    }

    private static async Task<List<JsonElement>> AuditItemsAsync(TestGatewayFactory factory)
    {
        using var admin = factory.CreateAdminClient();
        using var response = await admin.GetAsync("/api/admin/audit?limit=500");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("items").EnumerateArray().Select(e => e.Clone()).ToList();
    }

    private static string? Str(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    [Fact]
    public async Task Frozen_gateway_refuses_every_call_with_gateway_frozen_and_audits_each_refusal()
    {
        using var factory = new TestGatewayFactory();
        await using var standard = await ConnectAsync(factory, factory.AgentKey);
        Assert.Equal(11, (await VisibleToolsAsync(standard)).Count);

        await SetControlsAsync(factory, frozen: true);

        Assert.Empty(await VisibleToolsAsync(standard));
        var read = await CallAsync(standard, "m365_user_profile");
        Assert.False(read.Ok);
        Assert.Equal(ToolResultStatuses.Denied, read.Status);
        Assert.Equal("gateway_frozen", read.Error?.Code);
        var write = await CallAsync(standard, "m365_send_email", EmailArgs());
        Assert.Equal("gateway_frozen", write.Error?.Code);

        var audit = await AuditItemsAsync(factory);
        Assert.Contains(audit, e => Str(e, "toolName") == "m365_user_profile" && Str(e, "reasonCode") == "gateway_frozen" && Str(e, "outcome") == "denied");
        Assert.Contains(audit, e => Str(e, "toolName") == "m365_send_email" && Str(e, "reasonCode") == "gateway_frozen" && Str(e, "outcome") == "denied");
        Assert.DoesNotContain(audit, e => Str(e, "toolName") == "m365_send_email" && Str(e, "outcome") == "approval_required");

        // Lifting the freeze takes effect on the next call: the cached state is invalidated on change.
        await SetControlsAsync(factory, frozen: false);
        var recovered = await CallAsync(standard, "m365_user_profile");
        Assert.True(recovered.Ok, recovered.Error?.Message);
        Assert.Equal(11, (await VisibleToolsAsync(standard)).Count);
    }

    [Fact]
    public async Task Read_only_mode_refuses_writes_before_approval_and_keeps_reads_available()
    {
        using var factory = new TestGatewayFactory();
        await using var standard = await ConnectAsync(factory, factory.AgentKey);

        await SetControlsAsync(factory, readOnly: true);

        var visible = await VisibleToolsAsync(standard);
        Assert.Contains("m365_user_profile", visible);
        Assert.Contains("m365_search_files", visible);
        Assert.DoesNotContain("m365_send_email", visible);
        Assert.DoesNotContain("m365_post_teams_message", visible);

        var write = await CallAsync(standard, "m365_send_email", EmailArgs());
        Assert.False(write.Ok);
        Assert.Equal("gateway_read_only", write.Error?.Code);
        Assert.NotEqual(ToolResultStatuses.ApprovalRequired, write.Status);

        var read = await CallAsync(standard, "m365_user_profile");
        Assert.True(read.Ok, read.Error?.Message);
        Assert.Equal("Adele Vance", read.Data?.GetProperty("displayName").GetString());

        var audit = await AuditItemsAsync(factory);
        Assert.Contains(audit, e => Str(e, "toolName") == "m365_send_email" && Str(e, "reasonCode") == "gateway_read_only");
        Assert.DoesNotContain(audit, e => Str(e, "toolName") == "m365_send_email" && Str(e, "outcome") == "approval_required");
    }

    [Fact]
    public async Task Disabled_tool_is_hidden_from_tools_list_and_refused_while_other_tools_keep_working()
    {
        using var factory = new TestGatewayFactory();
        await using var standard = await ConnectAsync(factory, factory.AgentKey);

        await SetControlsAsync(factory, disabledTools: ["m365_user_profile"]);

        var visible = await VisibleToolsAsync(standard);
        Assert.DoesNotContain("m365_user_profile", visible);
        Assert.Contains("m365_search_files", visible);
        Assert.Equal(10, visible.Count);

        var refused = await CallAsync(standard, "m365_user_profile");
        Assert.False(refused.Ok);
        Assert.Equal("tool_disabled", refused.Error?.Code);

        var other = await CallAsync(standard, "m365_search_files", new { query = "quarterly", top = 5 });
        Assert.True(other.Ok, other.Error?.Message);

        var audit = await AuditItemsAsync(factory);
        Assert.Contains(audit, e => Str(e, "toolName") == "m365_user_profile" && Str(e, "reasonCode") == "tool_disabled" && Str(e, "outcome") == "denied");
    }

    [Fact]
    public async Task Emergency_controls_hold_while_the_policy_engine_is_unreachable()
    {
        // OPA is configured but nothing listens on the port, so every policy decision would fail closed.
        using var factory = new TestGatewayFactory(extraConfig: new Dictionary<string, string?>
        {
            ["Gateway:Policy:Engine"] = "Opa",
            ["Gateway:Policy:OpaBaseUrl"] = "http://127.0.0.1:9",
            ["Gateway:Policy:OpaTimeoutMilliseconds"] = "200",
        });
        await using var standard = await ConnectAsync(factory, factory.AgentKey);

        // Proves the policy dependency is really unavailable: an ordinary read cannot complete.
        var policyFailure = await CallAsync(standard, "m365_user_profile");
        Assert.False(policyFailure.Ok);
        Assert.NotEqual("gateway_frozen", policyFailure.Error?.Code);

        await SetControlsAsync(factory, disabledTools: ["m365_search_files"], readOnly: true);
        var disabled = await CallAsync(standard, "m365_search_files", new { query = "quarterly", top = 5 });
        Assert.Equal("tool_disabled", disabled.Error?.Code);
        var write = await CallAsync(standard, "m365_send_email", EmailArgs());
        Assert.Equal("gateway_read_only", write.Error?.Code);

        await SetControlsAsync(factory, frozen: true);
        var frozen = await CallAsync(standard, "m365_user_profile");
        Assert.Equal("gateway_frozen", frozen.Error?.Code);
        Assert.Empty(await VisibleToolsAsync(standard));
    }

    [Fact]
    public async Task Control_changes_are_audited_with_resulting_state_and_no_op_saves_are_not_recorded()
    {
        using var factory = new TestGatewayFactory();
        var before = await GetControlsAsync(factory);
        Assert.False(before.GetProperty("frozen").GetBoolean());
        Assert.False(before.GetProperty("readOnly").GetBoolean());
        Assert.Empty(before.GetProperty("disabledTools").EnumerateArray());

        var changed = await SetControlsAsync(factory, frozen: true, disabledTools: ["m365_user_profile"]);
        Assert.True(changed.GetProperty("frozen").GetBoolean());
        Assert.Equal(before.GetProperty("version").GetInt32() + 1, changed.GetProperty("version").GetInt32());

        var audit = await AuditItemsAsync(factory);
        var entry = Assert.Single(audit, e => Str(e, "eventType") == "gateway.controls_changed");
        Assert.Equal("Administrator", Str(entry, "actorType"));
        var metadata = entry.GetProperty("metadata");
        Assert.Equal("true", metadata.GetProperty("frozen").GetString());
        Assert.Equal("false", metadata.GetProperty("readOnly").GetString());
        Assert.Equal("m365_user_profile", metadata.GetProperty("disabledTools").GetString());
        Assert.Equal(before.GetProperty("version").GetInt32().ToString(System.Globalization.CultureInfo.InvariantCulture), metadata.GetProperty("previousVersion").GetString());

        // Saving the same state again changes nothing and must not add an audit row or bump the version.
        var noOp = await SetControlsAsync(factory, frozen: true, disabledTools: ["m365_user_profile"]);
        Assert.Equal(changed.GetProperty("version").GetInt32(), noOp.GetProperty("version").GetInt32());
        Assert.Single((await AuditItemsAsync(factory)), e => Str(e, "eventType") == "gateway.controls_changed");
    }

    [Fact]
    public async Task Stale_version_and_unknown_tool_names_are_rejected_without_changing_state()
    {
        using var factory = new TestGatewayFactory();
        var current = await GetControlsAsync(factory);
        using var admin = factory.CreateAdminClient();

        using var unknown = await admin.PutAsJsonAsync("/api/admin/controls", new
        {
            frozen = false,
            readOnly = false,
            disabledTools = new[] { "m365_user_profil" },
            expectedVersion = current.GetProperty("version").GetInt32(),
        });
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);

        using var stale = await admin.PutAsJsonAsync("/api/admin/controls", new
        {
            frozen = true,
            readOnly = false,
            disabledTools = Array.Empty<string>(),
            expectedVersion = current.GetProperty("version").GetInt32() - 1,
        });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);

        var after = await GetControlsAsync(factory);
        Assert.False(after.GetProperty("frozen").GetBoolean());
        Assert.Equal(current.GetProperty("version").GetInt32(), after.GetProperty("version").GetInt32());
    }

    [Theory]
    [InlineData("frozen")]
    [InlineData("readOnly")]
    [InlineData("disabledTools")]
    [InlineData("expectedVersion")]
    public async Task Update_that_omits_a_field_is_rejected_so_it_can_never_lift_a_control_by_accident(string omitted)
    {
        using var factory = new TestGatewayFactory();
        var current = await SetControlsAsync(factory, frozen: true, readOnly: true, disabledTools: ["m365_user_profile"]);
        var body = new Dictionary<string, object?>
        {
            ["frozen"] = true,
            ["readOnly"] = true,
            ["disabledTools"] = new[] { "m365_search_files" },
            ["expectedVersion"] = current.GetProperty("version").GetInt32(),
        };
        body.Remove(omitted);

        using var admin = factory.CreateAdminClient();
        using var response = await admin.PutAsJsonAsync("/api/admin/controls", body);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(omitted, await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var after = await GetControlsAsync(factory);
        Assert.True(after.GetProperty("frozen").GetBoolean());
        Assert.True(after.GetProperty("readOnly").GetBoolean());
        Assert.Equal("m365_user_profile", Assert.Single(after.GetProperty("disabledTools").EnumerateArray()).GetString());
    }

    [Fact]
    public async Task Controls_endpoints_require_the_administrator_credential()
    {
        using var factory = new TestGatewayFactory();
        using var anonymous = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/admin/controls")).StatusCode);

        using var agent = factory.CreateAgentClient();
        var read = await agent.GetAsync("/api/admin/controls");
        Assert.True(read.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden, read.StatusCode.ToString());
        var write = await agent.PutAsJsonAsync("/api/admin/controls", new
        {
            frozen = true,
            readOnly = false,
            disabledTools = Array.Empty<string>(),
            expectedVersion = 1,
        });
        Assert.True(write.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden, write.StatusCode.ToString());

        // The freeze was not applied through the rejected agent request.
        await using var standard = await ConnectAsync(factory, factory.AgentKey);
        Assert.True((await CallAsync(standard, "m365_user_profile")).Ok);
    }

    [Fact]
    public async Task Change_committed_by_another_replica_is_seen_within_the_staleness_bound()
    {
        using var factory = new TestGatewayFactory();
        await using var standard = await ConnectAsync(factory, factory.AgentKey);
        Assert.Equal(11, (await VisibleToolsAsync(standard)).Count);

        // Simulate a freeze committed by another replica: the row changes, this process's cache is not invalidated.
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            var row = await db.GatewayControlStates.FirstOrDefaultAsync();
            if (row is null)
            {
                row = new GatewayControlStateEntity { Id = GatewayControlStateEntity.SingletonId, UpdatedAt = factory.Clock.GetUtcNow(), UpdatedBy = "other-replica" };
                db.GatewayControlStates.Add(row);
            }
            row.Frozen = true;
            row.Version = 1;
            await db.SaveChangesAsync();
        }

        Assert.Equal(11, (await VisibleToolsAsync(standard)).Count);
        factory.Clock.Advance(GatewayControlStateService.MaxStaleness);
        Assert.Empty(await VisibleToolsAsync(standard));
        Assert.Equal("gateway_frozen", (await CallAsync(standard, "m365_user_profile")).Error?.Code);
    }

    [Fact]
    public async Task Auditor_can_read_controls_but_cannot_change_them()
    {
        using var authority = new TestSigningAuthority();
        var configSource = new TestEntraConfigurationSource(authority);
        using var factory = new TestGatewayFactory(services =>
        {
            services.RemoveAll<IEntraConfigurationSource>();
            services.AddSingleton<IEntraConfigurationSource>(configSource);
        }, new Dictionary<string, string?>
        {
            ["Gateway:Entra:AllowedTenants:0"] = ToolCatalog.MockTenantId,
        });
        factory.Clock.Set(DateTimeOffset.UtcNow);
        var token = authority.CreateToken(ToolCatalog.MockTenantId, TestGatewayFactory.TestAudience, TestGatewayFactory.TestClientId, roles: [GatewayRoles.Auditor]);
        using var auditor = factory.CreateClient();
        auditor.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var read = await auditor.GetAsync("/api/admin/controls");
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);

        using var write = await auditor.PutAsJsonAsync("/api/admin/controls", new
        {
            frozen = true,
            readOnly = false,
            disabledTools = Array.Empty<string>(),
            expectedVersion = 0,
        });
        Assert.Equal(HttpStatusCode.Forbidden, write.StatusCode);
        Assert.False((await GetControlsAsync(factory)).GetProperty("frozen").GetBoolean());
    }

    [Fact]
    public async Task Unreadable_control_state_fails_closed_and_an_administrator_can_recover_it()
    {
        using var factory = new TestGatewayFactory();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            db.GatewayControlStates.Add(new GatewayControlStateEntity
            {
                Id = GatewayControlStateEntity.SingletonId,
                Frozen = false,
                ReadOnly = false,
                DisabledToolsJson = "{not json",
                Version = 1,
                UpdatedAt = factory.Clock.GetUtcNow(),
                UpdatedBy = "corruption-fixture",
            });
            await db.SaveChangesAsync();
        }

        await using var standard = await ConnectAsync(factory, factory.AgentKey);
        Assert.Empty(await VisibleToolsAsync(standard));
        var refused = await CallAsync(standard, "m365_user_profile");
        Assert.False(refused.Ok);
        Assert.Equal("gateway_frozen", refused.Error?.Code);
        Assert.True((await GetControlsAsync(factory)).GetProperty("frozen").GetBoolean());

        // Recovery: an administrator saves the state they read (version 1) with the freeze lifted.
        await SetControlsAsync(factory, frozen: false, disabledTools: []);
        Assert.Equal(11, (await VisibleToolsAsync(standard)).Count);
        Assert.True((await CallAsync(standard, "m365_user_profile")).Ok);
    }
}
