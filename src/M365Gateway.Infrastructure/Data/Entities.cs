using M365Gateway.Core.Auth;

namespace M365Gateway.Infrastructure.Data;

public sealed class ConnectionEntity
{
    public required string Id { get; set; }
    public required string Name { get; set; }
    public string Description { get; set; } = string.Empty;
    /// <summary>"mock" or "graph".</summary>
    public required string Provider { get; set; }
    public required string TenantId { get; set; }
    public string TenantName { get; set; } = string.Empty;
    public required string ClientId { get; set; }
    public required AuthenticationMode AuthenticationMode { get; set; }
    /// <summary>Non-secret reference to a server-side configuration section holding credentials.</summary>
    public string CredentialReference { get; set; } = string.Empty;
    public string GraphBaseUrl { get; set; } = "https://graph.microsoft.com/v1.0";
    public string SimulatedDelegatedPermissionsJson { get; set; } = "[]";
    /// <summary>
    /// Set at creation and never changed by the API (AGW-SPO-003). The application token is scoped to
    /// <c>Sites.Selected</c>, so tools that Microsoft documents as unsupported for it are hidden and refused. It only
    /// narrows what the gateway offers and never grants a site: the per-site grants are made by an administrator.
    /// </summary>
    public bool SitesSelected { get; set; }
    public ConnectionStatus Status { get; set; } = ConnectionStatus.Active;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>True when the Sites.Selected model applies: the flag is set and the connection is an application connection.</summary>
    public bool UsesSitesSelected => SitesSelected && AuthenticationMode == AuthenticationMode.Application;
}

public sealed class AgentEntity
{
    public required string Id { get; set; }
    public required string Name { get; set; }
    public string Description { get; set; } = string.Empty;
    public string Owner { get; set; } = string.Empty;
    /// <summary>Entra object ID (GUID) of the agent's owner (AGW-AGT-004). Optional. Grants no rights.</summary>
    public string? OwnerObjectId { get; set; }
    /// <summary>Entra object ID (GUID) of the backup owner (AGW-AGT-004). Optional; requires OwnerObjectId. Grants no rights.</summary>
    public string? BackupOwnerObjectId { get; set; }
    public string ClientType { get; set; } = "mcp-client";
    public required string ConnectionId { get; set; }
    public required string PolicyId { get; set; }
    public string AllowedToolsJson { get; set; } = "[]";
    public string AllowedTenantsJson { get; set; } = "[]";
    /// <summary>Optional allowlist of Entra user object IDs for Mode A and on-behalf-of agents. Empty keeps the tenant-wide behaviour.</summary>
    public string AllowedUserObjectIdsJson { get; set; } = "[]";
    public string? EntraClientId { get; set; }
    public required string KeyHash { get; set; }
    public required string KeyPrefix { get; set; }
    public AgentStatus Status { get; set; } = AgentStatus.Active;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? LastUsedAt { get; set; }
    public DateTimeOffset? KeyRotatedAt { get; set; }
    /// <summary>When the current local API key stops authenticating (AGW-AUTH-005). Null for keys issued before per-key expiry existed.</summary>
    public DateTimeOffset? KeyExpiresAt { get; set; }
    /// <summary>How the agent authenticates: <c>key</c> (default) or <c>private_key_jwt</c> (AGW-AUTH-006). Opt-in per agent.</summary>
    public string AuthMethod { get; set; } = Core.Auth.AgentAuthMethods.Key;
    /// <summary>JSON array of registered public keys (kid, alg, publicKeyPem) for <c>private_key_jwt</c>. Public keys only.</summary>
    public string AssertionKeysJson { get; set; } = "[]";
    /// <summary>Optional call budget per UTC day (AGW-AGT-005). Null means no daily limit.</summary>
    public int? DailyCallQuota { get; set; }
    /// <summary>Optional call budget per UTC calendar month (AGW-AGT-005). Null means no monthly limit.</summary>
    public int? MonthlyCallQuota { get; set; }
}

/// <summary>
/// One accepted private_key_jwt assertion, keyed by agent and a SHA-256 of its jti (AGW-AUTH-006). The row is inserted
/// only after the signature and claims pass, so the composite key makes a second use of the same jti fail, including
/// across restarts. Rows are pruned once they are past their expiry plus the clock-skew window.
/// </summary>
public sealed class AgentAssertionReplayEntity
{
    public required string AgentId { get; set; }
    public required string JwtIdHash { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}

/// <summary>
/// Persisted call count for one agent in one UTC period (AGW-AGT-005). Period is "day" or "month"; PeriodKey is
/// yyyy-MM-dd or yyyy-MM. Counters change only inside a transaction that also checks the configured limit.
/// </summary>
public sealed class AgentQuotaCounterEntity
{
    public required string AgentId { get; set; }
    public required string Period { get; set; }
    public required string PeriodKey { get; set; }
    public long CallCount { get; set; }
}

public sealed class PolicyEntity
{
    public required string Id { get; set; }
    public required string Name { get; set; }
    public string Description { get; set; } = string.Empty;
    public int Version { get; set; } = 1;
    public required string DocumentJson { get; set; }

