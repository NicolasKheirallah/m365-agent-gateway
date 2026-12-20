namespace M365Gateway.Infrastructure.Configuration;

public sealed class GatewaySettings
{
    public const string SectionName = "Gateway";

    public string DataDirectory { get; set; } = "data";
    public string PublicBaseUrl { get; set; } = "http://localhost:5080";
    public string DeploymentMode { get; set; } = "LocalDeveloper";
    public AdminSettings Admin { get; set; } = new();
    public AgentKeyPolicySettings AgentKeys { get; set; } = new();
    public AgentAssertionSettings AgentAssertions { get; set; } = new();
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
    public ApprovalWebhookSettings ApprovalWebhook { get; set; } = new();
    public ShutdownSettings Shutdown { get; set; } = new();
    public AuditSettings Audit { get; set; } = new();
    public AuditSiemSettings AuditSiem { get; set; } = new();
    public FileTextSettings FileText { get; set; } = new();
    public FileWriteSettings FileWrite { get; set; } = new();

    public MailBodySettings MailBody { get; set; } = new();

    public WorkIqSettings WorkIq { get; set; } = new();
    public WorkIqRetrieveSettings WorkIqRetrieve { get; set; } = new();
    public MockFaultSettings MockFaults { get; set; } = new();
    public SharePointSettings SharePoint { get; set; } = new();
    public string CloudProfile { get; set; } = "Global";
    public StorageSettings Storage { get; set; } = new();
    public RedisSettings Redis { get; set; } = new();
    public HighAvailabilitySettings HighAvailability { get; set; } = new();
}

/// <summary>Database backend selection for single-node SQLite or multi-replica PostgreSQL (AGW-OPS-003).</summary>
public sealed class StorageSettings
{
    public string Provider { get; set; } = "Sqlite";
    public string? ConnectionString { get; set; }
}

/// <summary>Distributed coordination store for multi-replica rate limiting and Mode A refresh locks (AGW-OPS-004).</summary>
public sealed class RedisSettings
{
    public string? ConnectionString { get; set; }
    public string KeyPrefix { get; set; } = "m365gw:";
    public int LockTimeoutSeconds { get; set; } = 30;
}

/// <summary>Multi-replica high-availability guardrails (AGW-OPS-005).</summary>
public sealed class HighAvailabilitySettings
{
    public int ReplicaCount { get; set; } = 1;
}

/// <summary>Optional SharePoint Sites.Selected pre-call allowlist (AGW-SPO-003).</summary>
public sealed class SharePointSettings
{
    public string[] SelectedSiteIds { get; set; } = [];
}

