using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using M365Gateway.Core.Auth;
using M365Gateway.Infrastructure.Security;
using M365Gateway.Infrastructure.Tools;
using M365Gateway.Tests.TestSupport;
using Xunit;

namespace M365Gateway.Tests;

/// <summary>
/// AGW-TOOL-005. POST /api/admin/connections/{id}/test reports, per catalog tool, whether the tool
/// is ready for the connection. Application connections are checked against the app roles in the
/// app-only token. Delegated and On-Behalf-Of consent is per user and is reported as unknown. Mock
/// connections are synthetic. The fake token provider below stands in for Microsoft Entra.
/// </summary>
[Trait("Category", "Security")]
public sealed class ToolReadinessPreflightTests
{
    private const string TokenFixture = "app-fixture-access-token-never-returned";
    private const string SecretFixture = "fixture-only-not-a-real-secret";

    private sealed class Harness(TestGatewayFactory factory, RecordingApplicationTokenProvider app) : IDisposable
    {
        public TestGatewayFactory Factory { get; } = factory;
        public RecordingApplicationTokenProvider App { get; } = app;
        public void Dispose() => Factory.Dispose();
    }

    private static Harness CreateHarness(IDictionary<string, string?>? extraConfig = null)
    {
        var app = new RecordingApplicationTokenProvider();
        var factory = new TestGatewayFactory(services =>
        {
            services.RemoveAll<IApplicationTokenProvider>();
            services.AddSingleton<IApplicationTokenProvider>(app);
        }, extraConfig);
        return new Harness(factory, app);
    }

