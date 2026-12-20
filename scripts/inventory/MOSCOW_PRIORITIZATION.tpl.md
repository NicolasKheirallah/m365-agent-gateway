# MoSCoW prioritization

**Date:** 2026-12-19 · **Baseline:** `0.1.0-alpha` at `aa1a6dc` · **Classified items:** {{MOSCOW_COUNTS}}

Item details, evidence and scores live in [FEATURE_INVENTORY.md](FEATURE_INVENTORY.md). This file is
the decision view: what we build, in what order, and what we deliberately do not build.

## Executive summary

### Current maturity

An **honest, well-tested alpha with a narrow scope**. The gateway exposes 11 reviewed Microsoft 365
tools over a stateless MCP endpoint, with three explicit identity modes (interactive delegated,
On-Behalf-Of, application), a deny-by-default policy engine, exact-argument single-use approvals for
every write and a hash-chained audit trail. 90 backend tests and 25 console unit tests passed when
re-run for this audit; core identity paths were validated in one private tenant on 2026-12-19.
It is single-node, single-tenant in practice, and not production-ready, which its own documentation
already states.

### Major strengths

1. **Approval integrity** ([AGW-APR-001](FEATURE_INVENTORY.md#agw-apr-001)): canonical argument
   hashing, encryption at rest, binding to identity, policy version and tool version, conditional
   single consumption, and `Indeterminate` handling for uncertain writes. Better than any reviewed
   competitor’s documented approval model.
2. **Identity discipline**: no fallback between modes, agent keys refused for OBO/delegated
   connections, tokens never returned to agents.
3. **Safe execution path**: one pipeline, compile-time tool catalogue, strict schemas, output
   sanitization, no raw Graph proxy.
4. **Evidence culture**: research briefs with primary sources, recorded live validation, explicit
   "not verified" labels.

### Major weaknesses

1. **The administrative plane trusts too broadly.** One admin role, no tenant pinning, no
   separation of duties, and a static bootstrap key that never retires.
2. **Secrets at rest depend on an unprotected key ring** stored beside the database.
3. **Scope is thin for real agent work**: 11 tools, no people lookup, no drafts, no Teams discovery,
   OneDrive-only search, no pagination.
4. **Onboarding requires Entra expertise**: raw-token console login, JSON policy editing, no
   consent preflight, no troubleshooter.
5. **Operations are single-node and unexercised**: containers and Helm never run; no backup
   automation; audit growth unbounded.

### Critical security findings (detail in [SECURITY_REVIEW.md](../security/SECURITY_REVIEW.md))

| ID | Finding | Severity | Fix |
|---|---|---|---|
| SR-01 | Admin role accepted from any allowed tenant, including customer tenants | **High** (Critical if the API app is multi-tenant) | [AGW-AUTH-001](FEATURE_INVENTORY.md#agw-auth-001) |
| SR-02 | Data Protection keys unencrypted on the database volume | **High** | [AGW-AUTH-002](FEATURE_INVENTORY.md#agw-auth-002) |
| SR-03 | Approver may approve their own request; one role does everything | **High** | [AGW-APR-002](FEATURE_INVENTORY.md#agw-apr-002), [AGW-SEC-001](FEATURE_INVENTORY.md#agw-sec-001) |
| SR-04 | Any tenant user can mint a Mode A session for any Mode A agent | **Medium** | [AGW-AUTH-007](FEATURE_INVENTORY.md#agw-auth-007) |
| SR-05 | No recipient constraints on `m365_send_email` | **Medium** | [AGW-TOOL-003](FEATURE_INVENTORY.md#agw-tool-003) |
| SR-06 | Non-expiring bearer agent keys unlock tenant-wide app permissions | **Medium** | [AGW-AUTH-005](FEATURE_INVENTORY.md#agw-auth-005), [AGW-SPO-003](FEATURE_INVENTORY.md#agw-spo-003) |

### Most important missing capabilities

Admin RBAC and tenant pinning, emergency stop, MCP Protected Resource Metadata, argument
constraints, Entra sign-in for the console, consent preflight and troubleshooting, Teams discovery,
mail drafts, people lookup, and Microsoft Search-backed file search.

### Recommended product direction

Be **the governed Microsoft 365 tool plane for self-hosted and non-Microsoft agents**: deep,
reviewed Microsoft 365 tools with correct identity and human control, not a general MCP gateway and
not an agent platform. Integrate with Microsoft’s own surfaces (Work IQ as an upstream provider,
Entra Agent ID as an identity option) instead of competing with Agent 365 on breadth. The detailed
argument is in [DIFFERENTIATION_STRATEGY.md](DIFFERENTIATION_STRATEGY.md).

## Must have

Without these the gateway is not safe to put in front of real tenant data or not usable by the
clients it targets. Sorted by score inside the class.

{{MUST_TABLE}}

## Should have

High value for usability, governance and operations. The list is long on purpose; the 1.0 scope in
[ESTIMATES.md](../planning/ESTIMATES.md#scope-cut-for-10) keeps only the Shoulds scheduled for M1–M4
and defers the rest.

{{SHOULD_TABLE}}

## Could have

{{COULD_TABLE}}

## Won't have for now

{{WONT_TABLE}}

## Shipped baseline (keep, do not regress)

{{DONE_TABLE}}

## Top 20 improvements to existing functionality

| # | ID | Improvement | Why now |
|---:|---|---|---|
| 1 | [AGW-AUTH-002](FEATURE_INVENTORY.md#agw-auth-002) | Protect the key ring that encrypts approvals and Mode A caches | Encryption at rest is currently ineffective on Linux |
| 2 | [AGW-APR-002](FEATURE_INVENTORY.md#agw-apr-002) | Refuse self-approval | One-line authorization gap in the best feature |
| 3 | [AGW-AUTH-005](FEATURE_INVENTORY.md#agw-auth-005) | Agent key expiry and network binding | Per-key expiry shipped; per-agent network binding and rotation reminders missing |
| 4 | [AGW-SEC-002](FEATURE_INVENTORY.md#agw-sec-002) | Retire the bootstrap key after first Entra admin | Removes the most valuable static secret |
| 5 | [AGW-POL-003](FEATURE_INVENTORY.md#agw-pol-003) | Make `RequireApproval` a real policy outcome | Dead enum today |
| 6 | [AGW-MCP-003](FEATURE_INVENTORY.md#agw-mcp-003) | Protocol conformance suite incl. negative cases | Protects every client at once |
| 7 | [AGW-GRAPH-004](FEATURE_INVENTORY.md#agw-graph-004) | File search across SharePoint, not just OneDrive | Tool does less than its name says |
| 8 | [AGW-TOOL-005](FEATURE_INVENTORY.md#agw-tool-005) | Consent/permission preflight per connection | Turns first-call failures into setup-time checks |
| 9 | [AGW-APR-006](FEATURE_INVENTORY.md#agw-apr-006) | Rendered approval preview with external-recipient warning | Reviewers approve raw JSON today |
| 10 | [AGW-GRAPH-002](FEATURE_INVENTORY.md#agw-graph-002) | Honour Graph `Retry-After` | Throttling compliance |
| 11 | [AGW-AUTH-011](FEATURE_INVENTORY.md#agw-auth-011) | Fix or disable sovereign-cloud connections | Broken today |
| 12 | [AGW-AUTH-008](FEATURE_INVENTORY.md#agw-auth-008) | Bound the OBO token cache | Memory growth per user |
| 13 | [AGW-OPS-001](FEATURE_INVENTORY.md#agw-ops-001) | Run the container in CI | Image never executed |
| 14 | [AGW-OBS-005](FEATURE_INVENTORY.md#agw-obs-005) | Stage-level spans | Overhead vs Graph latency is invisible |
| 15 | [AGW-UX-005](FEATURE_INVENTORY.md#agw-ux-005) | Action-first Overview | First screen restates counters |
| 16 | [AGW-UX-001](FEATURE_INVENTORY.md#agw-ux-001) | Fluent tokens instead of literal colours | Theming and high contrast |
| 17 | [AGW-TOOL-002](FEATURE_INVENTORY.md#agw-tool-002) | Real per-tool versions | Approval binding depends on it |
| 18 | [AGW-AGT-002](FEATURE_INVENTORY.md#agw-agt-002) | Write `LastUsedAt` | Always-empty column |
| 19 | [AGW-PERF-002](FEATURE_INVENTORY.md#agw-perf-002) | Take the audit lock off the hot path | All calls serialise on one semaphore |
| 20 | [AGW-OSS-004](FEATURE_INVENTORY.md#agw-oss-004) | One source of truth for status | Six documents restate the same claims |

## Top 20 missing features

| # | ID | Feature |
|---:|---|---|
| 1 | [AGW-AUTH-001](FEATURE_INVENTORY.md#agw-auth-001) | Admin home-tenant pinning |
| 2 | [AGW-SEC-001](FEATURE_INVENTORY.md#agw-sec-001) | Admin RBAC (Administrator, Approver, Auditor, Operator) |
| 3 | [AGW-AGT-009](FEATURE_INVENTORY.md#agw-agt-009) | Emergency stop |
| 4 | [AGW-TOOL-003](FEATURE_INVENTORY.md#agw-tool-003) | Argument constraints (recipient domains, site/team allowlists) |
| 5 | [AGW-AUTH-003](FEATURE_INVENTORY.md#agw-auth-003) | MCP Protected Resource Metadata |
| 6 | [AGW-AUTH-007](FEATURE_INVENTORY.md#agw-auth-007) | Mode A user/group assignment per agent |
| 7 | [AGW-AUTH-017](FEATURE_INVENTORY.md#agw-auth-017) | Entra sign-in for the console |
| 8 | [AGW-SPO-003](FEATURE_INVENTORY.md#agw-spo-003) | Sites.Selected for application mode |
| 9 | [AGW-APR-003](FEATURE_INVENTORY.md#agw-apr-003) | Pending-approval caps |
| 10 | [AGW-POL-007](FEATURE_INVENTORY.md#agw-pol-007) | Tool kill switch |
| 11 | [AGW-ADM-004](FEATURE_INVENTORY.md#agw-adm-004) | Authentication troubleshooter |
| 12 | [AGW-ADM-005](FEATURE_INVENTORY.md#agw-adm-005) | Effective-access view per agent |
| 13 | [AGW-ADM-002](FEATURE_INVENTORY.md#agw-adm-002) | Policy Studio rule builder |
| 14 | [AGW-TMO-003](FEATURE_INVENTORY.md#agw-tmo-003) | Mail drafts |
| 15 | [AGW-TMO-004](FEATURE_INVENTORY.md#agw-tmo-004) | Teams and channel discovery |
| 16 | [AGW-GRAPH-006](FEATURE_INVENTORY.md#agw-graph-006) | People lookup |
| 17 | [AGW-TOOL-004](FEATURE_INVENTORY.md#agw-tool-004) | Untrusted-content marking |
| 18 | [AGW-APR-004](FEATURE_INVENTORY.md#agw-apr-004) | Approval notifications |
| 19 | [AGW-OBS-003](FEATURE_INVENTORY.md#agw-obs-003) | SIEM streaming |
| 20 | [AGW-WIQ-001](FEATURE_INVENTORY.md#agw-wiq-001) | Work IQ upstream provider |

## Top 10 security improvements

1. [AGW-AUTH-001](FEATURE_INVENTORY.md#agw-auth-001) admin home-tenant pinning.
2. [AGW-AUTH-002](FEATURE_INVENTORY.md#agw-auth-002) protected key ring.
3. [AGW-SEC-001](FEATURE_INVENTORY.md#agw-sec-001) admin RBAC, with [AGW-APR-002](FEATURE_INVENTORY.md#agw-apr-002) no self-approval.
4. [AGW-AUTH-007](FEATURE_INVENTORY.md#agw-auth-007) Mode A assignment.
5. [AGW-TOOL-003](FEATURE_INVENTORY.md#agw-tool-003) argument constraints for writes.
6. [AGW-AUTH-005](FEATURE_INVENTORY.md#agw-auth-005) expiring, network-bound agent keys.
7. [AGW-AGT-009](FEATURE_INVENTORY.md#agw-agt-009) emergency stop and [AGW-POL-007](FEATURE_INVENTORY.md#agw-pol-007) tool kill switch.
8. [AGW-SPO-003](FEATURE_INVENTORY.md#agw-spo-003) Sites.Selected for app mode.
9. [AGW-MCP-002](FEATURE_INVENTORY.md#agw-mcp-002) Origin validation and [AGW-SEC-012](FEATURE_INVENTORY.md#agw-sec-012) pre-auth request limiting.
10. [AGW-AUTH-004](FEATURE_INVENTORY.md#agw-auth-004) CAE and claims challenges.

## Top 10 UX improvements

1. [AGW-AUTH-017](FEATURE_INVENTORY.md#agw-auth-017) real sign-in instead of pasting tokens.
2. [AGW-ADM-004](FEATURE_INVENTORY.md#agw-adm-004) authentication troubleshooter.
3. [AGW-ADM-003](FEATURE_INVENTORY.md#agw-adm-003) connection wizard with consent checklist.
4. [AGW-AGT-008](FEATURE_INVENTORY.md#agw-agt-008) agent onboarding wizard with [AGW-AGT-007](FEATURE_INVENTORY.md#agw-agt-007) client snippets.
5. [AGW-ADM-002](FEATURE_INVENTORY.md#agw-adm-002) Policy Studio rule builder.
6. [AGW-APR-006](FEATURE_INVENTORY.md#agw-apr-006) rendered approval preview.
7. [AGW-ADM-005](FEATURE_INVENTORY.md#agw-adm-005) effective-access view.
8. [AGW-UX-005](FEATURE_INVENTORY.md#agw-ux-005) action-first Overview and [AGW-UX-006](FEATURE_INVENTORY.md#agw-ux-006) one provenance pattern.
9. [AGW-UX-003](FEATURE_INVENTORY.md#agw-ux-003) Fluent DataGrid for lists.
10. [AGW-UX-001](FEATURE_INVENTORY.md#agw-ux-001) / [AGW-UX-002](FEATURE_INVENTORY.md#agw-ux-002) token-based styling and high contrast.

## Top 10 architecture improvements

Detail and migration plans: [ARCHITECTURE_REVIEW.md](../architecture/ARCHITECTURE_REVIEW.md).

1. Tenant-aware administrative plane (AR-01).
2. Key management abstraction with external protection (AR-02).
3. Tool constraint descriptors shared by both policy engines (AR-03).
4. Asynchronous audit outbox with checkpoints and external sink (AR-04).
5. Gateway state table for emergency controls (AR-05).
6. Token service hardening: bounded caches, CAE, hot reload (AR-06).
7. Upstream-MCP provider type for Work IQ that keeps the catalogue closed (AR-07).
8. Explicit pipeline stages with spans and a stage contract (AR-08).
9. Persistence abstraction ready for PostgreSQL and distributed locks (AR-09).
10. Versioned admin API with OpenAPI (AR-10).

## Quick wins

High value, at most three days each. Full list with rationale: [QUICK_WINS.md](../planning/QUICK_WINS.md).
The first ten can ship in one week: AGW-APR-002, AGW-APR-003, AGW-MCP-002, AGW-AGT-002,
AGW-UX-004, AGW-GRAPH-003, AGW-SEC-005, AGW-OSS-003, AGW-AGT-003, AGW-POL-010.

## Strategic bets

| Bet | IDs | Why it could matter | What would kill it |
|---|---|---|---|
| Work IQ under gateway policy | AGW-WIQ-001..005 | Brings Copilot-grade grounding to any MCP client with approvals and audit Microsoft does not offer to self-hosted agents | Tenant licensing friction; Microsoft adding equivalent controls to Agent 365 for third-party clients |
| Requester self-confirmation | AGW-APR-005 | Makes delegated writes usable without an admin in the loop while keeping a real human decision | Users approving without reading; mitigated by rendered previews and constraints |
| Effective access and permission graph | AGW-ADM-005, AGW-INNO-001 | Answers "what can this agent do?" across Entra consent, policy and tools: no reviewed product shows this for Microsoft 365 agents | Low admin engagement; build the table before the graph |
| Policy impact analysis | AGW-INNO-002, AGW-POL-005 | Safe policy change for non-experts | Insufficient audit history in small deployments |
| Least-privilege application mode | AGW-SPO-003 | Makes app-mode agents approvable by security teams | Sites.Selected behaviour for list operations |
| Entra Agent ID | AGW-AUTH-016 | Aligns agent identity with Microsoft’s model and Conditional Access for agents | Preview churn and licensing |

## Dependencies

The critical path to a secure MVP is
AGW-AUTH-001 → AGW-SEC-001 → AGW-SEC-002 (Entra administrators can already call the admin API with a token, so retiring the key does not wait for console sign-in), with AGW-APR-002 and AGW-AGT-009 → AGW-POL-007 alongside; then AGW-AUTH-017 → console work,
running in parallel with AGW-AUTH-002 → AGW-FND-001 → AGW-OPS-001, and AGW-TOOL-003 → AGW-POL-003.
Full graph: [DEPENDENCY_GRAPH.md](../architecture/DEPENDENCY_GRAPH.md).

## Recommended roadmap

| Phase | Milestone | Focus | Gate |
|---|---|---|---|
| 0 | this audit | Research, audit, prioritization | Documents merged |
| 1 | M1 `0.2.0` | Admin plane trust, key ring, emergency controls, MCP compliance basics | SR-01 to SR-04 and SR-06 to SR-10 closed with tests (SR-05 closes in M3) |
| 2 | M2 `0.3.0` | Graph core: drafts, discovery, people, search, Sites.Selected, throttling, live negative identity tests | Live validation report v2 |
| 3 | M3 `0.4.0` | Policy v2: constraints, requireApproval, groups, tests, diffs, impact | Parity suite green in both engines |
| 4 | M4 `0.5.0` | Console v2: sign-in, wizards, troubleshooter, Policy Studio, effective access, Fluent tokens | Manual a11y smoke; task-based usability test |
| 5 | M5 `0.6.0` | Work IQ and expanded M365 | Work IQ validated in a licensed tenant |
| 6 | M6 `0.7.0` | Approvals at scale and agent operations | Approval security tests incl. notifications |
| 7 | M7 `0.8.0` | PostgreSQL, observability, deployment verified | Container/Helm executed; restore drill |
| 8 | M8 `0.9.0` | Differentiation features | Usability evidence |
| 9 | M9 `1.0.0` | Pen test, a11y audit, signed releases | Release gates in [QUALITY_SCORECARD.md](../planning/QUALITY_SCORECARD.md) |

Phase detail: [PHASES.md](../planning/PHASES.md). Sequencing and overlaps: [ROADMAP.md](../planning/ROADMAP.md).

## Risks and unknowns

- **Unverified in this audit:** Work IQ behaviour (no licensed tenant), Sites.Selected with list
  operations, Microsoft Search permission minimums, CAE behaviour through OBO, Entra as an MCP
  authorization server for real clients, container and Kubernetes runtime.
- **External research was not re-fetched.** Facts about Microsoft APIs, MCP and competitors come from
  the project’s research briefs dated 2026-12-18 ([docs/research/](../research/README.md)), which
  cite primary sources. They are one day old; preview features can change faster than that.
- **Competitive risk:** Microsoft Agent 365 and Work IQ already cover hosted, Microsoft-governed
  scenarios. The project’s value depends on self-hosting, any-client support and approval depth.
- Full register: [RISK_REGISTER.md](../planning/RISK_REGISTER.md).
