using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using M365Gateway.Core.Policy;
using M365Gateway.Infrastructure.Audit;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Policy;

namespace M365Gateway.Infrastructure.Admin;

public static class PolicyChangeKinds
{
    public const string PolicyCreate = "policy_create";
    public const string PolicyUpdate = "policy_update";
    public const string AgentUpdate = "agent_update";
}

public static class PolicyChangeStatuses
{
    public const string Pending = "pending";
    public const string Applied = "applied";
    public const string Rejected = "rejected";
    public const string Withdrawn = "withdrawn";
}

/// <summary>
/// Outcome of a review step. On failure <see cref="ReasonCode"/> names the refusal and <see cref="Change"/> is the
/// change as it stood, when there is one.
/// </summary>
public sealed record PolicyChangeResult(
    bool Success,
    string ReasonCode,
    string Message,
    PolicyChangeEntity? Change,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<PolicyScenarioResult> ScenarioResults);

/// <summary>
/// Two-person review of policy changes (AGW-POL-004). A proposed change is stored, not applied. Approval applies it in
/// the same transaction that records the decision, after a different administrator identity has approved it. Every
/// proposal, refusal, approval, rejection and withdrawal is written to the audit chain.
/// </summary>
public sealed class PolicyChangeService(
    GatewayDbContext db,
    RegistryService registry,
    IAuditService audit,
    TimeProvider timeProvider)
{
    private static readonly JsonSerializerOptions IndentedOptions = new() { WriteIndented = true };

    /// <summary>Identities compare case-insensitively. The bootstrap key is the identity "bootstrap-admin".</summary>
    public static bool SameIdentity(string? left, string? right) =>
        !string.IsNullOrWhiteSpace(left) && !string.IsNullOrWhiteSpace(right) &&
        string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);

    public async Task<PolicyChangeResult> ProposePolicyCreateAsync(PolicyDraft draft, string proposerId, string correlationId, CancellationToken cancellationToken)
    {
        return await audit.ExecuteSerializedAsync(async ct =>
        {
            // A check writes nothing, so it has no saved policy; it passed when it reports no errors.
            var check = await registry.CheckPolicyCreateAsync(draft, ct);
            if (check.Errors.Count > 0) return FromFailure(check);

            var change = NewChange(PolicyChangeKinds.PolicyCreate, proposerId);
            change.TargetName = draft.Name;
            change.Description = draft.Description?.Trim();
            change.DocumentJson = draft.DocumentJson;
            change.ScenariosJson = PolicyScenarioJson.Serialize(PolicyScenarioValidator.Normalize(draft.Scenarios ?? []));
            change.ChangeNote = draft.ChangeNote?.Trim();
            return await SaveProposalAsync(change, correlationId, check.Warnings, check.ScenarioResults ?? [], ct);
        }, cancellationToken);
    }

    public async Task<PolicyChangeResult> ProposePolicyUpdateAsync(string policyId, PolicyUpdateDraft draft, string proposerId, string correlationId, CancellationToken cancellationToken)
    {
        return await audit.ExecuteSerializedAsync(async ct =>
        {
            var check = await registry.CheckPolicyUpdateAsync(policyId, draft, ct);
            if (check.Errors.Count > 0) return FromFailure(check);

            var current = await db.Policies.AsNoTracking().FirstAsync(p => p.Id == policyId, ct);
            var change = NewChange(PolicyChangeKinds.PolicyUpdate, proposerId);
            change.PolicyId = policyId;
            change.TargetName = current.Name;
            change.BaseVersion = draft.ExpectedVersion;
            change.Description = draft.Description?.Trim();
            change.DocumentJson = draft.DocumentJson;
            // A save without a scenario list keeps the stored scenarios, as a direct save does.
            change.ScenariosJson = draft.Scenarios is null
                ? current.ScenariosJson
                : PolicyScenarioJson.Serialize(PolicyScenarioValidator.Normalize(draft.Scenarios));
            change.ChangeNote = draft.ChangeNote?.Trim();
            return await SaveProposalAsync(change, correlationId, check.Warnings, check.ScenarioResults ?? [], ct);
        }, cancellationToken);
    }

    public async Task<PolicyChangeResult> ProposeAgentUpdateAsync(string agentId, AgentUpdateDraft draft, string proposerId, string correlationId, CancellationToken cancellationToken)
    {
        return await audit.ExecuteSerializedAsync(async ct =>
        {
            var check = await registry.CheckAgentUpdateAsync(agentId, draft, ct);
            if (!check.Success || check.Value is null)
            {
                return new PolicyChangeResult(false, check.ErrorCode ?? "validation_failed", FirstError(check.Errors, "The agent could not be updated."), null, check.Errors, [], []);
            }

            var change = NewChange(PolicyChangeKinds.AgentUpdate, proposerId);
            change.AgentId = agentId;
            change.PolicyId = draft.PolicyId;
            change.TargetName = check.Value.Name;
            change.BaseFingerprint = RegistryService.AgentFingerprint(check.Value);
            change.PayloadJson = JsonSerializer.Serialize(draft);
            return await SaveProposalAsync(change, correlationId, [], [], ct);
        }, cancellationToken);
    }

    public Task<PolicyChangeResult> ApproveAsync(string changeId, string reviewerId, string? comment, string correlationId, CancellationToken cancellationToken) =>
        audit.ExecuteSerializedAsync(async ct =>
        {
            var change = await db.PolicyChanges.AsNoTracking().FirstOrDefaultAsync(c => c.Id == changeId, ct);
            if (change is null) return new PolicyChangeResult(false, "not_found", "Policy change not found.", null, ["Policy change not found."], [], []);
            if (change.Status != PolicyChangeStatuses.Pending)
            {
                return await RefuseAsync(change, reviewerId, correlationId, "change_not_pending", $"The change is already {change.Status}.", ct);
            }
            if (SameIdentity(change.ProposedBy, reviewerId))
            {
                return await RefuseAsync(change, reviewerId, correlationId, "self_approval_forbidden",
                    "The administrator who proposed a change cannot approve it. A different administrator must decide.", ct);
            }

            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var applied = await ApplyAsync(change, reviewerId, ct);
            if (!applied.Success)
            {
                // Nothing from the failed apply may commit. The refusal is recorded in its own write.
                await transaction.RollbackAsync(ct);
                db.ChangeTracker.Clear();
                return await RefuseAsync(change, reviewerId, correlationId, applied.ReasonCode, applied.Message, ct, applied.ScenarioResults);
            }

            var now = timeProvider.GetUtcNow();
            var updated = await db.PolicyChanges
                .Where(c => c.Id == changeId && c.Status == PolicyChangeStatuses.Pending)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(c => c.Status, PolicyChangeStatuses.Applied)
                    .SetProperty(c => c.DecidedBy, reviewerId)
                    .SetProperty(c => c.DecidedAt, now)
                    .SetProperty(c => c.DecisionComment, Trim(comment))
                    .SetProperty(c => c.AppliedVersion, applied.AppliedVersion)
                    .SetProperty(c => c.PolicyId, applied.PolicyId ?? change.PolicyId), ct);
            if (updated != 1) throw new InvalidOperationException($"Policy change {changeId} could not move from pending to applied.");

            var decided = await db.PolicyChanges.AsNoTracking().FirstAsync(c => c.Id == changeId, ct);
            var approvedMetadata = new Dictionary<string, string>();
            if (applied.AppliedVersion is { } appliedVersion)
            {
                approvedMetadata["appliedVersion"] = appliedVersion.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            await AuditAsync("policy.change_approved", reviewerId, decided, "applied", "two_person_approved", correlationId, ct, approvedMetadata);
            await transaction.CommitAsync(ct);
            return new PolicyChangeResult(true, "applied", "Change approved and applied.", decided, [], [], applied.ScenarioResults);
        }, cancellationToken);

    public Task<PolicyChangeResult> RejectAsync(string changeId, string reviewerId, string? comment, string correlationId, CancellationToken cancellationToken) =>
        audit.ExecuteSerializedAsync(async ct =>
        {
            var change = await db.PolicyChanges.AsNoTracking().FirstOrDefaultAsync(c => c.Id == changeId, ct);
            if (change is null) return new PolicyChangeResult(false, "not_found", "Policy change not found.", null, ["Policy change not found."], [], []);
            if (change.Status != PolicyChangeStatuses.Pending)
            {
                return await RefuseAsync(change, reviewerId, correlationId, "change_not_pending", $"The change is already {change.Status}.", ct);
            }
            if (SameIdentity(change.ProposedBy, reviewerId))
            {
                return await RefuseAsync(change, reviewerId, correlationId, "self_approval_forbidden",
                    "The administrator who proposed a change cannot reject it. Withdraw it instead.", ct);
            }
            return await CloseAsync(change, reviewerId, comment, correlationId, PolicyChangeStatuses.Rejected, "policy.change_rejected", "rejected", "reviewer_rejected", ct);
        }, cancellationToken);

    public Task<PolicyChangeResult> WithdrawAsync(string changeId, string actorId, string? comment, string correlationId, CancellationToken cancellationToken) =>
        audit.ExecuteSerializedAsync(async ct =>
        {
            var change = await db.PolicyChanges.AsNoTracking().FirstOrDefaultAsync(c => c.Id == changeId, ct);
            if (change is null) return new PolicyChangeResult(false, "not_found", "Policy change not found.", null, ["Policy change not found."], [], []);
            if (change.Status != PolicyChangeStatuses.Pending)
            {
                return await RefuseAsync(change, actorId, correlationId, "change_not_pending", $"The change is already {change.Status}.", ct);
            }
            if (!SameIdentity(change.ProposedBy, actorId))
            {
                return await RefuseAsync(change, actorId, correlationId, "not_proposer", "Only the administrator who proposed a change can withdraw it.", ct);
            }
            return await CloseAsync(change, actorId, comment, correlationId, PolicyChangeStatuses.Withdrawn, "policy.change_withdrawn", "withdrawn", "proposer_withdrew", ct);
        }, cancellationToken);

    /// <summary>Changes, newest first, or oldest first for the pending queue. Status "all" lists every status.</summary>
    public async Task<IReadOnlyList<PolicyChangeEntity>> ListAsync(string status, int limit, int offset, CancellationToken cancellationToken)
    {
        IQueryable<PolicyChangeEntity> query = db.PolicyChanges.AsNoTracking();
        if (status != "all") query = query.Where(c => c.Status == status);
        query = status == PolicyChangeStatuses.Pending
            ? query.OrderBy(c => c.ProposedAt).ThenBy(c => c.Id)
            : query.OrderByDescending(c => c.ProposedAt).ThenByDescending(c => c.Id);
        return await query.Skip(offset).Take(limit).ToListAsync(cancellationToken);
    }

    /// <summary>The change and a line diff of what it would replace: the current document, or the current agent assignment.</summary>
    public async Task<(PolicyChangeEntity Change, PolicyVersionDiffResult Diff)?> GetDetailAsync(string changeId, CancellationToken cancellationToken)
    {
        var change = await db.PolicyChanges.AsNoTracking().FirstOrDefaultAsync(c => c.Id == changeId, cancellationToken);
        if (change is null) return null;

        string before;
        string after;
        switch (change.Kind)
        {
            case PolicyChangeKinds.PolicyUpdate:
                var current = await db.Policies.AsNoTracking().FirstOrDefaultAsync(p => p.Id == change.PolicyId, cancellationToken);
                before = current?.DocumentJson ?? "{}";
                after = change.DocumentJson ?? "{}";
                break;
            case PolicyChangeKinds.AgentUpdate:
                var agent = await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == change.AgentId, cancellationToken);
                before = agent is null ? "{}" : AssignmentJson(agent.Name, agent.Description, agent.Owner, agent.ClientType, agent.PolicyId,
                    Strings(agent.AllowedToolsJson), Strings(agent.AllowedTenantsJson), agent.EntraClientId, Strings(agent.AllowedUserObjectIdsJson));
                var draft = change.PayloadJson is null ? null : JsonSerializer.Deserialize<AgentUpdateDraft>(change.PayloadJson);
                after = draft is null ? "{}" : AssignmentJson(draft.Name, draft.Description ?? string.Empty, draft.Owner ?? string.Empty, draft.ClientType ?? string.Empty,
                    draft.PolicyId, draft.AllowedTools ?? [], draft.AllowedTenants ?? [], draft.EntraClientId, draft.AllowedUserObjectIds ?? []);
                break;
            default:
                before = "{}";
                after = change.DocumentJson ?? "{}";
                break;
        }
        return (change, PolicyVersionDiff.Compare(before, after));
    }

    private sealed record ApplyOutcome(
        bool Success,
        string ReasonCode,
        string Message,
        int? AppliedVersion,
        string? PolicyId,
        IReadOnlyList<PolicyScenarioResult> ScenarioResults);

    /// <summary>
    /// Applies an approved change through the same registry writes a direct save uses. Those writes re-run every saved
    /// scenario and re-check the base version, so a change that became unsafe or stale is refused here.
    /// </summary>
    private async Task<ApplyOutcome> ApplyAsync(PolicyChangeEntity change, string reviewerId, CancellationToken ct)
    {
        var scenarios = PolicyScenarioJson.Deserialize(string.IsNullOrWhiteSpace(change.ScenariosJson) ? "[]" : change.ScenariosJson);
        switch (change.Kind)
        {
            case PolicyChangeKinds.PolicyCreate:
            {
                var created = await registry.CreatePolicyAsync(
                    new PolicyDraft(change.TargetName, change.Description, change.DocumentJson ?? "{}", change.ChangeNote, scenarios), reviewerId, ct);
                return created.Success && created.Policy is not null
                    ? new ApplyOutcome(true, "applied", "Policy created.", created.Policy.Version, created.Policy.Id, created.ScenarioResults ?? [])
                    : FromApplyFailure(created);
            }
            case PolicyChangeKinds.PolicyUpdate:
            {
                var updated = await registry.UpdatePolicyAsync(
                    change.PolicyId ?? string.Empty,
                    new PolicyUpdateDraft(change.BaseVersion ?? -1, change.Description, change.DocumentJson ?? "{}", change.ChangeNote, scenarios),
                    reviewerId, ct);
                return updated.Success && updated.Policy is not null
                    ? new ApplyOutcome(true, "applied", "Policy updated.", updated.Policy.Version, updated.Policy.Id, updated.ScenarioResults ?? [])
                    : FromApplyFailure(updated);
            }
            case PolicyChangeKinds.AgentUpdate:
            {
                var agent = await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == change.AgentId, ct);
                if (agent is null) return Refuse("not_found", "The agent no longer exists.");
                if (!string.Equals(RegistryService.AgentFingerprint(agent), change.BaseFingerprint, StringComparison.Ordinal))
                {
                    return Refuse("agent_changed", "The agent changed after this reassignment was proposed. Withdraw it and propose again.");
                }
                var draft = JsonSerializer.Deserialize<AgentUpdateDraft>(change.PayloadJson ?? "{}");
                if (draft is null) return Refuse("validation_failed", "The stored agent change cannot be read.");
                var result = await registry.UpdateAgentAsync(change.AgentId ?? string.Empty, draft, reviewerId, ct);
                return result.Success
                    ? new ApplyOutcome(true, "applied", "Agent assignment updated.", null, draft.PolicyId, [])
                    : Refuse(result.ErrorCode ?? "validation_failed", FirstError(result.Errors, "The agent could not be updated."));
            }
            default:
                return Refuse("validation_failed", "Unknown policy change kind.");
        }
    }

    private static ApplyOutcome Refuse(string code, string message) => new(false, code, message, null, null, []);

    private static ApplyOutcome FromApplyFailure(PolicyMutation mutation) => new(
        false,
        mutation.ErrorCode ?? "validation_failed",
        FirstError(mutation.Errors, "The change could not be applied."),
        null,
        null,
        mutation.ScenarioResults ?? []);

    private async Task<PolicyChangeResult> CloseAsync(
        PolicyChangeEntity change, string actorId, string? comment, string correlationId,
        string status, string eventType, string outcome, string reasonCode, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var now = timeProvider.GetUtcNow();
        var updated = await db.PolicyChanges
            .Where(c => c.Id == change.Id && c.Status == PolicyChangeStatuses.Pending)
            .ExecuteUpdateAsync(s => s
                .SetProperty(c => c.Status, status)
                .SetProperty(c => c.DecidedBy, actorId)
                .SetProperty(c => c.DecidedAt, now)
                .SetProperty(c => c.DecisionComment, Trim(comment)), ct);
        if (updated != 1)
        {
            await transaction.RollbackAsync(ct);
            return await RefuseAsync(change, actorId, correlationId, "change_not_pending", "The change is no longer pending.", ct);
        }
        var decided = await db.PolicyChanges.AsNoTracking().FirstAsync(c => c.Id == change.Id, ct);
        await AuditAsync(eventType, actorId, decided, outcome, reasonCode, correlationId, ct);
        await transaction.CommitAsync(ct);
        return new PolicyChangeResult(true, status, $"Change {status}.", decided, [], [], []);
    }

    private async Task<PolicyChangeResult> SaveProposalAsync(
        PolicyChangeEntity change, string correlationId,
        IReadOnlyList<string> warnings, IReadOnlyList<PolicyScenarioResult> scenarios, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        db.PolicyChanges.Add(change);
        await db.SaveChangesAsync(ct);
        await AuditAsync("policy.change_proposed", change.ProposedBy, change, "pending", "review_required", correlationId, ct);
        await transaction.CommitAsync(ct);
        return new PolicyChangeResult(true, "review_required", "Change proposed. A different administrator must approve it.", change, [], warnings, scenarios);
    }

    private async Task<PolicyChangeResult> RefuseAsync(
        PolicyChangeEntity change, string actorId, string correlationId, string reasonCode, string message, CancellationToken ct,
        IReadOnlyList<PolicyScenarioResult>? scenarios = null)
    {
        await AuditAsync("policy.change_refused", actorId, change, "refused", reasonCode, correlationId, ct);
        return new PolicyChangeResult(false, reasonCode, message, change, [message], [], scenarios ?? []);
    }

    private async Task AuditAsync(
        string eventType, string actorId, PolicyChangeEntity change, string outcome, string reasonCode, string correlationId,
        CancellationToken ct, IReadOnlyDictionary<string, string>? extra = null)
    {
        var metadata = new Dictionary<string, string>
        {
            ["changeId"] = change.Id,
            ["changeKind"] = change.Kind,
            ["proposedBy"] = change.ProposedBy,
        };
        if (change.BaseVersion is { } baseVersion) metadata["baseVersion"] = baseVersion.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (extra is not null)
        {
            foreach (var (key, value) in extra) metadata[key] = value;
        }
        await audit.AppendAsync(new AuditDraft
        {
            EventType = eventType,
            ActorType = "Administrator",
            ActorId = actorId,
            CorrelationId = string.IsNullOrWhiteSpace(correlationId) ? null : correlationId,
            AgentId = change.AgentId,
            PolicyId = change.PolicyId,
            PolicyVersion = change.AppliedVersion ?? change.BaseVersion,
            Outcome = outcome,
            ReasonCode = reasonCode,
            Metadata = metadata,
        }, ct);
    }

    private PolicyChangeEntity NewChange(string kind, string proposerId) => new()
    {
        Id = "pch_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8)),
        Kind = kind,
        Status = PolicyChangeStatuses.Pending,
        ProposedBy = proposerId,
        ProposedAt = timeProvider.GetUtcNow(),
    };

    private static PolicyChangeResult FromFailure(PolicyMutation mutation) => new(
        false,
        mutation.ErrorCode ?? "validation_failed",
        FirstError(mutation.Errors, "The change is not valid."),
        null,
        mutation.Errors,
        mutation.Warnings,
        mutation.ScenarioResults ?? []);

    private static string FirstError(IReadOnlyList<string> errors, string fallback) => errors.Count > 0 ? errors[0] : fallback;

    private static string? Trim(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static IReadOnlyList<string> Strings(string? json) =>
        string.IsNullOrWhiteSpace(json) ? [] : JsonSerializer.Deserialize<List<string>>(json) ?? [];

    private static string AssignmentJson(
        string name, string description, string owner, string clientType, string policyId,
        IEnumerable<string> tools, IEnumerable<string> tenants, string? entraClientId, IEnumerable<string> userObjectIds) =>
        JsonSerializer.Serialize(new
        {
            name,
            description,
            owner,
            clientType,
            policyId,
            allowedTools = tools.Order(StringComparer.Ordinal).ToArray(),
            allowedTenants = tenants.Order(StringComparer.Ordinal).ToArray(),
            entraClientId,
            allowedUserObjectIds = userObjectIds.Order(StringComparer.Ordinal).ToArray(),
        }, IndentedOptions);
}
