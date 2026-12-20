using System.Text.Json;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Policy;
using M365Gateway.Infrastructure.Admin;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Policy;
using M365Gateway.Infrastructure.Tools;

namespace M365Gateway.Server.Endpoints;

public sealed class CreateAgentRequest
{
    public string? Name { get; set; }
    public string? Description { get; set; }
    public string? Owner { get; set; }
    public string? ClientType { get; set; }
    public string? ConnectionId { get; set; }
    public string? PolicyId { get; set; }
    public List<string>? AllowedTools { get; set; }
    public List<string>? AllowedTenants { get; set; }
    public string? EntraClientId { get; set; }
    public List<string>? AllowedUserObjectIds { get; set; }
    /// <summary>Lifetime of the issued key in days (1-3650, never beyond the global MaxAgeDays). Omitted uses the default.</summary>
    public int? KeyLifetimeDays { get; set; }
    /// <summary>Optional call budget per UTC day. Omitted or zero means no daily limit (AGW-AGT-005).</summary>
    public int? DailyCallQuota { get; set; }
    /// <summary>Optional call budget per UTC calendar month. Omitted or zero means no monthly limit (AGW-AGT-005).</summary>
    public int? MonthlyCallQuota { get; set; }
    /// <summary>Optional Entra object ID of the owner (AGW-AGT-004). Omitted or null leaves it unset.</summary>
    public string? OwnerObjectId { get; set; }
    /// <summary>Optional Entra object ID of the backup owner (AGW-AGT-004). Requires OwnerObjectId.</summary>
    public string? BackupOwnerObjectId { get; set; }
}

/// <summary>Optional body for rotate-key. An omitted body or lifetime uses the default lifetime.</summary>
public sealed class RotateAgentKeyRequest
{
    public int? KeyLifetimeDays { get; set; }
}

public sealed class UpdateAgentRequest
{
    public string? Name { get; set; }
    public string? Description { get; set; }
    public string? Owner { get; set; }
    public string? ClientType { get; set; }
    public string? PolicyId { get; set; }
    public List<string>? AllowedTools { get; set; }
    public List<string>? AllowedTenants { get; set; }
    public string? EntraClientId { get; set; }
    public List<string>? AllowedUserObjectIds { get; set; }
    /// <summary>Omitted leaves the daily budget unchanged. Zero removes it (AGW-AGT-005).</summary>
    public int? DailyCallQuota { get; set; }
    /// <summary>Omitted leaves the monthly budget unchanged. Zero removes it (AGW-AGT-005).</summary>
    public int? MonthlyCallQuota { get; set; }
    /// <summary>Omitted or null leaves the owner object ID unchanged; an empty string clears it (AGW-AGT-004).</summary>
    public string? OwnerObjectId { get; set; }
    /// <summary>Omitted or null leaves the backup owner object ID unchanged; an empty string clears it (AGW-AGT-004).</summary>
    public string? BackupOwnerObjectId { get; set; }
}

public sealed record AgentView(
    string Id,
    string Name,
    string Description,
    string Owner,
    string ClientType,
    string ConnectionId,
    string? ConnectionName,
    string PolicyId,
    string? PolicyName,
    AuthenticationMode? AuthenticationMode,
    IReadOnlyList<string> AllowedTools,
    IReadOnlyList<string> AllowedTenants,
    string? EntraClientId,
    AgentStatus Status,
    string KeyPrefix,
    int ToolCount,
    IReadOnlyList<string> DelegatedPermissions,
    IReadOnlyList<string> ApplicationPermissions,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? LastUsedAt,
    DateTimeOffset? KeyRotatedAt,
    DateTimeOffset? KeyExpiresAt,
    IReadOnlyList<string> AllowedUserObjectIds,
    bool LiveVerified,
    int? DailyCallQuota,
    int? MonthlyCallQuota,
    string? OwnerObjectId = null,
    string? BackupOwnerObjectId = null);

public sealed record AgentSecretResponse(AgentView Agent, string ApiKey, string Warning);

/// <summary>Public keys for an agent's private_key_jwt authentication (AGW-AUTH-006). Each entry is a public key in PEM form.</summary>
public sealed record AgentAssertionKeysRequest(List<M365Gateway.Infrastructure.Security.AgentAssertionKey>? Keys);

public sealed class CreateConnectionRequest
{
    public string? Name { get; set; }
    public string? Description { get; set; }
    public string? Provider { get; set; }
    public string? TenantId { get; set; }
    public string? TenantName { get; set; }
    public string? ClientId { get; set; }
    public AuthenticationMode AuthenticationMode { get; set; }
    public string? CredentialReference { get; set; }
    /// <summary>Application connections only. Defaults to false. Set once at creation (AGW-SPO-003).</summary>
    public bool? SitesSelected { get; set; }
}

