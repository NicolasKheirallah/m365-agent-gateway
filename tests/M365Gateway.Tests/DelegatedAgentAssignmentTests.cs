using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using M365Gateway.Core.Auth;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Security;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// AGW-AUTH-007: Mode A sign-in and every use of an existing session are limited to users assigned to
/// the agent by Entra object ID (per-agent AllowedUserObjectIds). The global
/// Gateway:DelegatedOAuth:AllowedUserObjectIds list must also pass. An empty per-agent list keeps the
/// current behaviour.
/// </summary>
[Trait("Category", "Security")]
public sealed class DelegatedAgentAssignmentTests
{
    private const string TenantA = "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa";
    private const string GatewayClient = "bbbbbbbb-bbbb-4bbb-b8bb-bbbbbbbbbbbb";
    private const string UnassignedUser = "11111111-1111-4111-8111-111111111111";
    private const string OtherUser = "44444444-4444-4444-8444-444444444444";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private sealed record Fixture(TestGatewayFactory Factory, RecordingDelegatedOAuthClient OAuth, CapturingLoggerProvider Logs);

    private static Fixture CreateFixture(params string[] globalUserObjectIds)
    {
        var logs = new CapturingLoggerProvider();
        RecordingDelegatedOAuthClient? oauth = null;
        var config = new Dictionary<string, string?>
        {
            ["Gateway:Admin:AllowBootstrapKey"] = "true",
            ["Gateway:DelegatedOAuth:Enabled"] = "true",
            ["Gateway:DelegatedOAuth:RedirectUri"] = "http://127.0.0.1:5080/oauth/delegated/callback",
            ["Gateway:DelegatedOAuth:SessionTtlMinutes"] = "15",
            ["Gateway:DelegatedOAuth:AuthorizationRequestTtlMinutes"] = "10",
        };
        for (var i = 0; i < globalUserObjectIds.Length; i++)
        {
            config[$"Gateway:DelegatedOAuth:AllowedUserObjectIds:{i}"] = globalUserObjectIds[i];
        }
        var factory = new TestGatewayFactory(services =>
        {
            services.AddSingleton<ILoggerProvider>(logs);
            services.RemoveAll<IDelegatedOAuthClient>();
            services.AddSingleton<IDelegatedOAuthClient>(_ => oauth!);
        }, config);
        oauth = new RecordingDelegatedOAuthClient(factory.Clock);
        return new Fixture(factory, oauth, logs);
    }

