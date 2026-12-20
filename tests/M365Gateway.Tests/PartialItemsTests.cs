using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Identity;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Admin;
using M365Gateway.Infrastructure.Audit;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Tools;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

public sealed class PartialItemsTests
{
    [Fact]
    public void DeploymentProfiles_return_distinct_defaults_for_local_selfhosted_and_enterprise()
    {
        var local = DeploymentProfiles.For(DeploymentProfile.LocalDeveloper);
        var selfHosted = DeploymentProfiles.For(DeploymentProfile.SelfHosted);
        var enterprise = DeploymentProfiles.For(DeploymentProfile.Enterprise);

        Assert.Equal(DeploymentProfile.LocalDeveloper, local.Profile);
        Assert.True(local.AllowBootstrapKeyByDefault);
        Assert.False(local.RequireHttpsPublicBaseUrl);

        Assert.Equal(DeploymentProfile.SelfHosted, selfHosted.Profile);
        Assert.False(selfHosted.AllowBootstrapKeyByDefault);
        Assert.True(selfHosted.RequireHttpsPublicBaseUrl);

        Assert.Equal(DeploymentProfile.Enterprise, enterprise.Profile);
        Assert.True(enterprise.RequireTwoPersonPolicyReview);
        Assert.True(enterprise.RequireEncryptedKeyRing);
    }

    [Fact]
    public void CloudProfiles_pair_authority_and_graph_hosts_for_sovereign_clouds()
    {
        var global = CloudProfiles.Resolve(MicrosoftCloudProfile.Global);
        var usGov = CloudProfiles.Resolve(MicrosoftCloudProfile.USGov);
        var dod = CloudProfiles.Resolve(MicrosoftCloudProfile.USGovDoD);
        var china = CloudProfiles.Resolve(MicrosoftCloudProfile.China);

        Assert.Equal("https://login.microsoftonline.com", global.AuthorityHost);
        Assert.Equal("https://graph.microsoft.com/v1.0", global.GraphBaseUrl);

        Assert.Equal("https://login.microsoftonline.us", usGov.AuthorityHost);
        Assert.Equal("https://graph.microsoft.us/v1.0", usGov.GraphBaseUrl);

        Assert.Equal("https://login.microsoftonline.us", dod.AuthorityHost);
        Assert.Equal("https://dod-graph.microsoft.us/v1.0", dod.GraphBaseUrl);

        Assert.Equal("https://login.chinacloudapi.cn", china.AuthorityHost);
        Assert.Equal("https://microsoftgraph.chinacloudapi.cn/v1.0", china.GraphBaseUrl);
    }

    [Fact]
    public void AuditSyslogFormatter_emits_rfc5424_structured_data_line()
    {
        var entity = new AuditEventEntity
        {
            Id = 42,
            Timestamp = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero),
            EventType = "tool.call",
            ActorType = "agent",
            AgentId = "agt_test",
            ToolName = "m365_list_sites",
            PolicyDecision = "Allow",
            Outcome = "Allowed",
            ReasonCode = "policy_allow",
            CorrelationId = "corr-123",
            PreviousHash = "0000",
            EventHash = "abcdef1234567890",
        };

        var line = AuditSyslogFormatter.Format(entity, "gw-node-1");

