using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace M365Gateway.Infrastructure.Audit;

public static class AuditCheckpointKinds
{
    /// <summary>Pins the chain head at a point in time (AGW-OBS-002).</summary>
    public const string Checkpoint = "checkpoint";

    /// <summary>Pins the last event of a pruned, archived segment (AGW-OBS-004).</summary>
    public const string Retention = "retention";
}

/// <summary>
/// Records chain checkpoints (AGW-OBS-002). A checkpoint names the newest event it covers and that event's hash. It is
/// signed with HMAC-SHA256 only when a signing key is configured; without one it is unsigned, and the verification
/// result says so.
/// </summary>
public sealed class AuditCheckpointService(
    GatewayDbContext db,
    TimeProvider timeProvider,
    AuditService audit,
    AuditChainOptions options,
    AuditCheckpointSettings settings)
{
    /// <summary>
    /// Creates a checkpoint when at least <c>EveryEvents</c> events follow the last one, or unconditionally when
    /// <paramref name="force"/> is set. Returns null when nothing was due or there are no new events.
    /// </summary>
    public async Task<AuditCheckpointEntity?> CreateCheckpointAsync(bool force = false, CancellationToken cancellationToken = default)
    {
        if (!force && !settings.Enabled) return null;

        return await audit.ExecuteSerializedAsync(async token =>
        {
            var tip = await db.AuditEvents.AsNoTracking()
                .OrderByDescending(e => e.Id)
                .Select(e => new { e.Id, e.EventHash })
                .FirstOrDefaultAsync(token);
            if (tip is null) return null;

            var lastCovered = await db.AuditCheckpoints.AsNoTracking()
                .MaxAsync(c => (long?)c.LastEventId, token) ?? 0;
            var pending = await db.AuditEvents.CountAsync(e => e.Id > lastCovered, token);
            if (pending == 0 || (!force && pending < settings.EveryEvents)) return null;

            var checkpoint = new AuditCheckpointEntity
            {
                Kind = AuditCheckpointKinds.Checkpoint,
                LastEventId = tip.Id,
                LastEventHash = tip.EventHash,
                CreatedAt = timeProvider.GetUtcNow().ToUniversalTime(),
            };
            AuditCheckpointSignature.Sign(checkpoint, options);
            db.AuditCheckpoints.Add(checkpoint);
            await db.SaveChangesAsync(token);
            return checkpoint;
        }, cancellationToken);
    }
}

/// <summary>HMAC-SHA256 over a length-prefixed encoding of every checkpoint field except the id and the signature itself.</summary>
internal static class AuditCheckpointSignature
{
    public static void Sign(AuditCheckpointEntity checkpoint, AuditChainOptions options)
    {
        if (options.SigningKey is null)
        {
            checkpoint.SignatureKeyId = null;
            checkpoint.Signature = null;
            return;
        }
        checkpoint.SignatureKeyId = options.SigningKeyId;
        checkpoint.Signature = Compute(options.SigningKey, checkpoint);
    }

    /// <summary>Returns a problem description, or null when the checkpoint is acceptable for the configured key.</summary>
    public static string? Check(AuditCheckpointEntity checkpoint, AuditChainOptions options)
    {
        if (checkpoint.Signature is null)
        {
            return options.SigningKey is null
                ? null
                : $"Checkpoint {checkpoint.Id} has no signature but a signing key is configured.";
        }
        if (options.SigningKey is null)
        {
            return $"Checkpoint {checkpoint.Id} has a signature but no signing key is configured.";
        }
        if (!string.Equals(checkpoint.SignatureKeyId, options.SigningKeyId, StringComparison.Ordinal))
        {
            return $"Checkpoint {checkpoint.Id} was signed with a different key id.";
        }
        var expected = Encoding.UTF8.GetBytes(Compute(options.SigningKey, checkpoint));
        var actual = Encoding.UTF8.GetBytes(checkpoint.Signature);
        return CryptographicOperations.FixedTimeEquals(expected, actual) ? null : $"Checkpoint {checkpoint.Id} signature is invalid.";
    }

    private static string Compute(byte[] key, AuditCheckpointEntity checkpoint) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(Canonical(checkpoint))));

    private static string Canonical(AuditCheckpointEntity c)
    {
        var builder = new StringBuilder(256);
        Field(builder, "checkpoint.v1");
        Field(builder, c.Kind);
        Field(builder, c.LastEventId.ToString(CultureInfo.InvariantCulture));
        Field(builder, c.LastEventHash);
        Field(builder, c.CreatedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        Field(builder, c.FirstArchivedEventId?.ToString(CultureInfo.InvariantCulture));
        Field(builder, c.ArchivedEventCount?.ToString(CultureInfo.InvariantCulture));
        Field(builder, c.ArchiveFileName);
        Field(builder, c.ArchiveSha256);
        Field(builder, c.SignatureKeyId);
        return builder.ToString();
    }

    private static void Field(StringBuilder builder, string? value)
    {
        if (value is null) builder.Append("-1:");
        else builder.Append(value.Length).Append(':').Append(value);
        builder.Append('|');
    }
}
