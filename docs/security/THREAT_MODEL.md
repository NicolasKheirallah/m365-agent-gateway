# Threat model (STRIDE)

**Date:** 2026-12-19 · **Baseline:** `aa1a6dc` · **Extends:** [root THREAT_MODEL.md](../../THREAT_MODEL.md)
(implemented controls T1–T*, kept as the record of what exists) and
[docs/research/THREAT_MODEL.md](../research/THREAT_MODEL.md) (research-phase threats).

This model adds the threats found in this audit, rates every significant threat against the current
code, and maps each to controls (feature IDs) and tests ([THREAT_TEST_MATRIX.md](THREAT_TEST_MATRIX.md)).

## System and assets

| Asset | Where | Why it matters |
|---|---|---|
| Microsoft 365 tenant data (mail, files, calendar, Teams) | Graph, transient in gateway memory | Primary target |
| Mode A refresh tokens (in encrypted MSAL caches) | `DelegatedSessions.ProtectedTokenCache` | Up to 90-day delegated access |
| Connection client secrets/certificates | Environment / files read via `IConfiguration` | App-only, tenant-wide access |
| Data Protection key ring | `data/keys` | Decrypts the two items above plus approval arguments |
| Agent keys, delegated session tokens, bootstrap key | Hashes in DB; raw values with agent hosts and operators | Gateway access |
| Policies and approvals | SQLite | Control the blast radius of every agent |
| Audit chain | SQLite | Evidence and detection |

## Trust boundaries

```mermaid
flowchart LR
  subgraph Untrusted
    AH[Agent host / MCP client]
    LLM[Model context]
    BR[Admin browser]
    UB[End-user browser - Mode A]
  end
  subgraph Gateway process
    IN[Ingress auth]
    PIPE[Tool pipeline]
    ADM[Admin API]
    POL[Policy]
  end
  subgraph Persistence
    DB[(SQLite)]
    KR[(Key ring)]
  end
  subgraph Microsoft
    ENTRA[Entra ID]
    GRAPH[Graph / Work IQ]
  end
  OPA[OPA sidecar]
  AH -- TB1 bearer --> IN
  BR -- TB2 bearer --> ADM
  UB -- TB10 form_post --> IN
  PIPE -- TB3 OBO/client creds --> ENTRA
  PIPE -- TB4 Graph token --> GRAPH
  POL -- TB5 HTTP --> OPA
  PIPE & ADM -- TB6 --> DB
  DB -. same volume .- KR
  GRAPH -- TB9 tenant text --> PIPE --> AH --> LLM
```

| Boundary | Crossing | Trust assumption today |
|---|---|---|
| TB1 Agent host → gateway | Bearer agent key, Entra user token or delegated session | Caller identity is proven only by the bearer value |
| TB2 Admin browser → admin API | Bootstrap key or Entra admin token in `Authorization` | Any token with the admin role from any allowed tenant (SR-01) |
| TB3 Gateway → Entra | MSAL OBO, client credentials, auth code | Entra metadata over HTTPS; authority host validated |
| TB4 Gateway → Graph | Access token | Host allowlist, no redirects |
| TB5 Gateway → OPA | Plain HTTP to configured URL | OPA on loopback or sidecar network; fail closed |
| TB6 Process → persistence | File system | DB and key ring share a volume (SR-02) |
| TB7 Tenant ↔ tenant | Logical, in one database | Structural binding of agent → connection → tenant |
| TB8 Operator config → process | Environment variables, files | Operator is trusted; no secret store integration |
| TB9 Tenant content → model | Tool output | Text is attacker-controllable (anyone can email the user) |
| TB10 Browser callback → gateway | `form_post` with code and state | PKCE, one-time hashed state, short TTL |

Identity boundaries: **user** (Entra `oid`), **client application** (`azp`), **agent** (gateway
registry entry), **connection** (Entra app used toward Graph), **administrator** (role holder or
bootstrap key). The gateway must never let one stand in for another; see
[IDENTITY_MODEL.md](../architecture/IDENTITY_MODEL.md).

## Threat register

L = likelihood, I = impact (1–5). Severity: ≥16 Critical, 10–15 High, 5–9 Medium, ≤4 Low.
Status: **M** mitigated, **P** partially, **O** open.

