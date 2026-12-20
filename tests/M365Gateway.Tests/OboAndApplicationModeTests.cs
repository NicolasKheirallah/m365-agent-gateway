using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Providers;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Admin;
using M365Gateway.Infrastructure.Security;
using M365Gateway.Tests.TestSupport;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace M365Gateway.Tests;

[Trait("Category", "Security")]
public sealed class OboAndApplicationModeTests
{
    private const string TenantA = "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa";
    private const string TenantC = "cccccccc-cccc-4ccc-8ccc-cccccccccccc";
    private const string GatewayClient = "bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb";
    private const string MockTenant = "11111111-1111-1111-1111-111111111111";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private sealed record Fixture(
        TestGatewayFactory Factory,
        TestSigningAuthority Authority,
        RecordingOnBehalfOfTokenProvider Obo,
        RecordingApplicationTokenProvider App,
        FixtureGraphProvider Graph);

    private static Fixture CreateFixture()
    {
        var authority = new TestSigningAuthority();
        var configSource = new TestEntraConfigurationSource(authority);
        var obo = new RecordingOnBehalfOfTokenProvider();
        var app = new RecordingApplicationTokenProvider();
        var graph = new FixtureGraphProvider();
        var factory = new TestGatewayFactory(services =>
        {
            services.RemoveAll<IEntraConfigurationSource>();
            services.AddSingleton<IEntraConfigurationSource>(configSource);
            services.RemoveAll<IOnBehalfOfTokenProvider>();
            services.AddSingleton<IOnBehalfOfTokenProvider>(obo);
            services.RemoveAll<IApplicationTokenProvider>();
            services.AddSingleton<IApplicationTokenProvider>(app);
            services.RemoveAll<IProviderRegistry>();
            services.AddSingleton<IProviderRegistry>(new FixtureProviderRegistry(graph));
        });
        // Token fixture generation uses the real wall clock; align the deterministic gateway clock
        // so lifetime tests exercise expiry, not a clock mismatch.
        factory.Clock.Set(DateTimeOffset.UtcNow);
        return new Fixture(factory, authority, obo, app, graph);
    }

    private static string UserToken(Fixture f, string tenantId, string? clientId = null, string? audience = null,
        DateTimeOffset? notBefore = null, DateTimeOffset? expires = null, string? scope = "access_as_user", RSAKey? attackerKey = null)
    {
        return f.Authority.CreateToken(
            tenantId,
            audience ?? TestGatewayFactory.TestAudience,
            clientId ?? TestGatewayFactory.TestClientId,
            objectId: "user-obo-1",
            scope: scope,
            notBefore: notBefore,
            expires: expires,
            signingKey: attackerKey?.Rsa);
    }

    private sealed class RSAKey : IDisposable
    {
        public System.Security.Cryptography.RSA Rsa { get; } = System.Security.Cryptography.RSA.Create(2048);
        public void Dispose() => Rsa.Dispose();
    }

    private static async Task<(string ConnectionId, string PolicyId, string AgentId, string ApiKey)> CreateGraphRegistrationAsync(
        TestGatewayFactory factory,
        string tenantId,
        AuthenticationMode authMode,
        string[] tools,
        string? entraClientId,
        string connectionClientId = GatewayClient,
        string? policyName = null)
    {
        using var admin = factory.CreateAdminClient();
        using var connectionResponse = await admin.PostAsJsonAsync("/api/admin/connections", new
        {
            name = $"Test {authMode} {tenantId[..8]}",
            description = "Offline security fixture; no live tenant.",
            provider = "graph",
            tenantId,
            tenantName = "Test tenant (fixture)",
            clientId = connectionClientId,
            authenticationMode = authMode.ToString(),
        });
        var connectionText = await connectionResponse.Content.ReadAsStringAsync();
        Assert.True(connectionResponse.StatusCode == HttpStatusCode.Created, connectionText);
        var connectionDoc = JsonDocument.Parse(connectionText);
        var connectionId = connectionDoc.RootElement.GetProperty("id").GetString()!;

        var modes = new[] { authMode.ToString() };
        var document = new
        {
            schemaVersion = 1,
            description = "Fixture policy",
            allowedTools = tools,
            deniedTools = Array.Empty<string>(),
            allowedTenants = new[] { tenantId },
            allowedAuthModes = modes,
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
                new
                {
                    id = "allow-fixture-writes",
                    effect = "allow",
                    tools = new[] { "m365_send_email", "m365_post_teams_message" },
                    operations = new[] { "write" },
                    authModes = Array.Empty<string>(),
                    riskLevels = new[] { "low", "medium", "high" },
                    dataSensitivities = new[] { "public", "internal", "confidential" },
                    tenants = Array.Empty<string>(),
                    users = Array.Empty<string>(),
                    resourcePrefixes = Array.Empty<string>(),
                    timeWindowsUtc = Array.Empty<object>(),
                },
            },
            rateLimits = new Dictionary<string, int> { ["read"] = 60, ["search"] = 30, ["write"] = 5 },
            approvalTtlMinutes = 15,
        };
        using var policyResponse = await admin.PostAsJsonAsync("/api/admin/policies", new
        {
            name = policyName ?? $"fixture-{Guid.NewGuid():N}"[..24],
            description = "Offline fixture policy",
            document,
            changeNote = "Created by security test fixture",
        });
        var policyText = await policyResponse.Content.ReadAsStringAsync();
        Assert.True(policyResponse.StatusCode == HttpStatusCode.Created, policyText);
        using var policyDoc = JsonDocument.Parse(policyText);
        var policyId = policyDoc.RootElement.GetProperty("policy").GetProperty("id").GetString()!;

