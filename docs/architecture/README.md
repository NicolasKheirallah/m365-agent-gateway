# Architecture

This document describes the implemented `0.1.0-alpha` architecture, its trust boundaries, and the
parts that are deliberately absent. The [ADR index](../adr/README.md) records why decisions were
made; the [feature inventory](FEATURE_INVENTORY.md) maps each capability to code and evidence.

## System context

```mermaid
flowchart LR
    subgraph Clients["MCP clients (agents)"]
        C1["Agent using gateway API key"]
        C2["Calling app presenting Entra user token"]
    end

    subgraph Gateway["m365-agent-gateway (single node)"]
        MCP["/mcp — MCP Streamable HTTP (stateless)"]
        AUTH["GatewayBearer authentication"]
        PIPE["ToolExecutionPipeline"]
        ADMIN["/api/admin — read/write admin API"]
        UI["Fluent admin console /admin/"]
        OPA["OPA decision point (optional)"]
        DB[("SQLite + DataProtection key ring")]
        AUDIT["Hash-chained audit"]
    end

    subgraph Microsoft["Microsoft cloud (live-unverified)"]
        ENTRA["Microsoft Entra ID / OpenID metadata"]
        GRAPH["Microsoft Graph v1.0"]
        WORKIQ["Work IQ (not implemented)"]
    end

    MOCK["Synthetic mock provider"]
    OPERATOR["Microsoft 365 administrator"]

    C1 & C2 --> MCP --> AUTH --> PIPE
    OPERATOR --> UI --> ADMIN
    PIPE --> DB
    PIPE --> AUDIT --> DB
    PIPE --> OPA
    PIPE --> MOCK
    PIPE -. "server-side OBO/app token" .-> ENTRA
    PIPE -. "typed Graph SDK calls" .-> GRAPH
    PIPE -. "not implemented" .-> WORKIQ
```

Solid arrows are exercised offline with mock data, fixtures, or automated tests. Dashed Microsoft
cloud arrows are implemented in code but **not live-verified** in this environment; Work IQ has no
adapter.

## Containers and modules

| Module | Responsibility | Evidence |
|---|---|---|
| `src/M365Gateway.Core` | Auth modes, principal, tool catalog contracts, provider abstraction, policy document/decision records | Pure contracts; compiled into all projects |
| `src/M365Gateway.Infrastructure` | EF Core SQLite persistence + migrations/WAL, Entra token validation, MSAL token services, policy engines, approvals, audit chain, rate limiter, mock and Graph providers, execution pipeline, admin services | 59 backend tests (xUnit) |
| `src/M365Gateway.Server` | ASP.NET Core host, bearer authentication handler, stateless MCP endpoint, admin API, security headers, health endpoints, static console hosting | Included in MCP/Security integration tests via `WebApplicationFactory` |
| `apps/admin-console` | React 19 + Fluent UI React v9 operator console; TypeScript strict; Vite build emitted into `Server/wwwroot/admin` | 17 Vitest tests; Playwright E2E, Axe, screenshots |
| `policies/rego` | Rego mirror of the deny-by-default policy contract and native Rego tests | `opa check --strict`, 16/16 `opa test`, 4 C# OPA tests including parity |
| `apps/admin-console/e2e` | Browser workflows, accessibility, mobile, and screenshot capture against an isolated gateway | 12 Playwright tests (see [scorecard](../../QUALITY_SCORECARD.md)) |

The server is a **modular monolith**: one process, one SQLite database, one writer. ADR 0001 and
ADR 0006 explain the trade-off and the scale-out conditions.

## Request lifecycle (tool invocation)

