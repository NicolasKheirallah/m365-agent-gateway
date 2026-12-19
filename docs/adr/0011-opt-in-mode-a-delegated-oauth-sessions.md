# ADR 0011: Opt-in Mode A delegated OAuth with bounded gateway sessions

**Status:** Accepted for alpha; offline-verified and core Mode A flow live-validated on 2026-12-19 in one private tenant ([LIVE_VALIDATION.md](../LIVE_VALIDATION.md)); distributed coordination, CA/MFA denial, expiry sweep, and production deployment validation pending.

## Context

OBO requires the calling agent to obtain and present a user Entra token for the gateway. Some
users/agents need the gateway itself to perform an interactive delegated sign-in and execute only
the tools assigned to that agent under policy. Storing upstream Microsoft tokens or returning them
to a browser would create a broad credential disclosure surface, and implicit fallback to app-only
identity would silently elevate privilege.

## Decision

- Mode A is **opt-in and disabled by default** via `Gateway:DelegatedOAuth`. `Delegated` Graph
  connections can be created only while enabled with an absolute callback URI; `m365dlg_` tokens
  are rejected otherwise.
- The gateway acts as a confidential OAuth client with authorization code + PKCE S256 against the
  connection tenant. Authorization requests are short-lived, one-time, and stored only as a
  SHA-256 state ID with a Data-Protection-encrypted verifier. The exact configured HTTPS callback
  (loopback HTTP only in Development) receives `response_mode=form_post`; the state is consumed
  atomically before exchange or denial.
- Requested scopes are derived from agent-assigned tools that the active policy can potentially
  allow in Delegated mode and are not statically excluded by an unconditional deny rule. Returned
  token tenant must equal the connection tenant, `oid` must be a GUID and match MSAL’s account
  metadata, and every requested permission must be granted; incomplete consent, denial, wrong
  tenant, or missing PKCE/claims issue no session.
- The browser receives only a one-time opaque `m365dlg_` gateway session credential in a no-store,
  frame-denied, CSP-restricted HTML page. Only its SHA-256 hash is stored. Session records bind
  agent, connection, tenant, user, client app, and requested permissions with fixed expiry.
- Upstream MSAL user tokens/caches never leave server-side encrypted storage (`delegated-token-cache-v1`
  Data Protection purpose). Silent acquisition per required tool permission is serialized by a
  process-wide singleton keyed lock (shared across scoped requests) and the stored session scope
  snapshot is enforced during acquisition; refreshed caches are re-encrypted. No upstream or admin token is
  ever accepted as the gateway session credential and no fallback mode exists.
- Every MCP request revalidates session hash/status/expiry/revocation and active
  agent/connection/policy bindings; `tools/list` filters tools by session permission scopes. Admin
  APIs and the Security console list redacted metadata and can revoke active sessions; expiry,
  revocation, disabled agent/connection, and OAuth disablement fail closed. Lifecycle events enter
  the hash-chained audit without codes, state, verifiers, tokens, or cache material.
- Revocation clears the encrypted upstream cache/account identifier in the same conditional
  update; a one-minute maintenance worker scrubs credentials from expired sessions. The Security
  console can generate a copyable sign-in link for an active `Delegated` agent.
- OAuth browser endpoints are unauthenticated by design, bounded (16 KiB callback), and rate
  limited in-process per resolved client IP; X-Forwarded-For is trusted only from configured
  trusted proxy IPs/CIDRs. Production ingress should add distributed limits. The gateway
  is not an MCP OAuth authorization server and does not implement DCR/resource metadata/DPoP.

## Consequences

- Offline tests using recorded OAuth/Graph doubles cover PKCE/state/form_post, tenant and consent
  rejection, one-time session issuance, read + approval-gated write, cache rotation, revoke,
  expiry, disabled agent, audit redaction, and no fallback. On 2026-12-19 one private operator
  tenant additionally validated real Entra consent, code exchange, encrypted cache/silent refresh,
  five Graph reads, one approval-gated self-email, concurrent calls, and immediate revoke/cache
  scrub ([report](../LIVE_VALIDATION.md)); the ephemeral app was deleted. MFA/Conditional Access
  denial, incomplete/cross-tenant consent, real-time expiry sweep, other tenants/tools, and
  multi-node behavior remain unverified and must be tested before production use.
- SQLite and the per-session refresh lock remain single-node. Distributed operation requires
  cross-instance session/cache coordination and a shared rate limiter. Losing the Data Protection
  key ring invalidates cached sessions (re-authenticate); revocation blocks the gateway credential
  but does not revoke Microsoft-side sessions/tokens.
- Operators distribute the generated authorize link and protect the one-time callback page; there
  is no self-service user portal or admin-initiated impersonation flow. Session credentials are
  fixed-TTL bearer tokens without DPoP.
