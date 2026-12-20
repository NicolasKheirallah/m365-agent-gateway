using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Providers;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Providers;
using M365Gateway.Infrastructure.Security;
using M365Gateway.Infrastructure.Tools;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// AGW-SPO-003. An application connection can be marked as using <c>Sites.Selected</c>. The site search tool is then
/// hidden from tools/list, refused before any token request, and reported as not supported by the readiness preflight.
/// The per-site grants are never created by the gateway. The default is off, and the flag is accepted only for
/// application connections. The tests pin the catalog, the readiness result, and the MCP behaviour, with fake
/// Entra and Graph providers, so no network access occurs.
/// </summary>
[Trait("Category", "Security")]
public sealed class SitesSelectedTests
{
    private const string ListSites = "m365_list_sites";
    private const string GetSite = "m365_get_site";
    private const string ListDrives = "m365_list_drives";
    private const string FileMetadata = "m365_get_file_metadata";
    private const string SitesSelected = "Sites.Selected";
    private const string SiteSearchRead = "Sites.Read.All";
    private const string GatewayClient = "bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb";
    private const string TenantA = "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa";
    private const string SecretFixture = "fixture-only-not-a-real-secret";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private sealed record Fixture(TestGatewayFactory Factory, RecordingApplicationTokenProvider App, FixtureGraphProvider Graph);

    private static Fixture CreateFixture()
    {
        var app = new RecordingApplicationTokenProvider();
        var graph = new FixtureGraphProvider();
        var factory = new TestGatewayFactory(services =>
        {
            services.RemoveAll<IApplicationTokenProvider>();
            services.AddSingleton<IApplicationTokenProvider>(app);
            services.RemoveAll<IProviderRegistry>();
            services.AddSingleton<IProviderRegistry>(new FixtureProviderRegistry(graph));
        });
        factory.Clock.Set(DateTimeOffset.UtcNow);
        return new Fixture(factory, app, graph);
    }

    // ------------------------------------------------------------------ catalog

