using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using M365Gateway.Infrastructure.Data;

namespace M365Gateway.Infrastructure.Audit;

public sealed class AuditDraft
{
    public required string EventType { get; init; }
    public required string ActorType { get; init; }
    public string ActorId { get; init; } = string.Empty;
    public string? CorrelationId { get; init; }
    public string? RequestId { get; init; }
    public string? AgentId { get; init; }
    public string? TenantId { get; init; }
    public string? UserObjectId { get; init; }
    public string? ToolName { get; init; }
    public string? Operation { get; init; }
    public string? AuthenticationMode { get; init; }
    public string? PolicyId { get; init; }
    public int? PolicyVersion { get; init; }
    public string? PolicyDecision { get; init; }
    public string? ReasonCode { get; init; }
    public string? ApprovalId { get; init; }
    public string? Outcome { get; init; }
    public string? ErrorCategory { get; init; }
    public long? LatencyMs { get; init; }
    public IReadOnlyDictionary<string, string>? Metadata { get; init; }
}

public sealed record AuditVerification(
    bool Valid,
    long EventsVerified,
    long? FirstBrokenEventId,
    string Summary,
    int CheckpointsVerified = 0,
    int ArchivesVerified = 0);

public interface IAuditService
{
    Task<AuditEventEntity> AppendAsync(AuditDraft draft, CancellationToken cancellationToken = default);
    Task<AuditVerification> VerifyChainAsync(CancellationToken cancellationToken = default);
    /// <summary>Checks only events after the latest checkpoint (AGW-OBS-002). The default runs the full check.</summary>
    Task<AuditVerification> VerifyChainIncrementalAsync(CancellationToken cancellationToken = default) =>
        VerifyChainAsync(cancellationToken);
    /// <summary>
    /// Runs one serialized state change plus audit append under the chain gate. Callers open
    /// their DB transaction inside the operation so no SQLite write lock is held while waiting
    /// for the gate; AppendAsync calls within the operation reuse the already-held gate and
    /// enlist in the caller's transaction.
    /// </summary>
    Task<T> ExecuteSerializedAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken = default);
}

