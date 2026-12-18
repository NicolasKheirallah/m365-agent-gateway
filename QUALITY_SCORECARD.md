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
| Offline-verifiable quality slice (rows 1–8 below, unweighted mean) | **8.4 / 10** | Build, tests, policy parity, approvals, migrations/WAL, console, and docs of the implemented slice are substantial and exercised in process/browser fixtures |
| Live Microsoft integration | **1.5 / 10** | Graph/OBO/application adapters compile and token logic is fixture-tested, but **no live tenant validation exists**; Mode A and Work IQ are absent |
| Production readiness | **2.8 / 10** | Startup migrations/WAL, explicit Entra-admin onboarding, and offline Helm renders reduce gaps; still single-node SQLite, no runtime-verified containers/cluster, non-WORM audit, no independent security/compliance review, no cost metering/retention |

Do not treat the offline score as an overall readiness grade. The project is **not production-ready**
and no deployment is claimed to work in Docker/Kubernetes.

## Area scores

| Area | Score | Evidence | Gaps |
|---|---:|---|---|
| 1. Research and requirements | 9 / 10 | 9 dated research briefs with primary-source URLs and status labels in [docs/research/](docs/research/README.md); research verified by `verify-research.mjs`; explicit non-goals | No live tenant validation; preview capabilities/Work IQ licensing may change; some primary sources are preview docs |
| 2. MCP protocol and tool contracts | 8.5 / 10 | Stateless official .NET MCP SDK 2.5.0; 10 MCP tests with official C# client; official TypeScript SDK exercised over Streamable HTTP and stdio (including output-schema validation); root-level `$defs` in published output schemas; 11 strict-schema tools; validation/sanitization/redaction tests; client compatibility matrix checked against official docs | Only two official SDK client stacks exercised in automated tests; named CLIs only config-doc verified; no MCP OAuth resource discovery/DPoP; no conformance suite or long-running streaming tests |
| 3. Identity and access control (offline) | 8 / 10 | 22 Security tests: signed RSA JWT validation, tenant/client/audience/issuer/lifetime/scope/role, mock/OBO/application separation, no fallback, unique Entra client binding, agent key lifecycle; Entra-admin onboarding via explicit AllowedTenants without bootstrap enabled; live-unverified | No live Entra registration/consent/OBO/Graph validation; Mode A/Work IQ absent; no DPoP; CAE/revocation per-request not implemented |
| 4. Authorization and policy | 9 / 10 | Deny-by-default built-in engine; 27 shared parity cases; 13 Policy + 4 OPA C# tests; 16/16 Rego tests; strict check; OPA real-process HTTP parity and fail-closed tests; strict validation/versioning; tools/list aligns with policy tenant bounds | OPA is a fail-closed dependency when selected; no external bundles/policy distribution; in-process rate limiter only; no concurrency/load testing of policy under scale |
| 5. Approval and side-effect safety | 9 / 10 | Every write gated; canonical/encrypted arguments; exact-binding approval; conditional consume + sibling supersede; pending and approved-unconsumed expiry sweep; expired reject refused; successful write executes once/replay needs new approval; cancelled in-flight write records Indeterminate on disconnect; invalid output/timeout → Indeterminate | Single SQLite database/process; exactly-once across distributed systems or Microsoft side effects not guaranteed; approver rubber-stamping; no step-up auth for approval; post-provider terminal DB/audit failure can still require manual reconciliation |
| 6. Audit and observability | 7.5 / 10 | Hash-chained audit with verify endpoint and tamper-detection unit test; unique predecessor index; MCP/approval/expiry/valid-write/cancel tests verify chain; bounded independent terminal audit token; unknown-tool telemetry cardinality collapsed; structured JSON logs; optional OTLP; Activity/Security UI | Not WORM/tamper-proof to DB owner; no external append-only sink/alerting/retention; post-action audit failure cannot roll back; no cost metering |
| 7. Admin console and accessibility | 8 / 10 | React 19 + Fluent UI React v9, 10 views, light/dark, mobile navigation, command palette and roving-tab keyboard tabs, 17 Vitest tests, 13 Playwright E2E tests (including the stdio bridge via official TypeScript SDK), zero Axe WCAG A/AA violations on 6 surfaces, 13 captured screenshots | Automated accessibility checks only (no manual screen-reader audit); narrow tables scroll horizontally; no i18n/localization; large single-page modules; initial Fluent chunk ~560 kB/165 kB gzip; onboarding-allowed-tenant count not yet surfaced in the console |
| 8. Backend engineering and tests | 8.5 / 10 | Clean modular solution, analyzers/warnings as errors, 59 backend tests incl. in-process integration, deterministic clock, OPA process, fake identity/token providers, fixture Graph provider; initial EF migrations/WAL/busy timeout/unique indexes with migration and idempotence tests; readiness catches dependency exceptions | Migration rollback and historical upgrade rehearsals pending; no load/fuzz/chaos tests; some concurrency paths covered by reasoning rather than stress; live adapters untested against services |
| 9. Deployment and operations | 4 / 10 | Dockerfile, `.dockerignore`, Compose with OPA, Helm chart with hardened contexts/probes/PVC + schema guard + policy-follows-sidecar; Helm 3.19 strict lint and default/alternate renders passed offline; checksum-verified OPA/Helm bootstrap; CI/security workflows, Dependabot, examples statically checked; runbook/deployment guide updated for migrations and SSO onboarding | **Docker image build, Compose up, Kubernetes cluster install, and Actions execution were not run**; no cluster admission/NetworkPolicy proof; no rollback/backup automation or WORM sink; base images not digest-pinned and actions not SHA-pinned; single-node only |
| 10. Security assurance and compliance | 4 / 10 | Threat model with mapped controls/residual risks; EF Core parameterization; CSP/security headers; redaction; private reporting policy/checklist; dependency license review; checksum-verified tools | No independent security review, penetration test, SBOM generation, signed images, WAF, formal privacy/retention review, or compliance certification; partial CSP style allowance; host/DB-owner trust |
| 11. Documentation and licensing | 8.8 / 10 | Root architecture/feature/roadmap/auth/policy/threat/deployment/development/operations docs, 10 ADRs, diagrams, API reference, research index, screenshots index, client compatibility matrix with official-doc citations and examples, Apache-2.0 LICENSE/NOTICE, third-party notices; docs/link verification | Some alpha behavior may change; live validation runbook not executed; local `data/` untracked by design; no automated SBOM/notice regeneration yet |

