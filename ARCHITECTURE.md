# Architecture

This is the top-level architectural view for the `0.1.0-alpha` gateway. Detailed diagrams and
boundary analysis are in [docs/architecture/README.md](docs/architecture/README.md); decisions are
recorded in [docs/adr/README.md](docs/adr/README.md).

## Design goals

1. **One safe execution path.** Every tool call goes through `ToolExecutionPipeline`, which
   validates, authorizes, rate-limits, gates writes, acquires tokens server-side, executes once,
   validates outputs, and audits. There is no pass-through Graph proxy tool.
2. **Explicit identity, no fallback.** A connection's authentication mode is data, not a guess.
   Client input never supplies tenant, user, agent, or mode. A failure in one identity mode never
   retries with a broader one.
3. **Deny by default, human review for side effects.** Policy can only narrow structural bounds;
   all writes always require a one-time human approval bound to the exact call.
4. **Evidence over claims.** Synthetic, offline-fixture, live-unverified, and not-implemented
   states are labelled in code, API, console, docs, and scorecard.
5. **Local-first operation with a bounded alpha.** One SQLite database, one process, one replica.
   Scale-out primitives are deliberately absent rather than half-implemented.

## System shape

```mermaid
flowchart LR
    subgraph clients["Callers"]
        AG["MCP agent (gateway API key)"]
        OBO["Calling app + Entra user token"]
        ADM["Administrator (bootstrap key or Entra admin token)"]
    end
    subgraph gateway["Gateway process (ASP.NET Core 10)"]
        AUTH["GatewayBearer handler"]
        MCP["Stateless MCP endpoint /mcp"]
        API["Admin API /api/admin"]
        CON["Fluent UI console /admin/"]
        PIPE["ToolExecutionPipeline"]
        POL["Policy engine — built-in or OPA"]
        APR["Approval service + expiry worker"]
        SEC["Entra validation, OBO/app token services"]
        AUD["Hash-chained audit"]
        DB[("SQLite + DataProtection key ring")]
        RATE["Process-local rate limiter"]
    end
    subgraph downstream["Downstream"]
        MOCK["Synthetic mock provider"]
        GRAPH["Microsoft Graph SDK adapter (live-unverified)"]
        OPA["OPA process/sidecar (optional)"]
    end
    AG & OBO --> AUTH --> MCP --> PIPE
    ADM --> CON --> API
    API --> DB
    PIPE --> SEC
    PIPE --> POL --> OPA
    PIPE --> RATE
    PIPE --> APR --> DB
    PIPE --> AUD --> DB
    PIPE --> MOCK
    PIPE --> GRAPH
```

The server is a **modular monolith**: `M365Gateway.Core` holds contracts, `M365Gateway.Infrastructure`
holds capabilities, `M365Gateway.Server` hosts them. The admin console is a separate Vite/React
project built into `src/M365Gateway.Server/wwwroot/admin` (generated artifact, not committed).

## Tool execution sequence (implemented order)

1. **Authenticate at ingress.** `GatewayBearer` resolves a bootstrap admin key (`m365adm_`), agent
   key (`m365agt_`), validates an opt-in delegated session credential (`m365dlg_`, SHA-256 lookup +
   active agent/connection/policy binding + expiry/revocation), or validates an Entra JWT.
   Agent keys map only to active agents whose connection mode accepts gateway keys. Entra user
   tokens map only to active OBO agents by `EntraClientId == azp` and tenant. Admin role tokens get
   the administrator principal; they are not accepted for MCP tool calls.
2. **MCP ingress.** Official SDK stateless Streamable HTTP; lists/calls are restricted to the
   authenticated agent. `X-Correlation-Id` is normalized. Admin and agent surfaces require distinct
   policies (`AgentOnly` vs `AdminOnly`).
3. **Pipeline resolution and schema validation.** Load active agent, active connection, active
   policy; bind the credential principal to the connection mode; validate tool name and input via
   NJsonSchema. Unknown tools and extra fields fail closed.
4. **Structural invariants.** Assigned tool, tenant, supported mode, permission contract, policy
   allowed auth mode. These cannot be waived by a policy allow rule.
5. **Policy evaluation.** Built-in or OPA deny-by-default engine returns outcome, safe reason code,
   and matched rule. Engine errors/timeouts/invalid output fail closed. An engine configured to an
   unknown name denies as not configured.
6. **Rate limiting.** Process-local fixed-window per agent, category, minute. This is not a
   distributed quota.
7. **Approval gate.** All writes and approval-marked tools pause. Exact canonic arguments are
   encrypted and bound to the invocation; a pending request may be reused only for the same binding
   and only while unexpired. An approved request is only found for the exact binding.
8. **Server-side token acquisition.** Mock returns no token; OBO uses MSAL; Application uses MSAL
   or Azure.Identity managed identity; failures map to safe errors. Effective scopes/roles must
   cover the tool's required permissions. The agent never receives a Microsoft token.
9. **Atomic consumption.** Immediately before provider execution, an approved request transitions
   `Approved → Consumed` conditionally in the database and siblings for the binding are superseded.
   If consumption fails, the provider is not called.
