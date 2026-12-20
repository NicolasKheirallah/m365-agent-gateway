using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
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

    /// <summary>Optimistic attempts before an append takes the gate exclusively. The exclusive path always succeeds.</summary>
    private const int OptimisticAttempts = 3;

    /// <summary>The gate this flow holds exclusively, if any. Flows, not instances, own the gate, so nested calls reuse it.</summary>
    private static readonly AsyncLocal<AuditChainGate?> HeldExclusively = new();

    public async Task<T> ExecuteSerializedAsync<T>(Func<CancellationToken, Task<T>> operation, CancellationToken cancellationToken = default)
    {
        if (ReferenceEquals(HeldExclusively.Value, gate)) return await operation(cancellationToken);
        using var exclusive = await gate.AcquireExclusiveAsync(cancellationToken);
        var previous = HeldExclusively.Value;
        HeldExclusively.Value = gate;
        try
        {
            return await operation(cancellationToken);
        }
        finally
        {
            HeldExclusively.Value = previous;
        }
    }

    /// <summary>
    /// Appends one event to the chain (AGW-PERF-002). Ordinary appends run concurrently: each links to the tail it read,
    /// and the unique PreviousHash index refuses a second event on the same tail, so the loser re-reads the tail and
    /// retries. After <see cref="OptimisticAttempts"/> conflicts, or inside a caller's transaction, the append takes the
    /// gate exclusively, as serialized operations do.
    /// </summary>
    public async Task<AuditEventEntity> AppendAsync(AuditDraft draft, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(draft.EventType);
        ArgumentException.ThrowIfNullOrWhiteSpace(draft.ActorType);

        if (ReferenceEquals(HeldExclusively.Value, gate)) return await AppendCoreAsync(draft, cancellationToken);
        if (db.Database.CurrentTransaction is not null)
        {
            return await ExecuteSerializedAsync(ct => AppendCoreAsync(draft, ct), cancellationToken);
        }

        for (var attempt = 1; attempt <= OptimisticAttempts; attempt++)
        {
            using var shared = await gate.AcquireSharedAsync(cancellationToken);
            try
            {
                return await AppendCoreAsync(draft, cancellationToken);
            }
            catch (Exception ex) when (IsChainTailConflict(ex))
            {
                // Another append took this tail first. The failed entity was detached; the next attempt reads the new tail.
            }
        }

        return await ExecuteSerializedAsync(ct => AppendCoreAsync(draft, ct), cancellationToken);
    }

    /// <summary>True when the exception is the unique PreviousHash index refusing a second event on the same tail.</summary>
    internal static bool IsChainTailConflict(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqliteException { SqliteErrorCode: 19 } sqlite
                && sqlite.Message.Contains("AuditEvents.PreviousHash", StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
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

        var now = gate.IssueTimestamp(timeProvider.GetUtcNow().ToUniversalTime());
        var identity = (chainOptions ?? new AuditChainOptions()).Identity;
        var userObjectId = IdentityToStore(draft.UserObjectId, identity);
        var actorId = identity.Pseudonymize && identity.PseudonymizeActorId && !string.IsNullOrWhiteSpace(draft.ActorId)
            ? IdentityToStore(draft.ActorId, identity) ?? string.Empty
            : draft.ActorId ?? string.Empty;
        var entity = new AuditEventEntity
        {
                Timestamp = now,
                CorrelationId = string.IsNullOrWhiteSpace(draft.CorrelationId) ? Guid.NewGuid().ToString("N") : draft.CorrelationId,
                RequestId = draft.RequestId,
                EventType = draft.EventType,
                ActorType = draft.ActorType,
                ActorId = actorId,
                AgentId = draft.AgentId,
                TenantId = draft.TenantId,
                UserObjectId = userObjectId,
                UserObjectDigest = identity.ClearAfterDays > 0 && userObjectId is not null ? Digest(userObjectId) : null,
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

    /// <summary>The value an event stores for its user identifier: the pseudonym when pseudonymization is on, otherwise the identifier.</summary>
    private static string? IdentityToStore(string? userObjectId, AuditIdentityOptions identity)
    {
        if (userObjectId is null || !identity.Pseudonymize) return userObjectId;
        var key = identity.PseudonymKey
            ?? throw new InvalidOperationException("Audit pseudonymization is on but no pseudonym key is loaded.");
        return Pseudonym(key, userObjectId);
    }

    /// <summary>The stored pseudonym of a user identifier: HMAC-SHA256 under the key, so it cannot be recomputed without the key.</summary>
    public static string Pseudonym(byte[] key, string userObjectId) =>
        "hmac-sha256:" + Convert.ToHexStringLower(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(userObjectId)));

    /// <summary>The digest recorded for a stored identifier: unkeyed SHA-256, so the chain can be verified after the identifier is cleared.</summary>
    public static string Digest(string storedUserObjectId) =>
        "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(storedUserObjectId)));

    /// <summary>
    /// Returns a problem description when a stored identifier no longer matches the digest recorded with its event, or null.
    /// Events without a digest, and events whose identifier was cleared, have nothing to compare and pass.
    /// </summary>
    public static string? IdentityProblem(AuditEventEntity entity) =>
        entity.UserObjectDigest is not null && entity.UserObjectId is not null && !string.Equals(Digest(entity.UserObjectId), entity.UserObjectDigest, StringComparison.Ordinal)
            ? $"Event {entity.Id} identity no longer matches its recorded digest."
            : null;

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
            if (IdentityProblem(item) is { } identityProblem)
            {
                return new AuditVerification(false, verified + archivedEvents, item.Id, identityProblem, checkpoints.Count, archives);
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
        // A digest stands in for the identifier, so the identifier can be cleared without changing the hash. Events
        // without a digest hash the identifier as they always have.
        Append(builder, e.UserObjectDigest is null ? e.UserObjectId : "digest:" + e.UserObjectDigest);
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

/// <summary>
/// Coordinates audit appends with serialized operations (AGW-PERF-002). Appends share the gate, so they run concurrently
/// and link optimistically. A serialized operation takes the gate exclusively: it waits for appends already in flight,
/// blocks new ones until it finishes, and serialized operations queue first-in, first-out among themselves.
/// </summary>
public sealed class AuditChainGate
{
    private readonly object _sync = new();
    private readonly LinkedList<TaskCompletionSource<Task?>> _exclusiveQueue = new();
    private int _appendsInFlight;
    private bool _exclusiveHeld;
    private TaskCompletionSource? _appendsDrained;
    private TaskCompletionSource? _exclusiveReleased;
    private DateTimeOffset _lastTimestamp = DateTimeOffset.MinValue;

    /// <summary>
    /// Returns a timestamp that is not earlier than the last one issued. Chain order is the event Id, so timestamps must
    /// not decrease along it, even when the clock steps back or concurrent appends read it out of order.
    /// </summary>
    public DateTimeOffset IssueTimestamp(DateTimeOffset now)
    {
        lock (_sync)
        {
            if (now < _lastTimestamp) now = _lastTimestamp;
            _lastTimestamp = now;
            return now;
        }
    }

    internal async Task<IDisposable> AcquireSharedAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            Task wait;
            lock (_sync)
            {
                if (!_exclusiveHeld)
                {
                    _appendsInFlight++;
                    return new Lease(ReleaseShared);
                }
                _exclusiveReleased ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                wait = _exclusiveReleased.Task;
            }
            await wait.WaitAsync(cancellationToken);
        }
    }

    internal async Task<IDisposable> AcquireExclusiveAsync(CancellationToken cancellationToken)
    {
        var grant = new TaskCompletionSource<Task?>(TaskCreationOptions.RunContinuationsAsynchronously);
        LinkedListNode<TaskCompletionSource<Task?>> node;
        lock (_sync)
        {
            node = _exclusiveQueue.AddLast(grant);
            PumpLocked();
        }

        Task? drained;
        try
        {
            drained = await grant.Task.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            bool granted;
            lock (_sync)
            {
                granted = node.List is null;
                if (!granted) _exclusiveQueue.Remove(node);
            }
            // A grant that arrived as the wait was cancelled must be handed on, or the gate stays held forever.
            if (granted) ReleaseExclusive();
            throw;
        }

        if (drained is not null)
        {
            try
            {
                await drained.WaitAsync(cancellationToken);
            }
            catch
            {
                ReleaseExclusive();
                throw;
            }
        }
        return new Lease(ReleaseExclusive);
    }

    /// <summary>Grants the gate to the next queued serialized operation when nothing holds it. Caller holds <see cref="_sync"/>.</summary>
    private void PumpLocked()
    {
        if (_exclusiveHeld || _exclusiveQueue.First is not { } first) return;
        _exclusiveQueue.RemoveFirst();
        _exclusiveHeld = true;
        first.Value.TrySetResult(BeginDrainLocked());
    }

    /// <summary>Returns a task that completes once the appends already in flight have finished, or null when none are.</summary>
    private Task? BeginDrainLocked()
    {
        if (_appendsInFlight == 0) return null;
        _appendsDrained = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        return _appendsDrained.Task;
    }

    private void ReleaseShared()
    {
        lock (_sync)
        {
            _appendsInFlight--;
            if (_appendsInFlight == 0 && _appendsDrained is { } drained)
            {
                _appendsDrained = null;
                drained.TrySetResult();
            }
        }
    }

    private void ReleaseExclusive()
    {
        lock (_sync)
        {
            _exclusiveHeld = false;
            _appendsDrained = null;
            PumpLocked();
            if (!_exclusiveHeld && _exclusiveReleased is { } released)
            {
                _exclusiveReleased = null;
                released.TrySetResult();
            }
        }
    }

    private sealed class Lease(Action release) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0) release();
        }
    }
}
