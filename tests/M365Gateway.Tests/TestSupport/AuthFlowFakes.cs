using System.Text.Json;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Identity;
using M365Gateway.Core.Providers;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Security;

namespace M365Gateway.Tests.TestSupport;

public sealed class RecordingOnBehalfOfTokenProvider : IOnBehalfOfTokenProvider
{
    public int Calls { get; private set; }
    public string? LastAssertion { get; private set; }
    public string? LastConnectionId { get; private set; }
    public IReadOnlyList<string> LastPermissions { get; private set; } = [];
    public Func<string, string, IReadOnlyList<string>, TokenAcquisitionResult>? Responder { get; set; }

    public Task<TokenAcquisitionResult> ExchangeAsync(string connectionId, string incomingUserAssertion, IReadOnlyList<string> graphPermissions, CancellationToken cancellationToken)
    {
        Calls++;
        LastAssertion = incomingUserAssertion;
        LastConnectionId = connectionId;
        LastPermissions = graphPermissions;
        if (Responder is not null) return Task.FromResult(Responder(connectionId, incomingUserAssertion, graphPermissions));
        return Task.FromResult(Success(graphPermissions));
    }

    public static TokenAcquisitionResult Success(IReadOnlyList<string> permissions) => new(true, new DownstreamCredential
    {
        AccessToken = "obo-fixture-access-token-never-returned",
        ExpiresOn = DateTimeOffset.UtcNow.AddMinutes(20),
        GrantedScopes = permissions.ToHashSet(StringComparer.OrdinalIgnoreCase),
        GrantedRoles = new HashSet<string>(StringComparer.Ordinal),
        IsSynthetic = false,
    }, string.Empty, string.Empty);

    public static TokenAcquisitionResult Fail(string code, string message) => new(false, null, code, message);
}

public sealed class RecordingApplicationTokenProvider : IApplicationTokenProvider
{
    public int Calls { get; private set; }
    public string? LastConnectionId { get; private set; }
    public IReadOnlyList<string> LastPermissions { get; private set; } = [];
    public Func<string, IReadOnlyList<string>, TokenAcquisitionResult>? Responder { get; set; }

    public Task<TokenAcquisitionResult> AcquireAsync(string connectionId, IReadOnlyList<string> graphPermissions, CancellationToken cancellationToken)
    {
        Calls++;
        LastConnectionId = connectionId;
        LastPermissions = graphPermissions;
        if (Responder is not null) return Task.FromResult(Responder(connectionId, graphPermissions));
        return Task.FromResult(Success(graphPermissions));
    }

    public static TokenAcquisitionResult Success(IReadOnlyList<string> permissions) => new(true, new DownstreamCredential
    {
        AccessToken = "app-fixture-access-token-never-returned",
        ExpiresOn = DateTimeOffset.UtcNow.AddMinutes(20),
        GrantedScopes = new HashSet<string>(StringComparer.OrdinalIgnoreCase),
        GrantedRoles = permissions.ToHashSet(StringComparer.OrdinalIgnoreCase),
        IsSynthetic = false,
    }, string.Empty, string.Empty);

    public static TokenAcquisitionResult Fail(string code, string message) => new(false, null, code, message);
}

/// <summary>
/// Offline OAuth double for Mode A. It never contacts Microsoft Entra and records only
/// non-credential call metadata needed to verify PKCE, scope, cache, and session behavior.
/// </summary>
public sealed class RecordingDelegatedOAuthClient(TimeProvider timeProvider) : IDelegatedOAuthClient
{
    public const string DefaultUserId = "dddddddd-dddd-4ddd-8ddd-dddddddddddd";
    public const string FixtureProtectedCache = "fixture-protected-cache-never-returned";
    public const string FixtureRotatedCache = "fixture-rotated-protected-cache-never-returned";
    public const string FixtureAccessToken = "delegated-fixture-access-token-never-returned";

    public int ExchangeCalls { get; private set; }
    public int SilentCalls { get; private set; }
    public string? LastState { get; private set; }
    public string? LastCodeChallenge { get; private set; }
    public string? LastCodeChallengeMethod { get; private set; }
    public string? LastRedirectUri { get; private set; }
    public string? LastBuiltUrl { get; private set; }
    public string? LastCode { get; private set; }
    public string? LastCodeVerifier { get; private set; }
    public IReadOnlyList<string> LastExchangePermissions { get; private set; } = [];
    public string? LastSilentCache { get; private set; }
    public string? LastSilentAccountId { get; private set; }
    public IReadOnlyList<string> LastSilentPermissions { get; private set; } = [];
    public Func<ConnectionEntity, IReadOnlyList<string>, DelegatedExchangeResult>? ExchangeResponder { get; set; }
    public Func<ConnectionEntity, string, string, IReadOnlyList<string>, DelegatedSilentTokenResult>? SilentResponder { get; set; }

    public string BuildAuthorizationUrl(
        ConnectionEntity connection,
        IReadOnlyList<string> graphPermissions,
        string state,
        string codeChallenge,
        string redirectUri)
    {
        LastState = state;
        LastCodeChallenge = codeChallenge;
        LastRedirectUri = redirectUri;
        LastExchangePermissions = graphPermissions;
        LastBuiltUrl = MsalDelegatedOAuthClient.BuildAuthorizationUrl(
            "https://login.microsoftonline.com", connection, graphPermissions, state, codeChallenge, redirectUri);
        return LastBuiltUrl;
    }