    private static async Task<string> CreateConnectionAsync(HttpClient admin, string authenticationMode)
    {
        using var response = await admin.PostAsJsonAsync("/api/admin/connections", new
        {
            name = $"Preflight {authenticationMode} {Guid.NewGuid():N}",
            description = "AGW-TOOL-005 preflight fixture; no live tenant.",
            provider = "graph",
            tenantId = Guid.NewGuid().ToString(),
            tenantName = "Preflight fixture tenant",
            clientId = Guid.NewGuid().ToString(),
            authenticationMode,
        });
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Created, text);
        using var created = JsonDocument.Parse(text);
        return created.RootElement.GetProperty("id").GetString()!;
    }

    private static void ConfigureClientSecret(TestGatewayFactory factory, string connectionId)
    {
        var configuration = (IConfigurationRoot)factory.Services.GetRequiredService<IConfiguration>();
        configuration[$"Gateway:ConnectionCredentials:{connectionId}:ClientSecret"] = SecretFixture;
    }

    private static async Task<JsonDocument> PostConnectionTestAsync(HttpClient admin, string connectionId)
    {
        using var response = await admin.PostAsync($"/api/admin/connections/{connectionId}/test", null);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, text);
        Assert.DoesNotContain(TokenFixture, text, StringComparison.Ordinal);
        Assert.DoesNotContain(SecretFixture, text, StringComparison.Ordinal);
        return JsonDocument.Parse(text);
    }

    private static Dictionary<string, JsonElement> ReadinessByTool(JsonElement root)
    {
        var entries = root.GetProperty("toolReadiness").EnumerateArray().ToArray();
        return entries.ToDictionary(entry => entry.GetProperty("name").GetString()!, StringComparer.Ordinal);
    }

    private static string[] Strings(JsonElement entry, string property) =>
        entry.GetProperty(property).EnumerateArray().Select(item => item.GetString()!).ToArray();

    private static string StatusOf(Dictionary<string, JsonElement> readiness, string tool) =>
        readiness[tool].GetProperty("status").GetString()!;

    private static void AssertOneEntryPerCatalogTool(Dictionary<string, JsonElement> readiness)
    {
        Assert.Equal(
            ToolCatalog.Names.OrderBy(name => name, StringComparer.Ordinal),
            readiness.Keys.OrderBy(name => name, StringComparer.Ordinal));
    }

    private static string[] ApplicationCapableTools() =>
        ToolCatalog.All
            .Where(tool => tool.SupportedAuthenticationModes.Contains(AuthenticationMode.Application))
            .Select(tool => tool.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

    [Fact]
    public async Task Application_connection_lists_every_catalog_tool_once_and_marks_granted_tools_ready()
    {
        using var harness = CreateHarness();
        using var admin = harness.Factory.CreateAdminClient();
        var connectionId = await CreateConnectionAsync(admin, "Application");
        ConfigureClientSecret(harness.Factory, connectionId);

        using var document = await PostConnectionTestAsync(admin, connectionId);
        var root = document.RootElement;
        Assert.Equal(connectionId, root.GetProperty("connectionId").GetString());
        Assert.Equal("token_acquired", root.GetProperty("status").GetString());
        Assert.False(root.GetProperty("liveVerified").GetBoolean());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("errorCode").ValueKind);
        Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("summary").GetString()));

        var readiness = ReadinessByTool(root);
        AssertOneEntryPerCatalogTool(readiness);
        Assert.Equal(["Sites.Read.All"], Strings(readiness["m365_list_sites"], "requiredPermissions"));
        Assert.Equal("ready", StatusOf(readiness, "m365_list_sites"));
        Assert.Equal("ready", StatusOf(readiness, "m365_get_site"));
        Assert.Equal("ready", StatusOf(readiness, "m365_get_file_metadata"));
        Assert.Equal("ready", StatusOf(readiness, "m365_list_drives"));
        Assert.Empty(Strings(readiness["m365_list_sites"], "missingPermissions"));

        // Delegated-only tools have no application contract, so no app role can make them ready here.
        foreach (var tool in ToolCatalog.All.Where(t => !t.SupportedAuthenticationModes.Contains(AuthenticationMode.Application)))
        {
            Assert.Equal("not_supported", StatusOf(readiness, tool.Name));
            Assert.Empty(Strings(readiness[tool.Name], "requiredPermissions"));
        }

        Assert.Equal(1, harness.App.Calls);
        Assert.Contains("Files.Read.All", harness.App.LastPermissions);
        Assert.Contains("Sites.Read.All", harness.App.LastPermissions);
    }

    [Fact]
    public async Task Application_connection_names_the_missing_app_role_for_each_tool_that_needs_it()
    {
        using var harness = CreateHarness();
        harness.App.Responder = (_, _) => RecordingApplicationTokenProvider.Success(["Sites.Read.All"]);
        using var admin = harness.Factory.CreateAdminClient();
        var connectionId = await CreateConnectionAsync(admin, "Application");
        ConfigureClientSecret(harness.Factory, connectionId);

        using var document = await PostConnectionTestAsync(admin, connectionId);
        var readiness = ReadinessByTool(document.RootElement);

        Assert.Equal("token_acquired", document.RootElement.GetProperty("status").GetString());
        foreach (var tool in new[] { "m365_get_file_metadata", "m365_list_drives" })
        {
            Assert.Equal("missing_permission", StatusOf(readiness, tool));
            Assert.Equal(["Files.Read.All"], Strings(readiness[tool], "missingPermissions"));
            Assert.Equal("insufficient_application_permissions", readiness[tool].GetProperty("reasonCode").GetString());
            Assert.Contains("Files.Read.All", readiness[tool].GetProperty("reason").GetString()!, StringComparison.Ordinal);
        }
        Assert.Equal("ready", StatusOf(readiness, "m365_list_sites"));
        Assert.Equal("ready", StatusOf(readiness, "m365_get_site"));
        Assert.Empty(Strings(readiness["m365_get_site"], "missingPermissions"));
    }

    [Fact]
    public async Task Application_connection_with_no_granted_app_roles_reports_every_application_tool_missing()
    {
        using var harness = CreateHarness();
        harness.App.Responder = (_, _) => RecordingApplicationTokenProvider.Success([]);
        using var admin = harness.Factory.CreateAdminClient();
        var connectionId = await CreateConnectionAsync(admin, "Application");
        ConfigureClientSecret(harness.Factory, connectionId);

        using var document = await PostConnectionTestAsync(admin, connectionId);
        var readiness = ReadinessByTool(document.RootElement);

        foreach (var tool in ApplicationCapableTools())
        {
            Assert.Equal("missing_permission", StatusOf(readiness, tool));
            Assert.Equal(readiness[tool].GetProperty("requiredPermissions").EnumerateArray().Select(p => p.GetString()!).ToArray(),
                Strings(readiness[tool], "missingPermissions"));
        }
        Assert.DoesNotContain("ready", readiness.Values.Select(entry => entry.GetProperty("status").GetString()!));
    }

    [Fact]
    public async Task On_behalf_of_connection_reports_every_tool_unknown_and_never_ready_without_a_token_request()
    {
        using var harness = CreateHarness();
        using var admin = harness.Factory.CreateAdminClient();
        var connectionId = await CreateConnectionAsync(admin, "onBehalfOf");

        using var document = await PostConnectionTestAsync(admin, connectionId);
        var root = document.RootElement;
        Assert.Equal("unverified", root.GetProperty("status").GetString());
        Assert.Null(root.GetProperty("errorCode").GetString());

        var readiness = ReadinessByTool(root);
        AssertOneEntryPerCatalogTool(readiness);
        foreach (var entry in readiness.Values)
        {
            var status = entry.GetProperty("status").GetString();
            Assert.NotEqual("ready", status);
            Assert.NotEqual("missing_permission", status);
        }
        foreach (var tool in ToolCatalog.All.Where(t => t.SupportedAuthenticationModes.Contains(AuthenticationMode.OnBehalfOf)))
        {
            Assert.Equal("unknown", StatusOf(readiness, tool.Name));
            Assert.Equal("user_consent_not_verifiable", readiness[tool.Name].GetProperty("reasonCode").GetString());
            Assert.Contains("signed-in user", readiness[tool.Name].GetProperty("reason").GetString()!, StringComparison.Ordinal);
            Assert.Empty(Strings(readiness[tool.Name], "missingPermissions"));
        }
        Assert.Equal(0, harness.App.Calls);
    }

    [Fact]
    public async Task Interactive_delegated_connection_reports_every_tool_unknown_and_never_ready()
    {
        using var harness = CreateHarness(new Dictionary<string, string?>
        {
            ["Gateway:DelegatedOAuth:Enabled"] = "true",
            ["Gateway:DelegatedOAuth:RedirectUri"] = "https://gateway.test.invalid/oauth/delegated/callback",
        });
        using var admin = harness.Factory.CreateAdminClient();
        var connectionId = await CreateConnectionAsync(admin, "Delegated");

        using var document = await PostConnectionTestAsync(admin, connectionId);
        Assert.Equal("unverified", document.RootElement.GetProperty("status").GetString());

        var readiness = ReadinessByTool(document.RootElement);
        AssertOneEntryPerCatalogTool(readiness);
        Assert.DoesNotContain("ready", readiness.Values.Select(entry => entry.GetProperty("status").GetString()!));
        Assert.Equal("unknown", StatusOf(readiness, "m365_list_sites"));
        Assert.Equal("user_consent_not_verifiable", readiness["m365_list_sites"].GetProperty("reasonCode").GetString());
        Assert.Equal(0, harness.App.Calls);
    }

    [Fact]
    public async Task Disabled_connection_reports_readiness_unknown_and_requests_no_token()
    {
        using var harness = CreateHarness();
        using var admin = harness.Factory.CreateAdminClient();
        var connectionId = await CreateConnectionAsync(admin, "Application");
        ConfigureClientSecret(harness.Factory, connectionId);
        using (var disabled = await admin.PostAsync($"/api/admin/connections/{connectionId}/disable", null))
        {
            Assert.Equal(HttpStatusCode.OK, disabled.StatusCode);
        }

        using var document = await PostConnectionTestAsync(admin, connectionId);
        Assert.Equal("disabled", document.RootElement.GetProperty("status").GetString());

        var readiness = ReadinessByTool(document.RootElement);
        AssertOneEntryPerCatalogTool(readiness);
        Assert.Equal("unknown", StatusOf(readiness, "m365_list_sites"));
        Assert.Equal("connection_disabled", readiness["m365_list_sites"].GetProperty("reasonCode").GetString());
        Assert.Equal("not_supported", StatusOf(readiness, "m365_list_mail_metadata"));
        Assert.Equal(0, harness.App.Calls);
    }

    [Fact]
    public async Task Unconfigured_credential_reports_readiness_unknown_and_requests_no_token()
    {
        using var harness = CreateHarness();
        using var admin = harness.Factory.CreateAdminClient();
        var connectionId = await CreateConnectionAsync(admin, "Application");

        using var document = await PostConnectionTestAsync(admin, connectionId);
        Assert.Equal("unconfigured", document.RootElement.GetProperty("status").GetString());
        Assert.Equal("credential_not_configured", document.RootElement.GetProperty("errorCode").GetString());

        var readiness = ReadinessByTool(document.RootElement);
        AssertOneEntryPerCatalogTool(readiness);
        foreach (var tool in ApplicationCapableTools())
        {
            Assert.Equal("unknown", StatusOf(readiness, tool));
            Assert.Equal("credential_not_configured", readiness[tool].GetProperty("reasonCode").GetString());
        }
        Assert.Equal(0, harness.App.Calls);
    }

    [Fact]
    public async Task Unusable_credential_file_reports_its_safe_code_for_every_application_tool_without_a_token_request()
    {
        using var harness = CreateHarness();
        using var admin = harness.Factory.CreateAdminClient();
        var connectionId = await CreateConnectionAsync(admin, "Application");
        var configuration = (IConfigurationRoot)harness.Factory.Services.GetRequiredService<IConfiguration>();
        configuration[$"Gateway:ConnectionCredentials:{connectionId}:Kind"] = "ClientCertificate";
        configuration[$"Gateway:ConnectionCredentials:{connectionId}:CertificatePath"] = Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.pem");

        using var document = await PostConnectionTestAsync(admin, connectionId);
        Assert.Equal("failed", document.RootElement.GetProperty("status").GetString());
        Assert.Equal("credential_file_unavailable", document.RootElement.GetProperty("errorCode").GetString());

        var readiness = ReadinessByTool(document.RootElement);
        foreach (var tool in ApplicationCapableTools())
        {
            Assert.Equal("unknown", StatusOf(readiness, tool));
            Assert.Equal("credential_file_unavailable", readiness[tool].GetProperty("reasonCode").GetString());
        }
        Assert.Equal(0, harness.App.Calls);
    }

    [Fact]
    public async Task Token_refusal_reports_its_safe_code_and_message_as_unknown_readiness()
    {
        using var harness = CreateHarness();
        const string safeMessage = "Microsoft Entra requires additional user or admin consent for this operation.";
        harness.App.Responder = (_, _) => RecordingApplicationTokenProvider.Fail("consent_required", safeMessage);
        using var admin = harness.Factory.CreateAdminClient();
        var connectionId = await CreateConnectionAsync(admin, "Application");
        ConfigureClientSecret(harness.Factory, connectionId);

        using var document = await PostConnectionTestAsync(admin, connectionId);
        Assert.Equal("failed", document.RootElement.GetProperty("status").GetString());
        Assert.Equal("consent_required", document.RootElement.GetProperty("errorCode").GetString());
        Assert.Equal(safeMessage, document.RootElement.GetProperty("summary").GetString());

        var readiness = ReadinessByTool(document.RootElement);
        foreach (var tool in ApplicationCapableTools())
        {
            Assert.Equal("unknown", StatusOf(readiness, tool));
            Assert.Equal("consent_required", readiness[tool].GetProperty("reasonCode").GetString());
            Assert.Equal(safeMessage, readiness[tool].GetProperty("reason").GetString());
        }
    }

    [Fact]
    public async Task Unexpected_token_failure_returns_a_safe_code_and_never_the_raw_error_text()
    {
        using var harness = CreateHarness();
        const string rawText = "raw-entra-text-fixture-never-returned";
        harness.App.Responder = (_, _) => throw new InvalidOperationException(rawText);
        using var admin = harness.Factory.CreateAdminClient();
        var connectionId = await CreateConnectionAsync(admin, "Application");
        ConfigureClientSecret(harness.Factory, connectionId);

        using var response = await admin.PostAsync($"/api/admin/connections/{connectionId}/test", null);
        var text = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain(rawText, text, StringComparison.Ordinal);

        using var document = JsonDocument.Parse(text);
        Assert.Equal("failed", document.RootElement.GetProperty("status").GetString());
        Assert.Equal("token_acquisition_failed", document.RootElement.GetProperty("errorCode").GetString());
        Assert.Equal("The application token could not be acquired.", document.RootElement.GetProperty("summary").GetString());
        var readiness = ReadinessByTool(document.RootElement);
        Assert.Equal("unknown", StatusOf(readiness, "m365_list_sites"));
        Assert.Equal("token_acquisition_failed", readiness["m365_list_sites"].GetProperty("reasonCode").GetString());
    }

    [Fact]
    public async Task Mock_connection_reports_every_tool_as_synthetic_and_requests_no_token()
    {
        using var harness = CreateHarness();
        using var admin = harness.Factory.CreateAdminClient();
        using var list = await admin.GetAsync("/api/admin/connections");
        using var listed = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
        var mock = listed.RootElement.EnumerateArray().Single(c => c.GetProperty("provider").GetString() == "mock");
        var mockId = mock.GetProperty("id").GetString()!;

        using var document = await PostConnectionTestAsync(admin, mockId);
        Assert.Equal("synthetic_ok", document.RootElement.GetProperty("status").GetString());
        Assert.False(document.RootElement.GetProperty("liveVerified").GetBoolean());

        var readiness = ReadinessByTool(document.RootElement);
        AssertOneEntryPerCatalogTool(readiness);
        // A mock connection runs only MockDelegated. Work IQ tools (AGW-WIQ-001) need WorkIqDelegated, so they are not supported
        // on it, and the report says so rather than calling them synthetic.
        foreach (var (name, entry) in readiness)
        {
            var expected = ToolCatalog.Get(name).Provider == ToolCatalog.WorkIqProviderFamily ? "not_supported" : "synthetic";
            Assert.Equal(expected, entry.GetProperty("status").GetString());
        }
        Assert.Equal(0, harness.App.Calls);
    }
}
