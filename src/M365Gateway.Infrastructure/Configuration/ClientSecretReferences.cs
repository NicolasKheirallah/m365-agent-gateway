using System.Text;

namespace M365Gateway.Infrastructure.Configuration;

/// <summary>A client secret could not be used. <see cref="Code"/> is a fixed, safe identifier; the message never names the secret or the path.</summary>
public sealed class ClientSecretReferenceException(string code, string safeMessage) : Exception(safeMessage)
{
    public string Code { get; } = code;
}

/// <summary>
/// Resolves a connection's client secret from a literal value or from a reference to a secret store the host already
/// provides (AGW-AUTH-010). Two reference forms need no new package: <c>env:NAME</c> (an environment variable) and
/// <c>file:/absolute/path</c> (a file of at most <see cref="MaxFileBytes"/> bytes, read with surrounding white space
/// removed). Any other scheme, including Key Vault, is refused with <c>secret_store_not_supported</c>. Resolution fails
/// closed: there is no fallback to another source.
/// </summary>
public static class ClientSecretReferences
{
    /// <summary>Largest secret file accepted. Client secrets are far smaller; the cap stops a mistaken reference from loading a large file.</summary>
    public const int MaxFileBytes = 8 * 1024;

    private const int MaxVariableNameLength = 128;

    public static string Resolve(string? literal, string? reference)
    {
        var hasLiteral = !string.IsNullOrWhiteSpace(literal);
        var hasReference = !string.IsNullOrWhiteSpace(reference);
        if (hasLiteral && hasReference)
        {
            throw new ClientSecretReferenceException("secret_source_ambiguous",
                "Configure either a client secret or a client secret reference for a connection, not both.");
        }
        if (hasLiteral) return literal!;
        if (!hasReference)
        {
            throw new ClientSecretReferenceException("credential_not_configured", "No client secret is configured for this connection.");
        }

        var value = reference!.Trim();
        var separator = value.IndexOf(':');
        var scheme = separator > 0 ? value[..separator] : string.Empty;
        var target = separator > 0 ? value[(separator + 1)..] : string.Empty;
        return scheme.ToLowerInvariant() switch
        {
            "env" => FromEnvironment(target),
            "file" => FromFile(target),
            _ => throw new ClientSecretReferenceException("secret_store_not_supported",
                "The client secret reference names a secret store this build does not support. Use an env: or file: reference, or a literal client secret."),
        };
    }

    private static string FromEnvironment(string name)
    {
        if (!IsValidVariableName(name))
        {
            throw new ClientSecretReferenceException("secret_reference_invalid", "The env: client secret reference is not a valid environment variable name.");
        }
        var value = Environment.GetEnvironmentVariable(name)?.Trim();
        if (string.IsNullOrEmpty(value))
        {
            throw new ClientSecretReferenceException("secret_reference_unavailable", "The environment variable named by the client secret reference is not set.");
        }
        return value;
    }

    private static string FromFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
        {
            throw new ClientSecretReferenceException("secret_reference_invalid", "The file: client secret reference must name an absolute path.");
        }
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
            {
                throw new ClientSecretReferenceException("secret_reference_unavailable", "The file named by the client secret reference does not exist.");
            }
            if (info.Length > MaxFileBytes)
            {
                throw new ClientSecretReferenceException("secret_reference_invalid", "The file named by the client secret reference is larger than a client secret can be.");
            }
            var value = Encoding.UTF8.GetString(File.ReadAllBytes(path)).Trim();
            if (value.Length == 0)
            {
                throw new ClientSecretReferenceException("secret_reference_unavailable", "The file named by the client secret reference is empty.");
            }
            return value;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new ClientSecretReferenceException("secret_reference_unavailable", "The file named by the client secret reference could not be read.");
        }
    }

    private static bool IsValidVariableName(string name)
    {
        if (name.Length is 0 or > MaxVariableNameLength) return false;
        if (!(char.IsAsciiLetter(name[0]) || name[0] == '_')) return false;
        return name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');
    }
}
