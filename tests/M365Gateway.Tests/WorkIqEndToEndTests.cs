using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Security;
using M365Gateway.Infrastructure.Tools;
using M365Gateway.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// AGW-WIQ-001 through the real MCP endpoint, with Entra user tokens from a test signing authority. Offline:
/// the on-behalf-of exchange is replaced by a recorder, so the tests can show that no Work IQ token is requested before the
/// gate that comes first has passed. A Work IQ agent is never reachable with an API key, and an Entra client that is
/// registered for both a Graph agent and a Work IQ agent is refused rather than routed to either one.
/// </summary>
[Trait("Category", "Security")]
public sealed class WorkIqEndToEndTests
{
    private const string TenantA = "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa";
    private const string GatewayClient = "bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb";
    private const string Ask = "m365_workiq_ask";
    private const string Retrieve = "m365_workiq_retrieve";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>Records every exchange request. It never returns a token, so a test that reaches it fails visibly.</summary>
    private sealed class RecordingWorkIqExchange : IWorkIqOnBehalfOfTokenProvider
    {
        public List<string> ConnectionIds { get; } = [];

        public Task<TokenAcquisitionResult> ExchangeAsync(string connectionId, string incomingUserAssertion, CancellationToken cancellationToken)
        {
            ConnectionIds.Add(connectionId);
            return Task.FromResult(new TokenAcquisitionResult(false, null, "test_exchange_not_expected", "The test exchange does not issue tokens."));
        }
    }

    [Fact]
    public async Task While_the_flag_is_off_the_work_iq_tools_are_not_listed_and_a_call_is_refused_before_any_exchange()
    {
        var exchange = new RecordingWorkIqExchange();
        using var factory = CreateFactory(exchange, extraConfig: null);
        using var admin = factory.CreateAdminClient();
        var connectionId = await CreateWorkIqConnectionAsync(factory);
        var policyId = await CreatePolicyAsync(admin, "WorkIqDelegated", [Ask, Retrieve]);
        await CreateAgentAsync(admin, connectionId, policyId, [Ask, Retrieve], TestGatewayFactory.TestClientId);
        var token = UserToken(factory, "user-wiq-off");

        await using var client = await ConnectWithBearerAsync(factory, token);

        Assert.Empty(await client.ListToolsAsync());
        var result = await CallAsync(client, Ask, new { question = "What is on my calendar today?" });
        Assert.Equal("denied", result.GetProperty("status").GetString());
        Assert.Equal("workiq_disabled", result.GetProperty("error").GetProperty("details").GetProperty("reasonCode").GetString());
        Assert.Empty(exchange.ConnectionIds);
    }

    [Fact]
    public async Task With_the_parent_flag_on_ask_waits_for_human_approval_and_no_work_iq_token_is_requested_before_it()
    {
        var exchange = new RecordingWorkIqExchange();
        using var factory = CreateFactory(exchange, new Dictionary<string, string?> { ["Gateway:WorkIq:Enabled"] = "true" });
        using var admin = factory.CreateAdminClient();
        var connectionId = await CreateWorkIqConnectionAsync(factory);
        var policyId = await CreatePolicyAsync(admin, "WorkIqDelegated", [Ask, Retrieve]);
        await CreateAgentAsync(admin, connectionId, policyId, [Ask, Retrieve], TestGatewayFactory.TestClientId);
        var token = UserToken(factory, "user-wiq-on");

        await using var client = await ConnectWithBearerAsync(factory, token);

        Assert.Equal(new[] { Ask }, (await client.ListToolsAsync()).Select(t => t.Name).ToArray());
        var result = await CallAsync(client, Ask, new { question = "Summarise my week." });
        Assert.Equal("approval_required", result.GetProperty("status").GetString());
        Assert.Equal("pending", result.GetProperty("approval").GetProperty("status").GetString());
        Assert.Empty(exchange.ConnectionIds);
    }

