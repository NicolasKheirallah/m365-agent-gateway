# Operations runbook

This runbook reflects the implemented single-node gateway. Items marked **unverified** have not
been exercised in this environment.

## First response checks

1. `GET /health/live` returns process liveness. `GET /health/ready` must be `200` before routing
   traffic; it checks SQLite connectivity and the active policy engine.
2. Open `/admin/` and inspect Overview → Security → Diagnostics. Data mode, synthetic/live
   provenance, policy-engine health, and validations are shown there.
3. Verify the audit chain (`GET /api/admin/audit/verify` or Security page **Verify audit chain**).
   A failed chain means tampering or corruption: stop tool execution, preserve the database, and
   investigate before relying on audit records.

## Common failure signatures

| Symptom | Likely cause | Safe action |
|---|---|---|
| `/health/ready` 503 `policyEngine: unavailable` | OPA engine configured but unreachable/unhealthy, or invalid response | Restore OPA; never bypass policy. Check `/api/admin/diagnostics` and OPA logs. |
| Calls denied with `opa_policy_outdated` | The policy document uses constraints or `requireApproval`, but OPA still runs an older `gateway.rego` | Deploy `policies/rego/gateway.rego` from the same release as the gateway, then retry. Update OPA before saving such a policy. |
| `/health/ready` 503 `database: unavailable` | Missing/unwritable data directory, volume full, SQLite busy | Check volume and file ownership (runtime UID 1654); restart after fixing storage. |
| `401`/`403` on `/api/admin` with an agent key | Agent keys are scoped to `/mcp`; admin API requires the administrator principal | Use an Entra administrator token (or temporary bootstrap key only for onboarding); agent keys only for `/mcp`. |
| Tool returns `denied` reason `tool_not_assigned_to_agent` / `auth_mode_not_allowed_by_policy` | Structural assignment/policy outer bound | Fix agent assignment or policy; do not widen casually. |
| Tool returns `approval_required` repeatedly | No human approval yet, or arguments/binding changed | Compare exact arguments, agent/policy version, and identity; approve deliberately or start a new action. |
| Approved request returns `denied` / approval unavailable | Approval expired (including approved-but-unconsumed), was rejected, consumed, superseded, or policy version changed | Submit a new request after review; never retry a completed write automatically. Expiry sweep marks both overdue pending and approved-unconsumed requests expired. |
| Write returns `indeterminate` | Provider timeout/cancel/transient error or invalid provider response after execution | **Do not auto-retry.** Verify the mailbox/Teams target manually; record disposition. A fresh approval is required for another attempt. |
| Admin console shows 404 `admin_console_not_built` | UI was not built into `src/M365Gateway.Server/wwwroot/admin` | Run `pnpm --dir apps/admin-console build`; in Docker the build stage does this. |
| Security findings: `connection_credential_missing` | Active Graph connection has no configured credential | Configure `Gateway:ConnectionCredentials:<id>` with explicit `Kind` and server-managed value, then restart/reload config per host. |
| Approvals show expired pending count that persists | Approval expiry worker not running / error | Check logs for "Approval expiry sweep failed". Expired requests remain non-approvable regardless; restart or inspect the hosted worker. |
| Tool returns `insufficient_permissions` / `consent_required` | Entra consent/app-role assignment incomplete | Review tenant consent for the scopes listed in the tool contract; gateway never falls back to another mode. |
| MCP request `406` | Client does not accept both `application/json` and `text/event-stream` | Use an MCP Streamable HTTP client; legacy SSE is disabled. |

## Data, backup, and recovery

- Persistent state is the SQLite database (`<DataDirectory>/gateway.db`, default
  `data/gateway.db`), the Data Protection key ring (`<DataDirectory>/keys`), and generated
  convenience key files for local demo use. Back up the database and key ring together; without the
  key ring, encrypted approval arguments cannot be decrypted and must be rejected/re-requested.