/// <summary>
/// Append-only, hash-chained audit trail. Metadata is limited to an explicit allowlist of
/// non-sensitive values supplied by trusted server code; tool arguments and tokens are never passed.
/// </summary>
public sealed class AuditService(
    GatewayDbContext db,
    TimeProvider timeProvider,
    AuditChainGate gate,
    AuditChainOptions? chainOptions = null) : IAuditService
{
    public const string GenesisHash = "0000000000000000000000000000000000000000000000000000000000000000";
    private readonly AsyncLocal<bool> _gateHeld = new();

    public async Task<T> ExecuteSerializedAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken = default)
    {
        if (_gateHeld.Value) return await operation(cancellationToken);
        await gate.Semaphore.WaitAsync(cancellationToken);
        _gateHeld.Value = true;
        try
        {
            return await operation(cancellationToken);
        }
        finally
        {
            _gateHeld.Value = false;
            gate.Semaphore.Release();
        }
    }

    public async Task<AuditEventEntity> AppendAsync(AuditDraft draft, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(draft.EventType);
        ArgumentException.ThrowIfNullOrWhiteSpace(draft.ActorType);

        if (_gateHeld.Value) return await AppendCoreAsync(draft, cancellationToken);

        await gate.Semaphore.WaitAsync(cancellationToken);
        _gateHeld.Value = true;
        try
        {
            return await AppendCoreAsync(draft, cancellationToken);
        }
        finally
        {
            _gateHeld.Value = false;
            gate.Semaphore.Release();
        }
    }

    private async Task<AuditEventEntity> AppendCoreAsync(AuditDraft draft, CancellationToken cancellationToken)
    {
        var metadata = draft.Metadata is null
            ? "{}"
            : JsonSerializer.Serialize(draft.Metadata.OrderBy(k => k.Key, StringComparer.Ordinal)
                .ToDictionary(k => k.Key, k => k.Value, StringComparer.Ordinal));

        var previousHash = await db.AuditEvents.AsNoTracking()
            .OrderByDescending(e => e.Id)
            .Select(e => e.EventHash)
            .FirstOrDefaultAsync(cancellationToken)
            ?? await db.AuditCheckpoints.AsNoTracking()
                .OrderByDescending(c => c.LastEventId)
                .Select(c => c.LastEventHash)
                .FirstOrDefaultAsync(cancellationToken)
            ?? GenesisHash;

        var now = timeProvider.GetUtcNow().ToUniversalTime();
        var entity = new AuditEventEntity
        {
                Timestamp = now,
                CorrelationId = string.IsNullOrWhiteSpace(draft.CorrelationId) ? Guid.NewGuid().ToString("N") : draft.CorrelationId,
                RequestId = draft.RequestId,
                EventType = draft.EventType,
                ActorType = draft.ActorType,
                ActorId = draft.ActorId ?? string.Empty,
                AgentId = draft.AgentId,
                TenantId = draft.TenantId,
                UserObjectId = draft.UserObjectId,
                ToolName = draft.ToolName,
                Operation = draft.Operation,
                AuthenticationMode = draft.AuthenticationMode,
                PolicyId = draft.PolicyId,
                PolicyVersion = draft.PolicyVersion,
                PolicyDecision = draft.PolicyDecision,
                ReasonCode = draft.ReasonCode,
                ApprovalId = draft.ApprovalId,
                Outcome = draft.Outcome,
                ErrorCategory = draft.ErrorCategory,
                LatencyMs = draft.LatencyMs,
                MetadataJson = metadata,
                PreviousHash = previousHash,
                EventHash = string.Empty,
        };
        entity.EventHash = ComputeHash(entity);
        db.AuditEvents.Add(entity);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch
        {
            // A failed append (constraint, cancellation after add, storage error) must not leave
            // a phantom Added entity that a later SaveChanges in the same scoped context retries.
            db.Entry(entity).State = EntityState.Detached;
            throw;
        }
        return entity;
    }

    /// <summary>
    /// Verifies the whole chain (AGW-OBS-002, AGW-OBS-004): every checkpoint signature, every retention archive segment,
    /// every live event, and every checkpoint pin. Checkpoint pins also catch a history rewrite that recomputes the chain,
    /// because the rewritten hash of a pinned event no longer matches the hash the checkpoint recorded.
    /// </summary>
    public Task<AuditVerification> VerifyChainAsync(CancellationToken cancellationToken = default) =>
        VerifyCoreAsync(full: true, cancellationToken);

    /// <summary>
    /// Verifies the checkpoint signatures and the events after the latest checkpoint. It does not examine events or
    /// archives before that checkpoint; <see cref="VerifyChainAsync"/> does.
    /// </summary>
    public Task<AuditVerification> VerifyChainIncrementalAsync(CancellationToken cancellationToken = default) =>
        VerifyCoreAsync(full: false, cancellationToken);

    private async Task<AuditVerification> VerifyCoreAsync(bool full, CancellationToken ct)
    {
        var options = chainOptions ?? new AuditChainOptions();
        var checkpoints = await db.AuditCheckpoints.AsNoTracking()
            .OrderBy(c => c.LastEventId).ThenBy(c => c.Id)
            .ToListAsync(ct);
        foreach (var checkpoint in checkpoints)
        {
            var signatureProblem = AuditCheckpointSignature.Check(checkpoint, options);
            if (signatureProblem is not null) return new AuditVerification(false, 0, null, signatureProblem, 0, 0);
        }

        var pins = checkpoints.GroupBy(c => c.LastEventId).ToDictionary(g => g.Key, g => g.ToList());
        var watch = new HashSet<long>(pins.Keys);
        var observed = new Dictionary<long, string>();
        var anchorId = 0L;
        var expectedPrevious = GenesisHash;
        long archivedEvents = 0;
        var archives = 0;

        if (full)
        {
            foreach (var segment in checkpoints.Where(c => c.Kind == AuditCheckpointKinds.Retention))
            {
                var problem = await AuditArchive.VerifySegmentAsync(options.ArchiveDirectory, segment, expectedPrevious, watch, observed, ct);
                if (problem is not null) return new AuditVerification(false, archivedEvents, null, problem, checkpoints.Count, archives);
                expectedPrevious = segment.LastEventHash;
                anchorId = segment.LastEventId;
                archivedEvents += segment.ArchivedEventCount ?? 0;
                archives++;
            }
        }
        else if (checkpoints.Count > 0)
        {
            var latest = checkpoints[^1];
            anchorId = latest.LastEventId;
            expectedPrevious = latest.LastEventHash;
            var liveAnchor = await db.AuditEvents.AsNoTracking()
                .Where(e => e.Id == anchorId).Select(e => e.EventHash).FirstOrDefaultAsync(ct);
            if (liveAnchor is not null && !string.Equals(liveAnchor, latest.LastEventHash, StringComparison.Ordinal))
            {
                return new AuditVerification(false, 0, anchorId,
                    $"Checkpoint {latest.Id} pins event {anchorId} but its recorded hash no longer matches.", checkpoints.Count, 0);
            }
        }

        long verified = 0;
        await foreach (var item in db.AuditEvents.AsNoTracking()
            .Where(e => e.Id > anchorId).OrderBy(e => e.Id).AsAsyncEnumerable().WithCancellation(ct))
        {
            if (!string.Equals(item.PreviousHash, expectedPrevious, StringComparison.Ordinal))
            {
                return new AuditVerification(false, verified + archivedEvents, item.Id, $"Event {item.Id} does not link to the previous event hash.", checkpoints.Count, archives);
            }

            var recomputed = ComputeHash(item);
            if (!string.Equals(recomputed, item.EventHash, StringComparison.Ordinal))
            {
                return new AuditVerification(false, verified + archivedEvents, item.Id, $"Event {item.Id} content no longer matches its recorded hash.", checkpoints.Count, archives);
            }

            if (watch.Contains(item.Id)) observed[item.Id] = item.EventHash;
            expectedPrevious = item.EventHash;
            verified++;
        }

        foreach (var (pinnedId, group) in pins)
        {
            if (!observed.TryGetValue(pinnedId, out var hash))
            {
                if (full)
                {
                    return new AuditVerification(false, verified + archivedEvents, pinnedId,
                        $"Checkpoint {group[0].Id} pins event {pinnedId} which is missing from the chain.", checkpoints.Count, archives);
                }
                continue;
            }
            var mismatch = group.FirstOrDefault(c => !string.Equals(c.LastEventHash, hash, StringComparison.Ordinal));
            if (mismatch is not null)
            {
                return new AuditVerification(false, verified + archivedEvents, pinnedId,
                    $"Checkpoint {mismatch.Id} pins event {pinnedId} but its recorded hash no longer matches.", checkpoints.Count, archives);
            }
        }

        if (checkpoints.Count == 0)
        {
            return new AuditVerification(true, verified, null, $"Verified {verified} audit events in a single unbroken hash chain.");
        }
        if (!full)
        {
            return new AuditVerification(true, verified, null, $"Verified {verified} audit events after checkpoint {anchorId}.", checkpoints.Count, 0);
        }

        var total = verified + archivedEvents;
        var summary = archives == 0
            ? $"Verified {total} audit events in a single unbroken hash chain, with {checkpoints.Count} checkpoints."
            : $"Verified {total} audit events in a single unbroken hash chain ({archivedEvents} in {archives} archive segments), with {checkpoints.Count} checkpoints.";
        return new AuditVerification(true, total, null, summary, checkpoints.Count, archives);
    }

    public static string ComputeHash(AuditEventEntity e)
    {
        var builder = new StringBuilder(1024);
        Append(builder, e.PreviousHash);
        Append(builder, e.Timestamp.ToUniversalTime().ToString("O"));
        Append(builder, e.EventType);
        Append(builder, e.CorrelationId);
        Append(builder, e.RequestId);
        Append(builder, e.ActorType);
        Append(builder, e.ActorId);
        Append(builder, e.AgentId);
        Append(builder, e.TenantId);
        Append(builder, e.UserObjectId);
        Append(builder, e.ToolName);
        Append(builder, e.Operation);
        Append(builder, e.AuthenticationMode);
        Append(builder, e.PolicyId);
        Append(builder, e.PolicyVersion?.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Append(builder, e.PolicyDecision);
        Append(builder, e.ReasonCode);
        Append(builder, e.ApprovalId);
        Append(builder, e.Outcome);
        Append(builder, e.ErrorCategory);
        Append(builder, e.LatencyMs?.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Append(builder, e.MetadataJson);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())));
    }

    private static void Append(StringBuilder builder, string? value)
    {
        if (value is null)
        {
            builder.Append("-1:");
        }
        else
        {
            builder.Append(value.Length).Append(':').Append(value);
        }
        builder.Append('|');
    }
}

public sealed class AuditChainGate
{
    public SemaphoreSlim Semaphore { get; } = new(1, 1);
}
