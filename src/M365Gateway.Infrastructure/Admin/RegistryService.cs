using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Policy;
using M365Gateway.Infrastructure.Audit;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.Controls;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Policy;
using M365Gateway.Infrastructure.Security;
using M365Gateway.Infrastructure.Quotas;
using M365Gateway.Infrastructure.Tools;

namespace M365Gateway.Infrastructure.Admin;

public sealed record AgentDraft(
    string Name,
    string? Description,
    string? Owner,
    string? ClientType,
    string ConnectionId,
    string PolicyId,
    IReadOnlyList<string>? AllowedTools,
    IReadOnlyList<string>? AllowedTenants,
    string? EntraClientId,
    IReadOnlyList<string>? AllowedUserObjectIds = null,
    int? KeyLifetimeDays = null,
    int? DailyCallQuota = null,
    int? MonthlyCallQuota = null,
    string? OwnerObjectId = null,
    string? BackupOwnerObjectId = null);

/// <summary>
/// Quota fields are optional: null leaves the stored budget unchanged, zero removes it, and any other value sets it.
/// Owner object IDs follow the same rule: null leaves the stored value, an empty string clears it.
/// </summary>
public sealed record AgentUpdateDraft(
    string Name,
    string? Description,
    string? Owner,
    string? ClientType,
    string PolicyId,
    IReadOnlyList<string>? AllowedTools,
    IReadOnlyList<string>? AllowedTenants,
    string? EntraClientId,
    IReadOnlyList<string>? AllowedUserObjectIds = null,
    int? DailyCallQuota = null,
    int? MonthlyCallQuota = null,
    string? OwnerObjectId = null,
    string? BackupOwnerObjectId = null);

public sealed record GatewayControlsDraft(bool Frozen, bool ReadOnly, IReadOnlyList<string> DisabledTools, int ExpectedVersion);

public sealed record RegistryResult<T>(bool Success, T? Value, IReadOnlyList<string> Errors, string? ErrorCode = null)
    where T : class
{
    public static RegistryResult<T> Ok(T value) => new(true, value, []);
    public static RegistryResult<T> Fail(params string[] errors) => new(false, null, errors, "validation_error");
    public static RegistryResult<T> Fail(string errorCode, params string[] errors) => new(false, null, errors, errorCode);
}

public sealed record AgentSecret(AgentEntity Agent, string ApiKey);
public sealed record PolicyDraft(string Name, string? Description, string DocumentJson, string? ChangeNote, IReadOnlyList<PolicyScenario>? Scenarios = null);
public sealed record PolicyUpdateDraft(int ExpectedVersion, string? Description, string DocumentJson, string? ChangeNote, IReadOnlyList<PolicyScenario>? Scenarios = null);
public sealed record ConnectionDraft(string Name, string? Description, string Provider, string TenantId, string TenantName, string ClientId, AuthenticationMode AuthenticationMode, string? CredentialReference, bool SitesSelected = false);
public sealed record ConnectionUpdateDraft(string Name, string? Description, string? TenantName);
public sealed record PolicyMutation(PolicyEntity? Policy, IReadOnlyList<string> Warnings, IReadOnlyList<string> Errors, string? ErrorCode = null, IReadOnlyList<PolicyScenarioResult>? ScenarioResults = null)
{
    public bool Success => Errors.Count == 0 && Policy is not null;
}