| ID | STRIDE | TB | Threat | L | I | Sev | Status | Controls | Tests |
|---|---|---|---|---:|---:|---|---|---|---|
| THR-01 | S/E | TB2 | Foreign-tenant admin token gains global admin | 3 | 5 | High (15) | P | AGW-AUTH-001, AGW-SEC-001; onboarding allowlist expires after first active connection; optional `AdminTenantIds` pins role-bearing admins across multiple active tenants (unset remains shared) | TT-01 |
| THR-02 | S | TB1 | Forged or tampered Entra token | 2 | 5 | Medium (10→M) | M | EntraTokenValidator | TT-05 |
| THR-03 | S | TB1 | Stolen agent key replayed | 3 | 4 | High (12) | P | AGW-AUTH-005, AGW-AUTH-006, AGW-SPO-003; optional global `AgentKeys:MaxAgeDays` rejects expired keys/audits `agent_key_expired` and rotation resets; optional global `AllowedSourceCidrs` enforces trusted source IP/CIDR, audits denial, validates startup and Production overview flags empty list low; per-key expiry shipped (`keyLifetimeDays`, `KeyExpiresAt`); per-agent CIDR pending | TT-06 |
| THR-04 | S | TB10 | User mints Mode A session for an agent not meant for them | 3 | 3 | Medium (9) | P | AGW-AUTH-007; optional global Gateway:DelegatedOAuth:AllowedUserObjectIds GUID allowlist denies nonmatching callback with no session/token and failure audit; existing unexpired sessions for users removed from list are rejected 401 with auth-failure audit on MCP authentication; Production overview flags enabled Mode A with empty list medium; per-agent user lists are enforced at sign-in and on every session use, with an opt-in requirement (`RequireAgentUserAssignment`) that refuses agents without one; Entra group assignment remains absent | TT-07 |
| THR-05 | E | TB2 | Self-approval or single-admin policy+approve chain | 3 | 4 | High (12) | P | AGW-SEC-001, AGW-APR-002, AGW-POL-004; dedicated Gateway.Approver role can decide approvals without admin policy/config access, auditor cannot approve, initiator self-approval denied; an administrator can still hold both policy and approval roles AGW-SEC-001, AGW-APR-002, AGW-POL-004; matching initiating-user identity denied for approval with HTTP 403, unchanged state and persisted denial audit (service + endpoint integration verified); single-admin policy+approve chain still open | TT-03, TT-04 |
| THR-06 | T | TB1 | Approval argument substitution | 3 | 5 | Medium (M) | M | Canonical hash binding | TT-08 |
| THR-07 | T | TB1 | Approval replay | 3 | 5 | Medium (M) | M | Conditional Approved→Consumed, sibling supersede | TT-09 |
| THR-08 | T | TB6 | DB owner rewrites the whole audit chain | 2 | 4 | Medium (8) | P | AGW-OBS-002, AGW-OBS-003 | TT-10 |
| THR-09 | T | TB2 | Single admin widens policy silently | 3 | 4 | High (12) | P | AGW-POL-004, AGW-POL-006, AGW-SEC-009; optional dedicated Gateway.Approver role cannot mutate policies while still deciding approvals; no dual-control or mandatory role separation, so one admin can still widen and approve | TT-04 |
| THR-10 | R | TB2 | Shared bootstrap key makes decisions non-attributable | 3 | 3 | Medium (9) | P | AGW-SEC-002, AGW-AUTH-017 | TT-11 |
| THR-11 | I | TB6 | Key ring theft decrypts refresh tokens and approval arguments | 2 | 5 | High (10) | P | AGW-AUTH-002, AGW-FND-006; optional PKCS#12 certificate key-ring encryption and `RequireEncryptedKeyRing` fail-fast verified, Production security overview flags unencrypted key ring high and configured-but-not-required encryption medium; unencrypted default remains unless configured | TT-02 |
| THR-12 | I | TB7 | Agent reaches another tenant’s data | 2 | 5 | Medium (M) | M | Structural tenant binding in pipeline and ingress | TT-12 |
| THR-13 | I | TB1/TB4 | Exfiltration via approved email | 3 | 4 | High (12) | P | AGW-TOOL-003, AGW-APR-006; optional global exact recipient-domain allowlist denies external m365_send_email before approval with no pending row and deny audit event, exact internal domain allowed; not in BuiltIn/OPA policy parity and only send-email | TT-13 |
| THR-14 | I/E | TB9 | Tool-output prompt injection steers agent | 4 | 3 | High (12) | P | AGW-TOOL-004, AGW-SEC-010, approvals; sanitizer/envelope corpus plus official-MCP end-to-end injecting provider verify injection remains only in untrusted `data` fields, never gateway envelope/meta (prompt-side defenses still rely on approvals/least privilege) | TT-14 |
| THR-15 | I | TB6 | Tokens or arguments leak into logs, audit or telemetry | 2 | 5 | Medium (M) | M | Explicit audit metadata, ToString overrides | TT-15 |
| THR-16 | I | TB4/TB5 | SSRF via configurable Graph or OPA URL | 1 | 4 | Low | M | Graph host allowlist; OPA URL is operator config | TT-16 |
| THR-17 | D | TB1 | Unauthenticated request flood | 3 | 3 | Medium (9) | P | AGW-SEC-012 | TT-17 |
| THR-18 | D | TB1 | Approval queue flood / approval fatigue | 3 | 3 | Medium (9) | M | AGW-APR-003; per-agent cap of 20 pending unexpired approvals enforced under audit gate, 21st refused with `approval_queue_full`, identical pending binding still reused | TT-18 |
| THR-19 | D | TB6 | Audit lock contention starves tool calls | 2 | 3 | Medium (6) | P | AGW-PERF-002; 50 simultaneous synthetic reads complete with 50 distinct requests and valid persisted audit chain under 30s; no 50-agent p95/load-ramp/soak evidence yet | TT-19 |
| THR-20 | D | TB4 | One agent exhausts Graph throttling budget | 3 | 2 | Medium (6) | P | AGW-PERF-004, AGW-GRAPH-002; optional process-local per-agent in-flight cap denies excess with retry metadata and Production overview flags it disabled low; Graph Retry-After honoring/distributed limits absent | TT-20 |
| THR-21 | E | TB1 | Agent key used against OBO/delegated connection (downgrade) | 2 | 5 | Medium (M) | M | Ingress + pipeline mode binding | TT-21 |
| THR-22 | E | TB1 | Admin token used for MCP tool calls | 2 | 4 | Low (M) | M | AgentOnly policy; pipeline rejects admin principal | TT-22 |
| THR-23 | E | TB2 | Policy waives structural invariants | 2 | 5 | Medium (M) | M | `StructuralDenial` before policy | TT-23 |
| THR-24 | E/T | TB4 | Malicious or drifting upstream MCP server (future Work IQ, provider SDK) | 2 | 4 | Medium (8) | O (future) | AGW-WIQ-003, AGW-TOOL-009 gate | TT-24 |
| THR-25 | T | build | Compromised dependency or CI action | 2 | 5 | Medium (10) | P | SHA pins, Dependabot, CodeQL, AGW-SEC-005/006/007 | TT-25 |
| THR-26 | S | TB1 | DNS rebinding against a loopback gateway | 2 | 3 | Medium (6) | M | AGW-MCP-002; strict `AllowedHosts` loopback default, Production startup refuses empty/wildcard host list, Compose/Helm exact host configuration, untrusted forwarded-host ignored, unlisted host returns 400; `/mcp` Origin must match request or canonical PublicBaseUrl origin, foreign/opaque rejected 403 | TT-26 |
| THR-27 | S/T | TB10 | Authorization-code injection or state replay | 2 | 4 | Medium (M) | M | PKCE S256, one-time state, `form_post` | TT-27 |
| THR-28 | E | TB3 | Disabled user keeps access through cached tokens | 3 | 3 | Medium (9) | P | AGW-AUTH-004; Mode A revoke | TT-28 |
| THR-29 | I | TB2 | Every admin can read every approval’s decrypted arguments | 3 | 3 | Medium (9) | P | AGW-SEC-001; optional `Gateway.Auditor` role gets audit/export/verify and metadata-only approval list, denied decrypted detail/mutations/other admin views; administrators still can read all arguments and no tenant/approval-scoped grant model exists | TT-29 |
| THR-30 | T | TB1 | Agent retries an Indeterminate write and duplicates a side effect | 3 | 3 | Medium (9) | P | New approval required; AGW-APR-009 | TT-30 |
| THR-31 | D | TB2 | Entra signing-key rollover causes outage, or unknown-key tokens drive metadata refresh flood | 3 | 3 | Medium (9) | P | Refresh once on unknown key; manager replacement; five-minute regular refresh; 30-second per-tenant forced-refresh cooldown; cancellation propagation | TT-31 |

