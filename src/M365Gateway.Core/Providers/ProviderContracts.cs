using System.Text.Json;
using M365Gateway.Core.Identity;

namespace M365Gateway.Core.Providers;

/// <summary>
/// Short-lived downstream credential. It exists only in server memory for the provider call
/// and must never be returned to an agent, serialized, or logged.
/// </summary>
public sealed class DownstreamCredential
{
    public required string AccessToken { get; init; }
    public required DateTimeOffset ExpiresOn { get; init; }
    public string TokenType { get; init; } = "Bearer";
    public IReadOnlySet<string> GrantedScopes { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    public IReadOnlySet<string> GrantedRoles { get; init; } = new HashSet<string>(StringComparer.Ordinal);
    public bool IsSynthetic { get; init; }

    public override string ToString() =>
        $"DownstreamCredential(expires={ExpiresOn:O}, synthetic={IsSynthetic})";
}

public sealed record ProviderResult(
    JsonElement Data,
    string DataSource,
    bool IsSynthetic,
    string? ExternalId = null,
    ProviderCallTrace? CallTrace = null);

/// <summary>
/// Support identifiers for one provider exchange. Holds no tokens, headers or response content.
/// <see cref="RequestId"/> is the upstream request-id; <see cref="ClientRequestId"/> is the
/// client-request-id the gateway sent, which the upstream echoes in its own logs.
/// </summary>
public sealed record ProviderCallTrace(string? RequestId, string? ClientRequestId, int Attempts);

public enum ProviderHealthStatus
{
    Healthy,
    Degraded,
    Unconfigured,
    Unverified,
    Unhealthy,
}

public sealed record ProviderHealth(
    ProviderHealthStatus Status,
    string Summary,
    DateTimeOffset CheckedAt,
    bool LiveVerified);

public interface IMicrosoft365Provider
{
    string ProviderId { get; }
    string DataSource { get; }
    bool IsSynthetic { get; }

    Task<ProviderResult> ExecuteAsync(
        IdentityContext identity,
        JsonElement arguments,
        DownstreamCredential? credential,
        CancellationToken cancellationToken);

    Task<ProviderHealth> CheckHealthAsync(string tenantId, CancellationToken cancellationToken);
}

public interface IProviderRegistry
{
    IMicrosoft365Provider? Resolve(string providerId);
    IReadOnlyCollection<IMicrosoft365Provider> All { get; }
}

public sealed class ProviderException : Exception
{
    public ProviderException(string code, string safeMessage, bool transient = false)
        : base(safeMessage)
    {
        Code = code;
        SafeMessage = safeMessage;
        Transient = transient;
    }

    public string Code { get; }
    public string SafeMessage { get; }
    public bool Transient { get; }

    /// <summary>Seconds the upstream asked the caller to wait (Retry-After), when it sent one.</summary>
    public int? RetryAfterSeconds { get; init; }

    public ProviderCallTrace? CallTrace { get; init; }
}