## Executed evidence

Recorded on 2026-12-19 in the authoring environment; exact command state is tracked in
[GATES.md](GATES.md). If a count changes, update this table and rerun `verify-scorecard.mjs`.

| Check | Observed result | Scope limit |
|---|---|---|
| `dotnet test M365AgentGateway.sln -c Release --nologo` | **59 passed**, 0 failed, 0 skipped | Offline unit + in-process integration with real SQLite/migrations, fake identity/Graph/OBO providers |
| Categories: MCP / Security / OPA / Policy | **10 / 22 / 4 / 13** passed; untagged readiness/migration plus audit/sanitizer unit tests make up the remainder | Security includes 4 Entra-admin onboarding tests and 2 approval write/cancellation tests; Policy/OPA = 17 total |
| `node scripts/verify-policies.mjs` | OPA 1.23.3 strict check, **16/16 Rego PASS**, **17 Policy/OPA C# tests pass**, 27 shared parity cases | OPA local process, not a production policy control plane |
| Migration/WAL tests | Applied `InitialCreate`, verified domain tables + history, re-ran bootstrapper idempotently, verified `PRAGMA journal_mode=wal`; all integration gateways start via migrations | SQLite only; no rollback/historical upgrade or PostgreSQL |
| `node scripts/verify-deploy.mjs` | **267 checks passed**: static Docker/Compose/workflow/example checks plus Helm 3.19 strict lint, default/alternate template renders, policy equivalence, schema negative guards, client/bridge config examples | **No Docker build, Compose up, Kubernetes install, or GitHub Actions run** |
| `scripts/bootstrap-tools.sh` | OPA 1.23.3 and Helm 3.19.0 downloads version-pinned with vendor SHA-256 verification | Supply-chain trust still includes TLS/checksum channel and upstream releases |
| Vitest (`pnpm --dir apps/admin-console test`) | **17 passed** | 4 test files: format, API, policy templates, login |
| Playwright (`pnpm --dir apps/admin-console exec playwright test`) | **13 passed**, 0 failed | One screenshot-capture spec + 11 admin console specs + 1 stdio bridge spec via official TypeScript `StdioClientTransport`; system Chrome |
| Stdio bridge unit checks (`pnpm --dir apps/mcp-stdio-bridge test`) | **3 passed** (`node:test`) | Static source guards for credential/stdout hygiene, URL policy, and absence of client-side policy/persistence |
| Axe WCAG 2 A/AA tags | **0 violations on 6 surfaces** (login, overview, agents, policies, approvals, security) | Automated only; not a complete WCAG conformance audit |
| Screenshots | **13 PNGs** in [docs/screenshots/](docs/screenshots/README.md) | Built UI against isolated E2E gateway with synthetic fixture data |
| `node scripts/verify-research.mjs` | **9/9** briefs passed source/status/structure checks | Does not validate live Microsoft behavior |
| `node scripts/verify-docs.mjs` | Passed required docs/ADRs/client examples/links/claim checks | Automated structure checks, not a human editorial audit |
| `node scripts/verify-ui.mjs` | Bridge install/unit checks 3, typecheck, Vitest 17, Vite build, Server Release build, Playwright 13, 13 screenshots | No visual-regression baseline diff; no unit/E2E browser matrix beyond Chrome |
| `node scripts/verify-scorecard.mjs` | Passed scorecard/evidence/artifact consistency checks | Self-assessment not externally audited |
| `node scripts/verify-hygiene.mjs` | Passed after commit: clean tree, no tracked secrets/generated artifacts, existing commit | Test fixture keys are intentionally present and non-functional |
| Client CLIs (Claude Code, Codex, OpenCode, Hermes) | **Not executed here**; config syntax checked against official docs 2026-12-19 and validated locally | Transmission/protocol compatibility follows official MCP Streamable HTTP expectations but requires a smoke test in each client version |
| Containers / Kubernetes / GitHub Actions / live Microsoft 365 | **Not run / unverified** | Explicitly not claimed |

