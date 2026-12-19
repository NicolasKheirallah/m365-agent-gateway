# Engineering quality scorecard (audit, 2026-12-19)

This scorecard uses the brief’s weights. It is an **auditor’s judgement from source review and the
tests run on 2026-12-19** (`dotnet test` 90/90 passed; console Vitest 25/25 passed). Playwright,
OPA/Rego tests, Helm and container builds were **not** re-run, and no load or live tenant test was
run for this audit. The repository’s own self-assessment is the root
[QUALITY_SCORECARD.md](../../QUALITY_SCORECARD.md) (offline 8.6, live 3.0, production 3.0); this file
does not replace it (consolidation: TD-018).

Scores are 0–10. "Unverified" means the score rests on reading code, not on measurement.

| Metric | Weight | Current | Target | Verified? |
|---|---:|---:|---:|---|
| Security | 20% | 6.5 | 9.5 | Partly (tests run; no pen test) |
| Identity correctness | 15% | 7.0 | 9.5 | Partly (offline tests; one-tenant live runs by the maintainer) |
| Functional correctness | 12% | 7.5 | 9.5 | Partly |
| Reliability | 12% | 5.5 | 9.5 | **Unverified** |
| Architecture | 10% | 7.5 | 9.0 | Source review |
| Test quality | 10% | 7.5 | 9.0 | Tests run |
| API compatibility | 7% | 6.5 | 9.0 | Partly |
| UI/UX | 5% | 6.5 | 9.5 | Screenshots + source; no usability test |
| Performance | 4% | 5.0 | 9.0 | **Unverified** — nothing measured |
| Documentation | 3% | 8.0 | 9.0 | Read |
| Maintainability | 2% | 7.0 | 9.0 | Source review |
| **Weighted overall** | 100% | **≈ 6.8** | **≥ 9.2** | |

Weighted: 0.20·6.5 + 0.15·7.0 + 0.12·7.5 + 0.12·5.5 + 0.10·7.5 + 0.10·7.5 + 0.07·6.5 + 0.05·6.5 +
0.04·5.0 + 0.03·8.0 + 0.02·7.0 = 6.785.

## Release gates (independent of the overall score)

1.0 may not ship, whatever the weighted score, unless:

1. Security ≥ 9.0 **and** no open High or Medium finding in
   [SECURITY_REVIEW.md](../security/SECURITY_REVIEW.md).
2. Identity correctness ≥ 9.0 **and** live negative tests (CA/MFA denial, wrong tenant, guest,
   consent revoked) recorded in two tenants (AGW-AUTH-018).
3. Independent penetration test with all High findings fixed (AGW-SEC-008).
4. Manual accessibility audit with no blocker (AGW-UX-008).
5. Signed images, SBOM and provenance published (AGW-SEC-006, AGW-SEC-007).

## Per metric

### Security — 6.5 → 9.5

- **Evidence:** single pipeline, deny by default, strict schemas, exact-binding approvals, no raw
  proxy, outbound allowlist, CSP, pinned actions and images, hash-chained audit.
- **Weaknesses:** SR-01 admin tenant, SR-02 key ring, SR-03 separation of duties, SR-04–SR-10.
- **Required:** M1 work packages ([IMPLEMENTATION_PLAN.md](../architecture/IMPLEMENTATION_PLAN.md)), TOOL-003, pen test.
- **Verify:** threat tests TT-01..TT-30 all "Exists" ([THREAT_TEST_MATRIX.md](../security/THREAT_TEST_MATRIX.md)); pen test report.

### Identity correctness — 7.0 → 9.5

- **Evidence:** explicit modes, no fallback (tested), local JWT validation, OBO, Mode A PKCE; core
  flows live-validated in one private tenant ([LIVE_VALIDATION.md](../LIVE_VALIDATION.md)).
- **Weaknesses:** Mode A agent is user-asserted (SR-04); sovereign clouds broken (AUTH-011); no
  CAE (AUTH-004); no PRM (AUTH-003); negative paths live-unverified.
- **Verify:** AUTH-018 report; conformance suite (MCP-003).

### Functional correctness — 7.5 → 9.5

- **Evidence:** 11 tools exercised live at least once; contract tests offline.
- **Weaknesses:** search is OneDrive-only though named generally; no pagination; `requireApproval`
  defined but unused; `LastUsedAt` never written.
- **Verify:** recorded-response contract tests (TOOL-008); tool readiness preflight in a tenant.

### Reliability — 5.5 → 9.5 (unverified)

- **Evidence:** fail-closed policy, per-tool timeouts, indeterminate writes handled, WAL.
- **Weaknesses:** no Retry-After handling, no request deadline, in-memory limits, single node, no
  backup of key ring, no restore drill, global audit lock.
- **Verify:** soak test 24 h with fault injection (DX-004, PERF-001); restore drill (FND-006).

### Architecture — 7.5 → 9.0

