# Decision log

**Date:** 2026-12-19. Decisions made or proposed by this audit. Existing architecture decisions are
in [docs/adr](../adr/README.md) (ADR 0001–0011); entries here either confirm one of them or are new.
Status **Proposed** means it needs the maintainer’s acceptance before implementation; accepted
decisions with lasting architectural effect should become ADRs.

| ID | Decision | Status | Rationale | Alternatives rejected | Affects |
|---|---|---|---|---|---|
| DEC-001 | Stay a modular monolith (.NET 10, one process) through 1.0 | Confirms ADR 0001 | Scale needs are modest; one pipeline is easier to secure | Microservices; sidecar per provider | All |
| DEC-002 | Keep identity modes explicit; never fall back between them | Confirms ADR 0003 | Silent mode changes are privilege changes | Auto-fallback to application on OBO failure | AUTH-* |
| DEC-003 | Entra ID is the only authorization server; the gateway publishes PRM pointing to Entra and never issues its own OAuth tokens to MCP clients | Proposed | Avoids building an AS; lets Conditional Access apply; matches MCP 2026-07-28 PRM model | Gateway as OAuth AS with DCR (deprecated in MCP spec); Keycloak in front | AUTH-003, WONT-010 |
| DEC-004 | Administrators belong to one home tenant; connection tenants never confer admin | Proposed | Closes SR-01; matches how Entra app roles are assigned | Per-tenant admin roles in a multi-tenant app (revisit with AGW-ADM-006) | AUTH-001 |
| DEC-005 | Writes always need approval; policy can add approval but never remove it | Confirms ADR 0005 | Simple invariant, testable | Policy-controlled approval for all writes | POL-003 |
| DEC-006 | Built-in policy engine is authoritative for policy v2; OPA may only further restrict | Proposed | Full parity doubles the cost of each new condition; OPA remains useful for organisation-wide guardrails | Keep full parity; drop OPA | POL-*, WONT-008 |
| DEC-007 | An agent binds to exactly one connection | Confirms current model | Keeps tenant isolation obvious; multi-tenant agents are separate registrations | Multi-connection agents with routing by argument | AGT-*, TOOL routing |
| DEC-008 | Static, reviewed tool catalogue in code; no dynamic tool registration | Confirms current model | Tool definitions are a security boundary; avoids tool poisoning | Admin-defined tools; Graph OpenAPI import | TOOL-*, WONT-001 |
| DEC-009 | No graph database; compute effective access from relational data | Proposed | Graph is small (thousands of edges) and derived | Neo4j or similar | ADM-005, INNO-001 |
| DEC-010 | Do not aggregate third-party MCP servers before 1.0 | Proposed | Mature aggregators exist; aggregation reintroduces tool poisoning; diverges from the research brief’s suggestion on purpose | Generic MCP federation | WONT-002, WIQ-001 (Work IQ handled as a Microsoft provider with fixed tools) |
| DEC-011 | Work IQ is consumed as an upstream delegated provider behind gateway policy; discovered Work IQ tools are never exposed automatically | Proposed | Keeps the reviewed-catalogue property | Pass-through of Work IQ `tools/list` | WIQ-001, WIQ-003 |
| DEC-012 | 1.0 scope is all Must plus Must/Should items in M1–M4 (~321 days); Work IQ, approvals at scale, PostgreSQL/HA and differentiation move to 1.x | Proposed | The full Must+Should list (~551 days) is too large for one release | Ship everything Should; time-box by date only | [ESTIMATES.md](ESTIMATES.md#scope-cut-for-10) |
| DEC-013 | SQLite remains the default through 1.0; PostgreSQL is 1.x | Confirms ADR 0006 | Single-node self-hosting is the main audience | PostgreSQL first | OPS-003 |
| DEC-014 | Approvals stay in the web console for 1.0; Teams Adaptive Cards later | Proposed | Cards need a bot registration and an inbound endpoint (new trust boundary) | Teams first | APR-010 |
| DEC-015 | MCP elicitation is not an approval mechanism | Proposed | Elicitation is answered by the requesting client/user, so it cannot provide separation of duties; it may be used for requester confirmation UX only | Use elicitation for approvals | WONT-009, APR-005 |
| DEC-016 | Remove the cost panel and the `EnhancedAudit` flag; do not estimate cost in currency | Proposed | Shows absent data; flag is dead code | Keep as placeholders | INNO-010, AGT-003 |
| DEC-017 | Keep the configuration read-only in the console | Confirms current model | Secrets and runtime config belong in files and secret stores | Editable settings | ADM-008 |
| DEC-018 | Console sign-in uses MSAL.js with PKCE; tokens kept in memory only | Proposed | Removes token pasting and web-storage tokens | BFF with cookie session (reasonable later choice) | AUTH-017 |
