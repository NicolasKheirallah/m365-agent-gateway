# Threat model (implemented slice)

This document states the threats the code is intended to address, the controls actually present,
and residual risk. It complements the Phase 0 prospective brief in
[docs/research/THREAT_MODEL.md](docs/research/THREAT_MODEL.md) and the trust-boundary diagrams in
[docs/architecture/README.md](docs/architecture/README.md). Controls marked **offline-verified** are
exercised with fixtures/tests; none is validated against a live Microsoft 365 tenant or an
independent penetration test.

## Assets

1. **Microsoft 365 tenant data and side effects** (mail, files, sites, calendars, Teams messages) —
   highest impact if read or written without authority.
2. **Credentials** — gateway agent keys, bootstrap admin key, Entra tokens/assertions, Graph
   connection client secrets/certificates/assertions, Data Protection keys.
3. **Policy, approval, and audit integrity** — versioned policies, human decisions bound to exact
   calls, tamper-evident logs.
4. **Availability** — gateway process, SQLite data, policy decision point.

## Actors and trust assumptions

| Actor | Trust level | Capabilities / assumptions |
|---|---|---|
| MCP client/agent | Untrusted input; authenticated with agent key or mapped Entra user token | Can call only assigned, policy-allowed tools; cannot set identity/tenant/mode via arguments |
| Calling Entra client app | Authenticated by validated JWT plus gateway allowlist | Can act for its user only through OBO if mapped to agent; must consent to gateway scope |
| Bootstrap administrator | Local operator holding high-entropy key; **not** Entra identity | Full gateway admin API/config-visible administration in alpha |
| Entra administrator | Validated user token with `Gateway.Administrator` role | Full admin API; cannot read Graph raw credentials |
| Gateway host/operator | Can read configuration, process memory, SQLite files, key ring, logs | Implicitly trusted in single-node alpha; no HSM/strong isolation claim |
| OPA process | Trusted local decision dependency | Availability/integrity affects policy outcome; failures deny |
| Microsoft Entra / Graph | External services | Live behavior unverified; subject to Microsoft terms and tenant controls |
| Network attacker | Untrusted | No TLS termination in app; rely on HTTPS proxy/ingress and host binding; bearer tokens are high-value |

## Threats and controls

