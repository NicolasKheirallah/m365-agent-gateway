# Architecture review

**Date:** 2026-12-19 · **Baseline:** `aa1a6dc` · **Current design:** [ARCHITECTURE.md](../../ARCHITECTURE.md),
[docs/architecture/README.md](README.md), [ADRs](../adr/README.md).

## Overall assessment

The modular monolith (`Core` contracts, `Infrastructure` capabilities, `Server` host, separate
React console) is the right shape for this product. There is no case for microservices: the
pipeline is latency-sensitive, transactional (approval consumption plus audit), and operated by small
teams. **Do not split services.** Every recommendation below is incremental.

What is good and should be preserved:

- One linear `ToolExecutionPipeline` that every call must pass through.
- Identity mode as data on the connection, validated at two layers.
- Compile-time tool catalogue with strict schemas.
- Serialized state change + audit append in one transaction for admin mutations.
- `TimeProvider` and fakes everywhere, which made 90 deterministic tests possible.

What limits the next stage:

1. The admin plane has no tenancy or role model.
2. Key management is implicit.
3. The policy model cannot express argument constraints or conditional approval.
4. Audit append is a global critical section and verification is O(n).
5. There is no place for gateway-wide runtime state (emergency stop, tool kill switch).
6. Token services keep unbounded, never-invalidated caches.
7. There is no provider type for upstream MCP servers (needed for Work IQ) that keeps the catalogue
   closed.
8. Pipeline stages are a 680-line method; stage-level telemetry and testing are hard.
9. Persistence is SQLite-specific in places (WAL pragmas, `ExecuteUpdate` semantics relied on for
   concurrency).
10. The admin API is hand-documented and unversioned.

## Findings

### AR-01 Tenant-aware administrative plane

1. **Current:** `GatewayPrincipal` for admins carries `TenantId` but no endpoint uses it; one
   `AdminOnly` policy.
2. **Problem:** global admin from any allowed tenant (SR-01); no roles (SR-03).
3. **Consequence:** cross-tenant escalation; no separation of duties.
4. **Solution:** `AdminScope` value (home tenant + optional tenant set + roles) resolved once in the
   authentication handler; endpoint filters `RequireRole(...)`; repository queries take the scope.
5. **Alternatives:** separate gateway per tenant (operationally heavy); rely on Entra single-tenant
   app only (insufficient for MSPs).
6. **Trade-offs:** every admin query gains a predicate; tests multiply.
7. **Migration:** default scope = home tenant, all roles for existing Administrator role holders;
   new roles opt-in; bootstrap key = Administrator in home tenant.
8. **Testing:** per-endpoint role table test; two-tenant fixtures.
9. **Effort:** M. 10. **Priority:** Must (AGW-AUTH-001, AGW-SEC-001).

### AR-02 Key management abstraction

1. **Current:** `AddDataProtection().PersistKeysToFileSystem(data/keys)`.
2. **Problem:** unprotected keys beside the data (SR-02); no rotation or escrow story.
3. **Consequence:** at-rest encryption is ineffective on Linux.
4. **Solution:** `Gateway:DataProtection` options with store (FileSystem/Blob) and protection
   (Certificate/KeyVault/DPAPI); Production profile refuses `None`.
5. **Alternatives:** encrypt the SQLite file (SQLCipher): protects the DB but not backups of keys
   and adds native dependencies.
6. **Trade-offs:** Key Vault adds an Azure dependency (optional); certificate option keeps it
   self-hosted.
7. **Migration:** on first start with protection configured, existing keys are re-written protected;
   a pre-migration backup is required and documented.
8. **Testing:** inspect persisted XML; restart decrypts.
9. **Effort:** M. 10. **Priority:** Must (AGW-AUTH-002).

### AR-03 Tool constraint descriptors

1. **Current:** `ToolDefinition.ResourceArgument` (one string) + `PolicyRule.ResourcePrefixes`.
2. **Problem:** cannot express recipient domains, multiple resources, numeric bounds.
3. **Consequence:** writes are only human-gated (SR-05).
4. **Solution:** `ToolDefinition.Constraints`: typed descriptors (`EmailDomainSet("to")`,
   `IdSet("team_id")`, `MaxCount("to")`, `DateRange("start","end")`) that extract normalised values
   from validated arguments. `PolicyRule.Constraints` references descriptor names. Both engines
   receive extracted values, never raw arguments, keeping OPA input small and parity testable.
5. **Alternatives:** JSONPath predicates in policy (too expressive, hard to validate); Rego-only
   (breaks the built-in engine).
6. **Trade-offs:** each new tool must declare descriptors; that is a feature (forces review).
7. **Migration:** policies without constraints behave as today; policy `schemaVersion` 2.
8. **Testing:** shared parity table grows; property tests for extractors.
9. **Effort:** M. 10. **Priority:** Must (AGW-TOOL-003), with AGW-POL-003 in the same schema change.

### AR-04 Audit pipeline

1. **Current:** every `AppendAsync` takes `AuditChainGate` (one semaphore), reads the latest hash,
   inserts; `VerifyChainAsync` streams the whole table.
2. **Problem:** global serialisation of all tool calls and auth failures; verify time grows
   linearly; no external copy.
3. **Consequence:** throughput ceiling; whole-chain rewrite undetectable.
4. **Solution:** keep synchronous append for state-changing admin and approval events (they need
   atomicity); move `tool.invocation` and `auth.failure` events to an in-process channel with a
   single writer that batches inserts and chains them. Add signed checkpoints every N events
   (HMAC or key-vault signature) stored separately and streamed with events to an external sink.
   Verification starts at the last verified checkpoint.