    [Fact]
    public async Task One_entra_client_cannot_be_bound_to_both_a_graph_agent_and_a_work_iq_agent()
    {
        var exchange = new RecordingWorkIqExchange();
        using var factory = CreateFactory(exchange, new Dictionary<string, string?> { ["Gateway:WorkIq:Enabled"] = "true" });
        using var admin = factory.CreateAdminClient();
        var graphConnectionId = await CreateGraphConnectionAsync(admin, "Graph OBO for binding test");
        var graphPolicy = await CreatePolicyAsync(admin, "OnBehalfOf", ["m365_user_profile"]);
        await CreateAgentAsync(admin, graphConnectionId, graphPolicy, ["m365_user_profile"], TestGatewayFactory.TestClientId);
        var workIqConnection = await CreateWorkIqConnectionAsync(factory);
        var workIqPolicy = await CreatePolicyAsync(admin, "WorkIqDelegated", [Ask]);

        // The admin API refuses a second agent for the same Entra client, whatever its provider.
        using (var refused = await admin.PostAsJsonAsync("/api/admin/agents", new
        {
            name = "Work IQ agent sharing the Graph client",
            description = "Offline binding fixture",
            owner = "tests",
            clientType = "mcp-client",
            connectionId = workIqConnection,
            policyId = workIqPolicy,
            allowedTools = new[] { Ask },
            allowedTenants = new[] { TenantA },
            entraClientId = TestGatewayFactory.TestClientId,
        }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        }

        // The database enforces the same rule. A direct write of a shared client is refused by the unique index.
        var (workIqAgent, _) = await CreateAgentAsync(admin, workIqConnection, workIqPolicy, [Ask], "cccccccc-cccc-4ccc-8ccc-cccccccccccc");
        using (var seedScope = factory.Services.CreateScope())
        {
            var seedDb = seedScope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            (await seedDb.Agents.FindAsync(workIqAgent))!.EntraClientId = TestGatewayFactory.TestClientId;
            await Assert.ThrowsAnyAsync<DbUpdateException>(() => seedDb.SaveChangesAsync());
        }

        // The Graph client still reaches its own Graph agent, and sees only its own tools.
        await using var client = await ConnectWithBearerAsync(factory, UserToken(factory, "user-graph-binding"));
        Assert.Equal(new[] { "m365_user_profile" }, (await client.ListToolsAsync()).Select(t => t.Name).ToArray());
    }

    [Fact]
    public async Task A_tenant_known_only_through_a_work_iq_connection_grants_no_gateway_role()
    {
        var exchange = new RecordingWorkIqExchange();
        using var factory = CreateFactory(exchange, extraConfig: null);
        await CreateWorkIqConnectionAsync(factory);

        // The Work IQ connection makes its tenant valid for sign-in, so its users can reach a Work IQ agent. It must not make the
        // tenant an administrator tenant: an administrator token from that tenant is refused, not granted.
        var adminToken = _authority.Value.CreateToken(TenantA, TestGatewayFactory.TestAudience, TestGatewayFactory.TestClientId,
            objectId: "work-iq-admin", roles: [GatewayRoles.Administrator]);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/admin/agents");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
        using var client = factory.CreateClient();
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        Assert.Equal(1, await db.AuditEvents.AsNoTracking()
            .CountAsync(entry => entry.EventType == "auth.failure" && entry.ReasonCode == "role_tenant_not_allowed"));
        Assert.Empty(exchange.ConnectionIds);
    }

    [Fact]
    public async Task An_api_key_is_never_accepted_for_a_work_iq_connection()
    {
        using var factory = CreateFactory(new RecordingWorkIqExchange(), extraConfig: null);
        using var admin = factory.CreateAdminClient();
        var connectionId = await CreateWorkIqConnectionAsync(factory);
        var policyId = await CreatePolicyAsync(admin, "WorkIqDelegated", [Ask]);
        var (_, apiKey) = await CreateAgentAsync(admin, connectionId, policyId, [Ask], TestGatewayFactory.TestClientId);

        using var response = await PostMcpRawAsync(factory, apiKey);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private static TestGatewayFactory CreateFactory(RecordingWorkIqExchange exchange, IDictionary<string, string?>? extraConfig)
    {
        var configSource = new TestEntraConfigurationSource(_authority.Value);
        var factory = new TestGatewayFactory(services =>
        {
            services.RemoveAll<IEntraConfigurationSource>();
            services.AddSingleton<IEntraConfigurationSource>(configSource);
            services.RemoveAll<IWorkIqOnBehalfOfTokenProvider>();
            services.AddSingleton<IWorkIqOnBehalfOfTokenProvider>(exchange);
        }, extraConfig: extraConfig);
        // Tokens are minted with the wall clock, so the gateway clock must match it for their lifetime checks.
        factory.Clock.Set(DateTimeOffset.UtcNow);
        return factory;
    }

    private static readonly Lazy<TestSigningAuthority> _authority = new(() => new TestSigningAuthority());

    private static string UserToken(TestGatewayFactory factory, string objectId) =>
        _authority.Value.CreateToken(TenantA, TestGatewayFactory.TestAudience, TestGatewayFactory.TestClientId,
            objectId: objectId, scope: "access_as_user");

    private static async Task<string> CreateWorkIqConnectionAsync(TestGatewayFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var id = "conn_wiq_" + Guid.NewGuid().ToString("N")[..12];
        var now = DateTimeOffset.UtcNow;
        db.Connections.Add(new ConnectionEntity
        {
            Id = id,
            Name = "Work IQ test connection",
            Provider = "workiq",
            TenantId = TenantA,
            ClientId = GatewayClient,
            AuthenticationMode = AuthenticationMode.WorkIqDelegated,
            CreatedAt = now,
            UpdatedAt = now,
        });
        await db.SaveChangesAsync();
        return id;
    }

    private static async Task<string> CreateGraphConnectionAsync(HttpClient admin, string name)
    {
        using var response = await admin.PostAsJsonAsync("/api/admin/connections", new
        {
            name,
            description = "Offline test connection; no live tenant.",
            provider = "graph",
            tenantId = TenantA,
            tenantName = "Test tenant (fixture)",
            clientId = GatewayClient,
            authenticationMode = AuthenticationMode.OnBehalfOf.ToString(),
        });
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, text);
        return JsonDocument.Parse(text).RootElement.GetProperty("id").GetString()!;
    }

    private static async Task<string> CreatePolicyAsync(HttpClient admin, string authMode, string[] tools)
    {
        var document = new
        {
            schemaVersion = 1,
            description = "Work IQ fixture policy",
            allowedTools = tools,
            deniedTools = Array.Empty<string>(),
            allowedTenants = new[] { TenantA },
            allowedAuthModes = new[] { authMode },
            rules = new[]
            {
                new
                {
                    id = "allow-work-iq-fixture",
                    effect = "allow",
                    tools,
                    operations = new[] { "read", "write" },
                    authModes = Array.Empty<string>(),
                    riskLevels = new[] { "low", "medium", "high" },
                    dataSensitivities = new[] { "public", "internal", "confidential", "restricted" },
                    tenants = Array.Empty<string>(),
                    users = Array.Empty<string>(),
                    resourcePrefixes = Array.Empty<string>(),
                    timeWindowsUtc = Array.Empty<object>(),
                },
            },
            rateLimits = new Dictionary<string, int> { ["read"] = 60, ["search"] = 30, ["write"] = 5 },
            approvalTtlMinutes = 15,
        };
        using var response = await admin.PostAsJsonAsync("/api/admin/policies", new
        {
            name = $"wiq-{Guid.NewGuid():N}"[..24],
            description = "Offline Work IQ fixture policy",
            document,
            changeNote = "Created by Work IQ security fixture",
        });
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, text);
        return JsonDocument.Parse(text).RootElement.GetProperty("policy").GetProperty("id").GetString()!;
    }

