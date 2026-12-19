# Dependency graph and critical path

**Date:** 2026-12-19. Hard dependencies come from the `deps` column of the inventory
([FEATURE_INVENTORY.md](../product/FEATURE_INVENTORY.md)); the generator rejects unknown IDs.
Sequencing edges (dashed) are ordering choices, not technical requirements.

## Foundation and security (M1–M4)

```mermaid
flowchart TD
  subgraph M1["M1 0.2.0 Secure foundation"]
    AUTH001[AUTH-001 home-tenant admin] --> SEC001[SEC-001 admin RBAC]
    SEC001 --> SEC002[SEC-002 retire bootstrap key]
    AUTH001 --> SEC002
    AGT009[AGT-009 emergency stop] --> POL007[POL-007 tool kill switch]
    APR002[APR-002 no self-approval]
    APR003[APR-003 pending cap]
    AUTH002[AUTH-002 key ring encryption] -.-> FND001[FND-001 config validator]
    FND001 --> FND004[FND-004 enforced profiles]
    FND001 -.-> OPS001[OPS-001 container smoke in CI]
    AUTH003[AUTH-003 PRM + challenges]
    MCP002[MCP-002 Origin check]
    MCP003[MCP-003 conformance suite]
    AUTH005[AUTH-005 key expiry]
    AUTH007[AUTH-007 Mode A assignment]
  end
  subgraph M2["M2 0.3.0 Graph core"]
    AUTH003 --> AUTH004[AUTH-004 CAE / claims]
    AUTH001 --> AUTH019[AUTH-019 guest rules]
    TOOL004[TOOL-004 untrusted output] --> SEC010[SEC-010 injection corpus]
    TOOL005[TOOL-005 readiness preflight]
    TOOL002[TOOL-002 tool versions] --> OSS002[OSS-002 compat policy]
    FND009[FND-009 error catalogue] --> DX005[DX-005 troubleshooting guide]
    OPS001 --> DX001[DX-001 one-command demo]
    SPO003[SPO-003 Sites.Selected]
    AUTH018[AUTH-018 live negative tests]
  end
  subgraph M3["M3 0.4.0 Policy v2"]
    TOOL003[TOOL-003 argument constraints] -.-> POL003[POL-003 requireApproval]
    SEC001 --> POL004[POL-004 two-person review]
    POL005[POL-005 saved tests] --> INNO002[INNO-002 impact analysis]
    POL008[POL-008 group targeting]
  end
  subgraph M4["M4 0.5.0 Console v2"]
    AUTH001 --> AUTH017[AUTH-017 console Entra sign-in]
    SEC001 --> AUTH017
    POL005 --> ADM002[ADM-002 Policy Studio builder]
    POL006[POL-006 diff view] --> ADM002
    TOOL005 --> ADM003[ADM-003 connection wizard]
    TOOL005 --> ADM005[ADM-005 effective access]
    UX001[UX-001 Fluent tokens] --> UX002[UX-002 forced colours]
    AGT007[AGT-007 client config export] --> AGT008[AGT-008 onboarding wizard]
  end
```

## Expansion and enterprise (M5–M9)

```mermaid
flowchart TD
  AUTH007[AUTH-007] --> WIQ001[WIQ-001 Work IQ provider]
  TOOL003[TOOL-003] --> WIQ001
  WIQ002[WIQ-002 capability detection] --> WIQ001
  WIQ001 --> WIQ003[WIQ-003 reviewed allowlist]
  WIQ002 --> INNO004[INNO-004 tenant capability report]
  TOOL005[TOOL-005] --> INNO004
  SPO007[SPO-007 label awareness] --> SPO005[SPO-005 file text retrieval]
  TOOL004[TOOL-004] --> SPO005
  TMO005[TMO-005 free/busy] --> TMO006[TMO-006 meeting create]
  TOOL003 --> TMO006
  AUTH017[AUTH-017] --> APR005[APR-005 requester confirmation]
  APR002[APR-002] --> APR005
  SEC001[SEC-001] --> APR004[APR-004 notifications]
  APR004 --> APR010[APR-010 Teams cards]
  AUTH002[AUTH-002] --> FND006[FND-006 backup/restore]
  OPS003[OPS-003 PostgreSQL] --> OPS004[OPS-004 distributed limits]
  OPS004 --> OPS005[OPS-005 HA]
  OBS002[OBS-002 scalable audit chain] --> PERF002[PERF-002 remove global audit lock]
  OBS002 --> OBS004[OBS-004 retention] --> SEC011[SEC-011 PII minimisation]
  OBS003[OBS-003 SIEM export] --> SEC009[SEC-009 security alerting]
  AUTH009[AUTH-009 credential hot reload] --> AUTH010[AUTH-010 secret references] --> OPS007[OPS-007 Azure reference]
  OSS001[OSS-001 release automation] --> SEC006[SEC-006 signed images]
  OSS001 --> SEC007[SEC-007 SBOM in releases]
  ADM005[ADM-005] --> INNO001[INNO-001 permission graph]
  AUTH005[AUTH-005] --> AUTH006[AUTH-006 private_key_jwt / mTLS] --> AUTH016[AUTH-016 Entra Agent ID]
```

## Critical path to a secure MVP (end of M4)

```text
AUTH-001 ─► SEC-001 ─► AUTH-017 ─► ADM-002 / ADM-004 / ADM-005 ─► UX-008 (manual a11y, M9 gate)
   (S)        (M)        (M)            (L / M / M)
```

Roughly 2 + 7 + 7 + 15 ≈ 31 engineering days on the identity/admin chain before the console
work it unlocks. Everything else in M1–M4 can run beside it.

## Parallel tracks

| Track | Items | Needs from other tracks |
|---|---|---|
| A. Admin trust | AUTH-001, SEC-001, SEC-002, AUTH-017, POL-004 | — |
| B. Runtime safety | AGT-009, POL-007, APR-002, APR-003, MCP-002, AUTH-005, SEC-012 | None |
| C. Platform hygiene | AUTH-002, FND-001, FND-004, OPS-001, SEC-005, OSS-003 | None |
| D. MCP compliance | AUTH-003, MCP-003, AUTH-004, MCP-011 | None |
| E. Graph core | GRAPH-002/003/004/006/010, TMO-003/004, SPO-003, TOOL-002/004/005/006/008 | AUTH-011 before any sovereign work |
| F. Policy v2 | TOOL-003, POL-003/005/006/008/009, INNO-002 | Track A for POL-004 |
| G. Console | UX-001/003/004/005/007, ADM-002..005, AGT-007/008/010 | Track A (AUTH-017), F (ADM-002), E (TOOL-005) |

A single developer should run A → F → G with B and C interleaved as small tasks. A team of three can
take A + G, B + C + D, and E + F.

## Blockers that must not be bypassed

1. Do not start Work IQ (WIQ-001) before AUTH-007 and TOOL-003: Work IQ answers can carry content
   from anywhere in the tenant, so per-user assignment and output constraints come first.
2. Do not add any new write tool before TOOL-003 (constraints) and APR-002 (no self-approval).
3. Do not add a second replica before OPS-003 and OPS-004.
4. Do not publish a 1.0 image before SEC-006/007 and the external pen test (SEC-008).
