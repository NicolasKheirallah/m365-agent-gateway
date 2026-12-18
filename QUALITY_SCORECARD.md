# Quality scorecard — `0.1.0-alpha`

**Date:** 2026-12-18 · **State:** tested offline slice, alpha/private preview · **Claim: NOT
production-ready.**

Scores below are a self-assessment, not an external certification. They separate what was actually
verified offline from live Microsoft 365 integration (unverified) and production readiness
(insufficient). A high offline score does **not** mean safe to expose to real mailboxes or tenant
data. Evidence: [GATES.md](GATES.md), [FEATURES.md](FEATURES.md), [THREAT_MODEL.md](THREAT_MODEL.md),
[ARCHITECTURE.md](ARCHITECTURE.md), [docs/architecture/README.md](docs/architecture/README.md),
[AUTHENTICATION.md](AUTHENTICATION.md), [POLICY_ENGINE.md](POLICY_ENGINE.md), and
[docs/adr/README.md](docs/adr/README.md).

## Readiness summary

| Dimension | Score | Meaning |
|---|---:|---|
| Offline-verifiable quality slice (rows 1–8 below, unweighted mean) | **8.1 / 10** | Build, tests, policy parity, approvals, console, docs of the implemented slice are substantial and exercised in process/browser fixtures |
| Live Microsoft integration | **1.5 / 10** | Graph/OBO/application adapters compile and token logic is fixture-tested, but **no live tenant validation exists**; Mode A and Work IQ are absent |
| Production readiness | **2.5 / 10** | Single-node SQLite, bootstrap onboarding, no runtime-verified containers/cluster, audit not WORM, no independent security/compliance review, no cost metering/retention |

Do not treat the offline score as an overall readiness grade. The project is **not production-ready**
and no deployment is claimed to work in Docker/Kubernetes.

## Area scores

| Area | Score | Evidence | Gaps |
|---|---:|---|---|
| 1. Research and requirements | 9 / 10 | 9 dated research briefs with primary-source URLs and status labels in [docs/research/](docs/research/README.md); research verified by `verify-research.mjs`; explicit non-goals | No live tenant validation; preview capabilities/Work IQ licensing may change; some primary sources are preview docs |
| 2. MCP protocol and tool contracts | 8 / 10 | Stateless official .NET MCP SDK 2.5.0; 8 MCP tests with official C# client; official TypeScript client fixture in E2E; 11 strict-schema tools; validation/sanitization/redaction tests | Only two official SDK client stacks exercised; no MCP OAuth resource discovery/DPoP; no conformance suite or long-running streaming tests; console flow/protocol breadth limited to reviewed tools |
| 3. Identity and access control (offline) | 7.5 / 10 | 16 Security tests: signed RSA JWT validation, tenant/client/audience/issuer/lifetime/scope/role, mock/OBO/application separation, no fallback, unique Entra client binding, agent key lifecycle; live-unverified | No live Entra registration/consent/OBO/Graph validation; Mode A/Work IQ absent; no DPoP; CAE/revocation per-request not implemented; bootstrap admin is an onboarding dependency |
| 4. Authorization and policy | 9 / 10 | Deny-by-default built-in engine; 27 shared parity cases; 13 Policy + 4 OPA C# tests; 16/16 Rego tests; strict check; OPA real-process HTTP parity and fail-closed HTTP/timeout/malformed tests; strict document validation/versioning | OPA is single fail-closed dependency when selected; no external bundles/policy distribution; in-process rate limiter only; no concurrency/load testing of policy under scale |
| 5. Approval and side-effect safety | 8.5 / 10 | Every write gated; canonical/encrypted arguments; exact-binding approval; conditional atomic consume + sibling supersede; replay/substitution/policy-version/expiry tests; expiry worker sweep; invalid write output/timeout → Indeterminate | Single SQLite database/process; exactly-once across distributed systems or Microsoft side effects not guaranteed; approver rubber-stamping; no step-up/auth binding beyond admin role; partial DB/audit failure edge cases documented only |
| 6. Audit and observability | 7 / 10 | Hash-chained audit with verify endpoint and tamper-detection unit test; MCP/approval/expiry tests verify chain; safe metadata; structured JSON logs; optional OTLP; Activity/Security UI | Not WORM/tamper-proof to DB owner; no external append-only sink/alerting/retention; post-action audit failure cannot roll back; no cost metering |
| 7. Admin console and accessibility | 8 / 10 | React 19 + Fluent UI React v9, 10 views, light/dark, mobile navigation, command palette, 17 Vitest tests, 12 Playwright E2E tests, zero Axe WCAG A/AA violations on 6 surfaces, 13 captured screenshots | Automated accessibility checks only (no manual screen-reader audit); narrow tables scroll horizontally; no i18n/localization; large single-page modules; initial Fluent chunk ~560 kB/165 kB gzip |
| 8. Backend engineering and tests | 8 / 10 | Clean modular solution, analyzers/warnings as errors, 49 backend tests incl. in-process integration with real SQLite, deterministic clock, OPA process, fake identity/token providers, fixture Graph provider | Alpha `EnsureCreated` schema without migrations; no load/fuzz/chaos tests; some edge concurrency paths covered by reasoning rather than stress; live adapters untested against service |
| 9. Deployment and operations | 3 / 10 | Dockerfile, `.dockerignore`, Compose with OPA, Helm chart with hardened contexts/probes/PVC, CI/security workflows, Dependabot, examples validated statically by `verify-deploy.mjs`; runbook and deployment guide | **Docker/Compose/Helm/K8s/Actions were not executed here**; no TLS/ingress shipped; no migrations/backup automation/WORM sink; OPA download not checksum-verified; action refs not SHA-pinned; single-node only |
| 10. Security assurance and compliance | 4 / 10 | Threat model with mapped controls/residual risks; parameterized queries via EF Core; CSP/security headers; redaction; private reporting policy/checklist; dependency license review | No independent security review, penetration test, SBOM generation, signed images, WAF, formal privacy/retention review, or compliance certification; partial CSP style allowance; host/DB-owner trust |
| 11. Documentation and licensing | 8.5 / 10 | Root architecture/feature/roadmap/auth/policy/threat/deployment/development/operations docs, 10 ADRs, diagrams, API reference, research index, screenshots index, Apache-2.0 LICENSE/NOTICE, third-party notices; link/docs verification scripts | Some alpha behavior may change; live validation runbook not executed; local `data/` untracked by design; no automated SBOM/notice regeneration yet |

