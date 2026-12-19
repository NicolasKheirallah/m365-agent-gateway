# Competitive analysis

**Date:** 2026-12-19. **Source:** [docs/research/EXISTING_SOLUTIONS.md](../research/EXISTING_SOLUTIONS.md)
(primary sources accessed 2026-12-18). Not re-verified for this audit; no product was installed or
tested. Cells say "not documented" when the reviewed documentation did not show a capability — that
is not proof the capability is absent.

## Comparison

Legend: ● documented, ◐ partial / preview / generic, ○ not documented in reviewed sources.

| Capability | This gateway (today) | Work IQ MCP | Agent 365 Tooling Gateway | Microsoft MCP Gateway | Agent Router | IBM ContextForge | Kong AI MCP Proxy | Docker MCP Gateway |
|---|---|---|---|---|---|---|---|---|
| Microsoft 365 data coverage | ◐ 11 tools | ● broad, generic path tools + `ask` | ◐ via governed servers | ○ | ○ | ○ | ○ | ○ |
| MCP 2026-07-28 stateless | ● | ● | ● (for supported servers) | ● | ◐ (older revisions in docs) | ◐ | ◐ | ◐ |
| Entra OBO to Graph | ● | ● (inside its service) | ● (first-party) | ○ | ○ | ○ | ○ | ○ |
| Application-mode access | ● | ○ (delegated only) | — | — | — | — | — | — |
| Per-agent, per-tool deny-by-default | ● | ◐ tenant policy | ◐ server/tool toggles | ◐ app roles | ● CEL/JWT tool filters | ● virtual servers | ◐ plugins | ● allowlists |
| Argument-level constraints | ○ (planned AGW-TOOL-003) | ○ | ○ | ○ | ◐ CEL on claims | ○ | ○ | ○ |
| Human approval bound to exact arguments | ● | ○ | ◐ registration approval | ○ | ○ | ○ | ○ | ○ |
| Correlated audit (identity → policy → Graph) | ● in-DB hash chain | ◐ Microsoft logs | ● Defender / Purview | ◐ OTel | ◐ OTel | ◐ OTel | ◐ | ◐ |
| Self-hosted | ● | ○ hosted | ○ hosted | ● Kubernetes | ● | ● | ● | ● |
| Multi-server aggregation | ○ by design | — | ● | ● | ● | ● | ● | ● |
| Admin UI | ● Fluent v9 | M365 admin center | M365 admin center | ● React portal | ○ | ● | ● | ● Desktop |
| Licence | Apache-2.0 | Commercial (Copilot licence / PAYG) | Commercial (per user) | MIT | Apache-2.0 | Apache-2.0 | Mixed | Mixed |

## What the gateway must match

1. Current MCP transport and authorization behaviour (PRM, challenges, Origin): AGW-AUTH-003,
   AGW-MCP-002, AGW-MCP-003. Microsoft MCP Gateway and Work IQ already do this.
2. OpenTelemetry traces and SIEM export: AGW-OBS-003, AGW-OBS-005.
3. A real RBAC model for administrators: AGW-SEC-001.
4. Signed images and SBOM: AGW-SEC-006, AGW-SEC-007.

## What it should exceed

1. **Approval correctness** — exact binding, single use, self-approval block, requester
   confirmation for low-risk writes (AGW-APR-002, AGW-APR-005). No reviewed product documents an
   argument-bound approval workflow.
2. **Argument constraints for Microsoft 365 writes** — recipient domains, site and team allowlists
   (AGW-TOOL-003).
3. **Explainability** — effective access per agent, decision explanations, auth troubleshooter
   (AGW-ADM-004, AGW-ADM-005, AGW-POL-009).

## Unique capabilities worth building

- Least-privilege **application-mode** agents with `Sites.Selected` (AGW-SPO-003) plus key expiry
  and emergency stop — Work IQ cannot serve app-only agents at all.
- **Work IQ behind gateway policy** (AGW-WIQ-001): Work IQ’s power with the organisation’s own
  per-agent allowlist, approval and audit.
- **Tenant capability report** (AGW-INNO-004): what Graph and Work IQ features this tenant can use,
  and why not.

## Better handled elsewhere

| Need | Use instead |
|---|---|
| Aggregating many third-party MCP servers | Microsoft MCP Gateway, Agent Router, ContextForge |
| Governance of Microsoft-hosted agents in Copilot | Agent 365 |
| OAuth authorization server for non-Entra users | Entra / Keycloak / Auth0 — not the gateway |
| Generic API rate limiting and WAF | Reverse proxy, APIM, Front Door |
| Token vault for non-Microsoft SaaS | Auth0 Token Vault or similar |

## Positioning risk

The gap is time-bound. Agent 365’s bring-your-own server support is in preview and Microsoft is
adding per-tool control. The gateway’s defensible ground is self-hosting, non-Microsoft clients,
argument-level policy and approvals, and app-mode least privilege. Re-check the Agent 365 and Work
IQ documentation before each milestone (R-03 in [RISK_REGISTER.md](../planning/RISK_REGISTER.md)).

## Divergence from the research brief

The research brief suggests cross-server governance of third-party MCP servers as a
differentiator. This audit recommends against it for now (AGW-WONT-002, DEC-010): it turns the
gateway into a generic aggregator where several mature projects already compete, and it brings
tool-poisoning risk the current static catalogue avoids. Revisit only after 1.0 and only for
servers that are themselves Microsoft endpoints.
