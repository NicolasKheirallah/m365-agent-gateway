using M365Gateway.Infrastructure.Configuration;

namespace M365Gateway.Infrastructure.Audit;

/// <summary>
/// Resolved audit chain options (AGW-OBS-002, AGW-OBS-004). Built once at startup from configuration; the signing key
/// is read from its file at that point, so a missing or short key stops startup instead of being discovered later.
/// </summary>
public sealed class AuditChainOptions
{
    /// <summary>HMAC-SHA256 key for checkpoint signatures. Null means checkpoints are unsigned.</summary>
    public byte[]? SigningKey { get; init; }

    /// <summary>Label stored with each signature so a rotated key can be recognised.</summary>
    public string SigningKeyId { get; init; } = "default";

    /// <summary>Directory holding retention archive segments. Null when archives are not configured.</summary>
    public string? ArchiveDirectory { get; init; }
}

/// <summary>Builds <see cref="AuditChainOptions"/> from configuration. Reads the signing key now so a bad key stops startup.</summary>
public static class AuditChainOptionsFactory
{
    public static AuditChainOptions Create(AuditSettings audit, string contentRootPath)
    {
        byte[]? key = null;
        var keyFile = audit.Checkpoints.SigningKeyFile;
        if (!string.IsNullOrWhiteSpace(keyFile))
        {
            string text;
            try
            {
                text = File.ReadAllText(ResolvePath(keyFile, contentRootPath)).Trim();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new InvalidOperationException("Gateway:Audit:Checkpoints:SigningKeyFile could not be read. Point it at a file that holds a base64 key.");
            }
            try
            {
                key = Convert.FromBase64String(text);
            }
            catch (FormatException)
            {
                throw new InvalidOperationException("Gateway:Audit:Checkpoints:SigningKeyFile must contain a base64 key.");
            }
            if (key.Length < AuditCheckpointSettings.MinSigningKeyBytes)
            {
                throw new InvalidOperationException("Gateway:Audit:Checkpoints:SigningKeyFile must contain a key of at least 32 bytes.");
            }
        }

        var archive = string.IsNullOrWhiteSpace(audit.Retention.ArchiveDirectory)
            ? null
            : ResolvePath(audit.Retention.ArchiveDirectory, contentRootPath);
        return new AuditChainOptions
        {
            SigningKey = key,
            SigningKeyId = audit.Checkpoints.SigningKeyId,
            ArchiveDirectory = archive,
        };
    }

    private static string ResolvePath(string path, string contentRootPath) =>
        Path.IsPathRooted(path) ? path : Path.GetFullPath(Path.Combine(contentRootPath, path));
}
