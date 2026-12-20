using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using M365Gateway.Infrastructure.Data;

namespace M365Gateway.Infrastructure.Audit;

/// <summary>
/// Retention archive segments (AGW-OBS-004). A segment is NDJSON: one header line, then one line per pruned event with every
/// stored field, including PreviousHash and EventHash, so the segment re-verifies on its own. Its SHA-256 and file name are
/// recorded in the retention checkpoint, which is what ties the segment into the chain.
/// </summary>
internal static class AuditArchive
{
    public const int FormatVersion = 1;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.General);

    /// <summary>Writes the segment to a temporary file, flushes it to disk, then moves it into place.</summary>
    public static async Task<(string FileName, string Sha256)> WriteAsync(
        string directory,
        IReadOnlyList<AuditEventEntity> rows,
        string anchorHash,
        DateTimeOffset createdAt,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(directory);
        var first = rows[0].Id;
        var last = rows[^1].Id;
        var fileName = $"audit-{first:D12}-{last:D12}-{createdAt.ToUniversalTime():yyyyMMddHHmmss}.ndjson";
        var finalPath = Path.Combine(directory, fileName);
        var tempPath = finalPath + ".tmp";
        try
        {
            await using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, FileOptions.Asynchronous))
            await using (var writer = new StreamWriter(stream, new UTF8Encoding(false)) { NewLine = "\n" })
            {
                await writer.WriteLineAsync(JsonSerializer.Serialize(new
                {
                    type = "archive",
                    formatVersion = FormatVersion,
                    firstEventId = first,
                    lastEventId = last,
                    eventCount = rows.Count,
                    anchorHash,
                    createdAt = createdAt.ToUniversalTime(),
                }, Json));
                foreach (var row in rows)
                {
                    await writer.WriteLineAsync(JsonSerializer.Serialize(new { type = "event", @event = row }, Json));
                }
                await writer.FlushAsync(cancellationToken);
                stream.Flush(flushToDisk: true);
            }
            File.Move(tempPath, finalPath, overwrite: false);
        }
        catch
        {
            TryDelete(tempPath);
            throw;
        }

        return (fileName, await HashFileAsync(finalPath, cancellationToken));
    }

    /// <summary>
    /// Re-checks one segment against its retention checkpoint: file hash, header, every event's hash and link, the first and
    /// last event, and the event count. Hashes of events named in <paramref name="watchIds"/> are recorded in <paramref name="observed"/>
    /// so checkpoint pins can be compared. Returns a problem description, or null when the segment is consistent.
    /// </summary>
    public static async Task<string?> VerifySegmentAsync(
        string? directory,
        AuditCheckpointEntity checkpoint,
        string anchorHash,
        IReadOnlySet<long> watchIds,
        IDictionary<long, string> observed,
        CancellationToken cancellationToken)
    {
        var id = checkpoint.Id;
        if (string.IsNullOrWhiteSpace(checkpoint.ArchiveFileName) || checkpoint.ArchiveSha256 is null
            || checkpoint.FirstArchivedEventId is null || checkpoint.ArchivedEventCount is null)
        {
            return $"Retention checkpoint {id} has no complete archive record.";
        }
        if (string.IsNullOrWhiteSpace(directory))
        {
            return $"Retention checkpoint {id} needs an archive directory to verify its archive.";
        }
        if (!string.Equals(Path.GetFileName(checkpoint.ArchiveFileName), checkpoint.ArchiveFileName, StringComparison.Ordinal))
        {
            return $"Retention checkpoint {id} names an archive file outside the archive directory.";
        }
        var path = Path.Combine(directory, checkpoint.ArchiveFileName);
        if (!File.Exists(path))
        {
            return $"The archive for retention checkpoint {id} is missing.";
        }
        if (!string.Equals(await HashFileAsync(path, cancellationToken), checkpoint.ArchiveSha256, StringComparison.Ordinal))
        {
            return $"The archive for retention checkpoint {id} does not match its recorded SHA-256.";
        }

        var previous = anchorHash;
        long previousId = 0;
        long count = 0;
        var headerSeen = false;
        await foreach (var line in File.ReadLinesAsync(path, cancellationToken))
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            var type = root.GetProperty("type").GetString();
            if (!headerSeen)
            {
                headerSeen = true;
                if (type != "archive" || root.GetProperty("formatVersion").GetInt32() != FormatVersion
                    || !string.Equals(root.GetProperty("anchorHash").GetString(), anchorHash, StringComparison.Ordinal))
                {
                    return $"The archive header for retention checkpoint {id} does not match the chain.";
                }
                continue;
            }
            if (type != "event")
            {
                return $"The archive for retention checkpoint {id} contains an unexpected line.";
            }

            var entity = root.GetProperty("event").Deserialize<AuditEventEntity>(Json)
                ?? throw new InvalidDataException("archive event is empty");
            if (count == 0 && entity.Id != checkpoint.FirstArchivedEventId)
            {
                return $"The archive for retention checkpoint {id} does not start at its recorded first event.";
            }
            if (entity.Id <= previousId)
            {
                return $"Event {entity.Id} in the archive for retention checkpoint {id} is out of order.";
            }
            if (!string.Equals(entity.PreviousHash, previous, StringComparison.Ordinal))
            {
                return $"Event {entity.Id} in the archive for retention checkpoint {id} does not link to the previous event hash.";
            }
            if (!string.Equals(AuditService.ComputeHash(entity), entity.EventHash, StringComparison.Ordinal))
            {
                return $"Event {entity.Id} in the archive for retention checkpoint {id} no longer matches its recorded hash.";
            }
            if (AuditService.IdentityProblem(entity) is not null)
            {
                return $"Event {entity.Id} in the archive for retention checkpoint {id} identity no longer matches its recorded digest.";
            }
            if (watchIds.Contains(entity.Id)) observed[entity.Id] = entity.EventHash;
            previous = entity.EventHash;
            previousId = entity.Id;
            count++;
        }

        if (!headerSeen) return $"The archive for retention checkpoint {id} is empty.";
        if (count != checkpoint.ArchivedEventCount)
        {
            return $"The archive for retention checkpoint {id} holds {count} events, not the recorded {checkpoint.ArchivedEventCount}.";
        }
        if (previousId != checkpoint.LastEventId || !string.Equals(previous, checkpoint.LastEventHash, StringComparison.Ordinal))
        {
            return $"The archive for retention checkpoint {id} does not end at its recorded last event.";
        }
        return null;
    }

    private static async Task<string> HashFileAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken));
    }

    public static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (IOException)
        {
            // Best effort. The checkpoint was not committed, so a leftover file is not part of the chain.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
