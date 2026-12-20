using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Audit;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Notifications;
using M365Gateway.Infrastructure.Observability;
using M365Gateway.Infrastructure.Security;
using M365Gateway.Infrastructure.Tools;

namespace M365Gateway.Infrastructure.Approvals;

public sealed record ApprovalBinding(
    string AgentId,
    string PolicyId,
    int PolicyVersion,
    string ConnectionId,
    string TenantId,
    string UserObjectId,
    string ClientAppId,
    AuthenticationMode AuthenticationMode,
    string ToolName,
    string ToolVersion,
    string ArgumentsHash);

public sealed record ApprovalOperationResult(bool Success, ApprovalEntity? Approval, string ReasonCode, string Message);
public sealed class ApprovalCapacityExceededException() : Exception("The pending approval limit has been reached.");

public sealed record ApprovalDetails(ApprovalEntity Approval, string ArgumentsJson);

/// <summary>The verified outcome an operator records for an Indeterminate write (AGW-APR-009).</summary>
public enum ApprovalReconciliationOutcome
{
    ConfirmedExecuted,
    ConfirmedNotExecuted,
}

public static class ApprovalCanonicalizer
{
    public static (string Json, string Hash) Canonicalize(JsonElement arguments)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            Write(writer, arguments);
        }
        var json = Encoding.UTF8.GetString(stream.ToArray());
        return (json, Convert.ToHexStringLower(SHA256.HashData(stream.ToArray())));
    }

    private static void Write(Utf8JsonWriter writer, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in element.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(property.Name);
                    Write(writer, property.Value);
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray()) Write(writer, item);
                writer.WriteEndArray();
                break;
            case JsonValueKind.String:
                writer.WriteStringValue(element.GetString());
                break;
            case JsonValueKind.Number:
                writer.WriteRawValue(element.GetRawText(), skipInputValidation: true);
                break;
            case JsonValueKind.True:
                writer.WriteBooleanValue(true);
                break;
            case JsonValueKind.False:
                writer.WriteBooleanValue(false);
                break;
            case JsonValueKind.Null:
                writer.WriteNullValue();
                break;
            default:
                throw new InvalidOperationException("Unsupported JSON value in approval arguments.");
        }
    }
}

