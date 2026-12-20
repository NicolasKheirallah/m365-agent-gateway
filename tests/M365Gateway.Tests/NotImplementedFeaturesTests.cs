using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Identity;
using M365Gateway.Core.Providers;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Admin;
using M365Gateway.Infrastructure.Approvals;
using M365Gateway.Infrastructure.Audit;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Policy;
using M365Gateway.Infrastructure.Providers;
using M365Gateway.Infrastructure.Security;
using M365Gateway.Infrastructure.Tools;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

public sealed class NotImplementedFeaturesTests
{
    [Fact]
    public void BootstrapAdminProvider_retires_key_when_entra_admin_authenticates()
    {
        var provider = new BootstrapAdminProvider();
        var rawKey = AgentKeyService.GenerateAdminKey();
        var settings = Options.Create(new GatewaySettings
        {
            Admin = new AdminSettings
            {
                AllowBootstrapKey = true,
                BootstrapKey = rawKey,
                RetireBootstrapOnEntraAdmin = true,
            },
        });

        provider.Initialize(new StubHostEnvironment(), settings);
        Assert.True(provider.Enabled);
        Assert.True(provider.Verify(rawKey));

        provider.RetireOnEntraAdmin();
        Assert.False(provider.Enabled);
        Assert.True(provider.RetiredByEntraAdmin);
        Assert.False(provider.Verify(rawKey));
        Assert.Equal("retired-by-entra-admin", provider.Source);
    }