        using var agentResponse = await admin.PostAsJsonAsync("/api/admin/agents", new
        {
            name = $"Fixture {authMode} agent",
            description = "Offline security fixture agent",
            owner = "tests",
            clientType = "mcp-client",
            connectionId,
            policyId,
            allowedTools = tools,
            allowedTenants = new[] { tenantId },
            entraClientId,
        });
        var agentText = await agentResponse.Content.ReadAsStringAsync();
        Assert.True(agentResponse.StatusCode == HttpStatusCode.Created, agentText);
        using var agentDoc = JsonDocument.Parse(agentText);
        var root = agentDoc.RootElement;
        return (connectionId, policyId, root.GetProperty("agent").GetProperty("id").GetString()!, root.GetProperty("apiKey").GetString()!);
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

    private static async Task<HttpResponseMessage> PostMcpRawAsync(TestGatewayFactory factory, string bearer)
    {
        var http = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        return await http.SendAsync(request);
    }

    [Fact]
    public async Task Per_agent_user_list_is_enforced_for_obo_tokens()
    {
        const string assignedUser = "11111111-2222-4333-8444-555555555555";
        const string otherUser = "66666666-7777-4888-8999-aaaaaaaaaaaa";
        var f = CreateFixture();
        using var _ = f.Factory;
        try
        {
            var reg = await CreateGraphRegistrationAsync(f.Factory, TenantA, AuthenticationMode.OnBehalfOf, ["m365_user_profile"], TestGatewayFactory.TestClientId);
            using (var scope = f.Factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<M365Gateway.Infrastructure.Data.GatewayDbContext>();
                (await db.Agents.FindAsync(reg.AgentId))!.AllowedUserObjectIdsJson = JsonSerializer.Serialize(new[] { assignedUser });
                await db.SaveChangesAsync();
            }
            string Token(string objectId) => f.Authority.CreateToken(
                TenantA, TestGatewayFactory.TestAudience, TestGatewayFactory.TestClientId, objectId: objectId, scope: "access_as_user");

            using var refused = await PostMcpRawAsync(f.Factory, Token(otherUser));
            Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
            using (var scope = f.Factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<M365Gateway.Infrastructure.Data.GatewayDbContext>();
                Assert.Single(db.AuditEvents.Where(e => e.EventType == "auth.failure" && e.ReasonCode == "user_not_assigned").ToArray());
            }

            await using var client = await ConnectWithBearerAsync(f.Factory, Token(assignedUser));
            Assert.Single(await client.ListToolsAsync());
        }
        finally
        {
            f.Authority.Dispose();
        }
    }

