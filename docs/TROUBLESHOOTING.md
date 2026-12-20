# Error Code Catalogue & Troubleshooting Guide

> Covers **AGW-FND-009** (stable error-code catalogue) and **AGW-DX-005** (troubleshooting indexed by error code).
> The authoritative code registry lives in [ErrorCodeCatalog.cs](../src/M365Gateway.Core/Tools/ErrorCodeCatalog.cs) and is regression-tested for stability.

## Authentication & Identity

| Code | Surface | Retryable | Meaning | Remediation |
|---|---|---|---|---|
| `unauthenticated` | MCP, Admin | No | No valid bearer credential was supplied. | Send `Authorization: Bearer <token>` with a valid agent key, delegated session, Entra JWT, or admin credential. |
| `unauthorized` | MCP, Admin | No | Credential failed verification. | Check token expiry, key revocation, `GatewayAudience`, `AllowedClientIds`, and `AllowedTenants`. |
| `forbidden` | Admin | No | Caller does not hold the required Entra role. | Assign `Gateway.Administrator`, `Gateway.Approver`, `Gateway.Auditor`, or `Gateway.Operator`. |
| `invalid_token` | MCP, Admin | No | Entra JWT failed signature, issuer, audience, or lifetime check. | Request a fresh Entra v2.0 token targeting `Gateway:Entra:GatewayAudience`. |
| `scope_not_granted` | MCP | No | Entra token lacks `Gateway:Entra:ApiScope`. | Grant the delegated API scope and re-authenticate. |
| `agent_inactive` | MCP | No | Agent is disabled or revoked. | Re-enable in Admin Console (disabled) or register a new agent (revoked). |
| `delegated_session_unavailable` | MCP | No | Mode A delegated session is missing, expired, or revoked. | Start a new interactive sign-in at `/oauth/delegated/authorize?agentId=<id>`. |
| `downstream_authentication_failed` | MCP | No | Microsoft Graph rejected the downstream access token. | Verify connection credentials (`Gateway:ConnectionCredentials:<id>`), certificate expiry, and consent. |

## Validation, Policy & Emergency Controls

| Code | Surface | Retryable | Meaning | Remediation |
|---|---|---|---|---|
| `unknown_tool` | MCP | No | Requested tool does not exist in the catalog. | Call `tools/list` to inspect tools available to this agent. |
| `validation_error` | MCP | No | Arguments failed strict JSON Schema validation. | Fix missing required properties, invalid patterns, or extra properties. |
| `invalid_arguments` | MCP | No | Arguments failed runtime or Graph validation. | Check resource IDs (no `.`, `..`, `/`), date ranges, and required filters. |
| `policy_denied` | MCP | No | Policy engine denied the call (deny-by-default). | Use Policy Studio Simulation/Explanation to inspect the matched rule or unmet conditions. |
| `recipient_domain_not_allowed` | MCP | No | Email or meeting recipient is outside allowed domains. | Update `Gateway:Email:AllowedRecipientDomains` or policy argument constraints. |
| `tool_disabled` | MCP | No | Tool is disabled by gateway emergency controls. | Re-enable the tool on the Emergency Controls screen. |
| `gateway_frozen` | MCP | No | Gateway emergency freeze is active. | Lift the freeze on the Emergency Controls screen. |

## Rate Limits, Quotas & Approvals

| Code | Surface | Retryable | Meaning | Remediation |
|---|---|---|---|---|
| `rate_limit_exceeded` | MCP | Yes | Per-agent/category per-minute limit reached. | Wait for `error.details.retryAfterSeconds` before retrying. |
| `agent_concurrency_limited` | MCP | Yes | In-flight call cap reached for this agent. | Wait for an active call to complete and retry. |
| `quota_exceeded` | MCP | No | Daily or monthly call budget exhausted. | Wait for the quota window to reset or raise the agent quota. |
| `approval_required` | MCP | Yes | Write or approval-gated call paused pending human decision. | Approve `approval.approvalId` in the Admin Console, then retry with identical arguments. |
| `approval_queue_full` | MCP | No | Pending approval cap reached for agent or user. | Decide or wait for existing pending approvals to expire. |
| `approval_not_available` | MCP | No | Approval expired, was consumed, or was superseded. | Submit a fresh call; never retry a completed write without reconciling target state. |
| `self_approval_forbidden` | Admin | No | Requester attempted to approve their own action. | Have a different Approver or Administrator decide. |

## Permissions & Downstream Microsoft Graph

| Code | Surface | Retryable | Meaning | Remediation |
|---|---|---|---|---|
| `insufficient_permissions` | MCP | No | Delegated token lacks required Graph scope(s). | Grant delegated consent for the scopes listed in `error.details.missingPermissions`. |
| `insufficient_application_permissions` | MCP | No | Application token lacks required Graph app role(s). | Grant admin consent for the missing application roles in Entra. |
| `permission_denied` | MCP | No | Microsoft Graph denied access (`403` / `Authorization_RequestDenied`). | Verify user/app permissions and SharePoint/Teams/Exchange ACLs. |
| `not_found` | MCP | No | Resource not found (`404` / `ItemNotFound`). | Verify the site, drive, item, message, team, or channel identifier. |
| `mailbox_not_enabled` | MCP | No | Target mailbox is not enabled for Graph REST API. | Confirm the user has an Exchange Online mailbox license. |
| `throttled` | MCP | Yes | Microsoft Graph throttled the call (`429` / `ActivityLimitReached`). | Back off using `Retry-After`; writes are never auto-retried. |
| `provider_timeout` | MCP | Yes (reads) | Downstream provider timed out. | Retry reads; reconcile indeterminate writes before retrying. |
| `provider_unavailable` | MCP | Yes (reads) | Downstream provider returned 5xx or network error. | Retry reads after backoff; reconcile indeterminate writes before retrying. |
| `provider_circuit_open` | MCP | Yes | Per-connection Graph outage circuit breaker is open. | Wait for `error.details.retryAfterSeconds`. |
| `provider_conflict` | MCP | No | Graph returned `409` / `NameAlreadyExists`. | Inspect the target resource and resolve the conflict. |
| `invalid_provider_response` | MCP | No | Provider output failed strict output schema validation. | Check gateway logs with `correlationId`; reconcile indeterminate writes. |
| `internal_error` | MCP, Admin | No | Unexpected gateway failure; no write was attempted. | Search structured JSON logs by `correlationId` / `traceId`. |
