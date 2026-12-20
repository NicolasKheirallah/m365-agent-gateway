using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using M365Gateway.Infrastructure.Security;
using M365Gateway.Infrastructure.Tools;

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

    private const string KeyRingCertificatePassword = "synthetic-test-password";

    /// <summary>One synthetic key-ring certificate per test process.</summary>
    private static readonly Lazy<string> KeyRingCertificate = new(() =>
    {
        var directory = Path.Combine(Path.GetTempPath(), "m365-gateway-tests");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"keyring-{Guid.NewGuid():N}.pfx");
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=M365GatewayTestKeyRing", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(2));
        File.WriteAllBytes(path, certificate.Export(X509ContentType.Pfx, KeyRingCertificatePassword));
        AppDomain.CurrentDomain.ProcessExit += (_, _) => File.Delete(path);
        return path;
    });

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
            ["Gateway:Admin:AllowBootstrapKey"] = "true",
            ["Gateway:DevSeedAgentKey"] = AgentKey,
            ["Gateway:DevSeedReadOnlyAgentKey"] = ReadOnlyKey,
            ["Gateway:Policy:Engine"] = "BuiltIn",
            ["Gateway:Entra:GatewayAudience"] = TestAudience,
            ["Gateway:Entra:AllowedClientIds:0"] = TestClientId,
            ["Gateway:Entra:ApiScope"] = "access_as_user",
            ["Logging:LogLevel:Default"] = "Warning",
            ["Logging:LogLevel:Microsoft.AspNetCore"] = "Error",
        };
        if (_environmentName == "Production")
        {
            // A valid production baseline. Production refuses to start without these protections
            // (ProductionRequirements) and without the other rules in GatewayConfigurationValidator.
            settings["Gateway:Admin:BootstrapKey"] = string.Empty;
            settings["Gateway:Admin:AllowBootstrapKey"] = "false";
            settings["Gateway:DeploymentMode"] = "SingleNode";
            settings["Gateway:PublicBaseUrl"] = "https://gateway.test.invalid";
            settings["Gateway:Entra:AdminTenantIds:0"] = ToolCatalog.MockTenantId;
            settings["Gateway:AgentKeys:MaxAgeDays"] = "90";
            settings["Gateway:DataProtection:CertificatePath"] = KeyRingCertificate.Value;
            settings["Gateway:DataProtection:CertificatePassword"] = KeyRingCertificatePassword;
            if (ExtraConfig.TryGetValue("Gateway:Admin:AllowBootstrapKey", out var allowed) && allowed == "true")
            {
                settings["Gateway:Admin:BootstrapKey"] = AdminKey;
            }
        }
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