    private static async Task<string> CreateDelegatedAgentAsync(TestGatewayFactory factory, string[]? allowedUserObjectIds = null)
    {
        var tools = new[] { "m365_user_profile" };
        using var admin = factory.CreateAdminClient();
        using var connectionResponse = await admin.PostAsJsonAsync("/api/admin/connections", new
        {
            name = $"Assignment {Guid.NewGuid():N}"[..28],
            description = "Offline Mode A assignment fixture; no live tenant.",
            provider = "graph",
            tenantId = TenantA,
            tenantName = "Assignment fixture tenant",
            clientId = GatewayClient,
            authenticationMode = "Delegated",
        });
        var connectionText = await connectionResponse.Content.ReadAsStringAsync();
        Assert.True(connectionResponse.StatusCode == HttpStatusCode.Created, connectionText);
        var connectionId = JsonDocument.Parse(connectionText).RootElement.GetProperty("id").GetString()!;

        var document = new
        {
            schemaVersion = 1,
            description = "Offline Mode A assignment fixture policy",
            allowedTools = tools,
            deniedTools = Array.Empty<string>(),
            allowedTenants = new[] { TenantA },
            allowedAuthModes = new[] { "Delegated" },
            rules = new object[]
            {
                new
                {
                    id = "allow-assignment-reads",
                    effect = "allow",
                    tools = new[] { "*" },
                    operations = new[] { "read" },
                    authModes = new[] { "Delegated" },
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
        };
        using var policyResponse = await admin.PostAsJsonAsync("/api/admin/policies", new
        {
            name = $"assign-{Guid.NewGuid():N}"[..20],
            description = "Offline Mode A assignment fixture policy",
            document,
            changeNote = "Created by Mode A assignment fixture",
        });
        var policyText = await policyResponse.Content.ReadAsStringAsync();
        Assert.True(policyResponse.StatusCode == HttpStatusCode.Created, policyText);
        var policyId = JsonDocument.Parse(policyText).RootElement.GetProperty("policy").GetProperty("id").GetString()!;

        using var agentResponse = await admin.PostAsJsonAsync("/api/admin/agents", new
        {
            name = $"Assignment agent {Guid.NewGuid():N}"[..26],
            description = "Offline Mode A assignment fixture agent",
            owner = "tests",
            clientType = "mcp-client",
            connectionId,
            policyId,
            allowedTools = tools,
            allowedTenants = new[] { TenantA },
            entraClientId = (string?)null,
            allowedUserObjectIds = allowedUserObjectIds ?? Array.Empty<string>(),
        });
        var agentText = await agentResponse.Content.ReadAsStringAsync();
        Assert.True(agentResponse.StatusCode == HttpStatusCode.Created, agentText);
        return JsonDocument.Parse(agentText).RootElement.GetProperty("agent").GetProperty("id").GetString()!;
    }

    /// <summary>Sends an update. Omitting the list leaves the stored assignments unchanged.</summary>
    private static async Task<HttpResponseMessage> UpdateAgentAsync(TestGatewayFactory factory, string agentId, string[]? allowedUserObjectIds)
    {
        using var admin = factory.CreateAdminClient();
        using var currentResponse = await admin.GetAsync($"/api/admin/agents/{agentId}");
        using var current = JsonDocument.Parse(await currentResponse.Content.ReadAsStringAsync());
        var view = current.RootElement;
        var payload = new Dictionary<string, object?>
        {
            ["name"] = view.GetProperty("name").GetString(),
            ["description"] = view.GetProperty("description").GetString(),
            ["owner"] = view.GetProperty("owner").GetString(),
            ["clientType"] = view.GetProperty("clientType").GetString(),
            ["policyId"] = view.GetProperty("policyId").GetString(),
            ["allowedTools"] = view.GetProperty("allowedTools").EnumerateArray().Select(e => e.GetString()).ToArray(),
            ["allowedTenants"] = view.GetProperty("allowedTenants").EnumerateArray().Select(e => e.GetString()).ToArray(),
            ["entraClientId"] = null,
            ["enhancedAudit"] = false,
        };
        if (allowedUserObjectIds is not null)
        {
            payload["allowedUserObjectIds"] = allowedUserObjectIds;
        }
        return await admin.PutAsJsonAsync($"/api/admin/agents/{agentId}", payload);
    }

    private static async Task<HttpResponseMessage> StartAndCallbackAsync(TestGatewayFactory factory, string agentId)
    {
        using var noRedirect = factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using var started = await noRedirect.GetAsync($"/oauth/delegated/authorize?agentId={Uri.EscapeDataString(agentId)}");
        Assert.Equal(HttpStatusCode.Redirect, started.StatusCode);
        var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(started.Headers.Location!.Query);
        var callback = factory.CreateClient();
        return await callback.PostAsync("/oauth/delegated/callback", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["state"] = query["state"].ToString(),
            ["code"] = "fixture-auth-code",
        }));
    }

    private static DelegatedExchangeResult Exchange(ConnectionEntity connection, IReadOnlyList<string> permissions, string objectId) => new()
    {
        Success = true,
        ProtectedTokenCache = RecordingDelegatedOAuthClient.FixtureProtectedCache,
        AccountId = "fixture-delegated-account.tenant",
        ObjectId = objectId,
        TenantId = connection.TenantId,
        UserPrincipalName = "delegated.user@contoso.example",
        DisplayName = "Delegated Fixture User",
        GrantedScopes = permissions.ToHashSet(StringComparer.OrdinalIgnoreCase),
    };

    private static async Task<int> SessionCountAsync(TestGatewayFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        return await db.DelegatedSessions.AsNoTracking().CountAsync();
    }

    private static async Task<JsonElement> AuditItemsAsync(TestGatewayFactory factory)
    {
        using var admin = factory.CreateAdminClient();
        using var audit = JsonDocument.Parse(await admin.GetStringAsync("/api/admin/audit?limit=500"));
        return audit.RootElement.GetProperty("items").Clone();
    }

    private static bool HasAuditEvent(JsonElement items, string eventType, string reasonCode) =>
        items.EnumerateArray().Any(e =>
            e.GetProperty("eventType").GetString() == eventType && e.GetProperty("reasonCode").GetString() == reasonCode);