    [Fact]
    public void Only_the_three_reviewed_application_read_tools_declare_sites_selected_support()
    {
        var supporting = ToolCatalog.All
            .Where(tool => tool.SupportsSitesSelected)
            .Select(tool => tool.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(new[] { FileMetadata, GetSite, ListDrives, "m365_list_file_versions" }, supporting);
    }

    [Fact]
    public void Site_search_is_not_offered_on_sites_selected_connections()
    {
        Assert.False(ToolCatalog.Get(ListSites).SupportsSitesSelected);
    }

    [Fact]
    public void Sites_selected_replaces_only_the_application_permission_of_supporting_tools()
    {
        var getSite = ToolCatalog.Get(GetSite);

        Assert.Equal(new[] { SitesSelected }, getSite.RequiredPermissionsFor(AuthenticationMode.Application, sitesSelected: true));
        Assert.Equal(new[] { SiteSearchRead }, getSite.RequiredPermissionsFor(AuthenticationMode.Application, sitesSelected: false));
        Assert.Equal(new[] { SiteSearchRead }, ToolCatalog.Get(ListSites).RequiredPermissionsFor(AuthenticationMode.Application, sitesSelected: true));
        Assert.Equal(new[] { SiteSearchRead }, getSite.RequiredPermissionsFor(AuthenticationMode.OnBehalfOf, sitesSelected: true));
    }

    [Fact]
    public void Default_permission_contract_is_unchanged_for_every_tool_and_mode()
    {
        foreach (var tool in ToolCatalog.All)
        {
            foreach (var mode in Enum.GetValues<AuthenticationMode>())
            {
                Assert.Equal(tool.RequiredPermissionsFor(mode), tool.RequiredPermissionsFor(mode, sitesSelected: false));
            }
        }
    }

    // ---------------------------------------------------------------- readiness

    [Fact]
    public void Sites_selected_connection_reports_site_search_as_not_supported_with_no_permission_that_could_help()
    {
        var entry = Find(["Sites.Selected", SiteSearchRead, "Files.Read.All"], ListSites, sitesSelected: true);

        Assert.Equal(ToolReadinessPreflight.StatusNotSupported, entry.Status);
        Assert.Equal(ToolReadinessPreflight.ReasonSitesSelectedNotSupported, entry.ReasonCode);
        Assert.Empty(entry.RequiredPermissions);
        Assert.Empty(entry.MissingPermissions);
        Assert.Contains("Sites.Selected", entry.Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(GetSite)]
    [InlineData(ListDrives)]
    [InlineData(FileMetadata)]
    public void Sites_selected_with_the_role_is_unknown_never_ready_until_a_site_grant_is_checked(string name)
    {
        var entry = Find([SitesSelected], name, sitesSelected: true);

        Assert.Equal(ToolReadinessPreflight.StatusUnknown, entry.Status);
        Assert.Equal(ToolReadinessPreflight.ReasonSitesSelectedGrantsUnverified, entry.ReasonCode);
        Assert.Equal(new[] { SitesSelected }, entry.RequiredPermissions);
        Assert.Empty(entry.MissingPermissions);
        Assert.Contains("SharePoint", entry.Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(GetSite)]
    [InlineData(ListDrives)]
    [InlineData(FileMetadata)]
    public void Sites_selected_without_the_role_reports_the_missing_role_even_when_tenant_wide_roles_are_present(string name)
    {
        var entry = Find([SiteSearchRead, "Files.Read.All"], name, sitesSelected: true);

        Assert.Equal(ToolReadinessPreflight.StatusMissingPermission, entry.Status);
        Assert.Equal(ToolReadinessPreflight.ReasonInsufficientApplicationPermissions, entry.ReasonCode);
        Assert.Equal(new[] { SitesSelected }, entry.MissingPermissions);
    }

    [Fact]
    public void Readiness_is_unchanged_when_the_flag_is_off()
    {
        var roles = new[] { SiteSearchRead, "Files.Read.All" };

        var defaulted = ToolReadinessPreflight.FromApplicationRoles(roles);
        var explicitlyOff = ToolReadinessPreflight.FromApplicationRoles(roles, sitesSelected: false);

        Assert.Equal(defaulted.Select(e => (e.Name, e.Status, e.ReasonCode)), explicitlyOff.Select(e => (e.Name, e.Status, e.ReasonCode)));
        Assert.Equal(ToolReadinessPreflight.StatusReady, defaulted.Single(e => e.Name == ListSites).Status);
    }

    // ---------------------------------------------------------------- admin API

    [Fact]
    public async Task Sites_selected_is_accepted_only_for_application_connections_and_defaults_to_off()
    {
        var f = CreateFixture();
        using var _ = f.Factory;
        using var admin = f.Factory.CreateAdminClient();

        using var refused = await admin.PostAsJsonAsync("/api/admin/connections", ConnectionBody("OnBehalfOf", sitesSelected: true));
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);

        using var accepted = await admin.PostAsJsonAsync("/api/admin/connections", ConnectionBody("Application", sitesSelected: true));
        var acceptedText = await accepted.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);
        Assert.True(JsonDocument.Parse(acceptedText).RootElement.GetProperty("sitesSelected").GetBoolean(), acceptedText);

        using var defaulted = await admin.PostAsJsonAsync("/api/admin/connections", ConnectionBody("Application", sitesSelected: null));
        var defaultedText = await defaulted.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.Created, defaulted.StatusCode);
        Assert.False(JsonDocument.Parse(defaultedText).RootElement.GetProperty("sitesSelected").GetBoolean(), defaultedText);
    }