- **Evidence:** modular monolith with clear Core/Infrastructure/Server split; ADRs.
- **Weaknesses:** AR-01..AR-12 ([ARCHITECTURE_REVIEW.md](../architecture/ARCHITECTURE_REVIEW.md)).
- **Verify:** AR items closed; provider interface used by two providers.

### Test quality — 7.5 → 9.0

- **Evidence:** 90 backend tests including signed-JWT, approval replay and OPA parity; 25 console
  unit tests; Playwright with axe; Rego tests.
- **Weaknesses:** 14 threats without tests; no fuzzing, property or mutation tests; no live
  negative tests; container and Helm not executed in CI.
- **Verify:** THREAT_TEST_MATRIX all covered; property tests for policy monotonicity.

### API compatibility — 6.5 → 9.0

- **Evidence:** MCP 2026-07-28 via official SDK; stdio bridge; tested with official TS SDK.
- **Weaknesses:** no PRM/challenges, no Origin check, no conformance suite, tool versions static,
  no admin API versioning or OpenAPI.
- **Verify:** MCP-003 suite; MCP-011 real clients in CI; OSS-002 policy.

### UI/UX — 6.5 → 9.5

- **Evidence:** Fluent v9, light/dark, command palette, honest evidence labelling.
- **Weaknesses:** [UX_AUDIT.md](../design/UX_AUDIT.md) top 12.
- **Verify:** three usability tasks; forced-colours baselines; manual AT audit.

### Performance — 5.0 → 9.0 (unverified)

- **Evidence:** none measured. Static review shows a global audit semaphore per call and per-call
  policy parsing.
- **Verify:** PERF-001 published p50/p95 gateway overhead and throughput per core.

### Documentation — 8.0 → 9.0

- **Evidence:** extensive, dated, honest docs; research with sources; ADRs.
- **Weaknesses:** several overlapping status documents (TD-018); regex-based doc checks.
- **Verify:** one status source; link checker passes.

### Maintainability — 7.0 → 9.0

- **Evidence:** analysers as errors, central package management, small dependency set.
- **Weaknesses:** 3,169-line global stylesheet; large page components (Policies 881 lines, Agents
  809); many verification scripts.
- **Verify:** stylesheet shrinking in CI; page components split under 400 lines.

## Critical review (brief §23)

| # | Question | Answer |
|---|---|---|
| 1 | Is the identity architecture correct? | Mostly. Modes are explicit and never fall back. Gaps: admin tenant (SR-01), Mode A agent assertion (SR-04), sovereign scope prefix |
| 2 | Delegated and application separated? | Yes, structurally (pipeline stage 2 + tool contracts). Console blurs it visually (Agents, Security) |
| 3 | Can an agent bypass authorization? | No path found in source. Residual: Mode A session usable by any agent the user picks (SR-04) |
| 4 | Can one tenant reach another’s data? | Not through tools (connection-bound). The admin plane is the gap (SR-01) |
| 5 | Are tokens handled securely? | Upstream yes (encrypted cache, no passthrough). At rest the key ring is unprotected (SR-02) |
| 6 | Can approvals be replayed? | No — single use with conditional consume (tested). Self-approval is possible (SR-03) |
| 7 | Are tools restricted enough? | Reads yes; writes lack argument constraints (SR-05) |
| 8 | Are Work IQ limits respected? | Yes — not implemented, and the plan keeps it delegated-only |
| 9 | Are we duplicating Microsoft controls? | Some risk: PRM must point to Entra (DEC-003); do not build own consent or MFA (AGW-WONT-010) |
| 10 | Too much infrastructure? | The 797-day full plan is too much. 1.0 is cut to 321 days (DEC-012); HA and Postgres after 1.0 |
| 11 | Becoming an orchestration platform? | Not now; AGW-WONT-006 and AGW-WONT-007 keep it out |
| 12 | Useful to real developers? | Unproven — no usage data. Usability sessions and the one-command demo are the test |
| 13 | Is the admin UI approachable? | Not yet (UX_AUDIT) |
| 14 | Overusing microservices? | No; stay a modular monolith (ADR 0001) |
| 15 | Are estimates realistic? | Medium confidence; live-tenant work and security review are the usual overruns ([ESTIMATES.md](ESTIMATES.md)) |
| 16 | Are security tests sufficient? | Strong on the pipeline; weak on admin plane, transport and fuzzing |
| 17 | Operational requirements complete? | No: backup of keys, restore drill, alerting, upgrade test are missing |
| 18 | Missing high-value M365 integrations? | Drafts, team discovery, tenant-wide search, people lookup, Sites.Selected — all M2 |
| 19 | What should be removed? | Cost panel, EnhancedAudit flag, repeated disclaimers, parity requirement for OPA (DEC-006), overlapping status docs |
| 20 | What would an enterprise security architect reject today? | Cross-tenant admin role, unencrypted key ring, self-approval, static non-expiring keys with tenant-wide app permissions, pasting tokens into a console |
