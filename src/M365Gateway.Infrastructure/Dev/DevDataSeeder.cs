using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Policy;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Audit;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Policy;
using M365Gateway.Infrastructure.Security;
using M365Gateway.Infrastructure.Tools;

namespace M365Gateway.Infrastructure.Dev;

/// <summary>
/// Deterministic synthetic tenant seed for local development and tests. Never runs in
/// Production. Generated agent keys are written with owner-only permissions under data/ and
/// are never logged or committed.
/// </summary>
public static class DevDataSeeder
{
    public const string ReadOnlyAgentId = "agt_demo_readonly";
    public const string StandardAgentId = "agt_demo_standard";
    public const string MockConnectionId = "conn_mock_contoso";

    public static bool ShouldSeed(IHostEnvironment environment, GatewaySettings settings) =>
        !environment.IsProduction() &&
        (environment.IsDevelopment() ||
         string.Equals(settings.DeploymentMode, "LocalDeveloper", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(settings.DeploymentMode, "Demo", StringComparison.OrdinalIgnoreCase));

    public static async Task EnsureDatabaseAsync(IServiceProvider services, CancellationToken cancellationToken = default)
    {
        await GatewayDatabaseBootstrapper.MigrateAsync(services, cancellationToken);
    }

    public static async Task SeedAsync(IServiceProvider services, IHostEnvironment environment, IConfiguration configuration, CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var provider = scope.ServiceProvider;
        var settings = provider.GetRequiredService<IOptions<GatewaySettings>>().Value;
        if (!ShouldSeed(environment, settings)) return;

        var logger = provider.GetRequiredService<ILoggerFactory>().CreateLogger("DevDataSeeder");
        var db = provider.GetRequiredService<GatewayDbContext>();
        await GatewayDatabaseBootstrapper.MigrateAsync(services, cancellationToken);
        if (await db.Connections.AnyAsync(cancellationToken) ||
            await db.Policies.AnyAsync(cancellationToken) ||
            await db.Agents.AnyAsync(cancellationToken))
        {
            logger.LogInformation("Demo seed skipped because registry data already exists.");
            return;
        }

        Directory.CreateDirectory(settings.DataDirectory);
        var now = provider.GetRequiredService<TimeProvider>().GetUtcNow();

        db.Connections.Add(new ConnectionEntity
        {
            Id = MockConnectionId,
            Name = "Contoso synthetic demo (mock)",
            Description = "Synthetic-only local connection. No Microsoft 365 calls are made and no tenant consent is represented.",
            Provider = "mock",
            TenantId = ToolCatalog.MockTenantId,
            TenantName = "Contoso (Synthetic)",
            ClientId = ToolCatalog.MockClientId,
            AuthenticationMode = AuthenticationMode.MockDelegated,
            CredentialReference = string.Empty,
            GraphBaseUrl = string.Empty,
            SimulatedDelegatedPermissionsJson = JsonSerializer.Serialize(ToolCatalog.AllDelegatedPermissions.OrderBy(p => p, StringComparer.Ordinal).ToArray()),
            Status = ConnectionStatus.Active,
            CreatedAt = now,
            UpdatedAt = now,
        });

        // The demo agents keep the original eleven tools. The lookup tools (AGW-GRAPH-006, AGW-TMO-004) are not added
        // here, so a freshly seeded demo agent is assigned no new tool and requests no new sign-in scope.
        var demoToolNames = new[]
        {
            "m365_user_profile", "m365_search_files", "m365_get_file_metadata", "m365_list_sites", "m365_get_site",
            "m365_list_drives", "m365_list_calendar_events", "m365_list_mail_metadata", "m365_get_message_metadata",
            "m365_send_email", "m365_post_teams_message",
        };
        var readToolNames = ToolCatalog.All.Where(t => t.Operation == ToolOperation.Read && demoToolNames.Contains(t.Name)).Select(t => t.Name).ToArray();
        var allToolNames = demoToolNames;
        var readOnlyDoc = BuildDocument(
            "Deny-by-default read-only access for the synthetic demo tenant.",
            readToolNames,
            [new PolicyRule
            {
                Id = "allow-reads",
                Effect = RuleEffect.Allow,
                Tools = ["*"],
                Operations = [ToolOperation.Read],
                RiskLevels = [ToolRisk.Low, ToolRisk.Medium],
                DataSensitivities = [DataSensitivity.Public, DataSensitivity.Internal, DataSensitivity.Confidential],
            }],
            new Dictionary<string, int> { ["read"] = 60, ["search"] = 30, ["write"] = 5 });
        var standardDoc = BuildDocument(
            "Read access plus explicitly approved email and Teams writes. Every write requires human approval.",
            allToolNames,
            [
                new PolicyRule
                {
                    Id = "allow-reads",
                    Effect = RuleEffect.Allow,
                    Tools = ["*"],
                    Operations = [ToolOperation.Read],
                    RiskLevels = [ToolRisk.Low, ToolRisk.Medium],
                    DataSensitivities = [DataSensitivity.Public, DataSensitivity.Internal, DataSensitivity.Confidential],
                },
                new PolicyRule
                {
                    Id = "allow-approval-bound-writes",
                    Effect = RuleEffect.Allow,
                    Tools = ["m365_send_email", "m365_post_teams_message"],
                    Operations = [ToolOperation.Write],
                    RiskLevels = [ToolRisk.Low, ToolRisk.Medium, ToolRisk.High],
                    DataSensitivities = [DataSensitivity.Public, DataSensitivity.Internal, DataSensitivity.Confidential],
                },
            ],
            new Dictionary<string, int> { ["read"] = 60, ["search"] = 30, ["write"] = 10 });
        var strictDoc = BuildDocument(
            "Internal-only discovery: user profile, site discovery, and drive listing. No mail, calendar, or file search.",
            ["m365_user_profile", "m365_list_sites", "m365_get_site", "m365_list_drives"],
            [new PolicyRule
            {
                Id = "allow-internal-discovery",
                Effect = RuleEffect.Allow,
                Tools = ["*"],
                Operations = [ToolOperation.Read],
                RiskLevels = [ToolRisk.Low],
                DataSensitivities = [DataSensitivity.Public, DataSensitivity.Internal],
            }],
            new Dictionary<string, int> { ["read"] = 30, ["search"] = 10, ["write"] = 1 });

        var policies = new (string Id, string Name, string Description, PolicyDocument Doc)[]
        {
            ("pol_read_only", "read-only-standard", "Synthetic demo read-only policy.", readOnlyDoc),
            ("pol_standard", "standard-with-approvals", "Synthetic demo read/write policy with mandatory approvals.", standardDoc),
            ("pol_strict", "strict-internal", "Synthetic demo least-privilege discovery policy.", strictDoc),
        };
        foreach (var policy in policies)
        {
            var json = PolicyJson.Serialize(policy.Doc);
            var validation = PolicyValidator.Validate(policy.Doc);
            if (!validation.IsValid)
            {
                throw new InvalidOperationException($"Seed policy '{policy.Name}' is invalid: {string.Join(" ", validation.Errors)}");
            }
            db.Policies.Add(new PolicyEntity
            {
                Id = policy.Id,
                Name = policy.Name,
                Description = policy.Description,
                Version = 1,
                DocumentJson = json,
                IsActive = true,
                CreatedAt = now,
                CreatedBy = "dev-seed",
                UpdatedAt = now,
                UpdatedBy = "dev-seed",
            });
            db.PolicyRevisions.Add(new PolicyRevisionEntity
            {
                PolicyId = policy.Id,
                Version = 1,
                DocumentJson = json,
                CreatedAt = now,
                CreatedBy = "dev-seed",
                ChangeNote = "Seeded local synthetic demo policy.",
            });
        }

        var readOnlyKey = ResolveSeedKey(configuration, settings.DataDirectory, "Gateway:DevSeedReadOnlyAgentKey", "dev-readonly-agent-key", logger);
        var standardKey = ResolveSeedKey(configuration, settings.DataDirectory, "Gateway:DevSeedAgentKey", "dev-agent-key", logger);
        db.Agents.AddRange(
            NewAgent(ReadOnlyAgentId, "Demo Read-only Agent", "Synthetic demo agent restricted to read-only tools.", "pol_read_only", readToolNames, readOnlyKey, now),
            NewAgent(StandardAgentId, "Demo Standard Agent", "Synthetic demo agent for read tools and approval-bound writes.", "pol_standard", allToolNames, standardKey, now));

        await db.SaveChangesAsync(cancellationToken);
        logger.LogInformation("Seeded synthetic demo tenant, three policies, and two local demo agents. Keys are in {DataDirectory} with owner-only permissions and are not logged.", settings.DataDirectory);

        var audit = provider.GetRequiredService<IAuditService>();
        await audit.AppendAsync(new AuditDraft
        {
            EventType = "system.demo_seeded",
            ActorType = "System",
            ActorId = "dev-seed",
            TenantId = ToolCatalog.MockTenantId,
            Outcome = "completed",
            Metadata = new Dictionary<string, string>
            {
                ["provider"] = "mock",
                ["isSynthetic"] = "true",
                ["policies"] = "3",
                ["agents"] = "2",
            },
        }, cancellationToken);
    }

    private static AgentEntity NewAgent(string id, string name, string description, string policyId, string[] tools, string rawKey, DateTimeOffset now) => new()
    {
        Id = id,
        Name = name,
        Description = description,
        Owner = "Local developer",
        ClientType = "mcp-client",
        ConnectionId = MockConnectionId,
        PolicyId = policyId,
        AllowedToolsJson = JsonSerializer.Serialize(tools),
        AllowedTenantsJson = JsonSerializer.Serialize(new[] { ToolCatalog.MockTenantId }),
        KeyHash = AgentKeyService.HashKey(rawKey),
        KeyPrefix = AgentKeyService.PrefixForDisplay(rawKey),
        Status = AgentStatus.Active,
        CreatedAt = now,
        UpdatedAt = now,
    };

    private static string ResolveSeedKey(IConfiguration configuration, string dataDirectory, string configKey, string fileName, ILogger logger)
    {
        var configured = configuration[configKey];
        if (!string.IsNullOrWhiteSpace(configured))
        {
            if (!configured.StartsWith(AgentKeyService.AgentKeyPrefix, StringComparison.Ordinal) || configured.Length < 48 || configured.Length > 200)
            {
                throw new InvalidOperationException($"{configKey} must be an agent key with the '{AgentKeyService.AgentKeyPrefix}' prefix and at least 48 characters.");
            }
            return configured;
        }

        var path = Path.Combine(dataDirectory, fileName);
        if (File.Exists(path))
        {
            var existing = File.ReadAllText(path).Trim();
            if (existing.StartsWith(AgentKeyService.AgentKeyPrefix, StringComparison.Ordinal) && existing.Length >= 48)
            {
                return existing;
            }
        }

        var rawKey = AgentKeyService.GenerateAgentKey();
        File.WriteAllText(path, rawKey + Environment.NewLine);
        if (!OperatingSystem.IsWindows())
        {
            try { File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                logger.LogWarning("Unable to restrict permissions on a generated local key file ({ErrorType}).", ex.GetType().Name);
            }
        }
        return rawKey;
    }

    private static PolicyDocument BuildDocument(string description, IReadOnlyList<string> allowedTools, IReadOnlyList<PolicyRule> rules, IReadOnlyDictionary<string, int> rateLimits) => new()
    {
        SchemaVersion = 1,
        Description = description,
        AllowedTools = allowedTools,
        DeniedTools = [],
        AllowedTenants = [ToolCatalog.MockTenantId],
        AllowedAuthModes = [AuthenticationMode.MockDelegated],
        Rules = rules,
        RateLimits = rateLimits,
        ApprovalTtlMinutes = 15,
    };
}