    [Fact]
    public async Task Valid_obo_user_token_exchanges_server_side_and_returns_no_tokens()
    {
        var f = CreateFixture();
        using var _ = f.Factory;
        try
        {
            var reg = await CreateGraphRegistrationAsync(f.Factory, TenantA, AuthenticationMode.OnBehalfOf, ["m365_user_profile", "m365_get_site"], TestGatewayFactory.TestClientId);
            var userJwt = UserToken(f, TenantA);
            await using var client = await ConnectWithBearerAsync(f.Factory, userJwt);

            var visible = (await client.ListToolsAsync()).Select(t => t.Name).OrderBy(n => n).ToArray();
            Assert.Equal(["m365_get_site", "m365_user_profile"], visible!);

            var call = await CallAsync(client, "m365_user_profile");
            Assert.True(call.Envelope.Ok, call.Text);
            Assert.Equal(ToolResultStatuses.Completed, call.Envelope.Status);
            Assert.Equal("microsoft-graph-fixture", call.Envelope.Meta.DataSource);
            Assert.False(call.Envelope.Meta.IsSynthetic);
            Assert.Equal("OBO Fixture User", call.Envelope.Data?.GetProperty("displayName").GetString());
            Assert.Equal("user-obo-1", call.Envelope.Data?.GetProperty("id").GetString());
            Assert.Equal(1, f.Obo.Calls);
            Assert.Equal(userJwt, f.Obo.LastAssertion);
            Assert.Equal(reg.ConnectionId, f.Obo.LastConnectionId);
            Assert.Contains("User.Read", f.Obo.LastPermissions);
            Assert.Equal(0, f.App.Calls);
            Assert.Equal(1, f.Graph.Calls);
            Assert.Equal("user-obo-1", f.Graph.LastIdentity?.UserObjectId);
            Assert.Equal(TenantA, f.Graph.LastIdentity?.TenantId);
            Assert.Equal(AuthenticationMode.OnBehalfOf, f.Graph.LastIdentity?.AuthenticationMode);
            Assert.Equal(["User.Read"], f.Graph.LastCredential!.GrantedScopes.OrderBy(s => s).ToArray());

            Assert.DoesNotContain(userJwt, call.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("obo-fixture-access-token-never-returned", call.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("obo-fixture-access-token-never-returned", call.Envelope.ToString(), StringComparison.Ordinal);
            using var admin = f.Factory.CreateAdminClient();
            using var auditResponse = await admin.GetAsync("/api/admin/audit?limit=100");
            var auditText = await auditResponse.Content.ReadAsStringAsync();
            Assert.DoesNotContain(userJwt, auditText, StringComparison.Ordinal);
            Assert.DoesNotContain("obo-fixture-access-token-never-returned", auditText, StringComparison.Ordinal);
            using var verifyDoc = JsonDocument.Parse(await (await admin.GetAsync("/api/admin/audit/verify")).Content.ReadAsStringAsync());
            Assert.True(verifyDoc.RootElement.GetProperty("valid").GetBoolean());
        }
        finally
        {
            f.Authority.Dispose();
        }
    }

    [Fact]
    public async Task Entra_group_rule_admits_members_and_fails_closed_for_other_and_unknown_groups()
    {
        const string engineering = "11111111-1111-1111-1111-111111111111";
        const string finance = "22222222-2222-2222-2222-222222222222";
        var f = CreateFixture();
        using var _ = f.Factory;
        try
        {
            var reg = await CreateGraphRegistrationAsync(f.Factory, TenantA, AuthenticationMode.OnBehalfOf, ["m365_user_profile"], TestGatewayFactory.TestClientId);
            using (var scope = f.Factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<M365Gateway.Infrastructure.Data.GatewayDbContext>();
                var policy = await db.Policies.FindAsync(reg.PolicyId);
                policy!.DocumentJson = JsonSerializer.Serialize(new
                {
                    schemaVersion = 3,
                    description = "Group-targeted fixture policy",
                    allowedTools = new[] { "m365_user_profile" },
                    deniedTools = Array.Empty<string>(),
                    allowedTenants = new[] { TenantA },
                    allowedAuthModes = new[] { "OnBehalfOf" },
                    rules = new[]
                    {
                        new { id = "allow-engineering-reads", effect = "allow", tools = new[] { "m365_user_profile" }, operations = new[] { "read" }, groups = new[] { engineering } },
                    },
                    rateLimits = new Dictionary<string, int> { ["read"] = 60, ["search"] = 30, ["write"] = 5 },
                    approvalTtlMinutes = 15,
                }, JsonOptions);
                await db.SaveChangesAsync();
            }

            string Token(string[]? groups) => f.Authority.CreateToken(
                TenantA,
                TestGatewayFactory.TestAudience,
                TestGatewayFactory.TestClientId,
                objectId: "user-obo-1",
                scope: "access_as_user",
                extraClaims: groups is null ? null : new Dictionary<string, object> { ["groups"] = groups });

            await using (var member = await ConnectWithBearerAsync(f.Factory, Token([engineering])))
            {
                var allowed = await CallAsync(member, "m365_user_profile");
                Assert.True(allowed.Envelope.Ok, allowed.Text);
            }

            await using (var other = await ConnectWithBearerAsync(f.Factory, Token([finance])))
            {
                var denied = await CallAsync(other, "m365_user_profile");
                Assert.False(denied.Envelope.Ok);
                Assert.Equal("policy_denied", denied.Envelope.Error?.Code);
                Assert.Equal("no_matching_allow_rule", denied.Envelope.Error?.Details?["reasonCode"]);
            }

            await using (var unknown = await ConnectWithBearerAsync(f.Factory, Token(null)))
            {
                var denied = await CallAsync(unknown, "m365_user_profile");
                Assert.False(denied.Envelope.Ok);
                Assert.Equal("policy_denied", denied.Envelope.Error?.Code);
                Assert.Equal("no_matching_allow_rule", denied.Envelope.Error?.Details?["reasonCode"]);
            }

            // The administrator simulator takes groups as an input. Without them the groups are unknown and the call is refused.
            using var admin = f.Factory.CreateAdminClient();
            async Task<bool> SimulateAsync(string[]? groups)
            {
                using var response = await admin.PostAsJsonAsync("/api/admin/policies/simulate", new
                {
                    agentId = reg.AgentId,
                    tool = "m365_user_profile",
                    userObjectId = "user-obo-1",
                    tenantId = TenantA,
                    groups,
                });
                var text = await response.Content.ReadAsStringAsync();
                Assert.True(response.IsSuccessStatusCode, text);
                using var document = JsonDocument.Parse(text);
                return document.RootElement.GetProperty("allowed").GetBoolean();
            }
            Assert.True(await SimulateAsync([engineering]));
            Assert.False(await SimulateAsync([finance]));
            Assert.False(await SimulateAsync(null));
        }
        finally
        {
            f.Authority.Dispose();
        }
    }

    [Fact]
    public async Task Invalid_audience_signature_expiry_and_unregistered_tenant_tokens_are_rejected_at_mcp_ingress()
    {
        var f = CreateFixture();
        using var _ = f.Factory;
        try
        {
            await CreateGraphRegistrationAsync(f.Factory, TenantA, AuthenticationMode.OnBehalfOf, ["m365_user_profile"], TestGatewayFactory.TestClientId);

            using var attacker = new RSAKey();
            var tokens = new Dictionary<string, string>
            {
                ["wrong_audience"] = UserToken(f, TenantA, audience: "api://some-other-api"),
                ["forged_signature"] = UserToken(f, TenantA, attackerKey: attacker),
                ["expired"] = UserToken(f, TenantA, notBefore: DateTimeOffset.UtcNow.AddHours(-3), expires: DateTimeOffset.UtcNow.AddMinutes(-5)),
                ["unregistered_tenant"] = UserToken(f, TenantC),
                ["wrong_client"] = UserToken(f, TenantA, clientId: "dddddddd-dddd-4ddd-8ddd-dddddddddddd"),
                ["wrong_scope"] = UserToken(f, TenantA, scope: "SomeOtherScope"),
                ["unsigned"] = TestSigningAuthority.CreateUnsignedToken(TenantA, TestGatewayFactory.TestAudience, TestGatewayFactory.TestClientId),
            };

            foreach (var (name, token) in tokens)
            {
                using var response = await PostMcpRawAsync(f.Factory, token);
                // AGW-AUTH-003: a validly signed token that lacks the gateway scope is an insufficient-scope refusal (403),
                // not an invalid token. Every other case stays a 401.
                var expected = name == "wrong_scope" ? HttpStatusCode.Forbidden : HttpStatusCode.Unauthorized;
                Assert.True(response.StatusCode == expected, $"{name} expected {(int)expected} but got {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
                if (name == "wrong_scope")
                {
                    Assert.StartsWith("Bearer error=\"insufficient_scope\"", response.Headers.WwwAuthenticate.ToString(), StringComparison.Ordinal);
                }
                var body = await response.Content.ReadAsStringAsync();
                Assert.DoesNotContain(token, body, StringComparison.Ordinal);
            }

            // A valid signed token for the registered tenant and client passes authentication and
            // reaches MCP protocol validation (our intentionally empty JSON body is rejected as 406/400).
            using var valid = await PostMcpRawAsync(f.Factory, UserToken(f, TenantA));
            Assert.NotEqual(HttpStatusCode.Unauthorized, valid.StatusCode);
            Assert.NotEqual(HttpStatusCode.Forbidden, valid.StatusCode);
            Assert.Equal(0, f.Obo.Calls);
            Assert.Equal(0, f.App.Calls);
            Assert.Equal(0, f.Graph.Calls);
        }
        finally
        {
            f.Authority.Dispose();
        }
    }

    [Fact]
    public async Task Failed_obo_exchange_fails_closed_without_application_fallback_and_agent_key_cannot_downgrade_obo()
    {
        var f = CreateFixture();
        using var _ = f.Factory;
        try
        {
            var reg = await CreateGraphRegistrationAsync(f.Factory, TenantA, AuthenticationMode.OnBehalfOf, ["m365_user_profile"], TestGatewayFactory.TestClientId);
            f.Obo.Responder = (_, _, _) => RecordingOnBehalfOfTokenProvider.Fail("consent_required", "Additional consent is required.");

            await using (var client = await ConnectWithBearerAsync(f.Factory, UserToken(f, TenantA)))
            {
                var call = await CallAsync(client, "m365_user_profile");
                Assert.True(call.Raw.IsError);
                Assert.Equal(ToolResultStatuses.PermissionDenied, call.Envelope.Status);
                Assert.Equal("consent_required", call.Envelope.Error?.Code);
                Assert.Equal(0, f.App.Calls);
                Assert.Equal(0, f.Graph.Calls);
            }

            using var agentKeyResponse = await PostMcpRawAsync(f.Factory, reg.ApiKey);
            Assert.Equal(HttpStatusCode.Unauthorized, agentKeyResponse.StatusCode);
            Assert.Equal(0, f.App.Calls);
            Assert.Equal(0, f.Graph.Calls);
        }
        finally
        {
            f.Authority.Dispose();
        }
    }

    [Fact]
    public async Task Application_mode_requires_explicit_config_and_rejects_user_tokens()
    {
        var f = CreateFixture();
        using var _ = f.Factory;
        try
        {
            var reg = await CreateGraphRegistrationAsync(f.Factory, TenantA, AuthenticationMode.Application, ["m365_list_sites"], TestGatewayFactory.TestClientId);

            await using (var agentKeyClient = await ConnectWithBearerAsync(f.Factory, reg.ApiKey))
            {
                var sites = await CallAsync(agentKeyClient, "m365_list_sites", new { query = "finance", top = 5 });
                Assert.True(sites.Envelope.Ok, sites.Text);
                Assert.Equal(ToolResultStatuses.Completed, sites.Envelope.Status);
                Assert.Equal("microsoft-graph-fixture", sites.Envelope.Meta.DataSource);
                Assert.Equal("Fixture Site", sites.Envelope.Data?.GetProperty("sites")[0].GetProperty("displayName").GetString());
                Assert.Equal(1, f.App.Calls);
                Assert.Equal(0, f.Obo.Calls);
                Assert.Equal(1, f.Graph.Calls);
                Assert.Equal(AuthenticationMode.Application, f.Graph.LastIdentity?.AuthenticationMode);
                Assert.Equal("application:" + reg.ConnectionId, f.Graph.LastIdentity?.UserObjectId);
                Assert.Equal(["Sites.Read.All"], f.Graph.LastCredential!.GrantedRoles.OrderBy(p => p).ToArray());
                Assert.Equal(0, f.Obo.Calls);
            }

            // A user access token whose azp matches an application-mode agent must not be silently
            // upgraded into application identity or accepted by OBO mapping.
            using var userTokenResponse = await PostMcpRawAsync(f.Factory, UserToken(f, TenantA));
            Assert.Equal(HttpStatusCode.Unauthorized, userTokenResponse.StatusCode);

            // Missing effective application permission fails before the provider is called.
            f.App.Responder = (_, _) => RecordingApplicationTokenProvider.Success([]);
            var before = f.Graph.Calls;
            await using var secondClient = await ConnectWithBearerAsync(f.Factory, reg.ApiKey);
            var denied = await CallAsync(secondClient, "m365_list_sites", new { query = "finance" });
            Assert.Equal(ToolResultStatuses.PermissionDenied, denied.Envelope.Status);
            Assert.Equal("insufficient_application_permissions", denied.Envelope.Error?.Code);
            Assert.Equal(before, f.Graph.Calls);
        }
        finally
        {
            f.Authority.Dispose();
        }
    }

    [Fact]
    public async Task Graph_results_declare_untrusted_tenant_content_in_text_and_structured_content()
    {
        var f = CreateFixture();
        using var _ = f.Factory;
        try
        {
            var reg = await CreateGraphRegistrationAsync(f.Factory, TenantA, AuthenticationMode.Application, ["m365_list_sites"], TestGatewayFactory.TestClientId);
            await using var client = await ConnectWithBearerAsync(f.Factory, reg.ApiKey);

            var sites = await CallAsync(client, "m365_list_sites", new { query = "finance", top = 5 });

            Assert.True(sites.Envelope.Ok, sites.Text);
            Assert.Equal("microsoft-graph-fixture", sites.Envelope.Meta.DataSource);
            Assert.Equal(ToolContentTrust.UntrustedTenantContent, sites.Envelope.Meta.ContentTrust);
            using var text = JsonDocument.Parse(sites.Text);
            AssertContentTrustJson(text.RootElement.GetProperty("meta"), "untrusted", "tenant-content");
            Assert.True(sites.Raw.StructuredContent.HasValue);
            AssertContentTrustJson(sites.Raw.StructuredContent.Value.GetProperty("meta"), "untrusted", "tenant-content");
        }
        finally
        {
            f.Authority.Dispose();
        }
    }

    [Fact]
    public async Task Graph_write_approval_result_declares_service_metadata_content_trust_without_calling_the_provider()
    {
        var f = CreateFixture();
        using var _ = f.Factory;
        try
        {
            await CreateGraphRegistrationAsync(f.Factory, TenantA, AuthenticationMode.OnBehalfOf, ["m365_send_email"], TestGatewayFactory.TestClientId);
            await using var client = await ConnectWithBearerAsync(f.Factory, UserToken(f, TenantA));

            var call = await CallAsync(client, "m365_send_email", new
            {
                to = new[] { "alex.wilber@contoso.example" },
                subject = "Untrusted marking check",
                body_text = "Synthetic message for an approval check.",
            });

            Assert.Equal(ToolResultStatuses.ApprovalRequired, call.Envelope.Status);
            Assert.Equal(ToolContentTrust.StructuredServiceMetadata, call.Envelope.Meta.ContentTrust);
            Assert.Equal(0, f.Graph.Calls);
            using var text = JsonDocument.Parse(call.Text);
            AssertContentTrustJson(text.RootElement.GetProperty("meta"), "structured", "service-metadata");
            Assert.True(call.Raw.StructuredContent.HasValue);
            AssertContentTrustJson(call.Raw.StructuredContent.Value.GetProperty("meta"), "structured", "service-metadata");
        }
        finally
        {
            f.Authority.Dispose();
        }
    }

    private static void AssertContentTrustJson(JsonElement meta, string level, string source)
    {
        var trust = meta.GetProperty("contentTrust");
        Assert.Equal(level, trust.GetProperty("level").GetString());
        Assert.Equal(source, trust.GetProperty("source").GetString());
    }

    [Fact]
    public async Task Approved_write_with_invalid_provider_output_is_indeterminate_and_is_not_retried_automatically()
    {
        var f = CreateFixture();
        using var _ = f.Factory;
        try
        {
            f.Graph.ReturnInvalidWriteOutput = true;
            await CreateGraphRegistrationAsync(f.Factory, TenantA, AuthenticationMode.OnBehalfOf, ["m365_send_email"], TestGatewayFactory.TestClientId);
            var userJwt = UserToken(f, TenantA);
            await using var client = await ConnectWithBearerAsync(f.Factory, userJwt);
            var payload = new
            {
                to = new[] { "fixture.recipient@contoso.example" },
                subject = "Synthetic invalid-output fixture",
                body_text = "This synthetic write is used to verify indeterminate bookkeeping only.",
            };

            var first = await CallAsync(client, "m365_send_email", payload);
            Assert.Equal(ToolResultStatuses.ApprovalRequired, first.Envelope.Status);
            var approvalId = Assert.IsType<string>(first.Envelope.Approval?.ApprovalId);
            using var admin = f.Factory.CreateAdminClient();
            using var approve = await admin.PostAsJsonAsync($"/api/admin/approvals/{approvalId}/approve", new { comment = "Reviewed for indeterminate-output fixture test." });
            Assert.Equal(HttpStatusCode.OK, approve.StatusCode);

            var retry = await CallAsync(client, "m365_send_email", payload);
            Assert.True(retry.Raw.IsError);
            Assert.Equal(ToolResultStatuses.Indeterminate, retry.Envelope.Status);
            Assert.Equal("invalid_provider_response", retry.Envelope.Error?.Code);
            Assert.Contains("may have completed", retry.Envelope.Error?.Message);
            Assert.Equal(1, f.Graph.Calls);
            Assert.Equal(0, f.App.Calls);

            var detailText = await admin.GetStringAsync($"/api/admin/approvals/{approvalId}");
            using var detail = JsonDocument.Parse(detailText);
            Assert.Equal("indeterminate", detail.RootElement.GetProperty("approval").GetProperty("status").GetString());
            Assert.Equal("invalid_provider_response", detail.RootElement.GetProperty("approval").GetProperty("failureCode").GetString());

            // Replaying the same request cannot reuse the indeterminate approval; it waits for a fresh human decision.
            var replay = await CallAsync(client, "m365_send_email", payload);
            Assert.Equal(ToolResultStatuses.ApprovalRequired, replay.Envelope.Status);
            Assert.NotEqual(approvalId, replay.Envelope.Approval?.ApprovalId);
            Assert.Equal(1, f.Graph.Calls);
        }
        finally
        {
            f.Authority.Dispose();
        }
    }

    [Fact]
    public async Task Approved_write_executes_exactly_once_and_replay_requires_a_new_human_decision()
    {
        var f = CreateFixture();
        using var _ = f.Factory;
        try
        {
            await CreateGraphRegistrationAsync(f.Factory, TenantA, AuthenticationMode.OnBehalfOf, ["m365_send_email"], TestGatewayFactory.TestClientId);
            await using var client = await ConnectWithBearerAsync(f.Factory, UserToken(f, TenantA));
            var payload = new
            {
                to = new[] { "fixture.recipient@contoso.example" },
                subject = "Synthetic valid-output fixture",
                body_text = "This synthetic write verifies one-time execution and replay does not reach the provider.",
            };

            var first = await CallAsync(client, "m365_send_email", payload);
            Assert.Equal(ToolResultStatuses.ApprovalRequired, first.Envelope.Status);
            var approvalId = Assert.IsType<string>(first.Envelope.Approval?.ApprovalId);
            Assert.Equal(0, f.Graph.Calls);
            using var admin = f.Factory.CreateAdminClient();
            using var approve = await admin.PostAsJsonAsync($"/api/admin/approvals/{approvalId}/approve", new { comment = "Approved for the exact synthetic fixture." });
            Assert.Equal(HttpStatusCode.OK, approve.StatusCode);

            var retry = await CallAsync(client, "m365_send_email", payload);
            Assert.True(retry.Envelope.Ok, retry.Text);
            Assert.Equal(ToolResultStatuses.Completed, retry.Envelope.Status);
            Assert.True(retry.Envelope.Data?.GetProperty("accepted").GetBoolean());
            Assert.Equal("fixture-message-1", retry.Envelope.Data?.GetProperty("messageId").GetString());
            Assert.Equal("microsoft-graph-fixture", retry.Envelope.Meta.DataSource);
            Assert.Equal(1, f.Graph.Calls);
            Assert.Equal(1, f.Obo.Calls);
            Assert.Equal(0, f.App.Calls);
            Assert.Equal("user-obo-1", f.Graph.LastIdentity?.UserObjectId);
            Assert.Equal(AuthenticationMode.OnBehalfOf, f.Graph.LastIdentity?.AuthenticationMode);
            Assert.Equal("m365_send_email", f.Graph.LastOperation);

            using var detail = JsonDocument.Parse(await admin.GetStringAsync($"/api/admin/approvals/{approvalId}"));
            Assert.Equal("completed", detail.RootElement.GetProperty("approval").GetProperty("status").GetString());
            Assert.Null(detail.RootElement.GetProperty("approval").GetProperty("failureCode").GetString());
            var replay = await CallAsync(client, "m365_send_email", payload);
            Assert.Equal(ToolResultStatuses.ApprovalRequired, replay.Envelope.Status);
            var newApprovalId = Assert.IsType<string>(replay.Envelope.Approval?.ApprovalId);
            Assert.NotEqual(approvalId, newApprovalId);
            Assert.Equal(1, f.Graph.Calls);
            var verify = JsonDocument.Parse(await admin.GetStringAsync("/api/admin/audit/verify"));
            Assert.True(verify.RootElement.GetProperty("valid").GetBoolean());
        }
        finally
        {
            f.Authority.Dispose();
        }
    }

    [Fact]
    public async Task Freeze_committed_while_the_exchange_is_in_flight_stops_an_approved_write_before_its_approval_is_consumed()
    {
        var f = CreateFixture();
        using var _ = f.Factory;
        try
        {
            await CreateGraphRegistrationAsync(f.Factory, TenantA, AuthenticationMode.OnBehalfOf, ["m365_send_email"], TestGatewayFactory.TestClientId);
            await using var client = await ConnectWithBearerAsync(f.Factory, UserToken(f, TenantA));
            var payload = new
            {
                to = new[] { "fixture.recipient@contoso.example" },
                subject = "Synthetic pre-consume control fixture",
                body_text = "This synthetic write verifies a freeze during token acquisition refuses an approved write.",
            };
            var first = await CallAsync(client, "m365_send_email", payload);
            var approvalId = Assert.IsType<string>(first.Envelope.Approval?.ApprovalId);
            using var admin = f.Factory.CreateAdminClient();
            using var approve = await admin.PostAsJsonAsync($"/api/admin/approvals/{approvalId}/approve", new { comment = "Approved for the pre-consume control fixture." });
            Assert.Equal(HttpStatusCode.OK, approve.StatusCode);

            // The freeze is committed through the same registry an administrator uses, after the pre-policy
            // control check and while the OBO exchange is in flight (step 8), before the approval is consumed (step 9).
            var freezeCommitted = false;
            f.Obo.Responder = (_, _, permissions) =>
            {
                using var scope = f.Factory.Services.CreateScope();
                var registry = scope.ServiceProvider.GetRequiredService<RegistryService>();
                var result = registry.UpdateGatewayControlsAsync(new GatewayControlsDraft(true, false, [], 0), "fixture-admin", CancellationToken.None)
                    .GetAwaiter().GetResult();
                freezeCommitted = result.Success;
                return RecordingOnBehalfOfTokenProvider.Success(permissions);
            };

            var refused = await CallAsync(client, "m365_send_email", payload);
            Assert.True(freezeCommitted);
            Assert.False(refused.Envelope.Ok);
            Assert.Equal("gateway_frozen", refused.Envelope.Error?.Code);
            Assert.Equal(0, f.Graph.Calls);

            // The refused write did not consume its approval.
            using (var detail = JsonDocument.Parse(await admin.GetStringAsync($"/api/admin/approvals/{approvalId}")))
            {
                Assert.Equal("approved", detail.RootElement.GetProperty("approval").GetProperty("status").GetString());
            }

            // Lifting the freeze lets the same approval run exactly once.
            f.Obo.Responder = null;
            using (var scope = f.Factory.Services.CreateScope())
            {
                var registry = scope.ServiceProvider.GetRequiredService<RegistryService>();
                var lifted = await registry.UpdateGatewayControlsAsync(new GatewayControlsDraft(false, false, [], 1), "fixture-admin", CancellationToken.None);
                Assert.True(lifted.Success, lifted.ErrorCode);
            }
            var retry = await CallAsync(client, "m365_send_email", payload);
            Assert.True(retry.Envelope.Ok, retry.Text);
            Assert.Equal(1, f.Graph.Calls);
        }
        finally
        {
            f.Authority.Dispose();
        }
    }

    [Fact]
    public async Task Cancelled_in_flight_approved_write_is_marked_indeterminate_even_after_client_disconnect()
    {
        var f = CreateFixture();
        using var _ = f.Factory;
        try
        {
            await CreateGraphRegistrationAsync(f.Factory, TenantA, AuthenticationMode.OnBehalfOf, ["m365_send_email"], TestGatewayFactory.TestClientId);
            await using var client = await ConnectWithBearerAsync(f.Factory, UserToken(f, TenantA));
            var payload = new
            {
                to = new[] { "fixture.recipient@contoso.example" },
                subject = "Synthetic cancelled write",
                body_text = "The fixture blocks until the client disconnects so indeterminate bookkeeping can be asserted.",
            };
            var first = await CallAsync(client, "m365_send_email", payload);
            var approvalId = Assert.IsType<string>(first.Envelope.Approval?.ApprovalId);
            using var admin = f.Factory.CreateAdminClient();
            using var approve = await admin.PostAsJsonAsync($"/api/admin/approvals/{approvalId}/approve", new { comment = "Approved then cancelled in flight for fixture test." });
            Assert.Equal(HttpStatusCode.OK, approve.StatusCode);

            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            f.Graph.BeforeExecute = async cancellationToken =>
            {
                started.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            };
            var callArgs = JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(payload, JsonOptions), JsonOptions);
            using var requestCts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var inFlight = client.CallToolAsync("m365_send_email", callArgs, cancellationToken: requestCts.Token);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(1, f.Graph.Calls);

            // Disconnect/cancel the caller while the provider is executing the approved write.
            await requestCts.CancelAsync();
            try { await inFlight; } catch (Exception ex) when (ex is OperationCanceledException or IOException or HttpRequestException or ModelContextProtocol.McpException) { }

            var deadline = DateTime.UtcNow.AddSeconds(15);
            string? status = null;
            string? failureCode = null;
            while (DateTime.UtcNow < deadline)
            {
                using var detail = JsonDocument.Parse(await admin.GetStringAsync($"/api/admin/approvals/{approvalId}"));
                status = detail.RootElement.GetProperty("approval").GetProperty("status").GetString();
                failureCode = detail.RootElement.GetProperty("approval").GetProperty("failureCode").GetString();
                if (status == "indeterminate") break;
                await Task.Delay(50);
            }
            Assert.Equal("indeterminate", status);
            Assert.Equal("cancelled", failureCode);
            Assert.Equal(1, f.Graph.Calls);

            using var audit = JsonDocument.Parse(await admin.GetStringAsync("/api/admin/audit?tool=m365_send_email&limit=100"));
            Assert.Contains(audit.RootElement.GetProperty("items").EnumerateArray(), item =>
                item.GetProperty("eventType").GetString() == "approval.execution_failed" &&
                item.GetProperty("outcome").GetString() == "indeterminate" &&
                item.GetProperty("approvalId").GetString() == approvalId);
            using var verify = JsonDocument.Parse(await admin.GetStringAsync("/api/admin/audit/verify"));
            Assert.True(verify.RootElement.GetProperty("valid").GetBoolean());
        }
        finally
        {
            f.Authority.Dispose();
        }
    }
}