| ID | Threat | Implemented controls | Evidence / status | Residual risk |
|---|---|---|---|---|
| T1 | Forged/expired/wrong-tenant JWT grants access | RS256-only signature validation against tenant metadata; issuer/audience/lifetime with clock skew; GUID tenant, active connection tenant or explicit onboarding allowlist, allowed client, scope, admin role checks; unsigned/HMAC/forged rejected | 22 Security tests: `EntraTokenValidationTests`, OBO/application fixture tests, admin onboarding allowlist tests — offline-verified | Live tenant keys/policy/CAE unverified; clock skew bounds; replay of stolen bearer token within lifetime is possible (no DPoP); onboarding allowlisted tenants only authenticate role-bearing admins, never unmapped agents/users |
| T2 | Identity-mode confusion or privilege upgrade (agent key → OBO/app, user token → application, fallback on failure) | Explicit mode on connection; agent keys rejected for OBO/delegated/Work IQ; user token requires unique bound OBO agent/connection/client and tenant; Application rejects user tokens; failure never retries under another mode; structural checks repeated in pipeline | `OboAndApplicationModeTests`, `McpProtocolTests` — offline-verified | Mode A and Work IQ absent; live consent/exchange unverified; token acquisition/caching semantics depend on MSAL |
| T3 | Tenant escape or cross-tenant agent reuse | Tenant GUID binding to active connection, agent allowed tenants and policy allowedTenants; Entra tenant must be registered; `entraClientId` unique; no wildcard tenants | Policy tests, security tests — offline-verified | Application-mode permissions are tenant-wide by construction; high-privilege app roles accidental grant remains operator risk; no live cross-tenant test |
| T4 | Prompt-injected agent attempts destructive or unapproved action | Only reviewed catalog tools; no raw Graph proxy; deny-by-default policy; every write requires human approval bound to exact canonical args and identity/policy; replay/substitution/policy change/expiry needs new decision | Pipeline tests (approval, replay, substitution, policy version, expiry worker, invalid write output) — offline-verified | Human approver may rubber-stamp; approval UI shows exact args but no malware scanning; agents can still read sensitive data permitted by policy; writes are real |
| T5 | Replay/double-send after approval or ambiguous write | Approved→Consumed conditional atomic update immediately before provider call; sibling approvals superseded; approved-only exact binding lookup; no automatic retry; timeouts/cancel/transient/invalid write output become `Indeterminate`; terminal bookkeeping uses bounded independent tokens after provider execution; approved-unconsumed expires too; replay creates new pending decision | MCP approval tests, valid write/replay test, cancelled-in-flight disconnect test, invalid-output test — offline-verified | Single SQLite transaction and process; distributed writers not supported; manual target verification required; provider-side idempotency not guaranteed; concurrent calls may both obtain approvals but only consume once; post-provider terminal write/audit can still fail (critical log, manual reconciliation) |
| T6 | Policy engine failure, misconfiguration, or tampered decision | Deny-by-default; structural invariants outside policy; strict JSON validation and unknown fields/enums rejected; fail-closed OPA HTTP/timeout/malformed/unknown outcomes; unknown engine denies; OPA output allow only if explicit; policy version binding | `PolicyTests`, `OpaPolicyTests` (13 + 4), 16 Rego tests, parity table — offline-verified | OPA process/root or host compromise can affect decisions; no signed bundles; OPA availability is a single point for request readiness when selected; config errors deny all rather than warn loudly beyond health |
| T7 | Secret leakage via logs, audit, API responses, or UI | Agent keys shown once, stored hashed; bootstrap key not returned; Graph credentials not stored in admin DB or returned; audit/log metadata excludes tokens/arguments/bodies; safe error messages; approval args encrypted at rest; console sessionStorage; docs placeholders | Secret hygiene/API tests, E2E checks, verify-deploy static checks — offline-verified | Process memory, host files (`data/keys`, dev key files), reverse-proxy logs, browser devtools/extensions can expose credentials; Data Protection key ring stored on same node; no secret manager integration |
| T8 | Bootstrap admin weakness/left enabled | Production `appsettings` sets `AllowBootstrapKey=false`; configured key with flag false fails startup closed; Development generates file keys with 0600; Security diagnostic flags enabled bootstrap; console labelled local operator; compose/Helm do not embed keys | Startup behavior + E2E Security view; static deploy checks — offline-verified (configuration path) | Initial Production onboarding requires explicitly enabling bootstrap to create first connection; operator can leave it enabled or pick weak key; bootstrap admin is not Entra/SSO/MFA and has broad gateway rights; no forced rotation |
| T9 | Admin API abuse or CSRF | Admin endpoints require `Gateway.Administrator`; agent keys rejected; bearer header in sessionStorage not cookies (no ambient CSRF); same-origin CSP; no-store API responses | Admin integration/E2E tests, security headers — offline-verified | XSS or a malicious browser extension can read sessionStorage; Fluent UI requires `style-src 'unsafe-inline'`; CSP not nonce-hardened; admin token has broad power; no step-up auth for approvals |
| T10 | Audit tampering or missing attribution | Hash chain over canonical events with previous hash; unique predecessor index prevents forked appends; `/audit/verify` recomputes and reports first broken event; terminal invocation audit required; key/approval/policy actions audited; critical log if post-action audit fails | `AuditAndApprovalUnitTests`, MCP/approval audit verification, E2E Activity — offline-verified for tamper detection | **Not tamper-proof**: DB-writer can recompute entire chain; deletions at head may be invisible without external anchor; no WORM sink; post-action audit failure can leave action with only critical log; no guaranteed external log retention |
| T11 | Tool output injection/exfiltration/oversized response | Output contract validation, defense-in-depth sanitization/redaction, size/array/depth caps, schema revalidation after sanitization; typed structured results; safe content types | `SanitizerAndSchemaTests`, invalid-output case — offline-verified | Model/agent may still act on malicious data within allowed policy; redaction is defense-in-depth, not formal DLP; Graph provider live behavior unverified |
| T12 | Resource exhaustion / rate-limit bypass | Per-agent/category rate limit, tool timeouts, strict input size/schema limits, output caps, approval TTL, worker sweep; loopback binding in Compose | Rate-limit MCP/E2E cases, schema tests — offline-verified; process-local only | In-memory limiter resets on restart and not shared across replicas; agent can create multiple agents only via admin; no global/tenant quota; token endpooint/Graph latency can consume resources; no load test or WAF |
| T13 | Supply-chain or malicious admin dependency | Pinned dependency versions/lockfiles, Dependabot, CodeQL workflow (static only), dependency review workflow, `JsonSchema.Net` excluded, MPL dev-only disclosure, non-root/read-only runtime image, OPA download script with version pin | `verify-deploy` static checks, license docs; **no checksum verification of OPA download, no SBOM generation, no signed images, actions not SHA-pinned** | Base images tag-pinned not digest-pinned; bootstrap-tools.sh downloads OPA via TLS without checksum verification; npm/NuGet compromise not runtime-verified; CI workflows never executed here |
| T14 | Insecure deployment exposure | Compose host port binds 127.0.0.1, non-root UID, `cap_drop: ALL`, `no-new-privileges`, read-only rootfs, tmpfs, healthcheck; Helm non-root/runAsNonRoot, seccomp RuntimeDefault, read-only/caps dropped, probes, ClusterIP, optional NetworkPolicy; values schema rejects multi-replica/`:latest`; OPA/Helm downloads checksum-verified | `verify-deploy.mjs`: static checks plus real Helm 3.19 lint/render/schema checks — **no Docker/Compose/cluster runtime verification** | TLS/ingress not shipped; operators can misconfigure; OPA image/ConfigMap not tested in cluster; Kubernetes admission/NetworkPolicy not exercised; container healthcheck `curl` dependency; runtime image pull/tag availability unverified |
| T15 | Key-rotation or revocation fails to take effect | Agent keys hashed and checked each call; rotate replaces hash immediately; revoke terminal; disable invalidates; policy version binding invalidates approvals; connection disable fails closed; Data Protection keys support persistence | Security/pipeline tests; E2E agent lifecycle — offline-verified at app layer | Configuration reload requires process restart in practice; no automated Graph credential rotation; stale tokens already issued to clients remain until expiry; Entra token revocation not checked per request |
| T16 | Telemetry/metering causes surprise cost or misuse | No Microsoft charge estimation; UI/API report `not_metered`; no usage billing implemented | E2E Overview/Settings; catalog dossier — explicit non-implementation | Operators get no cost controls/quotas beyond local rate limits; Microsoft charges are governed separately |
| T17 | Deletion/retention or privacy noncompliance | Audit metadata avoids message content and secrets; approval arguments encrypted and intended for review; data stays in local DB; no delete API for audit (append-only app path) | Code review/tests — limited | No retention policy, legal hold, data export, tenant offboarding, or GDPR workflow implemented; audit/approval records persist indefinitely unless operator manages database; no independent privacy review |
| T18 | Dependency/API drift with live Microsoft 365 | Pinned SDKs, dated research, versioned tool contracts, build warnings as errors | Research docs, build/tests — offline | Live Graph permissions, Work IQ preview terms, Entra CAE/conditional access, tenant consent and app-role changes not validated; SDK upgrades need regression run |

