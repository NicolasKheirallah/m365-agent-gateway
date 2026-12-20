namespace M365Gateway.Infrastructure.Configuration;

public sealed class GatewaySettings
{
    public const string SectionName = "Gateway";

    public string DataDirectory { get; set; } = "data";
    public string PublicBaseUrl { get; set; } = "http://localhost:5080";
    public string DeploymentMode { get; set; } = "LocalDeveloper";
    public AdminSettings Admin { get; set; } = new();
    public AgentKeyPolicySettings AgentKeys { get; set; } = new();
    public ConcurrencySettings Concurrency { get; set; } = new();
    public EmailPolicySettings Email { get; set; } = new();
    public EntraSettings Entra { get; set; } = new();
    public DelegatedOAuthSettings DelegatedOAuth { get; set; } = new();
    public McpOAuthMetadataSettings McpOAuthMetadata { get; set; } = new();
    public PolicySettings Policy { get; set; } = new();
    public TelemetrySettings Telemetry { get; set; } = new();
    public DataProtectionSettings DataProtection { get; set; } = new();
    public HttpSettings Http { get; set; } = new();
    public ApprovalSettings Approvals { get; set; } = new();
}

/// <summary>
/// Pending approval queue bounds. The per-agent cap is fixed at 20 by ApprovalService; the per-user
/// cap counts one requesting user's pending approvals across every agent so a single user cannot
/// flood the queue by spreading requests over several agents.
/// </summary>
public sealed class ApprovalSettings
{
    public const int DefaultMaxPendingPerUser = 10;

    /// <summary>Pending approvals one requesting user may hold across all agents. Must be 1-1000.</summary>
    public int MaxPendingPerUser { get; set; } = DefaultMaxPendingPerUser;
}

/// <summary>Lifecycle bound for local agent API keys. Zero disables expiry and is refused in Production.</summary>
public sealed class AgentKeyPolicySettings
{
    public int MaxAgeDays { get; set; }
    /// <summary>Optional source-IP/CIDR allowlist applied to local agent API keys. Empty disables source filtering.</summary>
    public string[] AllowedSourceCidrs { get; set; } = [];
}

/// <summary>Process-local in-flight request bound per agent. Zero disables it.</summary>
public sealed class ConcurrencySettings
{
    public int MaxInFlightPerAgent { get; set; }
}

/// <summary>Optional global exact recipient-domain allowlist for outbound email. Empty disables it.</summary>
public sealed class EmailPolicySettings
{
    public string[] AllowedRecipientDomains { get; set; } = [];
}

/// <summary>Optional certificate encryption for the persisted ASP.NET Core Data Protection key ring.</summary>
public sealed class DataProtectionSettings
{
    public string? CertificatePath { get; set; }
    public string? CertificatePassword { get; set; }
    public bool RequireEncryptedKeyRing { get; set; }
}

/// <summary>Opt-in RFC 9728 protected-resource metadata for browser/native MCP OAuth clients.</summary>
public sealed class McpOAuthMetadataSettings
{
    public bool Enabled { get; set; }
    public string ResourceName { get; set; } = "M365 Agent Gateway";
}

/// <summary>
/// Opt-in Mode A interactive delegated OAuth (authorization code + PKCE). Disabled unless the
/// operator configures an exact Entra callback URI and explicitly enables the flow.
/// </summary>
public sealed class DelegatedOAuthSettings
{
    public bool Enabled { get; set; }
    /// <summary>Exact callback URI registered on the gateway API app. HTTPS required outside Development; loopback HTTP permitted only for local development.</summary>
    public string RedirectUri { get; set; } = string.Empty;
    public int SessionTtlMinutes { get; set; } = 480;
    public int AuthorizationRequestTtlMinutes { get; set; } = 10;
    /// <summary>Optional global allowlist of Entra user object IDs permitted to obtain Mode A delegated sessions. Empty allows any validated tenant user.</summary>
    public string[] AllowedUserObjectIds { get; set; } = [];
    /// <summary>
    /// Opt-in (AGW-AUTH-007): every Mode A agent must have a non-empty per-agent user list. When true, an agent with an
    /// empty or unreadable list cannot start sign-in, complete a callback, or use an existing delegated session. Default
    /// false keeps the tenant-wide behaviour for agents without a list. Entra group assignment is not implemented.
    /// </summary>
    public bool RequireAgentUserAssignment { get; set; }
}