## Critical-review findings addressed in this alpha

| Finding | Fix and evidence |
|---|---|
| OPA parity could diverge because policy input was serialized with numeric enums/omitted fields | Shared `PolicyEvaluationInput.SerializeRequest` (options/enum serializer) used by built-in/OPA paths; parity suite exercises a real OPA server and shared cases |
| Approval requests near expiry were only rejected lazily at read/consume time, leaving pending history stale | Added `ApprovalExpiryWorker` hosted sweep (30s, injected `TimeProvider`), idempotent `ExpireDueAsync`, `approval.expired` audit event; hosted-service assertion + MCP expiry sweep test; now also expires Approved-unconsumed requests and refuses rejected expired requests with `approval_expired` |
| A write provider response failing output validation was mapped like a clean provider error, inviting unsafe retry | Write-path `ProviderException` after execution marks approval/audit/result `Indeterminate` with explicit do-not-auto-retry guidance; Security test asserts one provider call, indeterminate status/failure code, and required fresh approval on replay |
| Clients could not be selected consistently in OPA (enum serialization); shadowed allow rules caused validator warning failures | Fixed serializer, simplified coverage check; Policy tests + 16/16 Rego tests pass |
| Identity normalization mismatches (Entra client GUID casing) and unnecessary user ID exposure | Normalize parsed GUID to lowercase; `ValidatedEntraToken.ToString()` omits user object ID; security tests use normalized IDs |
| Production onboarding required enabling a static bootstrap admin before Entra admin tokens validated on an empty database | Added explicit `Gateway:Entra:AllowedTenants` GUID allowlist used only for token validation; non-admin tokens still need a unique active OBO agent/connection; 4 signed-fixture tests cover production-enabled flow and refusals. Bootstrap remains a fallback only |
| Client disconnect during an approved write could cancel terminal approval/audit bookkeeping via the request token, leaving consumed state unrecorded | Terminal approval transitions and post-provider audit attempts use bounded independent 10s tokens; terminal transitions verify conditional update counts; valid-write-once/replay and in-flight-cancel tests assert final `indeterminate` status, audit outcome, and chain validity |
| Schema was created by `EnsureCreated` with no migration history; SQLite had no WAL/busy-timeout hardening | Initial EF migration, startup migration bootstrapper, WAL, default 30s timeout/foreign keys, unique Entra-binding/audit-predecessor indexes, approval lookup index; migration/idempotence/WAL tests; all integration tests boot via migrations; rollback rehearsals still pending |
| In-memory readiness catch missed SQLite/storage exceptions, returning 500; metric tags used client-controlled tool names | Readiness catches all database/policy exceptions and returns structured 503 while liveness stays up (tested with throwing engine); metrics/spans collapse unknown tools to `unknown`; `tools/list` now enforces agent/policy tenant bounds like execution |
| Compose/Helm could misconfigure policy engine when OPA is disabled; Helm values were never actually rendered | Deployment template makes engine follow `opa.enabled` with explicit override; `values.schema.json` rejects multi-replica and `:latest`; Helm 3.19 lint/template/render assertions and negative schema tests in `verify-deploy.mjs`; OPA policy byte-equality checked in rendered ConfigMap |
| OPA/Helm bootstrap downloads were version-pinned but not checksum-verified | `bootstrap-tools.sh` verifies vendor SHA-256 for both OPA and Helm; no checksum value is fabricated and downloads stay under git-ignored `.tools/` |
| Published MCP output schema wrapped tool data that declared `$defs` inside `properties.data`, leaving `#/$defs/...` references unresolvable for official TypeScript SDK validation | `BuildEnvelopeOutputSchema` hoists root `$defs`/`definitions` to the envelope schema root and removes duplicated nested definitions; C# test checks mail-metadata definitions; new stdio bridge E2E passes official TypeScript SDK tool listing and profile call |
| Fluent `FluentProvider` layout class caused hidden full-screen portal overlay intercepting clicks | Removed layout class from provider; page styles own layout; E2E navigation/axe/actions pass |
| Fluent `TabList` injected Tabster dummy inputs (`tabindex=0`, `aria-hidden=true`) flagged by Axe on Policies | Replaced with plain roving-tabIndex button `role=tab` tabs, Arrow/Home/End keyboard handling and focus-visible styles; added keyboard assertions to the policy E2E; Axe passes on all six surfaces |
| Axe intermittently sampled a disabled→enabled Fluent primary button mid-transition (contrast 3.01) with little diagnostic detail | E2E runs with `prefers-reduced-motion: reduce`, waits for `networkidle` + two animation frames before scanning, and includes violating-node HTML in failures; WCAG surface test repeated 4× (4 passed) and full UI verification passes 12/12 |
| Tool explorer argument reset raced tool selection, leaving previous arguments on the wrong tool | Synchronous `applyToolSelection` resets/fills args; E2E tool validation test passes |
| Policy history reversed server ordering; pending badge wrapping; mobile nav/button specificity; narrow overview table overflow | Removed client-side reverse; badge nowrap/flex; mobile header/button overrides; compact responsive columns; Playwright mobile/overflow checks + refreshed screenshots |
| Policy/data access was hard-wired to mock/Graph branches; providers could not be swapped by tests | Added `IProviderRegistry`/`ProviderRegistry` with provider resolution before approval creation; missing provider fails closed; fixture registry in tests |