5. **Alternatives:** per-agent chains (complicates global ordering); DB triggers (SQLite-specific).
6. **Trade-offs:** async append means a crash can lose the last few non-critical events; document it
   and flush on shutdown. Critical events stay synchronous.
7. **Migration:** checkpoints added going forward; historical chain verified once and anchored.
8. **Testing:** crash-injection test; load test p95 before/after.
9. **Effort:** M–L. 10. **Priority:** Should (AGW-OBS-002, AGW-OBS-003, AGW-PERF-002).

### AR-05 Gateway runtime state

1. **Current:** no gateway-wide switches.
2. **Solution:** `GatewayState` table (single row + per-tenant rows) with `Mode` (Normal,
   WritesFrozen, ReadAllowlist, Halt) and `DisabledTools`; cached with a 5-second TTL; checked in
   `StructuralDenial` and `ListVisibleToolsAsync`.
3. **Trade-offs:** up to 5 s propagation; acceptable and documented.
4. **Testing:** clock-driven cache expiry test. **Effort:** S. **Priority:** Must (AGW-AGT-009, AGW-POL-007).

### AR-06 Token service hardening

1. **Current:** `MsalClientApplicationFactory` caches one app per connection forever; default
   unbounded MSAL in-memory cache; no client capabilities.
2. **Solution:** key the app cache by `(connectionId, credentialFingerprint, clientId, tenantId)`;
   listen to `IOptionsMonitor`/file watchers for credential changes; configure
   `WithCacheOptions` with size-limited shared cache or a custom `IMemoryCache` serializer with
   sliding expiry; add `WithClientCapabilities(["cp1"])` and claims propagation.
3. **Testing:** rotation test with fake file; memory bound test with 10k synthetic users.
4. **Effort:** M. **Priority:** Should (AGW-AUTH-004, AGW-AUTH-008, AGW-AUTH-009).

### AR-07 Upstream-MCP provider type

1. **Current:** `IMicrosoft365Provider` implementations are hand-written per tool.
2. **Problem:** Work IQ is itself an MCP server with a changing tool list.
3. **Solution:** `UpstreamMcpProvider` that connects as an MCP client with a downstream token, but
   exposes **only** catalogue entries that pin the upstream tool name, a reviewed input/output schema
   hash, operation class and permission contract. Unknown or drifted upstream tools are hidden and
   raise a Security finding. Upstream output passes the same validation and sanitisation.
4. **Alternatives:** generic aggregation (rejected: AGW-WONT-002).
5. **Effort:** L. **Priority:** Should (AGW-WIQ-001, AGW-WIQ-003).

### AR-08 Explicit pipeline stages

1. **Current:** `ExecuteAsync` is one method with local functions; one span.
2. **Solution:** keep the linear order but extract stages into small classes with a shared
   `InvocationContext`; each stage starts a child span (`policy`, `token`, `approval`, `provider`,
   `output`) and returns a `StageResult`. The order stays hard-coded (no plugin pipeline).
3. **Trade-offs:** risk of regressions in a security-critical path; mitigated by the existing 10 MCP
   tests plus new per-stage unit tests written **before** refactoring.
4. **Effort:** M. **Priority:** Should (AGW-OBS-005); schedule after AR-03 to avoid two refactors.

### AR-09 Persistence portability

1. **Current:** SQLite, WAL, single writer; concurrency relies on conditional `ExecuteUpdateAsync`.
2. **Solution:** keep conditional updates (portable); add a PostgreSQL provider with its own
   migrations assembly; replace process-local locks with a `IDistributedLock` abstraction (Postgres
   advisory locks first, Redis optional).
3. **Trade-offs:** two migration sets to maintain; CI matrix doubles for persistence tests.
4. **Effort:** L. **Priority:** Should (AGW-OPS-003, AGW-OPS-004); not before M7.

### AR-10 Versioned admin API

1. **Current:** minimal APIs documented by hand in [API.md](../API.md).
2. **Solution:** `Microsoft.AspNetCore.OpenApi` document at `/api/admin/openapi.json` (admin-only),
   `/api/admin/v1` prefix, compatibility policy.
3. **Effort:** S. **Priority:** Should (AGW-DX-002, AGW-OSS-002).

### AR-11 Configuration validation

1. **Current:** checks scattered across `Program.cs`, `BootstrapAdminProvider`, `DelegatedOAuthService`.
2. **Solution:** `IValidateOptions<GatewaySettings>` with profile-specific rules and `ValidateOnStart`;
   one report rendered in Diagnostics.
3. **Effort:** S. **Priority:** Must (AGW-FND-001).

### AR-12 Front-end styling architecture

1. **Current:** 3,169-line global stylesheet with literal colours; Fluent components wrapped with
   custom classes.
2. **Solution:** Griffel `makeStyles` with Fluent tokens per component; a thin layout layer for the
   shell; delete global rules incrementally page by page.
3. **Effort:** L (incremental). **Priority:** Should (AGW-UX-001). Detail in
   [FLUENT_2_REVIEW.md](../design/FLUENT_2_REVIEW.md).

## Things the architecture should not add

- A plugin pipeline where third parties insert stages.
- A graph database for the permission graph: the data is a few thousand edges derived from four
  tables; compute it on request (see [IDENTITY_MODEL.md](IDENTITY_MODEL.md#permission-graph)).
- A message broker: one process with an in-memory channel suffices until multi-replica, and then
  PostgreSQL `LISTEN/NOTIFY` or an outbox table is enough.
- An OAuth authorization server: Entra is the authorization server (DEC-003).
