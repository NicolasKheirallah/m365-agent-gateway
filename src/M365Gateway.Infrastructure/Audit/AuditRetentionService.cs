using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace M365Gateway.Infrastructure.Audit;

/// <summary>Result of one retention run. Outcome is one of: disabled, nothing_to_prune, pruned, failed.</summary>
public sealed record AuditRetentionResult(
    string Outcome,
    long EventsArchived,
    long? FirstArchivedEventId,
    long? LastArchivedEventId,
    string? ArchiveFileName,
    string? ReasonCode);

/// <summary>
/// Archives and prunes the oldest audit events (AGW-OBS-004). Off by default. A run only removes rows after: the chain
/// verifies in full; a segment with every removed row was written and re-read with matching hashes; and the checkpoint,
/// the delete and a <c>audit.retention_pruned</c> event are committed together. Any failure leaves every row in place
/// and records <c>audit.retention_failed</c>.
/// </summary>
public sealed class AuditRetentionService(
    GatewayDbContext db,
    TimeProvider timeProvider,
    AuditService audit,
    AuditChainOptions options,
    AuditRetentionSettings settings,
    AuditSiemSettings? siemSettings = null)
{
    private static readonly ApprovalStatus[] UnresolvedStatuses =
        [ApprovalStatus.Pending, ApprovalStatus.Approved, ApprovalStatus.Consumed, ApprovalStatus.Indeterminate];

    public async Task<AuditRetentionResult> RunAsync(CancellationToken cancellationToken = default)
    {
        if (!settings.Enabled) return new AuditRetentionResult("disabled", 0, null, null, null, null);

        return await audit.ExecuteSerializedAsync(async token =>
        {
            try
            {
                return await PruneUnderGateAsync(token);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Fail closed: the failure is reported, nothing is removed, and no detail from the exception is audited.
                return new AuditRetentionResult("failed", 0, null, null, null, "retention_error");
            }
        }, cancellationToken);
    }

    private async Task<AuditRetentionResult> PruneUnderGateAsync(CancellationToken ct)
    {
        var verification = await audit.VerifyChainAsync(ct);
        if (!verification.Valid) return await FailAsync("chain_verification_failed", ct);

        var directory = options.ArchiveDirectory;
        if (string.IsNullOrWhiteSpace(directory)) return await FailAsync("archive_directory_not_configured", ct);

        var now = timeProvider.GetUtcNow().ToUniversalTime();
        var cutoff = now.AddDays(-settings.RetainDays);

        var anchor = await db.AuditCheckpoints.AsNoTracking()
            .Where(c => c.Kind == AuditCheckpointKinds.Retention)
            .OrderByDescending(c => c.LastEventId)
            .Select(c => new { c.LastEventId, c.LastEventHash })
            .FirstOrDefaultAsync(ct);
        var anchorId = anchor?.LastEventId ?? 0;
        var anchorHash = anchor?.LastEventHash ?? AuditService.GenesisHash;

        // The newest event is never removed, so the chain always has a retained tip to extend.
        var tipId = await db.AuditEvents.AsNoTracking().MaxAsync(e => (long?)e.Id, ct);
        if (tipId is null) return new AuditRetentionResult("nothing_to_prune", 0, null, null, null, null);

        var pinnedApprovals = (await db.Approvals.AsNoTracking()
            .Where(a => UnresolvedStatuses.Contains(a.Status))
            .Select(a => a.Id)
            .ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);

        var candidates = await db.AuditEvents.AsNoTracking()
            .Where(e => e.Id > anchorId && e.Id < tipId.Value)
            .OrderBy(e => e.Id)
            .Take(settings.MaxEventsPerRun)
            .ToListAsync(ct);

        // With SIEM streaming on, nothing the sink has not acknowledged may be removed (AGW-OBS-003).
        long? siemBound = null;
        if (siemSettings?.Enabled == true)
        {
            siemBound = await db.AuditSiemCursors.AsNoTracking()
                .Where(c => c.SinkId == AuditSiemDeliverer.SinkId)
                .Select(c => (long?)c.LastEventId)
                .FirstOrDefaultAsync(ct) ?? 0;
        }

        // Only a prefix is removed. The first event that is too recent, unacknowledged by the SIEM sink, or tied to an
        // unresolved approval stops the run.
        var selected = new List<AuditEventEntity>();
        foreach (var candidate in candidates)
        {
            if (candidate.Timestamp >= cutoff) break;
            if (siemBound is { } bound && candidate.Id > bound) break;
            if (candidate.ApprovalId is not null && pinnedApprovals.Contains(candidate.ApprovalId)) break;
            selected.Add(candidate);
        }
        if (selected.Count == 0) return new AuditRetentionResult("nothing_to_prune", 0, null, null, null, null);

        var first = selected[0];
        var last = selected[^1];
        var checkpoint = new AuditCheckpointEntity
        {
            Kind = AuditCheckpointKinds.Retention,
            LastEventId = last.Id,
            LastEventHash = last.EventHash,
            CreatedAt = now,
            FirstArchivedEventId = first.Id,
            ArchivedEventCount = selected.Count,
        };

        string fileName;
        try
        {
            var written = await AuditArchive.WriteAsync(directory, selected, anchorHash, now, ct);
            fileName = written.FileName;
            checkpoint.ArchiveFileName = fileName;
            checkpoint.ArchiveSha256 = written.Sha256;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return await FailAsync("archive_write_failed", ct);
        }

        var archivePath = Path.Combine(directory, fileName);
        var committed = false;
        try
        {
            AuditCheckpointSignature.Sign(checkpoint, options);
            var problem = await AuditArchive.VerifySegmentAsync(directory, checkpoint, anchorHash,
                new HashSet<long>(), new Dictionary<long, string>(), ct);
            if (problem is not null) return await FailAsync("archive_verification_failed", ct);

            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var inRange = await db.AuditEvents.CountAsync(e => e.Id >= first.Id && e.Id <= last.Id, ct);
            if (inRange != selected.Count) throw new InvalidOperationException("Retention range is not contiguous.");

            db.AuditCheckpoints.Add(checkpoint);
            await db.SaveChangesAsync(ct);
            await db.AuditEvents.Where(e => e.Id >= first.Id && e.Id <= last.Id).ExecuteDeleteAsync(ct);
            await audit.AppendAsync(new AuditDraft
            {
                EventType = "audit.retention_pruned",
                ActorType = "System",
                ActorId = "audit-retention",
                Outcome = "completed",
                ReasonCode = "retention_pruned",
                Metadata = new Dictionary<string, string>
                {
                    ["archivedEvents"] = selected.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["firstArchivedEventId"] = first.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["lastArchivedEventId"] = last.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ["archiveFile"] = fileName,
                },
            }, ct);
            await transaction.CommitAsync(ct);
            committed = true;
        }
        finally
        {
            if (!committed)
            {
                db.Entry(checkpoint).State = EntityState.Detached;
                AuditArchive.TryDelete(archivePath);
            }
        }

        return new AuditRetentionResult("pruned", selected.Count, first.Id, last.Id, fileName, null);
    }

    private async Task<AuditRetentionResult> FailAsync(string reason, CancellationToken ct)
    {
        await audit.AppendAsync(new AuditDraft
        {
            EventType = "audit.retention_failed",
            ActorType = "System",
            ActorId = "audit-retention",
            Outcome = "failed",
            ReasonCode = reason,
        }, ct);
        return new AuditRetentionResult("failed", 0, null, null, null, reason);
    }
}