    /// <summary>Saved test scenarios (AGW-POL-005), a JSON array. Not part of the policy document or its decisions.</summary>
    public string ScenariosJson { get; set; } = "[]";
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
    public string CreatedBy { get; set; } = string.Empty;
    public DateTimeOffset UpdatedAt { get; set; }
    public string UpdatedBy { get; set; } = string.Empty;
}

public sealed class PolicyRevisionEntity
{
    public long Id { get; set; }
    public required string PolicyId { get; set; }
    public int Version { get; set; }
    public required string DocumentJson { get; set; }
    public string ScenariosJson { get; set; } = "[]";
    public DateTimeOffset CreatedAt { get; set; }
    public required string CreatedBy { get; set; }
    public string ChangeNote { get; set; } = string.Empty;
}

/// <summary>
/// A policy or agent-assignment change waiting for a second administrator (AGW-POL-004). Kind is policy_create,
/// policy_update or agent_update. Status is pending, applied, rejected or withdrawn. Nothing here changes what a
/// policy allows until the change is applied.
/// </summary>
public sealed class PolicyChangeEntity
{
    public required string Id { get; set; }
    public required string Kind { get; set; }
    public required string Status { get; set; }
    /// <summary>Target policy for policy_update; the proposed policy for agent_update; set once a policy_create is applied.</summary>
    public string? PolicyId { get; set; }
    public string? AgentId { get; set; }
    public string TargetName { get; set; } = string.Empty;
    /// <summary>Policy version the update was based on. A different current version at approval refuses the change.</summary>
    public int? BaseVersion { get; set; }
    /// <summary>Digest of the agent's assignment fields when an agent_update was proposed.</summary>
    public string? BaseFingerprint { get; set; }
    public string? Description { get; set; }
    public string? DocumentJson { get; set; }
    public string ScenariosJson { get; set; } = "[]";
    public string? ChangeNote { get; set; }
    /// <summary>The proposed agent update request (agent_update only).</summary>
    public string? PayloadJson { get; set; }
    public required string ProposedBy { get; set; }
    public DateTimeOffset ProposedAt { get; set; }
    public string? DecidedBy { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    public string? DecisionComment { get; set; }
    public int? AppliedVersion { get; set; }
}

public sealed class ApprovalEntity
{
    public required string Id { get; set; }
    public required string AgentId { get; set; }
    public required string PolicyId { get; set; }
    public int PolicyVersion { get; set; }
    public required string ConnectionId { get; set; }
    public required string TenantId { get; set; }
    public required string UserObjectId { get; set; }
    public string? UserPrincipalName { get; set; }
    public required string ClientAppId { get; set; }
    public required AuthenticationMode AuthenticationMode { get; set; }
    public required string ToolName { get; set; }
    public required string ToolVersion { get; set; }
    public required string ArgumentsHash { get; set; }
    /// <summary>Data-Protection ciphertext of the exact canonical arguments. Never plaintext.</summary>
    public required string ProtectedArguments { get; set; }
    public ApprovalStatus Status { get; set; } = ApprovalStatus.Pending;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    public string? DecidedBy { get; set; }
    public string? DecisionComment { get; set; }
    /// <summary>When the escalation notice was queued (AGW-APR-007). Notification bookkeeping only: no decision reads it.</summary>
    public DateTimeOffset? EscalatedAt { get; set; }
    public DateTimeOffset? ConsumedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public string? FailureCode { get; set; }
    /// <summary>When an operator recorded the verified outcome of an Indeterminate write (AGW-APR-009). Null until then.</summary>
    public DateTimeOffset? ReconciledAt { get; set; }
    public string? ReconciledBy { get; set; }
    /// <summary>The operator's required note for the verified outcome (at most 500 characters).</summary>
    public string? ReconciliationNote { get; set; }
    /// <summary>Approvals needed before the gateway may execute (AGW-APR-008). Fixed when the request is created; 1 unless the two-approver rule applied.</summary>
    public int RequiredApprovals { get; set; } = 1;
    /// <summary>The first approver of a two-approver request (AGW-APR-008). Null until the first approval is recorded.</summary>
    public string? FirstApprovedBy { get; set; }
    public DateTimeOffset? FirstApprovedAt { get; set; }
    /// <summary>The first approver's comment, at most 500 characters.</summary>
    public string? FirstApprovalComment { get; set; }
}

public sealed class AuditEventEntity
{
    public long Id { get; set; }
    public DateTimeOffset Timestamp { get; set; }
    public required string CorrelationId { get; set; }
    public string? RequestId { get; set; }
    public required string EventType { get; set; }
    public required string ActorType { get; set; }
    public string ActorId { get; set; } = string.Empty;
    public string? AgentId { get; set; }
    public string? TenantId { get; set; }
    public string? UserObjectId { get; set; }
    /// <summary>
    /// SHA-256 of the stored <see cref="UserObjectId"/>, recorded when clearing is enabled (AGW-SEC-011). The hash chain uses this
    /// digest in place of the identifier, so clearing the identifier later does not break verification.
    /// </summary>
    public string? UserObjectDigest { get; set; }
    public string? ToolName { get; set; }
    public string? Operation { get; set; }
    public string? AuthenticationMode { get; set; }
    public string? PolicyId { get; set; }
    public int? PolicyVersion { get; set; }
    public string? PolicyDecision { get; set; }
    public string? ReasonCode { get; set; }
    public string? ApprovalId { get; set; }
    public string? Outcome { get; set; }
    public string? ErrorCategory { get; set; }
    public long? LatencyMs { get; set; }
    public string MetadataJson { get; set; } = "{}";
    public required string PreviousHash { get; set; }
    public required string EventHash { get; set; }
}

/// <summary>Last audit event a SIEM sink acknowledged (AGW-OBS-003). Delivery resumes after LastEventId.</summary>
public sealed class AuditSiemCursorEntity
{
    public required string SinkId { get; set; }
    public long LastEventId { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>
/// One recorded anchor of the audit chain (AGW-OBS-002, AGW-OBS-004). LastEventId and LastEventHash name the newest event the
/// checkpoint covers. Kind "checkpoint" is written by checkpointing. Kind "retention" also names the archive segment that holds
/// the rows the prune removed, with its file name and SHA-256. Signature is set only when a signing key is configured.
/// </summary>
public sealed class AuditCheckpointEntity
{
    public long Id { get; set; }
    public required string Kind { get; set; }
    public long LastEventId { get; set; }
    public required string LastEventHash { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public long? FirstArchivedEventId { get; set; }
    public long? ArchivedEventCount { get; set; }
    public string? ArchiveFileName { get; set; }
    public string? ArchiveSha256 { get; set; }
    public string? Signature { get; set; }
    public string? SignatureKeyId { get; set; }
}

public sealed class DelegatedSessionEntity
{
    public required string Id { get; set; }
    public required string TokenHash { get; set; }
    public required string AgentId { get; set; }
    public required string ConnectionId { get; set; }
    public required string TenantId { get; set; }
    public required string UserObjectId { get; set; }
    public string? UserPrincipalName { get; set; }
    public string? UserDisplayName { get; set; }
    public required string ClientAppId { get; set; }
    /// <summary>MSAL home account identifier (non-secret cache key) used for silent token refresh.</summary>
    public string MsalAccountId { get; set; } = string.Empty;
    public string ScopesJson { get; set; } = "[]";
    /// <summary>Data-Protection ciphertext of the MSAL v3 user token cache. Never plaintext or logged.</summary>
    public string ProtectedTokenCache { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? LastRefreshedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public string? RevokedBy { get; set; }
    public string? RevokeReason { get; set; }
}

/// <summary>
/// Gateway-wide emergency switches (AGW-AGT-009 freeze and read-only, AGW-POL-007 tool kill switch).
/// Exactly one row exists; it is created by the first change and read through a cached service.
/// </summary>
public sealed class GatewayControlStateEntity
{
    public const int SingletonId = 1;

    public int Id { get; set; } = SingletonId;
    public bool Frozen { get; set; }
    public bool ReadOnly { get; set; }
    /// <summary>JSON array of tool names hidden from tools/list and refused on call.</summary>
    public string DisabledToolsJson { get; set; } = "[]";
    /// <summary>Starts at 1 on the first change and increases by one per change.</summary>
    public int Version { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public string UpdatedBy { get; set; } = string.Empty;
}

/// <summary>
/// Short-lived, single-use OAuth authorization request (state hash as key, encrypted PKCE verifier).
/// Survives only the Entra sign-in round trip; consumed atomically at callback.
/// </summary>
public sealed class DelegatedOAuthRequestEntity
{
    public required string Id { get; set; }
    public required string AgentId { get; set; }
    public required string ConnectionId { get; set; }
    public required string TenantId { get; set; }
    public required string RequestedPermissionsJson { get; set; }
    public required string ProtectedPkceVerifier { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? ConsumedAt { get; set; }
}
