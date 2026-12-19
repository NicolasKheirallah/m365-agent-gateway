# Quality scorecard — `0.1.0-alpha`

**Date:** 2026-12-19 · **State:** hardened offline-verifiable slice, alpha/private preview · **Claim:
NOT production-ready.**

This is a self-assessment, not an external certification. Scores separate what was actually verified
offline from live Microsoft 365 integration (unverified) and production readiness (insufficient). A
high offline score does **not** mean safe to expose to real mailboxes or tenant data. Evidence:
[GATES.md](GATES.md), [FEATURES.md](FEATURES.md), [THREAT_MODEL.md](THREAT_MODEL.md),
[ARCHITECTURE.md](ARCHITECTURE.md), [docs/architecture/README.md](docs/architecture/README.md),
[AUTHENTICATION.md](AUTHENTICATION.md), [POLICY_ENGINE.md](POLICY_ENGINE.md),
[CLIENT_COMPATIBILITY.md](docs/CLIENT_COMPATIBILITY.md), and [docs/adr/README.md](docs/adr/README.md).

## Readiness summary

| Dimension | Score | Meaning |
|---|---:|---|
| Offline-verifiable quality slice (rows 1–8 below, unweighted mean) | **8.6 / 10** | Build, tests, policy parity, approvals, migrations/WAL, opt-in Mode A delegated OAuth, console, and docs are substantial and exercised in fixtures/browser; Mode A's live Entra path and production properties are not proven |
| Live Microsoft integration | **1.5 / 10** | Graph/OBO/application/Mode A adapters compile and token/flow logic is fixture-tested, but **no live tenant validation exists**; Work IQ is absent |
| Production readiness | **3.0 / 10** | Migrations/WAL, Entra-admin onboarding, one-time Mode A sessions with encrypted caches/revocation, and offline Helm renders reduce gaps; still single-node SQLite, no runtime-verified containers/cluster, non-WORM audit, process-local OAuth/refresh coordination, no independent security review, no cost metering/retention |

Do not treat the offline score as an overall readiness grade. The project is **not production-ready**
and no deployment or live Microsoft flow is claimed to work.

## Area scores

