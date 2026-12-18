# Technical Feasibility: Secure Microsoft 365 Agent Gateway

**Research date:** 2026-12-18 (all sources accessed this date)
**Decision:** **Feasible for a read-only, delegated, single-tenant Phase 0/1 pilot.** A production-wide multi-tenant or write-capable launch is not justified by the current evidence.
**Evidence basis:** primary Microsoft/OPA/OpenTelemetry/package-registry documentation and a repository read-only check. No tenant credentials were available; **no live tenant call and no build/test run was performed for this report**, so nothing here is labeled *Verified through live testing*.
**Companions:** [API_CAPABILITIES.md](./API_CAPABILITIES.md) and [WORK_IQ_LIMITATIONS.md](./WORK_IQ_LIMITATIONS.md).

## 1. Feasibility summary

| Question | Finding | Status |
|---|---|---|
| Can an ASP.NET Core 10 backend obtain and use delegated user tokens for Graph and Work IQ? | Work IQ supports delegated auth and OBO; Graph supports delegated permissions; MSAL.NET and Microsoft.Identity.Web target .NET 10-compatible frameworks. Tenant consent and OBO behavior still require live validation. | **Documented and supported**; **Tenant-dependent** |
| Can the backend expose a secure MCP endpoint to agents? | The official C# SDK 2.x provides an ASP.NET Core Streamable HTTP server, attribute-based tools, filters, DI-injected tool parameters, and a protected-server sample. Work IQ itself is an outbound MCP target. | **Documented and supported**; gateway integration **Unverified** |
| Can Work IQ be embedded as a library instead of called as a service? | No official embedding SDK is documented. Treat Work IQ as a remote HTTP/MCP/A2A dependency. | **Unsupported / not documented** |
| Can policy be expressed in Rego and enforced in the gateway? | OPA has an official REST API and WASM compilation path; Microsoft publishes an in-process `Rego` NuGet package. An OPA sidecar is the lowest-risk first integration; exact performance and compatibility need a spike. | **Documented and supported** for OPA REST/WASM; in-process package **Unverified** for production |
| Can the stack persist state locally and move to PostgreSQL later? | EF Core supports SQLite and PostgreSQL; SQLite has documented modeling, query, and migration limitations. Keep provider-specific SQL out of core logic. | **Documented and supported**; scale is **Unverified** |
| Is a React + Fluent UI v9 front end viable? | `@fluentui/react-components` 9.x and React 19 are current published packages; v8 remains separately published. The UI is not the hard part; secure session/CSRF/CORS design is. | **Documented and supported** |
| Can the gateway be built and tested without a tenant? | Yes for protocol, JWT validation, policy, mocks, token-isolation, persistence, telemetry, and UI tests. No for real consent, Graph permissions, Work IQ tool behavior, throttling, billing, labels, or tenant policy. | **Unverified until Phase 0 tests run** |

## 2. Version and capability snapshot (observed on 2026-12-18)

