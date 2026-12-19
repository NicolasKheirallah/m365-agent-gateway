# Estimates

**Date:** 2026-12-19. Generated from [FEATURE_INVENTORY.md](../product/FEATURE_INVENTORY.md); edit the
inventory, not these numbers.

## Size model

| Size | Range | Midpoint used |
|---|---|---:|
| XS | < 1 day | 0.5 |
| S | 1–3 days | 2 |
| M | 4–10 days | 7 |
| L | 2–4 weeks | 15 |
| XL | > 4 weeks | 30 |

Estimates are engineering days for one experienced .NET/React developer familiar with Entra, and
include tests and documentation for the item. They exclude live-tenant scheduling delays (consent,
licences, admin availability), which have historically dominated identity work.

Each item’s days are split across disciplines by domain profile (for example identity work is about
15% research, 40% backend, 15% security analysis, 20% testing). The split is a planning heuristic,
not a measurement.

## By milestone

{{EST_MILESTONES}}

## Delivery scenarios

Assumptions: 21 working days a month; one developer has 75% focus time; with coding agents, the
implementation share (about 55%) is 40% faster while research, security review and live integration
testing are not faster; a team of three has 70% focus each plus 15% coordination overhead.
**Coding agents do not remove security review or live-tenant testing**, which is why the agent
scenario saves roughly a fifth, not half.

| Scope | Days | One developer | One developer + coding agents | Team of three |
|---|---:|---:|---:|---:|
| Must only | {{MUST_DAYS}} | {{SOLO_MUST}} months | {{AGENT_MUST}} months | {{TEAM_MUST}} months |
| 1.0 scope (Must + Should in M1–M4) | {{CORE_DAYS}} | {{SOLO_CORE}} months | {{AGENT_CORE}} months | {{TEAM_CORE}} months |
| Must + all Should | {{MS_DAYS}} | {{SOLO_MS}} months | {{AGENT_MS}} months | {{TEAM_MS}} months |
| Everything planned (incl. Could) | {{ALL_DAYS}} | {{SOLO_ALL}} months | {{AGENT_ALL}} months | {{TEAM_ALL}} months |

The team-of-three figure assumes work can be parallelised. The identity critical path
(AGW-AUTH-001 → AGW-SEC-001 → AGW-AUTH-017) is sequential, so M1 does not get three times faster.

## Scope cut for 1.0

The full Should list is larger than one release can carry. 1.0 ships **all Musts plus the
{{CORE_COUNT}} items that are Must or Should and scheduled in M1–M4** ({{CORE_DAYS}} days), plus the
M9 release gates (pen test, accessibility audit, signed artifacts) that are Must. Work IQ (M5),
approvals at scale (M6), PostgreSQL and HA (M7) and differentiation (M8) move to 1.x unless a
sponsor funds a second track. This is recorded as DEC-012 in
[DECISION_LOG.md](DECISION_LOG.md).

## Confidence

- **High** for M1 and M3: code paths are known and testable offline.
- **Medium** for M2 and M4: depend on live tenant behaviour (Sites.Selected, Microsoft Search
  permissions) and on usability feedback.
- **Low** for M5: Work IQ was not exercised; licensing and enablement could add weeks.
- Historical calibration: the repository reached its current state in 89 commits; no velocity data
  per item exists, so these numbers are not calibrated against past delivery.

## Item detail

{{EST_DETAIL}}