        Assert.StartsWith("<86>1 2026-12-20T12:00:00.000Z gw-node-1 m365-gateway", line);
        Assert.Contains("id=\"42\"", line);
        Assert.Contains("agentId=\"agt_test\"", line);
        Assert.Contains("tool=\"m365_list_sites\"", line);
        Assert.Contains("outcome=\"Allowed\"", line);
    }

    [Fact]
    public async Task ExportAudit_supports_syslog_format_and_rejects_unknown_format()
    {
        using var factory = new TestGatewayFactory();
        using var client = factory.CreateAdminClient();

        var syslogResponse = await client.GetAsync("/api/admin/audit/export?format=syslog");
        Assert.Equal(HttpStatusCode.OK, syslogResponse.StatusCode);
        Assert.Equal("text/plain", syslogResponse.Content.Headers.ContentType?.MediaType);

        var badResponse = await client.GetAsync("/api/admin/audit/export?format=xml");
        Assert.Equal(HttpStatusCode.BadRequest, badResponse.StatusCode);
    }

    [Fact]
    public async Task SecurityPosture_endpoint_returns_zero_trust_checks_for_administrator()
    {
        using var factory = new TestGatewayFactory();
        using var client = factory.CreateAdminClient();

        var response = await client.GetAsync("/api/admin/security/posture");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var doc = await response.Content.ReadFromJsonAsync<JsonElement>();
        var checks = doc.GetProperty("checks");
        Assert.True(checks.GetArrayLength() >= 7);
        Assert.Contains(checks.EnumerateArray(), c => c.GetProperty("id").GetString() == "ZT-AUD-01");
    }

    [Fact]
    public async Task WorkIq_connection_creation_requires_preview_flag_and_succeeds_when_enabled()
    {
        using var disabledFactory = new TestGatewayFactory();
        using (var scope = disabledFactory.Services.CreateScope())
        {
            var registry = scope.ServiceProvider.GetRequiredService<RegistryService>();
            var denied = await registry.CreateConnectionAsync(
                new ConnectionDraft(
                    "WorkIQ",
                    "Preview Work IQ connection",
                    "workiq",
                    "00000000-0000-0000-0000-000000000001",
                    "Contoso",
                    "22222222-2222-4222-8222-222222222222",
                    AuthenticationMode.WorkIqDelegated,
                    null),
                "admin-test",
                CancellationToken.None);
            Assert.False(denied.Success);
            Assert.Contains(denied.Errors, e => e.Contains("workiq", StringComparison.OrdinalIgnoreCase));
        }

        using var enabledFactory = new TestGatewayFactory(extraConfig: new Dictionary<string, string?>
        {
            ["Gateway:WorkIq:Enabled"] = "true",
        });
        using (var scope = enabledFactory.Services.CreateScope())
        {
            var registry = scope.ServiceProvider.GetRequiredService<RegistryService>();
            var created = await registry.CreateConnectionAsync(
                new ConnectionDraft(
                    "WorkIQ",
                    "Preview Work IQ connection",
                    "workiq",
                    "00000000-0000-0000-0000-000000000001",
                    "Contoso",
                    "22222222-2222-4222-8222-222222222222",
                    AuthenticationMode.WorkIqDelegated,
                    null),
                "admin-test",
                CancellationToken.None);
            Assert.True(created.Success, string.Join("; ", created.Errors));
            Assert.Equal("workiq", created.Value!.Provider);
            Assert.Equal(AuthenticationMode.WorkIqDelegated, created.Value.AuthenticationMode);
        }
    }

    [Fact]
    public async Task SharePoint_selected_site_allowlist_blocks_unlisted_site_before_provider_call()
    {
        using var factory = new TestGatewayFactory(extraConfig: new Dictionary<string, string?>
        {
            ["Gateway:SharePoint:SelectedSiteIds:0"] = "site-allowed-1",
        });
        using var scope = factory.Services.CreateScope();
        var pipeline = scope.ServiceProvider.GetRequiredService<IToolExecutionPipeline>();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var agent = db.Agents.First(a => a.Status == AgentStatus.Active);
        var connection = db.Connections.First(c => c.Id == agent.ConnectionId);
        connection.Provider = "graph";
        connection.AuthenticationMode = AuthenticationMode.Application;
        connection.SitesSelected = true;
        var policy = db.Policies.First(p => p.Id == agent.PolicyId);
        policy.DocumentJson = policy.DocumentJson
            .Replace("\"mockDelegated\"", "\"application\"", StringComparison.OrdinalIgnoreCase);
        agent.AllowedToolsJson = JsonSerializer.Serialize(new[] { "m365_get_site" });
        await db.SaveChangesAsync();

        var principal = new GatewayPrincipal
        {
            CredentialKind = CredentialKind.AgentApiKey,
            AgentId = agent.Id,
            TenantId = connection.TenantId,
            AuthenticationMode = AuthenticationMode.Application,
            Roles = new HashSet<string>(StringComparer.Ordinal) { GatewayRoles.Agent },
        };

        using var argsDoc = JsonDocument.Parse("""{"site_id":"site-not-allowed"}""");
        var result = await pipeline.ExecuteAsync(
            principal,
            "m365_get_site",
            argsDoc.RootElement.Clone(),
            "corr-spo-test",
            CancellationToken.None);

        Assert.Equal(ToolResultStatuses.Denied, result.Status);
        Assert.Equal("site_not_in_selected_allowlist", result.Error?.Code);
    }

    [Fact]
    public async Task ProtectedResourceMetadata_discovery_chain_resolves_resource_and_entra_authority()
    {
        const string tenantId = "11111111-1111-1111-1111-111111111111";
        using var factory = new TestGatewayFactory(extraConfig: new Dictionary<string, string?>
        {
            ["Gateway:McpOAuthMetadata:Enabled"] = "true",
            ["Gateway:PublicBaseUrl"] = "https://gw.contoso.example",
            ["Gateway:Entra:GatewayAudience"] = "api://gw-test-app",
            ["Gateway:Entra:AllowedTenants:0"] = tenantId,
            ["Gateway:Entra:ApiScope"] = "Mcp.Access",
        });
        using var client = factory.CreateClient();

        using var challengeResponse = await client.PostAsJsonAsync("/mcp", new { jsonrpc = "2.0", id = 1, method = "tools/list" });
        Assert.Equal(HttpStatusCode.Unauthorized, challengeResponse.StatusCode);
        var wwwAuth = challengeResponse.Headers.WwwAuthenticate.ToString();
        Assert.Contains("resource_metadata=", wwwAuth, StringComparison.Ordinal);

        using var metadataResponse = await client.GetAsync("/.well-known/oauth-protected-resource/mcp");
        Assert.Equal(HttpStatusCode.OK, metadataResponse.StatusCode);
        var metadata = await metadataResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("https://gw.contoso.example/mcp", metadata.GetProperty("resource").GetString());
        Assert.Contains(
            metadata.GetProperty("authorization_servers").EnumerateArray().Select(e => e.GetString()),
            s => s is not null && s.StartsWith("https://login.microsoftonline.com/", StringComparison.Ordinal));
        Assert.Contains(
            metadata.GetProperty("scopes_supported").EnumerateArray().Select(e => e.GetString()),
            s => s == "api://gw-test-app/Mcp.Access");
    }
}
