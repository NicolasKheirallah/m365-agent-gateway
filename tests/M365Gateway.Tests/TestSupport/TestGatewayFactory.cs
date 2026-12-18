using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using M365Gateway.Infrastructure.Security;

namespace M365Gateway.Tests.TestSupport;

/// <summary>
/// Isolated in-process gateway for tests. Uses a unique SQLite file and data-protection key
/// ring, deterministic time, and synthetic demo seed. It never contacts Microsoft 365.
/// </summary>
public sealed class TestGatewayFactory : WebApplicationFactory<Program>
{
    public const string TestAudience = "api://m365-gateway-tests";
    public const string TestClientId = "aaaaaaaa-1111-4111-8111-aaaaaaaaaaaa";

    public TestGatewayFactory(
        Action<IServiceCollection>? configureServices = null,
        IDictionary<string, string?>? extraConfig = null,
        string environmentName = "Development")
    {
        _configureServices = configureServices;
        _environmentName = environmentName;
        Clock = new MutableTimeProvider(new DateTimeOffset(2026, 12, 18, 21, 0, 0, TimeSpan.Zero));
        DataDirectory = Path.Combine(Path.GetTempPath(), "m365-gateway-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(DataDirectory);
        AdminKey = AgentKeyService.GenerateAdminKey();
        AgentKey = AgentKeyService.GenerateAgentKey();
        ReadOnlyKey = AgentKeyService.GenerateAgentKey();
        ExtraConfig = extraConfig ?? new Dictionary<string, string?>();
    }

    private readonly Action<IServiceCollection>? _configureServices;
    private readonly string _environmentName;
    public MutableTimeProvider Clock { get; }
    public string DataDirectory { get; }
    public string AdminKey { get; }
    public string AgentKey { get; }
    public string ReadOnlyKey { get; }
    public IDictionary<string, string?> ExtraConfig { get; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(_environmentName);
        var settings = new Dictionary<string, string?>
        {
            ["Gateway:DataDirectory"] = DataDirectory,
            ["ConnectionStrings:Gateway"] = $"Data Source={Path.Combine(DataDirectory, "gateway.db")};Pooling=False",
            ["Gateway:Admin:BootstrapKey"] = AdminKey,
            ["Gateway:DevSeedAgentKey"] = AgentKey,
            ["Gateway:DevSeedReadOnlyAgentKey"] = ReadOnlyKey,
            ["Gateway:Policy:Engine"] = "BuiltIn",
            ["Gateway:Entra:GatewayAudience"] = TestAudience,
            ["Gateway:Entra:AllowedClientIds:0"] = TestClientId,
            ["Gateway:Entra:ApiScope"] = "access_as_user",
            ["Logging:LogLevel:Default"] = "Warning",
            ["Logging:LogLevel:Microsoft.AspNetCore"] = "Error",
        };
        foreach (var (key, value) in ExtraConfig) settings[key] = value;

        // UseSetting is applied to host configuration before Program reads connection and
        // identity settings during service registration. ConfigureAppConfiguration alone is
        // too late for eagerly-read bootstrap settings in WebApplicationFactory.
        foreach (var (key, value) in settings)
        {
            builder.UseSetting(key, value ?? string.Empty);
        }
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(settings));
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Clock);
            _configureServices?.Invoke(services);
        });
    }

    public HttpClient CreateAdminClient()
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", AdminKey);
        return client;
    }

    public HttpClient CreateAgentClient(string? key = null)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key ?? AgentKey);
        return client;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        try
        {
            if (Directory.Exists(DataDirectory)) Directory.Delete(DataDirectory, recursive: true);
        }
        catch (IOException)
        {
            // Leaving a test temp directory is harmless; never fail a test run during cleanup.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