## Highest-priority gaps before production

1. **Live Microsoft validation** of Entra tokens, AllowedTenants SSO onboarding, OBO exchange,
   application credentials/app roles, all nine read tools, and both writes in a non-production
   tenant; record exact evidence.
2. **Runtime validation** of Dockerfile/Compose/CI and a real Kubernetes install of the Helm chart
   (including OPA sidecar, admission, ingress/TLS, NetworkPolicy, backup/restore); pin base images
   by digest and actions by SHA; automate SBOM/signing.
3. **Security assurance:** independent threat-model review/pen test, strict CSP without inline
   styles, DPoP/resource-bound tokens, external WORM audit sink/anchor, least-privilege deployment
   and MCP OAuth resource metadata if OAuth clients are required.
4. **Durability/scale:** migration rollback and historical upgrade rehearsals, PostgreSQL,
   distributed rate limiting/coordination, tested backup/restore/DR; remove the single-replica
   constraint only with evidence. Add manual accessibility/localization review.
5. **Operability:** retention/offboarding policy, cost/usage disclosure/metering, alerting, secret
   manager integration, automated backup/notice regeneration, client-CLI smoke tests in each
   supported app.
6. **Delegated OAuth / Mode A and Work IQ:** decide and document whether interactive delegated
   sessions are in scope; if so implement secure OAuth broker/session token storage with tests.
   Do not add Work IQ tools without sufficiently documented, least-privilege interfaces.

See [ROADMAP.md](ROADMAP.md) for phases and exit criteria. **No production-readiness claim is made.**