    [Fact]
    public async Task Unassigned_user_cannot_create_a_delegated_session()
    {
        var f = CreateFixture();
        using var _ = f.Factory;
        var agentId = await CreateDelegatedAgentAsync(f.Factory, allowedUserObjectIds: [UnassignedUser]);
        f.OAuth.ExchangeResponder = (connection, permissions) => Exchange(connection, permissions, RecordingDelegatedOAuthClient.DefaultUserId);

        using var callback = await StartAndCallbackAsync(f.Factory, agentId);
        var html = await callback.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, callback.StatusCode);
        Assert.DoesNotContain("m365dlg_", html);
        Assert.Equal(0, await SessionCountAsync(f.Factory));
        Assert.True(HasAuditEvent(await AuditItemsAsync(f.Factory), "delegated.authorization_failed", "user_not_assigned"));
    }

    [Fact]
    public async Task User_listed_by_object_id_can_create_a_delegated_session()
    {
        var f = CreateFixture();
        using var _ = f.Factory;
        var agentId = await CreateDelegatedAgentAsync(f.Factory, allowedUserObjectIds: [RecordingDelegatedOAuthClient.DefaultUserId]);
        f.OAuth.ExchangeResponder = (connection, permissions) => Exchange(connection, permissions, RecordingDelegatedOAuthClient.DefaultUserId);

        using var callback = await StartAndCallbackAsync(f.Factory, agentId);

        Assert.Equal(HttpStatusCode.OK, callback.StatusCode);
        Assert.Contains("m365dlg_", await callback.Content.ReadAsStringAsync());
        Assert.Equal(1, await SessionCountAsync(f.Factory));
    }

    [Fact]
    public async Task Agent_without_a_per_agent_list_keeps_the_current_tenant_wide_behaviour()
    {
        var f = CreateFixture();
        using var _ = f.Factory;
        var agentId = await CreateDelegatedAgentAsync(f.Factory);
        f.OAuth.ExchangeResponder = (connection, permissions) => Exchange(connection, permissions, UnassignedUser);

        using var callback = await StartAndCallbackAsync(f.Factory, agentId);

        Assert.Equal(HttpStatusCode.OK, callback.StatusCode);
        Assert.Equal(1, await SessionCountAsync(f.Factory));
    }

    [Fact]
    public async Task Global_list_must_pass_even_when_the_user_is_listed_on_the_agent()
    {
        var f = CreateFixture(OtherUser);
        using var _ = f.Factory;
        var agentId = await CreateDelegatedAgentAsync(f.Factory, allowedUserObjectIds: [RecordingDelegatedOAuthClient.DefaultUserId]);
        f.OAuth.ExchangeResponder = (connection, permissions) => Exchange(connection, permissions, RecordingDelegatedOAuthClient.DefaultUserId);

        using var callback = await StartAndCallbackAsync(f.Factory, agentId);

        Assert.Equal(0, await SessionCountAsync(f.Factory));
        Assert.True(HasAuditEvent(await AuditItemsAsync(f.Factory), "delegated.authorization_failed", "delegated_user_not_allowed"));
    }

    [Fact]
    public async Task Per_agent_list_must_pass_even_when_the_user_is_on_the_global_list()
    {
        var f = CreateFixture(RecordingDelegatedOAuthClient.DefaultUserId);
        using var _ = f.Factory;
        var agentId = await CreateDelegatedAgentAsync(f.Factory, allowedUserObjectIds: [UnassignedUser]);
        f.OAuth.ExchangeResponder = (connection, permissions) => Exchange(connection, permissions, RecordingDelegatedOAuthClient.DefaultUserId);

        using var callback = await StartAndCallbackAsync(f.Factory, agentId);

        Assert.Equal(0, await SessionCountAsync(f.Factory));
        Assert.True(HasAuditEvent(await AuditItemsAsync(f.Factory), "delegated.authorization_failed", "user_not_assigned"));
    }

    [Fact]
    public async Task Existing_session_is_refused_once_the_user_is_no_longer_assigned_to_the_agent()
    {
        var f = CreateFixture();
        using var _ = f.Factory;
        var agentId = await CreateDelegatedAgentAsync(f.Factory, allowedUserObjectIds: [RecordingDelegatedOAuthClient.DefaultUserId]);
        f.OAuth.ExchangeResponder = (connection, permissions) => Exchange(connection, permissions, RecordingDelegatedOAuthClient.DefaultUserId);
        using var callback = await StartAndCallbackAsync(f.Factory, agentId);
        Assert.Equal(HttpStatusCode.OK, callback.StatusCode);
        var sessionToken = Regex.Match(await callback.Content.ReadAsStringAsync(), "m365dlg_[A-Za-z0-9_\\-]+").Value;
        Assert.NotEmpty(sessionToken);

        using (var before = await AuthenticatedRequestAsync(f.Factory, sessionToken))
        {
            Assert.NotEqual(HttpStatusCode.Unauthorized, before.StatusCode);
        }

        using (var update = await UpdateAgentAsync(f.Factory, agentId, [UnassignedUser]))
        {
            Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        }

        using var after = await AuthenticatedRequestAsync(f.Factory, sessionToken);
        Assert.Equal(HttpStatusCode.Unauthorized, after.StatusCode);
        Assert.True(HasAuditEvent(await AuditItemsAsync(f.Factory), "auth.failure", "user_not_assigned"));
    }

    [Fact]
    public async Task Update_without_the_list_keeps_the_stored_assignment_and_an_explicit_empty_list_clears_it()
    {
        var f = CreateFixture();
        using var _ = f.Factory;
        var agentId = await CreateDelegatedAgentAsync(f.Factory, allowedUserObjectIds: [UnassignedUser]);

        using (var omitted = await UpdateAgentAsync(f.Factory, agentId, allowedUserObjectIds: null))
        {
            Assert.Equal(HttpStatusCode.OK, omitted.StatusCode);
        }
        using (var admin = f.Factory.CreateAdminClient())
        using (var view = JsonDocument.Parse(await admin.GetStringAsync($"/api/admin/agents/{agentId}")))
        {
            Assert.Equal(UnassignedUser, view.RootElement.GetProperty("allowedUserObjectIds")[0].GetString());
        }

        using (var cleared = await UpdateAgentAsync(f.Factory, agentId, Array.Empty<string>()))
        {
            Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        }
        using (var admin = f.Factory.CreateAdminClient())
        using (var view = JsonDocument.Parse(await admin.GetStringAsync($"/api/admin/agents/{agentId}")))
        {
            Assert.Empty(view.RootElement.GetProperty("allowedUserObjectIds").EnumerateArray());
        }
    }

    [Fact]
    public async Task Assignment_lists_are_validated_exposed_on_agent_views_and_default_to_empty()
    {
        var f = CreateFixture();
        using var _ = f.Factory;
        using var admin = f.Factory.CreateAdminClient();

        using var invalid = await admin.PostAsJsonAsync("/api/admin/agents", new
        {
            name = "Bad assignment",
            connectionId = "conn_mock_contoso",
            policyId = "pol_read_only",
            allowedTools = new[] { "m365_user_profile" },
            allowedUserObjectIds = new[] { "not-a-guid" },
        });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

        var agentId = await CreateDelegatedAgentAsync(f.Factory, allowedUserObjectIds: [UnassignedUser]);
        using var view = await admin.GetAsync($"/api/admin/agents/{agentId}");
        using var doc = JsonDocument.Parse(await view.Content.ReadAsStringAsync());
        Assert.Equal(UnassignedUser, doc.RootElement.GetProperty("allowedUserObjectIds")[0].GetString());
        Assert.False(doc.RootElement.TryGetProperty("allowedGroupIds", out var groupField));

        var plainAgentId = await CreateDelegatedAgentAsync(f.Factory);
        using var plainView = await admin.GetAsync($"/api/admin/agents/{plainAgentId}");
        using var plainDoc = JsonDocument.Parse(await plainView.Content.ReadAsStringAsync());
        Assert.Empty(plainDoc.RootElement.GetProperty("allowedUserObjectIds").EnumerateArray());
    }

    [Fact]
    public void Stored_assignment_lists_deny_unlisted_and_unreadable_values_and_accept_listed_object_ids()
    {
        Assert.True(AgentUserAssignments.Permits("[]", UnassignedUser));
        Assert.True(AgentUserAssignments.Permits(null, UnassignedUser));
        Assert.True(AgentUserAssignments.Permits($"[\"{UnassignedUser.ToUpperInvariant()}\"]", UnassignedUser));
        Assert.False(AgentUserAssignments.Permits($"[\"{UnassignedUser}\"]", OtherUser));
        Assert.False(AgentUserAssignments.Permits($"[\"{UnassignedUser}\"]", null));
        Assert.False(AgentUserAssignments.Permits("", UnassignedUser));
        Assert.False(AgentUserAssignments.Permits("not json", UnassignedUser));
        Assert.False(AgentUserAssignments.Permits("[\"not-a-guid\"]", UnassignedUser));
    }

    private static async Task<HttpResponseMessage> AuthenticatedRequestAsync(TestGatewayFactory factory, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        return await factory.CreateClient().SendAsync(request);
    }
}