| Area | Score | Evidence | Gaps |
|---|---:|---|---|
| 1. Research and requirements | 9 / 10 | 9 dated research briefs with primary-source URLs and status labels in [docs/research/](docs/research/README.md); research verified by `verify-research.mjs`; explicit non-goals | No live tenant validation; preview capabilities/Work IQ licensing may change; some primary sources are preview docs |
| 2. MCP protocol and tool contracts | 8.5 / 10 | Stateless official .NET MCP SDK 2.5.0; 10 MCP tests with official C# client; official TypeScript SDK exercised over Streamable HTTP and stdio (including output-schema validation); root-level `$defs` in published output schemas; 11 strict-schema tools; validation/sanitization/redaction tests; client compatibility matrix checked against official docs | Only two official SDK client stacks exercised in automated tests; named CLIs only config-doc verified; no MCP OAuth resource discovery/DPoP; no conformance suite or long-running streaming tests |
| 3. Identity and access control (offline) | 8.5 / 10 | 31 Security tests: signed RSA JWT validation, tenant/client/audience/issuer/lifetime/scope/role, mock/OBO/application separation, no fallback, unique Entra binding, agent key lifecycle, Entra-admin onboarding; 8 Mode A tests cover PKCE/form_post callback, one-time state, tenant/consent validation, session issuance/refresh/revoke/expiry/agent-disable, revoked/expired cache scrubbing, singleton per-session refresh serialization, issued-scope snapshot enforcement on direct calls, unconditional deny-rule scope exclusion, and trusted-proxy client IP attribution; only SHA-256 session hash and encrypted MSAL cache stored | No live Entra registration/consent/OBO/Mode A/Graph validation; Work IQ absent; no DPoP/CAE per-request enforcement; refresh lock/rate limiting process-local; no self-service user portal |
| 4. Authorization and policy | 9 / 10 | Deny-by-default built-in engine; 27 shared parity cases; 13 Policy + 4 OPA C# tests; 16/16 Rego tests; strict check; OPA real-process HTTP parity and fail-closed tests; strict validation/versioning; `tools/list` aligns with policy tenant and Mode A session scope bounds | OPA is a fail-closed dependency when selected; no external bundles/policy distribution; in-process rate limiter only; no concurrency/load testing under scale; Mode A scope planning conservatively ignores user/time/resource constraints (execution still enforces them) |
| 5. Approval and side-effect safety | 9 / 10 | Every write gated; canonical/encrypted arguments; exact-binding approval; conditional consume + sibling supersede; pending and approved-unconsumed expiry sweep; expired reject refused; successful write executes once/replay needs new approval; cancelled in-flight write records Indeterminate on disconnect; invalid output/timeout → Indeterminate; Mode A approved write tested end-to-end | Single SQLite database/process; exactly-once across distributed systems or Microsoft side effects not guaranteed; approver rubber-stamping; no step-up auth for approval; post-provider terminal DB/audit failure can still require manual reconciliation |
| 6. Audit and observability | 8 / 10 | Hash-chained audit with verify endpoint and tamper-detection unit test; unique predecessor index; MCP/approval/expiry/valid-write/cancel/Mode A lifecycle tests verify chain; Mode A code/state/verifier/tokens/cache excluded from audit; bounded independent terminal token; unknown-tool telemetry cardinality collapsed; structured JSON logs; optional OTLP; Activity/Security UI | Not WORM/tamper-proof to DB owner; no external append-only sink/alerting/retention; post-action audit failure cannot roll back; lifecycle audit failure handling is best-effort for some auth failures; no cost metering |
| 7. Admin console and accessibility | 8 / 10 | React 19 + Fluent UI React v9, 10 views, light/dark, mobile navigation, command palette and roving-tab keyboard tabs, 18 Vitest tests (incl. delegated revoke dialog and sign-in link generator), 13 Playwright E2E tests, zero Axe WCAG A/AA violations on 6 surfaces, 13 captured screenshots; Security view lists/revokes Mode A sessions and generates/copies delegated sign-in links; connections form exposes opt-in delegated mode | Automated accessibility checks only (no manual screen-reader audit); narrow tables scroll horizontally; no i18n/localization; large single-page modules; initial Fluent chunk ~560 kB/165 kB gzip; session list capped at 200 with no pagination/filter |
| 8. Backend engineering and tests | 8.5 / 10 | Clean modular solution, analyzers/warnings as errors, 64 backend tests incl. in-process integration, deterministic clock, OPA process, fake identity/token/Graph/OAuth providers; two EF migrations with WAL/busy timeout/unique indexes and migration/idempotence tests; OAuth flow service isolated behind `IDelegatedOAuthClient` | Migration rollback/historical upgrade rehearsals pending; no load/fuzz/chaos tests; no distributed concurrency tests for session cache refresh; MSAL production client runtime not exercised against Entra; some paths covered by reasoning rather than stress |
| 9. Deployment and operations | 4 / 10 | Dockerfile, `.dockerignore`, Compose with OPA, Helm chart with hardened contexts/probes/PVC + schema guard + policy-follows-sidecar + HTTPS-only Mode A callback values; Helm 3.19 strict lint and default/alternate renders passed offline; checksum-verified OPA/Helm bootstrap; CI/security workflows, Dependabot, examples statically checked; runbook/deployment/auth docs updated for Mode A & migrations | **Docker image build, Compose up, Kubernetes cluster install, and Actions execution were not run**; no cluster admission/NetworkPolicy/ingress OAuth rate-limit proof; no rollback/backup automation or WORM sink; base images not digest-pinned and actions not SHA-pinned; single-node only; live Mode A tenant setup unvalidated |
| 10. Security assurance and compliance | 4 / 10 | Threat model with mapped controls/residual risks incl. OAuth/session threats; EF Core parameterization; CSP/security headers; redaction; PKCE/state/form_post/no-store/CSP one-time callback; private reporting policy/checklist; dependency license review; checksum-verified tools | No independent security review, penetration test, SBOM generation, signed images, WAF, OAuth hardening review, formal privacy/retention review, or compliance certification; partial CSP style allowance; host/DB-owner/Data Protection key-ring trust |
| 11. Documentation and licensing | 8.8 / 10 | Root architecture/feature/roadmap/auth/policy/threat/deployment/development/operations docs, 11 ADRs (incl. Mode A), diagrams, API reference (OAuth + session endpoints), research index, screenshots index, client compatibility matrix with official-doc citations and examples, Apache-2.0 LICENSE/NOTICE, third-party notices; docs/link verification | Some alpha behavior/API may change; live validation runbook not executed; local `data/` untracked by design; no automated SBOM/notice regeneration; OAuth operator start-link runbook not yet end-to-end user tested |