    public Task<DelegatedExchangeResult> ExchangeAuthorizationCodeAsync(
        ConnectionEntity connection,
        IReadOnlyList<string> graphPermissions,
        string code,
        string codeVerifier,
        string redirectUri,
        CancellationToken cancellationToken)
    {
        ExchangeCalls++;
        LastCode = code;
        LastCodeVerifier = codeVerifier;
        LastRedirectUri = redirectUri;
        LastExchangePermissions = graphPermissions;
        var result = ExchangeResponder?.Invoke(connection, graphPermissions) ?? SuccessExchange(connection, graphPermissions);
        return Task.FromResult(result);
    }

    public Task<DelegatedSilentTokenResult> AcquireTokenSilentlyAsync(
        ConnectionEntity connection,
        string protectedTokenCache,
        string accountId,
        IReadOnlyList<string> graphPermissions,
        CancellationToken cancellationToken)
    {
        SilentCalls++;
        LastSilentCache = protectedTokenCache;
        LastSilentAccountId = accountId;
        LastSilentPermissions = graphPermissions;
        var result = SilentResponder?.Invoke(connection, protectedTokenCache, accountId, graphPermissions) ?? SuccessSilent(graphPermissions);
        return Task.FromResult(result);
    }

    public DelegatedExchangeResult SuccessExchange(ConnectionEntity connection, IReadOnlyList<string> permissions) =>
        new()
        {
            Success = true,
            ProtectedTokenCache = FixtureProtectedCache,
            AccountId = "fixture-delegated-account.tenant",
            ObjectId = DefaultUserId,
            TenantId = connection.TenantId,
            UserPrincipalName = "delegated.user@contoso.example",
            DisplayName = "Delegated Fixture User",
            GrantedScopes = permissions.ToHashSet(StringComparer.OrdinalIgnoreCase),
        };

    public DelegatedSilentTokenResult SuccessSilent(IReadOnlyList<string> permissions) =>
        new()
        {
            Success = true,
            AccessToken = FixtureAccessToken,
            ExpiresOn = timeProvider.GetUtcNow().AddMinutes(20),
            GrantedScopes = permissions.ToHashSet(StringComparer.OrdinalIgnoreCase),
            ProtectedTokenCache = FixtureRotatedCache,
            ObjectId = DefaultUserId,
        };
}

public sealed class FixtureGraphProvider : IMicrosoft365Provider
{
    public string ProviderId => "graph";
    public string DataSource => "microsoft-graph-fixture";
    public bool IsSynthetic => false;
    public int Calls { get; private set; }
    public IdentityContext? LastIdentity { get; private set; }
    public DownstreamCredential? LastCredential { get; private set; }
    public string? LastOperation { get; private set; }
    public bool ReturnInvalidWriteOutput { get; set; }
    public Func<CancellationToken, Task>? BeforeExecute { get; set; }

    public async Task<ProviderResult> ExecuteAsync(IdentityContext identity, JsonElement arguments, DownstreamCredential? credential, CancellationToken cancellationToken)
    {
        Calls++;
        LastIdentity = identity;
        LastCredential = credential;
        LastOperation = identity.Operation;
        if (BeforeExecute is not null) await BeforeExecute(cancellationToken);
        JsonElement data;
        if (identity.Operation == "m365_user_profile")
        {
            data = JsonSerializer.SerializeToElement(new
            {
                id = identity.UserObjectId,
                displayName = "OBO Fixture User",
                userPrincipalName = identity.UserPrincipalName ?? "fixture@contoso.example",
                mail = identity.UserPrincipalName ?? "fixture@contoso.example",
                jobTitle = "Fixture",
                officeLocation = "Test",
                tenantId = identity.TenantId,
            });
        }
        else if (identity.Operation == "m365_list_sites")
        {
            data = JsonSerializer.SerializeToElement(new
            {
                query = arguments.TryGetProperty("query", out var q) ? q.GetString() : null,
                count = 1,
                sites = new[]
                {
                    new
                    {
                        id = "site-fixture-1",
                        name = "fixture",
                        displayName = "Fixture Site",
                        webUrl = "https://fixture.example/sites/fixture",
                        description = "Fixture site returned by offline provider double.",
                    },
                },
            });
        }
        else if (identity.Operation == "m365_get_site")
        {
            data = JsonSerializer.SerializeToElement(new
            {
                id = arguments.TryGetProperty("site_id", out var siteId) ? siteId.GetString() : null,
                name = "fixture",
                displayName = "Fixture Site",
                webUrl = "https://contoso.example/sites/fixture",
            });
        }
        else if (identity.Operation == "m365_send_email" && ReturnInvalidWriteOutput)
        {
            // Deliberately violates the reviewed Mail.Send output contract after a write was accepted.
            data = JsonSerializer.SerializeToElement(new { accepted = true, unexpected = "unvalidated" });
        }
        else if (identity.Operation == "m365_send_email")
        {
            data = JsonSerializer.SerializeToElement(new
            {
                accepted = true,
                messageId = "fixture-message-1",
                submittedAt = "2026-12-18T21:00:00Z",
            });
        }
        else
        {
            throw new ProviderException("fixture_unsupported", "The fixture provider does not implement this operation.");
        }
        return new ProviderResult(data, DataSource, IsSynthetic: false);
    }

    public Task<ProviderHealth> CheckHealthAsync(string tenantId, CancellationToken cancellationToken) =>
        Task.FromResult(new ProviderHealth(ProviderHealthStatus.Unverified, "Fixture only.", DateTimeOffset.UtcNow, LiveVerified: false));
}

public sealed class FixtureProviderRegistry(FixtureGraphProvider graph) : IProviderRegistry
{
    public IMicrosoft365Provider? Resolve(string providerId) => providerId == "graph" ? graph : null;
    public IReadOnlyCollection<IMicrosoft365Provider> All => [graph];
}
