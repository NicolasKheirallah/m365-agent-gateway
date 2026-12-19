# Risk register

**Date:** 2026-12-19. Product, delivery and dependency risks. Security threats are in
[THREAT_MODEL.md](../security/THREAT_MODEL.md); this register covers what could make the plan fail.

Likelihood and impact: H / M / L. Owner is a role, to be assigned.

| ID | Risk | L | I | Trigger / signal | Mitigation | Owner |
|---|---|:-:|:-:|---|---|---|
| R-01 | Live-tenant behaviour differs from fixtures (consent, CA, throttling, Sites.Selected) | H | H | Live runs fail where offline tests pass | AGW-AUTH-018 early (M2); recorded-response tests (AGW-TOOL-008); keep "live-unverified" labels honest | Identity lead |
| R-02 | Microsoft API or permission changes (Graph beta/v1.0, Work IQ preview) | M | M | Deprecation notices; preview changes | Use v1.0 only; Work IQ preview behind flag (AGW-FND-008); re-verify research before each milestone | Maintainer |
| R-03 | Microsoft closes the gap (Agent 365 BYO servers, finer tool policy, self-host options) | M | H | Agent 365 release notes | Focus on non-Microsoft clients, argument-level policy, app-mode least privilege; re-check positioning each milestone ([COMPETITIVE_ANALYSIS.md](../product/COMPETITIVE_ANALYSIS.md)) | Product |
| R-04 | Work IQ cannot be proxied (terms, licensing, billing attribution) | M | M | Terms review; licensed-tenant test | Validate before M5 build; fall back to Graph-only tools | Product |
| R-05 | Scope creep toward generic gateway or agent platform | M | H | New requests for aggregation, orchestration | Won’t list; DEC-010; review each new feature against [PRODUCT_VISION.md](../product/PRODUCT_VISION.md) | Maintainer |
| R-06 | Single maintainer; bus factor of one | H | H | Review backlog grows | Contributor docs (AGW-OSS-006), templates, small work packages ([IMPLEMENTATION_PLAN.md](../architecture/IMPLEMENTATION_PLAN.md)) | Maintainer |
| R-07 | Estimates too low (live testing, security review) | H | M | M1 overruns by > 30% | Re-estimate after M1; keep the 1.0 cut (DEC-012) | Maintainer |
| R-08 | Coding agents produce plausible but insecure changes | M | H | Security tests weakened or skipped | Test-first packages; required review on auth, policy, approval files (CODEOWNERS); no test deletions without review | Maintainer |
| R-09 | Administrators find the console too technical | M | M | Usability tasks fail | M4 redesign; usability sessions before and after | Design |
| R-10 | No tenant for multi-tenant and guest testing | M | M | AUTH-018/019 blocked | Microsoft 365 developer tenants; document what stays unverified | Identity lead |
| R-11 | OPA parity cost slows policy work | M | L | Policy PRs double in size | DEC-006 | Maintainer |
| R-12 | SQLite limits hit by audit volume | L | M | DB > several GB; slow verify | Retention (AGW-OBS-004), checkpoints (AGW-OBS-002), PostgreSQL in 1.x | Ops |
| R-13 | Supply-chain compromise of a dependency or base image | L | H | Advisory | Pinned digests and SHAs (done), Dependabot, SBOM, signed images (AGW-SEC-006) | Maintainer |
| R-14 | Entra Agent ID changes the expected agent identity model | M | M | GA announcement | Keep agent identity behind one abstraction; AGW-AUTH-016 as Could | Identity lead |
| R-15 | Prompt injection via Microsoft 365 content causes harmful writes | M | H | Approvals for odd recipients | Approvals with rich preview, recipient constraints, untrusted-output marking (AGW-TOOL-004, AGW-TOOL-003, AGW-APR-006) | Security |