## Risk ranking after mitigations (alpha)

**Critical/blocking for any real deployment:** live tenant authentication/Graph/OBO/application
validation is absent; Production onboarding requires temporary bootstrap admin; no independent
security test; runtime packaging unverified. These block a "production-ready" claim.

**High to manage during a private preview:** broad Microsoft Graph consent/application roles;
plaintext host access to SQLite + Data Protection key ring; bearer tokens without DPoP; write
irreversibility and human rubber-stamping; DB-owner audit rewrite; single-node availability; no
cost metering/retention policy.

**Moderate:** in-memory rate-limit reset/bypass under restart; CSP relies on `'unsafe-inline'`
styles; admin session token in sessionStorage; package/action pinning gaps; unverified OPA/Helm
integration; potential noisy local findings.

**Deliberately out of scope / not implemented:** interactive delegated Mode A, Work IQ, DPoP,
external OPA bundles, WORM/SIEM shipping, PostgreSQL/Redis scale-out, multi-region/DR, HSM or
isolated secret service, tenant self-service onboarding, SOC 2/ISO certification, formal privacy
compliance, Microsoft cost billing, and any promise of production readiness.

## Validation still required

See [ROADMAP.md](ROADMAP.md) Phase 2+ for live validation, and Phase 6 for independent security
review/pen test. Report vulnerabilities privately per [SECURITY.md](SECURITY.md).