public sealed partial class RegistryService(
    GatewayDbContext db,
    TimeProvider timeProvider,
    IAuditService audit,
    IOptions<GatewaySettings> settings,
    GatewayControlStateService controlState,
    PolicyImpactService impact) : IDisposable
{
    [GeneratedRegex("^[a-z][a-z0-9-]{2,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex PolicyNamePattern();

    public static string? ValidatePolicyName(string? name) =>
        string.IsNullOrWhiteSpace(name) || !PolicyNamePattern().IsMatch(name)
            ? "Policy name must be 3-64 lowercase letters, digits, or hyphens, starting with a letter."
            : null;

    private async Task<T> PersistWithAuditAsync<T>(Func<Task<T>> persist, Func<Task> appendAudit, CancellationToken ct)
    {
        return await audit.ExecuteSerializedAsync(async serializedCt =>
        {
            await using var transaction = await GatewayTransactions.BeginUnlessActiveAsync(db, serializedCt);
            var result = await persist();
            await appendAudit();
            if (transaction is not null) await transaction.CommitAsync(serializedCt);
            return result;
        }, ct);
    }

    /// <summary>Zero (no limit) or a whole number up to the documented maximum. Null is not validated because it means "not supplied".</summary>
    private static void ValidateQuota(string name, int? value, List<string> errors)
    {
        if (value is null) return;
        if (value < 0 || value > AgentQuotaPeriods.MaxLimit)
        {
            errors.Add($"{name} must be 0 (no limit) or between 1 and {AgentQuotaPeriods.MaxLimit}.");
        }
    }

    /// <summary>Zero removes the budget, so it is stored as null, which is the "no limit" state.</summary>
    private static int? NormalizeQuota(int? value) => value is null or 0 ? (int?)null : value;

    private static string QuotaText(int? value) => value?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none";

    public async Task<RegistryResult<AgentSecret>> CreateAgentAsync(AgentDraft draft, string adminId, CancellationToken ct)
    {
        var errors = new List<string>();
        var connection = await db.Connections.FirstOrDefaultAsync(c => c.Id == draft.ConnectionId, ct);
        var policy = await db.Policies.FirstOrDefaultAsync(p => p.Id == draft.PolicyId && p.IsActive, ct);
        ValidateAgentCommon(draft.Name, draft.Description, draft.Owner, draft.ClientType, draft.EntraClientId, connection, policy, errors);
        var (tools, tenants) = ValidateAgentAssignments(draft.AllowedTools, draft.AllowedTenants, connection, errors);
        var userIds = NormalizeUserObjectIds(draft.AllowedUserObjectIds, errors);
        if (connection?.AuthenticationMode == AuthenticationMode.OnBehalfOf && string.IsNullOrWhiteSpace(draft.EntraClientId))
        {
            errors.Add("EntraClientId is required for an On-Behalf-Of connection.");
        }
        if (await EntraClientIdExistsAsync(draft.EntraClientId, excludeAgentId: null, ct))
        {
            errors.Add("EntraClientId is already bound to another agent.");
        }
        var keyLifetimeDays = ResolveKeyLifetime(draft.KeyLifetimeDays, errors);
        ValidateQuota("dailyCallQuota", draft.DailyCallQuota, errors);
        ValidateQuota("monthlyCallQuota", draft.MonthlyCallQuota, errors);
        var (ownerObjectId, backupOwnerObjectId) = ResolveOwnerObjectIds(null, draft.OwnerObjectId, draft.BackupOwnerObjectId, errors);
        if (errors.Count > 0 || connection is null || policy is null) return RegistryResult<AgentSecret>.Fail([.. errors]);

        var now = timeProvider.GetUtcNow();
        var rawKey = AgentKeyService.GenerateAgentKey();
        var agent = new AgentEntity
        {
            Id = "agt_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8)),
            Name = draft.Name.Trim(),
            Description = draft.Description?.Trim() ?? string.Empty,
            Owner = draft.Owner?.Trim() ?? string.Empty,
            OwnerObjectId = ownerObjectId,
            BackupOwnerObjectId = backupOwnerObjectId,
            ClientType = string.IsNullOrWhiteSpace(draft.ClientType) ? "mcp-client" : draft.ClientType.Trim(),
            ConnectionId = connection.Id,
            PolicyId = policy.Id,
            AllowedToolsJson = JsonSerializer.Serialize(tools),
            AllowedTenantsJson = JsonSerializer.Serialize(tenants),
            AllowedUserObjectIdsJson = JsonSerializer.Serialize(userIds),
            EntraClientId = NormalizeGuidNullable(draft.EntraClientId),
            KeyHash = AgentKeyService.HashKey(rawKey),
            KeyPrefix = AgentKeyService.PrefixForDisplay(rawKey),
            KeyExpiresAt = now.AddDays(keyLifetimeDays),
            DailyCallQuota = NormalizeQuota(draft.DailyCallQuota),
            MonthlyCallQuota = NormalizeQuota(draft.MonthlyCallQuota),
            Status = AgentStatus.Active,
            CreatedAt = now,
            UpdatedAt = now,
        };
        return await PersistWithAuditAsync(async () =>
            {
                db.Agents.Add(agent);
                await db.SaveChangesAsync(ct);
                return RegistryResult<AgentSecret>.Ok(new AgentSecret(agent, rawKey));
            },
            () => audit.AppendAsync(new AuditDraft
            {
                EventType = "agent.created",
                ActorType = "Administrator",
                ActorId = adminId,
                AgentId = agent.Id,
                TenantId = connection.TenantId,
                Metadata = new Dictionary<string, string>
                {
                    ["connectionId"] = agent.ConnectionId,
                    ["policyId"] = agent.PolicyId,
                    ["toolCount"] = tools.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["authMode"] = connection.AuthenticationMode.ToString(),
                    ["keyLifetimeDays"] = keyLifetimeDays.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["dailyCallQuota"] = QuotaText(agent.DailyCallQuota),
                    ["monthlyCallQuota"] = QuotaText(agent.MonthlyCallQuota),
                },
            }, ct), ct);
    }

    public async Task<RegistryResult<AgentEntity>> UpdateAgentAsync(string agentId, AgentUpdateDraft draft, string adminId, CancellationToken ct)
    {
        var agent = await db.Agents.FirstOrDefaultAsync(a => a.Id == agentId, ct);
        if (agent is null) return RegistryResult<AgentEntity>.Fail("not_found", "Agent not found.");
        if (agent.Status == AgentStatus.Revoked) return RegistryResult<AgentEntity>.Fail("agent_revoked", "A revoked agent cannot be modified.");
        var errors = new List<string>();
        var connection = await db.Connections.AsNoTracking().FirstOrDefaultAsync(c => c.Id == agent.ConnectionId, ct);
        var policy = await db.Policies.AsNoTracking().FirstOrDefaultAsync(p => p.Id == draft.PolicyId && p.IsActive, ct);
        ValidateAgentCommon(draft.Name, draft.Description, draft.Owner, draft.ClientType, draft.EntraClientId, connection, policy, errors);
        var (tools, tenants) = ValidateAgentAssignments(draft.AllowedTools, draft.AllowedTenants, connection, errors);
        // A null list leaves the stored assignments unchanged. Clearing them requires an explicit empty list.
        var userIds = draft.AllowedUserObjectIds is null ? null : NormalizeUserObjectIds(draft.AllowedUserObjectIds, errors);
        if (connection?.AuthenticationMode == AuthenticationMode.OnBehalfOf && string.IsNullOrWhiteSpace(draft.EntraClientId))
        {
            errors.Add("EntraClientId is required for an On-Behalf-Of connection.");
        }
        if (await EntraClientIdExistsAsync(draft.EntraClientId, agentId, ct))
        {
            errors.Add("EntraClientId is already bound to another agent.");
        }
        ValidateQuota("dailyCallQuota", draft.DailyCallQuota, errors);
        ValidateQuota("monthlyCallQuota", draft.MonthlyCallQuota, errors);
        var (ownerObjectId, backupOwnerObjectId) = ResolveOwnerObjectIds(agent, draft.OwnerObjectId, draft.BackupOwnerObjectId, errors);
        if (errors.Count > 0) return RegistryResult<AgentEntity>.Fail([.. errors]);

        agent.OwnerObjectId = ownerObjectId;
        agent.BackupOwnerObjectId = backupOwnerObjectId;
        agent.Name = draft.Name.Trim();
        agent.Description = draft.Description?.Trim() ?? string.Empty;
        agent.Owner = draft.Owner?.Trim() ?? string.Empty;
        agent.ClientType = string.IsNullOrWhiteSpace(draft.ClientType) ? "mcp-client" : draft.ClientType.Trim();
        agent.PolicyId = policy!.Id;
        agent.AllowedToolsJson = JsonSerializer.Serialize(tools);
        agent.AllowedTenantsJson = JsonSerializer.Serialize(tenants);
        if (userIds is not null)
        {
            agent.AllowedUserObjectIdsJson = JsonSerializer.Serialize(userIds);
        }
        if (draft.DailyCallQuota is not null) agent.DailyCallQuota = NormalizeQuota(draft.DailyCallQuota);
        if (draft.MonthlyCallQuota is not null) agent.MonthlyCallQuota = NormalizeQuota(draft.MonthlyCallQuota);
        var previousEntraClientId = agent.EntraClientId;
        var nextEntraClientId = NormalizeGuidNullable(draft.EntraClientId);
        agent.EntraClientId = nextEntraClientId;
        agent.UpdatedAt = timeProvider.GetUtcNow();
        return await PersistWithAuditAsync(async () =>
            {
                await db.SaveChangesAsync(ct);
                return RegistryResult<AgentEntity>.Ok(agent);
            },
            () => audit.AppendAsync(new AuditDraft
            {
                EventType = "agent.updated",
                ActorType = "Administrator",
                ActorId = adminId,
                AgentId = agent.Id,
                TenantId = connection?.TenantId,
                Metadata = new Dictionary<string, string>
                {
                    ["policyId"] = agent.PolicyId,
                    ["toolCount"] = tools.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["entraBindingChanged"] = (previousEntraClientId != nextEntraClientId).ToString(),
                    ["dailyCallQuota"] = QuotaText(agent.DailyCallQuota),
                    ["monthlyCallQuota"] = QuotaText(agent.MonthlyCallQuota),
                },
            }, ct), ct);
    }

    /// <summary>
    /// Validates an agent update exactly as UpdateAgentAsync does, without writing. The review path uses it to refuse a
    /// proposal at once. A returned success carries no changes.
    /// </summary>
    public async Task<RegistryResult<AgentEntity>> CheckAgentUpdateAsync(string agentId, AgentUpdateDraft draft, CancellationToken ct)
    {
        var agent = await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == agentId, ct);
        if (agent is null) return RegistryResult<AgentEntity>.Fail("not_found", "Agent not found.");
        if (agent.Status == AgentStatus.Revoked) return RegistryResult<AgentEntity>.Fail("agent_revoked", "A revoked agent cannot be modified.");
        var errors = new List<string>();
        var connection = await db.Connections.AsNoTracking().FirstOrDefaultAsync(c => c.Id == agent.ConnectionId, ct);
        var policy = await db.Policies.AsNoTracking().FirstOrDefaultAsync(p => p.Id == draft.PolicyId && p.IsActive, ct);
        ValidateAgentCommon(draft.Name, draft.Description, draft.Owner, draft.ClientType, draft.EntraClientId, connection, policy, errors);
        ValidateAgentAssignments(draft.AllowedTools, draft.AllowedTenants, connection, errors);
        if (draft.AllowedUserObjectIds is not null) NormalizeUserObjectIds(draft.AllowedUserObjectIds, errors);
        if (connection?.AuthenticationMode == AuthenticationMode.OnBehalfOf && string.IsNullOrWhiteSpace(draft.EntraClientId))
        {
            errors.Add("EntraClientId is required for an On-Behalf-Of connection.");
        }
        if (await EntraClientIdExistsAsync(draft.EntraClientId, agentId, ct))
        {
            errors.Add("EntraClientId is already bound to another agent.");
        }
        ResolveOwnerObjectIds(agent, draft.OwnerObjectId, draft.BackupOwnerObjectId, errors);
        return errors.Count > 0 ? RegistryResult<AgentEntity>.Fail([.. errors]) : RegistryResult<AgentEntity>.Ok(agent);
    }

    /// <summary>
    /// Owner object IDs (AGW-AGT-004). A value is a GUID or empty. A null value keeps the stored ID on update (current is
    /// the agent) and is unset on create (current is null). An empty value clears the ID. The backup needs an owner and
    /// must differ from it. Nothing here grants a right; the IDs are recorded for ownership only.
    /// </summary>
    private static (string? Owner, string? Backup) ResolveOwnerObjectIds(AgentEntity? current, string? owner, string? backup, List<string> errors)
    {
        var ownerId = owner is null ? current?.OwnerObjectId : ValidateOwnerObjectId(owner, "OwnerObjectId", errors);
        var backupId = backup is null ? current?.BackupOwnerObjectId : ValidateOwnerObjectId(backup, "BackupOwnerObjectId", errors);
        if (backupId is not null)
        {
            if (ownerId is null) errors.Add("BackupOwnerObjectId requires OwnerObjectId to be set.");
            else if (string.Equals(ownerId, backupId, StringComparison.OrdinalIgnoreCase)) errors.Add("BackupOwnerObjectId must differ from OwnerObjectId.");
        }
        return (ownerId, backupId);
    }

    private static string? ValidateOwnerObjectId(string value, string field, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (!Guid.TryParse(value.Trim(), out var guid) || guid == Guid.Empty)
        {
            errors.Add($"{field} must be a valid Entra object ID (GUID) when provided.");
            return null;
        }
        return guid.ToString();
    }

    /// <summary>
    /// A digest of every agent field a reassignment review depends on. A change proposed against one fingerprint is
    /// refused at approval when the agent has changed since, so an approval never applies stale values.
    /// </summary>
    public static string AgentFingerprint(AgentEntity agent)
    {
        var material = string.Join("\n", agent.Name, agent.Description, agent.Owner, agent.ClientType, agent.ConnectionId, agent.PolicyId,
            agent.Status.ToString(), agent.AllowedToolsJson, agent.AllowedTenantsJson, agent.AllowedUserObjectIdsJson, agent.EntraClientId ?? string.Empty);
        // Owner object IDs join the digest only when set, so digests of agents without them are unchanged.
        if (agent.OwnerObjectId is not null || agent.BackupOwnerObjectId is not null)
        {
            material += "\n" + (agent.OwnerObjectId ?? string.Empty) + "\n" + (agent.BackupOwnerObjectId ?? string.Empty);
        }
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(material)));
    }

    public async Task<RegistryResult<AgentEntity>> SetAgentStatusAsync(string agentId, AgentStatus target, string adminId, CancellationToken ct, string actorType = "Administrator")
    {
        var agent = await db.Agents.FirstOrDefaultAsync(a => a.Id == agentId, ct);
        if (agent is null) return RegistryResult<AgentEntity>.Fail("not_found", "Agent not found.");
        if (agent.Status == AgentStatus.Revoked) return RegistryResult<AgentEntity>.Fail("agent_revoked", "A revoked agent cannot be re-enabled.");
        if (target == AgentStatus.Revoked && agent.Status == AgentStatus.Revoked) return RegistryResult<AgentEntity>.Ok(agent);
        if (target == AgentStatus.Active && agent.Status != AgentStatus.Disabled && agent.Status != AgentStatus.Active)
        {
            return RegistryResult<AgentEntity>.Fail("invalid_transition", "Only a disabled agent can be re-enabled.");
        }
        if (target == AgentStatus.Disabled && agent.Status == AgentStatus.Disabled) return RegistryResult<AgentEntity>.Ok(agent);

        var previous = agent.Status;
        agent.Status = target;
        agent.UpdatedAt = timeProvider.GetUtcNow();
        return await PersistWithAuditAsync(async () =>
            {
                await db.SaveChangesAsync(ct);
                return RegistryResult<AgentEntity>.Ok(agent);
            },
            () => audit.AppendAsync(new AuditDraft
            {
                EventType = target switch
                {
                    AgentStatus.Revoked => "agent.revoked",
                    AgentStatus.Disabled => "agent.disabled",
                    _ => "agent.enabled",
                },
                ActorType = actorType,
                ActorId = adminId,
                AgentId = agent.Id,
                ApprovalId = null,
                Outcome = target.ToString().ToLowerInvariant(),
                Metadata = new Dictionary<string, string> { ["from"] = previous.ToString(), ["to"] = target.ToString() },
            }, ct), ct);
    }

    private static readonly System.Text.Json.JsonSerializerOptions AssertionKeyJsonOptions = new(System.Text.Json.JsonSerializerDefaults.Web);

    /// <summary>
    /// Opts an agent into private_key_jwt (AGW-AUTH-006) and replaces its registered public keys. Calling it again rotates
    /// the keys. The agent's bearer key hash is replaced with an unguessable value, so no key it held authenticates again.
    /// </summary>
    public async Task<RegistryResult<AgentEntity>> SetAgentAssertionKeysAsync(
        string agentId, IReadOnlyList<AgentAssertionKey> keys, string adminId, CancellationToken ct)
    {
        var agent = await db.Agents.FirstOrDefaultAsync(a => a.Id == agentId, ct);
        if (agent is null) return RegistryResult<AgentEntity>.Fail("not_found", "Agent not found.");
        if (agent.Status == AgentStatus.Revoked) return RegistryResult<AgentEntity>.Fail("agent_revoked", "A revoked agent cannot receive new keys.");
        var connection = await db.Connections.AsNoTracking().FirstOrDefaultAsync(c => c.Id == agent.ConnectionId, ct);
        if (connection is not null && connection.AuthenticationMode is AuthenticationMode.OnBehalfOf or AuthenticationMode.Delegated or AuthenticationMode.WorkIqDelegated)
        {
            // An assertion proves the agent, not a signed-in user, so it cannot stand in for user-bound modes.
            return RegistryResult<AgentEntity>.Fail("agent_assertion_not_allowed_for_mode", "This agent's connection mode cannot use key-pair authentication.");
        }
        var validation = AgentAssertionKeyRegistration.Validate(keys);
        if (validation.Errors.Count > 0) return RegistryResult<AgentEntity>.Fail([.. validation.Errors]);

        var now = timeProvider.GetUtcNow();
        agent.AuthMethod = AgentAuthMethods.PrivateKeyJwt;
        agent.AssertionKeysJson = System.Text.Json.JsonSerializer.Serialize(keys, AssertionKeyJsonOptions);
        agent.KeyHash = AgentKeyService.HashKey(AgentKeyService.GenerateAgentKey());
        agent.UpdatedAt = now;
        var keyCount = keys.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return await PersistWithAuditAsync(async () =>
            {
                await db.SaveChangesAsync(ct);
                return RegistryResult<AgentEntity>.Ok(agent);
            },
            () => audit.AppendAsync(new AuditDraft
            {
                EventType = "agent.assertion_keys_set",
                ActorType = "Administrator",
                ActorId = adminId,
                AgentId = agent.Id,
                Outcome = "registered",
                Metadata = new Dictionary<string, string> { ["authMethod"] = AgentAuthMethods.PrivateKeyJwt, ["keyCount"] = keyCount },
            }, ct), ct);
    }

    public async Task<RegistryResult<AgentSecret>> RotateAgentKeyAsync(string agentId, string adminId, CancellationToken ct, int? keyLifetimeDays = null)
    {
        var agent = await db.Agents.FirstOrDefaultAsync(a => a.Id == agentId, ct);
        if (agent is null) return RegistryResult<AgentSecret>.Fail("not_found", "Agent not found.");
        if (agent.Status == AgentStatus.Revoked) return RegistryResult<AgentSecret>.Fail("agent_revoked", "A revoked agent cannot receive a new key.");
        if (agent.AuthMethod == AgentAuthMethods.PrivateKeyJwt)
        {
            return RegistryResult<AgentSecret>.Fail("agent_uses_private_key_jwt", "This agent authenticates with registered public keys. Replace those keys instead of rotating a bearer key.");
        }
        // Validate before touching the tracked entity so a refused lifetime leaves the current key in place.
        var errors = new List<string>();
        var lifetimeDays = ResolveKeyLifetime(keyLifetimeDays, errors);
        if (errors.Count > 0) return RegistryResult<AgentSecret>.Fail([.. errors]);
        var now = timeProvider.GetUtcNow();
        var rawKey = AgentKeyService.GenerateAgentKey();
        agent.KeyHash = AgentKeyService.HashKey(rawKey);
        agent.KeyPrefix = AgentKeyService.PrefixForDisplay(rawKey);
        agent.KeyRotatedAt = now;
        agent.KeyExpiresAt = now.AddDays(lifetimeDays);
        agent.UpdatedAt = now;
        return await PersistWithAuditAsync(async () =>
            {
                await db.SaveChangesAsync(ct);
                return RegistryResult<AgentSecret>.Ok(new AgentSecret(agent, rawKey));
            },
            () => audit.AppendAsync(new AuditDraft
            {
                EventType = "agent.key_rotated",
                ActorType = "Administrator",
                ActorId = adminId,
                AgentId = agent.Id,
                Outcome = "rotated",
                Metadata = new Dictionary<string, string>
                {
                    ["keyLifetimeDays"] = lifetimeDays.ToString(System.Globalization.CultureInfo.InvariantCulture),
                },
            }, ct), ct);
    }

    /// <summary>Resolves the lifetime for create or rotate, adding a validation error when it is out of range or beyond the global limit.</summary>
    private int ResolveKeyLifetime(int? requestedDays, List<string> errors)
    {
        var globalMaxAgeDays = settings.Value.AgentKeys.MaxAgeDays;
        if (requestedDays is null) return AgentKeyLifetime.DefaultFor(globalMaxAgeDays);
        var message = AgentKeyLifetime.Validate(requestedDays.Value, globalMaxAgeDays);
        if (message is not null) errors.Add(message);
        return requestedDays.Value;
    }

    public async Task<RegistryResult<ConnectionEntity>> CreateConnectionAsync(ConnectionDraft draft, string adminId, CancellationToken ct)
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(draft.Name) || draft.Name.Length > 200) errors.Add("Connection name is required (1-200 characters).");
        if (draft.Description is { Length: > 1000 }) errors.Add("Description must be at most 1000 characters.");
        var isGraph = string.Equals(draft.Provider, "graph", StringComparison.OrdinalIgnoreCase);
        var isWorkIq = string.Equals(draft.Provider, "workiq", StringComparison.OrdinalIgnoreCase);
        var workIqEnabled = PreviewFeatures.IsEnabled(settings.Value, PreviewFeature.WorkIq);
        if (!isGraph && !(isWorkIq && workIqEnabled))
        {
            errors.Add("Only 'graph' connections (or 'workiq' when Gateway:WorkIq:Enabled is true) can be created through the API. Mock connections are seeded only in local demo mode.");
        }
        if (!Guid.TryParse(draft.TenantId, out var tenantGuid) || tenantGuid == Guid.Empty) errors.Add("TenantId must be a valid Microsoft Entra tenant GUID.");
        if (!Guid.TryParse(draft.ClientId, out var clientGuid) || clientGuid == Guid.Empty) errors.Add("ClientId must be a valid Entra application (client) GUID.");
        var delegatedEnabled = PreviewFeatures.IsEnabled(settings.Value, PreviewFeature.DelegatedOAuth) &&
            Uri.TryCreate(settings.Value.DelegatedOAuth.RedirectUri, UriKind.Absolute, out _);
        if (isWorkIq)
        {
            if (draft.AuthenticationMode != AuthenticationMode.WorkIqDelegated)
            {
                errors.Add("Work IQ connections support only WorkIqDelegated authentication mode.");
            }
        }
        else if (draft.AuthenticationMode is not (AuthenticationMode.OnBehalfOf or AuthenticationMode.Application or AuthenticationMode.Delegated) ||
            (draft.AuthenticationMode == AuthenticationMode.Delegated && !delegatedEnabled))
        {
            errors.Add("Graph connections support OnBehalfOf, Application, or explicitly enabled interactive Delegated authentication mode.");
        }
        if (draft.SitesSelected && draft.AuthenticationMode != AuthenticationMode.Application)
        {
            errors.Add("SitesSelected applies only to Application connections.");
        }
        var cloud = CloudProfiles.TryParse(settings.Value.CloudProfile, out var parsedCloud)
            ? CloudProfiles.Resolve(parsedCloud)
            : CloudProfiles.Resolve(MicrosoftCloudProfile.Global);
        var graphBaseUrl = isWorkIq ? string.Empty : cloud.GraphBaseUrl;
        if (errors.Count > 0) return RegistryResult<ConnectionEntity>.Fail([.. errors]);

        var now = timeProvider.GetUtcNow();
        var id = "conn_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        var connection = new ConnectionEntity
        {
            Id = id,
            Name = draft.Name.Trim(),
            Description = draft.Description?.Trim() ?? string.Empty,
            Provider = isWorkIq ? "workiq" : "graph",
            TenantId = tenantGuid.ToString(),
            TenantName = draft.TenantName?.Trim() ?? string.Empty,
            ClientId = clientGuid.ToString(),
            AuthenticationMode = draft.AuthenticationMode,
            CredentialReference = string.IsNullOrWhiteSpace(draft.CredentialReference) ? $"Gateway:ConnectionCredentials:{id}" : draft.CredentialReference.Trim(),
            GraphBaseUrl = graphBaseUrl,
            SitesSelected = draft.SitesSelected,
            Status = ConnectionStatus.Active,
            CreatedAt = now,
            UpdatedAt = now,
        };
        if (connection.CredentialReference.Length > 300) return RegistryResult<ConnectionEntity>.Fail("CredentialReference must be at most 300 characters.");
        return await PersistWithAuditAsync(async () =>
            {
                db.Connections.Add(connection);
                await db.SaveChangesAsync(ct);
                return RegistryResult<ConnectionEntity>.Ok(connection);
            },
            () => audit.AppendAsync(new AuditDraft
            {
                EventType = "connection.created",
                ActorType = "Administrator",
                ActorId = adminId,
                TenantId = connection.TenantId,
                Metadata = new Dictionary<string, string>
                {
                    ["connectionId"] = connection.Id,
                    ["provider"] = connection.Provider,
                    ["authMode"] = connection.AuthenticationMode.ToString(),
                    ["sitesSelected"] = connection.SitesSelected ? "true" : "false",
                },
            }, ct), ct);
    }

    public async Task<RegistryResult<ConnectionEntity>> UpdateConnectionAsync(string connectionId, ConnectionUpdateDraft draft, string adminId, CancellationToken ct)
    {
        var connection = await db.Connections.FirstOrDefaultAsync(c => c.Id == connectionId, ct);
        if (connection is null) return RegistryResult<ConnectionEntity>.Fail("not_found", "Connection not found.");
        if (string.IsNullOrWhiteSpace(draft.Name) || draft.Name.Length > 200) return RegistryResult<ConnectionEntity>.Fail("Connection name is required (1-200 characters).");
        if (draft.Description is { Length: > 1000 }) return RegistryResult<ConnectionEntity>.Fail("Description must be at most 1000 characters.");
        connection.Name = draft.Name.Trim();
        connection.Description = draft.Description?.Trim() ?? string.Empty;
        if (draft.TenantName is not null) connection.TenantName = draft.TenantName.Trim();
        connection.UpdatedAt = timeProvider.GetUtcNow();
        return await PersistWithAuditAsync(async () =>
            {
                await db.SaveChangesAsync(ct);
                return RegistryResult<ConnectionEntity>.Ok(connection);
            },
            () => audit.AppendAsync(new AuditDraft
            {
                EventType = "connection.updated",
                ActorType = "Administrator",
                ActorId = adminId,
                TenantId = connection.TenantId,
                Metadata = new Dictionary<string, string> { ["connectionId"] = connection.Id },
            }, ct), ct);
    }

    public async Task<RegistryResult<ConnectionEntity>> SetConnectionStatusAsync(string connectionId, ConnectionStatus target, string adminId, CancellationToken ct)
    {
        var connection = await db.Connections.FirstOrDefaultAsync(c => c.Id == connectionId, ct);
        if (connection is null) return RegistryResult<ConnectionEntity>.Fail("not_found", "Connection not found.");
        if (connection.Status == target) return RegistryResult<ConnectionEntity>.Ok(connection);
        connection.Status = target;
        connection.UpdatedAt = timeProvider.GetUtcNow();
        return await PersistWithAuditAsync(async () =>
            {
                await db.SaveChangesAsync(ct);
                return RegistryResult<ConnectionEntity>.Ok(connection);
            },
            () => audit.AppendAsync(new AuditDraft
            {
                EventType = target == ConnectionStatus.Disabled ? "connection.disabled" : "connection.enabled",
                ActorType = "Administrator",
                ActorId = adminId,
                TenantId = connection.TenantId,
                Outcome = target.ToString().ToLowerInvariant(),
            }, ct), ct);
    }

    /// <summary>
    /// Validates a policy create and runs its blocking-capable saved scenarios without writing anything. The review path
    /// uses this to refuse a proposal at once; CreatePolicyAsync uses the same checks before it writes.
    /// </summary>
    public async Task<PolicyMutation> CheckPolicyCreateAsync(PolicyDraft draft, CancellationToken ct)
    {
        var (prepared, failure) = await PrepareCreateAsync(draft, ct);
        return failure ?? new PolicyMutation(null, prepared!.Warnings, [], null, prepared.Results);
    }

    public async Task<PolicyMutation> CreatePolicyAsync(PolicyDraft draft, string adminId, CancellationToken ct)
    {
        var (prepared, failure) = await PrepareCreateAsync(draft, ct);
        if (failure is not null) return failure;

        var now = timeProvider.GetUtcNow();
        var entity = new PolicyEntity
        {
            Id = prepared!.Id,
            Name = draft.Name,
            Description = draft.Description?.Trim() ?? prepared.Document.Description,
            Version = 1,
            DocumentJson = PolicyJson.Serialize(prepared.Document),
            ScenariosJson = PolicyScenarioJson.Serialize(prepared.Scenarios),
            IsActive = true,
            CreatedAt = now,
            CreatedBy = adminId,
            UpdatedAt = now,
            UpdatedBy = adminId,
        };
        return await audit.ExecuteSerializedAsync(async serializedCt =>
        {
            await using var transaction = await GatewayTransactions.BeginUnlessActiveAsync(db, serializedCt);
            db.Policies.Add(entity);
            db.PolicyRevisions.Add(new PolicyRevisionEntity
            {
                PolicyId = prepared.Id,
                Version = 1,
                DocumentJson = entity.DocumentJson,
                ScenariosJson = entity.ScenariosJson,
                CreatedAt = now,
                CreatedBy = adminId,
                ChangeNote = draft.ChangeNote?.Trim() ?? "Initial version",
            });
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                db.ChangeTracker.Clear();
                if (transaction is not null) await transaction.RollbackAsync(serializedCt);
                return new PolicyMutation(null, [], ["A policy with that name already exists."], "policy_name_conflict");
            }
            await audit.AppendAsync(new AuditDraft
            {
                EventType = "policy.created",
                ActorType = "Administrator",
                ActorId = adminId,
                PolicyId = entity.Id,
                PolicyVersion = entity.Version,
                Metadata = WithScenarioCounts(new Dictionary<string, string> { ["policyName"] = entity.Name }, prepared.Scenarios.Count, prepared.Results),
            }, ct);
            if (transaction is not null) await transaction.CommitAsync(serializedCt);
            return new PolicyMutation(entity, prepared.Warnings, [], null, prepared.Results);
        }, ct);
    }

    /// <summary>Checks a policy update (expected version, document, scenarios) without writing anything.</summary>
    public async Task<PolicyMutation> CheckPolicyUpdateAsync(string policyId, PolicyUpdateDraft draft, CancellationToken ct)
    {
        var (prepared, failure) = await PrepareUpdateAsync(policyId, draft, ct);
        return failure ?? new PolicyMutation(null, prepared!.Warnings, [], null, prepared.Results);
    }

    public async Task<PolicyMutation> UpdatePolicyAsync(string policyId, PolicyUpdateDraft draft, string adminId, CancellationToken ct)
    {
        var (prepared, failure) = await PrepareUpdateAsync(policyId, draft, ct);
        if (failure is not null) return failure;

        var now = timeProvider.GetUtcNow();
        var serialized = PolicyJson.Serialize(prepared!.Document);
        var scenariosJson = PolicyScenarioJson.Serialize(prepared.Scenarios);
        var existing = prepared.Existing;
        return await audit.ExecuteSerializedAsync(async serializedCt =>
        {
            await using var transaction = await GatewayTransactions.BeginUnlessActiveAsync(db, serializedCt);
            var updated = await db.Policies
                .Where(p => p.Id == policyId && p.Version == draft.ExpectedVersion)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(p => p.Version, existing.Version + 1)
                    .SetProperty(p => p.Description, draft.Description?.Trim() ?? prepared.Document.Description)
                    .SetProperty(p => p.DocumentJson, serialized)
                    .SetProperty(p => p.ScenariosJson, scenariosJson)
                    .SetProperty(p => p.UpdatedAt, now)
                    .SetProperty(p => p.UpdatedBy, adminId), ct);
            if (updated != 1)
            {
                if (transaction is not null) await transaction.RollbackAsync(serializedCt);
                return new PolicyMutation(null, [], ["Policy was modified concurrently. Reload and retry."], "version_conflict");
            }
            db.PolicyRevisions.Add(new PolicyRevisionEntity
            {
                PolicyId = policyId,
                Version = existing.Version + 1,
                DocumentJson = serialized,
                ScenariosJson = scenariosJson,
                CreatedAt = now,
                CreatedBy = adminId,
                ChangeNote = draft.ChangeNote?.Trim() ?? string.Empty,
            });
            await db.SaveChangesAsync(ct);
            var current = await db.Policies.AsNoTracking().FirstAsync(p => p.Id == policyId, ct);
            await audit.AppendAsync(new AuditDraft
            {
                EventType = "policy.updated",
                ActorType = "Administrator",
                ActorId = adminId,
                PolicyId = policyId,
                PolicyVersion = existing.Version + 1,
                Metadata = WithScenarioCounts(
                    new Dictionary<string, string>
                    {
                        ["policyName"] = current.Name,
                        ["previousVersion"] = existing.Version.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    },
                    prepared.Scenarios.Count,
                    prepared.Results),
            }, ct);
            if (transaction is not null) await transaction.CommitAsync(serializedCt);
            return new PolicyMutation(current, prepared.Warnings, [], null, prepared.Results);
        }, ct);
    }

    private sealed record PreparedPolicy(
        string Id,
        PolicyDocument Document,
        IReadOnlyList<PolicyScenario> Scenarios,
        IReadOnlyList<string> Warnings,
        IReadOnlyList<PolicyScenarioResult> Results);

    private sealed record PreparedUpdate(
        PolicyEntity Existing,
        PolicyDocument Document,
        IReadOnlyList<PolicyScenario> Scenarios,
        IReadOnlyList<string> Warnings,
        IReadOnlyList<PolicyScenarioResult> Results);

    private async Task<(PreparedPolicy? Prepared, PolicyMutation? Failure)> PrepareCreateAsync(PolicyDraft draft, CancellationToken ct)
    {
        var nameError = ValidatePolicyName(draft.Name);
        if (nameError is not null) return (null, new PolicyMutation(null, [], [nameError]));
        if (draft.Description is { Length: > 1000 }) return (null, new PolicyMutation(null, [], ["Description must be at most 1000 characters."]));
        var (document, validation, parseError) = ParseAndValidatePolicy(draft.DocumentJson);
        if (document is null) return (null, new PolicyMutation(null, validation?.Warnings ?? [], [parseError ?? "Policy document is invalid."]));
        if (!validation!.IsValid) return (null, new PolicyMutation(null, validation.Warnings, validation.Errors));

        var scenarios = PolicyScenarioValidator.Normalize(draft.Scenarios ?? []);
        var scenarioErrors = PolicyScenarioValidator.Validate(scenarios);
        if (scenarioErrors.Count > 0) return (null, new PolicyMutation(null, validation.Warnings, scenarioErrors, "invalid_scenarios"));
        if (await db.Policies.AsNoTracking().AnyAsync(p => p.Name == draft.Name, ct))
        {
            return (null, new PolicyMutation(null, [], ["A policy with that name already exists."], "policy_name_conflict"));
        }

        var id = "pol_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
        var gate = await GateScenariosAsync(scenarios, document, new PolicyIdentity(id, draft.Name, 1), ct);
        if (gate.Blocking.Count > 0)
        {
            return (null, new PolicyMutation(null, [.. validation.Warnings, .. gate.Warnings], gate.Blocking, "scenario_blocked", gate.Results));
        }
        return (new PreparedPolicy(id, document, scenarios, [.. validation.Warnings, .. gate.Warnings], gate.Results), null);
    }

    private async Task<(PreparedUpdate? Prepared, PolicyMutation? Failure)> PrepareUpdateAsync(string policyId, PolicyUpdateDraft draft, CancellationToken ct)
    {
        if (draft.Description is { Length: > 1000 }) return (null, new PolicyMutation(null, [], ["Description must be at most 1000 characters."]));
        var existing = await db.Policies.AsNoTracking().FirstOrDefaultAsync(p => p.Id == policyId, ct);
        if (existing is null) return (null, new PolicyMutation(null, [], ["Policy not found."], "not_found"));
        if (existing.Version != draft.ExpectedVersion)
        {
            return (null, new PolicyMutation(existing, [], [$"Version conflict: expected {draft.ExpectedVersion}, current version is {existing.Version}."], "version_conflict"));
        }
        var (document, validation, parseError) = ParseAndValidatePolicy(draft.DocumentJson);
        if (document is null) return (null, new PolicyMutation(null, validation?.Warnings ?? [], [parseError ?? "Policy document is invalid."]));
        if (!validation!.IsValid) return (null, new PolicyMutation(null, validation.Warnings, validation.Errors));

        // A save without a scenario list runs the stored scenarios, so an administrator cannot skip a saved check by omission.
        IReadOnlyList<PolicyScenario> scenarios;
        if (draft.Scenarios is not null)
        {
            scenarios = PolicyScenarioValidator.Normalize(draft.Scenarios);
        }
        else
        {
            try
            {
                scenarios = PolicyScenarioJson.Deserialize(existing.ScenariosJson);
            }
            catch (JsonException)
            {
                return (null, new PolicyMutation(null, [], ["The stored scenarios cannot be read. Send the scenario list with the save."], "invalid_scenarios"));
            }
        }
        var scenarioErrors = PolicyScenarioValidator.Validate(scenarios);
        if (scenarioErrors.Count > 0) return (null, new PolicyMutation(null, validation.Warnings, scenarioErrors, "invalid_scenarios"));

        var gate = await GateScenariosAsync(scenarios, document, new PolicyIdentity(policyId, existing.Name, existing.Version + 1), ct);
        if (gate.Blocking.Count > 0)
        {
            return (null, new PolicyMutation(null, [.. validation.Warnings, .. gate.Warnings], gate.Blocking, "scenario_blocked", gate.Results));
        }
        return (new PreparedUpdate(existing, document, scenarios, [.. validation.Warnings, .. gate.Warnings], gate.Results), null);
    }

    /// <summary>
    /// Runs the scenarios against the document about to be saved. Blocking failures refuse the save; other failures are warnings.
    /// Nothing is written here.
    /// </summary>
    private async Task<ScenarioGate> GateScenariosAsync(IReadOnlyList<PolicyScenario> scenarios, PolicyDocument document, PolicyIdentity identity, CancellationToken ct)
    {
        var results = await impact.RunScenariosAsync(scenarios, document, identity, ct);
        var warnings = results
            .Where(r => !r.Passed && !r.Blocking)
            .Select(r => $"Scenario '{r.Name}' failed: expected {r.ExpectedOutcome}, got {r.ActualOutcome} ({r.ActualReasonCode}). It does not block the save.")
            .ToList();
        var blocking = results
            .Where(r => !r.Passed && r.Blocking)
            .Select(r => $"Blocking scenario '{r.Name}' failed: expected {r.ExpectedOutcome}, got {r.ActualOutcome} ({r.ActualReasonCode}).")
            .ToList();
        return new ScenarioGate(results, warnings, blocking);
    }

    private sealed record ScenarioGate(IReadOnlyList<PolicyScenarioResult> Results, IReadOnlyList<string> Warnings, IReadOnlyList<string> Blocking);

    private static Dictionary<string, string> WithScenarioCounts(Dictionary<string, string> metadata, int count, IReadOnlyList<PolicyScenarioResult> results)
    {
        metadata["scenarioCount"] = count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        metadata["scenarioFailures"] = results.Count(r => !r.Passed).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return metadata;
    }

    public static (PolicyDocument? Document, PolicyValidationResult? Validation, string? Error) ParseAndValidatePolicy(string documentJson)
    {
        PolicyDocument document;
        try
        {
            document = PolicyJson.Deserialize(documentJson);
        }
        catch (JsonException)
        {
            return (null, null, "Policy JSON is invalid or contains unsupported fields. Supported fields are documented in POLICY_ENGINE.md.");
        }

        var validation = PolicyValidator.Validate(document);
        return (document, validation, null);
    }

    private static void ValidateAgentCommon(
        string? name, string? description, string? owner, string? clientType, string? entraClientId,
        ConnectionEntity? connection, PolicyEntity? policy, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 200) errors.Add("Agent name is required (1-200 characters).");
        if (description is { Length: > 1000 }) errors.Add("Description must be at most 1000 characters.");
        if (owner is { Length: > 200 }) errors.Add("Owner must be at most 200 characters.");
        if (clientType is { Length: > 64 }) errors.Add("ClientType must be at most 64 characters.");
        if (connection is null) errors.Add("Connection not found.");
        else if (connection.Status != ConnectionStatus.Active) errors.Add("Connection must be active.");
        if (policy is null) errors.Add("Policy not found or inactive.");
        if (!string.IsNullOrWhiteSpace(entraClientId) && (!Guid.TryParse(entraClientId, out var g) || g == Guid.Empty))
        {
            errors.Add("EntraClientId must be a valid application GUID when provided.");
        }
    }

    /// <summary>
    /// Changes the emergency switches under optimistic concurrency. The audit row and the new version
    /// commit in one transaction; the cache is invalidated only after that commit. An unchanged
    /// request writes nothing and records no audit event.
    /// </summary>
    public async Task<RegistryResult<GatewayControlSnapshot>> UpdateGatewayControlsAsync(GatewayControlsDraft draft, string adminId, CancellationToken ct)
    {
        var requested = (draft.DisabledTools ?? [])
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (requested.Length > 64) return RegistryResult<GatewayControlSnapshot>.Fail("validation_error", "At most 64 tools can be disabled at once.");
        var unknown = requested.Where(name => !ToolCatalog.TryGet(name, out _)).ToArray();
        if (unknown.Length > 0)
        {
            return RegistryResult<GatewayControlSnapshot>.Fail("unknown_tool", $"Unknown tool name(s): {string.Join(", ", unknown)}.");
        }
        var normalized = requested.OrderBy(name => name, StringComparer.Ordinal).ToArray();
        var now = timeProvider.GetUtcNow();

        var result = await audit.ExecuteSerializedAsync(async serializedCt =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(serializedCt);
            var row = await db.GatewayControlStates.FirstOrDefaultAsync(c => c.Id == GatewayControlStateEntity.SingletonId, serializedCt);
            var current = row is null ? GatewayControlSnapshot.Unchanged : GatewayControlSnapshot.FromEntity(row);
            if (draft.ExpectedVersion != current.Version)
            {
                return RegistryResult<GatewayControlSnapshot>.Fail("version_conflict", $"Version conflict: expected {draft.ExpectedVersion}, current version is {current.Version}. Reload and retry.");
            }

            // An absent row reads as Unchanged, so an all-default request against it is also a no-op.
            var unchanged = current.Frozen == draft.Frozen &&
                            current.ReadOnly == draft.ReadOnly &&
                            current.DisabledTools.OrderBy(name => name, StringComparer.Ordinal).SequenceEqual(normalized, StringComparer.Ordinal);
            if (unchanged)
            {
                await transaction.RollbackAsync(serializedCt);
                return RegistryResult<GatewayControlSnapshot>.Ok(current);
            }

            if (row is null)
            {
                row = new GatewayControlStateEntity { Id = GatewayControlStateEntity.SingletonId };
                db.GatewayControlStates.Add(row);
            }
            row.Frozen = draft.Frozen;
            row.ReadOnly = draft.ReadOnly;
            row.DisabledToolsJson = JsonSerializer.Serialize(normalized);
            row.Version = current.Version + 1;
            row.UpdatedAt = now;
            row.UpdatedBy = adminId;
            await db.SaveChangesAsync(serializedCt);

            await audit.AppendAsync(new AuditDraft
            {
                EventType = "gateway.controls_changed",
                ActorType = "Administrator",
                ActorId = adminId,
                Outcome = "changed",
                Metadata = new Dictionary<string, string>
                {
                    ["frozen"] = draft.Frozen ? "true" : "false",
                    ["readOnly"] = draft.ReadOnly ? "true" : "false",
                    ["disabledTools"] = string.Join(",", normalized),
                    ["previousVersion"] = current.Version.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["version"] = row.Version.ToString(System.Globalization.CultureInfo.InvariantCulture),
                },
            }, serializedCt);
            await transaction.CommitAsync(serializedCt);
            return RegistryResult<GatewayControlSnapshot>.Ok(new GatewayControlSnapshot(
                draft.Frozen, draft.ReadOnly, normalized.ToHashSet(StringComparer.Ordinal), row.Version, now, adminId));
        }, ct);

        if (result.Success) controlState.Invalidate();
        return result;
    }

    private static List<string> NormalizeUserObjectIds(IReadOnlyList<string>? ids, List<string> errors)
    {
        var values = (ids ?? []).Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id.Trim()).ToList();
        if (values.Count > 100) errors.Add("An agent can be assigned at most 100 user object IDs.");
        var normalized = new List<string>();
        var invalid = false;
        foreach (var value in values)
        {
            if (!Guid.TryParse(value, out var guid) || guid == Guid.Empty)
            {
                invalid = true;
                continue;
            }
            var text = guid.ToString();
            if (!normalized.Contains(text, StringComparer.Ordinal)) normalized.Add(text);
        }
        if (invalid) errors.Add("AllowedUserObjectIds must contain only Entra user object IDs (GUIDs).");
        return normalized;
    }

    private static (List<string> Tools, List<string> Tenants) ValidateAgentAssignments(
        IReadOnlyList<string>? allowedTools, IReadOnlyList<string>? allowedTenants, ConnectionEntity? connection, List<string> errors)
    {
        var tools = (allowedTools ?? []).Where(t => !string.IsNullOrWhiteSpace(t)).Distinct(StringComparer.Ordinal).ToList();
        foreach (var tool in tools)
        {
            if (!ToolCatalog.TryGet(tool, out _)) errors.Add($"Unknown tool '{tool}' in agent tool assignment.");
        }
        if (tools.Count > 64) errors.Add("An agent can be assigned at most 64 tools.");

        var tenants = (allowedTenants ?? []).Where(t => !string.IsNullOrWhiteSpace(t)).Distinct(StringComparer.Ordinal).ToList();
        if (tenants.Count == 0 && connection is not null) tenants.Add(connection.TenantId);
        if (connection is not null && (tenants.Count != 1 || !string.Equals(tenants[0], connection.TenantId, StringComparison.Ordinal)))
        {
            errors.Add("An agent is bound to one connection tenant; allowedTenants must contain only the connection tenant.");
        }
        return (tools, tenants);
    }

    private async Task<bool> EntraClientIdExistsAsync(string? entraClientId, string? excludeAgentId, CancellationToken ct)
    {
        var normalized = NormalizeGuidNullable(entraClientId);
        if (normalized is null) return false;
        return await db.Agents.AsNoTracking().AnyAsync(a => a.EntraClientId == normalized && a.Id != excludeAgentId, ct);
    }

    private static string? NormalizeGuidNullable(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : Guid.Parse(value).ToString();

    public void Dispose() => db.Dispose();
}