| Component | Verified current fact | Relevance / caveat |
|---|---|---|
| .NET / ASP.NET Core | .NET 10 is a supported LTS line; project target `net10.0` is feasible. | Align EF Core packages to the `10.0.x` line; the registry also offers 11.x, which is not the target for a .NET 10 project. [T34] |
| Official MCP C# SDK | `ModelContextProtocol` **2.5.0**, published 2026-12-18; `ModelContextProtocol.AspNetCore` **2.5.0**; prior stable 2.4.1 (2026-12-04). Packages are Apache-2.0 and target .NET 10 and .NET Standard 2.0; ASP.NET Core package targets net10.0. | 2.5.0 is same-day fresh; pin/lock and evaluate its release notes. Do not rely on unqualified “latest.” [T15][T16] |
| MCP transports / features | Three transports: stdio, Streamable HTTP (recommended for remote), and legacy SSE. ASP.NET Core `MapMcp()` hosts Streamable HTTP. | Work IQ MCP endpoint is documented as MCP; its exact transport binding still needs a handshake test. [T3][T17] |
| MCP tool surface | Attribute tools, `Create` factories, `McpRequestHandler`, low-level filters; streaming/progress content support; schema generated from .NET signatures. | Good fit for typed gateway tools; do not expose Work IQ's generic path/mutation tools verbatim. [T18] |
| MCP filtering | Message filters (`WithMessageFilters`, incoming/outgoing) and request-specific filters (`WithRequestFilters`: list-tools, call-tool, etc.). `ConfigureSessionOptions` can modify a session's tool collection for route/session-based filtering. | Per-session filtering requires stateful sessions; stateless mode is recommended when server-to-client requests are unnecessary. [T17][T19][T20] |
| MCP DI/security | Tool methods can accept `McpServer`, `ClaimsPrincipal`, and services registered through DI; filters can read `context.Services`. Protected-server sample uses JWT bearer auth, OAuth metadata, `RequireAuthorization()`, and per-request `HttpContextAccessor`. | The docs reviewed do **not** explicitly define scoped-service lifetime per tool invocation. Per-request DI isolation is a must-test assumption, not a documented guarantee. [T18][T19][T20] |
| MSAL.NET | `Microsoft.Identity.Client` **4.94.0** stable, targets net8.0/netstandard2.0 and is usable from net10.0 apps; `Microsoft.Identity.Web` **4.19.0** supports net10.0. | Prefer Identity.Web's ASP.NET Core token-acquisition/token-cache integration over hand-rolled MSAL caches. [T21][T23] |
| Microsoft Graph .NET SDK | `Microsoft.Graph` **6.13.0** stable; net8.0/netstandard2.0 compatible; Kiota-generated. No v7 stable was visible on NuGet. | v6 is the current verified line; do not plan on an unreleased v7. Includes paging, retry handlers, batch helpers per Graph SDK overview. [T13][T24] |
| Older Copilot APIs SDK | `Microsoft.Agents.M365Copilot` **1.13.0** on NuGet; docs label the Copilot APIs client libraries (C#/TypeScript/Python) **Preview** and warn against production preview use. | Separate from the Graph SDK and **not a Work IQ SDK**. Its README sample uses Azure.Identity device-code auth for a console Retrieval call; do not copy that flow into a BFF. [T35][T36] |
| OPA | Official REST API (Data API evaluates rules), official WASM target (`opa build -t wasm`). | Sidecar REST is operationally simple; WASM needs a host/runtime ABI implementation or community SDK. OPA docs say community SDKs exist for Wasm; none was verified as Microsoft-supported .NET. [T25][T26] |
| In-process Rego | Microsoft-owned NuGet `Rego` **1.5.1** (MIT), repo `microsoft/rego-cpp`; README says it is “largely compatible with v1.8.0 of the language” and exposes an `Interpreter` in-process. | Not the OPA Go runtime; no claim of full OPA built-in/bundle/management parity. Use only behind a policy interface and test against OPA’s semantics. [T27] |
| OpenTelemetry .NET | Current stable packages **1.22.0** (SDK, hosting, ASP.NET Core and HTTP instrumentation). | Instrument gateway, outbound Graph/Work IQ calls, policy timing, throttling, and cost-related counts; redact tokens/content. [T28][T29] |
| Persistence | EF Core SQLite **10.0.16** (10.x latest observed); Npgsql.EntityFrameworkCore.PostgreSQL **10.0.4** (10.x latest observed). | SQLite for local/single-node Phase 0; PostgreSQL before a multi-user pilot. [T30][T31] |
| Frontend | React **19.3.1**; `@fluentui/react-components` **9.75.3**; legacy `@fluentui/react` v8 still published separately. | Use v9 components with React 19; do not start on v8. Accessibility tests and strict CSP remain project work. [T32][T33] |

## 3. Recommended reference architecture (thin, read-only first)

1. **React + Fluent UI v9 BFF frontend.** The browser talks only to the ASP.NET Core BFF using a secure, HttpOnly, SameSite session cookie. It never receives Work IQ or Graph tokens. Use authorization code + PKCE in the BFF; add anti-forgery and strict CORS if the SPA is a separate origin. This avoids the SPA public-client problem for OBO. [T22]
2. **Inbound interfaces sharing one application service.** Browser endpoints and an ASP.NET Core MCP endpoint (via `ModelContextProtocol.AspNetCore`) call the same gateway tool service. A stdio host can reuse the same tool classes later for desktop clients. [T16][T17]
3. **Per-request identity and policy gate.** Authenticate the caller; build a request context from validated claims (`tid`, `oid`, session/app client), tool name, normalized arguments, operation, and proposed resource scope. Call OPA before any outbound data call or token acquisition; default deny on policy errors/timeouts. [T25]
4. **Typed tool adapters, not a generic path proxy.** Phase 0/1 tools are explicit read-only use cases, e.g. proposed gateway names `find_work_context` → Work IQ MCP `retrieve`, and `get_my_profile` / `find_my_files` → Graph. These are gateway names, not alleged Work IQ names. [T2][T4]
5. **Outbound Work IQ MCP client.** Use the official SDK client over Streamable HTTP to `https://workiq.svc.cloud.microsoft/mcp` once live compatibility is confirmed. Obtain a Work IQ-audience token through the BFF's delegated token acquisition. Start with `WorkIQAgent.Ask` only; verify the live tool schema. [T2][T4][T6][T17]
6. **Outbound Graph client.** Use a per-user Graph SDK client carrying only the delegated scopes needed by that tool (e.g. `User.Read`, `Files.Read.All`/`Sites.Read.All` only if file/site tools are in scope). Do not use a shared app-only Graph client for a delegated gateway. [T13][T24]
7. **Policy sidecar and metadata store.** Run OPA as a co-located sidecar behind `IPolicyEngine`; store only audit metadata,user-to-session references, budgets, and cached non-sensitive catalog data in EF Core. Never store bearer tokens in plaintext. [T25][T30]
8. **OpenTelemetry + separate audit stream.** Export OTLP traces/metrics/logs to a collector; emit a separate append-only audit record containing decision, tool, resource class, outcome, correlation ID, and usage—not full mail/file bodies. [T28]

## 4. Authentication and token-acquisition design

### 4.1 Acceptable flow

```
Browser —(OIDC auth code + PKCE, cookie)—> ASP.NET Core BFF
BFF —(MSAL.NET / Microsoft.Identity.Web delegated cache)—> browser session
BFF —(policy allow)—> acquire delegated token for Work IQ or Graph
BFF —(Work IQ access token, audience api://workiq.svc.cloud.microsoft)—> Work IQ MCP
BFF —(Graph access token, user context)—> Microsoft Graph
```

### 4.2 Rules and evidence

- Work IQ APIs accept **delegated user** auth, support OBO, and do **not** support application-only auth. The quickstart's server-side-agent note instructs confidential-client registration with OBO for a web app; the public-client sample is for local sample convenience. [T1][T7]
- Request Work IQ scope `api://workiq.svc.cloud.microsoft/WorkIQAgent.Ask`. The docs establish this for REST Chat and MCP `retrieve`; do not request `WorkIQ.Act` or `WorkIQ.Read` until their tool mapping and necessity are confirmed. Scope use is **Tenant-dependent** on admin consent. [T4][T6][T9]
- A Microsoft Graph access token must not be sent to Work IQ. A Work IQ access token must not be sent to Graph. Use separate token acquisition calls with distinct scopes and audiences. [T6][T7]
- OBO is for user principals. The OBO docs explicitly say application-only tokens cannot be exchanged as if they represent the user. An `assertion` must be for the middle-tier API; a Graph token cannot be redeemed by the gateway. [T22]
- Use a certificate or federated credential for the confidential client where supported; if a secret is unavoidable, store it in a managed secret store and rotate it. This is an engineering recommendation, not a tenant-specific fact.
- MSAL.NET handles token caching/refresh; do not make browser-to-Work-IQ calls directly. Production token cache must be encrypted and partitioned by tenant/user; injection of test token providers is required for offline tests. [T21][T23]
- Conditional Access and claim challenges can require a new user interaction during OBO. Propagate the `WWW-Authenticate` challenge to the client instead of retrying the same cached token. [T22]
- For parent/child tenants, enforce sign-in at the user's home tenant authority and use a multitenant registration; otherwise Work IQ returns `400 AuthenticationError`. This is **Tenant-dependent**. [T1]

**Status:** delegated BFF/OBO pattern is **Documented and supported**; end-to-end success with this app registration, tenant Conditional Access, and Work IQ is **Unverified** until live tests.

## 5. MCP C# SDK and DI evaluation

### 5.1 What is verified

- `ModelContextProtocol.AspNetCore` is the official package for an HTTP-hosted MCP server in ASP.NET Core; `WithHttpTransport()` and `MapMcp()` are documented. Stdio uses `WithStdioServerTransport()`. [T16][T17]
- Client-side Streamable HTTP uses `HttpClientTransport` with `TransportMode = StreamableHttp` or automatic fallback to SSE; the client supports OAuth options. That confirms SDK capability, not Work IQ endpoint interoperability. [T17]
- `.WithToolsFromAssembly()` / `.WithTools<T>()` register tools. Tool methods can accept injected services and `ClaimsPrincipal`; per-request `HttpContextAccessor` is used in the official protected sample. [T16][T18][T20]
- `WithRequestFilters` supports list-tools and call-tool interception (for example logging, policy checks, modifying the tool list); `WithMessageFilters` applies at the JSON-RPC message layer. Per-session tool filtering via `ConfigureSessionOptions` requires stateful sessions in that sample. [T19][T20]
- The same docs favor **explicit stateless mode** for servers that do not need server-initiated requests; it simplifies horizontal scaling and avoids session-affinity requirements. [T17]

### 5.2 What must be proven locally before relying on it

| Claim / need | Current evidence | Phase 0 action |
|---|---|---|
| Scoped DI service is isolated per HTTP request/tool call | Docs say DI services and `ClaimsPrincipal` are injectable, but found no explicit per-request lifetime contract for tools | Register a scoped, identity-bearing context; run concurrent calls for different test users and fail if context leaks |
| Stateless MCP server works with gateway auth and tool filters | Documented and sampled; per-session filtering sample uses stateful mode | Prefer stateless; enforce identity/policy inside each tool call, not in session configuration |
| SDK 2.5.0 API names match current docs | NuGet 2.5.0 published on research day; docs main and versioned getting-started use different session option names (`SessionMode` vs. `Stateless`) | Compile against the pinned version; read that tag's release notes/API XML |
| Work IQ OAuth discovery is consumed correctly by SDK client | Work IQ exposes protected-resource metadata; SDK supports client OAuth; no end-to-end evidence found | Raw OAuth metadata fetch + token handshake, then SDK; record exact failure body if rejected |
| Inbound MCP clients can call the gateway | SDK sample and docs support Streamable HTTP; clients vary | Test two independent MCP clients plus the SDK client before promising compatibility |

## 6. OPA / Rego integration options

| Option | How it works | Status | Recommendation |
|---|---|---|---|
| **OPA sidecar over REST** | Run OPA as a co-located service; POST input to the documented Data API decision path; fail closed on timeout/5xx/malformed response. | **Documented and supported** by OPA; gateway integration **Unverified** | **Default for Phase 0/1.** One policy-engine contract; easy policy tests, logs, bundle updates, independent scaling. Co-locate for latency and require auth/TLS or loopback-only network. [T25] |
| **Microsoft `Rego` NuGet in-process** | `Interpreter` adds modules/data, sets input, runs a query in the .NET process. | **Documented and supported** as a package exists; production equivalence to OPA is **Unverified** | Spike only if sidecar latency is unacceptable. Pin version, run same policy corpus against both engines, reject if semantics diverge. [T27] |
| **OPA WASM** | Compile Rego with `opa build -t wasm`; host must implement ABI/memory/import built-ins or use a Wasm SDK. | **Unsupported out of the box** for .NET (no Microsoft/OPA .NET host verified); **Unverified** with a community host | Defer. It is more complex than a sidecar and has documented built-in limitations (e.g. `http.send` not native). [T26] |
| **C# allowlist only** | Hard-coded tool/operation allowlist plus argument validation. | **Documented and supported** as ordinary app code, but not Rego policy | Acceptable temporary Phase 0 guard behind the same `IPolicyEngine` interface; do not call it OPA/Rego compliance. |

**Recommended policy inputs (minimum):** `tenant_id`, `user_id`/subject, `client_id`, `tool`, `operation` (`read` only initially), `resource_kind`, normalized resource identifiers/capability names, requested result limit, and request correlation ID. Do not feed raw message bodies or access tokens to OPA. **Fail-closed rule:** missing identity, unknown tool, non-read operation, unknown source, policy timeout, or malformed OPA response ⇒ deny. Log the deny reason without sensitive arguments. This gateway policy is separate from Work IQ's built-in tenant policy. [T5][T25]

## 7. Storage, telemetry, and UI feasibility

- **SQLite (Phase 0):** use for audit/decision metadata, budget counters, session references, and fixtures in local/dev and single-node prototypes. The EF Core SQLite docs list no schemas/sequences/native database-generated concurrency tokens, limited translation for `DateTimeOffset`, `TimeSpan`, and `ulong`, decimal translation caveats, table-rebuild migrations, and an abandoned `__EFMigrationsLock` recovery issue. Do not put production multi-user state on SQLite. [T30]
- **PostgreSQL (Phase 1):** switch before a multi-user or multi-replica pilot. Keep provider-neutral domain logic and test the same migrations/constraints on both. Tenant/user scoping must be explicit in application queries and tests; no claim is made here that the provider supplies row-level security automatically. [T31]
- **OpenTelemetry:** instrument inbound requests, auth outcome, policy decision latency, Graph/Work IQ call latency, MCP tool errors, 401/403/429 counts, result counts, and token acquisition cache hit/miss. Use W3C trace context into outbound calls where the downstream accepts it. Redact `Authorization`, cookies, refresh/access tokens, message bodies, subjects, file names/URLs as policy requires. Add a separate immutable audit record for “who asked what, which policy allowed/denied, which source was touched”; telemetry retention is not an audit trail. [T28]
- **React + Fluent UI v9:** current `@fluentui/react-components` 9.75.3 is appropriate for chat, citations, source filters, consent/spending state, and read-only result cards. Prefer a small surface with keyboard access, visible focus, reduced motion, and clear distinction between model-generated prose and cited source metadata. Do not render model HTML or URLs unsafely; render Markdown through a strict sanitizer or as structured text. [T32][T33]

## 8. What can be validated without a tenant vs. what needs one

| Workstream | No tenant credentials needed (Phase 0) | Live tenant required (Phase 1) |
|---|---|---|
| Auth / OBO | Local OIDC test issuer and signed test JWTs; validate `iss`, `aud`, `exp`, `nbf`, `tid`, `scp`; exercise invalid signature, wrong audience, expired token, missing scope. Use an injectable token-acquisition abstraction. | Actual Entra app registration, admin consent, user sign-in, Conditional Access/MFA, OBO exchange, token lifetimes/revocation, parent-child/guest authority behavior. |
| MCP server | Official SDK over Streamable HTTP and stdio; tool discovery/call; filters; request cancellation; concurrent users; DI-isolation stress tests; malformed JSON-RPC and oversized arguments. | Real client interoperability, gateway OAuth discovery, proxy/ingress headers, session behavior under production topology. |
| Work IQ MCP client | Hand-rolled local fake MCP server using the SDK; fixture responses for `ask`, `retrieve`, errors, empty content, 429-as-tool-error, preview annotations; schema fixtures copied from docs. | Actual `/mcp` handshake, `tools/list`, OAuth metadata, tool schemas, `retrieve` behavior, citations, `contentProtection`/sensitivity labels, connectors, `agentId` routing, policy messaging. |
| Graph | Stub HTTP handler/gateway returning recorded-shape fixtures; test pagination token handling, `$select` allowlists, 429/`Retry-After`, 403, partial batch failures. | Actual permissions, tenant resource access, `/search/query` behavior, Teams channel access, Planner plan access, SharePoint geo access, throttling and quotas. |
| Policy | `opa test` unit tests for every allow/deny path; sidecar timeout/5xx; fail-closed tests; argument normalization and bypass attempts; policy/audit correlation. | Tenant-specific allowlists, spending-policy signals (if exposed via admin APIs), approval workflow, policy rollout ownership. |
| Persistence / telemetry / UI | SQLite integration; PostgreSQL with local container; OTel collector/exporter; token redaction tests; React component/accessibility tests; CORS/CSRF tests. | Load profile, data residency, retention/legal hold, SIEM/export, real latency and cost dashboards. |
| Billing / compliance | No real validation possible from public docs. | Copilot Credits billing/spending limits, Copilot license vs. no-license behavior, audit/compliance review, DLP/sensitivity outcomes. |

**Status of offline validation items:** planned; **Unverified until executed**. Do not report mocked tests as tenant validation.

## 9. Risks and mitigations

| Risk | Severity | Evidence / why | Mitigation |
|---|---|---|---|
| Work IQ docs and contracts drift; existing inconsistencies | High | Tool count, permission count, parameter examples, and pagination examples disagree in official docs. [T2][T3][T6] | Runtime `tools/list` + schema snapshot tests; pin protocol expectations; allowlist tool names and parameters; no raw passthrough. |
| Same-day SDK release / API drift | Medium | `ModelContextProtocol` 2.5.0 published 2026-12-18 and docs show session option naming differences. [T15-T17] | Pin exact version and transitive lock; prefer prior stable if 2.5.0 has unverified regressions; compile/test both. |
| User-context leak across concurrent requests | High | DI/ClaimsPrincipal availability is documented, but per-request scoped lifetime was not explicitly guaranteed in reviewed docs. [T18] | Scoped identity context; never cache per-user clients in singleton; concurrency tests across tenants/users; fail closed on mismatch. |
| OBO / Conditional Access / multi-tenant failures | High | OBO is user-only; CA can interrupt exchange; parent-child issuer mismatch returns errors. [T1][T22] | Use Identity.Web/MSAL patterns; surface claim challenges; test tenant topology; do not cache failed exchanges. |
| Over-broad permissions / accidental writes | High | Broad `WorkIQ.Read`/`Act`; mutations policy-controlled; some Graph methods are app-only. | Start `WorkIQAgent.Ask`; read-only typed tools; never add app-only Graph for a delegated flow; policy denies writes; admin reviews scopes. |
| Unpublished Work IQ quotas/cost | High | No numeric Work IQ rate limits or per-operation Copilot Credit rates found. | Per-user/tenant budget caps in gateway + spending policies; measure pilot; backoff+jitter; circuit breaker; no infinite retries. |
| Prompt injection / unsafe grounding | High | Retrieved email/docs/Teams text is untrusted; sanitization is preview and not a guarantee. [T4] | Treat retrieved content as data; no tool execution from content; strict output encoding; redact; source metadata; human confirmation for future actions. |
| Graph throttling / search mismatch | Medium | Outlook per-mailbox caps, Teams rps limits, Planner limits unavailable, search size mismatch. | Cache metadata, bounded `$top`, no bulk crawling, honor `Retry-After`, use delta/webhooks later, telemetry per source. |
| Policy sidecar unavailable or too slow | Medium | Synchronous policy gate adds a network hop. | Colocated sidecar, short timeout, fail-closed, health checks, capacity headroom; do not silently bypass. |
| SQLite production misuse | Medium | Documented provider limits and migration/concurrency gaps. | Restrict by environment/config; require PostgreSQL for multi-user pilot; migration rehearsal. |
| Data residency / cloud unsupported | High | No Work IQ availability matrix found; Work IQ uses commercial host in docs. | Contract/legal/tenant confirmation before any pilot; do not claim GCC/DoD support. |

## 10. Open questions to resolve before Phase 1

1. Which tenant, cloud, region, and pilot group are in scope; is Work IQ available there and is usage-based billing approved?
2. Who will perform the Global Administrator service-principal setup, grant admin consent, and assign the pilot users to a Work IQ API spending policy with a hard cap?
3. What is the fourth broad Work IQ permission, what gates each MCP tool, and can the pilot stay on `WorkIQAgent.Ask` only? [T2][T6]
4. What numeric Work IQ throttles and Copilot Credit rates apply; what propagation delay should the UI explain?
5. Does the selected Work IQ MCP transport/OAuth flow work with the C# SDK client and the gateway's ingress/proxy?
6. Which Graph sources are in the first release: profile + files only, or also mail/calendar/Teams/Planner? Are the admin-consented delegated scopes approved?
7. What are the retention, audit, DLP, sensitivity-label, and data-residency requirements; may audit metadata be stored, and for how long?
8. Is prompt-sanitization preview acceptable, or must Phase 1 remain limited to non-user-content metadata until it is GA?
9. Will the inbound agent channel require per-agent identity/consent, or only user-delegated calls? If per-agent, that is a separate identity design.
10. Which API path is authoritative if Work IQ tools-over-REST becomes available: MCP only for Phase 1, or dual adapters?

## 11. Recommended Phase 0 / Phase 1 scope

### Phase 0 — offline, no tenant credentials (thin vertical slice)

- ASP.NET Core `net10.0` solution; React + Fluent UI v9 shell; strict BFF cookie auth behind a local OIDC test issuer.
- One inbound MCP endpoint using pinned `ModelContextProtocol.AspNetCore`; two proposed read-only tools: one `retrieve`-shaped Work IQ adapter and one Graph profile adapter. No generic `fetch`/`do_action` passthrough; no writes.
- Local fake Work IQ MCP server + Graph stub; policy sidecar with Rego unit tests and fail-closed tests; SQLite; OTel console/OTLP; correlation IDs; token/content redaction.
- Exit: all offline tests pass, including concurrent-user DI isolation, wrong-audience token rejection, OPA deny, 429 handling, and no secret/content leakage in logs. No live-tenant claim yet.

### Phase 1 — one-tenant, read-only pilot

- Tenant enablement, service principal, billing plan/spending policy with cap, delegated admin consent for the minimal Work IQ scope and specific Graph scopes.
- Live Work IQ MCP `tools/list` and retrieve test; live Graph profile/site/file reads; OBO with a BFF confidential client; PostgreSQL and OPA sidecar in the deployment topology.
- Pilot group and bounded use cases (e.g. search grounding and file/profile metadata). Kill switches: disable Work IQ MCP policy, remove Work IQ API from the cohort's spending policy, and disable the gateway feature flag.
- Exit: authorization/citation/retention/cost/latency checks on the live-test checklist pass; rollback is rehearsed; decisions logged.

### Explicitly deferred

`create_entity`, `update_entity`, `delete_entity`, `do_action`, `WorkIQ.Act` requests, Work IQ A2A delegation, real-time transcripts, long-running tasks, Teams/webhook subscriptions, SharePoint Embedded, connector reads, Dataverse/Power BI retrieval, multi-tenant/guest production support, and any write-capable agent workflow.

## 12. Live-test checklist (Phase 1 gate)

- [ ] Global Administrator confirms tenant enablement and service principal exists; billing plan and spending policy cover every pilot user; cap and alert route are set. [T5][T7]
- [ ] Admin consent recorded for exact delegated scopes; no unexpected application permissions; no app-only Work IQ token.
- [ ] BFF OBO succeeds for a pilot user; invalid audience, missing scope, missing consent, and expired token each produce the expected 401/403/consent challenge.
- [ ] Conditional Access/MFA challenge and parent-child/guest sign-in behavior documented with screenshots/traces.
- [ ] Work IQ `/mcp` OAuth metadata fetched; `tools/list` captured with exact names/schemas; requested allowlist matches; unexpected tools denied.
- [ ] `retrieve` returns results in the documented `structuredContent` path for a known site/file and for an empty query; `isError`, `stoppedReason`, result count, citations, and `contentProtection` behavior recorded.
- [ ] Work IQ `ask` (if enabled) and retrieve costs appear in cost reporting; per-user/tenant spending limit tested in a non-production window.
- [ ] Graph permissions checked for profile, selected site(s)/library(ies), file metadata, and any approved mail/calendar/Teams/Planner call; access to an unpermitted item is denied.
- [ ] Work IQ tenant policy blocks mutations by default; direct `do_action`/write attempt from a test client is denied and logged.
- [ ] Throttling behavior tested: Graph 429 with `Retry-After`, Work IQ tool error carrying 429, unknown retry delay, and policy denial (not retried).
- [ ] Cross-user isolation test: two users in the same tenant and, if applicable, two tenants cannot retrieve each other's cached responses, tokens, traces content, or audit records.
- [ ] Sanitization annotations and source labels observed; no retrieved content executed as instructions; logs contain no raw message bodies or tokens.
- [ ] Webhook subscriptions (only if in scope) pass endpoint validation, use `clientState` validation, and handle lifecycle events and renewal limits. [T14]
- [ ] Postgres-backed audit/usage records meet retention/export requirements; OTel dashboards show rate, latency, 401/403/429, result count, and cost indicators.
- [ ] Rollback drill: disable gateway feature flag and remove cohort from Work IQ API spending policy; confirm propagation and user-facing error behavior.
- [ ] Pilot exit review: citation accuracy, permission correctness, usability, cost per task, latency, and open risks accepted by the business/security owner.

## 13. Residual unknowns

- Actual Work IQ MCP interoperability with C# SDK 2.5.0 (or pinned 2.4.x), including OAuth discovery and Streamable HTTP behavior.
- Per-request scoped DI lifetime behavior for MCP tool classes, and whether stateless mode preserves all required request context through SDK filters.
- Work IQ quota/cost rates, availability in the target cloud/region, fourth permissions, and tools-over-REST status.
- Whether OBO from this BFF registration works with the tenant's Conditional Access and any Work IQ-specific consent constraints.
- In-process `Rego` package compatibility with the OPA policy corpus; OPA sidecar latency under pilot load.
- Graph `$search`/`/search/query` constraints and permissions for each selected data source; search size-cap discrepancy.
- Legal/compliance approval for storing audit metadata and model-facing snippet caching (no content caching is assumed here).

## 14. Sources (all accessed 2026-12-18)

- **T1** Work IQ API overview — https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/work-iq/api-overview
- **T2** Work IQ MCP overview — https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/work-iq/mcp/overview
- **T3** Work IQ MCP tool reference — https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/work-iq/mcp/tool-reference
- **T4** Work IQ retrieve tool — https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/work-iq/mcp/retrieve
- **T5** Work IQ MCP policy governance — https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/work-iq/mcp/policy-governance-mcp
- **T6** Work IQ API permissions — https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/work-iq/permissions
- **T7** Work IQ A2A quickstart — https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/work-iq/a2a/quickstart
- **T8** Work IQ migration guide — https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/work-iq/mcp/migrate-retrieval-api
- **T9** Work IQ REST overview — https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/work-iq/rest/overview
- **T10** Microsoft 365 Copilot APIs overview — https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/copilot-apis-overview
- **T11** Copilot Retrieval API overview — https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/api/ai-services/retrieval/overview
- **T12** Copilot Chat API overview — https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/api/ai-services/chat/overview
- **T13** Graph SDK overview — https://learn.microsoft.com/en-us/graph/sdks/sdks-overview
- **T14** Graph throttling and change-notification overviews — https://learn.microsoft.com/en-us/graph/throttling and https://learn.microsoft.com/en-us/graph/change-notifications-overview
- **T15** NuGet `ModelContextProtocol` 2.5.0 and `ModelContextProtocol.AspNetCore` 2.5.0 — https://www.nuget.org/packages/ModelContextProtocol and https://www.nuget.org/packages/ModelContextProtocol.AspNetCore
- **T16** MCP C# SDK getting started — https://csharp.sdk.modelcontextprotocol.io/v1/concepts/getting-started.html
- **T17** MCP C# SDK transports — https://csharp.sdk.modelcontextprotocol.io/v1/concepts/transports/transports.html
- **T18** MCP C# SDK tools — https://csharp.sdk.modelcontextprotocol.io/v1/concepts/tools/tools.html
- **T19** MCP C# SDK filters — https://github.com/modelcontextprotocol/csharp-sdk/blob/main/docs/concepts/filters.md
- **T20** MCP C# SDK protected-server and per-session samples — https://github.com/modelcontextprotocol/csharp-sdk/tree/main/samples/ProtectedMcpServer and https://github.com/modelcontextprotocol/csharp-sdk/tree/main/samples/AspNetCoreMcpPerSessionTools
- **T21** NuGet `Microsoft.Identity.Client` 4.94.0 — https://www.nuget.org/packages/Microsoft.Identity.Client
- **T22** Microsoft identity platform OBO flow — https://learn.microsoft.com/en-us/entra/identity-platform/v2-oauth2-on-behalf-of-flow
- **T23** NuGet `Microsoft.Identity.Web` 4.19.0 — https://www.nuget.org/packages/Microsoft.Identity.Web
- **T24** NuGet `Microsoft.Graph` 6.13.0 — https://www.nuget.org/packages/Microsoft.Graph
- **T25** OPA REST API reference — https://www.openpolicyagent.org/docs/rest-api
- **T26** OPA WebAssembly documentation — https://www.openpolicyagent.org/docs/wasm
- **T27** NuGet `Rego` 1.5.1 — https://www.nuget.org/packages/Rego
- **T28** OpenTelemetry .NET getting started — https://opentelemetry.io/docs/languages/dotnet/getting-started/
- **T29** NuGet `OpenTelemetry` 1.22.0 (and instrumentation packages) — https://www.nuget.org/packages/OpenTelemetry
- **T30** EF Core SQLite provider limitations — https://learn.microsoft.com/en-us/ef/core/providers/sqlite/limitations
- **T31** NuGet version indexes — https://api.nuget.org/v3-flatcontainer/microsoft.entityframeworkcore.sqlite/index.json and https://api.nuget.org/v3-flatcontainer/npgsql.entityframeworkcore.postgresql/index.json
- **T32** Fluent UI repository — https://github.com/microsoft/fluentui
- **T33** npm packages `@fluentui/react-components` 9.75.3 and `react` 19.3.1 — https://www.npmjs.com/package/@fluentui/react-components and https://www.npmjs.com/package/react
- **T34** .NET support policy — https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core
- **T35** Microsoft 365 Copilot APIs client libraries (Preview) — https://learn.microsoft.com/en-us/microsoft-365/copilot/extensibility/sdks/api-libraries
- **T36** NuGet `Microsoft.Agents.M365Copilot` 1.13.0 — https://www.nuget.org/packages/Microsoft.Agents.M365Copilot