    [Fact]
    public async Task AuditService_pseudonymizes_actor_id_and_preserves_valid_hash_chain()
    {
        var keyFile = Path.Combine(Path.GetTempPath(), $"audit-key-{Guid.NewGuid():N}.txt");
        File.WriteAllText(keyFile, Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
        try
        {
            using var factory = new TestGatewayFactory(extraConfig: new Dictionary<string, string?>
            {
                ["Gateway:Audit:Identity:Pseudonymize"] = "true",
                ["Gateway:Audit:Identity:PseudonymizeActorId"] = "true",
                ["Gateway:Audit:Identity:PseudonymKeyFile"] = keyFile,
            });
            using var scope = factory.Services.CreateScope();
            var audit = scope.ServiceProvider.GetRequiredService<IAuditService>();

            var saved = await audit.AppendAsync(new AuditDraft
            {
                EventType = "test.actor_pii",
                ActorType = "Administrator",
                ActorId = "admin-sensitive-oid-12345",
                UserObjectId = "user-sensitive-oid-67890",
                Outcome = "completed",
            });

            Assert.NotEqual("admin-sensitive-oid-12345", saved.ActorId);
            Assert.StartsWith("hmac-sha256:", saved.ActorId, StringComparison.Ordinal);
            Assert.NotEqual("user-sensitive-oid-67890", saved.UserObjectId);

            var verified = await audit.VerifyChainAsync();
            Assert.True(verified.Valid);
        }
        finally
        {
            File.Delete(keyFile);
        }
    }

    [Fact]
    public async Task New_catalog_tools_execute_on_mock_provider_with_expected_contracts()
    {
        var versionsTool = ToolCatalog.Get("m365_list_file_versions");
        var draftTool = ToolCatalog.Get("m365_create_mail_draft");
        var chatTool = ToolCatalog.Get("m365_list_chat_messages");

        Assert.True(versionsTool.SupportsSitesSelected);
        Assert.Equal(ToolOperation.Read, versionsTool.Operation);
        Assert.True(draftTool.RequiresApproval);
        Assert.Equal(ToolOperation.Write, draftTool.Operation);
        Assert.Equal(ToolOperation.Read, chatTool.Operation);

        using var factory = new TestGatewayFactory();
        using var scope = factory.Services.CreateScope();
        var provider = scope.ServiceProvider.GetRequiredService<IProviderRegistry>().Resolve("mock")!;
        var baseIdentity = new IdentityContext
        {
            RequestId = "req-1",
            AgentId = "agt_1",
            ConnectionId = "conn_1",
            TenantId = ToolCatalog.MockTenantId,
            UserObjectId = ToolCatalog.MockUserId,
            ClientAppId = ToolCatalog.MockClientId,
            AuthenticationMode = AuthenticationMode.MockDelegated,
            DownstreamResource = "mock",
            GrantedPermissions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Files.Read", "Mail.ReadWrite", "Chat.Read" },
            Operation = "m365_list_file_versions",
        };

        using var vArgs = JsonDocument.Parse("""{"item_id":"file-001","top":2}""");
        var vRes = await provider.ExecuteAsync(baseIdentity, vArgs.RootElement, null, CancellationToken.None);
        Assert.Equal("file-001", vRes.Data.GetProperty("itemId").GetString());
        Assert.Equal(2, vRes.Data.GetProperty("versions").GetArrayLength());

        using var dArgs = JsonDocument.Parse("""{"to":["alex@contoso.example"],"subject":"Review","body":"Hello"}""");
        var dRes = await provider.ExecuteAsync(baseIdentity with { Operation = "m365_create_mail_draft" }, dArgs.RootElement, null, CancellationToken.None);
        Assert.True(dRes.Data.GetProperty("isDraft").GetBoolean());

        using var cArgs = JsonDocument.Parse("""{"chat_id":"19:demo@thread.v2","top":2}""");
        var cRes = await provider.ExecuteAsync(baseIdentity with { Operation = "m365_list_chat_messages" }, cArgs.RootElement, null, CancellationToken.None);
        Assert.Equal("19:demo@thread.v2", cRes.Data.GetProperty("chatId").GetString());
        Assert.Equal(2, cRes.Data.GetProperty("messages").GetArrayLength());
    }

    [Fact]
    public void ClaimsChallengeParser_parses_cae_header_and_formats_gateway_challenge()
    {
        const string header = """Bearer realm="", authorization_uri="https://login.microsoftonline.com/common/oauth2/authorize", error="insufficient_claims", claims="eyJhY2Nlc3NfdG9rZW4iOnsibmJmIjp7ImVzc2VudGlhbCI6dHJ1ZX19fQ==" """;
        Assert.True(ClaimsChallengeParser.TryParse(header, out var parsed));
        Assert.NotNull(parsed);
        Assert.Equal("insufficient_claims", parsed!.Error);
        Assert.StartsWith("eyJ", parsed.ClaimsBase64, StringComparison.Ordinal);

        var formatted = ClaimsChallengeParser.FormatGatewayChallenge(parsed, "https://gw.example/.well-known/oauth-protected-resource/mcp");
        Assert.Contains("claims=\"eyJ", formatted, StringComparison.Ordinal);
        Assert.Contains("resource_metadata=\"https://gw.example/.well-known/oauth-protected-resource/mcp\"", formatted, StringComparison.Ordinal);
    }

    [Fact]
    public void ProviderRegistry_supports_third_party_provider_extension_sdk()
    {
        var registry = new ProviderRegistry([]);
        var ext = new StubExtensionProvider();
        registry.RegisterExtension(ext);

        Assert.Same(ext, registry.Resolve("contoso-custom"));
        Assert.Single(registry.Extensions);
    }

    [Fact]
    public void AgentTagMatcher_and_ToolListChangeTracker_behave_deterministically()
    {
        var tags = new AgentTags(
            "tier-1",
            ["finance-team", "prod-agents"],
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["env"] = "prod", ["region"] = "eu" });

        Assert.True(AgentTagMatcher.Matches(tags, "tier-1", ["finance-team"], new Dictionary<string, string> { ["env"] = "prod" }));
        Assert.False(AgentTagMatcher.Matches(tags, "tier-2"));
        Assert.False(AgentTagMatcher.Matches(tags, requiredGroups: ["hr-team"]));
        Assert.False(AgentTagMatcher.Matches(tags, requiredLabels: new Dictionary<string, string> { ["env"] = "dev" }));

        var tracker = new ToolListChangeTracker();
        Assert.Equal(1, tracker.CurrentVersion);
        Assert.Equal(2, tracker.NotifyChanged());
        Assert.Equal(2, tracker.CurrentVersion);
    }