    [Fact]
    public async Task Connection_test_reports_sites_selected_readiness_and_never_calls_graph()
    {
        var f = CreateFixture();
        using var _ = f.Factory;
        using var admin = f.Factory.CreateAdminClient();
        var connectionId = await CreateConnectionAsync(admin, sitesSelected: true);
        var configuration = (IConfigurationRoot)f.Factory.Services.GetRequiredService<IConfiguration>();
        configuration[$"Gateway:ConnectionCredentials:{connectionId}:ClientSecret"] = SecretFixture;
        f.App.Responder = (_, _) => RecordingApplicationTokenProvider.Success([SitesSelected]);

        using var response = await admin.PostAsync($"/api/admin/connections/{connectionId}/test", null);
        var text = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain(SecretFixture, text, StringComparison.Ordinal);
        using var root = JsonDocument.Parse(text);
        var readiness = root.RootElement.GetProperty("toolReadiness").EnumerateArray()
            .ToDictionary(e => e.GetProperty("name").GetString()!, StringComparer.Ordinal);
        Assert.Equal(ToolReadinessPreflight.StatusNotSupported, readiness[ListSites].GetProperty("status").GetString());
        Assert.Equal(ToolReadinessPreflight.ReasonSitesSelectedNotSupported, readiness[ListSites].GetProperty("reasonCode").GetString());
        Assert.Equal(ToolReadinessPreflight.StatusUnknown, readiness[GetSite].GetProperty("status").GetString());
        Assert.Equal(ToolReadinessPreflight.ReasonSitesSelectedGrantsUnverified, readiness[GetSite].GetProperty("reasonCode").GetString());
        Assert.Equal(0, f.Graph.Calls);
    }

    // -------------------------------------------------------------- MCP behaviour