- Startup applies versioned EF Core migrations (`__EFMigrationsHistory`) and enables SQLite WAL.
  The generated connection uses a 30s busy timeout and foreign keys. Back up before upgrading and
  rehearse restore; no rollback automation exists. Pre-migration alpha databases created with
  `EnsureCreated` have no migration history. Recreate from configuration or manually baseline a
  reviewed copy instead of pointing a new build at them.
- Use SQLite's online backup or stop the single gateway before copying files to avoid a torn
  snapshot; include any `-wal`/`-shm` files if copying outside SQLite's backup API. Never copy
  `data/` into git; it is ignored and may contain dev-only raw keys.
- Restoring an old database restores old audit records; compare against any external copies you
  retain to detect rollback.

## Secrets and credential handling

- Agent keys are returned once by create/rotate. Store them in your MCP client secret store; only
  a SHA-256 hash and display prefix remain in the database.
- The bootstrap admin key is a local/evaluation and break-glass credential. Production requires
  `Gateway:Admin:AllowBootstrapKey=true` explicitly; preferred onboarding is an Entra administrator
  token with `Gateway.Administrator` in an explicitly configured
  `Gateway:Entra:AllowedTenants` tenant. Do not place keys in URLs, logs, or screenshots.
- Graph credentials belong in `Gateway:ConnectionCredentials:<connectionId>`: choose an explicit
  `Kind` and configure the matching secret/certificate/assertion or managed identity. The admin API
  only reports configured/not configured and never returns the credential. Rotate by updating
  configuration out of band and restarting/reloading; there is no UI credential-entry flow.
- Data Protection keys are persisted to `<DataDirectory>/keys`. Restrict directory permissions;
  losing or exposing this key ring affects encrypted approval arguments and Mode A delegated session
  caches.
- Mode A delegated sessions are high-value bearer credentials. The raw `m365dlg_…` value is shown
  once in the `no-store`, frame-denied callback page and only its SHA-256 hash is stored; never ask
  users to paste it into tickets/chat or log it. The per-session MSAL user cache (upstream access
  and refresh material) is encrypted with Data Protection under purpose `delegated-token-cache-v1`;
  protect the key ring as you would Graph credentials. Active sessions (max 200 shown) and
  revocations are on the Security console page and `GET /api/admin/delegated-sessions`; revoke via
  `POST /api/admin/delegated-sessions/{id}/revoke` or the confirmed dialog. Revocation blocks the
  gateway session on the next request, clears the encrypted upstream cache/account identifier in
  the same update, writes `delegated.session_revoked`, and leaves only redacted lifecycle metadata.
  The 1-minute `DelegatedSessionMaintenanceWorker` clears caches/account identifiers from expired
  sessions; expired sessions are rejected immediately regardless of sweep timing. Revocation does
  not sign the user out of Microsoft Entra; revoke sessions/app consent there for offboarding.
  Disabling the agent or connection, disabling `DelegatedOAuth`, or expiry also fails closed. OAuth endpoint
  limits are in-process per resolved client IP; behind ingress set
  `Gateway:Http:TrustedProxies` (`Gateway__Http__TrustedProxies__0`, Helm `http.trustedProxies`) to
  the proxy peer IP/CIDR range, otherwise all users share one bucket. Untrusted clients cannot
  spoof the header. Add ingress/proxy rate limits too.

## Production hardening checklist (opt-in controls)

These controls are verified offline or in production-mode integration tests. They do not replace
tenant-side Conditional Access, network policy, backups, monitoring or an independent review.

