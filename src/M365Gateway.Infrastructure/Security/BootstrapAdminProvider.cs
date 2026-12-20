using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using M365Gateway.Infrastructure.Configuration;

namespace M365Gateway.Infrastructure.Security;

/// <summary>
/// Resolves the optional bootstrap administrator credential. Disabled unless
/// Gateway:Admin:AllowBootstrapKey is true, in every environment. When enabled, a generated local key
/// is written only in Development/LocalDeveloper outside Production. Production requires an explicit
/// high-entropy environment secret plus AllowBootstrapKey=true; no fallback key is generated.
/// </summary>
public sealed class BootstrapAdminProvider
{
    private volatile string? _keyHash;
    public bool Enabled => _keyHash is not null;
    public bool RetiredByEntraAdmin { get; private set; }
    public string Source { get; private set; } = "disabled";

    public void Initialize(IHostEnvironment environment, IOptions<GatewaySettings> options)
    {
        var settings = options.Value;
        var configured = settings.Admin.BootstrapKey;

        if (!string.IsNullOrWhiteSpace(configured))
        {
            // GatewayConfigurationValidator refuses these at startup; this guards direct callers.
            if (!AgentKeyService.IsPlausibleAdminKey(configured))
            {
                throw new InvalidOperationException(
                    "Gateway:Admin:BootstrapKey is invalid. Use the 'm365adm_' prefix followed by at least 32 high-entropy characters.");
            }
            if (!settings.Admin.AllowBootstrapKey)
            {
                throw new InvalidOperationException(
                    "Gateway:Admin:BootstrapKey is set but Gateway:Admin:AllowBootstrapKey is false. Enable it explicitly or remove the key.");
            }
            _keyHash = AgentKeyService.HashKey(configured);
            Source = "configured-secret";
            return;
        }

        if (!settings.Admin.AllowBootstrapKey)
        {
            _keyHash = null;
            Source = "disabled";
            return;
        }

        var localMode = !environment.IsProduction() &&
                        (environment.IsDevelopment() || string.Equals(settings.DeploymentMode, "LocalDeveloper", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(settings.DeploymentMode, "Demo", StringComparison.OrdinalIgnoreCase));
        if (!localMode)
        {
            _keyHash = null;
            Source = "disabled";
            return;
        }

        var dataDirectory = settings.DataDirectory;
        Directory.CreateDirectory(dataDirectory);
        TryRestrictDirectory(dataDirectory);
        var path = Path.Combine(dataDirectory, "dev-admin-key");
        string rawKey;
        if (File.Exists(path))
        {
            rawKey = File.ReadAllText(path).Trim();
            if (!AgentKeyService.IsPlausibleAdminKey(rawKey))
            {
                throw new InvalidOperationException("The local development admin key file is malformed. Remove it to generate a new key.");
            }
            Source = "local-development-file";
        }
        else
        {
            rawKey = AgentKeyService.GenerateAdminKey();
            File.WriteAllText(path, rawKey + Environment.NewLine);
            TryRestrictFile(path);
            Source = "local-development-file-generated";
        }
        _keyHash = AgentKeyService.HashKey(rawKey);
    }

    public bool Verify(string? rawKey)
    {
        var hash = _keyHash;
        return hash is not null &&
               AgentKeyService.IsPlausibleAdminKey(rawKey) &&
               AgentKeyService.VerifyHash(rawKey!, hash);
    }

    /// <summary>Retires the bootstrap key once an Entra administrator authenticates (AGW-SEC-002).</summary>
    public void RetireOnEntraAdmin()
    {
        if (_keyHash is null) return;
        _keyHash = null;
        RetiredByEntraAdmin = true;
        Source = "retired-by-entra-admin";
    }

    private static void TryRestrictDirectory(string path)
    {
        if (OperatingSystem.IsWindows()) return;
        try { File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException) { }
    }

    private static void TryRestrictFile(string path)
    {
        if (OperatingSystem.IsWindows()) return;
        try { File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException) { }
    }
}
