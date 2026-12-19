# Phases

**Date:** 2026-12-19. Phase N delivers milestone MN from the inventory. Days are engineering days
for planned Must + Should items (all planned items in brackets) from [ESTIMATES.md](ESTIMATES.md).
Feature lists name the main items; the full list per milestone is in
[FEATURE_INVENTORY.md](../product/FEATURE_INVENTORY.md). Order inside a phase follows
[DEPENDENCY_GRAPH.md](../architecture/DEPENDENCY_GRAPH.md).

**Overlap rules:** Phase 2 and Phase 3 may overlap once Phase 1’s admin-plane packages (WP-1, WP-2)
are merged. Phase 4 front-end tokens work (UX-001) may start any time. Phases 5–8 start only after
1.0 (DEC-012), except research spikes (Work IQ terms, Sites.Selected behaviour) which should run
during Phase 2.

---

## Phase 0 — Research and audit (this document set)

| Field | Content |
|---|---|
| Objectives | Establish evidence-based status, risks and plan |
| Deliverables | 30 documents under `docs/`; inventory of 197 items |
| Exit criteria | Maintainer accepts or amends DEC-003, 004, 006, 009–012, 014–016, 018 |
| Remaining gaps | Sources not re-fetched; no usability, load or live tests in this audit ([FEATURE_GAP_ANALYSIS.md](../product/FEATURE_GAP_ANALYSIS.md#research-gaps)) |

## Phase 1 — Security and gateway foundation · M1 `0.2.0` · 51.5 (52) days

| Field | Content |
|---|---|
| Objectives | Make the gateway safe for a shared, single-organisation deployment |
| Features | AUTH-001, SEC-001, SEC-002, APR-002, APR-003, AGT-009, POL-007, AUTH-002, FND-001, FND-004, AUTH-003, MCP-002, MCP-003, AUTH-005, AUTH-007, OPS-001, SEC-005, SEC-012, AGT-002, AGT-003, UX-004, OSS-003 |
| Dependencies | None outside the phase |
| Order | WP-1 → WP-2 → WP-3/WP-4 in parallel → WP-5/WP-6 → WP-7 → WP-8 → WP-9 ([IMPLEMENTATION_PLAN.md](../architecture/IMPLEMENTATION_PLAN.md)) |
| Acceptance | Each WP’s tests; admin route-role matrix test; Production start fails on any insecure setting |
| Security requirements | No new default weakens Production; every admin action audited with role |
| Testing | Unit + integration for each WP; TT rows for SR-01..SR-10 move to "Exists"; TD-016 tests added |
| Risks | R-06 single maintainer; R-08 agent-generated changes in auth code |
| Exit | SR-01–SR-04, SR-06–SR-10 closed; CI runs container smoke; security review updated |
| Milestone | 0.2.0 |

## Phase 2 — Microsoft Graph and core tools · M2 `0.3.0` · 94 (94.5) days

| Field | Content |
|---|---|
| Objectives | Make the tools useful for everyday jobs and reliable under Graph behaviour |
| Features | TMO-003 drafts, TMO-004 discovery, GRAPH-006 people, GRAPH-004 search, SPO-003 Sites.Selected, GRAPH-002/003/010, TOOL-002/004/005/006/008, AUTH-004 CAE, AUTH-008/009/011, AUTH-018/019, FND-009/010, MCP-011, PERF-004/006, SEC-010, OBS-005, DX-001/004/005, OSS-001/002/006 |
| Dependencies | Phase 1 (AUTH-003 → AUTH-004; AUTH-001 → AUTH-019) |
| Order | Reliability first (GRAPH-002/003, FND-010, PERF-006) → contracts (TOOL-002, TOOL-008) → new read tools → TMO-003 → SPO-003 → live negative tests |
| Acceptance | Every tool has recorded-response tests; 429 honoured in tests; live report covers CA denial, wrong tenant, guest, consent revoked in two tenants |
| Security requirements | New tools are read-only except drafts; drafts need requester confirmation or approval |
| Testing | Contract tests, fault injection (DX-004), injection corpus (SEC-010) |
| Risks | R-01 live differences; Sites.Selected list behaviour |
| Exit | Live validation report v2 merged |
| Milestone | 0.3.0 |

## Phase 3 — Authorization and policy engine · M3 `0.4.0` · 57 (64.5) days

| Field | Content |
|---|---|
| Objectives | Express real organisational rules without code |
| Features | TOOL-003 constraints, POL-003 requireApproval, POL-008 groups, POL-005 tests, POL-006 diff, POL-009 explanations, POL-004 two-person review, POL-010 cache, INNO-002 impact, OBS-007, DX-002 OpenAPI, OSS-004/005 |
| Dependencies | Phase 1 (SEC-001 for POL-004) |
| Order | TOOL-003 → POL-003 → POL-008 → POL-005 → POL-009 → POL-006 → INNO-002 → POL-004 |
| Acceptance | "Internal mail only" policy denies external recipients; policy can require approval for a read; failing saved test blocks save |
| Security requirements | Property test: deny rules never widen access; approval never removable |
| Testing | Property tests; OPA restrict-only tests (DEC-006) |
| Risks | R-11 OPA parity cost |
| Exit | SR-05 closed |
| Milestone | 0.4.0 |

## Phase 4 — Fluent administration console · M4 `0.5.0` · 96 (102.5) days

| Field | Content |
|---|---|
| Objectives | An administrator new to MCP can connect, govern and audit agents unaided |
| Features | AUTH-017 sign-in, ADM-002 Policy Studio, ADM-003 wizard, ADM-004 troubleshooter, ADM-005 effective access, AGT-007/008/010, UX-001/002/003/005/006/007/009, APR-006, TOOL-010, ADM-006/007 |
| Dependencies | Phase 1 (AUTH-001, SEC-001), Phase 3 (policy v2 model), Phase 2 (TOOL-005) |
| Order | AUTH-017 → shell/IA + tokens → DataGrid → Approvals preview → Agents detail + effective access → wizard + troubleshooter → Policy Studio |
| Acceptance | Usability tasks in [DESIGN_IMPROVEMENTS.md](../design/DESIGN_IMPROVEMENTS.md#validation); no hex colours; forced-colours baselines |
| Security requirements | No tokens in web storage; server-side authorization for every action |
| Testing | Vitest, Playwright + axe, visual baselines light/dark/forced colours |
| Risks | R-09 approachability |
| Exit | Usability targets met |
| Milestone | 0.5.0 |

## Phase 5 — Work IQ and expanded Microsoft 365 · M5 · 81 (110) days · 1.x

| Field | Content |
|---|---|
| Objectives | Add Work IQ under gateway policy and the next Microsoft 365 jobs |
| Features | WIQ-001/002/003, INNO-004, SPO-004/005/007, TMO-005/006, GRAPH-007 (Could: WIQ-004/005, FND-008, GRAPH-008/009, SPO-006, TMO-007) |
| Dependencies | AUTH-007, TOOL-003, TOOL-004, TOOL-005 |
| Acceptance | Work IQ `ask` works in a licensed tenant through policy, approval (where configured) and audit; capability report explains unavailable features |
| Security | Delegated only; reviewed allowlist; output untrusted |
| Testing | Recorded Work IQ responses; live licensed tenant run |
| Risks | R-04 terms/billing; R-02 preview churn |
| Exit | Work IQ validation recorded |

## Phase 6 — Approvals and multi-agent operations · M6 · 35 (49) days · 1.x

| Field | Content |
|---|---|
| Objectives | Approvals that reach people and agents that have owners and budgets |
| Features | APR-004 notifications, APR-005 requester confirmation, APR-009 reconciliation, AGT-004 owners, AGT-005 quotas, AUTH-006 (Could: APR-007/008) |
| Dependencies | AUTH-017, SEC-001, APR-002 |
| Acceptance | Requester notified on decision; quota exhaustion returns a clear code |
| Security | Notification links carry no secrets and require sign-in |
| Testing | Approval security suite incl. notification spoofing |
| Exit | Approval security tests green |

## Phase 7 — Enterprise deployment and observability · M7 · 105 (118) days · 1.x

| Field | Content |
|---|---|
| Objectives | Run reliably for many users with evidence for operators and auditors |
| Features | OPS-003 PostgreSQL, OPS-004, OBS-002/003/004, SEC-009/011, FND-003/006/007, PERF-001/002, OPS-002/006/007, AUTH-010 (Could: OBS-006, OPS-008, PERF-003, PERF-005) |
| Dependencies | AUTH-002 (backups), AUTH-009 (secret references) |
| Acceptance | Restore drill passes; p95 gateway overhead published; SIEM receives events |
| Security | Retention honours PII minimisation |
| Testing | Load/soak, upgrade/rollback, restore |
| Exit | Published SLOs and operations runbook |

## Phase 8 — Advanced differentiation · M8 · (145) days, all Could · 1.x

| Field | Content |
|---|---|
| Objectives | Build only what usage evidence supports |
| Candidates | INNO-001 graph, INNO-003 least privilege, DX-003 CLI, MCP-005..008, INNO-005/006/007, AUTH-016, APR-010, TOOL-009, AGT-006, TOOL-007, GRAPH-005, SPO-008, TMO-008, DX-006 |
| Gate | Each item needs a user request or usability evidence before starting |

## Phase 9 — Production hardening and release · M9 · 31 (61) days

| Field | Content |
|---|---|
| Objectives | Prove 1.0 |
| Features | SEC-008 pen test, UX-008 manual a11y audit, SEC-006 signed images, SEC-007 SBOM in releases (Could: OPS-005 HA, UX-010 localisation) |
| Acceptance | Release gates in [QUALITY_SCORECARD.md](QUALITY_SCORECARD.md) |
| Note | For 1.0, Phase 9 runs after Phase 4; it repeats lightly for each 1.x release |