1. **Review `/api/admin/security` findings.** In Production the gateway reports high
   `bootstrap_admin_production` when a local bootstrap administrator is enabled, low
   `agent_key_source_restriction_disabled` when `AllowedSourceCidrs` is empty, and low
   `agent_concurrency_limit_disabled` when `Concurrency:MaxInFlightPerAgent=0`. Resolve or record
   a time-bounded risk acceptance for each finding. A missing administrator tenant, key-ring
   certificate or agent key lifetime is not a finding: Production refuses to start without them
   ([DEPLOYMENT.md](../DEPLOYMENT.md#required-in-production)).
2. **Protect the Data Protection key ring with a PKCS#12 certificate.** Mount a secret containing
   an RSA private-key certificate and set `Gateway__DataProtection__CertificatePath` and
   `Gateway__DataProtection__CertificatePassword`. Startup rejects missing, expired,
   wrong-password or non-private-key certificate configurations without echoing the password.
   Linux/Windows use ephemeral key-store flags; macOS uses its default key store. New key-ring
   elements use `encryptedKey`; existing items are not automatically re-encrypted. Before retiring
   an old key, expire/revoke protected token caches and plan re-encryption of any still-needed
   protected values.
3. **Verify data-directory permissions.** The gateway applies owner-only `0700` only when it
   creates the Unix data directory. It never chmods a pre-existing or mounted directory; startup
   warns when an existing Unix directory allows group/other access or cannot be inspected. Restrict
   the directory, SQLite database, WAL/SHM files, keys and backups to the service account and
   authorized backup operators. Windows ACLs are always operator-managed.
4. **Bound local agent keys.** Set `Gateway__AgentKeys__MaxAgeDays` to a bounded rotation interval
   (`1..3650` in Production; `0` disables expiry elsewhere) and, where agents have stable egress, configure sorted
   `Gateway__AgentKeys__AllowedSourceCidrs__0`, `__1`, etc. with exact IPv4/IPv6 addresses or CIDR
   prefixes. Expired keys fail `agent_key_expired`; disallowed sources fail
   `agent_source_not_allowed`; both return generic `401` and persist `auth.failure` audit events.
   Rotate through the administrator API: replacement keys authenticate and old keys remain `401`.
   These are global policies; per-agent lifetimes/CIDRs are not implemented.
5. **Bound concurrent work per agent.** Set `Gateway__Concurrency__MaxInFlightPerAgent` to a small
   positive value (accepted `0..1000`; default `0` disabled). Excess concurrent MCP requests fail
   fast with `rate_limited` / `agent_concurrency_limited` and `retryAfterSeconds=1`; the lease is
   released after completion, failure or cancellation. The limiter and policy rate limiter are
   process-local, fixed-minute counters are not distributed, and Graph retries apply only to reads
   (item 12). Multi-replica deployments need a distributed limiter/front door.
6. **Restrict outbound email recipients where required.** Configure lowercase exact domains in
   `Gateway__Email__AllowedRecipientDomains__0`, `__1`, etc. When nonempty, `m365_send_email`
   recipients outside the list are denied (`recipient_domain_not_allowed`, category `policy`)
   before approval creation and before consuming a rate-limit slot. Subdomains must be listed
   separately; matching is exact/case-insensitive on the recipient domain. A preexisting pending or
   approved binding for a now-disallowed recipient is also denied and remains unconsumed. This global guard is
   not part of BuiltIn/OPA policy parity and covers only the email send tool.
7. **Restrict interactive delegated users if required.** For Mode A deployments set
   `Gateway__DelegatedOAuth__AllowedUserObjectIds__0`, `__1`, etc. to normalized GUID user object
   IDs. Empty allows any validated tenant user. Nonmatching callbacks return `400`, issue no token or
   session row and audit `delegated_user_not_allowed` before consent-completeness is evaluated;
   invalid GUIDs fail startup. Existing sessions are re-checked against the list on every MCP
   authentication after restart; tightening it rejects removed users' unexpired sessions with `401`
   and `delegated_session_user_not_allowed` audit. Production overview reports medium
   `delegated_user_allowlist_disabled` while Mode A is enabled with an empty list. This is global,
   not per-agent assignment, and does not affect Mode B/OBO.
8. **Use least-privilege Entra roles.** Keep `Gateway.Administrator` limited to dedicated operator
   identities. For approval decisions, assign fixed `Gateway.Approver` only to dedicated approver
   identities: they can list approvals, open decrypted detail and approve/reject, but receive `403`
   for policies, keys, audit, security, settings, diagnostics and other admin views. For audit
   metadata review, assign fixed `Gateway.Auditor` only to dedicated audit identities: it can
   query/export/verify audit and list approval metadata, but receives `403` for decrypted approval
   detail, decisions, mutations and other admin views. `AdminTenantIds` pins all three roles.
   Custom administrator role aliases are canonicalized internally; blank, padded or case-variant
   reserved (`Gateway.Agent`/`Gateway.Auditor`/`Gateway.Approver`) aliases fail startup. Roles are
   global and optional: a single administrator can still edit policy and approve, and there is no
   per-tenant/per-approval grant model. The console shows each role only the views its endpoints allow. The
   approver token's `oid` is compared with the initiating approval user, so an approver cannot
   approve an action they initiated (403 `self_approval_forbidden`; request remains pending).
   Approval decisions and self-denial audits identify dedicated approver tokens with
   `actorType=Approver` and `actorId=<object id>`; admin token decisions remain `Administrator`.
10. **Size the pending approval queue.** A new approval request is refused with `denied` and
   `approval_queue_full` when the agent already holds 20 pending requests, or when the requesting
   user already holds `Gateway__Approvals__MaxPendingPerUser` pending requests across all agents
   (accepted `1..1000`; default `10`). Only pending, unexpired requests count, so decisions and
   expiry release capacity. Application-mode calls and calls without a signed-in user are subject
   only to the per-agent cap. Identical requests reuse the existing pending approval and do not
   consume capacity.
11. **Keep the pre-authentication limit on.** Requests to `/mcp`, `/api/admin` and
   `/oauth/delegated/*` are limited per resolved client IP (per `/64` for IPv6) to `Gateway__Http__PreAuthRequestsPerMinute`
   requests per minute (default `600`; `0` disables) before any credential is checked. Excess requests
   return `429` with `Retry-After`, so an invalid-token flood no longer reaches the database or token
   validation for every request. Tracked clients are capped at 10,000; beyond that, new addresses share
   one overflow budget. Behind a load balancer, list its addresses in `Gateway__Http__TrustedProxies`;
   otherwise every user shares the balancer's budget. The limit is process-local and is not distributed
   across replicas.
12. **Expect bounded Graph read retries and no write retries.** The Graph provider retries only
   `GET` reads that return `429`, `503` or `504`: at most two retries, honouring `Retry-After`
   (seconds or HTTP-date) or a jittered backoff, with a total wait capped at 10 seconds. If the next
   wait would exceed the cap, or the retry limit is reached, the throttled result is returned with
   `error.details.retryAfterSeconds` when Graph sent one. Writes (`m365_send_email`,
   `m365_post_teams_message`) are sent exactly once; a `429`, `503` or `504` on a write returns
   `indeterminate` as before and must be checked in the target mailbox or channel before any manual
   retry. These retries are not live-verified; throttling behaviour depends on tenant and workload.
13. **List cursors are sealed, time-limited and stateless.** List tools return `nextCursor` and accept
   `cursor` (see API.md, Pagination). A cursor lasts 15 minutes and is valid only for the same agent,
   user, tenant, tool and arguments. Cursors are protected with the deployment's ASP.NET Data Protection
   key ring, the same ring used for approval payloads. Rotating or losing that ring invalidates outstanding
   cursors; clients then get `invalid_cursor` and must start the list again. No pagination state is stored
   in the database, so replicas need the shared key ring and nothing else. The mock provider pages the same
   way over synthetic data.
9. **Re-run verification after changes.** Restart in the target environment, inspect the findings
   again and exercise only scoped synthetic or approved live checks. Offline hardening evidence does
   not establish live Entra/Microsoft 365 behavior, managed identity acquisition, HSM/KMS custody,
   multi-node coordination or production approval.

## Emergency controls

Use these to stop agent activity without a deploy. They need an Administrator credential
(`Authorization: Bearer <admin key or Entra admin token>`) and work while OPA is down. See
[API.md](API.md#emergency-controls).

1. Read the current state and its `version`: `GET $GATEWAY/api/admin/controls`.
2. Change it with that version: `PUT $GATEWAY/api/admin/controls` with
   `{ "frozen": true, "readOnly": false, "disabledTools": [], "expectedVersion": <version> }`.
   A `409 version_conflict` means someone else changed it; read again before retrying.
3. Lift the freeze the same way with `"frozen": false`. A saved state equal to the current one changes nothing.

| Goal | Setting |
|---|---|
| Stop every tool call | `frozen: true` |
| Allow reads, refuse writes | `readOnly: true` |
| Stop one tool only | add its name to `disabledTools` (see `GET /api/admin/tools`) |

Each real change is audited as `gateway.controls_changed` with the resulting state and the previous version.
A refused call is audited with `reasonCode` `gateway_frozen`, `gateway_read_only`, `tool_disabled`, or
`gateway_controls_unavailable`. Other gateway processes apply a change within 2 seconds. If the stored
control state cannot be parsed, the gateway treats itself as frozen until an administrator saves a valid
state.

Related signals: `Agents.LastUsedAt` is recorded on successful agent authentication, at most once per
5 minutes per agent. It is a last-seen indicator for finding idle agents, not a usage counter. Per-agent
user assignment (Mode A and on-behalf-of) is set with `allowedUserObjectIds` on the agent and is refused with
`user_not_assigned` at sign-in, on existing sessions and on
on-behalf-of tokens.

## Change management

- Policies are versioned. Save a new version with a change note; old versions stay in history and
  are not reactivated. Policy version changes invalidate prior approval bindings.
- Agent tool/policy/Entra-binding changes take effect on the next call. Key rotation invalidates the
  prior key immediately. Revocation is terminal and cannot be undone.
- Connections are immutable for tenant, client ID, and auth mode; create a replacement connection
  to change those. Disabling a connection makes its agents' requests fail closed.
- The built-in policy and Rego implementation share a parity case table; any policy-language change
  must update both and run `node scripts/verify-policies.mjs`.

## Observability

- OpenTelemetry traces/metrics use service name `m365-agent-gateway`; OTLP export is enabled only
  when `Gateway:Telemetry:OtlpEndpoint` is configured. Counters include tool invocations, policy
  evaluations, approval transitions, authentication failures, and tool duration. Unknown tool
  names are collapsed to an `unknown` metric/span label to avoid client-controlled cardinality.
- Logs are JSON console logs. Safe codes are logged; tokens, assertions, raw credentials, and
  arguments are not logged. Audit is in the database, not the log stream.
- No built-in cost metering: gateway request counts are local observations, not Microsoft billing.
- **Microsoft support identifiers.** Each Graph exchange sends one `client-request-id` (a GUID) on
  every attempt and records the upstream `request-id` of the last response. They appear as
  `meta.providerRequestId` and `meta.providerClientRequestId` in the tool envelope, and as audit
  metadata keys `providerRequestId`, `providerClientRequestId` and `providerAttempts` on the
  `tool.invocation` event. Quote them when opening a Microsoft support case. Only short
  letter/digit/hyphen values are kept; tokens, headers and response bodies are never recorded.

## Incident response (high level)

1. Preserve evidence: snapshot database/key ring, container logs, OTel traces.
2. Halt traffic or disable the affected connection/agent through admin API; revoke compromised keys.
3. Rotate gateway client secrets/keys out of band; rotate agent keys; investigate OBO/app consent.
4. For `indeterminate` writes, reconcile the target mailbox/channel manually and document.
5. For audit-chain failure, do not "repair" history in place; preserve and investigate.