public sealed class AdminSettings
{
    /// <summary>
    /// Optional operator-supplied bootstrap administrator credential for local development or
    /// explicitly approved self-hosted bootstrap. Never written to source control.
    /// </summary>
    public string? BootstrapKey { get; set; }
    /// <summary>
    /// Enables the bootstrap administrator in every environment. Disabled by default in code. The
    /// Development configuration enables it for local work; Production must set it explicitly.
    /// A configured <see cref="BootstrapKey"/> with this flag false is refused at startup.
    /// </summary>
    public bool AllowBootstrapKey { get; set; }
    public string AdministratorRole { get; set; } = "Gateway.Administrator";
}

public sealed class EntraSettings
{
    public string AuthorityHost { get; set; } = "https://login.microsoftonline.com";
    public string? GatewayAudience { get; set; }
    /// <summary>Optional additional exact `aud` values for the same gateway API (for example its api:// App ID URI when tokens use the client-ID GUID).</summary>
    public string[] GatewayAudienceAliases { get; set; } = [];
    public string ApiScope { get; set; } = "access_as_user";
    public string[] AllowedClientIds { get; set; } = [];
    /// <summary>
    /// Explicit tenant GUID allowlist for administrator onboarding before any Graph connection
    /// (and therefore any active connection tenant) exists in the database. User/delegated tokens
    /// still require an active agent bound to an active Graph connection in the token tenant.
    /// Entries must be GUIDs; non-GUID values are ignored.
    /// </summary>
    public string[] AllowedTenants { get; set; } = [];
    /// <summary>Optional tenant GUID allowlist for role-bearing administrator tokens. When set, an admin token from any other tenant is rejected even if that tenant has an active connection. A listed tenant does not need a connection of its own.</summary>
    public string[] AdminTenantIds { get; set; } = [];
    public int ClockSkewSeconds { get; set; } = 60;
    public string TokenValidationMode { get; set; } = "Live";
}

public sealed class PolicySettings
{
    /// <summary>"BuiltIn" (local default) or "Opa" (remote policy decision point, fail-closed).</summary>
    public string Engine { get; set; } = "BuiltIn";
    /// <summary>
    /// Two-person review (AGW-POL-004). When true, a policy create or update, and an agent move to another policy, is stored
    /// as a pending change until a different administrator approves it. Off by default. Set in configuration, not through
    /// the API, so an administrator whose session is compromised cannot switch the review off and change a policy in one session.
    /// </summary>
    public bool TwoPersonReview { get; set; }
    public string OpaBaseUrl { get; set; } = "http://127.0.0.1:8181";
    public string OpaDecisionPath { get; set; } = "m365/gateway/decision";
    public int OpaTimeoutMilliseconds { get; set; } = 1500;
}

public sealed class TelemetrySettings
{
    public string ServiceName { get; set; } = "m365-agent-gateway";
    public string? OtlpEndpoint { get; set; }
    public bool EnableConsoleExporter { get; set; }
}

/// <summary>
/// Trusted reverse-proxy peers allowed to supply X-Forwarded-For for client attribution. Entries
/// are IP addresses or CIDR ranges; untrusted clients can never influence their own bucket key.
/// </summary>
public sealed class HttpSettings
{
    public string[] TrustedProxies { get; set; } = [];
    public int PreAuthRequestsPerMinute { get; set; } = 600;
}

public enum ConnectionCredentialKind
{
    ClientSecret,
    ClientCertificate,
    ClientAssertionFile,
    ManagedIdentity,
}

public sealed class ConnectionCredentialSettings
{
    public ConnectionCredentialKind Kind { get; set; } = ConnectionCredentialKind.ClientSecret;
    public string? ClientSecret { get; set; }
    public string? CertificatePath { get; set; }
    public string? CertificatePassword { get; set; }
    public string? ClientAssertionFile { get; set; }
    public string? ManagedIdentityClientId { get; set; }

    public override string ToString() =>
        $"ConnectionCredentialSettings(kind={Kind}, configured={IsConfigured()})";

    public bool IsConfigured() => Kind switch
    {
        ConnectionCredentialKind.ClientSecret => !string.IsNullOrWhiteSpace(ClientSecret),
        ConnectionCredentialKind.ClientCertificate => !string.IsNullOrWhiteSpace(CertificatePath),
        ConnectionCredentialKind.ClientAssertionFile => !string.IsNullOrWhiteSpace(ClientAssertionFile),
        ConnectionCredentialKind.ManagedIdentity => true,
        _ => false,
    };
}
