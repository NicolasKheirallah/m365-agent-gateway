using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using M365Gateway.Infrastructure.Data;

namespace M365Gateway.Infrastructure.Audit;

public sealed record WormArchiveManifest(
    string SegmentId,
    DateTimeOffset SealedAtUtc,
    long FirstEventId,
    long LastEventId,
    int EventCount,
    string ContentSha256,
    string? SignatureHmacSha256);

/// <summary>
/// Writes content-addressed, WORM-ready JSONL audit segments with SHA-256 + optional HMAC-SHA256 manifests
/// suitable for upload to immutable object storage (Azure Blob Immutable Storage / S3 Object Lock).
/// Never overwrites an existing segment file.
/// </summary>
public static class ImmutableAuditArchiveWriter
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static async Task<WormArchiveManifest> SealSegmentAsync(
        string archiveDirectory,
        IReadOnlyList<AuditEventEntity> events,
        DateTimeOffset nowUtc,
        byte[]? hmacSigningKey = null,
        CancellationToken cancellationToken = default)
    {
        if (events.Count == 0)
        {
            throw new ArgumentException("At least one audit event is required to seal a WORM segment.", nameof(events));
        }

        Directory.CreateDirectory(archiveDirectory);
        var ordered = events.OrderBy(e => e.Id).ToArray();
        var sb = new StringBuilder();
        foreach (var e in ordered)
        {
            sb.AppendLine(JsonSerializer.Serialize(new
            {
                e.Id,
                e.Timestamp,
                e.CorrelationId,
                e.EventType,
                e.ActorType,
                e.ActorId,
                e.AgentId,
                e.TenantId,
                e.ToolName,
                e.PolicyDecision,
                e.Outcome,
                e.ReasonCode,
                e.PreviousHash,
                e.EventHash,
            }, JsonOptions));
        }

        var payloadBytes = Encoding.UTF8.GetBytes(sb.ToString());
        var contentSha256 = Convert.ToHexStringLower(SHA256.HashData(payloadBytes));
        var segmentId = $"worm-{ordered[0].Id}-{ordered[^1].Id}-{contentSha256[..12]}";
        var dataPath = Path.Combine(archiveDirectory, $"{segmentId}.jsonl");
        var manifestPath = Path.Combine(archiveDirectory, $"{segmentId}.manifest.json");

        if (File.Exists(dataPath) || File.Exists(manifestPath))
        {
            throw new IOException($"Immutable archive segment '{segmentId}' already exists and cannot be overwritten.");
        }

        string? sig = null;
        if (hmacSigningKey is { Length: >= 32 })
        {
            var sigInput = Encoding.UTF8.GetBytes($"{segmentId}|{ordered[0].Id}|{ordered[^1].Id}|{contentSha256}");
            sig = Convert.ToHexStringLower(HMACSHA256.HashData(hmacSigningKey, sigInput));
        }

        var manifest = new WormArchiveManifest(
            segmentId,
            nowUtc.ToUniversalTime(),
            ordered[0].Id,
            ordered[^1].Id,
            ordered.Length,
            contentSha256,
            sig);

        await File.WriteAllBytesAsync(dataPath, payloadBytes, cancellationToken);
        await File.WriteAllTextAsync(manifestPath, JsonSerializer.Serialize(manifest, JsonOptions), cancellationToken);
        return manifest;
    }

    public static async Task<bool> VerifySegmentAsync(
        string archiveDirectory,
        string segmentId,
        byte[]? hmacSigningKey = null,
        CancellationToken cancellationToken = default)
    {
        var dataPath = Path.Combine(archiveDirectory, $"{segmentId}.jsonl");
        var manifestPath = Path.Combine(archiveDirectory, $"{segmentId}.manifest.json");
        if (!File.Exists(dataPath) || !File.Exists(manifestPath)) return false;

        var manifest = JsonSerializer.Deserialize<WormArchiveManifest>(
            await File.ReadAllTextAsync(manifestPath, cancellationToken), JsonOptions);
        if (manifest is null || !string.Equals(manifest.SegmentId, segmentId, StringComparison.Ordinal)) return false;

        var actualHash = Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(dataPath, cancellationToken)));
        if (!string.Equals(actualHash, manifest.ContentSha256, StringComparison.Ordinal)) return false;

        if (hmacSigningKey is { Length: >= 32 })
        {
            var sigInput = Encoding.UTF8.GetBytes($"{manifest.SegmentId}|{manifest.FirstEventId}|{manifest.LastEventId}|{manifest.ContentSha256}");
            var expectedSig = Convert.ToHexStringLower(HMACSHA256.HashData(hmacSigningKey, sigInput));
            if (!string.Equals(expectedSig, manifest.SignatureHmacSha256, StringComparison.Ordinal)) return false;
        }
        return true;
    }
}