## Executed evidence

Recorded on 2026-12-18 in the authoring environment; exact command state is tracked in
[GATES.md](GATES.md). If a count changes, update this table and rerun `verify-scorecard.mjs`.

| Check | Observed result | Scope limit |
|---|---|---|
| `dotnet test M365AgentGateway.sln -c Release --nologo` | **49 passed**, 0 failed, 0 skipped | Offline unit + in-process integration, real SQLite, fake identity/Graph/OBO providers |
| Categories: MCP / Security / OPA / Policy | **8 / 16 / 4 / 13** passed | Security = Entra validation + OBO/application mode; Policy/OPA = 17 total |
| `node scripts/verify-policies.mjs` | OPA 1.23.3 strict check, **16/16 Rego PASS**, **17 Policy/OPA C# tests pass**, 27 shared parity cases | OPA local process, not a production policy control plane |
| Vitest (`pnpm --dir apps/admin-console test`) | **17 passed** | 4 test files: format, API, policy templates, login |
| Playwright (`pnpm --dir apps/admin-console exec playwright test`) | **12 passed**, 0 failed | One screenshot-capture spec + 11 admin console specs; system Chrome |
| Axe WCAG 2 A/AA tags | **0 violations on 6 surfaces** (login, overview, agents, policies, approvals, security) | Automated only; not a complete WCAG conformance audit |
| Screenshots | **13 PNGs** in [docs/screenshots/](docs/screenshots/README.md) | Built UI against isolated E2E gateway with synthetic fixture data |
| `node scripts/verify-research.mjs` | **9/9** briefs passed source/status/structure checks | Does not validate live Microsoft behavior |
| `node scripts/verify-deploy.mjs` | Static checks passed for Dockerfile, Compose, Helm, 2 workflows, Dependabot, examples | **No image build, Helm render, Compose up, or Actions run** |
| `node scripts/verify-docs.mjs` | Passed required docs/ADRs/links/claim checks | Automated structure checks, not a human editorial audit |
| `node scripts/verify-ui.mjs` | Typecheck, Vitest 17, Vite build, Server Release build, Playwright 12, 13 screenshots | No visual-regression baseline diff; screenshot files refreshed by E2E |
| `node scripts/verify-scorecard.mjs` | Passed scorecard/evidence/artifact consistency checks | Self-assessment not externally audited |
| `node scripts/verify-hygiene.mjs` | Passed after commit: clean tree, no tracked secrets/generated artifacts, existing commit | Test fixture keys are intentionally present and non-functional |
| Containers / Kubernetes / GitHub Actions / live Microsoft 365 | **Not run / unverified** | Explicitly not claimed |

