# Feature gap analysis by domain

**Date:** 2026-12-19. One section per brief domain (A–T). IDs drop the `AGW-` prefix for space;
each links to its record in [FEATURE_INVENTORY.md](FEATURE_INVENTORY.md). Security detail lives in
[SECURITY_REVIEW.md](../security/SECURITY_REVIEW.md) (SR-nn) and debt in
[TECHNICAL_DEBT.md](../planning/TECHNICAL_DEBT.md) (TD-nnn); this file only points to them.

## A. Gateway foundation (FND)

- **Existing:** liveness/readiness probes including policy engine (FND-002); EF migrations at startup (FND-005); request body limit; per-tool timeouts.
- **Missing:** fail-fast production validator (FND-001); enforced profiles; `DeploymentMode` is display-only (FND-004); backup/restore of DB **and** key ring (FND-006); upgrade/rollback rehearsal (FND-007).
- **Improve:** request deadline budget across stages (FND-010); stable error catalogue (FND-009); drain approved writes on shutdown (FND-003).
- **Debt:** TD-004 (`AllowBootstrapKey` C# default true).
- **Security:** SR-02 depends on backups including protected keys.
- **Dependencies:** AUTH-002 before FND-006.

## B. Authentication and identity (AUTH)

- **Existing:** local JWT validation (AUTH-012), OBO (AUTH-013), application credentials incl. managed identity (AUTH-014), Mode A sessions (AUTH-015). Core flows live-validated in one private tenant on 2026-12-19 ([LIVE_VALIDATION.md](../LIVE_VALIDATION.md)).
- **Missing:** admin home tenant (AUTH-001, SR-01); key-ring protection (AUTH-002); PRM and challenges (AUTH-003); CAE (AUTH-004); key expiry (AUTH-005); Mode A user assignment (AUTH-007, SR-04); console sign-in (AUTH-017); sovereign cloud profile (AUTH-011; broken today).
- **Improve:** bounded OBO cache (AUTH-008); credential hot reload (AUTH-009).
- **Security:** SR-01, SR-02, SR-04, SR-06, SR-11, SR-15, SR-16.
- **Dependencies:** AUTH-001 → SEC-001 → AUTH-017.

## C. Agent identity and registration (AGT)

- **Existing:** lifecycle create/disable/enable/revoke/rotate (AGT-001); per-agent allowed tools and tenants; one connection per agent (DEC-007).
- **Missing:** emergency stop (AGT-009); ownership (AGT-004); quotas (AGT-005); labels/trust tiers (AGT-006); client config export and onboarding wizard (AGT-007, AGT-008).
- **Debt:** `LastUsedAt` never written (AGT-002). The unused `EnhancedAudit` flag was removed (AGT-003).
- **Security:** agent credentials are possession-only bearer keys (AUTH-005, AUTH-006).

## D. MCP gateway (MCP)

- **Existing:** stateless Streamable HTTP via official SDK (MCP-001); stdio bridge (MCP-004); structured envelope (MCP-009); filtered `tools/list` (MCP-010).
- **Missing:** Origin validation (MCP-002, SR-07); conformance suite (MCP-003); real-client CI run (MCP-011); resources, prompts, progress, list-changed notifications (MCP-005..008, Could).
- **Security:** PRM absence blocks standards-based client discovery (AUTH-003).

## E. Tool registry and routing (TOOL)

- **Existing:** static reviewed catalogue with strict schemas (TOOL-001).
- **Missing:** argument constraints (TOOL-003, SR-05); untrusted-output marking (TOOL-004, SR-13); readiness preflight (TOOL-005); pagination (TOOL-006); contract tests from recorded responses (TOOL-008).
- **Debt:** every tool `1.0.0` (TOOL-002). Detail: [TOOL_ROUTING.md](../architecture/TOOL_ROUTING.md).

## F. Microsoft Graph (GRAPH)

- **Existing:** typed Graph SDK adapter for 11 tools (GRAPH-001).
- **Missing:** Retry-After and read retry (GRAPH-002); request-id correlation (GRAPH-003); tenant-wide file search (GRAPH-004; current search is OneDrive-only); people lookup (GRAPH-006); Planner (GRAPH-007/008); groups (GRAPH-009); batching (GRAPH-005).
- **Won’t:** delta and change notifications (WONT-004); require public webhooks and state the gateway should not own.
- **Debt:** static `HttpClient` over `HttpClientHandler` (PERF-006); error inner codes dropped (GRAPH-010).

## G. Work IQ (WIQ)

- **Existing:** research only ([WORK_IQ_LIMITATIONS.md](../research/WORK_IQ_LIMITATIONS.md)); `workIqDelegated` enum value; no code path.
- **Missing:** delegated upstream provider (WIQ-001); capability detection (WIQ-002); reviewed allowlist (WIQ-003); `retrieve` behind preview flag (WIQ-004); usage visibility (WIQ-005).
- **Constraints:** delegated only; admin consent for `WorkIQAgent.Ask`/`WorkIQ.Read`; tenant enablement and licensing; `retrieve` in preview. Application-only Work IQ is Won’t (WONT-003).

## H. SharePoint and OneDrive (SPO)

- **Existing:** site discovery and details (SPO-001), drives and file metadata (SPO-002).
- **Missing:** `Sites.Selected` for app mode (SPO-003; note search is not supported under it); lists (SPO-004); file text retrieval (SPO-005); label awareness (SPO-007); version history (SPO-008).
- **Approval-gated later:** upload (SPO-006). **Won’t:** delete and sharing links (WONT-005).

## I. Teams and Outlook (TMO)

- **Existing:** mail and calendar metadata (TMO-001), send email (TMO-002), channel post (TMO-009), all writes approval-gated.
- **Missing:** drafts (TMO-003, a reversible alternative to send); team/channel discovery (TMO-004; today agents must know IDs); free/busy (TMO-005); meeting creation (TMO-006); opt-in mail body (TMO-007); chat read (TMO-008).
- **Permissions:** [AUTHENTICATION_MATRIX.md](../architecture/AUTHENTICATION_MATRIX.md).

## J. Authorization and policy (POL)

- **Existing:** deny-by-default built-in evaluator (POL-001); OPA parity (POL-002); conditions incl. time windows (POL-011); immutable versions (POL-012); simulation.
- **Missing:** `requireApproval` (POL-003, defined but never produced); two-person review (POL-004); saved tests (POL-005); diff (POL-006); kill switch (POL-007); groups (POL-008); explanations (POL-009).
- **Detail:** [POLICY_ENGINE.md](../architecture/POLICY_ENGINE.md).

## K. Human approval (APR)

- **Existing:** exact binding, encryption, single use, expiry, indeterminate state (APR-001).
- **Missing:** self-approval block (APR-002, SR-03); pending cap (APR-003, SR-09); notifications (APR-004); requester confirmation (APR-005); rich preview (APR-006); delegation/escalation, two approvers, Teams cards (APR-007/008/010); indeterminate reconciliation (APR-009).
- **Decision:** web console first, Teams Adaptive Cards later (APR-010), because cards need a bot registration and add an inbound trust boundary.

## L. Security and threat protection (SEC)

- **Existing:** sanitisation and size caps (SEC-003); outbound host allowlist, no redirects (SEC-004).
- **Missing:** admin RBAC (SEC-001); bootstrap retirement (SEC-002); secret scanning (SEC-005); signed images and SBOM in releases (SEC-006/007); pen test (SEC-008); alerting (SEC-009); injection corpus (SEC-010); PII retention (SEC-011); pre-auth limiting (SEC-012).
- **Detail:** [THREAT_MODEL.md](../security/THREAT_MODEL.md), [THREAT_TEST_MATRIX.md](../security/THREAT_TEST_MATRIX.md).

## M. Observability and auditing (OBS)

- **Existing:** hash-chained audit with verify and bounded export (OBS-001); some OpenTelemetry.
- **Missing:** scalable chain with anchors (OBS-002); SIEM export (OBS-003); retention (OBS-004); stage spans (OBS-005); dashboards (OBS-006); streaming export (OBS-007).
- **Debt:** global semaphore and full-scan verify (PERF-002).

## N. Administration console (ADM)

- **Existing:** ten Fluent views (ADM-001), command palette, simulation, approvals.
- **Missing:** structured Policy Studio (ADM-002); connection wizard (ADM-003); auth troubleshooter (ADM-004); effective access (ADM-005); tenant view (ADM-006); entity search (ADM-007).
- **Won’t:** editable runtime settings (ADM-008); configuration stays in files and secrets stores.
- **Detail:** [SCREEN_BY_SCREEN_REVIEW.md](../design/SCREEN_BY_SCREEN_REVIEW.md).

## O. Fluent 2 and UX (UX)

- **Existing:** Fluent v9 components, light/dark themes, axe checks in Playwright.
- **Missing / broken:** forced-colors (UX-002); DataGrid (UX-003); nav rail height bug (UX-004); state system (UX-007); manual AT audit (UX-008); localisation (UX-010).
- **Debt:** 3,169-line global stylesheet with literal colours (UX-001).
- **Detail:** [FLUENT_2_REVIEW.md](../design/FLUENT_2_REVIEW.md).

## P. Deployment and operations (OPS)

- **Existing:** Dockerfile with pinned digests, Compose, Helm chart, OPA sidecar option, SBOM generation.
- **Missing:** container smoke in CI (OPS-001); Helm install test (OPS-002); PostgreSQL (OPS-003); distributed limits (OPS-004); HA (OPS-005); proxy/TLS references (OPS-006); Azure reference (OPS-007); egress NetworkPolicy (OPS-008, SR-14).

## Q. Performance and reliability (PERF)

- **Existing:** none measured. No load test has been run; every performance statement in these documents is unverified.
- **Missing:** load and soak harness (PERF-001); audit lock removal (PERF-002); lookup cache (PERF-003); per-agent concurrency (PERF-004); circuit breaker (PERF-005); pooled handler (PERF-006).

## R. Developer experience (DX)

- **Existing:** mock provider, seeded demo data, client compatibility notes, stdio bridge.
- **Missing:** one-command demo (DX-001); OpenAPI (DX-002); CLI (DX-003); fault injection (DX-004); error-code troubleshooting guide (DX-005); dev container (DX-006).

## S. Open source and maintainability (OSS)

- **Existing:** Apache-2.0, SECURITY.md, ADRs, pinned actions and images, CycloneDX inventory.
- **Missing:** release automation (OSS-001); compatibility policy (OSS-002); issue/PR templates (OSS-003); contributor checklist for tools (OSS-006).
- **Debt:** overlapping status documents and regex-based doc checks (OSS-004, OSS-005).

## T. Innovation (INNO)

Evaluated in [DIFFERENTIATION_STRATEGY.md](DIFFERENTIATION_STRATEGY.md). Keep: impact analysis
(INNO-002), capability report (INNO-004). Later: permission graph (INNO-001), least-privilege
suggestions (INNO-003), self-test (INNO-005), timeline (INNO-006), posture report (INNO-007).
Rejected: INNO-008, INNO-009, INNO-010.

## Research gaps

These limit confidence in the plan. Each needs evidence before the dependent item is built.

| Gap | Affects | How to close |
|---|---|---|
| External sources were not re-fetched for this audit; facts rely on briefs dated 2026-12-18 | All Microsoft and competitor claims | Re-verify before each milestone |
| Least-privilege permission for Microsoft Search driveItem queries | GRAPH-004 | Test in tenant with `Files.Read.All` only, then with `Sites.Read.All` |
| `Sites.Selected` behaviour for list and drive enumeration | SPO-003, SPO-004 | Live test with per-site grant |
| Work IQ: whether proxying through a gateway is permitted by terms and how billing attributes calls | WIQ-001, WIQ-005 | Read current terms; validate in licensed tenant |
| CAE behaviour for OBO-issued Graph tokens with `cp1` | AUTH-004 | Live test with a revoked session |
| Group overage handling cost via Graph | POL-008 | Measure in a tenant with > 200 groups per user |
| Conditional Access and MFA denial paths | AUTH-018 | Live negative tests in two tenants |
| Entra Agent ID licensing and token shape | AUTH-016 | Re-check when moving beyond preview |
| Real performance of the pipeline, OPA hop and audit lock | PERF-001, PERF-002 | Load test |
| How Claude Code, Codex and OpenCode handle PRM and challenges today | AUTH-003, MCP-011 | Run each client against a PRM-enabled build |
| Administrator usability of the current console | All ADM/UX items | Three task-based sessions with real administrators |
