# Identity model and permission graph

**Date:** 2026-12-19. How each identity is authenticated is in
[AUTHENTICATION_MATRIX.md](AUTHENTICATION_MATRIX.md); risks in
[TOKEN_SECURITY.md](../security/TOKEN_SECURITY.md).

## Principals

The gateway distinguishes six identities. Conflating any two is a defect.

| Principal | Identifier | Established by | Lives in | Example |
|---|---|---|---|---|
| **Tenant** | Entra tenant GUID | Connection configuration | `Connections.TenantId` | `contoso.onmicrosoft.com` tenant |
| **User** | Entra `oid` (per tenant) | Entra token (Mode B) or Mode A sign-in | Request principal; audit | Alex, signed in |
| **Client application** | Entra `azp`/`appid` | Entra token | `Agents.EntraClientId` (Mode B) | Claude Code’s Entra app registration |
| **Agent** | Gateway `agt_…` | Gateway registry | `Agents` | "Finance summary agent" |
| **Connection application** | Entra client ID of the gateway’s app toward Graph | Operator configuration | `Connections.ClientId` | Gateway Graph app |
| **Administrator** | Entra `oid` or `bootstrap-admin` | Admin credential | Request principal; audit `ActorId` | Platform engineer |

Plus one derived identity: the **session** (`m365dlg_…`), which binds user + agent + connection +
scope snapshot for Mode A.

### What proves what

| Credential | Proves agent? | Proves user? | Proves client app? |
|---|:-:|:-:|:-:|
| Agent key | Yes (possession) | No | No |
| Mode B Entra token | Yes, via `azp` → registered agent | Yes | Yes |
| Mode A session | **Only by assertion** today (user chose the agent; SR-04) | Yes (at sign-in) | No |
| Bootstrap key | — | No (shared) | No |
| Entra admin token | — | Yes | Yes |

The weakest cells are the Mode A agent assertion (fixed by AGW-AUTH-007) and the shared bootstrap
key (AGW-SEC-002). Proof-of-possession for agents (AGW-AUTH-006) and Entra Agent ID (AGW-AUTH-016)
are the long-term answers for proving the agent independently of the user.

## Identity context propagation

`IdentityContext` (Core) carries request ID, agent, connection, tenant, user `oid`/UPN, client app,
mode, granted permissions, session and resource. It is built **only** in the pipeline from verified
data; no field comes from tool arguments or headers except the correlation ID (normalised).
Recommendation: add `CredentialKind` and `ApprovalId` so providers and audit never re-derive them,
and make the type immutable end-to-end (it is already `init`-only).

## Entity relationships

```mermaid
erDiagram
    TENANT ||--o{ CONNECTION : "hosts"
    CONNECTION ||--o{ AGENT : "serves exactly one per agent"
    POLICY ||--o{ AGENT : "assigned to"
    POLICY ||--o{ POLICY_REVISION : "versioned as"
    AGENT ||--o{ DELEGATED_SESSION : "Mode A"
    USER ||--o{ DELEGATED_SESSION : "signs in"
    AGENT ||--o{ APPROVAL : "requests"
    USER ||--o{ APPROVAL : "on behalf of"
    ADMIN ||--o{ APPROVAL : "decides"
    TOOL ||--o{ APPROVAL : "bound to version"
    AGENT }o--o{ TOOL : "assigned"
    POLICY }o--o{ TOOL : "allows/denies"
    TOOL }o--o{ PERMISSION : "requires (per mode)"
    CONNECTION }o--o{ PERMISSION : "consented in Entra"
```

## Permission graph

### Purpose

Answer three questions an administrator cannot answer today without reading four pages and Entra:

1. *What can agent X actually do, for whom, right now?*
2. *Which agents can send mail outside the organisation?*
3. *If I revoke consent for `Files.Read.All`, what breaks?*

### Nodes and edges

| Node | Source |
|---|---|
| Tenant, Connection, Agent, Policy, Tool | Gateway DB + catalogue |
| Permission (scope or app role) | Tool contracts |
| Consent grant | Entra (`oauth2PermissionGrants`, `appRoleAssignments`) via an admin-consented read in diagnostics, or a manual checklist when not available |
| User / group assignment | AGW-AUTH-007, AGW-POL-008 |
| Approval rule | Policy (`requireApproval`, `confirmBy`) |
| Resource constraint | Tool constraint descriptors (AGW-TOOL-003) |

Edges: `Agent →assigned→ Tool`, `Policy →allows/denies→ Tool`, `Tool →requires→ Permission`,
`Connection →granted→ Permission`, `Agent →uses→ Connection`, `Policy →requiresApproval→ Tool`,
`Policy →constrains→ Tool`, `Agent →assignedTo→ User/Group`.

An **effective edge** `Agent ⇒ Tool` exists when every gate in
[AUTHORIZATION_REVIEW.md](../security/AUTHORIZATION_REVIEW.md) passes statically (assignment,
policy allow, mode support, permission contract, consent). Dynamic gates (time windows, rate limits,
approval) annotate the edge.

### Storage decision

**No graph database.** The graph has at most a few thousand edges and is derived from existing
tables plus a cached consent snapshot. Compute it on request in `EffectiveAccessService` (pure
function over loaded entities, unit-testable), cache per configuration version. Recorded as DEC-009
in [DECISION_LOG.md](../planning/DECISION_LOG.md).

### Visualisation

Build in two steps:

1. **Effective-access table** (AGW-ADM-005): per agent, rows = tools, columns = mode support,
   policy, consent, approval, constraints, final verdict with the blocking gate named. This answers
   questions 1 and 2 and is accessible by default.
2. **Interactive graph** (AGW-INNO-001): agent-centred radial or layered view (agent → tools →
   permissions → consent), filterable by risk; every node links back to the table. Useful for
   question 3 (impact). Use only once the table proves the data model.

## Identity anti-patterns the gateway must keep refusing

- Accepting `X-User-Id`, `X-Tenant-Id` or similar headers from clients.
- Letting a tool argument choose the user, mailbox, tenant or connection.
- Using one Entra app both as the inbound API audience and as an outbound connection without
  documenting it (allowed for Mode A today; make it explicit in diagnostics).
- Treating `azp` as proof of the agent in Mode A (there is no `azp` for the agent there).
