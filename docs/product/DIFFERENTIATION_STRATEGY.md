# Differentiation strategy

**Date:** 2026-12-19. Builds on [COMPETITIVE_ANALYSIS.md](COMPETITIVE_ANALYSIS.md). Each bet names
how it will be judged, so it can be dropped if it does not pay off.

## Position

> The safest way to let **non-Microsoft agents** act in Microsoft 365 — self-hosted, explainable,
> and narrower than the permissions Microsoft grants.

Three pillars, in priority order:

1. **Correct identity and approval** (table stakes for this audience, rare in the market).
2. **Explainable governance** (what can this agent do, why was this denied, what will this change).
3. **Microsoft 365 depth** (good tools for a few high-value jobs, plus Work IQ under policy).

## Bets

| # | Bet | Features | Why it differentiates | Success measure | Kill criterion |
|---|---|---|---|---|---|
| 1 | Argument-bound approvals with sensible friction | AGW-APR-002, AGW-APR-005, AGW-APR-006, AGW-TOOL-003 | No reviewed product binds approval to exact arguments; requester confirmation keeps drafts and self-mail fast | Median approval decision < 60 s in usability test; zero replay findings in pen test | Approvers bypass by granting broad policies (seen in audit) |
| 2 | Effective access and impact analysis | AGW-ADM-005, AGW-INNO-002, AGW-POL-009 | Answers the security team’s first question without reading Entra and JSON | Security reviewer answers 5 access questions in < 5 minutes | Table unused in usability sessions |
| 3 | Least-privilege application agents | AGW-SPO-003, AGW-AUTH-005, AGW-AGT-009 | Work IQ is delegated-only; app agents with `Sites.Selected` are approvable | One reference deployment with only `Sites.Selected` | Sites.Selected list operations fail in practice |
| 4 | Work IQ behind gateway policy | AGW-WIQ-001..003, AGW-INNO-004 | Organisation-owned allowlist, approval and audit in front of Work IQ | Work IQ `ask` validated in a licensed tenant with policy and audit | Licensing or terms prevent proxying |
| 5 | Authentication troubleshooter | AGW-ADM-004, AGW-TOOL-005 | Most real failures are consent, audience and scope mistakes | Time-to-first-call for a new admin < 15 min | — (low cost, keep) |
| 6 | Permission graph (later) | AGW-INNO-001 | Visual impact of consent changes | Used in ≥ 1 of 3 usability sessions unprompted | Effective-access table already answers the questions |

## Not differentiators (do not invest beyond parity)

HTTPS/OAuth discovery, tool enable/disable, generic OTel, a registry table, dashboards with KPI
cards, cost estimates. Microsoft and several open-source projects already provide them.

## Ideas reviewed and rejected

| Idea | Decision | Reason |
|---|---|---|
| LLM-generated policy recommendations | Won’t (AGW-INNO-009) | Puts a model in the loop of security policy; deterministic least-privilege suggestions from audit (AGW-INNO-003) give most of the value |
| Behavioural anomaly detection | Won’t (AGW-INNO-008) | Needs volume most self-hosted installs lack; SIEM export plus simple alerts (AGW-SEC-009) covers it |
| Cost attribution in currency | Won’t (AGW-INNO-010) | Graph has no per-call price; Work IQ billing lives in Microsoft tools |
| Agent activity replay | Reduced to per-correlation timeline (AGW-INNO-006) | Replaying calls re-executes writes; a read-only timeline gives the insight safely |
| Zero Trust readiness assessment | Reduced to a configuration posture report (AGW-INNO-007) | The gateway can only judge its own configuration |
