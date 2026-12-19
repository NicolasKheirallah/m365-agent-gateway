# Roadmap (audit proposal)

**Date:** 2026-12-19. Proposed sequence from the audit. The root [ROADMAP.md](../../ROADMAP.md)
records shipped work and current status; once accepted, this plan should replace its forward-looking
part (TD-018). Phase detail: [PHASES.md](PHASES.md). Effort: [ESTIMATES.md](ESTIMATES.md).

```mermaid
gantt
  dateFormat  X
  axisFormat  %s
  title Engineering days, one developer + coding agents (indicative order, not dates)
  section 1.0
  M1 Secure foundation      :m1, 0, 52
  M2 Graph core             :m2, after m1, 94
  M3 Policy v2              :m3, after m1, 64
  M4 Console v2             :m4, after m3, 102
  M9 1.0 release gates      :m9, after m4, 31
  section 1.x
  M5 Work IQ and M365       :m5, after m9, 110
  M6 Approvals and agents   :m6, after m9, 49
  M7 Enterprise deployment  :m7, after m9, 118
  M8 Differentiation        :m8, after m7, 145
```

M2 and M3 can overlap once M1’s admin-plane work is merged; M4 starts with console sign-in (AUTH-017)
and needs the policy v2 data model from M3. The chart shows planned days per milestone in the order work can start; bars are
not calendar time.

## Release line

| Release | Theme | Headline outcomes | Gate |
|---|---|---|---|
| 0.2.0 (M1) | Secure foundation | Home-tenant admins with roles; encrypted key ring; emergency stop and tool kill switch; no self-approval; pending caps; Origin, PRM and challenges; key expiry; Mode A user assignment; config validator; container smoke in CI | SR-01–04 and SR-06–10 closed with tests |
| 0.3.0 (M2) | Graph core | Drafts; team/channel discovery; people lookup; tenant-wide search; Sites.Selected; Retry-After; request IDs; pagination; untrusted-output marking; readiness preflight; live negative identity tests; release automation | Live validation report v2 (two tenants) |
| 0.4.0 (M3) | Policy v2 | Argument constraints; `requireApproval`; Entra groups; saved tests; diffs; explanations; impact analysis; two-person review | Policy property tests green |
| 0.5.0 (M4) | Console v2 | Entra sign-in; connection wizard; auth troubleshooter; Policy Studio builder; effective access; agent detail and onboarding; Fluent tokens; forced colours; DataGrid; new IA | Usability tasks met; forced-colours baselines |
| 1.0.0 (M9 gates) | GA | Pen test, manual a11y audit, signed images + SBOM, upgrade test | [QUALITY_SCORECARD.md](QUALITY_SCORECARD.md) release gates |
| 1.1 (M5) | Work IQ and M365 expansion | Work IQ ask/read behind policy; capability report; lists; file text with label checks; meetings; Planner read | Validated in a licensed tenant |
| 1.2 (M6) | Approvals at scale | Notifications; requester confirmation; reconciliation; quotas; ownership | Approval security suite |
| 1.3 (M7) | Enterprise deployment | PostgreSQL; distributed limits; SIEM export; audit retention; alerts; Azure reference; Helm tests; load tests with SLOs | Restore drill; published SLOs |
| 1.4+ (M8) | Differentiation | Permission graph; least-privilege suggestions; CLI; MCP resources/prompts; timeline; posture report | Usage evidence |

## What is deliberately not on the roadmap

See the Won’t table in [MOSCOW_PRIORITIZATION.md](../product/MOSCOW_PRIORITIZATION.md): raw Graph
proxy, third-party MCP aggregation, app-only Work IQ or mail send, change notifications, delete and
sharing tools, orchestration, A2A server, admin-authored Rego, elicitation-as-approval, Entra
reimplementation, editable runtime settings, anomaly detection, LLM-written policy, currency cost.