```mermaid
sequenceDiagram
    autonumber
    participant MCP as MCP client
    participant H as GatewayBearer handler
    participant P as ToolExecutionPipeline
    participant L as Policy engine (built-in or OPA)
    participant A as ApprovalService
    participant T as Token service (MSAL/Azure.Identity)
    participant D as Provider (mock or Graph)
    participant DB as SQLite + audit chain

    MCP->>H: POST /mcp with Bearer credential
    H->>H: Resolve hashed agent key, bootstrap admin, or validate Entra JWT
    H-->>MCP: 401/403 generic error on failure (safe audit reason)
    MCP->>P: tools/list or tools/call with verified principal
    P->>DB: Load active agent, connection, active policy
    P->>P: Bind principal to explicit auth mode; validate tool and input schema
    P->>P: Structural invariants: assignment, tenant, mode, permission contract
    P->>L: Evaluate deny-by-default policy
    L-->>P: allow / deny (reason code, matched rule)
    P->>P: Per-agent/category in-memory rate limit
    alt Write or approval-required tool
        P->>A: Find exact-binding approved request, else create/reuse pending
        A-->>MCP: approval_required envelope (no token acquired, no provider call)
        Note over A: Human admin approves/rejects with conditional DB update
        MCP->>P: Retry identical call after approval
        P->>A: Find approved request for exact binding
    end
    P->>T: Acquire server-side token (OBO, application, or synthetic mock)
    T-->>P: Credential or safe failure (no fallback mode)
    P->>P: Verify expiry and required effective permissions
    opt Consuming an approval
        P->>A: Atomic Approved → Consumed + supersede siblings
    end
    P->>D: Execute once with per-tool timeout (no automatic retry)
    D-->>P: Data or classified provider failure
    P->>P: Validate output contract, sanitize defense-in-depth, revalidate schema
    P->>A: Mark Completed / Failed / Indeterminate as appropriate
    P->>DB: Append terminal tool.invocation audit event
    P-->>MCP: ToolResultEnvelope (content text + structuredContent)
```

Fail-closed properties visible in the pipeline:

- No tool execution outside `ToolExecutionPipeline`; MCP `tools/call` resolves the principal from
  `HttpContext.Items` populated only by the authentication handler.
- Deny-by-default policy, structural invariants independent of policy, and mandatory approval for
  every write.
- Token acquisition happens **after** policy and rate limiting; OBO/application failures return
  permission/authentication errors without using another identity.
- Output contract validation runs on provider data before sanitization and again afterward.
- A provider response that fails validation after a write is treated as `Indeterminate`, not a clean
  failure, because the side effect may already exist.

## Trust boundaries

```mermaid
flowchart TB
    subgraph B1["Untrusted: MCP client request"]
        REQ["JSON-RPC request, headers, arguments"]
    end
    subgraph B2["Gateway trust boundary"]
        AUTHZ["Bearer authentication + role principal"]
        VAL["Schema + structural validation"]
        POL["Policy decision"]
        APP["Approval binding (human decision)"]
        OUT["Output contract + redaction"]
    end
    subgraph B3["Operator trust boundary"]
        ADM["Admin console/API (admin role or bootstrap key)"]
        CONFIG["Server configuration + credentials out of band"]
    end
    subgraph B4["Microsoft cloud boundary (live-unverified)"]
        IDP["Entra issuer/metadata/token endpoint"]
        GR["Microsoft Graph"]
    end
    subgraph B5["Local persistence"]
        SQL[("SQLite database + key ring on disk")]
        MEM["Process-local rate limiter"]
    end

    REQ --> AUTHZ --> VAL --> POL --> APP --> OUT
    APP --> SQL
    OUT --> SQL
    ADM -->|"separate AdminOnly policy"| SQL
    CONFIG --> AUTHZ
    VAL -. "validated token only" .-> IDP
    OUT -. "server-side token" .-> GR
    POL -. "optional HTTP decision" .-> OPA["OPA process"]
    AUTHZ --> MEM
```

Boundary notes:

1. **Client input is never authority.** Tenant, user, agent, mode, and policy come from persisted
   registrations and validated credentials, not headers or tool arguments.
