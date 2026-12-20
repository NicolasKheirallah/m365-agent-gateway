using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Providers;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Audit;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Providers;
using M365Gateway.Infrastructure.Security;
using M365Gateway.Tests.TestSupport;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Xunit;

namespace M365Gateway.Tests;

[Trait("Category", "Security")]
public sealed class DelegatedOAuthModeATests
{
    private const string TenantA = "aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa";
    private const string TenantB = "eeeeeeee-eeee-4eee-8eee-eeeeeeeeeeee";
    private const string GatewayClient = "bbbbbbbb-bbbb-4bbb-b8bb-bbbbbbbbbbbb";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly Regex SessionTokenPattern = new("id=\"delegated-session-token\">(m365dlg_[A-Za-z0-9_-]+)<", RegexOptions.Compiled);

    private sealed record Fixture(
        TestGatewayFactory Factory,
        RecordingDelegatedOAuthClient OAuth,
        FixtureGraphProvider Graph);

    private sealed record Registration(string ConnectionId, string PolicyId, string AgentId, string ApiKey);

    private static Fixture CreateFixture(
        bool enabled = true,
        string redirectUri = "http://127.0.0.1:5080/oauth/delegated/callback",
        string environmentName = "Development",
        AuditFailureSwitch? auditSwitch = null,
        Dictionary<string, string?>? extraConfig = null)
    {
        var graph = new FixtureGraphProvider();
        RecordingDelegatedOAuthClient? oauth = null;
        var extra = new Dictionary<string, string?>
        {
            ["Gateway:Admin:AllowBootstrapKey"] = "true",
            ["Gateway:DelegatedOAuth:Enabled"] = enabled ? "true" : "false",
            ["Gateway:DelegatedOAuth:RedirectUri"] = redirectUri,
            ["Gateway:DelegatedOAuth:SessionTtlMinutes"] = "15",
            ["Gateway:DelegatedOAuth:AuthorizationRequestTtlMinutes"] = "10",
        };
        if (extraConfig is not null) foreach (var (key, value) in extraConfig) extra[key] = value;
        var factory = new TestGatewayFactory(services =>
        {
            if (auditSwitch is not null)
            {
                services.RemoveAll<IAuditService>();
                services.AddScoped<AuditService>();
                services.AddScoped<IAuditService>(provider => new SwitchableAuditService(provider.GetRequiredService<AuditService>(), auditSwitch));
            }
            services.RemoveAll<IDelegatedOAuthClient>();
            services.AddSingleton<IDelegatedOAuthClient>(oauth!);
            services.RemoveAll<IProviderRegistry>();
            services.AddSingleton<IProviderRegistry>(new FixtureProviderRegistry(graph));
        }, extra, environmentName);
        oauth = new RecordingDelegatedOAuthClient(factory.Clock);
        return new Fixture(factory, oauth, graph);
    }