    private static async Task<(string AgentId, string ApiKey)> CreateAgentAsync(HttpClient admin, string connectionId, string policyId, string[] tools, string entraClientId)
    {
        using var response = await admin.PostAsJsonAsync("/api/admin/agents", new
        {
            name = $"Work IQ fixture agent {Guid.NewGuid():N}"[..40],
            description = "Offline Work IQ security fixture agent",
            owner = "tests",
            clientType = "mcp-client",
            connectionId,
            policyId,
            allowedTools = tools,
            allowedTenants = new[] { TenantA },
            entraClientId,
        });
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, text);
        using var doc = JsonDocument.Parse(text);
        var agentId = doc.RootElement.GetProperty("agent").GetProperty("id").GetString()!;
        return (agentId, doc.RootElement.GetProperty("apiKey").GetString()!);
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

    private static async Task<JsonElement> CallAsync(McpClient client, string tool, object args)
    {
        var arguments = JsonSerializer.Deserialize<Dictionary<string, object?>>(JsonSerializer.Serialize(args, JsonOptions), JsonOptions);
        var raw = await client.CallToolAsync(tool, arguments);
        var text = string.Join("", raw.Content.OfType<TextContentBlock>().Select(c => c.Text));
        return JsonDocument.Parse(text).RootElement.Clone();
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
}