## Critical-review findings addressed in this alpha

| Finding | Fix and evidence |
|---|---|
| OPA parity could diverge because policy input was serialized with numeric enums/omitted fields | Shared `PolicyEvaluationInput.SerializeRequest` (options/enum serializer) used by built-in/OPA paths; parity suite exercises a real OPA server and shared cases |
| Approval requests near expiry were only rejected lazily at read/consume time, leaving pending history stale | Added `ApprovalExpiryWorker` hosted sweep (30s, injected `TimeProvider`), idempotent `ExpireDueAsync`, `approval.expired` audit event; hosted-service assertion + MCP expiry sweep test |
| A write provider response failing output validation was mapped like a clean provider error, inviting unsafe retry | Write-path `ProviderException` after execution now marks approval/audit/result `Indeterminate` with explicit do-not-auto-retry guidance; Security test asserts one provider call, indeterminate status/failure code, and required fresh approval on replay |
| Clients could not be selected consistently in OPA (enum serialization); shadowed allow rules caused validator warning failures | Fixed serializer, simplified coverage check; Policy tests + 16/16 Rego tests pass |
| Identity normalization mismatches (Entra client GUID casing) and unnecessary user ID exposure | Normalize parsed GUID to lowercase; `ValidatedEntraToken.ToString()` omits user object ID; security tests use normalized IDs |
| Fluent `FluentProvider` layout class caused hidden full-screen portal overlay intercepting clicks | Removed layout class from provider; page styles own layout; E2E navigation/axe/actions pass |
| Fluent `TabList` injected Tabster dummy inputs (`tabindex=0`, `aria-hidden=true`) flagged by Axe on Policies | Replaced with plain roving-tabIndex button `role=tab` tabs, Arrow/Home/End keyboard handling and focus-visible styles; added keyboard assertions to the policy E2E; Axe passes on all six surfaces |
| Axe intermittently sampled a disabled→enabled Fluent primary button mid-transition (contrast 3.01) with little diagnostic detail | E2E now runs with `prefers-reduced-motion: reduce` (product collapses motion), waits for `networkidle` + two animation frames before scanning, and includes violating-node HTML in failures; WCAG surface test repeated 4× (4 passed) and full `verify-ui` passes 12/12 |
| Tool explorer argument reset raced tool selection, leaving previous arguments on the wrong tool | Synchronous `applyToolSelection` resets/fills args; E2E tool validation test passes |
| Policy history reversed server ordering; pending badge wrapping; mobile nav/button specificity; narrow overview table overflow | Removed client-side reverse; badge nowrap/flex; mobile header/button overrides; compact responsive columns; Playwright mobile/overflow checks + refreshed screenshots |
| Policy/data access was hard-wired to mock/Graph branches; providers could not be swapped by tests | Added `IProviderRegistry`/`ProviderRegistry` with provider resolution before approval creation; missing provider fails closed; fixture registry in tests |

## Highest-priority gaps before production

1. **Live Microsoft validation** of Entra tokens, OBO exchange, application credentials/app roles,
   all nine read tools, and both writes in a non-production tenant; record exact evidence.
2. **Runtime validation** of Dockerfile/Compose/Helm/CI on real infrastructure; pin images by
   digest, action SHAs, checksum OPA download; render/install chart and exercise OPA sidecar,
   ingress/TLS, network policy, backups/restore.
3. **Security assurance:** independent threat-model review/pen test, strict CSP without inline
   styles, DPoP/resource-bound tokens, external WORM audit sink/anchor, least-privilege deployment
   and PRM.
4. **Durability/scale:** EF migrations, PostgreSQL, distributed rate limit/coordination, tested
   backup/restore/DR; remove the single-replica constraint only with evidence.
5. **Operability:** retention/offboarding policy, cost/usage disclosure/metering, alerting, secret
   manager integration, automated SBOM/notice generation.
6. **Onboarding:** retire the temporary bootstrap-key step in favor of a reviewed initial-tenant
   provisioning path that works without broad local admin access.

See [ROADMAP.md](ROADMAP.md) for phases and exit criteria. **No production-readiness claim is made.**