2. **Admin surface is separate.** `/api/admin` requires the `Gateway.Administrator` role. Agent keys
   are rejected there; admin credentials are rejected on `/mcp`. The bootstrap admin key is local
   operator access, not a Microsoft Entra identity.
3. **Credentials stay server side.** Incoming user assertions are held only for server-side OBO and
   are never logged or returned. Agent API keys are stored as SHA-256 hashes and shown once.
4. **Persistence is not a hardened HSM.** Data Protection encrypts approval arguments at rest, but
   database file access and key-ring access are node-level trust assumptions. Audit records are
   hash-chained, not WORM (see [ADR 0010](../adr/0010-audit-hash-chain-and-limits.md)).
5. **Microsoft boundary is unverified.** Offline tests use locally generated RSA tokens, a fake
   OIDC configuration source, fake token providers, and a fixture Graph provider. No live tenant
   consent or Graph call is claimed.

## Data model (SQLite)

```mermaid
erDiagram
    CONNECTIONS ||--o{ AGENTS : "connectionId"
    POLICIES ||--o{ AGENTS : "policyId"
    POLICIES ||--o{ POLICY_REVISIONS : "versioned snapshots"
    AGENTS ||--o{ APPROVALS : "requested"
    AGENTS ||--o{ AUDIT_EVENTS : "correlated"
    APPROVALS ||--o{ AUDIT_EVENTS : "approvalId (optional)"

    CONNECTIONS { string id PK; string provider; string tenantId; string authenticationMode; string status; string simulatedDelegatedPermissionsJson }
    AGENTS { string id PK; string keyHash; string keyPrefix; string allowedToolsJson; string allowedTenantsJson; string entraClientId; string status }
    POLICIES { string id PK; string name; int version; string documentJson; bool isActive }
    POLICY_REVISIONS { long id PK; string policyId; int version; string documentJson; string changedBy }
    APPROVALS { string id PK; string status; string argumentsHash; string protectedArguments; datetime expiresAt; string binding fields }
    AUDIT_EVENTS { long id PK; string eventType; string outcome; string reasonCode; string previousHash; string eventHash; string metadataJson }
```

The connection credential itself is **not** stored in the database by the admin API; it is read from
`Gateway:ConnectionCredentials:<connectionId>` configuration at runtime. The schema is created with
versioned EF Core migrations at startup; SQLite WAL and a busy timeout are configured, and unique
indexes protect key hashes, Entra client bindings, and each audit event's predecessor hash. Rollback
automation and multi-version upgrade rehearsals remain pending.

## Deployment topology

```mermaid
flowchart LR
    U["Browser operator"] -->|"HTTPS via reverse proxy/ingress (not bundled)"| GW["Gateway container — 1 replica, non-root, read-only rootfs"]
    M["MCP clients"] -->|"Bearer auth, /mcp"| GW
    GW -->|"read-write volume"| VOL[("SQLite + key ring (/data)")]
    GW -->|"HTTP 8181 internal"| OPA["OPA sidecar/container"]
    GW -. "OTLP (optional)" .-> OTEL["OpenTelemetry collector"]
    GW -. "live-unverified" .-> MS["Microsoft Entra + Graph"]
```

Docker Compose (`deploy/docker-compose.yml`) was not executed here; Helm
(`deploy/helm/m365-agent-gateway`) is linted and rendered offline with Helm 3.19.0 and a schema that
forbids multi-replica overrides, but no Kubernetes cluster was available. Both pin one replica and
a persistent `/data` volume. Redis, PostgreSQL, and a Kubernetes operator are not implemented. See
[DEPLOYMENT.md](../../DEPLOYMENT.md) and
[deploy/README.md](../../deploy/README.md).

## Related documents

- [API reference](../API.md)
- [Operations runbook](../OPERATIONS.md)
- [Feature inventory](FEATURE_INVENTORY.md)
- [Threat model](../../THREAT_MODEL.md)
- [Quality scorecard](../../QUALITY_SCORECARD.md)
