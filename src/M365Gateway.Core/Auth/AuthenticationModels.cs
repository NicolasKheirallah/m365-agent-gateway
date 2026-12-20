using System.Text.Json.Serialization;

namespace M365Gateway.Core.Auth;

public enum AuthenticationMode
{
    MockDelegated,
    OnBehalfOf,
    Delegated,
    Application,
    WorkIqDelegated,
}

public enum CredentialKind
{
    AgentApiKey,
    AdminBootstrapKey,
    EntraUserToken,
    EntraAdminToken,
    EntraAuditorToken,
    EntraApproverToken,
    DelegatedSession,
    EntraOperatorToken,
    /// <summary>A per-request private_key_jwt assertion signed by a registered agent key (AGW-AUTH-006).</summary>
    AgentAssertion,
}

/// <summary>How an agent proves its identity to the gateway (AGW-AUTH-006). Stored as these exact strings.</summary>
public static class AgentAuthMethods
{
    /// <summary>The existing hashed local API key. The default for every agent.</summary>
    public const string Key = "key";
    /// <summary>A signed assertion checked against the agent's registered public keys. Opt-in per agent.</summary>
    public const string PrivateKeyJwt = "private_key_jwt";
}

public static class GatewayRoles
{
    public const string Administrator = "Gateway.Administrator";
    public const string Auditor = "Gateway.Auditor";
    public const string Approver = "Gateway.Approver";
    public const string Operator = "Gateway.Operator";
    public const string Agent = "Gateway.Agent";
}

public static class GatewayScopes
{
    public const string AccessAsUser = "access_as_user";
}

public static class GatewayPrincipalContext
{
    public const string ItemKey = "M365Gateway.VerifiedPrincipal";
}

/// <summary>
/// Verified caller identity produced only by trusted transport authentication.
/// Raw Microsoft tokens are intentionally excluded from logs and string representations.
/// </summary>
public sealed class GatewayPrincipal
{
    public required CredentialKind CredentialKind { get; init; }
    public string? AgentId { get; init; }
    public string? AdminId { get; init; }
    public string? TenantId { get; init; }
    public string? UserObjectId { get; init; }
    public string? UserDisplayName { get; init; }
    public string? UserPrincipalName { get; init; }
    public string? ClientAppId { get; init; }
    public AuthenticationMode? AuthenticationMode { get; init; }
    public IReadOnlySet<string> Scopes { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    public IReadOnlySet<string> Roles { get; init; } = new HashSet<string>(StringComparer.Ordinal);
    public string? SessionId { get; init; }
    public string? TokenId { get; init; }
    public string? CredentialId { get; init; }

    /// <summary>
    /// Entra group object IDs from the validated user token (AGW-POL-008). Null when the token did not carry them
    /// (missing claim or overage) or the caller is not a user token. Never read from Graph.
    /// </summary>
    public IReadOnlyCollection<string>? UserGroups { get; init; }

    /// <summary>
    /// The validated incoming user assertion, held only for a server-side OBO exchange.
    /// Never serialize, log, or return this value.
    /// </summary>
    [JsonIgnore]
    public string? IncomingUserAssertion { get; init; }

    public bool IsAdministrator => Roles.Contains(GatewayRoles.Administrator);
    public bool IsAuditor => Roles.Contains(GatewayRoles.Auditor);
    public bool IsApprover => Roles.Contains(GatewayRoles.Approver);
    public bool IsOperator => Roles.Contains(GatewayRoles.Operator);

    public bool IsAgent => !string.IsNullOrWhiteSpace(AgentId) && !IsAdministrator;

    public override string ToString() =>
        $"GatewayPrincipal(kind={CredentialKind}, agent={AgentId ?? "-"}, admin={AdminId ?? "-"}, tenant={TenantId ?? "-"}, user={UserObjectId ?? "-"})";
}
