# Product vision

**Date:** 2026-12-19. Status of every capability named here is in
[FEATURE_INVENTORY.md](FEATURE_INVENTORY.md); priorities in [MOSCOW_PRIORITIZATION.md](MOSCOW_PRIORITIZATION.md).

## One sentence

Microsoft 365 Agent Gateway is the **self-hosted, governed Microsoft 365 tool plane for agents that
Microsoft’s own control plane does not govern** — local coding agents, self-hosted LLM agents and
custom MCP clients — with Entra-native identity, deny-by-default policy, argument-bound human
approval and a correlated audit trail.

## Why it should exist (and when it should not)

Microsoft now ships hosted Microsoft 365 MCP access (Work IQ MCP, GA June 2026) and a hosted
governance layer (Agent 365 Tooling Gateway, GA May 2026)
([EXISTING_SOLUTIONS.md](../research/EXISTING_SOLUTIONS.md)). The gateway is the better choice when
an organisation needs one or more of:

1. **Its own trust boundary** — execution, tokens and audit in its subscription, cluster or
   on-premises host.
2. **Clients outside Agent 365** — Claude Code, Codex, OpenCode, Hermes, local models over stdio,
   in-house MCP clients.
3. **Finer control than server or tool toggles** — per-agent, per-user, per-argument policy
   (recipient domains, site allowlists) and approval bound to exact arguments.
4. **Application-mode agents** that security teams can approve: least privilege
   (`Sites.Selected`), short-lived keys, emergency stop.

If an organisation only uses Microsoft-hosted agents and Microsoft-governed tools, Agent 365 is the
better default, and the documentation should say so.

## Who it serves

| Persona | Job to be done | What success looks like |
|---|---|---|
| Platform / identity engineer | Connect agents to Microsoft 365 without handing them broad Graph tokens | A new agent goes from registration to first governed call in under 15 minutes, with the client config generated |
| Security / compliance lead | Prove what agents can do and did | Answer "what can agent X do, for whom" and "who approved this send" from one screen, and export evidence |
| Approver (team lead, mailbox owner) | Decide on risky actions quickly and safely | See exactly what will be sent where, and approve or reject in under a minute |
| Developer building an agent | Call Microsoft 365 through MCP with predictable errors | Stable tool contracts, error codes with fixes, a local mock that behaves like Graph |

## Principles, made concrete

| Principle | Rule the product enforces |
|---|---|
| Security by default | Production refuses to start with insecure configuration (AGW-FND-001); writes always need approval |
| Identity correctness | One identity mode per connection; no fallback; the agent, the user and the application are separate principals ([IDENTITY_MODEL.md](../architecture/IDENTITY_MODEL.md)) |
| Standards | MCP 2026-07-28, OAuth 2.0 PRM, Entra as the only authorization server (DEC-003) |
| Central governance | One pipeline for every call; no raw Graph proxy (AGW-WONT-001) |
| Transparent execution | Every decision is audited with a reason code and correlation ID |
| Self-hosted | No hosted dependency besides Microsoft itself |
| Developer-friendly | One-command demo, mock provider with faults, generated client configs |
| Enterprise-ready | Key protection, RBAC, PostgreSQL, OpenTelemetry, signed releases — in that order |
| Extensible | New Microsoft providers behind the same pipeline; no third-party MCP aggregation (AGW-WONT-002) |
| User-friendly | Admin screens explain decisions in plain language; no raw OAuth tables as the primary view |

## What the product is not

- Not a general MCP proxy or aggregator (AGW-WONT-002).
- Not an agent framework, planner or memory store (AGW-WONT-006).
- Not an identity provider (AGW-WONT-010).
- Not a replacement for Microsoft’s permission enforcement: the gateway can only **narrow**
  what Entra and Microsoft 365 already permit.

## 1.0 definition

1.0 ships when the release gates in [QUALITY_SCORECARD.md](../planning/QUALITY_SCORECARD.md) pass:
all High and Medium findings in [SECURITY_REVIEW.md](../security/SECURITY_REVIEW.md) closed,
independent penetration test, live negative identity tests in at least two tenants, manual
accessibility audit, signed images with SBOM. The functional scope is the M1–M4 Must and Should set;
Work IQ, approvals at scale and PostgreSQL follow in 1.x (scope cut in [ESTIMATES.md](../planning/ESTIMATES.md#scope-cut-for-10)).