public sealed class UpdateConnectionRequest
{
    public string? Name { get; set; }
    public string? Description { get; set; }
    public string? TenantName { get; set; }
}

public sealed record ConnectionView(
    string Id,
    string Name,
    string Description,
    string Provider,
    string TenantId,
    string TenantName,
    string ClientId,
    AuthenticationMode AuthenticationMode,
    string CredentialReference,
    string? EffectiveCredentialReference,
    bool CredentialConfigured,
    string? CredentialKind,
    string GraphBaseUrl,
    ConnectionStatus Status,
    bool IsSynthetic,
    bool LiveVerified,
    bool SitesSelected,
    IReadOnlyList<string> SimulatedDelegatedPermissions,
    int ActiveAgentCount,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>
/// Result of the non-executing connection test. <see cref="ToolReadiness"/> lists every catalog tool once
/// (AGW-TOOL-005). It never contains a token, secret or raw Microsoft Entra error text.
/// </summary>
public sealed record ConnectionTestResponse(
    string ConnectionId,
    string Status,
    bool LiveVerified,
    string Summary,
    string? ErrorCode,
    IReadOnlyList<ToolReadinessEntry> ToolReadiness);

public sealed class ValidateToolRequest
{
    public JsonElement? Arguments { get; set; }
}

public sealed class CreatePolicyRequest
{
    public string? Name { get; set; }
    public string? Description { get; set; }
    public JsonElement? Document { get; set; }
    public string? ChangeNote { get; set; }
    public JsonElement? Scenarios { get; set; }
}

public sealed class UpdatePolicyRequest
{
    public int ExpectedVersion { get; set; }
    public string? Description { get; set; }
    public JsonElement? Document { get; set; }
    public string? ChangeNote { get; set; }
    public JsonElement? Scenarios { get; set; }
}

/// <summary>Draft policy document for impact analysis. Scenarios omitted means the stored scenarios.</summary>
public sealed class PolicyImpactRequest
{
    public JsonElement? Document { get; set; }
    public JsonElement? Scenarios { get; set; }
}

public sealed class SimulatePolicyRequest
{
    public string? AgentId { get; set; }
    public string? Tool { get; set; }
    public JsonElement? Arguments { get; set; }
    public string? UserObjectId { get; set; }
    public string? TenantId { get; set; }
    public DateTimeOffset? NowUtc { get; set; }
    /// <summary>Entra group object IDs to simulate for the caller (AGW-POL-008). Omit to leave the groups unknown.</summary>
    public string[]? Groups { get; set; }
}

public sealed record PolicyView(
    string Id,
    string Name,
    string Description,
    int Version,
    bool IsActive,
    DateTimeOffset CreatedAt,
    string CreatedBy,
    DateTimeOffset UpdatedAt,
    string UpdatedBy,
    int AssignedAgentCount,
    JsonElement Document,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<PolicyScenario> Scenarios);

public sealed record PolicyHistoryView(
    long Id,
    string PolicyId,
    int Version,
    DateTimeOffset CreatedAt,
    string CreatedBy,
    string ChangeNote,
    JsonElement Document,
    IReadOnlyList<PolicyScenario> Scenarios);

public sealed record PolicyMutationResponse(PolicyView Policy, IReadOnlyList<string> Warnings, IReadOnlyList<PolicyScenarioResult> ScenarioResults);

/// <summary>Body for approve, reject and withdraw. The comment is kept with the decision.</summary>
public sealed class PolicyChangeDecisionRequest
{
    public string? Comment { get; set; }
}

public sealed record PolicyChangeView(
    string Id,
    string Kind,
    string Status,
    string? PolicyId,
    string? AgentId,
    string TargetName,
    int? BaseVersion,
    int? AppliedVersion,
    string ProposedBy,
    DateTimeOffset ProposedAt,
    string? DecidedBy,
    DateTimeOffset? DecidedAt,
    string? DecisionComment,
    string? ChangeNote);

/// <summary>Pending (or filtered) policy changes. ReviewRequired reports whether Gateway:Policy:TwoPersonReview is on.</summary>
public sealed record PolicyChangeListResponse(bool ReviewRequired, IReadOnlyList<PolicyChangeView> Items);

/// <summary>A save that was stored for review instead of applied. Returned with 202.</summary>
public sealed record PolicyChangeAcceptedResponse(PolicyChangeView PendingChange, IReadOnlyList<string> Warnings, IReadOnlyList<PolicyScenarioResult> ScenarioResults);

public sealed record PolicyChangeDecisionResponse(bool Success, string ReasonCode, string Message, PolicyChangeView Change);

public sealed record PolicyChangeDiffView(bool Identical, bool Truncated, int Added, int Removed, IReadOnlyList<PolicyDiffLine> Lines);

public sealed record PolicyChangeDetailView(PolicyChangeView Change, PolicyChangeDiffView Diff);

public sealed record PolicyDiffView(
    string PolicyId,
    int From,
    int To,
    bool Identical,
    bool Truncated,
    int Added,
    int Removed,
    IReadOnlyList<PolicyDiffLine> Lines);

public sealed class ApprovalDecisionRequest
{
    public string? Comment { get; set; }
}

/// <summary>Verified outcome of an Indeterminate write (AGW-APR-009). Outcome is confirmedExecuted or confirmedNotExecuted.</summary>
public sealed class ApprovalReconcileRequest
{
    public string? Outcome { get; set; }
    public string? Note { get; set; }
}

public sealed record ApprovalView(
    string Id,
    ApprovalStatus Status,
    string AgentId,
    string? AgentName,
    string ToolName,
    string ToolVersion,
    string TenantId,
    string UserObjectId,
    string? UserPrincipalName,
    string ClientAppId,
    AuthenticationMode AuthenticationMode,
    string PolicyId,
    int PolicyVersion,
    string ConnectionId,
    string ArgumentsHash,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    bool IsExpired,
    DateTimeOffset? DecidedAt,
    string? DecidedBy,
    string? DecisionComment,
    DateTimeOffset? ConsumedAt,
    DateTimeOffset? CompletedAt,
    string? FailureCode,
    DateTimeOffset? ReconciledAt = null,
    string? ReconciledBy = null,
    string? ReconciliationNote = null,
    int RequiredApprovals = 1,
    string? FirstApprovedBy = null,
    DateTimeOffset? FirstApprovedAt = null,
    string? FirstApprovalComment = null);

public sealed record ApprovalDetailView(ApprovalView Approval, JsonElement? Arguments, string? ArgumentsError);

public sealed record ApprovalDecisionResponse(bool Success, string ReasonCode, string Message, ApprovalView? Approval);

public sealed record AuditEventView(
    long Id,
    DateTimeOffset Timestamp,
    string CorrelationId,
    string? RequestId,
    string EventType,
    string ActorType,
    string ActorId,
    string? AgentId,
    string? TenantId,
    string? UserObjectId,
    string? ToolName,
    string? Operation,
    string? AuthenticationMode,
    string? PolicyId,
    int? PolicyVersion,
    string? PolicyDecision,
    string? ReasonCode,
    string? ApprovalId,
    string? Outcome,
    string? ErrorCategory,
    long? LatencyMs,
    JsonElement Metadata,
    string PreviousHash,
    string EventHash);

public sealed record AuditPageResponse(
    IReadOnlyList<AuditEventView> Items,
    int Total,
    int Limit,
    int Offset);

public sealed record FindingView(
    string Severity,
    string Code,
    string Title,
    string Description,
    string Remediation);

public sealed record PermissionExposureView(
    string AgentId,
    string Name,
    AuthenticationMode AuthenticationMode,
    string ConnectionId,
    string Risk,
    IReadOnlyList<string> Tools,
    IReadOnlyList<string> DelegatedPermissions,
    IReadOnlyList<string> ApplicationPermissions);

public sealed record CredentialHealthView(
    string ConnectionId,
    string Name,
    string Provider,
    bool CredentialConfigured,
    bool LiveVerified,
    string Summary);

public sealed record SecurityOverviewView(
    DateTimeOffset GeneratedAt,
    bool AuditChainValid,
    long AuditedEventsVerified,
    string AuditChainSummary,
    IReadOnlyDictionary<string, int> FindingCounts,
    IReadOnlyList<FindingView> Findings,
    IReadOnlyList<PermissionExposureView> PermissionExposure,
    IReadOnlyList<CredentialHealthView> CredentialHealth);

public sealed class DelegatedSessionRevokeRequest
{
    public string? Reason { get; set; }
}

/// <summary>The complete desired state. Every field is required: an omitted one must not read as "off".</summary>
public sealed class GatewayControlsUpdateRequest
{
    public bool? Frozen { get; set; }
    public bool? ReadOnly { get; set; }
    public List<string>? DisabledTools { get; set; }
    /// <summary>Version the caller read. A mismatch returns 409 so concurrent edits are never silently merged.</summary>
    public int? ExpectedVersion { get; set; }
}

public sealed record GatewayControlToolView(string Name, string Title, string Operation);

public sealed record GatewayControlsView(
    bool Frozen,
    bool ReadOnly,
    IReadOnlyList<string> DisabledTools,
    int Version,
    DateTimeOffset? UpdatedAt,
    string? UpdatedBy,
    IReadOnlyList<GatewayControlToolView> Tools);
