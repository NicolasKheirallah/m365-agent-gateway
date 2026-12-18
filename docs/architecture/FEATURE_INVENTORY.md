# Feature inventory: code ↔ evidence map

Status terms: **Offline-verified** = exercised by automated tests or static checks in this
repository; **Synthetic-only** = returns labelled synthetic data and makes no Microsoft call;
**Live-unverified** = implemented but no credentialed Microsoft tenant run occurred; **Not
implemented** = intentionally absent. See [FEATURES.md](../../FEATURES.md) for the product view.

| Capability | Code | Tests / evidence | Status |
|---|---|---|---|
| Stateless MCP Streamable HTTP endpoint | `Server/Mcp/McpGatewayEndpoint.cs`, `Program.cs` | MCP tests via official C# SDK; E2E fixture via official TypeScript SDK | Offline-verified |
| Per-agent filtered `tools/list` | `ToolExecutionPipeline.ListVisibleToolsAsync` | MCP tests; browser contract checks | Offline-verified |
| Structured tool results (text + `structuredContent`) | `McpGatewayEndpoint.cs`, `Core/Tools/ToolContracts.cs` | MCP tests; envelope contract | Offline-verified |
| 11 reviewed Microsoft 365 tools | `Infrastructure/Tools/ToolCatalog.cs` | Catalog schema test; policy & approval tests | Offline-verified / synthetic or live-unverified per provider |
| Schema validation before execution | `Infrastructure/Tools/SchemaValidation.cs` | Unit tests; MCP validation tests; E2E Tool Explorer | Offline-verified |
| Output contract validation + redaction | `SchemaValidation.cs`, `ResponseSanitizer.cs` | Sanitizer/schema tests | Offline-verified |
| Mock provider | `Infrastructure/Providers/MockMicrosoft365Provider.cs` | MCP tests; E2E; always `isSynthetic=true` | Synthetic-only |
| Microsoft Graph provider | `Infrastructure/Providers/GraphMicrosoft365Provider.cs` | Compile/build + fixture provider pipeline tests | Live-unverified |
| Entra JWT validation (signature, issuer, audience, lifetime, tenant, client, scope, role) | `Infrastructure/Security/EntraTokenValidator.cs` | 11 signed-token tests; OBO/application integration fixture tests | Offline-verified with generated RSA keys; live-unverified |
| OBO exchange (MSAL) | `Infrastructure/Security/MsalConnectionTokenService.cs` | Fake OBO provider in pipeline tests; failure has no fallback | Live-unverified |
| Application token acquisition (MSAL / Azure.Identity) | `MsalConnectionTokenService.cs` | Fake application provider in pipeline tests | Live-unverified |
| Interactive delegated Mode A execution | — | Not implemented; delegated connections fail closed | Not implemented |
| Work IQ delegated tools | — | Absent from catalog; see research brief | Not implemented |
| Deny-by-default policy evaluator (built-in) | `Infrastructure/Policy/BuiltInPolicyEvaluator.cs`, `PolicyValidator.cs` | Policy tests + shared parity cases | Offline-verified |
| OPA/Rego adapter + policy | `OpaPolicyEvaluator.cs`, `policies/rego/` | OPA parity and fail-closed tests; 16 Rego tests | Offline-verified |
| Approval gate, exact binding, atomic consume | `Infrastructure/Approvals/ApprovalService.cs` | MCP approval/replay/version tests; pipeline output-failure test; expiry sweep test | Offline-verified |
| Approval expiry worker | `Infrastructure/Approvals/ApprovalExpiryWorker.cs` | Registered worker asserted + sweep test | Offline-verified |
| Per-agent/category rate limiter | `Infrastructure/RateLimiting/InMemoryRateLimiter.cs` | Rate-limit MCP + E2E policy case | Offline-verified (process-local only) |
| Hash-chained audit + verification | `Infrastructure/Audit/AuditService.cs` | Tamper-detection test; MCP + approval audit verification | Offline-verified; in-DB tamper-evident only |
| Admin API (session, overview, agents, connections, tools, policies, approvals, audit, security, diagnostics, settings) | `Server/Endpoints/AdminEndpoints.cs` | MCP/Security integration tests; Playwright E2E; admin UI | Offline-verified |
| Fluent UI admin console (10 views) | `apps/admin-console/src/` | 17 Vitest tests; 12 Playwright tests incl. Axe and mobile; 13 screenshots | Offline-verified |
| Dockerfile / Compose / Helm / workflows | `Dockerfile`, `deploy/`, `.github/` | `scripts/verify-deploy.mjs` static checks | Static-only; runtime not exercised |
| PostgreSQL, Redis, multi-replica coordination | — | None | Not implemented |
| Cost/billing metering | — | UI reports "not metered" | Not implemented / disclosed |