    [Fact]
    public async Task Admin_diagnostics_recommendations_timeline_and_workiq_usage_endpoints_work()
    {
        using var factory = new TestGatewayFactory();
        using var client = factory.CreateAdminClient();

        // AGW-ADM-004: Token troubleshooter
        var jwtPayload = Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            aud = TestGatewayFactory.TestAudience,
            iss = "https://login.microsoftonline.com/11111111-1111-1111-1111-111111111111/v2.0",
            tid = "11111111-1111-1111-1111-111111111111",
            azp = TestGatewayFactory.TestClientId,
            scp = "access_as_user",
            acct = "1",
            exp = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds(),
        }))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var fakeJwt = $"eyJhbGciOiJSUzI1NiJ9.{jwtPayload}.sig";

        var inspectResp = await client.PostAsJsonAsync("/api/admin/diagnostics/inspect-token", new { token = fakeJwt });
        Assert.Equal(HttpStatusCode.OK, inspectResp.StatusCode);
        var inspectJson = await inspectResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(inspectJson.GetProperty("decoded").GetBoolean());
        Assert.True(inspectJson.GetProperty("isGuest").GetBoolean());

        // AGW-INNO-005: MCP self-test
        var selfTestResp = await client.GetAsync("/api/admin/diagnostics/mcp-selftest");
        Assert.Equal(HttpStatusCode.OK, selfTestResp.StatusCode);
        var selfTestJson = await selfTestResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(selfTestJson.GetProperty("allPassed").GetBoolean());
        Assert.Equal(31, selfTestJson.GetProperty("toolCount").GetInt32());

        // AGW-INNO-003: Least-privilege recommendations
        string agentId;
        string correlationId = "corr-timeline-test-1";
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            agentId = db.Agents.First(a => a.Status == AgentStatus.Active).Id;
            var audit = scope.ServiceProvider.GetRequiredService<IAuditService>();
            await audit.AppendAsync(new AuditDraft
            {
                CorrelationId = correlationId,
                EventType = "tool.call",
                ActorType = "Agent",
                ActorId = agentId,
                AgentId = agentId,
                ToolName = "m365_list_sites",
                Outcome = "completed",
            });
        }
        var recResp = await client.GetAsync($"/api/admin/agents/{agentId}/recommendations?days=30");
        Assert.Equal(HttpStatusCode.OK, recResp.StatusCode);
        var recJson = await recResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(agentId, recJson.GetProperty("agentId").GetString());

        // AGW-INNO-006: Correlation timeline + filter
        var tlResp = await client.GetAsync($"/api/admin/audit/timeline/{correlationId}");
        Assert.Equal(HttpStatusCode.OK, tlResp.StatusCode);
        var tlJson = await tlResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, tlJson.GetProperty("eventCount").GetInt32());

        var filteredResp = await client.GetAsync($"/api/admin/audit?correlationId={correlationId}");
        Assert.Equal(HttpStatusCode.OK, filteredResp.StatusCode);
        var filteredJson = await filteredResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, filteredJson.GetProperty("total").GetInt32());

        // AGW-WIQ-005: Work IQ usage visibility
        var wiqResp = await client.GetAsync("/api/admin/workiq/usage");
        Assert.Equal(HttpStatusCode.OK, wiqResp.StatusCode);
        var wiqJson = await wiqResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(wiqJson.GetProperty("billingLinks").GetArrayLength() >= 1);
    }

    private sealed class StubHostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;
        public string ApplicationName { get; set; } = "M365Gateway.Tests";
        public string ContentRootPath { get; set; } = Path.GetTempPath();
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
    }

    private sealed class StubExtensionProvider : IToolProviderExtension
    {
        public string ProviderId => "contoso-custom";
        public string DataSource => "contoso-custom";
        public bool IsSynthetic => false;
        public string ExtensionName => "Contoso Custom Provider";
        public string Version => "1.0.0";
        public IReadOnlyList<ToolDefinition> Tools => [];
        public Task<ProviderResult> ExecuteAsync(IdentityContext identity, JsonElement arguments, DownstreamCredential? credential, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<ProviderHealth> CheckHealthAsync(string tenantId, CancellationToken cancellationToken) =>
            Task.FromResult(new ProviderHealth(ProviderHealthStatus.Healthy, "ok", DateTimeOffset.UtcNow, false));
    }
}
