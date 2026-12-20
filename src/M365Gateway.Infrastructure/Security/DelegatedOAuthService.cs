using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using M365Gateway.Core.Auth;
using M365Gateway.Core.Policy;
using M365Gateway.Core.Tools;
using M365Gateway.Infrastructure.Audit;
using M365Gateway.Infrastructure.Configuration;
using M365Gateway.Infrastructure.Data;
using M365Gateway.Infrastructure.Policy;
using M365Gateway.Infrastructure.Tools;

namespace M365Gateway.Infrastructure.Security;

public sealed record DelegatedAuthorizeStartResult(
    bool Success,
    string? AuthorizationUrl,
    string? ErrorCode,
    string? SafeMessage);

public sealed record DelegatedSessionIssuedResult(
    bool Success,
    string? GatewayToken,
    DelegatedSessionEntity? Session,
    string? ErrorCode,
    string? SafeMessage);

public sealed record DelegatedSessionOperationResult(
    bool Success,
    string? ErrorCode,
    string? SafeMessage,
    DelegatedSessionEntity? Session);

public sealed record DelegatedSessionView(
    string Id,
    string AgentId,
    string? AgentName,
    string ConnectionId,
    string? ConnectionName,
    string TenantId,
    string UserObjectId,
    string? UserPrincipalName,
    string? DisplayName,
    string ClientAppId,
    IReadOnlyList<string> Scopes,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? LastRefreshedAt,
    DateTimeOffset? RevokedAt,
    string? RevokedBy,
    string? RevokeReason,
    string Status);