    [Fact]
    public async Task Sites_selected_connection_hides_site_search_and_refuses_it_before_any_token_request()
    {
        var f = CreateFixture();
        using var _ = f.Factory;
        var registration = await CreateAppRegistrationAsync(f.Factory, [ListSites, GetSite, ListDrives, FileMetadata], sitesSelected: true);

        await using var client = await ConnectWithBearerAsync(f.Factory, registration.ApiKey);
        var names = (await client.ListToolsAsync()).Select(t => t.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Assert.DoesNotContain(ListSites, names);
        Assert.Contains(GetSite, names);
        Assert.Contains(ListDrives, names);
        Assert.Contains(FileMetadata, names);

        var refused = await CallAsync(client, ListSites, new { query = "finance" });
        Assert.Equal(ToolResultStatuses.Denied, refused.Envelope.Status);
        Assert.Equal("policy_denied", refused.Envelope.Error?.Code);
        Assert.Equal("tool_not_supported_on_sites_selected_connection", refused.Envelope.Error?.Details?["reasonCode"]);
        Assert.Equal(0, f.App.Calls);
        Assert.Equal(0, f.Graph.Calls);
    }

    [Fact]
    public async Task Sites_selected_connection_acquires_only_the_sites_selected_role_for_site_reads()
    {
        var f = CreateFixture();
        using var _ = f.Factory;
        var registration = await CreateAppRegistrationAsync(f.Factory, [GetSite], sitesSelected: true);

        await using var client = await ConnectWithBearerAsync(f.Factory, registration.ApiKey);
        var read = await CallAsync(client, GetSite, new { site_id = "site-contoso-finance" });

        Assert.Equal(ToolResultStatuses.Completed, read.Envelope.Status);
        Assert.Equal(new[] { SitesSelected }, f.App.LastPermissions);
        Assert.Equal(1, f.Graph.Calls);
        Assert.Contains(SitesSelected, f.Graph.LastCredential!.GrantedRoles);
    }

    [Fact]
    public async Task Sites_selected_connection_without_the_role_is_refused_before_the_provider_is_called()
    {
        var f = CreateFixture();
        using var _ = f.Factory;
        var registration = await CreateAppRegistrationAsync(f.Factory, [GetSite], sitesSelected: true);
        f.App.Responder = (_, _) => RecordingApplicationTokenProvider.Success([SiteSearchRead, "Files.Read.All"]);

        await using var client = await ConnectWithBearerAsync(f.Factory, registration.ApiKey);
        var denied = await CallAsync(client, GetSite, new { site_id = "site-contoso-finance" });

        Assert.Equal(ToolResultStatuses.PermissionDenied, denied.Envelope.Status);
        Assert.Equal("insufficient_application_permissions", denied.Envelope.Error?.Code);
        Assert.Equal(0, f.Graph.Calls);
    }

    [Fact]
    public async Task Default_application_connection_still_offers_and_reads_site_search_with_the_tenant_wide_role()
    {
        var f = CreateFixture();
        using var _ = f.Factory;
        var registration = await CreateAppRegistrationAsync(f.Factory, [ListSites], sitesSelected: false);
        f.App.Responder = (_, _) => RecordingApplicationTokenProvider.Success([SiteSearchRead]);

        await using var client = await ConnectWithBearerAsync(f.Factory, registration.ApiKey);
        var names = (await client.ListToolsAsync()).Select(t => t.Name).ToArray();
        Assert.Contains(ListSites, names);

        var sites = await CallAsync(client, ListSites, new { query = "finance" });
        Assert.Equal(ToolResultStatuses.Completed, sites.Envelope.Status);
        Assert.Equal(new[] { SiteSearchRead }, f.App.LastPermissions);
    }

    [Fact]
    public async Task Agent_and_security_views_show_sites_selected_permissions_and_omit_the_hidden_site_search()
    {
        var f = CreateFixture();
        using var _ = f.Factory;
        var registration = await CreateAppRegistrationAsync(f.Factory, [ListSites, GetSite], sitesSelected: true);
        using var admin = f.Factory.CreateAdminClient();

        using var agentResponse = await admin.GetAsync($"/api/admin/agents/{registration.AgentId}");
        var agentText = await agentResponse.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, agentResponse.StatusCode);
        using var agent = JsonDocument.Parse(agentText);
        Assert.Equal(new[] { SitesSelected }, agent.RootElement.GetProperty("applicationPermissions").EnumerateArray().Select(e => e.GetString()!).ToArray());

        using var securityResponse = await admin.GetAsync("/api/admin/security");
        var securityText = await securityResponse.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, securityResponse.StatusCode);
        using var security = JsonDocument.Parse(securityText);
        var exposure = security.RootElement.GetProperty("permissionExposure").EnumerateArray()
            .Single(e => e.GetProperty("agentId").GetString() == registration.AgentId);
        Assert.Equal(new[] { GetSite }, exposure.GetProperty("tools").EnumerateArray().Select(e => e.GetString()!).ToArray());
        Assert.Equal(new[] { SitesSelected }, exposure.GetProperty("applicationPermissions").EnumerateArray().Select(e => e.GetString()!).ToArray());
    }

    [Fact]
    public async Task Policy_simulation_denies_site_search_on_sites_selected_connections_with_the_gateway_reason()
    {
        var f = CreateFixture();
        using var _ = f.Factory;
        var registration = await CreateAppRegistrationAsync(f.Factory, [ListSites, GetSite], sitesSelected: true);
        using var admin = f.Factory.CreateAdminClient();

        using var response = await admin.PostAsJsonAsync("/api/admin/policies/simulate", new
        {
            agentId = registration.AgentId,
            tool = ListSites,
            tenantId = TenantA,
            arguments = new { query = "finance" },
        });
        var text = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var simulation = JsonDocument.Parse(text);
        Assert.False(simulation.RootElement.GetProperty("allowed").GetBoolean(), text);
        Assert.Equal("tool_not_supported_on_sites_selected_connection", simulation.RootElement.GetProperty("reasonCode").GetString());
    }

    // ---------------------------------------------------------------- helpers

    private static ToolReadinessEntry Find(string[] roles, string name, bool sitesSelected) =>
        ToolReadinessPreflight.FromApplicationRoles(roles, sitesSelected).Single(e => e.Name == name);

    private static object ConnectionBody(string authenticationMode, bool? sitesSelected) => sitesSelected is null
        ? new
        {
            name = $"Sites fixture {authenticationMode}",
            description = "AGW-SPO-003 fixture; no live tenant.",
            provider = "graph",
            tenantId = TenantA,
            tenantName = "Sites fixture tenant",
            clientId = GatewayClient,
            authenticationMode,
        }
        : new
        {
            name = $"Sites fixture {authenticationMode}",
            description = "AGW-SPO-003 fixture; no live tenant.",
            provider = "graph",
            tenantId = TenantA,
            tenantName = "Sites fixture tenant",
            clientId = GatewayClient,
            authenticationMode,
            sitesSelected,
        };

    private static async Task<string> CreateConnectionAsync(HttpClient admin, bool sitesSelected)
    {
        using var response = await admin.PostAsJsonAsync("/api/admin/connections", ConnectionBody("Application", sitesSelected));
        var text = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var created = JsonDocument.Parse(text);
        return created.RootElement.GetProperty("id").GetString()!;
    }

    private static async Task<(string ConnectionId, string AgentId, string ApiKey)> CreateAppRegistrationAsync(TestGatewayFactory factory, string[] tools, bool sitesSelected)
    {
        using var admin = factory.CreateAdminClient();
        var connectionId = await CreateConnectionAsync(admin, sitesSelected);

        using var policyResponse = await admin.PostAsJsonAsync("/api/admin/policies", new
        {
            name = $"sites-{Guid.NewGuid():N}"[..24],
            description = "AGW-SPO-003 fixture policy",
            document = new
            {
                schemaVersion = 1,
                description = "Application fixture",
                allowedTools = tools,
                deniedTools = Array.Empty<string>(),
                allowedTenants = new[] { TenantA },
                allowedAuthModes = new[] { "Application" },
                rules = new[]
                {
                    new
                    {
                        id = "allow-fixture-reads",
                        effect = "allow",
                        tools = new[] { "*" },
                        operations = new[] { "read" },
                        authModes = Array.Empty<string>(),
                        riskLevels = new[] { "low", "medium" },
                        dataSensitivities = new[] { "public", "internal", "confidential" },
                        tenants = Array.Empty<string>(),
                        users = Array.Empty<string>(),
                        resourcePrefixes = Array.Empty<string>(),
                        timeWindowsUtc = Array.Empty<object>(),
                    },
                },
                rateLimits = new Dictionary<string, int> { ["read"] = 60, ["search"] = 30, ["write"] = 5 },
                approvalTtlMinutes = 15,
            },
            changeNote = "Created by AGW-SPO-003 fixture",
        });
        var policyText = await policyResponse.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.Created, policyResponse.StatusCode);
        using var policyDoc = JsonDocument.Parse(policyText);
        var policyId = policyDoc.RootElement.GetProperty("policy").GetProperty("id").GetString()!;

        using var agentResponse = await admin.PostAsJsonAsync("/api/admin/agents", new
        {
            name = "Sites fixture agent",
            description = "AGW-SPO-003 fixture agent",
            owner = "tests",
            clientType = "mcp-client",
            connectionId,
            policyId,
            allowedTools = tools,
            allowedTenants = new[] { TenantA },
            entraClientId = TestGatewayFactory.TestClientId,
        });
        var agentText = await agentResponse.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.Created, agentResponse.StatusCode);
        using var agentDoc = JsonDocument.Parse(agentText);
        return (connectionId, agentDoc.RootElement.GetProperty("agent").GetProperty("id").GetString()!, agentDoc.RootElement.GetProperty("apiKey").GetString()!);
    }

    private static async Task<McpClient> ConnectWithBearerAsync(TestGatewayFactory factory, string bearer)
    {
        var http = factory.CreateClient();
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri("http://localhost/mcp"),
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {bearer}" },
        }, http);
        return await McpClient.CreateAsync(transport);
    }

    private static async Task<(CallToolResult Raw, string Text, ToolResultEnvelope Envelope)> CallAsync(McpClient client, string tool, object? args = null)
    {
        IReadOnlyDictionary<string, object?>? arguments = args is null
            ? new Dictionary<string, object?>()
            : JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(args, JsonOptions), JsonOptions);
        var raw = await client.CallToolAsync(tool, arguments);
        var text = string.Join("", raw.Content.OfType<TextContentBlock>().Select(c => c.Text));
        return (raw, text, JsonSerializer.Deserialize<ToolResultEnvelope>(text, JsonOptions)!);
    }
}