/// <summary>
/// Deterministic fault injection for the synthetic mock provider (AGW-DX-004). Off by default.
/// Supported fault values per tool name (or "*"): "403", "404", "429", "timeout", "indeterminate".
/// </summary>
public sealed class MockFaultSettings
{
    public bool Enabled { get; set; }
    public Dictionary<string, string> ToolFaults { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Streams audit events to a SIEM collector as OTLP/HTTP JSON log records (AGW-OBS-003). Off by default. Only the
/// redacted audit projection is sent. Delivery resumes from a persisted cursor, so an outage delays events but does not drop them.
/// </summary>
public sealed class AuditSiemSettings
{
    public const int MinTimeoutSeconds = 1;
    public const int MaxTimeoutSeconds = 30;
    public const int MinBatchSize = 1;
    public const int MaxBatchSize = 1000;
    public const int MinPollSeconds = 1;
    public const int MaxPollSeconds = 60;

    public bool Enabled { get; set; }

    /// <summary>Full HTTPS URL of an OTLP/HTTP logs endpoint, for example https://collector.example/v1/logs.</summary>
    public string? Url { get; set; }

    /// <summary>Optional bearer token for the collector. Supply it from a secret store; it is never logged or returned.</summary>
    public string? BearerToken { get; set; }

    public bool AllowPrivateAddresses { get; set; }

    public int TimeoutSeconds { get; set; } = 10;

    /// <summary>Most events in one request. 1 to 1,000.</summary>
    public int BatchSize { get; set; } = 200;

    /// <summary>Seconds between delivery passes while the sink is healthy. 1 to 60.</summary>
    public int PollSeconds { get; set; } = 5;
}

/// <summary>Audit chain checkpoints and retention (AGW-OBS-002, AGW-OBS-004). Retention is off by default.</summary>
public sealed class AuditSettings
{
    public AuditCheckpointSettings Checkpoints { get; set; } = new();
    public AuditRetentionSettings Retention { get; set; } = new();
    public AuditIdentitySettings Identity { get; set; } = new();
}

/// <summary>Minimisation and retention of the user identifier on audit events (AGW-SEC-011). Both are off by default.</summary>
public sealed class AuditIdentitySettings
{
    /// <summary>
    /// Store a keyed pseudonym (HMAC-SHA256 under <see cref="PseudonymKeyFile"/>) instead of the directory identifier.
    /// Only events written after this is enabled are affected. Off by default.
    /// </summary>
    public bool Pseudonymize { get; set; }

    /// <summary>When true (and <see cref="Pseudonymize"/> is true), also pseudonymize <c>ActorId</c> on audit events (AGW-SEC-011).</summary>
    public bool PseudonymizeActorId { get; set; }
    /// <summary>Base64 key file for the pseudonym, at least 32 bytes. Required when <see cref="Pseudonymize"/> is true. Relative paths are content-root relative.</summary>
    public string? PseudonymKeyFile { get; set; }
    /// <summary>
    /// Clear the stored identifier of events older than this many days. Only events that carry a digest are cleared, so
    /// events written before this was enabled keep their identifier. 0 (the default) never clears.
    /// </summary>
    public int ClearAfterDays { get; set; }
}

public sealed class AuditCheckpointSettings
{
    public const int MinEveryEvents = 10;
    public const int MaxEveryEvents = 1_000_000;
    public const int MinSigningKeyBytes = 32;

    /// <summary>Create checkpoints on the interval below. On by default: a checkpoint only records the chain head.</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>A checkpoint is created once this many events follow the last one. 10 to 1,000,000.</summary>
    public int EveryEvents { get; set; } = 5000;
    /// <summary>How often the background worker checks whether a checkpoint is due. 1 to 10,080.</summary>
    public int IntervalMinutes { get; set; } = 60;
    /// <summary>
    /// Optional file holding a base64 HMAC-SHA256 key (at least 32 bytes). Set it explicitly; it is never generated.
    /// When unset, checkpoints are unsigned and say so. When set, unsigned checkpoints fail verification.
    /// </summary>
    public string? SigningKeyFile { get; set; }
    /// <summary>Label stored with each signature so a rotated key can be recognised. Letters, digits, dot, underscore, hyphen; up to 64.</summary>
    public string SigningKeyId { get; set; } = "default";
}

public sealed class AuditRetentionSettings
{
    public const int MaxRetainDays = 3650;
    public const int MaxRunEvents = 5000;

    /// <summary>Off by default. Nothing is deleted unless this is true.</summary>
    public bool Enabled { get; set; }
    /// <summary>Events older than this many days may be archived and pruned. 1 to 3650.</summary>
    public int RetainDays { get; set; } = 365;
    /// <summary>Directory for the verifiable archive segments. Required when Enabled. Relative paths are content-root relative.</summary>
    public string? ArchiveDirectory { get; set; }
    /// <summary>Most events one run may archive and prune. 1 to 5000.</summary>
    public int MaxEventsPerRun { get; set; } = 5000;
    /// <summary>How often the retention worker runs when enabled. 1 to 168.</summary>
    public int IntervalHours { get; set; } = 24;
}

/// <summary>
/// Graceful shutdown bounds (AGW-FND-003). On stop the gateway refuses new tool calls at once, lets in-flight calls
/// finish for DrainSeconds, then cancels the rest. Calls still running after that end Indeterminate and are never re-executed.
/// </summary>
public sealed class ShutdownSettings
{
    public const int MinDrainSeconds = 1;
    public const int MaxDrainSeconds = 60;
    public const int MinForceStopGraceSeconds = 1;
    public const int MaxForceStopGraceSeconds = 30;

    /// <summary>Seconds in-flight tool calls may keep running after the gateway starts refusing new ones. 1 to 60.</summary>
    public int DrainSeconds { get; set; } = 20;
    /// <summary>Seconds allowed for cancelled calls to record their outcome after the drain budget. 1 to 30.</summary>
    public int ForceStopGraceSeconds { get; set; } = 10;
}

/// <summary>
/// Optional outbound webhook for new approval requests (AGW-APR-004). Off by default. When enabled, the
/// gateway sends one HTTPS POST per new approval request to the operator's endpoint. The payload carries only
/// the approval id, tool name, agent name, risk, expiry and console link. The request is signed with Secret.
/// </summary>
public sealed class ApprovalWebhookSettings
{
    public const string GenericFormat = "generic";
    public const string TeamsWorkflowFormat = "teamsWorkflow";
    public const int MinSecretLength = 32;

    public bool Enabled { get; set; }
    /// <summary>Absolute HTTPS URL. No credentials or fragment. Required when Enabled.</summary>
    public string? Url { get; set; }
    /// <summary>HMAC-SHA256 key, at least 32 characters. Required when Enabled. Never logged or returned.</summary>
    public string? Secret { get; set; }
    /// <summary>generic (default) or teamsWorkflow (an Adaptive Card for a Microsoft Teams Workflows webhook).</summary>
    public string Format { get; set; } = GenericFormat;
    /// <summary>Permits loopback, private and link-local destinations. Off by default (SSRF guard).</summary>
    public bool AllowPrivateAddresses { get; set; }
    /// <summary>Per-attempt timeout, 1 to 30 seconds.</summary>
    public int TimeoutSeconds { get; set; } = 5;
    /// <summary>Attempts per notification, 1 to 5. Retries cover transport errors, timeouts, 408, 429 and 5xx.</summary>
    public int MaxAttempts { get; set; } = 3;
    /// <summary>Bounded in-memory queue. When full, new notifications are dropped and counted, never blocking a tool call.</summary>
    public int QueueCapacity { get; set; } = 256;
    /// <summary>
    /// AGW-APR-007. Minutes a request may stay pending before one escalation notice is sent through this webhook. Null (the
    /// default) turns escalation off. 1 to 10080 (one week). It needs the webhook to be enabled. Escalation only notifies:
    /// it does not change the request, its approvers or its decision rules.
    /// </summary>
    public int? EscalateAfterMinutes { get; set; }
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

    /// <summary>Two-approver rule for high-risk tools (AGW-APR-008). Off by default.</summary>
    public TwoApproverSettings TwoApprover { get; set; } = new();
}

/// <summary>
/// When Enabled, a write whose tool risk is at or above MinimumRisk needs two approvals from two distinct approvers,
/// neither of them the requester. The rule is fixed on each approval request when it is created, so changing it
/// never changes a request that is already pending.
/// </summary>
public sealed class TwoApproverSettings
{
    public bool Enabled { get; set; }

    /// <summary>Lowest tool risk that needs two approvals. High (default) or Critical.</summary>
    public M365Gateway.Core.Tools.ToolRisk MinimumRisk { get; set; } = M365Gateway.Core.Tools.ToolRisk.High;
}

/// <summary>Lifecycle bound for local agent API keys. Zero disables expiry and is refused in Production.</summary>
public sealed class AgentKeyPolicySettings
{
    public int MaxAgeDays { get; set; }
    /// <summary>Optional source-IP/CIDR allowlist applied to local agent API keys. Empty disables source filtering.</summary>
    public string[] AllowedSourceCidrs { get; set; } = [];
    /// <summary>Optional per-agent source-IP/CIDR allowlists keyed by agent ID (AGW-AUTH-005).</summary>
    public Dictionary<string, string[]> PerAgentAllowedSourceCidrs { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Agent private_key_jwt assertions (AGW-AUTH-006). An agent uses them only when an administrator opts it in and
/// registers its public keys. An empty audience refuses every assertion, so the gateway fails closed until it is set.
/// </summary>
public sealed class AgentAssertionSettings
{
    /// <summary>The exact <c>aud</c> an assertion must carry. Empty refuses every assertion.</summary>
    public string Audience { get; set; } = string.Empty;
    /// <summary>The longest allowed <c>exp</c> minus <c>iat</c>, in seconds. Capped at 300 by the validator.</summary>
    public int MaxLifetimeSeconds { get; set; } = 300;
    /// <summary>Clock skew allowed on <c>iat</c>, <c>nbf</c> and <c>exp</c>, in seconds. Capped at 60 by the validator.</summary>
    public int ClockSkewSeconds { get; set; } = 60;
}

/// <summary>
/// Plain-text file retrieval (AGW-SPO-005). Off by default: the tool is hidden and refused until an operator enables it,
/// and the tool itself is assigned to no agent by default. Caps are hard limits enforced while the body is streamed.
/// </summary>
public sealed class FileTextSettings
{
    public const int MaxBytesCeiling = 1048576;
    public const int MaxCharactersCeiling = 65536;

    public bool Enabled { get; set; }
    /// <summary>Hard ceiling on the bytes read from a file. A larger file is refused and never read to its end.</summary>
    public int MaxBytes { get; set; } = 262144;
    /// <summary>Hard ceiling on the characters returned. Longer text is cut at this point and marked truncated.</summary>
    public int MaxCharacters { get; set; } = 32768;
    public SensitivityLabelSettings SensitivityLabels { get; set; } = new();
}

/// <summary>
/// Text file upload (AGW-SPO-006). Off by default: the tool is hidden and refused until an operator enables it, and no
/// default agent or policy assigns it. Every upload also needs a human approval bound to the exact arguments.
/// </summary>
public sealed class FileWriteSettings
{
    public const int MaxBytesCeiling = 1048576;

    public bool Enabled { get; set; }
    /// <summary>Hard ceiling on the UTF-8 bytes uploaded in one call. A larger text is refused before any request is sent.</summary>
    public int MaxBytes { get; set; } = 262144;
}

/// <summary>
/// Sensitivity-label enforcement for file reads (AGW-SPO-007). When <see cref="Enforce"/> is true, a file whose label
/// cannot be determined is refused, and so is a file carrying any label in <see cref="BlockedLabelIds"/>.
/// </summary>
public sealed class SensitivityLabelSettings
{
    public bool Enforce { get; set; } = true;
    /// <summary>Label GUIDs, from the tenant's sensitivity labels, that the gateway refuses to read.</summary>
    public string[] BlockedLabelIds { get; set; } = [];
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
    /// <summary>When true, automatically retires the bootstrap administrator key as soon as an Entra administrator signs in (AGW-SEC-002).</summary>
    public bool RetireBootstrapOnEntraAdmin { get; set; }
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
    public const int MinOboMaxPartitions = 1;
    public const int MaxOboMaxPartitions = 10000;
    /// <summary>
    /// AGW-AUTH-008: the most on-behalf-of MSAL applications kept in memory, one per user assertion. The least recently
    /// used is evicted and rebuilt on its next use. This bounds the on-behalf-of token cache.
    /// </summary>
    public int OboMaxPartitions { get; set; } = 512;
    /// <summary>When false, B2B guest tokens (acct=1 or #EXT# UPN) are rejected at authentication (AGW-AUTH-019).</summary>
    public bool AllowGuestUsers { get; set; } = true;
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

    /// <summary>
    /// A reference to the client secret instead of its value (AGW-AUTH-010): <c>env:NAME</c> reads an environment variable,
    /// <c>file:/absolute/path</c> reads a file when the credential is first built. Other stores are refused. Mutually
    /// exclusive with <see cref="ClientSecret"/>. The reference itself is not secret; the value it names is.
    /// </summary>
    public string? ClientSecretReference { get; set; }
    public string? CertificatePath { get; set; }
    public string? CertificatePassword { get; set; }
    public string? ClientAssertionFile { get; set; }
    public string? ManagedIdentityClientId { get; set; }

    public override string ToString() =>
        $"ConnectionCredentialSettings(kind={Kind}, configured={IsConfigured()})";

    /// <summary>The effective client secret: the literal value, or the value a reference names. Throws <see cref="ClientSecretReferenceException"/> when it cannot be read.</summary>
    public string ResolveClientSecret() => ClientSecretReferences.Resolve(ClientSecret, ClientSecretReference);

    public bool IsConfigured() => Kind switch
    {
        ConnectionCredentialKind.ClientSecret => !string.IsNullOrWhiteSpace(ClientSecret) || !string.IsNullOrWhiteSpace(ClientSecretReference),
        ConnectionCredentialKind.ClientCertificate => !string.IsNullOrWhiteSpace(CertificatePath),
        ConnectionCredentialKind.ClientAssertionFile => !string.IsNullOrWhiteSpace(ClientAssertionFile),
        ConnectionCredentialKind.ManagedIdentity => true,
        _ => false,
    };
}

/// <summary>AGW-TMO-007: opt-in mail body retrieval. Off by default; the tool is hidden and refused while disabled.</summary>
public sealed class MailBodySettings
{
    public const int MaxCharactersCeiling = 20000;

    public bool Enabled { get; set; }

    public int MaxCharacters { get; set; } = 8000;
}

/// <summary>AGW-WIQ-001: the Work IQ MCP client. Off by default; nothing reaches the client while it is off.</summary>
public sealed class WorkIqSettings
{
    public bool Enabled { get; set; }
}

/// <summary>AGW-WIQ-004: Work IQ <c>retrieve</c>, a public-preview tool. Off by default, and needs <see cref="WorkIqSettings"/> too.</summary>
public sealed class WorkIqRetrieveSettings
{
    public bool Enabled { get; set; }
}