10. **Provider execution with timeout.** Synthetic mock provider or typed Microsoft Graph SDK
    adapter with per-tool timeout and no automatic retries. A transient failure/timeout/cancel
    after consumption marks the approval and result `Indeterminate`/`Failed`; no retry is issued.
11. **Output contract + sanitization.** Output validated, sensitive/content keys stripped or
    redacted, size/array/depth caps enforced, schema revalidated. A write whose provider returned
    success but whose response fails validation is `Indeterminate` with guidance to verify the target.
12. **Audit and closure.** Approval reaches Completed/Failed/Indeterminate; a terminal
    `tool.invocation` event is appended. Post-action audit failure is logged critically and cannot
    be transacted back; pre-action audit failures fail closed. Admin registry mutations (agents, connections, policies/revisions), approval state transitions, and Mode A authorization-request/session/revocation changes acquire the audit gate before opening a DB write transaction and commit their state plus audit event atomically; an audit or transaction failure rolls the state change back. The MCP envelope contains safe data
    and metadata only.

## Trust boundaries and data

- **Caller:** untrusted JSON and headers; never trusted as identity.
- **Gateway process:** verifies credentials, evaluates policy, holds secrets/tokens briefly,
  encrypts approval arguments, controls side effects.
- **Operator:** administrator credentials can change agents, connections, policies, and approvals,
  but cannot read raw Graph credentials through the API. The local bootstrap admin key is not an
  Entra identity; shared deployments should use Entra role tokens.
- **Persistence:** SQLite plus data-protection key ring on a node-local volume. No external queue,
  cache, or database is configured. The audit hash chain detects many forms of tampering but the
  database owner can rewrite the chain consistently; no WORM sink or DB trigger is claimed.
- **Microsoft cloud:** Entra metadata/token/OBO endpoints and Graph. Implemented in code, **not
  live-verified** in this slice. OBO and app tokens can access tenant data once configured; tenant
  consent and app-role assignments are operator responsibilities.
- **OPA:** optional local HTTP decision service. Any error/timeout/malformed/unknown response denies.
  Custom arbitrary Rego supplied by admins is not supported.

## Data model and versioning

Connections (`provider`, `tenantId`, `clientId`, `authenticationMode`, status), agents (connection,
policy, allowed tools/tenants, optional unique `entraClientId`, key hash/prefix, status), policies
(name, version, active), policy revisions (immutable snapshots), approvals (binding fields, encrypted
arguments, canonical argument hash, status, expiry, decision metadata), and audit events (canonical
fields, previous hash, event hash, non-secret metadata). Graph credentials are server configuration,
never stored or returned by the admin API.

SQLite schema is created and upgraded with versioned EF Core migrations at startup; WAL mode and a
busy timeout are enabled for the single writer. Unique indexes protect agent key hashes, Entra
client bindings, and each audit event's predecessor hash. Rollback automation and rehearsed
multi-version upgrades are still pending.
The dependency graph and endpoint inventory are in [docs/architecture/FEATURE_INVENTORY.md](docs/architecture/FEATURE_INVENTORY.md)
and [docs/API.md](docs/API.md).

## Quality attributes and honest limits

| Attribute | Implemented mechanism | Limit / gap |
|---|---|---|
| Security | Local JWT validation, explicit modes incl. opt-in Mode A auth-code + PKCE with one-time state/form_post callback/encrypted MSAL cache/revocable hashed sessions, no fallback, deny-by-default, approval binding, redaction, CSP/security headers | Live tenant validation unverified; no DPoP/MCP OAuth server/resource discovery; Work IQ absent; Mode A refresh lock is process-local; DB-owner/Data Protection key trust |
| Reliability | Fail-closed errors, timeouts, atomic DB updates, expiry worker (pending and approved-unconsumed), bounded terminal bookkeeping after client cancel, migrations/WAL, readiness health | Single process/SQLite; no HA; no auto-retry; invalid write output is indeterminate |
| Observability | JSON logs, OTLP traces/metrics when configured, audit query/verify, diagnostics page | No built-in cost metering; no WORM external audit; no alerting bundle |
| Performance | Stateless MCP, async I/O, compiled provider SDK, lazy-loaded console pages | Initial Fluent chunk ~560 kB (165 kB gzip); no load/concurrency benchmark; SQLite single writer |
| Operability | Non-root Dockerfile, Compose + OPA, Helm schema/lint/renders, migrations, runbook, env template | Docker/Compose/Kubernetes cluster/CI not executed here; rollback/backup automation pending |
| Accessibility | Fluent 2 components, labels, focus states, skip link, command palette, 0 Axe WCAG A/AA violations on 6 surfaces, mobile nav | Automated checks only; tables horizontally scroll on narrow screens; manual screen-reader/browser audit pending |
| Maintainability | Modular projects, strict TypeScript, .NET analyzers as errors, ADRs, parity tests, verification scripts | Alpha schema/API may change; some pages are large single files |

See [QUALITY_SCORECARD.md](QUALITY_SCORECARD.md) for scores and evidence.
