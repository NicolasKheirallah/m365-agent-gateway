namespace M365Gateway.Core.Tools;

public sealed record ErrorCodeDescriptor(
    string Code,
    string Category,
    string Surface,
    bool Retryable,
    string Summary,
    string Remediation);

/// <summary>
/// Stable, published catalogue of gateway error codes (AGW-FND-009).
/// Codes in this catalogue are part of the public MCP and Admin API contract; removing or renaming
/// an entry requires a documented deprecation window.
/// </summary>
public static class ErrorCodeCatalog
{
    public static readonly IReadOnlyList<ErrorCodeDescriptor> All =
    [
        // Authentication & Identity
        new("unauthenticated", "authentication", "mcp|admin", false, "No valid credential was presented.", "Supply a valid agent key, delegated session token, Entra JWT, or admin credential."),
        new("unauthorized", "authentication", "mcp|admin", false, "Bearer authentication failed.", "Verify token expiry, signature, audience, issuer, and client allowlist."),
        new("forbidden", "authorization", "admin", false, "Caller lacks the required gateway role.", "Assign Gateway.Administrator, Gateway.Approver, Gateway.Auditor, or Gateway.Operator in Entra."),
        new("invalid_token", "authentication", "mcp|admin", false, "JWT failed signature, issuer, audience, or lifetime validation.", "Acquire a fresh v2.0 Entra access token for the configured GatewayAudience."),
        new("scope_not_granted", "authorization", "mcp", false, "Entra token does not contain the required gateway API scope.", "Grant the configured Gateway:Entra:ApiScope delegated permission and re-authenticate."),
        new("agent_inactive", "authorization", "mcp", false, "Agent is disabled or revoked.", "Re-enable the agent in the Admin Console or register a new agent if revoked."),
        new("delegated_session_unavailable", "authentication", "mcp", false, "Interactive delegated session is missing, expired, or revoked.", "Complete a new Mode A sign-in at /oauth/delegated/authorize."),
        new("downstream_authentication_failed", "authentication", "mcp", false, "Microsoft Graph rejected the downstream token.", "Check client credential configuration, expiry, and tenant consent."),

        // Validation & Policy
        new("unknown_tool", "validation", "mcp", false, "Requested tool is not in the reviewed catalog.", "Call tools/list to inspect tools assigned to this agent."),
        new("validation_error", "validation", "mcp", false, "Tool arguments failed strict JSON Schema validation.", "Fix missing required fields, types, or disallowed additional properties."),
        new("invalid_arguments", "validation", "mcp", false, "Arguments are malformed or rejected by the provider.", "Check resource IDs, date ranges, and required query filters."),
        new("policy_denied", "policy", "mcp", false, "Policy engine denied the call (deny-by-default).", "Review the agent's assigned policy rules, tenants, auth modes, and constraints."),
        new("recipient_domain_not_allowed", "policy", "mcp", false, "Email or meeting recipient is outside allowed domains.", "Update Gateway:Email:AllowedRecipientDomains or policy argument constraints."),
        new("tool_disabled", "policy", "mcp", false, "Tool is disabled via gateway emergency controls.", "Re-enable the tool on the Emergency Controls screen when safe."),
        new("gateway_frozen", "policy", "mcp", false, "Gateway emergency freeze is active.", "Lift the emergency freeze from the Admin Console Controls page."),

        // Rate Limits, Quotas & Concurrency
        new("rate_limit_exceeded", "rate_limit", "mcp", true, "Per-agent/category per-minute rate limit exceeded.", "Wait for retryAfterSeconds before retrying."),
        new("agent_concurrency_limited", "rate_limit", "mcp", true, "Too many concurrent in-flight tool calls for this agent.", "Wait for an in-flight call to complete and retry."),
        new("quota_exceeded", "quota", "mcp", false, "Agent daily or monthly call budget reached.", "Wait for the quota window to reset or raise the agent quota."),

        // Approvals & Side Effects
        new("approval_required", "approval", "mcp", true, "Write or approval-gated call paused pending human decision.", "Approve the request in the Admin Console, then retry with identical arguments."),
        new("approval_queue_full", "approval", "mcp", false, "Pending approval cap reached for agent or user.", "Approve, reject, or wait for existing pending approvals to expire."),
        new("approval_not_available", "approval", "mcp", false, "Approval expired, was already consumed, or was superseded.", "Submit a fresh call to request a new approval; never blindly retry a completed write."),
        new("self_approval_forbidden", "approval", "admin", false, "Requesting user cannot approve their own action.", "Have a different Approver or Administrator decide the request."),

        // Permissions & Downstream Providers
        new("insufficient_permissions", "consent", "mcp", false, "Delegated token lacks required Microsoft Graph scope.", "Grant delegated consent for the missing permissions in Entra."),
        new("insufficient_application_permissions", "consent", "mcp", false, "Application token lacks required Microsoft Graph app role.", "Grant admin consent for the missing application role in Entra."),
        new("permission_denied", "provider", "mcp", false, "Microsoft Graph denied access to the resource.", "Verify user/app permissions and resource ACLs in Microsoft 365."),
        new("not_found", "provider", "mcp", false, "Target Microsoft 365 resource was not found.", "Verify the site, drive, item, message, team, or channel ID."),
        new("mailbox_not_enabled", "provider", "mcp", false, "Target mailbox is not enabled for Microsoft Graph REST access.", "Ensure the user has an Exchange Online mailbox license."),
        new("throttled", "provider", "mcp", true, "Microsoft Graph throttled the request (HTTP 429).", "Retry after the indicated delay; writes are never retried automatically."),
        new("provider_timeout", "provider", "mcp", true, "Downstream provider timed out.", "Retry reads; for writes marked indeterminate, verify target state before retrying."),
        new("provider_unavailable", "provider", "mcp", true, "Downstream provider is temporarily unavailable (5xx/network).", "Retry reads after backoff; reconcile indeterminate writes before retrying."),
        new("provider_circuit_open", "provider", "mcp", true, "Per-connection Graph outage circuit breaker is open.", "Wait for retryAfterSeconds while Graph recovers."),
        new("provider_conflict", "provider", "mcp", false, "Microsoft Graph reported a resource conflict (HTTP 409).", "Inspect the target resource and resolve the naming or version conflict."),
        new("invalid_provider_response", "provider", "mcp", false, "Provider response failed strict output schema validation.", "Inspect gateway logs; for writes marked indeterminate, verify target state."),
        new("internal_error", "gateway", "mcp|admin", false, "Unexpected gateway failure; no write was attempted.", "Check gateway structured logs using the correlationId."),
    ];

    private static readonly Dictionary<string, ErrorCodeDescriptor> ByCode =
        All.ToDictionary(d => d.Code, StringComparer.Ordinal);

    public static bool TryGet(string code, out ErrorCodeDescriptor descriptor) =>
        ByCode.TryGetValue(code, out descriptor!);
}