## Executed evidence

Recorded on 2026-12-19 in the authoring environment; exact command state is tracked in
[GATES.md](GATES.md). If a count changes, update this table and rerun `verify-scorecard.mjs`.

| Check | Observed result | Scope limit |
|---|---|---|
| `dotnet test M365AgentGateway.sln -c Release --nologo` | **68 passed**, 0 failed, 0 skipped | Offline unit + in-process integration with real SQLite/migrations, fake identity/Graph/OBO/OAuth providers |
| Categories: MCP / Security / OPA / Policy | **10 / 31 / 4 / 13** passed; 10 untagged readiness/migration/audit/sanitizer tests complete the total | Security includes 8 Mode A OAuth tests + trusted-proxy client IP resolver test; Policy/OPA = 17 total |
| Mode A delegated OAuth tests | **8 Mode A tests** passed: authorize URL/PKCE/form_post, one-time state replay + audit, wrong tenant/partial consent/denial/request expiry, read + approved write with cache refresh, revoke/expiry/disabled agent/cache scrub, concurrency serialization, narrowed session-scope direct-call rejection, unconditional deny-rule scope exclusion, disabled/unsafe config | Fake `IDelegatedOAuthClient` + fixture Graph; no live Entra/Graph/MSAL network call |
| `node scripts/verify-policies.mjs` | OPA 1.23.3 strict check, **16/16 Rego PASS**, **17 Policy/OPA C# tests pass**, 27 shared parity cases | OPA local process, not a production policy control plane |
| Migration/WAL tests | Applied both `InitialCreate` and `AddDelegatedOAuthSessions`; verified tables/columns + history, re-ran bootstrapper idempotently, verified `PRAGMA journal_mode=wal`; all integration gateways start via migrations | SQLite only; no rollback/historical upgrade or PostgreSQL |
| `node scripts/verify-deploy.mjs` | **274 checks passed**: static Docker/Compose/workflow/example checks plus Helm 3.19 strict lint, default/alternate renders, policy equivalence, Mode A env render, trusted-proxy env render/default-empty, schema negative guards (multi-replica, `:latest`, HTTP callback), client/bridge config examples | **No Docker build, Compose up, Kubernetes install, or GitHub Actions run** |
| `scripts/bootstrap-tools.sh` | OPA 1.23.3 and Helm 3.19.0 downloads version-pinned with vendor SHA-256 verification | Supply-chain trust still includes TLS/checksum channel and upstream releases |
| Vitest (`pnpm --dir apps/admin-console test`) | **18 passed** | 5 test files incl. SecurityPage delegated-session revoke dialog with mocked API; no real browser in Vitest |
| Playwright (`pnpm --dir apps/admin-console exec playwright test`) | **13 passed**, 0 failed | One screenshot-capture spec + 11 admin console specs + 1 stdio bridge spec via official TypeScript `StdioClientTransport`; system Chrome |
| Stdio bridge unit checks (`pnpm --dir apps/mcp-stdio-bridge test`) | **3 passed** (`node:test`) | Static source guards for credential/stdout hygiene, URL policy, and absence of client-side policy/persistence |
| Axe WCAG 2 A/AA tags | **0 violations on 6 surfaces** (login, overview, agents, policies, approvals, security) | Automated only; not a complete WCAG conformance audit |
| Screenshots | **13 PNGs** in [docs/screenshots/](docs/screenshots/README.md) | Built UI against isolated E2E gateway with synthetic fixture data |
| `node scripts/verify-research.mjs` | **9/9** briefs passed source/status/structure checks | Does not validate live Microsoft behavior |
| `node scripts/verify-docs.mjs` | Passed required docs/ADRs (11)/client examples/links/claim checks | Automated structure checks, not a human editorial audit |
| `node scripts/verify-ui.mjs` | Bridge install/unit checks 3, typecheck, Vitest 18, Vite build, Server Release build, Playwright 13, 13 screenshots | No visual-regression baseline diff; no unit/E2E browser matrix beyond Chrome |
| `node scripts/verify-scorecard.mjs` | Passed scorecard/evidence/artifact consistency checks | Self-assessment not externally audited |
| `node scripts/verify-hygiene.mjs` | Passed after commit: clean tree, no tracked secrets/generated artifacts, source `Data/` model files tracked, existing commit | Test fixture keys are intentionally present and non-functional |
| Client CLIs (Claude Code, Codex, OpenCode, Hermes) | **Not executed here**; config syntax checked against official docs 2026-12-19 and validated locally | Transmission/protocol compatibility follows official MCP Streamable HTTP expectations but requires a smoke test in each client version |
| Containers / Kubernetes / GitHub Actions / live Microsoft 365 | **Not run / unverified** | Explicitly not claimed |