    [Fact]
    public async Task Authorization_request_start_rolls_back_when_audit_append_fails()
    {
        var auditSwitch = new AuditFailureSwitch();
        var f = CreateFixture(auditSwitch: auditSwitch);
        using var _ = f.Factory;
        var reg = await CreateDelegatedRegistrationAsync(f.Factory);
        auditSwitch.Fail = true;
        using var client = NoRedirectClient(f.Factory);
        using var response = await client.GetAsync(AuthorizeUri(reg.AgentId));
        Assert.NotEqual(HttpStatusCode.Redirect, response.StatusCode);

        using var scope = f.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        Assert.Equal(0, await db.DelegatedOAuthRequests.AsNoTracking().CountAsync());
        Assert.False(await db.AuditEvents.AsNoTracking().AnyAsync(entry => entry.EventType == "delegated.authorization_requested"));
        var audit = scope.ServiceProvider.GetRequiredService<AuditService>();
        Assert.True((await audit.VerifyChainAsync()).Valid);
        auditSwitch.Fail = false;
        var recovery = await audit.AppendAsync(new AuditDraft { EventType = "fixture.oauth_gate_release", ActorType = "System", ActorId = "oauth-rollback-test" }, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(recovery.Id > 0);
    }

    [Fact]
    public async Task Session_revocation_rolls_back_when_audit_append_fails()
    {
        var auditSwitch = new AuditFailureSwitch();
        var f = CreateFixture(auditSwitch: auditSwitch);
        using var _ = f.Factory;
        var reg = await CreateDelegatedRegistrationAsync(f.Factory);
        var token = await IssueSessionAsync(f.Factory, f, reg.AgentId);
        using var scope = f.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var row = await db.DelegatedSessions.AsNoTracking().SingleAsync(s => s.TokenHash == DelegatedSessionTokens.HashToken(token));

        auditSwitch.Fail = true;
        var oauth = scope.ServiceProvider.GetRequiredService<DelegatedOAuthService>();
        var failed = await oauth.RevokeAsync(row.Id, "fixture-admin", "Rollback fixture revoke", CancellationToken.None);
        Assert.False(failed.Success);
        Assert.Equal("revocation_failed", failed.ErrorCode);
        db.ChangeTracker.Clear();
        var afterFailure = await db.DelegatedSessions.AsNoTracking().SingleAsync(s => s.Id == row.Id);
        Assert.Null(afterFailure.RevokedAt);
        Assert.Equal(RecordingDelegatedOAuthClient.FixtureProtectedCache, afterFailure.ProtectedTokenCache);
        Assert.False(string.IsNullOrEmpty(afterFailure.MsalAccountId));
        Assert.False(await db.AuditEvents.AsNoTracking().AnyAsync(e => e.EventType == "delegated.session_revoked"));
        var audit = scope.ServiceProvider.GetRequiredService<AuditService>();
        Assert.True((await audit.VerifyChainAsync()).Valid);

        auditSwitch.Fail = false;
        var retried = await oauth.RevokeAsync(row.Id, "fixture-admin", "Retry after audit recovery", CancellationToken.None);
        Assert.True(retried.Success);
        db.ChangeTracker.Clear();
        var afterRetry = await db.DelegatedSessions.AsNoTracking().SingleAsync(s => s.Id == row.Id);
        Assert.NotNull(afterRetry.RevokedAt);
        Assert.Equal(string.Empty, afterRetry.ProtectedTokenCache);
        Assert.Equal(string.Empty, afterRetry.MsalAccountId);
        Assert.True(await db.AuditEvents.AsNoTracking().AnyAsync(e => e.EventType == "delegated.session_revoked" && e.ApprovalId == null && e.AgentId == reg.AgentId));
    }

    [Fact]
    public async Task Callback_session_issue_rolls_back_when_audit_append_fails()
    {
        var auditSwitch = new AuditFailureSwitch();
        var f = CreateFixture(auditSwitch: auditSwitch);
        using var _ = f.Factory;
        var reg = await CreateDelegatedRegistrationAsync(f.Factory);
        var started = await StartFlowAsync(f.Factory, reg.AgentId);
        auditSwitch.Fail = true;
        using var callback = await PostCallbackAsync(f.Factory, started.State, "fixture-auth-code");
        var html = await callback.Content.ReadAsStringAsync();
        Assert.NotEqual(HttpStatusCode.OK, callback.StatusCode);
        Assert.DoesNotContain("m365dlg_", html);
        Assert.Equal(1, f.OAuth.ExchangeCalls);

        using var scope = f.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        Assert.Equal(0, await db.DelegatedSessions.AsNoTracking().CountAsync());
        Assert.False(await db.AuditEvents.AsNoTracking().AnyAsync(e => e.EventType == "delegated.session_issued"));
        var request = await db.DelegatedOAuthRequests.AsNoTracking().SingleAsync();
        Assert.NotNull(request.ConsumedAt);
        Assert.Equal(string.Empty, request.ProtectedPkceVerifier);
        var audit = scope.ServiceProvider.GetRequiredService<AuditService>();
        Assert.True((await audit.VerifyChainAsync()).Valid);
        auditSwitch.Fail = false;
        using var replay = await PostCallbackAsync(f.Factory, started.State, "fixture-auth-code");
        Assert.NotEqual(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(0, await db.DelegatedSessions.AsNoTracking().CountAsync());
        Assert.Equal(1, f.OAuth.ExchangeCalls);
    }

    private static async Task<Registration> CreateDelegatedRegistrationAsync(
        TestGatewayFactory factory,
        string tenantId = TenantA,
        string[]? tools = null,
        string connectionClientId = GatewayClient,
        bool denySendEmail = false)
    {
        tools ??= ["m365_user_profile", "m365_list_sites", "m365_send_email"];
        using var admin = factory.CreateAdminClient();
        using var connectionResponse = await admin.PostAsJsonAsync("/api/admin/connections", new
        {
            name = $"Mode A delegated {Guid.NewGuid():N}"[..28],
            description = "Offline Mode A fixture; no live tenant.",
            provider = "graph",
            tenantId,
            tenantName = "Mode A fixture tenant",
            clientId = connectionClientId,
            authenticationMode = "Delegated",
        });
        var connectionText = await connectionResponse.Content.ReadAsStringAsync();
        Assert.True(connectionResponse.StatusCode == HttpStatusCode.Created, connectionText);
        using var connectionDoc = JsonDocument.Parse(connectionText);
        var connectionId = connectionDoc.RootElement.GetProperty("id").GetString()!;

        var rules = new List<object>
        {
            new
            {
                id = "allow-mode-a-reads",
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
            new
            {
                id = "allow-mode-a-writes",
                effect = "allow",
                tools = new[] { "m365_send_email", "m365_post_teams_message" },
                operations = new[] { "write" },
                authModes = new[] { "Delegated" },
                riskLevels = new[] { "low", "medium", "high" },
                dataSensitivities = new[] { "public", "internal", "confidential" },
                tenants = Array.Empty<string>(),
                users = Array.Empty<string>(),
                resourcePrefixes = Array.Empty<string>(),
                timeWindowsUtc = Array.Empty<object>(),
            },
        };
        if (denySendEmail)
        {
            rules.Add(new
            {
                id = "deny-mode-a-send-email",
                effect = "deny",
                tools = new[] { "m365_send_email" },
                operations = Array.Empty<string>(),
                authModes = new[] { "Delegated" },
                riskLevels = Array.Empty<string>(),
                dataSensitivities = Array.Empty<string>(),
                tenants = Array.Empty<string>(),
                users = Array.Empty<string>(),
                resourcePrefixes = Array.Empty<string>(),
                timeWindowsUtc = Array.Empty<object>(),
            });
        }
        var document = new
        {
            schemaVersion = 1,
            description = "Offline Mode A fixture policy",
            allowedTools = tools,
            deniedTools = Array.Empty<string>(),
            allowedTenants = new[] { tenantId },
            allowedAuthModes = new[] { "Delegated" },
            rules,
            rateLimits = new Dictionary<string, int> { ["read"] = 60, ["search"] = 30, ["write"] = 5 },
            approvalTtlMinutes = 15,
        };
        using var policyResponse = await admin.PostAsJsonAsync("/api/admin/policies", new
        {
            name = $"mode-a-{Guid.NewGuid():N}"[..20],
            description = "Offline Mode A fixture policy",
            document,
            changeNote = "Created by Mode A delegated OAuth fixture",
        });
        var policyText = await policyResponse.Content.ReadAsStringAsync();
        Assert.True(policyResponse.StatusCode == HttpStatusCode.Created, policyText);
        using var policyDoc = JsonDocument.Parse(policyText);
        var policyId = policyDoc.RootElement.GetProperty("policy").GetProperty("id").GetString()!;

        using var agentResponse = await admin.PostAsJsonAsync("/api/admin/agents", new
        {
            name = $"Mode A agent {Guid.NewGuid():N}"[..24],
            description = "Offline Mode A fixture agent",
            owner = "tests",
            clientType = "mcp-client",
            connectionId,
            policyId,
            allowedTools = tools,
            allowedTenants = new[] { tenantId },
            entraClientId = (string?)null,
        });
        var agentText = await agentResponse.Content.ReadAsStringAsync();
        Assert.True(agentResponse.StatusCode == HttpStatusCode.Created, agentText);
        using var agentDoc = JsonDocument.Parse(agentText);
        var root = agentDoc.RootElement;
        return new Registration(connectionId, policyId, root.GetProperty("agent").GetProperty("id").GetString()!, root.GetProperty("apiKey").GetString()!);
    }

    private static HttpClient NoRedirectClient(TestGatewayFactory factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    private static Uri AuthorizeUri(string agentId) =>
        new($"/oauth/delegated/authorize?agentId={Uri.EscapeDataString(agentId)}", UriKind.Relative);

    private sealed record StartedFlow(HttpResponseMessage Response, Uri Location, string State, string Challenge);

    private static async Task<StartedFlow> StartFlowAsync(TestGatewayFactory factory, string agentId)
    {
        using var client = NoRedirectClient(factory);
        var response = await client.GetAsync(AuthorizeUri(agentId));
        var location = response.Headers.Location;
        Assert.NotNull(location);
        var query = QueryHelpers.ParseQuery(location!.Query);
        return new StartedFlow(response, location, query["state"].ToString(), query["code_challenge"].ToString());
    }

    private static Task<HttpResponseMessage> PostCallbackAsync(
        TestGatewayFactory factory,
        string? state,
        string? code = null,
        string? error = null)
    {
        var client = factory.CreateClient();
        var fields = new List<KeyValuePair<string, string>>();
        if (state is not null) fields.Add(new("state", state));
        if (code is not null) fields.Add(new("code", code));
        if (error is not null) fields.Add(new("error", error));
        return client.PostAsync("/oauth/delegated/callback", new FormUrlEncodedContent(fields));
    }

    private static string ExtractSessionToken(string html)
    {
        var match = SessionTokenPattern.Match(html);
        Assert.True(match.Success, "Delegated session token was not rendered in the one-time callback page.");
        return match.Groups[1].Value;
    }

    private static async Task<string> IssueSessionAsync(TestGatewayFactory factory, Fixture fixture, string agentId, string code = "fixture-auth-code")
    {
        var started = await StartFlowAsync(factory, agentId);
        Assert.Equal(HttpStatusCode.Redirect, started.Response.StatusCode);
        using var callback = await PostCallbackAsync(factory, started.State, code);
        var html = await callback.Content.ReadAsStringAsync();
        Assert.True(callback.StatusCode == HttpStatusCode.OK, html);
        return ExtractSessionToken(html);
    }

    private static async Task<(McpClient Client, HttpClient Http)> ConnectWithBearerAsync(TestGatewayFactory factory, string bearer)
    {
        var http = factory.CreateClient();
        var transport = new HttpClientTransport(new HttpClientTransportOptions
        {
            Endpoint = new Uri("http://localhost/mcp"),
            AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {bearer}" },
        }, http);
        return (await McpClient.CreateAsync(transport), http);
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

    private static async Task<List<JsonElement>> GetSessionsAsync(TestGatewayFactory factory, string query = "")
    {
        using var admin = factory.CreateAdminClient();
        using var response = await admin.GetAsync("/api/admin/delegated-sessions" + query);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.EnumerateArray().Select(e => e.Clone()).ToList();
    }

    [Fact]
    public async Task Authorize_uses_pkce_form_post_and_callback_shows_gateway_session_once_without_upstream_tokens()
    {
        var f = CreateFixture();
        using var _ = f.Factory;
        var reg = await CreateDelegatedRegistrationAsync(f.Factory);

        var started = await StartFlowAsync(f.Factory, reg.AgentId);
        Assert.Equal(HttpStatusCode.Redirect, started.Response.StatusCode);
        Assert.Equal("no-store", started.Response.Headers.CacheControl?.ToString());
        Assert.Equal("no-referrer", started.Response.Headers.GetValues("Referrer-Policy").Single());
        Assert.Equal("https", started.Location.Scheme);
        Assert.Equal("login.microsoftonline.com", started.Location.Host);
        Assert.Contains($"/{TenantA}/oauth2/v2.0/authorize", started.Location.AbsolutePath);
        var query = QueryHelpers.ParseQuery(started.Location.Query);
        Assert.Equal(GatewayClient, query["client_id"].ToString());
        Assert.Equal("code", query["response_type"].ToString());
        Assert.Equal("form_post", query["response_mode"].ToString());
        Assert.Equal("S256", query["code_challenge_method"].ToString());
        Assert.Equal("select_account", query["prompt"].ToString());
        Assert.Equal("http://127.0.0.1:5080/oauth/delegated/callback", query["redirect_uri"].ToString());
        Assert.Equal(started.State, query["state"].ToString());
        Assert.Equal(started.Challenge, f.OAuth.LastCodeChallenge);
        var scope = query["scope"].ToString();
        Assert.Contains("User.Read", scope);
        Assert.Contains("Sites.Read.All", scope);
        Assert.Contains("Mail.Send", scope);
        Assert.Contains("offline_access", scope);
        Assert.DoesNotContain("client_secret", started.Location.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(f.Factory.AdminKey, started.Location.ToString());
        // The browser redirect URL never contains the PKCE verifier or the authorization code.
        Assert.DoesNotContain("fixture-auth-code", started.Location.ToString());
        Assert.Equal(43, f.OAuth.LastCodeChallenge!.Length);

        using var callback = await PostCallbackAsync(f.Factory, started.State, "fixture-auth-code");
        var html = await callback.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, callback.StatusCode);
        Assert.StartsWith("text/html", callback.Content.Headers.ContentType?.ToString());
        Assert.Contains("no-store", callback.Headers.CacheControl?.ToString());
        Assert.Contains("default-src 'self'", callback.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("DENY", callback.Headers.GetValues("X-Frame-Options").Single());
        var sessionToken = ExtractSessionToken(html);
        Assert.StartsWith("m365dlg_", sessionToken);
        Assert.Equal(1, f.OAuth.ExchangeCalls);
        Assert.Equal("fixture-auth-code", f.OAuth.LastCode);
        Assert.Equal("http://127.0.0.1:5080/oauth/delegated/callback", f.OAuth.LastRedirectUri);
        Assert.Equal(43, f.OAuth.LastCodeVerifier!.Length);
        var computedChallenge = Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(f.OAuth.LastCodeVerifier)));
        Assert.Equal(started.Challenge, computedChallenge);
        Assert.Equal(["Mail.Send", "Sites.Read.All", "User.Read"], f.OAuth.LastExchangePermissions.OrderBy(p => p).ToArray());

        // The rendered callback must not carry upstream tokens, caches, verifier, code, or state.
        Assert.DoesNotContain("fixture-auth-code", html);
        Assert.DoesNotContain(started.State, html);
        Assert.DoesNotContain(f.OAuth.LastCodeVerifier, html);
        Assert.DoesNotContain(RecordingDelegatedOAuthClient.FixtureProtectedCache, html);
        Assert.DoesNotContain(RecordingDelegatedOAuthClient.FixtureAccessToken, html);
        Assert.DoesNotContain("fixture-delegated-account.tenant", html);
        Assert.DoesNotContain(f.Factory.AdminKey, html);
        Assert.DoesNotContain(reg.ApiKey, html);

        // Only a SHA-256 hash of the gateway credential is stored.
        using (var diScope = f.Factory.Services.CreateScope())
        {
            var db = diScope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            var session = await db.DelegatedSessions.AsNoTracking().SingleAsync();
            Assert.Equal(DelegatedSessionTokens.HashToken(sessionToken), session.TokenHash);
            Assert.DoesNotContain(sessionToken, JsonSerializer.Serialize(session));
            Assert.Equal(RecordingDelegatedOAuthClient.DefaultUserId, session.UserObjectId);
            Assert.Equal(TenantA, session.TenantId);
            Assert.Equal(GatewayClient, session.ClientAppId);
            Assert.Equal(RecordingDelegatedOAuthClient.FixtureProtectedCache, session.ProtectedTokenCache);
            Assert.Equal("fixture-delegated-account.tenant", session.MsalAccountId);
            var request = await db.DelegatedOAuthRequests.AsNoTracking().SingleAsync();
            Assert.NotNull(request.ConsumedAt);
            Assert.Equal(string.Empty, request.ProtectedPkceVerifier);
            Assert.DoesNotContain(f.OAuth.LastCodeVerifier, JsonSerializer.Serialize(request));
        }

        var sessions = await GetSessionsAsync(f.Factory);
        var view = Assert.Single(sessions);
        Assert.Equal("active", view.GetProperty("status").GetString());
        Assert.Equal(RecordingDelegatedOAuthClient.DefaultUserId, view.GetProperty("userObjectId").GetString());
        Assert.Equal("delegated.user@contoso.example", view.GetProperty("userPrincipalName").GetString());
        Assert.Equal("Delegated Fixture User", view.GetProperty("displayName").GetString());
        Assert.Equal(GatewayClient, view.GetProperty("clientAppId").GetString());
        Assert.Equal(reg.ConnectionId, view.GetProperty("connectionId").GetString());
        var rawSessions = view.GetRawText();
        Assert.DoesNotContain(sessionToken, rawSessions);
        Assert.DoesNotContain(RecordingDelegatedOAuthClient.FixtureProtectedCache, rawSessions);
        Assert.DoesNotContain("fixture-delegated-account.tenant", rawSessions);
        Assert.DoesNotContain("tokenHash", rawSessions, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("protected", rawSessions, StringComparison.OrdinalIgnoreCase);

        // Replaying state/code is rejected and never exchanges again or issues another session.
        using var replay = await PostCallbackAsync(f.Factory, started.State, "fixture-auth-code");
        var replayHtml = await replay.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadRequest, replay.StatusCode);
        Assert.DoesNotContain("m365dlg_", replayHtml);
        Assert.Equal(1, f.OAuth.ExchangeCalls);
        Assert.Single(await GetSessionsAsync(f.Factory));

        using var invalid = await PostCallbackAsync(f.Factory, new string('a', 43), "fixture-auth-code");
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal(1, f.OAuth.ExchangeCalls);

        using var admin = f.Factory.CreateAdminClient();
        var auditText = await (await admin.GetAsync("/api/admin/audit?limit=100")).Content.ReadAsStringAsync();
        Assert.Contains("delegated.authorization_requested", auditText);
        Assert.Contains("delegated.session_issued", auditText);
        Assert.Contains("state_replayed_or_expired", auditText);
        Assert.DoesNotContain(sessionToken, auditText);
        Assert.DoesNotContain("fixture-auth-code", auditText);
        Assert.DoesNotContain(f.OAuth.LastCodeVerifier!, auditText);
        Assert.DoesNotContain(RecordingDelegatedOAuthClient.FixtureProtectedCache, auditText);
        Assert.DoesNotContain(RecordingDelegatedOAuthClient.FixtureAccessToken, auditText);
        using var verify = JsonDocument.Parse(await (await admin.GetAsync("/api/admin/audit/verify")).Content.ReadAsStringAsync());
        Assert.True(verify.RootElement.GetProperty("valid").GetBoolean());
    }

    [Fact]
    public async Task Delegated_session_runs_read_and_approved_write_with_encrypted_cache_refresh_and_no_fallback()
    {
        var f = CreateFixture();
        using var _ = f.Factory;
        var reg = await CreateDelegatedRegistrationAsync(f.Factory);
        var sessionToken = await IssueSessionAsync(f.Factory, f, reg.AgentId);

        var (client, http) = await ConnectWithBearerAsync(f.Factory, sessionToken);
        using var __ = http;
        await using var ___ = client;
        var visible = (await client.ListToolsAsync()).Select(t => t.Name).OrderBy(n => n).ToArray();
        Assert.Equal(["m365_list_sites", "m365_send_email", "m365_user_profile"], visible);

        var read = await CallAsync(client, "m365_user_profile");
        Assert.True(read.Envelope.Ok, read.Text);
        Assert.Equal(ToolResultStatuses.Completed, read.Envelope.Status);
        Assert.Equal("microsoft-graph-fixture", read.Envelope.Meta.DataSource);
        Assert.Equal(RecordingDelegatedOAuthClient.DefaultUserId, read.Envelope.Data?.GetProperty("id").GetString());
        Assert.Equal(1, f.Graph.Calls);
        Assert.Equal(AuthenticationMode.Delegated, f.Graph.LastIdentity?.AuthenticationMode);
        Assert.Equal(RecordingDelegatedOAuthClient.DefaultUserId, f.Graph.LastIdentity?.UserObjectId);
        Assert.Equal(TenantA, f.Graph.LastIdentity?.TenantId);
        Assert.Equal(1, f.OAuth.SilentCalls);
        Assert.Equal(RecordingDelegatedOAuthClient.FixtureProtectedCache, f.OAuth.LastSilentCache);
        Assert.Equal("fixture-delegated-account.tenant", f.OAuth.LastSilentAccountId);
        Assert.Equal(["User.Read"], f.OAuth.LastSilentPermissions.OrderBy(p => p).ToArray());
        Assert.Equal(["User.Read"], f.Graph.LastCredential!.GrantedScopes.OrderBy(s => s).ToArray());
        Assert.DoesNotContain(RecordingDelegatedOAuthClient.FixtureAccessToken, read.Text);
        Assert.DoesNotContain(RecordingDelegatedOAuthClient.FixtureProtectedCache, read.Text);
        Assert.DoesNotContain(sessionToken, read.Text);

        using (var scope = f.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            var session = await db.DelegatedSessions.AsNoTracking().SingleAsync();
            Assert.Equal(RecordingDelegatedOAuthClient.FixtureRotatedCache, session.ProtectedTokenCache);
            Assert.NotNull(session.LastRefreshedAt);
        }

        var write = await CallAsync(client, "m365_send_email", new
        {
            to = new[] { "delegated.recipient@contoso.example" },
            subject = "Mode A approval fixture",
            body_text = "Synthetic no-send fixture for delegated approval.",
        });
        Assert.Equal(ToolResultStatuses.ApprovalRequired, write.Envelope.Status);
        Assert.Equal(1, f.Graph.Calls);
        Assert.Equal(1, f.OAuth.SilentCalls);
        var approvalId = write.Envelope.Approval!.ApprovalId;

        using var admin = f.Factory.CreateAdminClient();
        using var approve = await admin.PostAsJsonAsync($"/api/admin/approvals/{approvalId}/approve", new
        {
            comment = "Approved offline Mode A write fixture.",
        });
        var approveText = await approve.Content.ReadAsStringAsync();
        Assert.True(approve.StatusCode == HttpStatusCode.OK, approveText);
        using var approvalDoc = JsonDocument.Parse(approveText);
        Assert.Equal("approved", approvalDoc.RootElement.GetProperty("approval").GetProperty("status").GetString());
        using var details = await admin.GetAsync($"/api/admin/approvals/{approvalId}");
        var detailsText = await details.Content.ReadAsStringAsync();
        Assert.Contains(RecordingDelegatedOAuthClient.DefaultUserId, detailsText);
        Assert.Equal("delegated", JsonDocument.Parse(detailsText).RootElement.GetProperty("approval").GetProperty("authenticationMode").GetString());

        var retry = await CallAsync(client, "m365_send_email", new
        {
            to = new[] { "delegated.recipient@contoso.example" },
            subject = "Mode A approval fixture",
            body_text = "Synthetic no-send fixture for delegated approval.",
        });
        Assert.True(retry.Envelope.Ok, retry.Text);
        Assert.Equal(ToolResultStatuses.Completed, retry.Envelope.Status);
        Assert.Equal(2, f.Graph.Calls);
        Assert.Equal("m365_send_email", f.Graph.LastOperation);
        Assert.Equal(RecordingDelegatedOAuthClient.DefaultUserId, f.Graph.LastIdentity?.UserObjectId);
        Assert.Equal(2, f.OAuth.SilentCalls);
        Assert.Equal(["Mail.Send"], f.OAuth.LastSilentPermissions.OrderBy(p => p).ToArray());
        Assert.Equal(["Mail.Send"], f.Graph.LastCredential!.GrantedScopes.OrderBy(s => s).ToArray());
        Assert.DoesNotContain(sessionToken, retry.Text);
        Assert.DoesNotContain(RecordingDelegatedOAuthClient.FixtureAccessToken, retry.Text);

        var replay = await CallAsync(client, "m365_send_email", new
        {
            to = new[] { "delegated.recipient@contoso.example" },
            subject = "Mode A approval fixture",
            body_text = "Synthetic no-send fixture for delegated approval.",
        });
        Assert.Equal(ToolResultStatuses.ApprovalRequired, replay.Envelope.Status);
        Assert.Equal(2, f.Graph.Calls);

        var auditText = await (await admin.GetAsync("/api/admin/audit?limit=100")).Content.ReadAsStringAsync();
        Assert.DoesNotContain(sessionToken, auditText);
        Assert.DoesNotContain(RecordingDelegatedOAuthClient.FixtureAccessToken, auditText);
        using var verify = JsonDocument.Parse(await (await admin.GetAsync("/api/admin/audit/verify")).Content.ReadAsStringAsync());
        Assert.True(verify.RootElement.GetProperty("valid").GetBoolean());
    }

    [Fact]
    public async Task Revoked_expired_or_disabled_agent_sessions_are_rejected_without_downstream_calls()
    {
        var f = CreateFixture();
        using var _ = f.Factory;
        var reg = await CreateDelegatedRegistrationAsync(f.Factory);

        var revokedToken = await IssueSessionAsync(f.Factory, f, reg.AgentId);
        var sessions = await GetSessionsAsync(f.Factory);
        var sessionId = Assert.Single(sessions).GetProperty("id").GetString()!;
        using var admin = f.Factory.CreateAdminClient();
        using var revoke = await admin.PostAsJsonAsync($"/api/admin/delegated-sessions/{sessionId}/revoke", new { reason = "Fixture administrative revoke" });
        var revokeText = await revoke.Content.ReadAsStringAsync();
        Assert.True(revoke.StatusCode == HttpStatusCode.OK, revokeText);
        using var revokedDoc = JsonDocument.Parse(revokeText);
        var revokedView = revokedDoc.RootElement.GetProperty("session");
        Assert.Equal("revoked", revokedView.GetProperty("status").GetString());
        Assert.Equal("bootstrap-admin", revokedView.GetProperty("revokedBy").GetString());
        Assert.Equal("Fixture administrative revoke", revokedView.GetProperty("revokeReason").GetString());
        Assert.DoesNotContain(revokedToken, revokeText);
        using (var diScope = f.Factory.Services.CreateScope())
        {
            var db = diScope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            var revokedRow = await db.DelegatedSessions.AsNoTracking().SingleAsync(s => s.Id == sessionId);
            Assert.Equal("Fixture administrative revoke", revokedRow.RevokeReason);
            Assert.Equal(string.Empty, revokedRow.ProtectedTokenCache);
            Assert.Equal(string.Empty, revokedRow.MsalAccountId);
        }
        Assert.Contains(f.Factory.Services.GetServices<IHostedService>(), service => service is DelegatedSessionMaintenanceWorker);
        using var secondRevoke = await admin.PostAsJsonAsync($"/api/admin/delegated-sessions/{sessionId}/revoke", new { reason = "Again" });
        Assert.Equal(HttpStatusCode.Conflict, secondRevoke.StatusCode);

        using var revokedResponse = await PostMcpRawAsync(f.Factory, revokedToken);
        var revokedBody = await revokedResponse.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, revokedResponse.StatusCode);
        Assert.DoesNotContain(revokedToken, revokedBody);
        Assert.Equal(0, f.OAuth.SilentCalls);
        Assert.Equal(0, f.Graph.Calls);

        // Expiry is enforced at auth time and reflected in the admin session view.
        var expiringToken = await IssueSessionAsync(f.Factory, f, reg.AgentId);
        string pendingRequestId;
        using (var anonymous = NoRedirectClient(f.Factory))
        using (var pendingRequest = await anonymous.GetAsync(AuthorizeUri(reg.AgentId)))
        {
            Assert.Equal(HttpStatusCode.Redirect, pendingRequest.StatusCode);
            var pendingState = QueryHelpers.ParseQuery(pendingRequest.Headers.Location!.Query)["state"].ToString();
            pendingRequestId = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(pendingState)));
        }
        using (var beforeScope = f.Factory.Services.CreateScope())
        {
            var db = beforeScope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            var expiringRow = await db.DelegatedSessions.AsNoTracking().SingleAsync(s => s.TokenHash == DelegatedSessionTokens.HashToken(expiringToken));
            Assert.Equal(RecordingDelegatedOAuthClient.FixtureProtectedCache, expiringRow.ProtectedTokenCache);
        }
        f.Factory.Clock.Advance(TimeSpan.FromMinutes(16));
        using var expiredResponse = await PostMcpRawAsync(f.Factory, expiringToken);
        Assert.Equal(HttpStatusCode.Unauthorized, expiredResponse.StatusCode);
        Assert.Equal(0, f.OAuth.SilentCalls);
        using (var scrubScope = f.Factory.Services.CreateScope())
        {
            var oauth = scrubScope.ServiceProvider.GetRequiredService<DelegatedOAuthService>();
            Assert.Equal(1, await oauth.ScrubExpiredCredentialsAsync(CancellationToken.None));
            Assert.True(await oauth.ScrubExpiredAuthorizationVerifiersAsync(CancellationToken.None) >= 1);
            var db = scrubScope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            var expiredRow = await db.DelegatedSessions.AsNoTracking().SingleAsync(s => s.TokenHash == DelegatedSessionTokens.HashToken(expiringToken));
            Assert.Equal(string.Empty, expiredRow.ProtectedTokenCache);
            Assert.Equal(string.Empty, expiredRow.MsalAccountId);
            Assert.Null(expiredRow.RevokedAt);
            var expiredRequest = await db.DelegatedOAuthRequests.AsNoTracking().SingleAsync(r => r.Id == pendingRequestId);
            Assert.Equal(string.Empty, expiredRequest.ProtectedPkceVerifier);
            Assert.Null(expiredRequest.ConsumedAt);
            f.Factory.Clock.Advance(TimeSpan.FromHours(25));
            Assert.True(await oauth.PruneStaleAuthorizationRequestsAsync(CancellationToken.None) >= 1);
            Assert.Null(await db.DelegatedOAuthRequests.AsNoTracking().SingleOrDefaultAsync(r => r.Id == pendingRequestId));
        }
        var statuses = (await GetSessionsAsync(f.Factory)).ToDictionary(
            s => s.GetProperty("id").GetString()!,
            s => s.GetProperty("status").GetString()!);
        Assert.Equal("revoked", statuses[sessionId]);
        Assert.Contains("expired", statuses.Values);
        Assert.Contains("revoked", statuses.Values);
        var revokedOnly = await GetSessionsAsync(f.Factory, "?status=revoked&limit=1");
        Assert.Single(revokedOnly);
        Assert.Equal("revoked", revokedOnly[0].GetProperty("status").GetString());
        var expiredOnly = await GetSessionsAsync(f.Factory, "?status=expired");
        Assert.NotEmpty(expiredOnly);
        Assert.All(expiredOnly, s => Assert.Equal("expired", s.GetProperty("status").GetString()));
        var activeOnly = await GetSessionsAsync(f.Factory, "?status=active");
        Assert.All(activeOnly, s => Assert.Equal("active", s.GetProperty("status").GetString()));
        Assert.Empty(await GetSessionsAsync(f.Factory, "?status=not-a-status"));
        var byAgent = await GetSessionsAsync(f.Factory, $"?agentId={reg.AgentId}");
        Assert.NotEmpty(byAgent);
        Assert.All(byAgent, s => Assert.Equal(reg.AgentId, s.GetProperty("agentId").GetString()));
        Assert.Empty(await GetSessionsAsync(f.Factory, "?status=all&offset=200"));

        // Disabling the agent immediately invalidates an otherwise live session.
        var liveToken = await IssueSessionAsync(f.Factory, f, reg.AgentId);
        var (client, http) = await ConnectWithBearerAsync(f.Factory, liveToken);
        using var __ = http;
        await using var ___ = client;
        var ok = await CallAsync(client, "m365_user_profile");
        Assert.Equal(ToolResultStatuses.Completed, ok.Envelope.Status);
        Assert.Equal(1, f.Graph.Calls);
        using var disable = await admin.PostAsync($"/api/admin/agents/{reg.AgentId}/disable", null);
        Assert.Equal(HttpStatusCode.OK, disable.StatusCode);
        using var disabledResponse = await PostMcpRawAsync(f.Factory, liveToken);
        Assert.Equal(HttpStatusCode.Unauthorized, disabledResponse.StatusCode);
        Assert.Equal(1, f.OAuth.SilentCalls);
        Assert.Equal(1, f.Graph.Calls);

        var auditText = await (await admin.GetAsync("/api/admin/audit?limit=100")).Content.ReadAsStringAsync();
        Assert.Contains("delegated.session_revoked", auditText);
        Assert.Contains("delegated_session_revoked", auditText);
        Assert.DoesNotContain(revokedToken, auditText);
        Assert.DoesNotContain(expiringToken, auditText);
        Assert.DoesNotContain(liveToken, auditText);
        using var verify = JsonDocument.Parse(await (await admin.GetAsync("/api/admin/audit/verify")).Content.ReadAsStringAsync());
        Assert.True(verify.RootElement.GetProperty("valid").GetBoolean());
    }

    [Fact]
    public async Task Invalid_tenant_incomplete_consent_denial_and_expired_state_never_issue_sessions()
    {
        var f = CreateFixture();
        using var _ = f.Factory;
        var reg = await CreateDelegatedRegistrationAsync(f.Factory);

        // Cross-tenant token identity is rejected.
        var first = await StartFlowAsync(f.Factory, reg.AgentId);
        f.OAuth.ExchangeResponder = (connection, permissions) => new DelegatedExchangeResult
        {
            Success = true,
            ProtectedTokenCache = RecordingDelegatedOAuthClient.FixtureProtectedCache,
            AccountId = "wrong-tenant-account",
            ObjectId = RecordingDelegatedOAuthClient.DefaultUserId,
            TenantId = TenantB,
            UserPrincipalName = "wrong.tenant@contoso.example",
            GrantedScopes = permissions.ToHashSet(StringComparer.OrdinalIgnoreCase),
        };
        using var wrongTenant = await PostCallbackAsync(f.Factory, first.State, "code-wrong-tenant");
        var wrongTenantHtml = await wrongTenant.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadRequest, wrongTenant.StatusCode);
        Assert.DoesNotContain("m365dlg_", wrongTenantHtml);
        Assert.Equal(1, f.OAuth.ExchangeCalls);

        // Missing requested delegated consent is rejected.
        f.OAuth.ExchangeResponder = (connection, permissions) => new DelegatedExchangeResult
        {
            Success = true,
            ProtectedTokenCache = RecordingDelegatedOAuthClient.FixtureProtectedCache,
            AccountId = "partial-consent-account",
            ObjectId = RecordingDelegatedOAuthClient.DefaultUserId,
            TenantId = connection.TenantId,
            UserPrincipalName = "delegated.user@contoso.example",
            GrantedScopes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "User.Read" },
        };
        var second = await StartFlowAsync(f.Factory, reg.AgentId);
        using var partial = await PostCallbackAsync(f.Factory, second.State, "code-partial-consent");
        var partialHtml = await partial.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadRequest, partial.StatusCode);
        Assert.DoesNotContain("m365dlg_", partialHtml);
        Assert.Equal(2, f.OAuth.ExchangeCalls);
        Assert.Empty(await GetSessionsAsync(f.Factory));

        // User denial consumes state without invoking token exchange.
        f.OAuth.ExchangeResponder = null;
        var third = await StartFlowAsync(f.Factory, reg.AgentId);
        using var denied = await PostCallbackAsync(f.Factory, third.State, error: "access_denied");
        var deniedHtml = await denied.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadRequest, denied.StatusCode);
        Assert.DoesNotContain("m365dlg_", deniedHtml);
        Assert.DoesNotContain("access_denied", deniedHtml);
        Assert.Equal(2, f.OAuth.ExchangeCalls);
        using var deniedReplay = await PostCallbackAsync(f.Factory, third.State, "code-after-denial");
        Assert.Equal(HttpStatusCode.BadRequest, deniedReplay.StatusCode);
        Assert.Equal(2, f.OAuth.ExchangeCalls);

        // Expired authorization request is refused before exchange.
        var fourth = await StartFlowAsync(f.Factory, reg.AgentId);
        f.Factory.Clock.Advance(TimeSpan.FromMinutes(11));
        using var expired = await PostCallbackAsync(f.Factory, fourth.State, "code-after-expiry");
        Assert.Equal(HttpStatusCode.BadRequest, expired.StatusCode);
        Assert.Equal(2, f.OAuth.ExchangeCalls);
        Assert.Empty(await GetSessionsAsync(f.Factory));

        using var admin = f.Factory.CreateAdminClient();
        var auditText = await (await admin.GetAsync("/api/admin/audit?limit=100")).Content.ReadAsStringAsync();
        Assert.Contains("delegated_identity_invalid", auditText);
        Assert.Contains("delegated_consent_incomplete", auditText);
        Assert.Contains("authorization_denied", auditText);
        Assert.DoesNotContain("code-wrong-tenant", auditText);
        Assert.DoesNotContain("code-partial-consent", auditText);
        using var verify = JsonDocument.Parse(await (await admin.GetAsync("/api/admin/audit/verify")).Content.ReadAsStringAsync());
        Assert.True(verify.RootElement.GetProperty("valid").GetBoolean());
    }

    [Fact]
    public async Task Disabled_or_unsafe_delegated_oauth_configuration_fails_closed()
    {
        var disabled = CreateFixture(enabled: false);
        using (disabled.Factory)
        {
            using var admin = disabled.Factory.CreateAdminClient();
            using var createConnection = await admin.PostAsJsonAsync("/api/admin/connections", new
            {
                name = "Disabled delegated connection",
                description = "Must be rejected while delegated OAuth is disabled.",
                provider = "graph",
                tenantId = TenantA,
                tenantName = "Mode A fixture tenant",
                clientId = GatewayClient,
                authenticationMode = "Delegated",
            });
            var createText = await createConnection.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.BadRequest, createConnection.StatusCode);
            Assert.Contains("explicitly enabled interactive Delegated", createText);
            using var client = NoRedirectClient(disabled.Factory);
            using var response = await client.GetAsync(AuthorizeUri("agt_unusedfixture"));
            var html = await response.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Contains("not enabled", html, StringComparison.OrdinalIgnoreCase);
            using var callback = await PostCallbackAsync(disabled.Factory, new string('b', 43), "code");
            Assert.Equal(HttpStatusCode.BadRequest, callback.StatusCode);
            Assert.Empty(await GetSessionsAsync(disabled.Factory));
            using var scope = disabled.Factory.Services.CreateScope();
            Assert.Equal(0, await scope.ServiceProvider.GetRequiredService<GatewayDbContext>().DelegatedSessions.CountAsync());
        }

        // Outside Development, a plain HTTP callback is refused at sign-in even for loopback. Production
        // refuses it at startup (ProductionRequirementsTests), so this runtime check runs in Staging.
        // HTTPS is accepted in Production.
        var plainHttp = CreateFixture(redirectUri: "http://127.0.0.1:5080/oauth/delegated/callback", environmentName: "Staging");
        using (plainHttp.Factory)
        {
            var reg = await CreateDelegatedRegistrationAsync(plainHttp.Factory);
            using var client = NoRedirectClient(plainHttp.Factory);
            using var response = await client.GetAsync(AuthorizeUri(reg.AgentId));
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Contains("not configured", await response.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
            Assert.Null(plainHttp.OAuth.LastBuiltUrl);
        }
        var https = CreateFixture(redirectUri: "https://gateway.contoso.example/oauth/delegated/callback", environmentName: "Production");
        using (https.Factory)
        {
            var reg = await CreateDelegatedRegistrationAsync(https.Factory);
            var started = await StartFlowAsync(https.Factory, reg.AgentId);
            Assert.Equal(HttpStatusCode.Redirect, started.Response.StatusCode);
            Assert.Equal("https://gateway.contoso.example/oauth/delegated/callback", QueryHelpers.ParseQuery(started.Location.Query)["redirect_uri"].ToString());
        }
    }

    [Fact]
    public async Task Concurrent_requests_for_one_delegated_session_are_serialized_during_refresh()
    {
        var f = CreateFixture();
        using var _ = f.Factory;
        var reg = await CreateDelegatedRegistrationAsync(f.Factory);
        var sessionToken = await IssueSessionAsync(f.Factory, f, reg.AgentId);
        var (firstClient, firstHttp) = await ConnectWithBearerAsync(f.Factory, sessionToken);
        using var __ = firstHttp;
        await using var ___ = firstClient;
        var (secondClient, secondHttp) = await ConnectWithBearerAsync(f.Factory, sessionToken);
        using var ____ = secondHttp;
        await using var _____ = secondClient;

        using var refreshEntered = new ManualResetEventSlim(false);
        using var releaseRefresh = new ManualResetEventSlim(false);
        var activeRefreshes = 0;
        var maxActiveRefreshes = 0;
        f.OAuth.SilentResponder = (_, _, _, permissions) =>
        {
            var current = Interlocked.Increment(ref activeRefreshes);
            int observed;
            do
            {
                observed = Volatile.Read(ref maxActiveRefreshes);
            } while (current > observed && Interlocked.CompareExchange(ref maxActiveRefreshes, current, observed) != observed);
            refreshEntered.Set();
            releaseRefresh.Wait(TimeSpan.FromSeconds(15));
            Interlocked.Decrement(ref activeRefreshes);
            return f.OAuth.SuccessSilent(permissions);
        };

        var firstTask = CallAsync(firstClient, "m365_user_profile");
        Assert.True(refreshEntered.Wait(TimeSpan.FromSeconds(10)), "First delegated token refresh did not start.");
        var secondTask = CallAsync(secondClient, "m365_user_profile");
        try
        {
            await Task.Delay(250);
            Assert.Equal(1, Volatile.Read(ref maxActiveRefreshes));
            Assert.Equal(1, f.OAuth.SilentCalls);
        }
        finally
        {
            releaseRefresh.Set();
        }

        var results = await Task.WhenAll(firstTask, secondTask);
        Assert.All(results, result => Assert.Equal(ToolResultStatuses.Completed, result.Envelope.Status));
        Assert.Equal(1, Volatile.Read(ref maxActiveRefreshes));
        Assert.Equal(2, f.OAuth.SilentCalls);
        Assert.Equal(2, f.Graph.Calls);
        using var diScope = f.Factory.Services.CreateScope();
        var db = diScope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var session = await db.DelegatedSessions.AsNoTracking().SingleAsync();
        Assert.Equal(RecordingDelegatedOAuthClient.FixtureRotatedCache, session.ProtectedTokenCache);
    }

    [Fact]
    public async Task Direct_tool_call_cannot_exceed_issued_session_scope_snapshot()
    {
        var f = CreateFixture();
        using var _ = f.Factory;
        var reg = await CreateDelegatedRegistrationAsync(f.Factory, tools: ["m365_user_profile", "m365_list_sites"]);
        var sessionToken = await IssueSessionAsync(f.Factory, f, reg.AgentId);
        using (var diScope = f.Factory.Services.CreateScope())
        {
            var db = diScope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            await db.DelegatedSessions
                .Where(s => s.TokenHash == DelegatedSessionTokens.HashToken(sessionToken))
                .ExecuteUpdateAsync(setters => setters.SetProperty(s => s.ScopesJson, "[\"User.Read\"]"));
        }

        var (client, http) = await ConnectWithBearerAsync(f.Factory, sessionToken);
        using var __ = http;
        await using var ___ = client;
        var visible = (await client.ListToolsAsync()).Select(t => t.Name).ToArray();
        Assert.Equal(["m365_user_profile"], visible);

        var direct = await CallAsync(client, "m365_list_sites", new { query = "fixture" });
        Assert.False(direct.Envelope.Ok, direct.Text);
        Assert.Equal(ToolResultStatuses.PermissionDenied, direct.Envelope.Status);
        Assert.Equal("session_scope_not_granted", direct.Envelope.Error?.Code);
        Assert.Equal(0, f.OAuth.SilentCalls);
        Assert.Equal(0, f.Graph.Calls);
        Assert.DoesNotContain(sessionToken, direct.Text);
    }

    [Fact]
    public async Task Unconditional_policy_deny_rule_excludes_denied_permissions_from_authorize_request()
    {
        var f = CreateFixture();
        using var _ = f.Factory;
        var reg = await CreateDelegatedRegistrationAsync(f.Factory, denySendEmail: true);
        var started = await StartFlowAsync(f.Factory, reg.AgentId);
        Assert.Equal(HttpStatusCode.Redirect, started.Response.StatusCode);
        var scopes = QueryHelpers.ParseQuery(started.Location.Query)["scope"].ToString();
        Assert.Contains("User.Read", scopes);
        Assert.Contains("Sites.Read.All", scopes);
        Assert.DoesNotContain("Mail.Send", scopes);
        Assert.DoesNotContain("Mail.Send", f.OAuth.LastExchangePermissions);

        using var callback = await PostCallbackAsync(f.Factory, started.State, "deny-rule-code");
        var html = await callback.Content.ReadAsStringAsync();
        Assert.True(callback.StatusCode == HttpStatusCode.OK, html);
        Assert.StartsWith("m365dlg_", ExtractSessionToken(html));
        using var diScope = f.Factory.Services.CreateScope();
        var db = diScope.ServiceProvider.GetRequiredService<GatewayDbContext>();
        var session = await db.DelegatedSessions.AsNoTracking().SingleAsync();
        Assert.DoesNotContain("Mail.Send", session.ScopesJson);
        Assert.Contains("User.Read", session.ScopesJson);
    }

    [Fact]
    public async Task Allowed_delegated_user_object_ids_policy_denies_before_session_and_allows_normalized_match()
    {
        var deniedFixture = CreateFixture(extraConfig: new Dictionary<string, string?>
        {
            ["Gateway:DelegatedOAuth:AllowedUserObjectIds:0"] = TenantB,
        });
        using var _ = deniedFixture.Factory;
        var deniedReg = await CreateDelegatedRegistrationAsync(deniedFixture.Factory);
        var deniedStart = await StartFlowAsync(deniedFixture.Factory, deniedReg.AgentId);
        using var deniedCallback = await PostCallbackAsync(deniedFixture.Factory, deniedStart.State, "allowed-user-denied-code");
        var deniedHtml = await deniedCallback.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadRequest, deniedCallback.StatusCode);
        Assert.DoesNotContain("m365dlg_", deniedHtml);
        Assert.Empty(await GetSessionsAsync(deniedFixture.Factory));
        using (var scope = deniedFixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            Assert.Equal(0, await db.DelegatedSessions.CountAsync());
            Assert.True(await db.AuditEvents.AnyAsync(entry =>
                entry.EventType == "delegated.authorization_failed" &&
                entry.ReasonCode == "delegated_user_not_allowed"));
        }

        var precedenceFixture = CreateFixture(extraConfig: new Dictionary<string, string?>
        {
            ["Gateway:DelegatedOAuth:AllowedUserObjectIds:0"] = TenantB,
        });
        using var ___precedence = precedenceFixture.Factory;
        precedenceFixture.OAuth.ExchangeResponder = (connection, _) => new DelegatedExchangeResult
        {
            Success = true,
            ProtectedTokenCache = RecordingDelegatedOAuthClient.FixtureProtectedCache,
            AccountId = "fixture-delegated-account.tenant",
            ObjectId = RecordingDelegatedOAuthClient.DefaultUserId,
            TenantId = connection.TenantId,
            GrantedScopes = new HashSet<string>(StringComparer.OrdinalIgnoreCase),
        };
        var precedenceReg = await CreateDelegatedRegistrationAsync(precedenceFixture.Factory);
        var precedenceStart = await StartFlowAsync(precedenceFixture.Factory, precedenceReg.AgentId);
        using var precedenceCallback = await PostCallbackAsync(precedenceFixture.Factory, precedenceStart.State, "denied-incomplete-consent-code");
        Assert.Equal(HttpStatusCode.BadRequest, precedenceCallback.StatusCode);
        using (var scope = precedenceFixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            Assert.Equal(0, await db.DelegatedSessions.CountAsync());
            Assert.Contains(await db.AuditEvents.AsNoTracking().ToListAsync(), entry =>
                entry.EventType == "delegated.authorization_failed" &&
                entry.ReasonCode == "delegated_user_not_allowed");
            Assert.DoesNotContain(await db.AuditEvents.AsNoTracking().ToListAsync(), entry =>
                entry.EventType == "delegated.authorization_failed" &&
                entry.ReasonCode == "delegated_consent_incomplete");
        }

        var allowedFixture = CreateFixture(extraConfig: new Dictionary<string, string?>
        {
            ["Gateway:DelegatedOAuth:AllowedUserObjectIds:0"] =
                RecordingDelegatedOAuthClient.DefaultUserId.ToUpperInvariant(),
        });
        using var __ = allowedFixture.Factory;
        var allowedReg = await CreateDelegatedRegistrationAsync(allowedFixture.Factory);
        var token = await IssueSessionAsync(allowedFixture.Factory, allowedFixture, allowedReg.AgentId, "allowed-user-code");
        Assert.StartsWith("m365dlg_", token);
        Assert.Single(await GetSessionsAsync(allowedFixture.Factory));
        var removedUserToken = DelegatedSessionTokens.GenerateToken();
        using (var scope = allowedFixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            var original = await db.DelegatedSessions.AsNoTracking().SingleAsync();
            db.DelegatedSessions.Add(new DelegatedSessionEntity
            {
                Id = DelegatedSessionTokens.GenerateSessionId(),
                TokenHash = DelegatedSessionTokens.HashToken(removedUserToken),
                AgentId = original.AgentId,
                ConnectionId = original.ConnectionId,
                TenantId = original.TenantId,
                UserObjectId = TenantB,
                UserPrincipalName = "removed.user@contoso.example",
                UserDisplayName = "Removed user fixture",
                ClientAppId = original.ClientAppId,
                MsalAccountId = original.MsalAccountId,
                ScopesJson = original.ScopesJson,
                ProtectedTokenCache = original.ProtectedTokenCache,
                CreatedAt = original.CreatedAt,
                ExpiresAt = original.ExpiresAt,
                RevokedAt = null,
            });
            await db.SaveChangesAsync();
        }
        using (var removedResponse = await PostMcpRawAsync(allowedFixture.Factory, removedUserToken))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, removedResponse.StatusCode);
        }
        using (var scope = allowedFixture.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<GatewayDbContext>();
            Assert.True(await db.AuditEvents.AnyAsync(entry =>
                entry.EventType == "auth.failure" &&
                entry.ReasonCode == "delegated_session_user_not_allowed"));
        }

        foreach (var invalid in new[] { "not-a-guid", "00000000-0000-0000-0000-000000000000x" })
        {
            var invalidFixture = CreateFixture(extraConfig: new Dictionary<string, string?>
            {
                ["Gateway:DelegatedOAuth:AllowedUserObjectIds:0"] = invalid,
            });
            using var ___ = invalidFixture.Factory;
            var error = Assert.Throws<InvalidOperationException>(() => invalidFixture.Factory.CreateClient());
            Assert.Contains("AllowedUserObjectIds", error.Message, StringComparison.Ordinal);
        }
    }
}
