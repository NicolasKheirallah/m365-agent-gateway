# Feature inventory: code ↔ evidence map

Status terms: **Offline-verified** = exercised by automated tests or static checks in this
repository; **Synthetic-only** = returns labelled synthetic data and makes no Microsoft call;
**Live-unverified** = implemented but no credentialed Microsoft tenant run occurred; **Not
implemented** = intentionally absent. See [FEATURES.md](../../FEATURES.md) for the product view.

| Capability | Code | Tests / evidence | Status |
|---|---|---|---|
| Stateless MCP Streamable HTTP endpoint | `Server/Mcp/McpGatewayEndpoint.cs`, `Program.cs` | MCP tests via official C# SDK; E2E & bridge via official TypeScript SDK incl. output-schema validation | Offline-verified |
| Stdio bridge for stdio-only / local-LLM hosts | `apps/mcp-stdio-bridge/bridge.mjs` | 3 node:test checks; `e2e/stdio-bridge.spec.ts` via official StdioClientTransport | Offline-verified bridge; not run inside specific LLM apps |
| Per-agent filtered `tools/list` | `ToolExecutionPipeline.ListVisibleToolsAsync` | MCP tests incl. policy tenant-bound exclusion; browser contract checks | Offline-verified |
| Structured tool results (text + `structuredContent`) | `McpGatewayEndpoint.cs`, `Core/Tools/ToolContracts.cs` | MCP tests; envelope contract | Offline-verified |
| 11 reviewed Microsoft 365 tools | `Infrastructure/Tools/ToolCatalog.cs` | Catalog schema test; policy & approval tests; real private-tenant runs completed 8 tools (profile, search_files, list_sites, get_site, list_drives, list_calendar_events, list_mail_metadata, send_email) | Offline-verified; 3 tools (`get_file_metadata`, `get_message_metadata`, `post_teams_message`) remain live-unverified |
| Schema validation before execution | `Infrastructure/Tools/SchemaValidation.cs` | Unit tests; MCP validation tests; E2E Tool Explorer | Offline-verified |
| Output contract validation + redaction | `SchemaValidation.cs`, `ResponseSanitizer.cs` | Sanitizer/schema tests | Offline-verified |
| Mock provider | `Infrastructure/Providers/MockMicrosoft365Provider.cs` | MCP tests; E2E; always `isSynthetic=true` | Synthetic-only |
| Microsoft Graph provider | `Infrastructure/Providers/GraphMicrosoft365Provider.cs` | Compile/build + fixture provider pipeline tests; 2026-12-19 private-tenant live calls for 8 tools across Mode A/OBO/application | Core paths live-validated in one tenant; 3 tools/other tenants live-unverified |
| Entra JWT validation (signature, issuer, audience, lifetime, tenant, client, scope, role) | `Infrastructure/Security/EntraTokenValidator.cs` | 11 signed-token tests; OBO/application integration fixture tests; real client-app token for gateway API scope validated live, tampered `401`, admin `403` | Offline-verified + core live-validated 2026-12-19; CA/MFA/other tenants/admin-role tokens live-unverified |
| Entra administrator onboarding before first connection | `GatewayAuthenticationHandler.cs`, `GatewaySettings.EntraSettings.AllowedTenants` | 4 `AdminOnboardingTests`: Production with bootstrap disabled, first connection registration, non-admin/wrong-tenant/disallowed-client refusals | Offline-verified with signed fixtures; live-unverified |
| OBO exchange (MSAL) | `Infrastructure/Security/MsalConnectionTokenService.cs`, `MsalClientApplicationFactory.cs` | Fake OBO provider in pipeline tests; real private-tenant OBO exchange for 5 Graph reads + approval-gated self-email after real JWT validation; singleton client cache | Live-validated core 2026-12-19; denial/expiry/other tenants unverified |
| Application token acquisition (MSAL / Azure.Identity) | `MsalConnectionTokenService.cs`, `MsalClientApplicationFactory.cs` | Fake application provider in pipeline tests; live client-credential `.default` acquisition for `list_sites`/`get_site`/`list_drives`; 2 Security tests assert `.default` scope and singleton cache | Live-validated core 2026-12-19 after fixing live-found individual-scope defect; other credentials/tools/tenants unverified |
| Interactive delegated Mode A OAuth | `Security/DelegatedOAuthService.cs`, `MsalDelegatedOAuthClient`, `DelegatedOAuthEndpoints.cs`, `AdminEndpoints.cs` | 8 `DelegatedOAuthModeATests`: PKCE/form_post/state one-time, tenant + complete consent, session issuance, read + approved write with silent cache refresh, revoke/expiry/agent disable/cache scrub, concurrency serialization, scope-snapshot direct-call rejection, deny-rule scope exclusion, no fallback; Security console component test; real private-tenant run (`docs/LIVE_VALIDATION.md`) validated consent/exchange/refresh, five reads, one self-email, concurrency, and revoke | Offline-verified with fixtures plus core flow live-validated 2026-12-19; CA/MFA/expiry sweep/other tools/tenants live-unverified; disabled by default |
| Work IQ delegated tools | — | Absent from catalog; see research brief | Not implemented |
| Deny-by-default policy evaluator (built-in) | `Infrastructure/Policy/BuiltInPolicyEvaluator.cs`, `PolicyValidator.cs` | Policy tests + shared parity cases | Offline-verified |
| OPA/Rego adapter + policy | `OpaPolicyEvaluator.cs`, `policies/rego/` | OPA parity and fail-closed tests; 16 Rego tests | Offline-verified |
| Approval gate, exact binding, atomic consume | `Infrastructure/Approvals/ApprovalService.cs` | MCP approval/replay/version/expiry tests; valid write executes once; cancelled in-flight write becomes indeterminate with audit even after disconnect | Offline-verified |
| Approval expiry worker | `Infrastructure/Approvals/ApprovalExpiryWorker.cs` | Registered worker asserted; sweep test covers pending and approved-unconsumed; expired reject refused | Offline-verified |
| Per-agent/category rate limiter | `Infrastructure/RateLimiting/InMemoryRateLimiter.cs` | Rate-limit MCP + E2E policy case | Offline-verified (process-local only) |
| Hash-chained audit + verification | `Infrastructure/Audit/AuditService.cs` | Tamper-detection test; MCP + approval audit verification | Offline-verified; in-DB tamper-evident only |
| Versioned EF Core migrations + SQLite WAL | `Infrastructure/Data/GatewayDatabaseBootstrapper.cs`, `Migrations/` | `ReadinessAndMigrationTests`: tables/history, WAL, idempotent bootstrapper; all integration/E2E gateways migrate a fresh DB | Offline-verified SQLite only |
| Admin API (session, overview, agents, connections, tools, policies, approvals, audit, security, diagnostics, settings) | `Server/Endpoints/AdminEndpoints.cs` | MCP/Security integration tests; Playwright E2E; admin UI | Offline-verified |
| Admin Mode A session list/revoke | `AdminEndpoints.cs`, `DelegatedOAuthService.cs` | Mode A tests assert redacted list + immediate revoke/409/audit; E2E Security page empty state; Vitest revoke dialog test | Offline-verified |
| Fluent UI admin console (10 views) | `apps/admin-console/src/` | 18 Vitest tests; 13 Playwright tests incl. Axe and mobile; 13 screenshots | Offline-verified |
| Helm chart | `deploy/helm/m365-agent-gateway/` | Helm 3.19.0 strict lint + default/alternate renders + negative schema guards in `verify-deploy.mjs` | Offline-rendered; no cluster install |
| Dockerfile / Compose / workflows | `Dockerfile`, `deploy/docker-compose.yml`, `.github/` | `scripts/verify-deploy.mjs` static checks | Static-only; runtime not exercised |
| MCP client config matrix | `docs/CLIENT_COMPATIBILITY.md`, `examples/clients/` | Official docs checked 2026-12-19; JSON/TOML/YAML examples validated; SDK clients executed | Docs/client-config validated only for named CLIs; not run in those CLIs |
| PostgreSQL, Redis, multi-replica coordination | — | None | Not implemented |
| Cost/billing metering | — | UI reports "not metered" | Not implemented / disclosed |