## Detailed analysis of open or partial High threats

### THR-01 Foreign-tenant admin

- **Attack:** see [SECURITY_REVIEW.md SR-01](SECURITY_REVIEW.md#sr-01-administrator-role-accepted-from-any-allowed-tenant).
- **Preconditions:** multi-tenant gateway API app; a connection to the attacker’s tenant.
- **Impact:** full control plane compromise across tenants. **Likelihood:** medium for MSP-style
  deployments, near zero for single-tenant ones.
- **Existing mitigation:** tenant must be in the allowed set; client must be in `AllowedClientIds`.
- **Missing:** home-tenant check; tenant-scoped admin queries.
- **Verification:** signed admin token from a second fixture tenant must be rejected; admin queries
  must return only scoped tenants.

### THR-03 Stolen agent key

- **Attack:** key copied from an agent host’s environment, shell history or logs; attacker calls
  application-mode tools from anywhere.
- **Impact:** tenant-wide read of SharePoint/OneDrive metadata (app mode) or mock data.
- **Existing:** 256-bit keys, hashed at rest, per-key expiry (`keyLifetimeDays`), rotate and revoke, optional global
  max age and source CIDRs, per-minute rate limits, audit.
- **Missing:** per-agent network binding, anomaly alerting, proof-of-possession, resource-scoped app
  permissions.
- **Verification:** expired key rejected; request from a non-allowed CIDR rejected and audited.

### THR-05 / THR-09 Single-admin abuse

- **Attack:** one administrator (or stolen bootstrap key) edits policy, triggers a write through an
  agent they control, approves it.
- **Missing:** role separation, self-approval block, two-person policy change, alerting on policy
  widening.
- **Verification:** approver role cannot edit policy; approval by the requesting `oid` is refused;
  policy change requiring review cannot activate without a second admin.

### THR-11 Key ring theft

- **Attack:** read access to a backup or volume snapshot.
- **Impact:** decrypt every Mode A MSAL cache → refresh tokens → act as each signed-in user until
  revocation.
- **Missing:** key encryption, separate storage, documented backup separation.

### THR-13 / THR-14 Exfiltration and injection

- **Attack:** an email to the user contains instructions; the agent lists mail metadata, reads the
  subject, and drafts `m365_send_email` to an external address with summarised data. A reviewer
  approves a plausible-looking request.
- **Existing:** human approval with exact binding; bodies stripped from read outputs (limits what
  can be exfiltrated today).
- **Missing:** recipient constraints, external-recipient highlighting, untrusted-content marking,
  injection regression tests.
- **Note:** risk grows sharply when file content and mail bodies become readable
  (AGW-SPO-005, AGW-TMO-007); those features must not ship before AGW-TOOL-003 and AGW-TOOL-004.

## Attack scenarios requested by the brief

| Scenario | Threats | Verdict today |
|---|---|---|
| Malicious agent | THR-13, THR-14, THR-18, THR-20 | Contained for reads; writes depend on reviewer vigilance |
| Compromised MCP client | THR-03, THR-14 | Key theft is the main risk; no PoP binding |
| Forged tokens | THR-02, THR-22 | Mitigated and tested |
| Cross-tenant access | THR-01, THR-12 | Data plane mitigated; admin plane open |
| Prompt injection | THR-14 | Partially mitigated by approvals and metadata-only reads |
| Tool output manipulation | THR-14, THR-24 | Outputs schema-validated; text not marked untrusted |
| Policy bypass | THR-04, THR-23 | Structural invariants hold; Mode A agent choice is user-asserted |
| Approval replay | THR-06, THR-07, THR-30 | Mitigated and tested |
| Credential theft | THR-03, THR-11 | Partial for optional controls (key-ring certificate protection, per-key and global key lifetime, global source CIDRs); unencrypted key-ring and disabled defaults remain unless operators enable them |
| SSRF | THR-16 | Mitigated |
| Data exfiltration | THR-13 | Partially mitigated |
| Administrative privilege escalation | THR-01, THR-05, THR-09 | Open |

## Residual risks accepted for 1.0

- A determined reviewer can still approve a harmful but well-formed write; mitigated by constraints
  and previews, not eliminated.
- A database administrator with key-ring access can read approval arguments; mitigated by external
  key protection and audit streaming.
- Prompt injection cannot be prevented by a gateway; the gateway limits what an injected agent can do.