## Critical-review findings addressed in this alpha

| Finding | Fix and evidence |
|---|---|
| OPA parity could diverge because policy input was serialized with numeric enums/omitted fields | Shared `PolicyEvaluationInput.SerializeRequest` (options/enum serializer) used by built-in/OPA paths; parity suite exercises a real OPA server and shared cases |
| Approval requests near expiry were only rejected lazily at read/consume time, leaving pending history stale | Added `ApprovalExpiryWorker` hosted sweep (30s, injected `TimeProvider`), idempotent `ExpireDueAsync`, `approval.expired` audit event; now also expires Approved-unconsumed requests and refuses rejected expired requests with `approval_expired` |
| A write provider response failing output validation was mapped like a clean provider error, inviting unsafe retry | Write-path `ProviderException` after execution marks approval/audit/result `Indeterminate` with explicit do-not-auto-retry guidance; Security test asserts one provider call, indeterminate status/failure code, and required fresh approval on replay |
| Clients could not be selected consistently in OPA (enum serialization); shadowed allow rules caused validator warning failures | Fixed serializer, simplified coverage check; Policy tests + 16/16 Rego tests pass |
| Identity normalization mismatches (Entra client GUID casing) and unnecessary user ID exposure | Normalize parsed GUID to lowercase; `ValidatedEntraToken.ToString()` omits user object ID; security tests use normalized IDs |
| Production onboarding required enabling a static bootstrap admin before Entra admin tokens validated on an empty database | Added explicit `Gateway:Entra:AllowedTenants` GUID allowlist used only for token validation; non-admin tokens still need a unique active OBO agent/connection; 4 signed-fixture tests cover production-enabled flow and refusals. Bootstrap remains a fallback only |
| Client disconnect during an approved write could cancel terminal approval/audit bookkeeping via the request token, leaving consumed state unrecorded | Terminal approval transitions and post-provider audit attempts use bounded independent 10s tokens; terminal transitions verify conditional update counts; valid-write-once/replay and in-flight-cancel tests assert final `indeterminate` status, audit outcome, and chain validity |
| Schema was created by `EnsureCreated` with no migration history; SQLite had no WAL/busy-timeout hardening | Initial EF migration, startup migration bootstrapper, WAL, default 30s timeout/foreign keys, unique Entra-binding/audit-predecessor indexes, approval lookup index; migration/idempotence/WAL tests; all integration tests boot via migrations |
| In-memory readiness catch missed SQLite/storage exceptions, returning 500; metric tags used client-controlled tool names | Readiness catches all database/policy exceptions and returns structured 503 while liveness stays up; metrics/spans collapse unknown tools to `unknown`; `tools/list` enforces agent/policy tenant bounds and Mode A session permission scopes |
| Compose/Helm could misconfigure policy engine when OPA is disabled; Helm values were never actually rendered | Deployment template makes engine follow `opa.enabled` with explicit override; schema rejects multi-replica, `:latest`, and non-HTTPS Mode A redirect; Helm 3.19 lint/template/render assertions and negative schema tests in `verify-deploy.mjs`; rendered OPA policy byte-equality checked |
| OPA/Helm bootstrap downloads were version-pinned but not checksum-verified | `bootstrap-tools.sh` verifies vendor SHA-256 for both OPA and Helm; downloads stay under git-ignored `.tools/` |
| Published MCP output schema wrapped tool data that declared `$defs` inside `properties.data`, leaving `#/$defs/...` references unresolvable for official TypeScript SDK validation | `BuildEnvelopeOutputSchema` hoists root `$defs`/`definitions` to the envelope schema root and removes duplicated nested definitions; C# test checks mail-metadata definitions; stdio bridge E2E passes official TypeScript SDK tool listing and profile call |
| Mode A was a fail-closed placeholder (`m365dlg_` rejected; `Delegated` connections rejected); independent review then found single-node lock lifetime, hidden-tool scope enforcement, proxy bucket collapse, deny-rule over-consent, cache retention, audit correlation, and revocation response edge gaps | Implemented opt-in authorization-code + PKCE flow, `form_post` callback, one-time hashed state, policy-derived minimal scopes excluding unconditionally denied tools, tenant/consent validation, one-time opaque hashed sessions, Data-Protection-encrypted per-session MSAL cache, singleton process-wide per-session refresh lock, DB session scope snapshot enforced on direct execution, trusted-proxy-aware client IP attribution, MSAL account identity cross-checks, revocation cache clear + expired-cache maintenance worker, admin/UI list+revoke returning the revoked view, correlated lifecycle audit incl. replayed/unknown callbacks and attributed revocations, sign-in link generator; 8 Mode A fixture tests + SecurityPage Vitest + diagnostics matrix update; live tenant unverified |
| Fluent `FluentProvider` layout class caused hidden full-screen portal overlay intercepting clicks | Removed layout class from provider; page styles own layout; E2E navigation/axe/actions pass |
| Fluent `TabList` injected Tabster dummy inputs (`tabindex=0`, `aria-hidden=true`) flagged by Axe on Policies | Replaced with plain roving-tabIndex button `role=tab` tabs, Arrow/Home/End keyboard handling and focus-visible styles; added keyboard assertions to the policy E2E; Axe passes on all six surfaces |
| Axe intermittently sampled a disabled→enabled Fluent primary button mid-transition (contrast 3.01) with little diagnostic detail | E2E runs with `prefers-reduced-motion: reduce`, waits for `networkidle` + two animation frames before scanning, and includes violating-node HTML in failures; WCAG surface test repeated 4× and full UI verification passes 13/13 |
| Tool explorer argument reset raced tool selection, leaving previous arguments on the wrong tool | Synchronous `applyToolSelection` resets/fills args; E2E tool validation test passes |
| Policy history reversed server ordering; pending badge wrapping; mobile nav/button specificity; narrow overview table overflow | Removed client-side reverse; badge nowrap/flex; mobile header/button overrides; compact responsive columns; Playwright mobile/overflow checks + refreshed screenshots |
| Policy/data access was hard-wired to mock/Graph branches; providers could not be swapped by tests | Added `IProviderRegistry`/`ProviderRegistry` with provider resolution before approval creation; missing provider fails closed; fixture registry in tests |

