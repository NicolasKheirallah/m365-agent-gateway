using Microsoft.AspNetCore.DataProtection;
using System.Security.Cryptography.X509Certificates;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using M365Gateway.Core.Providers;
using M365Gateway.Infrastructure.Admin;
using M365Gateway.Infrastructure.Approvals;
using M365Gateway.Infrastructure.Audit;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.Controls;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Lifecycle;
using M365Gateway.Infrastructure.Notifications;
using M365Gateway.Infrastructure.Policy;
using M365Gateway.Infrastructure.Providers;
using M365Gateway.Infrastructure.Quotas;
using M365Gateway.Infrastructure.RateLimiting;
using M365Gateway.Infrastructure.Security;
using M365Gateway.Infrastructure.Tools;
using M365Gateway.Infrastructure.WorkIq;

namespace M365Gateway.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddGatewayInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration,
        string contentRootPath)
    {
        services.AddOptions<GatewaySettings>()
            .Bind(configuration.GetSection(GatewaySettings.SectionName))
            .PostConfigure(s =>
            {
                if (string.IsNullOrWhiteSpace(s.DataDirectory)) s.DataDirectory = "data";
                if (!Path.IsPathRooted(s.DataDirectory))
                {
                    s.DataDirectory = Path.GetFullPath(Path.Combine(contentRootPath, s.DataDirectory));
                }
            });

        var dataDirectory = configuration[$"{GatewaySettings.SectionName}:DataDirectory"] ?? "data";
        if (!Path.IsPathRooted(dataDirectory)) dataDirectory = Path.GetFullPath(Path.Combine(contentRootPath, dataDirectory));
        var dataDirectoryExisted = Directory.Exists(dataDirectory);
        Directory.CreateDirectory(dataDirectory);
        if (!dataDirectoryExisted && !OperatingSystem.IsWindows())
        {
            try
            {
                File.SetUnixFileMode(dataDirectory,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Warning: could not restrict data directory permissions for '{dataDirectory}'. Ensure only the gateway service account can read the database and Data Protection keys.");
            }
        }
        else if (dataDirectoryExisted && !OperatingSystem.IsWindows())
        {
            try
            {
                if (UnixDataDirectoryPermissions.HasGroupOrOtherAccess(File.GetUnixFileMode(dataDirectory)))
                {
                    Console.Error.WriteLine($"Warning: existing data directory '{dataDirectory}' permits group or other access. Verify only the gateway service account and authorized backup administrators can read the database and Data Protection keys.");
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Warning: could not inspect permissions on existing data directory '{dataDirectory}'. Verify access is limited to the gateway service account.");
            }
        }

        var storage = configuration.GetSection($"{GatewaySettings.SectionName}:Storage").Get<StorageSettings>() ?? new StorageSettings();
        var storageProvider = storage.Provider?.Trim() ?? "Sqlite";
        var connectionString = !string.IsNullOrWhiteSpace(storage.ConnectionString)
            ? storage.ConnectionString
            : configuration.GetConnectionString("Gateway");

        if (string.Equals(storageProvider, "PostgreSql", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                throw new InvalidOperationException("Gateway:Storage:ConnectionString (or ConnectionStrings:Gateway) is required when Gateway:Storage:Provider is PostgreSql.");
            }
            services.AddDbContext<GatewayDbContext>(options => options.UseNpgsql(connectionString));
        }
        else
        {
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                connectionString = $"Data Source={Path.Combine(dataDirectory, "gateway.db")};Default Timeout=30;Foreign Keys=True";
            }
            services.AddDbContext<GatewayDbContext>(options => options.UseSqlite(connectionString));
        }

        var keyRing = services.AddDataProtection()
            .SetApplicationName("M365Gateway")
            .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(dataDirectory, "keys")));
        var dataProtection = configuration.GetSection($"{GatewaySettings.SectionName}:DataProtection").Get<DataProtectionSettings>()
            ?? new DataProtectionSettings();
        if (!string.IsNullOrWhiteSpace(dataProtection.CertificatePath))
        {
            var certificatePath = Path.IsPathRooted(dataProtection.CertificatePath)
                ? dataProtection.CertificatePath
                : Path.GetFullPath(Path.Combine(contentRootPath, dataProtection.CertificatePath));
            if (!File.Exists(certificatePath))
            {
                throw new InvalidOperationException("Gateway:DataProtection:CertificatePath does not identify an existing certificate file.");
            }
            X509Certificate2 certificate;
            try
            {
                // macOS does not support EphemeralKeySet for PKCS#12; avoid importing the private key
                // into the operating-system key store on platforms where ephemeral loading is supported.
                var keyStorageFlags = OperatingSystem.IsMacOS()
                    ? X509KeyStorageFlags.DefaultKeySet
                    : X509KeyStorageFlags.EphemeralKeySet;
                certificate = X509CertificateLoader.LoadPkcs12FromFile(
                    certificatePath, dataProtection.CertificatePassword, keyStorageFlags);
            }
            catch (System.Security.Cryptography.CryptographicException ex)
            {
                throw new InvalidOperationException(
                    "Gateway:DataProtection:CertificatePath could not be loaded as PKCS#12. Verify the certificate file and CertificatePassword.", ex);
            }
            if (!certificate.HasPrivateKey)
            {
                throw new InvalidOperationException("Gateway:DataProtection:CertificatePath must identify a certificate with a private key.");
            }
            var now = DateTimeOffset.UtcNow;
            if (now < certificate.NotBefore || now > certificate.NotAfter)
            {
                throw new InvalidOperationException("Gateway:DataProtection:CertificatePath certificate is outside its validity period.");
            }
            keyRing.ProtectKeysWithCertificate(certificate);
        }
        else if (dataProtection.RequireEncryptedKeyRing)
        {
            throw new InvalidOperationException("Gateway:DataProtection:RequireEncryptedKeyRing requires CertificatePath and CertificatePassword for a private-key certificate.");
        }
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IPayloadProtector, DataProtectionPayloadProtector>();
        services.AddSingleton<AuditChainGate>();
        services.AddSingleton<GatewayShutdownCoordinator>();
        services.AddHostedService<GatewayShutdownService>();
        // The host waits at most this long for every hosted service to stop. It covers the drain, the forced stop and a margin.
        var shutdown = configuration.GetSection($"{GatewaySettings.SectionName}:Shutdown").Get<ShutdownSettings>() ?? new ShutdownSettings();
        services.Configure<Microsoft.Extensions.Hosting.HostOptions>(options =>
            options.ShutdownTimeout = TimeSpan.FromSeconds(shutdown.DrainSeconds + shutdown.ForceStopGraceSeconds + 10));
        // Audit checkpoints and retention (AGW-OBS-002, AGW-OBS-004). The options read the signing key now, so a bad key stops startup.
        var auditSettings = configuration.GetSection($"{GatewaySettings.SectionName}:Audit").Get<AuditSettings>() ?? new AuditSettings();
        services.AddSingleton(AuditChainOptionsFactory.Create(auditSettings, contentRootPath));
        services.AddSingleton(auditSettings.Checkpoints);
        services.AddSingleton(auditSettings.Retention);
        services.AddScoped<AuditService>();
        services.AddScoped<IAuditService>(sp => sp.GetRequiredService<AuditService>());
        services.AddScoped<AuditCheckpointService>();
        services.AddScoped<AuditRetentionService>();
        services.AddScoped<AuditIdentityRetention>();
        services.AddHostedService<AuditMaintenanceWorker>();
        // SIEM streaming (AGW-OBS-003). Off by default. Its client uses the approval webhook's address policy: no redirects,
        // no proxy, and every resolved address checked at connect time.
        var siemSettings = configuration.GetSection($"{GatewaySettings.SectionName}:AuditSiem").Get<AuditSiemSettings>() ?? new AuditSiemSettings();
        services.AddSingleton(siemSettings);
        services.AddScoped<AuditSiemDeliverer>();
        services.AddHostedService<AuditSiemWorker>();
        services.AddHttpClient(AuditSiemDeliverer.HttpClientName, client => client.Timeout = TimeSpan.FromSeconds(siemSettings.TimeoutSeconds))
            .ConfigurePrimaryHttpMessageHandler(() => WebhookAddressPolicy.CreateHandler(siemSettings.AllowPrivateAddresses));
        services.AddScoped<ApprovalService>();
        services.AddScoped<AgentQuotaService>();
        services.AddHostedService<ApprovalExpiryWorker>();
        services.AddSingleton<ApprovalNotificationQueue>();
        services.AddSingleton<IApprovalWebhookSender, ApprovalWebhookSender>();
        services.AddHostedService<ApprovalWebhookWorker>();
        services.AddHttpClient(ApprovalWebhookSender.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(sp => WebhookAddressPolicy.CreateHandler(
                sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<GatewaySettings>>().Value.ApprovalWebhook.AllowPrivateAddresses));
        var redis = configuration.GetSection($"{GatewaySettings.SectionName}:Redis").Get<RedisSettings>() ?? new RedisSettings();
        if (!string.IsNullOrWhiteSpace(redis.ConnectionString))
        {
            services.AddSingleton<StackExchange.Redis.IConnectionMultiplexer>(_ =>
            {
                var opts = StackExchange.Redis.ConfigurationOptions.Parse(redis.ConnectionString);
                opts.AbortOnConnectFail = false;
                return StackExchange.Redis.ConnectionMultiplexer.Connect(opts);
            });
            services.AddSingleton<IDistributedCounterStore, RedisDistributedCounterStore>();
            services.AddSingleton<IRateLimiter>(sp =>
                new DistributedFixedWindowRateLimiter(
                    sp.GetRequiredService<IDistributedCounterStore>(),
                    $"{redis.KeyPrefix}rl:"));
            services.AddSingleton(sp =>
                new RedisDistributedRefreshLock(
                    sp.GetRequiredService<StackExchange.Redis.IConnectionMultiplexer>(),
                    $"{redis.KeyPrefix}refresh-lock:",
                    TimeSpan.FromSeconds(Math.Clamp(redis.LockTimeoutSeconds, 5, 300))));
        }
        else
        {
            services.AddSingleton<IRateLimiter, InMemoryRateLimiter>();
        }
        services.AddSingleton<IAgentConcurrencyLimiter, InMemoryAgentConcurrencyLimiter>();

        services.AddHttpClient(OpaPolicyEvaluator.HttpClientName, client => client.Timeout = Timeout.InfiniteTimeSpan);
        services.AddSingleton<IEntraConfigurationSource, EntraConfigurationSource>();
        services.AddSingleton<EntraTokenValidator>();
        services.AddSingleton<BootstrapAdminProvider>();
        services.AddSingleton<MsalClientApplicationFactory>();
        services.AddScoped<MsalConnectionTokenService>();
        services.AddScoped<IOnBehalfOfTokenProvider>(sp => sp.GetRequiredService<MsalConnectionTokenService>());
        services.AddScoped<IApplicationTokenProvider>(sp => sp.GetRequiredService<MsalConnectionTokenService>());
        services.AddScoped<IDelegatedOAuthClient, MsalDelegatedOAuthClient>();
        services.AddScoped<IDelegatedTokenProvider>(sp => sp.GetRequiredService<MsalConnectionTokenService>());
        // AGW-WIQ-001: the on-behalf-of exchange for the fixed Work IQ scope. Used only by connections of provider "workiq".
        services.AddScoped<IWorkIqOnBehalfOfTokenProvider>(sp => sp.GetRequiredService<MsalConnectionTokenService>());
        services.AddSingleton<DelegatedSessionRefreshLock>();
        services.AddSingleton<ClientIpResolver>();
        services.AddSingleton<AuthenticationFailureAuditLimiter>();
        services.AddSingleton<PreAuthenticationRateLimiter>();
        services.AddScoped<DelegatedOAuthService>();
        services.AddHostedService<DelegatedSessionMaintenanceWorker>();

        services.AddSingleton<BuiltInPolicyEvaluator>();
        services.AddSingleton<OpaPolicyEvaluator>();
        services.AddSingleton<IPolicyEngine, PolicyEngine>();
        services.AddSingleton<PaginationCursorService>();
        services.AddSingleton<MockMicrosoft365Provider>();
        services.AddSingleton<GraphMicrosoft365Provider>();
        services.AddSingleton<IMicrosoft365Provider>(sp => sp.GetRequiredService<MockMicrosoft365Provider>());
        services.AddSingleton<IMicrosoft365Provider>(sp => sp.GetRequiredService<GraphMicrosoft365Provider>());
        // AGW-WIQ-001: the Work IQ provider. Redirects are refused by the client itself, so the handler must not follow them.
        services.AddHttpClient(WorkIqToolProvider.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
        services.AddSingleton<IMicrosoft365Provider, WorkIqToolProvider>();
        // Per-connection outage breaker for real provider calls (AGW-PERF-005). Its state is per process.
        services.AddSingleton(sp => new GraphCircuitBreaker(sp.GetRequiredService<TimeProvider>()));
        // Versioned cache of agent, connection and policy rows for authorization (AGW-PERF-003).
        services.AddSingleton<RegistryCache>();
        services.AddSingleton<IProviderRegistry, ProviderRegistry>();
        services.AddScoped<IToolExecutionPipeline, ToolExecutionPipeline>();
        services.AddScoped<RegistryService>();
        services.AddScoped<PolicyChangeService>();
        services.AddSingleton<GatewayControlStateService>();
        services.AddScoped<PolicySimulationService>();
        services.AddSingleton<PolicyDocumentCache>();
        services.AddScoped<PolicyImpactService>();
        services.AddScoped<AgentEffectiveAccessService>();

        return services;
    }
}