/// <summary>
/// Single-use, identity/tenant/policy/tool/argument-bound human approvals.
/// State transitions use conditional SQL updates so two concurrent executions cannot both consume
/// the same approval.
/// </summary>
public sealed class ApprovalService(
    GatewayDbContext db,
    IPayloadProtector protector,
    TimeProvider timeProvider,
    IAuditService audit,
    IOptions<GatewaySettings> settings,
    ApprovalNotificationQueue notifications,
    ILogger<ApprovalService> logger)
{
    private const string ArgumentPurpose = "approval-arguments-v1";
    public const int MaxPendingPerAgent = 20;
    public const int MaxReconciliationNoteLength = 500;

    /// <summary>
    /// Application-mode calls carry a synthetic "application:" subject and calls without a signed-in
    /// user carry an empty one. Neither is a person, so only the per-agent cap applies to them.
    /// </summary>
    public static bool CarriesUserIdentity(ApprovalBinding binding) =>
        binding.AuthenticationMode != AuthenticationMode.Application &&
        !string.IsNullOrWhiteSpace(binding.UserObjectId) &&
        !binding.UserObjectId.StartsWith("application:", StringComparison.Ordinal);

    public static bool IsSelfApproval(ApprovalEntity approval, string adminId) =>
        !string.IsNullOrWhiteSpace(approval.UserObjectId) &&
        !string.IsNullOrWhiteSpace(adminId) &&
        string.Equals(approval.UserObjectId.Trim(), adminId.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>True when the first approver recorded on a two-approver request is the same identity as the caller.</summary>
    public static bool IsSameApprover(string? recordedApprover, string adminId) =>
        recordedApprover is not null &&
        string.Equals(recordedApprover.Trim(), adminId.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The result when a decision did not change the row. Distinguishes an expired request, a request whose first
    /// approval landed concurrently, and a request decided by someone else.
    /// </summary>
    private static ApprovalOperationResult UndecidedResult(ApprovalEntity? entity, DateTimeOffset now)
    {
        if (entity is null) return new ApprovalOperationResult(false, null, "not_found", "Approval request not found.");
        if (entity.Status == ApprovalStatus.Expired || (entity.Status == ApprovalStatus.Pending && entity.ExpiresAt <= now))
        {
            return new ApprovalOperationResult(false, entity, "approval_expired", "The approval request has expired.");
        }
        if (entity.Status == ApprovalStatus.Pending)
        {
            return new ApprovalOperationResult(false, entity, "approval_changed_concurrently",
                "The approval changed while it was being decided. Refresh it and try again.");
        }
        return new ApprovalOperationResult(false, entity, "approval_not_pending", $"Approval is already {entity.Status.ToString().ToLowerInvariant()}.");
    }

    public async Task<ApprovalEntity?> FindReusablePendingAsync(ApprovalBinding binding, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        return await db.Approvals.AsNoTracking()
            .Where(a => a.Status == ApprovalStatus.Pending && a.ExpiresAt > now)
            .Where(BindingPredicate(binding))
            .OrderByDescending(a => a.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<ApprovalEntity?> FindApprovedForExecutionAsync(ApprovalBinding binding, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        return await db.Approvals.AsNoTracking()
            .Where(a => a.Status == ApprovalStatus.Approved && a.ExpiresAt > now)
            .Where(BindingPredicate(binding))
            .OrderBy(a => a.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<ApprovalEntity> CreatePendingAsync(
        ApprovalBinding binding,
        string canonicalArgumentsJson,
        int ttlMinutes,
        string correlationId,
        CancellationToken cancellationToken,
        ToolRisk? risk = null)
    {
        return await audit.ExecuteSerializedAsync(async ct =>
        {
            var now = timeProvider.GetUtcNow();
            var existing = await FindReusablePendingAsync(binding, ct);
            if (existing is not null) return existing;
            var pendingCount = await db.Approvals.CountAsync(
                a => a.AgentId == binding.AgentId && a.Status == ApprovalStatus.Pending && a.ExpiresAt > now, ct);
            if (pendingCount >= MaxPendingPerAgent) throw new ApprovalCapacityExceededException();
            if (CarriesUserIdentity(binding))
            {
                // Counted in the same serialized section as the agent cap, so concurrent creation cannot
                // exceed either bound. Decided or expired requests leave the count automatically.
                var pendingForUser = await db.Approvals.CountAsync(
                    a => a.TenantId == binding.TenantId && a.UserObjectId == binding.UserObjectId &&
                         a.Status == ApprovalStatus.Pending && a.ExpiresAt > now, ct);
                if (pendingForUser >= settings.Value.Approvals.MaxPendingPerUser) throw new ApprovalCapacityExceededException();
            }

            var requiredApprovals = RequiredApprovalsFor(risk);
            var entity = new ApprovalEntity
            {
                Id = "apr_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)),
                RequiredApprovals = requiredApprovals,
                AgentId = binding.AgentId,
                PolicyId = binding.PolicyId,
                PolicyVersion = binding.PolicyVersion,
                ConnectionId = binding.ConnectionId,
                TenantId = binding.TenantId,
                UserObjectId = binding.UserObjectId,
                ClientAppId = binding.ClientAppId,
                AuthenticationMode = binding.AuthenticationMode,
                ToolName = binding.ToolName,
                ToolVersion = binding.ToolVersion,
                ArgumentsHash = binding.ArgumentsHash,
                ProtectedArguments = protector.Protect(canonicalArgumentsJson, ArgumentPurpose),
                Status = ApprovalStatus.Pending,
                CreatedAt = now,
                ExpiresAt = now.AddMinutes(Math.Clamp(ttlMinutes, 1, 240)),
            };
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            db.Approvals.Add(entity);
            await db.SaveChangesAsync(ct);
            await audit.AppendAsync(new AuditDraft
            {
                EventType = "approval.requested",
                ActorType = "Agent",
                ActorId = binding.AgentId,
                CorrelationId = correlationId,
                AgentId = binding.AgentId,
                TenantId = binding.TenantId,
                UserObjectId = binding.UserObjectId,
                ToolName = binding.ToolName,
                Operation = "write",
                AuthenticationMode = binding.AuthenticationMode.ToString(),
                PolicyId = binding.PolicyId,
                PolicyVersion = binding.PolicyVersion,
                PolicyDecision = "require_approval",
                ApprovalId = entity.Id,
                Outcome = "pending",
                ReasonCode = "approval_required",
                Metadata = RequestedMetadata(entity, binding),
            }, ct);
            await transaction.CommitAsync(ct);
            await NotifyNewPendingAsync(entity, binding, risk, ct);
            return entity;
        }, cancellationToken);
    }

    /// <summary>
    /// Approvals a new request needs for this tool risk (AGW-APR-008). Two when the two-approver rule is enabled and the
    /// risk is at or above its minimum, otherwise one. An unknown risk keeps the single approval.
    /// </summary>
    public int RequiredApprovalsFor(ToolRisk? risk)
    {
        var rule = settings.Value.Approvals.TwoApprover;
        if (!rule.Enabled || risk is null) return 1;
        return ToolClassification.Rank(risk.Value) >= ToolClassification.Rank(rule.MinimumRisk) ? 2 : 1;
    }

    private static Dictionary<string, string> RequestedMetadata(ApprovalEntity entity, ApprovalBinding binding)
    {
        var metadata = new Dictionary<string, string>
        {
            ["expiresAt"] = entity.ExpiresAt.ToString("O"),
            ["toolVersion"] = binding.ToolVersion,
        };
        if (entity.RequiredApprovals > 1) metadata["requiredApprovals"] = entity.RequiredApprovals.ToString(CultureInfo.InvariantCulture);
        return metadata;
    }

    /// <summary>
    /// Queues the optional outbound notification for a newly created approval request (AGW-APR-004). It runs after the
    /// commit and never throws, so a notification problem cannot fail the tool call that asked for approval.
    /// </summary>
    private async Task NotifyNewPendingAsync(ApprovalEntity entity, ApprovalBinding binding, ToolRisk? risk, CancellationToken cancellationToken)
    {
        if (!notifications.Enabled) return;
        try
        {
            var agentName = await db.Agents.AsNoTracking()
                .Where(a => a.Id == binding.AgentId)
                .Select(a => a.Name)
                .FirstOrDefaultAsync(cancellationToken) ?? binding.AgentId;
            notifications.TryEnqueue(new ApprovalNotification(
                entity.Id,
                binding.ToolName,
                agentName,
                risk?.ToString().ToLowerInvariant() ?? "unknown",
                entity.ExpiresAt,
                settings.Value.PublicBaseUrl.TrimEnd('/') + "/admin/approvals",
                entity.RequiredApprovals));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not queue the approval webhook notification for approval {ApprovalId}.", entity.Id);
        }
    }

    public async Task<bool> TryConsumeAsync(string approvalId, ApprovalBinding binding, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var updated = await db.Approvals
                .Where(a => a.Id == approvalId && a.Status == ApprovalStatus.Approved && a.ExpiresAt > now)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(a => a.Status, ApprovalStatus.Consumed)
                    .SetProperty(a => a.ConsumedAt, now), cancellationToken);
            if (updated != 1)
            {
                await transaction.RollbackAsync(cancellationToken);
                return false;
            }

            // Any duplicate pending/approved request for the identical binding is superseded so
            // a later retry can never consume a second approval for the same logical action.
            await db.Approvals
                .Where(a => a.Id != approvalId && (a.Status == ApprovalStatus.Pending || a.Status == ApprovalStatus.Approved))
                .Where(BindingPredicate(binding))
                .ExecuteUpdateAsync(s => s
                    .SetProperty(a => a.Status, ApprovalStatus.Cancelled)
                    .SetProperty(a => a.FailureCode, "superseded")
                    .SetProperty(a => a.CompletedAt, now), cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return true;
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken);
            throw;
        }
    }

    public async Task MarkCompletedAsync(ApprovalEntity approval, string correlationId, CancellationToken cancellationToken)
    {
        await audit.ExecuteSerializedAsync(async ct =>
        {
            var now = timeProvider.GetUtcNow();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var updated = await db.Approvals.Where(a => a.Id == approval.Id && a.Status == ApprovalStatus.Consumed)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(a => a.Status, ApprovalStatus.Completed)
                    .SetProperty(a => a.CompletedAt, now), ct);
            if (updated != 1)
            {
                throw new InvalidOperationException($"Approval {approval.Id} could not transition from Consumed to Completed.");
            }
            await AppendApprovalAudit(approval, "approval.completed", "completed", correlationId, "approved_action_completed", ct);
            await transaction.CommitAsync(ct);
            return true;
        }, cancellationToken);
    }

    public async Task MarkFailedAsync(ApprovalEntity approval, ApprovalStatus terminalStatus, string failureCode, string correlationId, CancellationToken cancellationToken)
    {
        if (terminalStatus is not (ApprovalStatus.Failed or ApprovalStatus.Indeterminate))
        {
            throw new ArgumentOutOfRangeException(nameof(terminalStatus));
        }

        await audit.ExecuteSerializedAsync(async ct =>
        {
            var now = timeProvider.GetUtcNow();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var updated = await db.Approvals.Where(a => a.Id == approval.Id && a.Status == ApprovalStatus.Consumed)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(a => a.Status, terminalStatus)
                    .SetProperty(a => a.FailureCode, failureCode)
                    .SetProperty(a => a.CompletedAt, now), ct);
            if (updated != 1)
            {
                throw new InvalidOperationException($"Approval {approval.Id} could not transition from Consumed to {terminalStatus}.");
            }
            await AppendApprovalAudit(approval, "approval.execution_failed", terminalStatus == ApprovalStatus.Indeterminate ? "indeterminate" : "failed",
                correlationId, failureCode, ct);
            await transaction.CommitAsync(ct);
            return true;
        }, cancellationToken);
    }

    public async Task<ApprovalOperationResult> ApproveAsync(string approvalId, string adminId, string? comment, string correlationId, CancellationToken cancellationToken, string actorType = "Administrator")
    {
        return await audit.ExecuteSerializedAsync(async ct =>
        {
            var now = timeProvider.GetUtcNow();
            var safeComment = NormalizeComment(comment);
            var target = await db.Approvals.AsNoTracking().FirstOrDefaultAsync(a => a.Id == approvalId, ct);
            if (target is null) return new ApprovalOperationResult(false, null, "not_found", "Approval request not found.");
            if (target.Status == ApprovalStatus.Pending && target.ExpiresAt > now && IsSelfApproval(target, adminId))
            {
                await AppendApprovalAudit(target, "approval.self_approval_denied", "denied", correlationId,
                    "self_approval_forbidden", ct, adminId, actorType);
                return new ApprovalOperationResult(false, target, "self_approval_forbidden",
                    "The requesting user cannot approve their own operation. A different administrator must decide.");
            }
            if (target.Status == ApprovalStatus.Pending && target.ExpiresAt > now && IsSameApprover(target.FirstApprovedBy, adminId))
            {
                // Only a two-approver request has a first approver, so a single-approval request never reaches this refusal.
                await AppendApprovalAudit(target, "approval.second_approval_denied", "denied", correlationId,
                    "distinct_approver_required", ct, adminId, actorType);
                return new ApprovalOperationResult(false, target, "distinct_approver_required",
                    "This approver already gave the first approval. A different approver must give the second approval.");
            }

            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            if (target.RequiredApprovals > 1 && target.FirstApprovedBy is null)
            {
                // The first of two approvals. The request stays pending; FirstApprovedBy is set only while it is still empty.
                var firstRecorded = await db.Approvals
                    .Where(a => a.Id == approvalId && a.Status == ApprovalStatus.Pending && a.ExpiresAt > now && a.FirstApprovedBy == null)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(a => a.FirstApprovedBy, adminId.Trim())
                        .SetProperty(a => a.FirstApprovedAt, now)
                        .SetProperty(a => a.FirstApprovalComment, safeComment), ct);
                var current = await db.Approvals.AsNoTracking().FirstOrDefaultAsync(a => a.Id == approvalId, ct);
                if (firstRecorded != 1)
                {
                    await transaction.RollbackAsync(ct);
                    return UndecidedResult(current, now);
                }

                await audit.AppendAsync(new AuditDraft
                {
                    EventType = "approval.first_approved",
                    ActorType = actorType,
                    ActorId = adminId,
                    CorrelationId = correlationId,
                    AgentId = current!.AgentId,
                    TenantId = current.TenantId,
                    UserObjectId = current.UserObjectId,
                    ToolName = current.ToolName,
                    Operation = "write",
                    AuthenticationMode = current.AuthenticationMode.ToString(),
                    PolicyId = current.PolicyId,
                    PolicyVersion = current.PolicyVersion,
                    ApprovalId = current.Id,
                    Outcome = "pending_second_approval",
                    ReasonCode = "first_of_two_approved",
                    Metadata = new Dictionary<string, string>
                    {
                        ["requiredApprovals"] = current.RequiredApprovals.ToString(CultureInfo.InvariantCulture),
                        ["toolVersion"] = current.ToolVersion,
                    },
                }, ct);
                await transaction.CommitAsync(ct);
                RecordTransition("partially_approved");
                return new ApprovalOperationResult(true, current, "first_approval_recorded",
                    "First approval recorded. A second approval from a different approver is required before the gateway can execute.");
            }

            // A two-approver request is finalised only while its first approver is still the one recorded.
            var firstApprover = target.FirstApprovedBy;
            var pendingForDecision = db.Approvals.Where(a => a.Id == approvalId && a.Status == ApprovalStatus.Pending && a.ExpiresAt > now);
            if (target.RequiredApprovals > 1) pendingForDecision = pendingForDecision.Where(a => a.FirstApprovedBy == firstApprover);
            var updated = await pendingForDecision.ExecuteUpdateAsync(s => s
                .SetProperty(a => a.Status, ApprovalStatus.Approved)
                .SetProperty(a => a.DecidedAt, now)
                .SetProperty(a => a.DecidedBy, adminId)
                .SetProperty(a => a.DecisionComment, safeComment), ct);

            var entity = await db.Approvals.AsNoTracking().FirstOrDefaultAsync(a => a.Id == approvalId, ct);
            if (updated != 1)
            {
                await transaction.RollbackAsync(ct);
                return UndecidedResult(entity, now);
            }

            var finalMetadata = target.RequiredApprovals > 1
                ? new Dictionary<string, string>
                {
                    ["requiredApprovals"] = target.RequiredApprovals.ToString(CultureInfo.InvariantCulture),
                    ["firstApprovedBy"] = firstApprover!,
                }
                : null;
            await AppendApprovalAudit(entity!, "approval.approved", "approved", correlationId, "human_approved", ct, adminId, actorType, finalMetadata);
            await transaction.CommitAsync(ct);
            RecordTransition("approved");
            return new ApprovalOperationResult(true, entity, "approved", "Approval recorded. The agent must retry the exact operation; the gateway will revalidate and execute once.");
        }, cancellationToken);
    }

    public async Task<ApprovalOperationResult> RejectAsync(string approvalId, string adminId, string? comment, string correlationId, CancellationToken cancellationToken, string actorType = "Administrator")
    {
        return await audit.ExecuteSerializedAsync(async ct =>
        {
            var now = timeProvider.GetUtcNow();
            var safeComment = NormalizeComment(comment);
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var updated = await db.Approvals
                .Where(a => a.Id == approvalId && a.Status == ApprovalStatus.Pending && a.ExpiresAt > now)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(a => a.Status, ApprovalStatus.Rejected)
                    .SetProperty(a => a.DecidedAt, now)
                    .SetProperty(a => a.DecidedBy, adminId)
                    .SetProperty(a => a.DecisionComment, safeComment), ct);

            var entity = await db.Approvals.AsNoTracking().FirstOrDefaultAsync(a => a.Id == approvalId, ct);
            if (updated != 1)
            {
                await transaction.RollbackAsync(ct);
                if (entity is null) return new ApprovalOperationResult(false, null, "not_found", "Approval request not found.");
                if (entity.Status == ApprovalStatus.Expired || (entity.Status == ApprovalStatus.Pending && entity.ExpiresAt <= now))
                {
                    return new ApprovalOperationResult(false, entity, "approval_expired", "The approval request has expired.");
                }
                return new ApprovalOperationResult(false, entity, "approval_not_pending", $"Approval is already {entity.Status.ToString().ToLowerInvariant()}.");
            }

            await AppendApprovalAudit(entity!, "approval.rejected", "rejected", correlationId, "human_rejected", ct, adminId, actorType);
            await transaction.CommitAsync(ct);
            RecordTransition("rejected");
            return new ApprovalOperationResult(true, entity, "rejected", "Approval request rejected.");
        }, cancellationToken);
    }

    /// <summary>
    /// Delegates a pending approval request to another approver (AGW-APR-007). Records a tamper-evident
    /// <c>approval.delegated</c> audit event and refuses delegation to the requesting user.
    /// </summary>
    public async Task<ApprovalOperationResult> DelegateAsync(
        string approvalId,
        string actorId,
        string delegateTo,
        string? reason,
        string correlationId,
        CancellationToken cancellationToken,
        string actorType = "Administrator")
    {
        var target = delegateTo?.Trim();
        if (string.IsNullOrWhiteSpace(target) || target.Length > 200)
        {
            return new ApprovalOperationResult(false, null, "invalid_delegate", "delegateTo must be a non-empty identifier up to 200 characters.");
        }

        return await audit.ExecuteSerializedAsync(async ct =>
        {
            var now = timeProvider.GetUtcNow();
            var entity = await db.Approvals.AsNoTracking().FirstOrDefaultAsync(a => a.Id == approvalId, ct);
            if (entity is null)
            {
                return new ApprovalOperationResult(false, null, "not_found", "Approval request not found.");
            }
            if (entity.Status == ApprovalStatus.Expired || (entity.Status == ApprovalStatus.Pending && entity.ExpiresAt <= now))
            {
                return new ApprovalOperationResult(false, entity, "approval_expired", "The approval request has expired.");
            }
            if (entity.Status != ApprovalStatus.Pending)
            {
                return new ApprovalOperationResult(false, entity, "approval_not_pending", $"Approval is already {entity.Status.ToString().ToLowerInvariant()}.");
            }
            if (!string.IsNullOrWhiteSpace(entity.UserObjectId) &&
                string.Equals(entity.UserObjectId, target, StringComparison.OrdinalIgnoreCase))
            {
                return new ApprovalOperationResult(false, entity, "self_delegation_forbidden", "An approval cannot be delegated to the requesting user.");
            }

            await audit.AppendAsync(new AuditDraft
            {
                CorrelationId = correlationId,
                EventType = "approval.delegated",
                ActorType = actorType,
                ActorId = actorId,
                AgentId = entity.AgentId,
                TenantId = entity.TenantId,
                UserObjectId = entity.UserObjectId,
                ToolName = entity.ToolName,
                ApprovalId = entity.Id,
                Outcome = "delegated",
                ReasonCode = "approval_delegated",
                Metadata = new Dictionary<string, string>
                {
                    ["delegatedBy"] = actorId,
                    ["delegatedTo"] = target,
                    ["reason"] = NormalizeComment(reason) ?? string.Empty,
                },
            }, ct);

            return new ApprovalOperationResult(true, entity, "delegated", $"Approval delegated to {target}.");
        }, cancellationToken);
    }

    /// <summary>
    /// Records the verified outcome of an Indeterminate write (AGW-APR-009). It only records a verdict: nothing is
    /// executed, the write is not retried, and the approval is final afterwards. The requesting user cannot reconcile
    /// their own write, the same rule that applies to self-approval.
    /// </summary>
    public async Task<ApprovalOperationResult> ReconcileAsync(
        string approvalId,
        string adminId,
        ApprovalReconciliationOutcome outcome,
        string? note,
        string correlationId,
        CancellationToken cancellationToken,
        string actorType = "Administrator")
    {
        // Input is checked before the lock is taken. The note is rejected rather than truncated, so the stored
        // evidence is exactly what the operator wrote.
        var trimmedNote = note?.Trim();
        if (string.IsNullOrEmpty(trimmedNote))
        {
            return new ApprovalOperationResult(false, null, "reconciliation_note_required",
                "A note describing how the outcome was verified is required.");
        }
        if (trimmedNote.Length > MaxReconciliationNoteLength)
        {
            return new ApprovalOperationResult(false, null, "reconciliation_note_too_long",
                $"The reconciliation note must be {MaxReconciliationNoteLength} characters or fewer.");
        }

        return await audit.ExecuteSerializedAsync(async ct =>
        {
            var now = timeProvider.GetUtcNow();
            var target = await db.Approvals.AsNoTracking().FirstOrDefaultAsync(a => a.Id == approvalId, ct);
            if (target is null) return new ApprovalOperationResult(false, null, "not_found", "Approval request not found.");
            if (target.Status != ApprovalStatus.Indeterminate)
            {
                return new ApprovalOperationResult(false, target, "approval_not_indeterminate",
                    $"Only an Indeterminate approval can be reconciled. This approval is {target.Status.ToString().ToLowerInvariant()}.");
            }
            if (IsSelfApproval(target, adminId))
            {
                await AppendApprovalAudit(target, "approval.self_reconciliation_denied", "denied", correlationId,
                    "self_reconciliation_forbidden", ct, adminId, actorType);
                return new ApprovalOperationResult(false, target, "self_reconciliation_forbidden",
                    "The requesting user cannot reconcile their own operation. A different administrator must record the outcome.");
            }

            var recorded = outcome == ApprovalReconciliationOutcome.ConfirmedExecuted
                ? ApprovalStatus.ConfirmedExecuted
                : ApprovalStatus.ConfirmedNotExecuted;
            var auditOutcome = outcome == ApprovalReconciliationOutcome.ConfirmedExecuted ? "confirmed_executed" : "confirmed_not_executed";
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            // The status condition is part of the write, so a decision that landed after the read above cannot be
            // overwritten, and a reconciled approval can never be changed again.
            var updated = await db.Approvals
                .Where(a => a.Id == approvalId && a.Status == ApprovalStatus.Indeterminate)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(a => a.Status, recorded)
                    .SetProperty(a => a.ReconciledAt, now)
                    .SetProperty(a => a.ReconciledBy, adminId)
                    .SetProperty(a => a.ReconciliationNote, trimmedNote), ct);

            var entity = await db.Approvals.AsNoTracking().FirstOrDefaultAsync(a => a.Id == approvalId, ct);
            if (updated != 1)
            {
                await transaction.RollbackAsync(ct);
                if (entity is null) return new ApprovalOperationResult(false, null, "not_found", "Approval request not found.");
                return new ApprovalOperationResult(false, entity, "approval_not_indeterminate",
                    $"Only an Indeterminate approval can be reconciled. This approval is {entity.Status.ToString().ToLowerInvariant()}.");
            }

            await audit.AppendAsync(new AuditDraft
            {
                EventType = "approval.reconciled",
                ActorType = actorType,
                ActorId = adminId,
                CorrelationId = correlationId,
                AgentId = target.AgentId,
                TenantId = target.TenantId,
                UserObjectId = target.UserObjectId,
                ToolName = target.ToolName,
                Operation = "write",
                AuthenticationMode = target.AuthenticationMode.ToString(),
                PolicyId = target.PolicyId,
                PolicyVersion = target.PolicyVersion,
                ApprovalId = target.Id,
                Outcome = auditOutcome,
                ReasonCode = "operator_reconciled",
                Metadata = new Dictionary<string, string>
                {
                    ["previousStatus"] = ApprovalStatus.Indeterminate.ToString().ToLowerInvariant(),
                    ["reconciliationNote"] = trimmedNote,
                    ["toolVersion"] = target.ToolVersion,
                },
            }, ct);
            await transaction.CommitAsync(ct);
            RecordTransition("reconciled");
            return new ApprovalOperationResult(true, entity, "reconciled",
                "Outcome recorded. Nothing was executed or retried, and the approval is now final.");
        }, cancellationToken);
    }

    public async Task<int> ExpireDueAsync(CancellationToken cancellationToken)
    {
        return await audit.ExecuteSerializedAsync(async ct =>
        {
            var now = timeProvider.GetUtcNow();
            var due = await db.Approvals.AsNoTracking()
                .Where(a => (a.Status == ApprovalStatus.Pending || a.Status == ApprovalStatus.Approved) && a.ExpiresAt <= now)
                .Select(a => new { a.Id, a.Status, a.AgentId, a.ToolName, a.TenantId, a.UserObjectId, a.PolicyId, a.PolicyVersion })
                .ToListAsync(ct);
            if (due.Count == 0) return 0;
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var count = 0;
            foreach (var item in due)
            {
                var updated = await db.Approvals
                    .Where(a => a.Id == item.Id && (a.Status == ApprovalStatus.Pending || a.Status == ApprovalStatus.Approved) && a.ExpiresAt <= now)
                    .ExecuteUpdateAsync(s => s.SetProperty(a => a.Status, ApprovalStatus.Expired), ct);
                if (updated == 1)
                {
                    count++;
                    await audit.AppendAsync(new AuditDraft
                    {
                        EventType = "approval.expired",
                        ActorType = "System",
                        ActorId = "approval-expiry-worker",
                        AgentId = item.AgentId,
                        TenantId = item.TenantId,
                        UserObjectId = item.UserObjectId,
                        ToolName = item.ToolName,
                        Operation = "write",
                        PolicyId = item.PolicyId,
                        PolicyVersion = item.PolicyVersion,
                        ApprovalId = item.Id,
                        Outcome = "expired",
                        ReasonCode = "approval_expired",
                        Metadata = new Dictionary<string, string>
                        {
                            ["previousStatus"] = item.Status.ToString().ToLowerInvariant(),
                        },
                    }, ct);
                }
            }
            await transaction.CommitAsync(ct);
            return count;
        }, cancellationToken);
    }

    /// <summary>
    /// AGW-APR-007. Queues at most one escalation notice for each pending request that has waited longer than the
    /// configured interval and has not yet expired. Notification only: the request's status, approvers, approval count and
    /// decision rules are not read or changed here, and nothing is delegated. EscalatedAt records the notice, so each
    /// request is escalated once, including across replicas. Each notice is queued only after its transaction commits.
    /// Returns the number of notices queued.
    /// </summary>
    public async Task<int> EscalateDueAsync(CancellationToken cancellationToken)
    {
        var webhook = settings.Value.ApprovalWebhook;
        if (!notifications.Enabled || webhook.EscalateAfterMinutes is not { } intervalMinutes) return 0;

        var escalated = await audit.ExecuteSerializedAsync(async ct =>
        {
            var now = timeProvider.GetUtcNow();
            var cutoff = now.AddMinutes(-intervalMinutes);
            var due = await db.Approvals.AsNoTracking()
                .Where(a => a.Status == ApprovalStatus.Pending && a.EscalatedAt == null && a.CreatedAt <= cutoff && a.ExpiresAt > now)
                .Select(a => new { a.Id, a.AgentId, a.ToolName, a.ExpiresAt, a.RequiredApprovals, a.TenantId, a.UserObjectId, a.PolicyId, a.PolicyVersion })
                .ToListAsync(ct);
            var marked = new List<(string Id, string AgentId, string ToolName, DateTimeOffset ExpiresAt, int RequiredApprovals)>();
            if (due.Count == 0) return marked;

            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            foreach (var item in due)
            {
                var updated = await db.Approvals
                    .Where(a => a.Id == item.Id && a.Status == ApprovalStatus.Pending && a.EscalatedAt == null)
                    .ExecuteUpdateAsync(s => s.SetProperty(a => a.EscalatedAt, (DateTimeOffset?)now), ct);
                if (updated != 1) continue;

                marked.Add((item.Id, item.AgentId, item.ToolName, item.ExpiresAt, item.RequiredApprovals));
                await audit.AppendAsync(new AuditDraft
                {
                    EventType = "approval.escalated",
                    ActorType = "System",
                    ActorId = "approval-escalation-worker",
                    AgentId = item.AgentId,
                    TenantId = item.TenantId,
                    UserObjectId = item.UserObjectId,
                    ToolName = item.ToolName,
                    Operation = "write",
                    PolicyId = item.PolicyId,
                    PolicyVersion = item.PolicyVersion,
                    ApprovalId = item.Id,
                    Outcome = "escalated",
                    ReasonCode = "approval_escalated",
                    Metadata = new Dictionary<string, string>
                    {
                        ["intervalMinutes"] = intervalMinutes.ToString(CultureInfo.InvariantCulture),
                    },
                }, ct);
            }
            await transaction.CommitAsync(ct);
            return marked;
        }, cancellationToken);

        foreach (var item in escalated)
        {
            try
            {
                var agentName = await db.Agents.AsNoTracking()
                    .Where(a => a.Id == item.AgentId)
                    .Select(a => a.Name)
                    .FirstOrDefaultAsync(cancellationToken) ?? item.AgentId;
                var risk = ToolCatalog.TryGet(item.ToolName, out var definition)
                    ? definition.Risk.ToString().ToLowerInvariant()
                    : "unknown";
                notifications.TryEnqueue(new ApprovalNotification(
                    item.Id,
                    item.ToolName,
                    agentName,
                    risk,
                    item.ExpiresAt,
                    settings.Value.PublicBaseUrl.TrimEnd('/') + "/admin/approvals",
                    item.RequiredApprovals,
                    ApprovalNotificationKind.Escalated));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Could not queue the escalation notification for approval {ApprovalId}.", item.Id);
            }
        }
        return escalated.Count;
    }

    public async Task<ApprovalDetails?> GetDetailsAsync(string approvalId, CancellationToken cancellationToken)
    {
        var entity = await db.Approvals.AsNoTracking().FirstOrDefaultAsync(a => a.Id == approvalId, cancellationToken);
        if (entity is null) return null;
        try
        {
            var json = protector.Unprotect(entity.ProtectedArguments, ArgumentPurpose);
            return new ApprovalDetails(entity, json);
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return new ApprovalDetails(entity, "{\"_error\":\"Arguments cannot be decrypted with the current key ring; reject this request.\"}");
        }
    }

    /// <summary>
    /// Counts one committed human transition. Called only after the transition commits, so a refused or rolled
    /// back decision records nothing. Expiry and execution outcomes are not human transitions and are not counted here.
    /// </summary>
    private static void RecordTransition(string transition) =>
        GatewayTelemetry.ApprovalTransitions.Add(1, new KeyValuePair<string, object?>("transition", transition));

    private async Task AppendApprovalAudit(
        ApprovalEntity approval,
        string eventType,
        string outcome,
        string? correlationId,
        string reasonCode,
        CancellationToken cancellationToken,
        string? adminId = null,
        string actorType = "Administrator",
        IReadOnlyDictionary<string, string>? extraMetadata = null)
    {
        var metadata = new Dictionary<string, string>
        {
            ["toolVersion"] = approval.ToolVersion,
        };
        if (extraMetadata is not null)
        {
            foreach (var (key, value) in extraMetadata) metadata[key] = value;
        }
        await audit.AppendAsync(new AuditDraft
        {
            EventType = eventType,
            ActorType = adminId is null ? "System" : actorType,
            ActorId = adminId ?? "approval-engine",
            CorrelationId = correlationId,
            AgentId = approval.AgentId,
            TenantId = approval.TenantId,
            UserObjectId = approval.UserObjectId,
            ToolName = approval.ToolName,
            Operation = "write",
            AuthenticationMode = approval.AuthenticationMode.ToString(),
            PolicyId = approval.PolicyId,
            PolicyVersion = approval.PolicyVersion,
            ApprovalId = approval.Id,
            Outcome = outcome,
            ReasonCode = reasonCode,
            Metadata = metadata,
        }, cancellationToken);
    }

    private static System.Linq.Expressions.Expression<Func<ApprovalEntity, bool>> BindingPredicate(ApprovalBinding b) =>
        a => a.AgentId == b.AgentId &&
             a.PolicyId == b.PolicyId &&
             a.PolicyVersion == b.PolicyVersion &&
             a.ConnectionId == b.ConnectionId &&
             a.TenantId == b.TenantId &&
             a.UserObjectId == b.UserObjectId &&
             a.ClientAppId == b.ClientAppId &&
             a.AuthenticationMode == b.AuthenticationMode &&
             a.ToolName == b.ToolName &&
             a.ToolVersion == b.ToolVersion &&
             a.ArgumentsHash == b.ArgumentsHash;

    private static string? NormalizeComment(string? comment)
    {
        if (string.IsNullOrWhiteSpace(comment)) return null;
        var trimmed = comment.Trim();
        return trimmed.Length > 500 ? trimmed[..500] : trimmed;
    }
}
