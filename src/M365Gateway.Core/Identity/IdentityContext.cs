using M365Gateway.Core.Auth;

namespace M365Gateway.Core.Identity;

/// <summary>
/// Fully resolved, server-verified context for a single tool invocation.
/// No field is accepted from model output or unchecked client metadata.
/// </summary>
public sealed record IdentityContext
{
    public required string RequestId { get; init; }
    public required string AgentId { get; init; }
    public required string ConnectionId { get; init; }
    public required string TenantId { get; init; }
    public required string UserObjectId { get; init; }
    public string? UserPrincipalName { get; init; }
    public required string ClientAppId { get; init; }
    public required AuthenticationMode AuthenticationMode { get; init; }
    public required string DownstreamResource { get; init; }
    public string? DownstreamBaseUrl { get; init; }
    public required IReadOnlySet<string> GrantedPermissions { get; init; }
    public required string Operation { get; init; }
    public string? SessionId { get; init; }
    public string? ResourceId { get; init; }

    public override string ToString() =>
        $"IdentityContext(agent={AgentId}, tenant={TenantId}, user={UserObjectId}, mode={AuthenticationMode}, operation={Operation})";
}
