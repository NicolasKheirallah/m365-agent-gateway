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

    /// <summary>Identifier minimisation and clearing (AGW-SEC-011). The default keeps identifiers unchanged.</summary>
    public AuditIdentityOptions Identity { get; init; } = new();
}

/// <summary>Resolved identifier options (AGW-SEC-011).</summary>
public sealed class AuditIdentityOptions
{
    /// <summary>When true, new events store an HMAC-SHA256 pseudonym of the identifier, and never the identifier itself.</summary>
    public bool Pseudonymize { get; init; }

    /// <summary>When true (and <see cref="Pseudonymize"/> is true), also pseudonymize ActorId on audit events (AGW-SEC-011).</summary>
    public bool PseudonymizeActorId { get; init; }

    /// <summary>The pseudonym key. Required when <see cref="Pseudonymize"/> is true.</summary>
    public byte[]? PseudonymKey { get; init; }

    /// <summary>Events older than this many days may have their identifier cleared. 0 or less never clears.</summary>
    public int ClearAfterDays { get; init; }
}

/// <summary>Builds <see cref="AuditChainOptions"/> from configuration. Reads the signing key now so a bad key stops startup.</summary>
public static class AuditChainOptionsFactory
{
    public static AuditChainOptions Create(AuditSettings audit, string contentRootPath)
    {
        var key = audit.Checkpoints.SigningKeyFile is { } keyFile && !string.IsNullOrWhiteSpace(keyFile)
            ? ReadKey(keyFile, contentRootPath, "Gateway:Audit:Checkpoints:SigningKeyFile")
            : null;

        byte[]? pseudonymKey = null;
        if (audit.Identity.Pseudonymize)
        {
            if (string.IsNullOrWhiteSpace(audit.Identity.PseudonymKeyFile))
            {
                throw new InvalidOperationException("Gateway:Audit:Identity:PseudonymKeyFile is required when Gateway:Audit:Identity:Pseudonymize is true.");
            }
            pseudonymKey = ReadKey(audit.Identity.PseudonymKeyFile, contentRootPath, "Gateway:Audit:Identity:PseudonymKeyFile");
        }

        var archive = string.IsNullOrWhiteSpace(audit.Retention.ArchiveDirectory)
            ? null
            : ResolvePath(audit.Retention.ArchiveDirectory, contentRootPath);
        return new AuditChainOptions
        {
            SigningKey = key,
            SigningKeyId = audit.Checkpoints.SigningKeyId,
            ArchiveDirectory = archive,
            Identity = new AuditIdentityOptions
            {
                Pseudonymize = audit.Identity.Pseudonymize,
                PseudonymizeActorId = audit.Identity.PseudonymizeActorId,
                PseudonymKey = pseudonymKey,
                ClearAfterDays = audit.Identity.ClearAfterDays,
            },
        };
    }

    private static byte[] ReadKey(string keyFile, string contentRootPath, string settingName)
    {
        string text;
        try
        {
            text = File.ReadAllText(ResolvePath(keyFile, contentRootPath)).Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"{settingName} could not be read. Point it at a file that holds a base64 key.");
        }
        byte[] key;
        try
        {
            key = Convert.FromBase64String(text);
        }
        catch (FormatException)
        {
            throw new InvalidOperationException($"{settingName} must contain a base64 key.");
        }
        if (key.Length < AuditCheckpointSettings.MinSigningKeyBytes)
        {
            throw new InvalidOperationException($"{settingName} must contain a key of at least 32 bytes.");
        }
        return key;
    }

    private static string ResolvePath(string path, string contentRootPath) =>
        Path.IsPathRooted(path) ? path : Path.GetFullPath(Path.Combine(contentRootPath, path));
}