## Highest-priority gaps before production

1. **Live Microsoft validation** of Entra tokens, AllowedTenants SSO onboarding, OBO exchange,
   application credentials/app roles, all nine read tools, both writes, and Mode A interactive
   consent/MFA/Conditional Access/silent refresh/revocation in a non-production tenant; record exact
   evidence.
2. **Runtime validation** of Dockerfile/Compose/CI and a real Kubernetes install of the Helm chart
   (including OPA sidecar, admission, ingress/TLS, NetworkPolicy, backup/restore), plus OAuth
   ingress rate limiting and callback routing; pin base images by digest and actions by SHA;
   automate SBOM/signing.
3. **Security assurance:** independent threat-model review/pen test of both token paths and Mode A
   OAuth/window, strict CSP without inline styles, DPoP/resource-bound tokens, external WORM audit
   sink/anchor, least-privilege deployment, and an MCP OAuth authorization-server design only if
   standards and client evidence justify it.
4. **Durability/scale:** migration rollback and historical upgrade rehearsals, PostgreSQL,
   distributed rate limiting/approval/refresh-lock coordination, tested backup/restore/DR; remove the
   single-replica constraint only with concurrency evidence. Add manual accessibility/localization
   review.
5. **Operability:** retention/offboarding policy (including encrypted Mode A caches and expired
   sessions), cost/usage disclosure/metering, alerting, secret-manager and Data Protection key-ring
   integration/rotation, automated backup/notice regeneration, client-CLI smoke tests in each
   supported app, and reverse-proxy-aware OAuth rate limits.
6. **Delegated OAuth surface:** live-validate MSAL consent/refresh and test a guided user
   self-service portal; decide whether gateway-hosted MCP OAuth authorization metadata/DCR is
   warranted. Do not add Work IQ tools without sufficiently documented, least-privilege interfaces.

See [ROADMAP.md](ROADMAP.md) for phases and exit criteria. **No production-readiness claim is made.**