/// <summary>
/// Mode A interactive delegated OAuth orchestrator. The gateway is a confidential OAuth client
/// using authorization code + PKCE against the connection's Entra tenant. It never returns an
/// upstream Microsoft token: only a gateway-issued opaque session credential (shown once) is
/// returned, while the MSAL user cache is Data-Protection encrypted at rest.
/// </summary>
public sealed class DelegatedOAuthService(
    GatewayDbContext db,
    IOptions<GatewaySettings> options,
    IHostEnvironment environment,
    TimeProvider timeProvider,
    IPayloadProtector protector,
    IDelegatedOAuthClient oauthClient,
    IAuditService audit,
    PolicyDocumentCache policyDocuments,
    ILogger<DelegatedOAuthService> logger)
{
    internal const string VerifierPurpose = "delegated-pkce-verifier-v1";
    private const int MaxSafeMessageLength = 300;

    public async Task<DelegatedAuthorizeStartResult> StartAsync(string? agentId, CancellationToken cancellationToken)
    {
        if (!TryGetConfiguration(out var config, out var configError, out var configMessage))
        {
            return StartFail(configError, configMessage);
        }
        if (string.IsNullOrWhiteSpace(agentId) || agentId.Length > 64)
        {
            return StartFail("delegated_agent_unavailable", "No active delegated agent is available for this sign-in.");
        }

        var binding = await ResolveBindingAsync(agentId, cancellationToken);
        if (!binding.Success)
        {
            return StartFail(binding.ErrorCode, binding.SafeMessage);
        }
        var agent = binding.Agent!;
        var connection = binding.Connection!;
        var permissions = binding.Permissions!;
        if (options.Value.DelegatedOAuth.RequireAgentUserAssignment && !AgentUserAssignments.HasAssignments(agent.AllowedUserObjectIdsJson))
        {
            // Same generic answer as an unknown agent: the anonymous start page must not reveal assignment state.
            return StartFail("delegated_agent_unavailable", "No active delegated agent is available for this sign-in.");
        }

        var state = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        var verifier = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
        var challenge = Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var now = timeProvider.GetUtcNow();
        if (permissions.Count > 50 || permissions.Sum(p => p.Length + 1) > 2048)
        {
            return StartFail("delegated_scopes_too_broad", "The agent requires too many delegated permissions for one interactive sign-in.");
        }
        try
        {
            // Housekeeping only: bounded stale rows for expired/abandoned login attempts.
            await db.DelegatedOAuthRequests
                .Where(r => r.ExpiresAt < now.AddHours(-24))
                .ExecuteDeleteAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Could not prune stale delegated authorization requests ({ErrorType}).", ex.GetType().Name);
        }
        var request = new DelegatedOAuthRequestEntity
        {
            Id = HashState(state),
            AgentId = agent.Id,
            ConnectionId = connection.Id,
            TenantId = connection.TenantId,
            RequestedPermissionsJson = JsonSerializer.Serialize(permissions),
            ProtectedPkceVerifier = protector.Protect(verifier, VerifierPurpose),
            CreatedAt = now,
            ExpiresAt = now.AddMinutes(config!.AuthorizationRequestTtlMinutes),
        };

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            // Audit first: never hold the SQLite write lock while waiting for the audit gate.
            await audit.AppendAsync(new AuditDraft
            {
                EventType = "delegated.authorization_requested",
                ActorType = "Agent",
                ActorId = agent.Id,
                AgentId = agent.Id,
                TenantId = connection.TenantId,
                CorrelationId = CorrelationFor(request.Id),
                AuthenticationMode = "delegated",
                ReasonCode = "delegated_oauth_started",
                Outcome = "pending",
                ErrorCategory = "delegated_oauth",
                Metadata = new Dictionary<string, string>
                {
                    ["connectionId"] = connection.Id,
                    ["clientAppId"] = connection.ClientId,
                    ["requestedPermissionCount"] = permissions.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
                },
            }, cancellationToken);
            db.DelegatedOAuthRequests.Add(request);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Could not persist delegated authorization request for agent {AgentId} ({ErrorType}).", agent.Id, ex.GetType().Name);
            return StartFail("delegated_oauth_unavailable", "Delegated sign-in could not be started. Try again later.");
        }

        string authorizationUrl;
        try
        {
            authorizationUrl = oauthClient.BuildAuthorizationUrl(connection, permissions, state, challenge, config.RedirectUri);
            if (!Uri.TryCreate(authorizationUrl, UriKind.Absolute, out var authorizeUri) ||
                !(authorizeUri.Scheme == Uri.UriSchemeHttps || (authorizeUri.Scheme == Uri.UriSchemeHttp && IsLoopback(authorizeUri))))
            {
                return StartFail("delegated_oauth_not_configured", "Delegated sign-in authorization endpoint is not configured safely.");
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning("Delegated authorization URL generation failed ({ErrorType}).", ex.GetType().Name);
            return StartFail("delegated_oauth_not_configured", "Delegated sign-in authorization endpoint is not configured safely.");
        }

        return new DelegatedAuthorizeStartResult(true, authorizationUrl, null, null);
    }

    public async Task<DelegatedSessionIssuedResult> CompleteAsync(
        string? state,
        string? code,
        string? error,
        CancellationToken cancellationToken)
    {
        if (!TryGetConfiguration(out var config, out var configError, out var configMessage))
        {
            return IssuedFail(configError, configMessage);
        }
        if (!IsPlausibleState(state))
        {
            await AuditUnknownCallbackFailureAsync("invalid_or_expired_state", cancellationToken);
            return IssuedFail("invalid_or_expired_state", "The delegated sign-in request is invalid or has expired. Start a new sign-in.");
        }

        var requestId = HashState(state!);
        var request = await db.DelegatedOAuthRequests.AsNoTracking()
            .FirstOrDefaultAsync(r => r.Id == requestId, cancellationToken);
        if (request is null)
        {
            await AuditUnknownCallbackFailureAsync("invalid_or_expired_state", cancellationToken);
            return IssuedFail("invalid_or_expired_state", "The delegated sign-in request is invalid or has expired. Start a new sign-in.");
        }

        var now = timeProvider.GetUtcNow();
        // State is one-time even on denial or exchange failure: an attacker who observes a callback
        // cannot replay the same state/code pair to obtain another gateway session.
        var consumed = await db.DelegatedOAuthRequests
            .Where(r => r.Id == requestId && r.ConsumedAt == null && r.ExpiresAt > now)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(r => r.ConsumedAt, now)
                .SetProperty(r => r.ProtectedPkceVerifier, string.Empty), cancellationToken);
        if (consumed != 1)
        {
            await AuditFailureAsync(request, "state_replayed_or_expired", cancellationToken);
            return IssuedFail("invalid_or_expired_state", "The delegated sign-in request is invalid or has expired. Start a new sign-in.");
        }

        if (!string.IsNullOrWhiteSpace(error))
        {
            await AuditFailureAsync(request, "authorization_denied", cancellationToken);
            return IssuedFail("authorization_denied", "Microsoft Entra sign-in was cancelled or denied. No delegated session was issued.");
        }
        if (string.IsNullOrWhiteSpace(code) || code.Length > 4096 || code.Any(char.IsControl))
        {
            await AuditFailureAsync(request, "authorization_code_missing", cancellationToken);
            return IssuedFail("authorization_code_missing", "Microsoft Entra did not return an authorization code. Start a new sign-in.");
        }

        var binding = await ResolveBindingAsync(request.AgentId, cancellationToken);
        if (!binding.Success || binding.Connection!.Id != request.ConnectionId ||
            !string.Equals(binding.Connection.TenantId, request.TenantId, StringComparison.Ordinal))
        {
            await AuditFailureAsync(request, "delegated_binding_changed", cancellationToken);
            return IssuedFail("delegated_agent_unavailable", "The delegated agent or connection is no longer available. No session was issued.");
        }

        IReadOnlyList<string> requestedPermissions;
        try
        {
            requestedPermissions = JsonSerializer.Deserialize<string[]>(request.RequestedPermissionsJson) ?? [];
        }
        catch (JsonException)
        {
            await AuditFailureAsync(request, "delegated_request_invalid", cancellationToken);
            return IssuedFail("delegated_request_invalid", "The delegated sign-in request is invalid. Start a new sign-in.");
        }
        var currentPermissions = binding.Permissions!;
        if (!requestedPermissions.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(currentPermissions))
        {
            await AuditFailureAsync(request, "delegated_permissions_changed", cancellationToken);
            return IssuedFail("delegated_permissions_changed", "Agent permissions changed during sign-in. Start a new delegated sign-in.");
        }

        string codeVerifier;
        try
        {
            codeVerifier = protector.Unprotect(request.ProtectedPkceVerifier, VerifierPurpose);
        }
        catch (CryptographicException)
        {
            logger.LogWarning("Delegated PKCE verifier could not be decrypted for request {RequestId}.", request.Id);
            await AuditFailureAsync(request, "delegated_request_invalid", cancellationToken);
            return IssuedFail("delegated_request_invalid", "The delegated sign-in request is invalid. Start a new sign-in.");
        }

        DelegatedExchangeResult exchanged;
        using var exchangeTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        exchangeTimeout.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            exchanged = await oauthClient.ExchangeAuthorizationCodeAsync(
                binding.Connection!, requestedPermissions, code!, codeVerifier, config!.RedirectUri, exchangeTimeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            exchanged = new DelegatedExchangeResult
            {
                Success = false,
                ErrorCode = "token_timeout",
                SafeMessage = "Microsoft Entra sign-in timed out. Start a new delegated sign-in.",
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Delegated authorization code exchange threw {ErrorType}.", ex.GetType().Name);
            exchanged = new DelegatedExchangeResult
            {
                Success = false,
                ErrorCode = "authorization_exchange_failed",
                SafeMessage = "Microsoft Entra did not accept the delegated authorization code exchange.",
            };
        }

        if (!exchanged.Success)
        {
            var failureCode = SanitizeErrorCode(exchanged.ErrorCode, "authorization_exchange_failed");
            await AuditFailureAsync(request, failureCode, cancellationToken);
            var safeMessage = string.IsNullOrWhiteSpace(exchanged.SafeMessage) || exchanged.SafeMessage.Length > MaxSafeMessageLength
                ? "Microsoft Entra did not accept the delegated authorization code exchange."
                : exchanged.SafeMessage;
            return IssuedFail(failureCode, safeMessage);
        }

        var expectedTenant = NormalizeGuid(binding.Connection.TenantId);
        var actualTenant = NormalizeGuid(exchanged.TenantId);
        var actualUser = NormalizeGuid(exchanged.ObjectId);
        var granted = exchanged.GrantedScopes ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (expectedTenant is null || actualTenant != expectedTenant || actualUser is null ||
            string.IsNullOrWhiteSpace(exchanged.AccountId) || exchanged.AccountId.Length > 256 ||
            string.IsNullOrWhiteSpace(exchanged.ProtectedTokenCache) || exchanged.ProtectedTokenCache.Length > 100_000)
        {
            await AuditFailureAsync(request, "delegated_identity_invalid", cancellationToken);
            return IssuedFail("delegated_identity_invalid", "Microsoft Entra returned an invalid delegated identity binding. No session was issued.");
        }
        var allowedUsers = (options.Value.DelegatedOAuth.AllowedUserObjectIds ?? [])
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(NormalizeGuid)
            .Where(id => id is not null)
            .ToArray();
        if (allowedUsers.Length > 0 && !allowedUsers.Contains(actualUser, StringComparer.OrdinalIgnoreCase))
        {
            await AuditFailureAsync(request, "delegated_user_not_allowed", cancellationToken);
            return IssuedFail("delegated_user_not_allowed", "This Microsoft Entra user is not allowed to start a delegated session through this gateway.");
        }
        if (!AgentUserAssignments.Permits(binding.Agent!.AllowedUserObjectIdsJson, actualUser,
                options.Value.DelegatedOAuth.RequireAgentUserAssignment))
        {
            await AuditFailureAsync(request, "user_not_assigned", cancellationToken);
            return IssuedFail("user_not_assigned", "This Microsoft Entra user is not assigned to this agent. No delegated session was issued.");
        }
        if (requestedPermissions.Any(p => !granted.Contains(p)))
        {
            await AuditFailureAsync(request, "delegated_consent_incomplete", cancellationToken);
            return IssuedFail("delegated_consent_incomplete", "Microsoft Entra did not grant all delegated permissions required by this agent. No session was issued.");
        }

        var token = DelegatedSessionTokens.GenerateToken();
        var session = new DelegatedSessionEntity
        {
            Id = DelegatedSessionTokens.GenerateSessionId(),
            TokenHash = DelegatedSessionTokens.HashToken(token),
            AgentId = binding.Agent!.Id,
            ConnectionId = binding.Connection.Id,
            TenantId = actualTenant,
            UserObjectId = actualUser,
            UserPrincipalName = Limit(FirstNonEmpty(exchanged.UserPrincipalName, "unknown"), 256),
            UserDisplayName = Limit(FirstNonEmpty(exchanged.DisplayName, "Delegated user"), 200),
            ClientAppId = binding.Connection.ClientId,
            MsalAccountId = exchanged.AccountId,
            ScopesJson = JsonSerializer.Serialize(requestedPermissions),
            ProtectedTokenCache = exchanged.ProtectedTokenCache,
            CreatedAt = now,
            ExpiresAt = now.AddMinutes(config!.SessionTtlMinutes),
        };

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            // Audit first: never hold the SQLite write lock while waiting for the audit gate.
            await audit.AppendAsync(new AuditDraft
            {
                EventType = "delegated.session_issued",
                ActorType = "User",
                ActorId = actualUser,
                AgentId = binding.Agent.Id,
                TenantId = actualTenant,
                UserObjectId = actualUser,
                CorrelationId = CorrelationFor(request.Id),
                AuthenticationMode = "delegated",
                ReasonCode = "delegated_session_issued",
                Outcome = "issued",
                ErrorCategory = "delegated_oauth",
                Metadata = new Dictionary<string, string>
                {
                    ["sessionId"] = session.Id,
                    ["connectionId"] = binding.Connection.Id,
                    ["clientAppId"] = binding.Connection.ClientId,
                },
            }, cancellationToken);
            db.DelegatedSessions.Add(session);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Could not persist delegated session for agent {AgentId} ({ErrorType}).", binding.Agent.Id, ex.GetType().Name);
            return IssuedFail("delegated_session_store_failed", "The delegated session could not be stored. No session was issued.");
        }

        return new DelegatedSessionIssuedResult(true, token, session, null, null);
    }

    public async Task<IReadOnlyList<DelegatedSessionView>> ListAsync(
        CancellationToken cancellationToken,
        string? status = null,
        string? agentId = null,
        int limit = 200,
        int offset = 0)
    {
        var now = timeProvider.GetUtcNow();
        var query = db.DelegatedSessions.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(agentId))
        {
            if (agentId.Length > 64) return [];
            query = query.Where(s => s.AgentId == agentId);
        }
        switch (status?.Trim().ToLowerInvariant())
        {
            case null or "" or "all":
                break;
            case "active":
                query = query.Where(s => s.RevokedAt == null && s.ExpiresAt > now);
                break;
            case "expired":
                query = query.Where(s => s.RevokedAt == null && s.ExpiresAt <= now);
                break;
            case "revoked":
                query = query.Where(s => s.RevokedAt != null);
                break;
            default:
                return [];
        }
        var sessions = await query
            .OrderByDescending(s => s.CreatedAt)
            .ThenByDescending(s => s.Id)
            .Skip(Math.Max(offset, 0))
            .Take(Math.Clamp(limit, 1, 200))
            .ToListAsync(cancellationToken);
        var agentIds = sessions.Select(s => s.AgentId).Distinct().ToArray();
        var connectionIds = sessions.Select(s => s.ConnectionId).Distinct().ToArray();
        var agents = await db.Agents.AsNoTracking().Where(a => agentIds.Contains(a.Id))
            .Select(a => new { a.Id, a.Name }).ToDictionaryAsync(a => a.Id, a => a.Name, cancellationToken);
        var connections = await db.Connections.AsNoTracking().Where(c => connectionIds.Contains(c.Id))
            .Select(c => new { c.Id, c.Name }).ToDictionaryAsync(c => c.Id, c => c.Name, cancellationToken);
        return sessions.Select(s => new DelegatedSessionView(
            s.Id,
            s.AgentId,
            agents.GetValueOrDefault(s.AgentId),
            s.ConnectionId,
            connections.GetValueOrDefault(s.ConnectionId),
            s.TenantId,
            s.UserObjectId,
            s.UserPrincipalName,
            s.UserDisplayName,
            s.ClientAppId,
            ParseScopes(s.ScopesJson),
            s.CreatedAt,
            s.ExpiresAt,
            s.LastRefreshedAt,
            s.RevokedAt,
            s.RevokedBy,
            s.RevokeReason,
            s.RevokedAt is not null ? "revoked" : s.ExpiresAt <= now ? "expired" : "active")).ToArray();
    }

    public async Task<DelegatedSessionOperationResult> RevokeAsync(
        string sessionId,
        string revokedBy,
        string? reason,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(sessionId) || sessionId.Length > 64)
        {
            return new DelegatedSessionOperationResult(false, "not_found", "Delegated session was not found.", null);
        }
        var now = timeProvider.GetUtcNow();
        var safeReason = Limit(string.IsNullOrWhiteSpace(reason) ? "Revoked by administrator." : reason.Trim(), 300);
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var summary = await db.DelegatedSessions.AsNoTracking()
                .FirstOrDefaultAsync(s => s.Id == sessionId, cancellationToken);
            if (summary is null)
            {
                await transaction.RollbackAsync(cancellationToken);
                return new DelegatedSessionOperationResult(false, "not_found", "Delegated session was not found.", null);
            }
            // Audit first: never hold the SQLite write lock while waiting for the audit gate.
            await audit.AppendAsync(new AuditDraft
            {
                EventType = "delegated.session_revoked",
                ActorType = "Administrator",
                ActorId = revokedBy,
                AgentId = summary.AgentId,
                TenantId = summary.TenantId,
                UserObjectId = summary.UserObjectId,
                CorrelationId = CorrelationFor($"session:{sessionId}"),
                AuthenticationMode = "delegated",
                ReasonCode = "admin_revoked_delegated_session",
                Outcome = "revoked",
                ErrorCategory = "delegated_session",
                Metadata = new Dictionary<string, string>
                {
                    ["sessionId"] = sessionId,
                    ["connectionId"] = summary.ConnectionId,
                },
            }, cancellationToken);
            var updated = await db.DelegatedSessions
                .Where(s => s.Id == sessionId && s.RevokedAt == null && s.ExpiresAt > now)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(s => s.RevokedAt, now)
                    .SetProperty(s => s.RevokedBy, revokedBy)
                    .SetProperty(s => s.RevokeReason, safeReason)
                    // Revocation discards the encrypted Microsoft refresh/access cache immediately;
                    // only redacted session metadata remains for lifecycle history/audit.
                    .SetProperty(s => s.ProtectedTokenCache, string.Empty)
                    .SetProperty(s => s.MsalAccountId, string.Empty), cancellationToken);
            if (updated != 1)
            {
                var existing = await db.DelegatedSessions.AsNoTracking().FirstOrDefaultAsync(s => s.Id == sessionId, cancellationToken);
                await transaction.RollbackAsync(cancellationToken);
                return existing is null
                    ? new DelegatedSessionOperationResult(false, "not_found", "Delegated session was not found.", null)
                    : new DelegatedSessionOperationResult(false, "session_not_active", "Only an active delegated session can be revoked.", existing);
            }
            await transaction.CommitAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Could not revoke delegated session {SessionId} ({ErrorType}).", sessionId, ex.GetType().Name);
            try { await transaction.RollbackAsync(CancellationToken.None); } catch { /* best effort */ }
            return new DelegatedSessionOperationResult(false, "revocation_failed", "The delegated session could not be revoked safely.", null);
        }
        var revoked = await db.DelegatedSessions.AsNoTracking().FirstAsync(s => s.Id == sessionId, cancellationToken);
        return new DelegatedSessionOperationResult(true, null, null, revoked);
    }

    public async Task<DelegatedSessionView?> GetViewAsync(string sessionId, CancellationToken cancellationToken)
    {
        var session = await db.DelegatedSessions.AsNoTracking().FirstOrDefaultAsync(s => s.Id == sessionId, cancellationToken);
        if (session is null) return null;
        var agentName = await db.Agents.AsNoTracking().Where(a => a.Id == session.AgentId)
            .Select(a => a.Name).FirstOrDefaultAsync(cancellationToken);
        var connectionName = await db.Connections.AsNoTracking().Where(c => c.Id == session.ConnectionId)
            .Select(c => c.Name).FirstOrDefaultAsync(cancellationToken);
        var now = timeProvider.GetUtcNow();
        return new DelegatedSessionView(
            session.Id,
            session.AgentId,
            agentName,
            session.ConnectionId,
            connectionName,
            session.TenantId,
            session.UserObjectId,
            session.UserPrincipalName,
            session.UserDisplayName,
            session.ClientAppId,
            ParseScopes(session.ScopesJson),
            session.CreatedAt,
            session.ExpiresAt,
            session.LastRefreshedAt,
            session.RevokedAt,
            session.RevokedBy,
            session.RevokeReason,
            session.RevokedAt is not null ? "revoked" : session.ExpiresAt <= now ? "expired" : "active");
    }

    /// <summary>
    /// Removes encrypted upstream token caches and account identifiers from expired sessions.
    /// Session metadata remains for lifecycle visibility/audit; credentials are never retained past expiry.
    /// </summary>
    public async Task<int> ScrubExpiredCredentialsAsync(CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        return await db.DelegatedSessions
            .Where(s => s.ExpiresAt <= now && (s.ProtectedTokenCache != "" || s.MsalAccountId != ""))
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(s => s.ProtectedTokenCache, string.Empty)
                .SetProperty(s => s.MsalAccountId, string.Empty), cancellationToken);
    }

    /// <summary>
    /// Clears encrypted PKCE verifiers from expired/abandoned authorization requests as soon as
    /// maintenance observes expiry. Non-secret request metadata remains for one-time state replay
    /// audit and is pruned after 24 hours when a later authorization request starts.
    /// </summary>
    public async Task<int> ScrubExpiredAuthorizationVerifiersAsync(CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        return await db.DelegatedOAuthRequests
            .Where(r => r.ExpiresAt <= now && r.ProtectedPkceVerifier != "")
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(r => r.ProtectedPkceVerifier, string.Empty), cancellationToken);
    }

    /// <summary>
    /// Bounded retention for non-secret authorization-request metadata after expiry. Runs from
    /// maintenance so a burst of abandoned sign-ins is pruned even if no new request starts.
    /// </summary>
    public async Task<int> PruneStaleAuthorizationRequestsAsync(CancellationToken cancellationToken)
    {
        var cutoff = timeProvider.GetUtcNow().AddHours(-24);
        return await db.DelegatedOAuthRequests
            .Where(r => r.ExpiresAt < cutoff)
            .ExecuteDeleteAsync(cancellationToken);
    }

    /// <summary>
    /// Computes the delegated scopes to request at Entra: only tools assigned to the agent that
    /// the active policy can allow in Delegated mode and that have a configured rate limit/category.
    /// User/resource/time constraints are evaluated at execution time later.
    /// </summary>
    public static IReadOnlyList<string> ComputeEffectivePermissions(
        AgentEntity agent,
        ConnectionEntity connection,
        PolicyDocument document)
    {
        var agentTools = ParseStringSet(agent.AllowedToolsJson);
        var agentTenants = ParseStringSet(agent.AllowedTenantsJson);
        if (!agentTenants.Contains(connection.TenantId)) return [];
        if (!(document.AllowedTenants ?? []).Contains(connection.TenantId)) return [];
        if (!(document.AllowedAuthModes ?? []).Contains(AuthenticationMode.Delegated)) return [];
        var allowedPatterns = document.AllowedTools ?? [];
        var deniedPatterns = document.DeniedTools ?? [];
        var permissions = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var tool in ToolCatalog.All)
        {
            if (!agentTools.Contains(tool.Name)) continue;
            if (!allowedPatterns.Any(p => PolicyToolPatterns.IsValidPattern(p) && PolicyToolPatterns.Matches(p, tool.Name))) continue;
            if (deniedPatterns.Any(p => PolicyToolPatterns.IsValidPattern(p) && PolicyToolPatterns.Matches(p, tool.Name))) continue;
            if (!tool.SupportedAuthenticationModes.Contains(AuthenticationMode.Delegated)) continue;
            var required = tool.RequiredDelegatedPermissions;
            if (required.Count == 0 || required.Any(p => string.IsNullOrWhiteSpace(p) || p.Length > 200)) continue;
            // A deny rule that matches this tool/mode/tenant and is unconstrained by user,
            // resource, or time applies to every possible request, so never request its scopes.
            var staticallyDenied = (document.Rules ?? []).Any(r =>
                r.Effect == RuleEffect.Deny &&
                ((r.Tools ?? []).Count == 0 || r.Tools!.Any(p => PolicyToolPatterns.IsValidPattern(p) && PolicyToolPatterns.Matches(p, tool.Name))) &&
                ((r.Operations ?? []).Count == 0 || r.Operations!.Contains(tool.Operation)) &&
                ((r.AuthModes ?? []).Count == 0 || r.AuthModes!.Contains(AuthenticationMode.Delegated)) &&
                ((r.RiskLevels ?? []).Count == 0 || r.RiskLevels!.Contains(tool.Risk)) &&
                ((r.DataSensitivities ?? []).Count == 0 || r.DataSensitivities!.Contains(tool.DataSensitivity)) &&
                ((r.Tenants ?? []).Count == 0 || r.Tenants!.Contains(connection.TenantId, StringComparer.Ordinal)) &&
                (r.Users ?? []).Count == 0 && (r.ResourcePrefixes ?? []).Count == 0 && (r.TimeWindowsUtc ?? []).Count == 0);
            if (staticallyDenied) continue;
            if (document.RateLimits is null || !document.RateLimits.TryGetValue(tool.RateLimitCategory, out var limit) || limit <= 0) continue;
            var hasPotentialAllowRule = (document.Rules ?? []).Any(r =>
                r.Effect == RuleEffect.Allow &&
                ((r.Tools ?? []).Count == 0 || r.Tools!.Any(p => PolicyToolPatterns.IsValidPattern(p) && PolicyToolPatterns.Matches(p, tool.Name))) &&
                ((r.Operations ?? []).Count == 0 || r.Operations!.Contains(tool.Operation)) &&
                ((r.AuthModes ?? []).Count == 0 || r.AuthModes!.Contains(AuthenticationMode.Delegated)) &&
                ((r.RiskLevels ?? []).Count == 0 || r.RiskLevels!.Contains(tool.Risk)) &&
                ((r.DataSensitivities ?? []).Count == 0 || r.DataSensitivities!.Contains(tool.DataSensitivity)) &&
                ((r.Tenants ?? []).Count == 0 || r.Tenants!.Contains(connection.TenantId, StringComparer.Ordinal)));
            if (!hasPotentialAllowRule) continue;
            foreach (var permission in required) permissions.Add(permission);
        }
        return permissions.ToArray();
    }

    private async Task<BindingResult> ResolveBindingAsync(string agentId, CancellationToken cancellationToken)
    {
        var agent = await db.Agents.AsNoTracking().FirstOrDefaultAsync(a => a.Id == agentId, cancellationToken);
        if (agent is null || agent.Status != AgentStatus.Active)
        {
            return BindingResult.Fail("delegated_agent_unavailable", "No active delegated agent is available for this sign-in.");
        }
        var connection = await db.Connections.AsNoTracking().FirstOrDefaultAsync(c => c.Id == agent.ConnectionId, cancellationToken);
        if (connection is null || connection.Status != ConnectionStatus.Active || connection.Provider != "graph" ||
            connection.AuthenticationMode != AuthenticationMode.Delegated)
        {
            return BindingResult.Fail("delegated_agent_unavailable", "No active delegated agent is available for this sign-in.");
        }
        var policy = await db.Policies.AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == agent.PolicyId && p.IsActive, cancellationToken);
        if (policy is null)
        {
            return BindingResult.Fail("delegated_agent_unavailable", "No active delegated agent is available for this sign-in.");
        }
        PolicyDocument document;
        try
        {
            document = policyDocuments.Get(policy.Id, policy.Version, policy.DocumentJson);
        }
        catch (JsonException)
        {
            return BindingResult.Fail("delegated_agent_unavailable", "No active delegated agent is available for this sign-in.");
        }
        var permissions = ComputeEffectivePermissions(agent, connection, document);
        if (permissions.Count == 0)
        {
            return BindingResult.Fail("no_delegated_permissions", "No delegated tools are currently permitted for this agent.");
        }
        return new BindingResult(true, agent, connection, permissions, null, null);
    }

    private bool TryGetConfiguration(
        out ValidatedConfiguration? configuration,
        out string errorCode,
        out string message)
    {
        configuration = null;
        var settings = options.Value.DelegatedOAuth;
        if (!PreviewFeatures.IsEnabled(options.Value, PreviewFeature.DelegatedOAuth))
        {
            errorCode = "delegated_oauth_not_enabled";
            message = "Interactive delegated sign-in is not enabled for this gateway.";
            return false;
        }
        var raw = settings.RedirectUri?.Trim() ?? string.Empty;
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri) ||
            !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Fragment) || !string.IsNullOrEmpty(uri.Query) ||
            (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && IsLoopback(uri) && environment.IsDevelopment())))
        {
            errorCode = "delegated_oauth_not_configured";
            message = "Interactive delegated sign-in is not configured with a safe callback URI.";
            return false;
        }
        if (settings.SessionTtlMinutes is < 5 or > 1440 || settings.AuthorizationRequestTtlMinutes is < 1 or > 30)
        {
            errorCode = "delegated_oauth_not_configured";
            message = "Interactive delegated sign-in timing configuration is outside allowed bounds.";
            return false;
        }
        configuration = new ValidatedConfiguration(
            raw,
            settings.SessionTtlMinutes,
            settings.AuthorizationRequestTtlMinutes);
        errorCode = string.Empty;
        message = string.Empty;
        return true;
    }

    private async Task AuditFailureAsync(DelegatedOAuthRequestEntity request, string errorCode, CancellationToken cancellationToken)
    {
        try
        {
            await audit.AppendAsync(new AuditDraft
            {
                EventType = "delegated.authorization_failed",
                ActorType = "Agent",
                ActorId = request.AgentId,
                AgentId = request.AgentId,
                TenantId = request.TenantId,
                CorrelationId = CorrelationFor(request.Id),
                AuthenticationMode = "delegated",
                ReasonCode = SanitizeErrorCode(errorCode, "authorization_failed"),
                Outcome = "failed",
                ErrorCategory = "delegated_oauth",
                Metadata = new Dictionary<string, string>
                {
                    ["connectionId"] = request.ConnectionId,
                },
            }, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Could not write delegated authorization failure audit ({ErrorType}).", ex.GetType().Name);
        }
    }

    private async Task AuditUnknownCallbackFailureAsync(string errorCode, CancellationToken cancellationToken)
    {
        try
        {
            await audit.AppendAsync(new AuditDraft
            {
                EventType = "delegated.authorization_failed",
                ActorType = "Unknown",
                ActorId = "unauthenticated",
                CorrelationId = "delegated-callback-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8)),
                AuthenticationMode = "delegated",
                ReasonCode = SanitizeErrorCode(errorCode, "authorization_failed"),
                Outcome = "failed",
                ErrorCategory = "delegated_oauth",
            }, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("Could not write unknown delegated callback audit ({ErrorType}).", ex.GetType().Name);
        }
    }

    private static string CorrelationFor(string value) =>
        "delegated-" + value[..Math.Min(16, value.Length)];

    private static bool IsPlausibleState(string? state) =>
        !string.IsNullOrWhiteSpace(state) && state.Length is >= 32 and <= 128 &&
        state.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    private static bool IsLoopback(Uri uri) =>
        uri.IsLoopback && uri.Host is "localhost" or "127.0.0.1" or "[::1]" or "::1";

    private static string HashState(string state) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(state)));

    private static HashSet<string> ParseStringSet(string? json)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(json)) return result;
        try
        {
            var values = JsonSerializer.Deserialize<string[]>(json);
            if (values is not null)
            {
                foreach (var value in values)
                {
                    if (!string.IsNullOrWhiteSpace(value)) result.Add(value);
                }
            }
        }
        catch (JsonException)
        {
            // Corrupt registry data yields an empty set (fail closed).
        }
        return result;
    }

    private static IReadOnlyList<string> ParseScopes(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<string[]>(json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static string? NormalizeGuid(string? value) =>
        Guid.TryParse(value, out var id) ? id.ToString() : null;

    private static string FirstNonEmpty(string? value, string fallback) =>
        string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();

    private static string Limit(string? value, int max)
    {
        var clean = new string((value ?? string.Empty).Where(c => !char.IsControl(c)).ToArray());
        return clean.Length <= max ? clean : clean[..max];
    }

    private static string SanitizeErrorCode(string? value, string fallback) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 64 && value.All(c => char.IsAsciiLetterLower(c) || c is '_' or '-')
            ? value
            : fallback;

    private static DelegatedAuthorizeStartResult StartFail(string? code, string? message) =>
        new(false, null, code ?? "delegated_oauth_unavailable", message ?? "Delegated sign-in is unavailable.");

    private static DelegatedSessionIssuedResult IssuedFail(string? code, string? message) =>
        new(false, null, null, code ?? "delegated_oauth_unavailable", message ?? "Delegated sign-in failed.");

    private sealed record ValidatedConfiguration(string RedirectUri, int SessionTtlMinutes, int AuthorizationRequestTtlMinutes);

    private sealed record BindingResult(
        bool Success,
        AgentEntity? Agent,
        ConnectionEntity? Connection,
        IReadOnlyList<string>? Permissions,
        string? ErrorCode,
        string? SafeMessage)
    {
        public static BindingResult Fail(string code, string message) => new(false, null, null, null, code, message);
    }
}
