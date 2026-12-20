# Feature inventory

**Date:** 2026-12-19 · **Baseline:** `main` at `aa1a6dc` (`0.1.0-alpha`) · **Items:** 197

This is the master list of capabilities, improvements and technical-debt-driven features for
Microsoft 365 Agent Gateway. Every other planning document refers to items here by stable ID
(`AGW-<DOMAIN>-<NNN>`). Technical debt that is not itself a feature lives in
[TECHNICAL_DEBT.md](../planning/TECHNICAL_DEBT.md) as `TD-NNN`.

The tables in this file are generated from one data file so that IDs, scores and estimates stay
consistent across [MOSCOW_PRIORITIZATION.md](MOSCOW_PRIORITIZATION.md),
[ESTIMATES.md](../planning/ESTIMATES.md) and [QUICK_WINS.md](../planning/QUICK_WINS.md). Edit the
data, not the tables.

## How status was established

- **Source inspection** of every file under `src/`, `apps/`, `deploy/`, `.github/` and `tests/` named
  in the Evidence column.
- **Executed on 2026-12-19:** `dotnet test M365AgentGateway.sln -c Release` → 90 passed, 0 failed;
  `pnpm --dir apps/admin-console test` → 25 passed. Playwright E2E, OPA, Helm and live-tenant runs
  were **not** re-run for this audit; their status comes from
  [docs/LIVE_VALIDATION.md](../LIVE_VALIDATION.md) and [GATES.md](../../GATES.md).
- **Later backend hardening snapshot (2026-12-19):** subsequent scoped approvals/audit/roles,
  agent-key lifecycle/CIDR, Data Protection key-ring certificate, global allowlist and concurrency
  tests raised the backend suite to **147 passed (105 Security)** using the test-project command
  with `-p:StaticWebAssetsEnabled=false`; the feature status rows below reflect the earlier
  product audit and the newer controls are tracked in
  [docs/architecture/FEATURE_INVENTORY.md](../architecture/FEATURE_INVENTORY.md) and the threat test
  matrix.
- Documentation claims were cross-checked against code. Where they disagree, code wins and the
  disagreement is recorded (for example `LastUsedAt`, `PolicyOutcome.RequireApproval`).

Status codes:

| Code | Meaning |
|---|---|
| V | Implemented and verified (tests or recorded live run) |
| I | Implemented, needs improvement |
| P | Partially implemented |
| B | Implemented but broken (code exists, does not do what it claims) |
| PL | Planned in an existing roadmap, not implemented |
| M | Missing |
| D | Deprecated |
| R | Should be removed |

MoSCoW values are `Must`, `Should`, `Could`, `Wont`, and `Done` (shipped baseline that must be
kept). Effort sizes: XS < 1 day, S 1–3 days, M 4–10 days, L 2–4 weeks, XL > 4 weeks.

### Score

`Score = 10 × (0.25·Security + 0.20·User value + 0.15·Strategic + 0.15·Feasibility + 0.10·Reliability + 0.10·Differentiation + 0.05·Efficiency)`,
each input 1–10, efficiency derived from size (XS 10, S 8, M 6, L 4, XL 2). Range 10–100.
Scores rank work **within** a MoSCoW class. They never move a security Must down: AGW-APR-002
(block self-approval) stays Must at a modest score because it closes an authorization gap.

## Summary by domain and status

| Domain | Items | V | I | P | B | PL | M | D | R |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| A. Gateway foundation | 10 | 2 | 0 | 6 | 0 | 1 | 1 | 0 | 0 |
| B. Authentication and identity | 19 | 2 | 2 | 3 | 1 | 2 | 9 | 0 | 0 |
| C. Agent identity and registration | 10 | 2 | 0 | 3 | 1 | 0 | 4 | 0 | 0 |
| D. MCP gateway | 11 | 4 | 0 | 2 | 0 | 0 | 5 | 0 | 0 |
| E. Tool registry and routing | 10 | 1 | 1 | 3 | 0 | 0 | 5 | 0 | 0 |
| F. Microsoft Graph integration | 10 | 1 | 0 | 2 | 0 | 0 | 7 | 0 | 0 |
| G. Work IQ integration | 5 | 0 | 0 | 0 | 0 | 1 | 4 | 0 | 0 |
| H. SharePoint and OneDrive | 8 | 2 | 0 | 0 | 0 | 0 | 6 | 0 | 0 |
| I. Teams and Outlook | 9 | 3 | 0 | 0 | 0 | 0 | 6 | 0 | 0 |
| J. Authorization and policy engine | 12 | 4 | 0 | 2 | 1 | 0 | 5 | 0 | 0 |
| K. Human approval workflows | 10 | 1 | 0 | 2 | 0 | 0 | 7 | 0 | 0 |
| L. Security and threat protection | 12 | 2 | 1 | 4 | 0 | 2 | 3 | 0 | 0 |
| M. Observability and auditing | 7 | 1 | 1 | 1 | 0 | 1 | 3 | 0 | 0 |
| N. Administration console | 8 | 1 | 0 | 2 | 0 | 0 | 5 | 0 | 0 |
| O. Fluent 2 and UX quality | 10 | 0 | 3 | 3 | 1 | 1 | 2 | 0 | 0 |
| P. Deployment and operations | 8 | 0 | 0 | 4 | 0 | 3 | 1 | 0 | 0 |
| Q. Performance and reliability | 6 | 0 | 0 | 1 | 0 | 0 | 5 | 0 | 0 |
| R. Developer experience | 6 | 0 | 0 | 3 | 0 | 0 | 3 | 0 | 0 |
| S. Open source and maintainability | 6 | 0 | 2 | 0 | 0 | 0 | 4 | 0 | 0 |
| T. Differentiating features | 10 | 0 | 0 | 4 | 0 | 0 | 6 | 0 | 0 |
| U. Explicitly out of scope | 10 | 0 | 0 | 0 | 0 | 0 | 10 | 0 | 0 |
| **Total** | **197** | **26** | **10** | **45** | **4** | **11** | **101** | **0** | **0** |


## Inventory by domain

### A. Gateway foundation

| ID | Feature | Status | MoSCoW | Effort | Score | Milestone | Depends on | Evidence | Rationale |
|---|---|---|---|---|---:|---|---|---|---|
| <a id="agw-fnd-001"></a>AGW-FND-001 | Fail-fast production configuration validator | P | Must | S | 74 | M1 | — | src/M365Gateway.Server/Program.cs validates only Entra AuthorityHost; src/M365Gateway.Infrastructure/Security/BootstrapAdminProvider.cs checks the bootstrap key; DeploymentMode is display-only | Unsafe production settings (HTTP PublicBaseUrl, unprotected key ring, client secrets in plain config, bootstrap key on) are accepted silently today. |
| <a id="agw-fnd-002"></a>AGW-FND-002 | Liveness and readiness probes (DB + policy engine) | V | Done | XS | 62 | Shipped | — | src/M365Gateway.Server/Program.cs /health/live, /health/ready; tests/M365Gateway.Tests/ReadinessAndMigrationTests.cs | Keep. Extend readiness with key-ring and credential checks under AGW-FND-001. |
| <a id="agw-fnd-003"></a>AGW-FND-003 | Graceful shutdown that drains in-flight approved writes | P | Should | S | 57 | M7 | — | No IHostApplicationLifetime handling; cancellation marks consumed writes Indeterminate (ToolExecutionPipeline.cs) | A rolling restart mid-write produces Indeterminate approvals that need manual reconciliation. |
| <a id="agw-fnd-004"></a>AGW-FND-004 | Enforced deployment profiles (LocalDeveloper, SelfHosted, Enterprise) | P | Should | S | 67 | M1 | AGW-FND-001 | src/M365Gateway.Infrastructure/Configuration/GatewaySettings.cs DeploymentMode is a free string used for display and one bootstrap check | Profiles make safe defaults explicit instead of scattered environment checks. |
| <a id="agw-fnd-005"></a>AGW-FND-005 | Versioned EF Core migrations applied at startup | V | Done | XS | 59 | Shipped | — | src/M365Gateway.Infrastructure/Migrations/*; ReadinessAndMigrationTests.cs | Keep; add upgrade rehearsals (AGW-FND-007). |
| <a id="agw-fnd-006"></a>AGW-FND-006 | Online backup and restore of database plus key ring | M | Should | M | 64 | M7 | AGW-AUTH-002 | docs/OPERATIONS.md has a manual runbook only | Losing the key ring makes approvals and Mode A caches unreadable; backups must capture both consistently. |
| <a id="agw-fnd-007"></a>AGW-FND-007 | Schema upgrade and rollback rehearsal tests | PL | Should | M | 52 | M7 | — | ROADMAP.md Phase 4 unchecked item | Needed before any user upgrades a populated database. |
| <a id="agw-fnd-008"></a>AGW-FND-008 | Preview feature flags (Work IQ, Mode A, retrieve) | P | Could | S | 55 | M5 | — | DelegatedOAuthSettings.Enabled exists; no general flag model | Useful once preview APIs land; not needed before Work IQ. |
| <a id="agw-fnd-009"></a>AGW-FND-009 | Published, stable error-code catalogue | P | Should | S | 61 | M2 | — | Codes are inline strings in ToolExecutionPipeline.cs and GatewayAuthenticationHandler.cs; docs/API.md lists some | Agents and operators need machine-stable codes with documented remediation. |
| <a id="agw-fnd-010"></a>AGW-FND-010 | End-to-end deadline budget (token + policy + provider) | P | Should | S | 56 | M2 | — | Per-tool provider timeout and OPA timeout exist; token acquisition has no deadline of its own | A slow Entra endpoint can hold a request beyond the tool timeout. |

### B. Authentication and identity

| ID | Feature | Status | MoSCoW | Effort | Score | Milestone | Depends on | Evidence | Rationale |
|---|---|---|---|---|---:|---|---|---|---|
| <a id="agw-auth-001"></a>AGW-AUTH-001 | Pin administrator tokens to a home tenant; tenant-scope the admin plane | M | Must | S | 77 | M1 | — | src/M365Gateway.Server/Authentication/GatewayAuthenticationHandler.cs grants Administrator for the configured role from any tenant in (active connection tenants ∪ AllowedTenants); src/M365Gateway.Server/Endpoints/AdminEndpoints.cs has no tenant filter | If the gateway API app is multi-tenant, a customer tenant admin can assign themselves Gateway.Administrator and administer every tenant. Critical for any multi-tenant deployment. |
| <a id="agw-auth-002"></a>AGW-AUTH-002 | Encrypt the Data Protection key ring at rest; external key store option | M | Must | M | 70 | M1 | — | src/M365Gateway.Infrastructure/DependencyInjection.cs PersistKeysToFileSystem(data/keys) with no ProtectKeysWith*; keys share the volume with gateway.db | Approval arguments and Mode A refresh-token caches are only as safe as an unencrypted XML key next to the database. A copied volume or backup exposes them. |
| <a id="agw-auth-003"></a>AGW-AUTH-003 | MCP Protected Resource Metadata (RFC 9728) and WWW-Authenticate challenges | P | Must | M | 74 | M1 | — | src/M365Gateway.Server/Authentication/GatewayAuthenticationHandler.cs WriteErrorAsync (401 resource_metadata; 403 insufficient_scope on /mcp); src/M365Gateway.Infrastructure/Security/OAuthProtectedResourceMetadata.cs (opt-in McpOAuthMetadata); tests/M365Gateway.Tests/McpOAuthMetadataTests.cs. No live MCP client validation; challenges carry no scope parameter | MCP 2026-07-28 requires PRM for servers that use the OAuth profile. Without it, standards-compliant clients cannot discover Entra and Mode B stays a manual setup. Remaining: live client validation and a scope parameter in challenges. |
| <a id="agw-auth-004"></a>AGW-AUTH-004 | Continuous Access Evaluation (cp1) and claims-challenge propagation | M | Should | M | 64 | M2 | AGW-AUTH-003 | No WithClientCapabilities in src/M365Gateway.Infrastructure/Security/MsalClientApplicationFactory.cs; Graph 401 mapped to downstream_authentication_failed in GraphMicrosoft365Provider.cs | Without CAE, user disablement or location changes take up to token lifetime to take effect, and claims challenges surface as opaque failures. |
| <a id="agw-auth-005"></a>AGW-AUTH-005 | Agent key expiry, rotation reminders and optional source-network binding | P | Must | S | 71 | M1 | — | src/M365Gateway.Infrastructure/Security/AgentKeyService.cs; src/M365Gateway.Infrastructure/Security/AgentKeyLifetime.cs; per-key expiry shipped (Agents.KeyExpiresAt, keyLifetimeDays, expired keys refused with agent_key_expired); no per-agent allowed CIDRs; rotation reminders are the expiring-soon finding only | A static non-expiring bearer key unlocks application-permission connections (tenant-wide Sites.Read.All). Expiry limits the damage of a leaked key. |
| <a id="agw-auth-006"></a>AGW-AUTH-006 | Agent client authentication with private_key_jwt or mTLS | M | Should | L | 64 | M6 | AGW-AUTH-005 | Only bearer keys and Entra user tokens exist | Proof-of-possession removes the replayable shared secret for headless agents. |
| <a id="agw-auth-007"></a>AGW-AUTH-007 | Mode A: per-agent allowed users/groups and assignment-required check | P | Must | S | 69 | M1 | — | src/M365Gateway.Infrastructure/Security/AgentUserAssignments.cs; src/M365Gateway.Infrastructure/Security/DelegatedOAuthService.cs (StartAsync, CompleteAsync); src/M365Gateway.Server/Authentication/GatewayAuthenticationHandler.cs (every session use); opt-in Gateway:DelegatedOAuth:RequireAgentUserAssignment; per-agent user object IDs only; Entra group assignment not implemented | Before per-agent lists, any user who can consent in the tenant could mint a session for any Mode A agent whose ID they know. Per-agent user lists are enforced; the opt-in requirement refuses agents with no list. Group assignment needs a product decision and a live tenant. |
| <a id="agw-auth-008"></a>AGW-AUTH-008 | Bounded, partitioned OBO token cache | M | Should | S | 52 | M2 | — | MsalClientApplicationFactory builds one ConfidentialClientApplication per connection with the default unbounded in-memory cache | OBO cache entries grow with every distinct user; long-running gateways leak memory. |
| <a id="agw-auth-009"></a>AGW-AUTH-009 | Credential hot reload (secret/cert rotation without restart) | M | Should | S | 61 | M2 | — | MsalClientApplicationFactory caches by connection.Id forever; certificate loaded once | Credential rotation currently requires a restart, which discourages rotation. |
| <a id="agw-auth-010"></a>AGW-AUTH-010 | Secret references to Key Vault and external secret stores | PL | Should | M | 67 | M7 | AGW-AUTH-009 | ROADMAP.md Phase 5; credentials read from IConfiguration Gateway:ConnectionCredentials:{id} | Client secrets in environment variables are the weakest supported option. |
| <a id="agw-auth-011"></a>AGW-AUTH-011 | Consistent sovereign-cloud profile (authority, Graph host, scope prefix) | B | Should | S | 58 | M2 | — | GraphScopePrefix is hard-coded to https://graph.microsoft.com/ in src/M365Gateway.Infrastructure/Security/MsalConnectionTokenService.cs and DelegatedOAuthClient.cs, while GraphMicrosoft365Provider.cs allows .us and .cn Graph hosts | A GCC High or 21Vianet connection would request tokens for the wrong audience. Either fix or declare sovereign clouds unsupported. |
| <a id="agw-auth-012"></a>AGW-AUTH-012 | Local Entra JWT validation (signature, iss, aud, tid, azp, scp, roles) | V | Done | XS | 77 | Shipped | — | src/M365Gateway.Infrastructure/Security/EntraTokenValidator.cs; tests/.../EntraTokenValidationTests.cs; docs/LIVE_VALIDATION.md | Keep. Add v1-token diagnostics to the troubleshooter. |
| <a id="agw-auth-013"></a>AGW-AUTH-013 | Mode B On-Behalf-Of exchange | V | Done | XS | 85 | Shipped | — | MsalConnectionTokenService.cs; OboAndApplicationModeTests.cs; live-validated 2026-12-19 | Core differentiator; keep. |
| <a id="agw-auth-014"></a>AGW-AUTH-014 | Mode C application permissions (secret, certificate, assertion file, managed identity) | I | Done | S | 70 | Shipped | — | Live-validated for secret/cert/assertion; managed identity live-unverified (docs/LIVE_VALIDATION.md) | Keep; validate managed identity live and prefer certificates/federation over secrets. |
| <a id="agw-auth-015"></a>AGW-AUTH-015 | Mode A interactive delegated sessions (auth code + PKCE) | I | Done | S | 77 | Shipped | AGW-AUTH-007 | DelegatedOAuthService.cs; DelegatedOAuthModeATests.cs; live-validated; refresh lock is process-local | Keep; close AGW-AUTH-007 and the process-local lock before multi-node. |
| <a id="agw-auth-016"></a>AGW-AUTH-016 | Microsoft Entra Agent ID identities as agent credentials | M | Could | L | 61 | M8 | AGW-AUTH-006 | docs/research/AUTHENTICATION_MODELS.md §8 | Aligns agent identity with Microsoft’s own model, but the surface is new; evaluate after core is stable. |
| <a id="agw-auth-017"></a>AGW-AUTH-017 | Entra sign-in for the admin console (OIDC + PKCE in the browser) | M | Must | M | 70 | M4 | AGW-AUTH-001, AGW-SEC-001 | apps/admin-console/src/components/LoginScreen.tsx asks operators to paste the bootstrap key or a raw Entra access token | Pasting bearer tokens is unusable and trains admins in unsafe habits. Shared deployments need a real sign-in. |
| <a id="agw-auth-018"></a>AGW-AUTH-018 | Live validation of CA/MFA denial, wrong-tenant and guest paths | PL | Must | M | 62 | M2 | — | README.md "Not implemented / not claimed"; ROADMAP.md Phase 2 unchecked items | Negative identity paths are the ones attackers use; they are unverified against a real tenant. |
| <a id="agw-auth-019"></a>AGW-AUTH-019 | Guest (B2B) and multi-tenant identity rules documented and tested | M | Should | S | 60 | M2 | AGW-AUTH-001 | No guest-specific tests in tests/M365Gateway.Tests | Guest tokens carry the resource tenant tid and a different oid; behaviour must be explicit. |

### C. Agent identity and registration

| ID | Feature | Status | MoSCoW | Effort | Score | Milestone | Depends on | Evidence | Rationale |
|---|---|---|---|---|---:|---|---|---|---|
| <a id="agw-agt-001"></a>AGW-AGT-001 | Agent registry lifecycle (create, disable, enable, revoke, rotate key) | V | Done | XS | 74 | Shipped | — | src/M365Gateway.Server/Endpoints/AdminEndpoints.cs; src/M365Gateway.Infrastructure/Admin/RegistryService.cs; AdminOnboardingTests.cs | Keep. |
| <a id="agw-agt-002"></a>AGW-AGT-002 | Record agent last-used time | B | Should | XS | 57 | M1 | — | AgentEntity.LastUsedAt is returned by the admin API but never written anywhere in src/ | The console shows a field that is always empty; stale-agent detection depends on it. |
| <a id="agw-agt-003"></a>AGW-AGT-003 | Remove or implement the EnhancedAudit flag | V | Done | XS | 38 | M1 | — | Removed: migration RemoveAgentEnhancedAudit drops Agents.EnhancedAudit; tests/M365Gateway.Tests/ReadinessAndMigrationTests.cs (upgrade keeps agent rows) and tests/M365Gateway.Tests/AgentEnhancedAuditRemovalTests.cs (legacy field ignored) | A visible setting that does nothing misleads administrators. Removed; an older client that still sends enhancedAudit is accepted and the field is ignored (docs/API.md). |
| <a id="agw-agt-004"></a>AGW-AGT-004 | Agent ownership bound to Entra objects (owner, backup owner) | P | Should | S | 59 | M6 | AGW-AUTH-017 | AgentEntity.Owner is free text | Ownership drives approvals routing, reviews and incident contact. |
| <a id="agw-agt-005"></a>AGW-AGT-005 | Agent quotas (daily and monthly call budgets) | M | Should | S | 64 | M6 | — | src/M365Gateway.Infrastructure/RateLimiting/InMemoryRateLimiter.cs is per-minute only | Per-minute limits do not stop slow, sustained exfiltration. |
| <a id="agw-agt-006"></a>AGW-AGT-006 | Agent labels, groups and trust tiers for policy targeting | M | Could | M | 53 | M8 | AGW-POL-003 | Policies attach one-per-agent only | Helps at 20+ agents; premature for current scale. |
| <a id="agw-agt-007"></a>AGW-AGT-007 | Per-client configuration export (Claude Code, Codex, OpenCode, stdio bridge) | P | Should | S | 63 | M4 | — | examples/clients/* are static files; console shows the key once | Most onboarding friction is copying the right snippet with the right env variable name. |
| <a id="agw-agt-008"></a>AGW-AGT-008 | Agent onboarding wizard (identity mode, tools, policy, client snippet) | M | Should | M | 61 | M4 | AGW-AGT-007 | apps/admin-console/src/pages/AgentsPage.tsx is a single create dialog | Choosing between Modes A/B/C is the hardest decision for new operators. |
| <a id="agw-agt-009"></a>AGW-AGT-009 | Emergency stop: freeze all agents or force read-only gateway-wide | M | Must | S | 80 | M1 | — | Only per-agent disable and per-connection disable exist | Incident response needs one action that halts every write (and optionally every call) and is audited. |
| <a id="agw-agt-010"></a>AGW-AGT-010 | Agent detail page with activity, sessions and effective tools | P | Should | S | 61 | M4 | AGW-ADM-007 | AgentsPage.tsx list + edit dialog; Activity filter by agent | Investigation currently spans three pages. |

### D. MCP gateway

| ID | Feature | Status | MoSCoW | Effort | Score | Milestone | Depends on | Evidence | Rationale |
|---|---|---|---|---|---:|---|---|---|---|
| <a id="agw-mcp-001"></a>AGW-MCP-001 | Stateless Streamable HTTP endpoint via official .NET SDK | V | Done | XS | 77 | Shipped | — | src/M365Gateway.Server/Mcp/McpGatewayEndpoint.cs (Stateless = true); McpProtocolTests.cs (10) | Keep; track SDK releases. |
| <a id="agw-mcp-002"></a>AGW-MCP-002 | Validate Origin on /mcp (DNS-rebinding protection) | M | Must | XS | 59 | M1 | — | No Origin check in src/M365Gateway.Server/; SecurityHeadersMiddleware.cs only sets COOP/CORP; MCP_SECURITY.md §4 says servers MUST validate Origin | Spec MUST. Risk is reduced because agent keys are bearer headers, but a loopback gateway is the classic rebinding target. |
| <a id="agw-mcp-003"></a>AGW-MCP-003 | MCP 2026-07-28 conformance suite (discover, version errors, header mirroring) | P | Must | M | 62 | M1 | — | McpProtocolTests.cs covers 10 behaviours with the SDK client; no negative protocol tests | Protocol drift between SDK versions breaks every client at once. |
| <a id="agw-mcp-004"></a>AGW-MCP-004 | stdio bridge for stdio-only hosts | V | Done | XS | 68 | Shipped | — | apps/mcp-stdio-bridge/bridge.mjs; stdio-bridge.spec.ts | Keep. |
| <a id="agw-mcp-005"></a>AGW-MCP-005 | MCP resources for file and site metadata | M | Could | M | 49 | M8 | — | Only tools are exposed | Tools already cover the use cases; resources add a second authorization path. |
| <a id="agw-mcp-006"></a>AGW-MCP-006 | MCP prompts (curated, read-only task templates) | M | Could | S | 50 | M8 | — | No prompts capability | Nice onboarding aid; low security value. |
| <a id="agw-mcp-007"></a>AGW-MCP-007 | Progress notifications for long tool calls | M | Could | S | 43 | M8 | — | No progress tokens used | Current tools finish in under 30 s. |
| <a id="agw-mcp-008"></a>AGW-MCP-008 | Change notifications when an agent’s visible tool list changes | M | Could | M | 48 | M8 | — | Stateless server; no subscriptions/listen | Policy edits currently require clients to re-list tools. |
| <a id="agw-mcp-009"></a>AGW-MCP-009 | Structured envelope with safe error codes and provenance | V | Done | XS | 76 | Shipped | — | McpGatewayEndpoint.cs BuildEnvelopeOutputSchema; ToolContracts.cs | Keep. |
| <a id="agw-mcp-010"></a>AGW-MCP-010 | Per-agent tool filtering in tools/list | V | Done | XS | 77 | Shipped | — | ToolExecutionPipeline.ListVisibleToolsAsync | Keep. |
| <a id="agw-mcp-011"></a>AGW-MCP-011 | Real-client compatibility run in CI | P | Should | S | 53 | M2 | — | scripts/verify-clients.mjs runs locally; not in .github/workflows/ci.yml | Client regressions are found by users today. |

### E. Tool registry and routing

| ID | Feature | Status | MoSCoW | Effort | Score | Milestone | Depends on | Evidence | Rationale |
|---|---|---|---|---|---:|---|---|---|---|
| <a id="agw-tool-001"></a>AGW-TOOL-001 | Static, reviewed tool catalogue with strict schemas | V | Done | XS | 79 | Shipped | — | src/M365Gateway.Infrastructure/Tools/ToolCatalog.cs (11 tools); SchemaValidation.cs; SanitizerAndSchemaTests.cs | Keep the compile-time catalogue: it is a security property, not a limitation. |
| <a id="agw-tool-002"></a>AGW-TOOL-002 | Per-tool semantic versions that change with contract changes | I | Should | XS | 54 | M2 | — | ToolDefinition.Version defaults to "1.0.0" for every tool (ToolContracts.cs) | Approval binding includes ToolVersion, which only helps if versions actually change. |
| <a id="agw-tool-003"></a>AGW-TOOL-003 | Policy argument constraints (recipient domains, site/team allowlists, ranges) | M | Must | M | 77 | M3 | — | m365_send_email has no ResourceArgument; policies can only match one string prefix per tool (PolicyModels.cs ResourcePrefixes) | Email to arbitrary external recipients is the main exfiltration path; today only a human reviewer stands in the way. |
| <a id="agw-tool-004"></a>AGW-TOOL-004 | Mark Microsoft 365 content in tool output as untrusted | M | Should | S | 68 | M2 | — | src/M365Gateway.Infrastructure/Tools/ResponseSanitizer.cs strips secrets/bodies but subjects, names and descriptions are returned unmarked | Subjects and file names are attacker-controlled text that agents read as context. |
| <a id="agw-tool-005"></a>AGW-TOOL-005 | Per-connection tool readiness preflight (consent and permission check) | P | Should | M | 66 | M2 | — | /api/admin/connections/{id}/test validates configuration only | Operators discover missing consent on the first failed agent call. |
| <a id="agw-tool-006"></a>AGW-TOOL-006 | Opaque pagination cursors for list tools | M | Should | M | 54 | M2 | — | GraphMicrosoft365Provider.cs caps top at 25 and drops @odata.nextLink | Agents cannot see past the first 25 results. |
| <a id="agw-tool-007"></a>AGW-TOOL-007 | Tool deprecation and sunset metadata | M | Could | S | 43 | M8 | AGW-TOOL-002 | None | Needed only once tools are replaced. |
| <a id="agw-tool-008"></a>AGW-TOOL-008 | Recorded-response contract tests for every Graph tool | P | Should | M | 52 | M2 | — | Graph adapter exercised live once; offline tests use the mock provider | Graph response drift would otherwise surface as Indeterminate writes. |
| <a id="agw-tool-009"></a>AGW-TOOL-009 | Provider SDK for third-party Microsoft providers | M | Could | XL | 45 | M8 | AGW-TOOL-002, AGW-TOOL-008 | src/M365Gateway.Infrastructure/Providers/ProviderRegistry.cs resolves two built-in providers | Opening the catalogue weakens the reviewed-tool guarantee; do it only after contract tests and signing exist. |
| <a id="agw-tool-010"></a>AGW-TOOL-010 | Generated tool reference docs from the catalogue | P | Could | S | 44 | M4 | — | FEATURES.md tool table is hand-maintained | Removes drift between code and docs. |

### F. Microsoft Graph integration

| ID | Feature | Status | MoSCoW | Effort | Score | Milestone | Depends on | Evidence | Rationale |
|---|---|---|---|---|---:|---|---|---|---|
| <a id="agw-graph-001"></a>AGW-GRAPH-001 | Typed Graph SDK adapter for the 11 reviewed tools | V | Done | XS | 77 | Shipped | — | src/M365Gateway.Infrastructure/Providers/GraphMicrosoft365Provider.cs; all 11 tools live-exercised (docs/LIVE_VALIDATION.md) | Keep. |
| <a id="agw-graph-002"></a>AGW-GRAPH-002 | Honour Retry-After; bounded jittered retry for reads only | P | Should | S | 57 | M2 | — | MapGraphError maps 429 to "throttled" and discards Retry-After | Agents retry blindly; Graph throttling guidance requires honouring Retry-After. |
| <a id="agw-graph-003"></a>AGW-GRAPH-003 | Pass client-request-id and capture Graph request-id | M | Should | XS | 55 | M2 | — | No client-request-id header set; Graph request-id not audited | Microsoft support cases need the Graph request-id. |
| <a id="agw-graph-004"></a>AGW-GRAPH-004 | Microsoft Search API for files across SharePoint and OneDrive | M | Should | M | 67 | M2 | — | m365_search_files calls /me/drive/root/search, which searches only the user’s own OneDrive | The tool name promises enterprise file search; users will expect SharePoint results. |
| <a id="agw-graph-005"></a>AGW-GRAPH-005 | Graph JSON batching for multi-item reads | M | Could | M | 40 | M8 | — | No $batch use | Only valuable once tools fan out. |
| <a id="agw-graph-006"></a>AGW-GRAPH-006 | People and user lookup tool (User.ReadBasic.All / People.Read) | M | Should | S | 62 | M2 | — | No directory lookup tool | Agents need recipient resolution before drafting mail or meetings. |
| <a id="agw-graph-007"></a>AGW-GRAPH-007 | Planner task read tool | M | Should | M | 52 | M5 | — | No Planner tool | Common agent use case; read-only first. |
| <a id="agw-graph-008"></a>AGW-GRAPH-008 | Planner task create (approval) | M | Could | M | 51 | M5 | AGW-GRAPH-007 | None | Low-risk write; useful after read. |
| <a id="agw-graph-009"></a>AGW-GRAPH-009 | Group membership read | M | Could | S | 46 | M5 | — | None | Supporting tool for routing questions. |
| <a id="agw-graph-010"></a>AGW-GRAPH-010 | Graph error detail mapping with inner error codes | P | Should | S | 54 | M2 | — | MapGraphError uses HTTP status only | Distinguishes mailbox-not-found from consent problems. |

### G. Work IQ integration

| ID | Feature | Status | MoSCoW | Effort | Score | Milestone | Depends on | Evidence | Rationale |
|---|---|---|---|---|---:|---|---|---|---|
| <a id="agw-wiq-001"></a>AGW-WIQ-001 | Work IQ MCP as an upstream provider behind gateway policy (delegated only) | PL | Should | L | 69 | M5 | AGW-AUTH-007, AGW-TOOL-003, AGW-WIQ-002 | docs/research/WORK_IQ_LIMITATIONS.md; no Work IQ code in src/ | Work IQ is GA and delegated-only; proxying it under gateway policy and approvals is a credible differentiator, but tenant licensing and enablement gate it. |
| <a id="agw-wiq-002"></a>AGW-WIQ-002 | Tenant capability detection (enablement, policy toggle, licence prerequisites) | M | Should | M | 60 | M5 | — | WORK_IQ_LIMITATIONS.md §2 | Prevents opaque 403s; nothing should be advertised to agents until detected. |
| <a id="agw-wiq-003"></a>AGW-WIQ-003 | Pin Work IQ tools to a reviewed allowlist; never auto-expose discovered tools | M | Should | M | 67 | M5 | AGW-WIQ-001 | WORK_IQ_LIMITATIONS.md §7 (tool count differs between Microsoft pages) | Upstream tool lists change; each tool needs a reviewed schema hash. |
| <a id="agw-wiq-004"></a>AGW-WIQ-004 | Work IQ retrieve behind a preview flag | M | Could | S | 52 | M5 | AGW-FND-008 | retrieve is Preview per WORK_IQ_LIMITATIONS.md §1 | Preview terms; opt-in only. |
| <a id="agw-wiq-005"></a>AGW-WIQ-005 | Work IQ usage visibility that links to Microsoft cost tools | M | Could | S | 44 | M5 | AGW-WIQ-001 | LICENSING_AND_COST.md | Show gateway-observed counts and link out; never invent prices. |

### H. SharePoint and OneDrive

| ID | Feature | Status | MoSCoW | Effort | Score | Milestone | Depends on | Evidence | Rationale |
|---|---|---|---|---|---:|---|---|---|---|
| <a id="agw-spo-001"></a>AGW-SPO-001 | Site discovery and site details | V | Done | XS | 65 | Shipped | — | m365_list_sites, m365_get_site | Keep. |
| <a id="agw-spo-002"></a>AGW-SPO-002 | Drive and file metadata | V | Done | XS | 65 | Shipped | — | m365_list_drives, m365_get_file_metadata | Keep. |
| <a id="agw-spo-003"></a>AGW-SPO-003 | Sites.Selected for application mode | M | Must | M | 70 | M2 | — | Application tools require tenant-wide Sites.Read.All / Files.Read.All (ToolCatalog.cs) | Tenant-wide app permissions are rarely approvable by security teams; Sites.Selected scopes app access to named sites. Site and drive-item search do not support Sites.Selected, so search tools are hidden on such connections. |
| <a id="agw-spo-004"></a>AGW-SPO-004 | List and list-item read | M | Should | M | 54 | M5 | — | No list tools | SharePoint lists hold much of the structured data agents ask about. |
| <a id="agw-spo-005"></a>AGW-SPO-005 | File text retrieval with size caps and label checks | M | Should | L | 67 | M5 | AGW-SPO-007, AGW-TOOL-004 | Sanitizer strips content keys by design | The most requested capability and the riskiest read; needs label awareness and output limits. |
| <a id="agw-spo-006"></a>AGW-SPO-006 | File create/upload (approval) | M | Could | M | 53 | M5 | AGW-TOOL-003 | None | Writes after reads are proven. |
| <a id="agw-spo-007"></a>AGW-SPO-007 | Sensitivity label awareness for file reads | M | Should | M | 64 | M5 | — | No label handling | Label-aware denial is an enterprise expectation for content retrieval. |
| <a id="agw-spo-008"></a>AGW-SPO-008 | Version history read | M | Could | S | 41 | M8 | — | None | Low demand. |

### I. Teams and Outlook

| ID | Feature | Status | MoSCoW | Effort | Score | Milestone | Depends on | Evidence | Rationale |
|---|---|---|---|---|---:|---|---|---|---|
| <a id="agw-tmo-001"></a>AGW-TMO-001 | Mail and calendar metadata reads | V | Done | XS | 71 | Shipped | — | m365_list_mail_metadata, m365_get_message_metadata, m365_list_calendar_events | Keep. |
| <a id="agw-tmo-002"></a>AGW-TMO-002 | Send email (approval) | V | Done | XS | 74 | Shipped | AGW-TOOL-003 | m365_send_email; live self-email via approval | Keep, but add recipient constraints (AGW-TOOL-003). |
| <a id="agw-tmo-003"></a>AGW-TMO-003 | Create mail draft (reversible alternative to send) | M | Should | S | 70 | M2 | — | No draft tool; only send | A draft lets the user review in Outlook; safer default for most agent mail tasks. |
| <a id="agw-tmo-004"></a>AGW-TMO-004 | Teams and channel discovery | M | Should | S | 57 | M2 | — | m365_post_teams_message needs team_id and channel_id but no tool lists them | The only Teams write tool is unusable without out-of-band IDs. |
| <a id="agw-tmo-005"></a>AGW-TMO-005 | Free/busy and meeting time suggestions | M | Should | S | 56 | M5 | — | None | High-value scheduling read. |
| <a id="agw-tmo-006"></a>AGW-TMO-006 | Meeting creation (approval) | M | Should | M | 59 | M5 | AGW-TMO-005, AGW-TOOL-003 | None | Natural next write after email. |
| <a id="agw-tmo-007"></a>AGW-TMO-007 | Mail body retrieval (opt-in, sanitized) | M | Could | M | 62 | M5 | AGW-TOOL-004 | Bodies stripped by ResponseSanitizer.cs ContentKeys | High value, high injection risk; keep opt-in per policy. |
| <a id="agw-tmo-008"></a>AGW-TMO-008 | Teams chat message read | M | Could | M | 59 | M8 | AGW-TOOL-004 | None | Privacy-heavy; defer. |
| <a id="agw-tmo-009"></a>AGW-TMO-009 | Teams channel post (approval) | V | Done | XS | 65 | Shipped | AGW-TMO-004 | m365_post_teams_message; one live post | Keep. |

### J. Authorization and policy engine

| ID | Feature | Status | MoSCoW | Effort | Score | Milestone | Depends on | Evidence | Rationale |
|---|---|---|---|---|---:|---|---|---|---|
| <a id="agw-pol-001"></a>AGW-POL-001 | Deny-by-default built-in evaluator with structural invariants | V | Done | XS | 85 | Shipped | — | src/M365Gateway.Infrastructure/Policy/BuiltInPolicyEvaluator.cs; PolicyTests.cs; 27 shared parity cases | Keep as the reference engine. |
| <a id="agw-pol-002"></a>AGW-POL-002 | OPA/Rego decision point with fail-closed parity | V | Done | XS | 65 | Shipped | — | OpaPolicyEvaluator.cs; policies/rego/gateway.rego; OpaPolicyTests.cs | Keep but freeze: parity maintenance doubles the cost of every policy feature. |
| <a id="agw-pol-003"></a>AGW-POL-003 | Policy rules that require approval (reads, users, resources) | B | Should | M | 66 | M3 | — | PolicyOutcome.RequireApproval exists in PolicyModels.cs but no evaluator produces it; rules are Allow/Deny only | Approval is fixed per tool; admins cannot require review for, say, mail reads of a VIP mailbox. |
| <a id="agw-pol-004"></a>AGW-POL-004 | Two-person review for policy changes | M | Should | M | 60 | M3 | AGW-SEC-001 | Policy update by any administrator takes effect immediately | A single compromised admin can widen every agent’s access. |
| <a id="agw-pol-005"></a>AGW-POL-005 | Saved policy test scenarios run on every save | P | Should | M | 71 | M3 | — | PolicySimulationService.cs simulates one ad-hoc request | Regression tests for policy are what makes non-experts safe editing it. |
| <a id="agw-pol-006"></a>AGW-POL-006 | Policy version diff view | M | Should | S | 61 | M3 | — | History tab lists versions without a diff | Reviewers cannot see what changed. |
| <a id="agw-pol-007"></a>AGW-POL-007 | Tool-level kill switch across all policies | M | Must | S | 72 | M1 | AGW-AGT-009 | Disabling a tool requires editing every policy | Needed when a tool or Graph API is found faulty. |
| <a id="agw-pol-008"></a>AGW-POL-008 | Entra group targeting in policy rules | M | Should | M | 60 | M3 | — | PolicyRule.Users matches object IDs only | Per-user lists do not scale; groups are how tenants manage access. |
| <a id="agw-pol-009"></a>AGW-POL-009 | Decision explanations (matched rule, unmet conditions) | P | Should | S | 62 | M3 | — | Reason code and matched rule are returned; unmet conditions are not | Shortens policy troubleshooting. |
| <a id="agw-pol-010"></a>AGW-POL-010 | Parse-once policy cache keyed by policy version | M | Could | XS | 40 | M3 | — | PolicyJson.Deserialize runs on every tools/list and tools/call | Cheap latency win. |
| <a id="agw-pol-011"></a>AGW-POL-011 | Policy time windows, tenants, users, resource prefixes | V | Done | XS | 67 | Shipped | — | PolicyModels.cs PolicyRule | Keep. |
| <a id="agw-pol-012"></a>AGW-POL-012 | Versioned policies with immutable history | V | Done | XS | 67 | Shipped | — | PolicyRevisionEntity; E2E saves v2 | Keep. |

### K. Human approval workflows

| ID | Feature | Status | MoSCoW | Effort | Score | Milestone | Depends on | Evidence | Rationale |
|---|---|---|---|---|---:|---|---|---|---|
| <a id="agw-apr-001"></a>AGW-APR-001 | Exact-binding, single-use, encrypted approvals | V | Done | XS | 90 | Shipped | — | src/M365Gateway.Infrastructure/Approvals/ApprovalService.cs; AuditAndApprovalUnitTests.cs; McpProtocolTests.cs | Keep; this is the strongest part of the product. |
| <a id="agw-apr-002"></a>AGW-APR-002 | Block self-approval (approver must differ from requesting user) | M | Must | XS | 70 | M1 | — | ApprovalService.ApproveAsync never compares adminId with ApprovalEntity.UserObjectId | An Entra admin who is also the OBO/Mode A user can approve their own agent’s write. |
| <a id="agw-apr-003"></a>AGW-APR-003 | Cap pending approvals per agent and per user | M | Must | XS | 67 | M1 | — | CreatePendingAsync has no count check; only the write rate limit applies | An agent can fill the queue with near-identical requests (approval fatigue). |
| <a id="agw-apr-004"></a>AGW-APR-004 | Approval notifications (email, Teams webhook, generic webhook) | M | Should | M | 60 | M6 | AGW-SEC-001 | Approvers must poll the console | Pending approvals expire unseen; TTL default is 15 minutes. |
| <a id="agw-apr-005"></a>AGW-APR-005 | Requester self-confirmation path for low-risk delegated writes | M | Should | M | 69 | M6 | AGW-AUTH-017, AGW-APR-002 | Every write needs a gateway administrator (ApprovalService.cs) | A user drafting their own email should not need an admin. Confirmation must be authenticated by Entra in the gateway UI, never by the agent client. |
| <a id="agw-apr-006"></a>AGW-APR-006 | Rich approval preview (rendered email, external-recipient warning, diff) | P | Should | S | 70 | M4 | — | ApprovalsPage.tsx shows decrypted canonical arguments | Reviewers approve what they understand; raw JSON hides external recipients. |
| <a id="agw-apr-007"></a>AGW-APR-007 | Approval delegation and escalation | M | Could | M | 49 | M6 | AGW-APR-004 | None | Useful for larger teams. |
| <a id="agw-apr-008"></a>AGW-APR-008 | Two-approver rule for high-risk tools | M | Could | M | 57 | M6 | AGW-SEC-001 | Single decision only | High-assurance tenants ask for it; most do not need it. |
| <a id="agw-apr-009"></a>AGW-APR-009 | Indeterminate-write reconciliation workflow | P | Should | S | 65 | M6 | — | ApprovalStatus.Indeterminate exists; no operator action to record the verified outcome | Operators need a place to close the loop on uncertain writes. |
| <a id="agw-apr-010"></a>AGW-APR-010 | Approvals through Teams Adaptive Cards | M | Could | L | 56 | M8 | AGW-APR-004, AGW-AUTH-017 | None | Needs a bot registration and Entra SSO in Teams; worth it after web approvals mature. |

### L. Security and threat protection

| ID | Feature | Status | MoSCoW | Effort | Score | Milestone | Depends on | Evidence | Rationale |
|---|---|---|---|---|---:|---|---|---|---|
| <a id="agw-sec-001"></a>AGW-SEC-001 | Admin RBAC: Administrator, Approver, Auditor, Operator | M | Must | M | 73 | M1 | AGW-AUTH-001 | Program.cs defines one AdminOnly policy; GatewayRoles has Agent and Administrator only | Approvers should not edit policy; auditors should not approve. Separation of duties is a baseline enterprise expectation. |
| <a id="agw-sec-002"></a>AGW-SEC-002 | Bootstrap key retirement once an Entra admin exists | P | Must | S | 66 | M1 | AGW-AUTH-001 | src/M365Gateway.Infrastructure/Security/BootstrapAdminProvider.cs requires AllowBootstrapKey=true in Production but never auto-disables | A shared static admin key is the most valuable secret in the system. |
| <a id="agw-sec-003"></a>AGW-SEC-003 | Response sanitization and size caps | V | Done | XS | 70 | Shipped | — | ResponseSanitizer.cs; SanitizerAndSchemaTests.cs | Keep. |
| <a id="agw-sec-004"></a>AGW-SEC-004 | Outbound host allowlist and no-redirect Graph client | V | Done | XS | 61 | Shipped | — | GraphMicrosoft365Provider.cs AllowedGraphHosts, AllowAutoRedirect=false | Keep. |
| <a id="agw-sec-005"></a>AGW-SEC-005 | Secret scanning in CI (gitleaks or equivalent) | P | Should | XS | 54 | M1 | — | scripts/verify-hygiene.mjs has custom checks; no dedicated scanner in workflows | Cheap, standard control. |
| <a id="agw-sec-006"></a>AGW-SEC-006 | Signed container images with provenance attestations | PL | Should | M | 54 | M9 | AGW-OSS-001 | ROADMAP.md Phase 5 (signed images open) | Required by many enterprise intake processes. |
| <a id="agw-sec-007"></a>AGW-SEC-007 | Publish SBOM with releases | I | Should | S | 50 | M9 | AGW-OSS-001 | scripts/verify-sbom.mjs generates a local CycloneDX 1.5 file | Generation exists; publication does not. |
| <a id="agw-sec-008"></a>AGW-SEC-008 | Independent penetration test and threat-model review | PL | Must | L | 61 | M9 | — | ROADMAP.md Phase 6 | Release gate for 1.0. |
| <a id="agw-sec-009"></a>AGW-SEC-009 | Security alerting (auth-failure spikes, denial spikes, approval anomalies) | M | Should | M | 64 | M7 | AGW-OBS-003 | Metrics exist in GatewayTelemetry.cs; no alert rules | Detection matters as much as prevention. |
| <a id="agw-sec-010"></a>AGW-SEC-010 | Prompt-injection test corpus for tool outputs | P | Should | S | 62 | M2 | AGW-TOOL-004 | No injection fixtures in tests/ | Demonstrates the gateway’s claims about agent-facing data. |
| <a id="agw-sec-011"></a>AGW-SEC-011 | PII minimisation and retention for audit identity fields | M | Should | M | 54 | M7 | AGW-OBS-004 | Audit stores UPN-derived identifiers and oid indefinitely | GDPR-style deletion and retention questions will come from every enterprise. |
| <a id="agw-sec-012"></a>AGW-SEC-012 | Pre-authentication request limiting per client IP | P | Should | S | 56 | M1 | — | Kestrel 256 KB body limit; AuthenticationFailureAuditLimiter limits audit writes, not requests | Invalid-token floods still cost a DB query and a JWT parse each. |

### M. Observability and auditing

| ID | Feature | Status | MoSCoW | Effort | Score | Milestone | Depends on | Evidence | Rationale |
|---|---|---|---|---|---:|---|---|---|---|
| <a id="agw-obs-001"></a>AGW-OBS-001 | Hash-chained append-only audit with verify endpoint | V | Done | XS | 80 | Shipped | — | src/M365Gateway.Infrastructure/Audit/AuditService.cs; /api/admin/audit/verify | Keep. |
| <a id="agw-obs-002"></a>AGW-OBS-002 | Scalable audit chain (checkpoints, signed anchors, incremental verify) | M | Should | M | 59 | M7 | — | VerifyChainAsync scans every event; every append takes one global semaphore (AuditChainGate) | Verification time and append contention grow with history. |
| <a id="agw-obs-003"></a>AGW-OBS-003 | Stream audit events to SIEM (OTLP logs, syslog, Sentinel) | PL | Should | M | 67 | M7 | — | Only bounded JSON export of 5,000 newest events (/api/admin/audit/export) | An external copy is the real defence against chain rewrite by a DB owner. |
| <a id="agw-obs-004"></a>AGW-OBS-004 | Audit retention, archival and pruning with chain continuity | M | Should | S | 53 | M7 | AGW-OBS-002 | No retention setting | SQLite growth is unbounded. |
| <a id="agw-obs-005"></a>AGW-OBS-005 | OpenTelemetry spans for policy, token, approval and provider stages | P | Should | S | 58 | M2 | — | One tool.invocation activity in ToolExecutionPipeline.cs | Gateway overhead cannot be separated from Graph latency today. |
| <a id="agw-obs-006"></a>AGW-OBS-006 | Dashboard and alert bundle (Grafana JSON, Azure Monitor workbook) | M | Could | M | 51 | M7 | AGW-OBS-005 | None | Operators otherwise build their own. |
| <a id="agw-obs-007"></a>AGW-OBS-007 | Streaming NDJSON audit export with cursor | I | Should | S | 56 | M3 | — | Export capped at 5,000 rows | Investigations need full ranges. |

### N. Administration console

| ID | Feature | Status | MoSCoW | Effort | Score | Milestone | Depends on | Evidence | Rationale |
|---|---|---|---|---|---:|---|---|---|---|
| <a id="agw-adm-001"></a>AGW-ADM-001 | Ten-view Fluent admin console | V | Done | XS | 72 | Shipped | — | apps/admin-console/src/pages/*; 25 Vitest + 13 Playwright | Keep; restructure per UX docs. |
| <a id="agw-adm-002"></a>AGW-ADM-002 | Policy Studio structured rule builder with JSON as advanced mode | M | Should | L | 70 | M4 | AGW-POL-005, AGW-POL-006 | PoliciesPage.tsx edits a raw JSON textarea | Raw JSON is the main barrier for administrators who are not developers. |
| <a id="agw-adm-003"></a>AGW-ADM-003 | Connection setup wizard with consent checklist and live test | P | Should | M | 68 | M4 | AGW-TOOL-005 | ConnectionsPage.tsx create dialog; test validates configuration only | Connection setup is where most first-run failures happen. |
| <a id="agw-adm-004"></a>AGW-ADM-004 | Authentication troubleshooter (decoded claims, aud/scp/roles checks, no secrets) | M | Should | M | 71 | M4 | — | DiagnosticsPage.tsx shows settings and a validation matrix | Token audience and scope mistakes are the most common Entra support issue. |
| <a id="agw-adm-005"></a>AGW-ADM-005 | Effective-access view per agent (tools × mode × consent × policy) | M | Should | M | 70 | M4 | AGW-TOOL-005 | Not present | Answers "what can this agent actually do?" in one place; precursor to the permission graph. |
| <a id="agw-adm-006"></a>AGW-ADM-006 | Tenant view (connections, agents and sessions per tenant) | M | Could | S | 53 | M4 | AGW-AUTH-001 | No tenant page | Useful once more than one tenant is connected. |
| <a id="agw-adm-007"></a>AGW-ADM-007 | Entity search in the command palette | P | Could | S | 45 | M4 | — | CommandPalette.tsx navigates to pages only | Quality-of-life. |
| <a id="agw-adm-008"></a>AGW-ADM-008 | Editable runtime settings in the console | M | Wont | M | 39 | Never | — | SettingsPage.tsx is read-only | Configuration-as-code is safer and auditable through deployment tooling; keep Settings read-only. |

### O. Fluent 2 and UX quality

| ID | Feature | Status | MoSCoW | Effort | Score | Milestone | Depends on | Evidence | Rationale |
|---|---|---|---|---|---:|---|---|---|---|
| <a id="agw-ux-001"></a>AGW-UX-001 | Move styling to Fluent tokens and makeStyles; remove hard-coded colours | I | Should | L | 49 | M4 | — | apps/admin-console/src/styles.css is 3,169 lines with literal hex colours (#0f6cbd ×6, #b10e1c ×6); about 11 makeStyles/tokens uses against 652 className uses | Hard-coded colours break theme switching and high contrast and make the UI drift from Fluent 2. |
| <a id="agw-ux-002"></a>AGW-UX-002 | Windows high contrast / forced-colors support | M | Must | M | 49 | M4 | AGW-UX-001 | No forced-colors media queries or high-contrast theme in src/ | Accessibility requirement for Microsoft-ecosystem customers. |
| <a id="agw-ux-003"></a>AGW-UX-003 | Fluent Table/DataGrid with sorting, sizing and keyboard navigation | P | Should | M | 47 | M4 | — | 10 raw <table> elements; no DataGrid | Lists are the primary surface of an admin console. |
| <a id="agw-ux-004"></a>AGW-UX-004 | Fix shell layout: full-height navigation rail | B | Should | XS | 41 | M1 | — | docs/screenshots/01-overview-light.png and 04-policy-studio-light.png show the rail ending mid-page | Visible defect on every long page. |
| <a id="agw-ux-005"></a>AGW-UX-005 | Action-first Overview (needs attention, posture, recent failures) | I | Should | M | 59 | M4 | — | OverviewPage.tsx shows six equal KPI cards and a cost panel that reports "not metered" | The first screen should say what needs action, not restate counters. |
| <a id="agw-ux-006"></a>AGW-UX-006 | One provenance-badge pattern instead of repeated disclaimers | I | Should | S | 53 | M4 | — | Overview repeats synthetic/not-metered disclaimers in four places | Repetition trains users to ignore the one warning that matters. |
| <a id="agw-ux-007"></a>AGW-UX-007 | Loading, empty and error state system (skeletons, retry) | P | Should | S | 48 | M4 | — | 4 Spinner uses, no Skeleton | Consistency and perceived performance. |
| <a id="agw-ux-008"></a>AGW-UX-008 | Manual screen-reader and keyboard audit (NVDA, JAWS, VoiceOver) | PL | Must | M | 47 | M9 | — | Only automated axe checks on 6 surfaces | Automated checks catch roughly a third of issues. |
| <a id="agw-ux-009"></a>AGW-UX-009 | Reduced-motion coverage | P | Could | XS | 35 | M4 | — | One prefers-reduced-motion rule in styles.css | Cheap. |
| <a id="agw-ux-010"></a>AGW-UX-010 | Localization readiness (string extraction) | M | Could | L | 33 | M9 | — | Strings inline in components | Matters for broad adoption, not for MVP. |

### P. Deployment and operations

| ID | Feature | Status | MoSCoW | Effort | Score | Milestone | Depends on | Evidence | Rationale |
|---|---|---|---|---|---:|---|---|---|---|
| <a id="agw-ops-001"></a>AGW-OPS-001 | Container build and smoke test executed in CI | P | Must | S | 62 | M1 | — | .github/workflows/ci.yml has a no-push image build job; no run/smoke step; README says containers were never run | Deployment assets that were never executed should not be offered to users. |
| <a id="agw-ops-002"></a>AGW-OPS-002 | Helm install test on kind in CI | P | Should | M | 52 | M7 | AGW-OPS-001 | Helm chart linted/rendered offline only | Same reasoning for Kubernetes. |
| <a id="agw-ops-003"></a>AGW-OPS-003 | PostgreSQL persistence | PL | Should | L | 55 | M7 | — | ADR 0006 SQLite single node; ROADMAP Phase 4 | Required for HA and for organisations that will not run SQLite in production. |
| <a id="agw-ops-004"></a>AGW-OPS-004 | Distributed rate limits and Mode A refresh lock | PL | Should | M | 51 | M7 | AGW-OPS-003 | InMemoryRateLimiter.cs; DelegatedSessionRefreshLock.cs are process-local | Prerequisite for more than one replica. |
| <a id="agw-ops-005"></a>AGW-OPS-005 | Multi-replica high availability | PL | Could | L | 47 | M9 | AGW-OPS-003, AGW-OPS-004 | Helm schema rejects replicas > 1 | Most self-hosted users accept a single node with fast restart; do not let HA delay security work. |
| <a id="agw-ops-006"></a>AGW-OPS-006 | Reverse-proxy and TLS reference configs | P | Should | S | 59 | M7 | — | DEPLOYMENT.md covers trusted proxies; no proxy configs | Most deployments fail at TLS and forwarded headers. |
| <a id="agw-ops-007"></a>AGW-OPS-007 | Azure reference deployment (Container Apps, managed identity, Key Vault) | M | Should | M | 65 | M7 | AGW-AUTH-010 | None | The Microsoft-centric audience will deploy on Azure first. |
| <a id="agw-ops-008"></a>AGW-OPS-008 | Kubernetes egress NetworkPolicy to Entra, Graph and OPA only | P | Could | S | 51 | M7 | — | deploy/helm/.../networkpolicy.yaml defines ingress only | Defence in depth against SSRF and exfiltration from a compromised pod. |

### Q. Performance and reliability

| ID | Feature | Status | MoSCoW | Effort | Score | Milestone | Depends on | Evidence | Rationale |
|---|---|---|---|---|---:|---|---|---|---|
| <a id="agw-perf-001"></a>AGW-PERF-001 | Load and soak test harness with published SLOs | M | Should | M | 50 | M7 | — | No load tests; ARCHITECTURE.md "no load/concurrency benchmark" | All performance claims are currently unverified. |
| <a id="agw-perf-002"></a>AGW-PERF-002 | Remove global audit semaphore from the hot path | M | Should | M | 48 | M7 | AGW-OBS-002 | AuditService.AppendAsync takes AuditChainGate for every event, including auth failures | Serialises all tool calls on one lock. |
| <a id="agw-perf-003"></a>AGW-PERF-003 | Cache agent/connection/policy lookups with version invalidation | M | Could | S | 43 | M7 | — | Three DB reads per tools/call and per authentication | Small win; measure first. |
| <a id="agw-perf-004"></a>AGW-PERF-004 | Per-agent in-flight concurrency limit | M | Should | S | 55 | M2 | — | Only per-minute counting | Bursty agents can exhaust Graph throttling budgets for everyone. |
| <a id="agw-perf-005"></a>AGW-PERF-005 | Per-connection circuit breaker during Graph outages | M | Could | S | 44 | M7 | — | None | Fail fast instead of piling timeouts. |
| <a id="agw-perf-006"></a>AGW-PERF-006 | SocketsHttpHandler with pooled connection lifetime for Graph | P | Could | XS | 41 | M2 | — | Static HttpClient over HttpClientHandler in GraphMicrosoft365Provider.cs | Long-lived static handlers ignore DNS changes. |

### R. Developer experience

| ID | Feature | Status | MoSCoW | Effort | Score | Milestone | Depends on | Evidence | Rationale |
|---|---|---|---|---|---:|---|---|---|---|
| <a id="agw-dx-001"></a>AGW-DX-001 | One-command demo (compose up with mock provider) | P | Should | S | 56 | M2 | AGW-OPS-001 | Quick start needs .NET, Node, pnpm and OPA | First-run time decides adoption. |
| <a id="agw-dx-002"></a>AGW-DX-002 | OpenAPI document for the admin API | M | Should | S | 51 | M3 | — | docs/API.md is hand-written | Enables generated clients and automation. |
| <a id="agw-dx-003"></a>AGW-DX-003 | CLI for agents, keys, policy tests and client configs | M | Could | M | 49 | M8 | AGW-DX-002 | None | Automation-friendly; after OpenAPI. |
| <a id="agw-dx-004"></a>AGW-DX-004 | Mock provider fault injection (403, 404, 429, timeout, indeterminate) | P | Should | S | 57 | M2 | — | MockMicrosoft365Provider.cs returns success fixtures | Lets client developers test error handling without a tenant. |
| <a id="agw-dx-005"></a>AGW-DX-005 | Troubleshooting guide indexed by error code | P | Should | S | 54 | M2 | AGW-FND-009 | Guidance scattered across AUTHENTICATION.md and OPERATIONS.md | Pairs with the error catalogue. |
| <a id="agw-dx-006"></a>AGW-DX-006 | Dev container | M | Could | S | 39 | M8 | — | None | Convenience. |

### S. Open source and maintainability

| ID | Feature | Status | MoSCoW | Effort | Score | Milestone | Depends on | Evidence | Rationale |
|---|---|---|---|---|---:|---|---|---|---|
| <a id="agw-oss-001"></a>AGW-OSS-001 | Release automation (tags, notes, artifacts) | M | Should | S | 54 | M2 | — | No release workflow in .github/workflows | Prerequisite for signed artifacts and SBOM publication. |
| <a id="agw-oss-002"></a>AGW-OSS-002 | Versioning and compatibility policy for tool contracts and admin API | M | Should | S | 55 | M2 | AGW-TOOL-002 | None | Agents depend on tool schemas; breaking them silently breaks automations. |
| <a id="agw-oss-003"></a>AGW-OSS-003 | Issue and pull-request templates | M | Should | XS | 40 | M1 | — | .github contains only dependabot.yml and workflows | Standard contributor hygiene. |
| <a id="agw-oss-004"></a>AGW-OSS-004 | Documentation consolidation and single status source | I | Should | M | 48 | M3 | — | Status claims repeated across README.md, FEATURES.md, QUALITY_SCORECARD.md, GATES.md, ROADMAP.md, docs/architecture/FEATURE_INVENTORY.md | Every change edits five files; drift is inevitable. |
| <a id="agw-oss-005"></a>AGW-OSS-005 | Consolidate verification scripts and regex-based doc checks | I | Could | M | 34 | M3 | AGW-OSS-004 | scripts/verify-docs.mjs and verify-scorecard.mjs assert exact phrases such as "90 passed" | Phrase-matching checks make honest edits expensive. |
| <a id="agw-oss-006"></a>AGW-OSS-006 | "Adding a tool" contributor checklist | M | Should | S | 54 | M2 | — | CONTRIBUTING.md has no tool-review checklist | Tool review is the core security process of the project. |

### T. Differentiating features

| ID | Feature | Status | MoSCoW | Effort | Score | Milestone | Depends on | Evidence | Rationale |
|---|---|---|---|---|---:|---|---|---|---|
| <a id="agw-inno-001"></a>AGW-INNO-001 | Interactive permission graph (agent → tool → permission → consent → policy) | M | Could | L | 61 | M8 | AGW-ADM-005 | Not present | Strong differentiator; build the tabular effective-access view first. |
| <a id="agw-inno-002"></a>AGW-INNO-002 | Policy impact analysis ("what changes if I save this") | P | Should | M | 68 | M3 | AGW-POL-005 | Simulation runs one request at a time | Replays recent audited requests against the draft policy. |
| <a id="agw-inno-003"></a>AGW-INNO-003 | Least-privilege recommendations from audit history | M | Could | M | 63 | M8 | AGW-INNO-002 | None | Deterministic (unused tools/scopes), no LLM. |
| <a id="agw-inno-004"></a>AGW-INNO-004 | Tenant capability discovery report | M | Should | M | 62 | M5 | AGW-TOOL-005, AGW-WIQ-002 | None | Shows consent, licences and Work IQ enablement before agents fail. |
| <a id="agw-inno-005"></a>AGW-INNO-005 | MCP compatibility self-test report | P | Could | S | 49 | M8 | AGW-MCP-003 | scripts/verify-clients.mjs | Useful for client authors. |
| <a id="agw-inno-006"></a>AGW-INNO-006 | Per-correlation activity timeline (request → policy → approval → Graph) | P | Could | S | 56 | M8 | — | Activity drawer shows single events | Replay of what happened, not re-execution. |
| <a id="agw-inno-007"></a>AGW-INNO-007 | Security posture report (Zero Trust checklist from configuration) | P | Could | M | 59 | M8 | AGW-FND-001 | SecurityPage.tsx findings are deterministic checks | Extend existing findings rather than build a new product. |
| <a id="agw-inno-008"></a>AGW-INNO-008 | Behavioural anomaly detection for agents | M | Wont | L | 48 | Never | — | None | Low data volume and high false positives; Defender and Sentinel do this better from exported audit. |
| <a id="agw-inno-009"></a>AGW-INNO-009 | LLM-generated policy recommendations | M | Wont | M | 40 | Never | — | None | A security control plane should not take policy advice from a model; deterministic recommendations (AGW-INNO-003) cover the need. |
| <a id="agw-inno-010"></a>AGW-INNO-010 | Agent cost attribution in currency | M | Wont | M | 28 | Never | — | Console already states Microsoft billing is not metered | The gateway has no access to Microsoft billing data; any currency figure would be invented. |

### U. Explicitly out of scope

| ID | Feature | Status | MoSCoW | Effort | Score | Milestone | Depends on | Evidence | Rationale |
|---|---|---|---|---|---:|---|---|---|---|
| <a id="agw-wont-001"></a>AGW-WONT-001 | Raw or unrestricted Microsoft Graph proxy tool | M | Wont | S | 40 | Never | — | ARCHITECTURE.md design goal 1; ROADMAP non-goals | Defeats reviewed contracts, least privilege and approval binding. |
| <a id="agw-wont-002"></a>AGW-WONT-002 | Aggregating arbitrary third-party MCP servers | M | Wont | L | 38 | Never | — | docs/research/EXISTING_SOLUTIONS.md lists mature aggregators (ContextForge, Docker MCP Gateway, Agent Router) | Generic MCP gateways exist; the project wins by being the best Microsoft 365 tool plane. |
| <a id="agw-wont-003"></a>AGW-WONT-003 | Application-only Work IQ or application-only mail send | M | Wont | S | 24 | Never | — | WORK_IQ_LIMITATIONS.md §3.1; ToolCatalog.cs send tools are delegated-only | Unsupported or unacceptable identity model. |
| <a id="agw-wont-004"></a>AGW-WONT-004 | Graph change notifications and delta sync | M | Wont | L | 36 | Never | — | None | Needs a public webhook endpoint and subscription lifecycle; turns the gateway into a sync engine. |
| <a id="agw-wont-005"></a>AGW-WONT-005 | File delete and sharing-link creation tools | M | Wont | M | 35 | Never | — | None | Destructive or exfiltration-prone; revisit only with argument constraints and two-approver rules in production use. |
| <a id="agw-wont-006"></a>AGW-WONT-006 | Agent orchestration, planning or memory features | M | Wont | XL | 25 | Never | — | None | Out of scope; Microsoft Agent Framework and the clients own orchestration. |
| <a id="agw-wont-007"></a>AGW-WONT-007 | Full A2A protocol server | M | Wont | L | 37 | Never | — | MCP_SECURITY.md; Work IQ A2A exists upstream | No client demand evidenced; MCP covers tool access. |
| <a id="agw-wont-008"></a>AGW-WONT-008 | Admin-authored arbitrary Rego and OPA bundle management | M | Wont | L | 38 | Never | — | FEATURES.md: Not implemented | Moves the trust boundary into user-supplied code; structured rules plus tests cover the need. |
| <a id="agw-wont-009"></a>AGW-WONT-009 | MCP elicitation as a substitute for human approval | M | Wont | S | 39 | Never | — | docs/research/MCP_SECURITY.md (client-side features) | The agent host controls elicitation and can auto-accept it; it is not an authenticated human decision. |
| <a id="agw-wont-010"></a>AGW-WONT-010 | Reimplementing Entra features (own user directory, own MFA, own consent) | M | Wont | XL | 19 | Never | — | None | Duplicates Microsoft’s controls and weakens them. |


## Detailed records for major features

The records below carry the full evaluation model. Scores restate the inputs used in the tables
(Security / User / Strategic / Feasibility / Reliability / Differentiation).

### AGW-AUTH-001: Pin administrator tokens to a home tenant

- **Category:** Authentication and identity · **Primary users:** security teams, platform admins
- **Description:** Accept the `Gateway.Administrator` role only from a configured home tenant
  (`Gateway:Admin:HomeTenantId`), and optionally scope administrators to tenants they manage.
- **User problem:** Today `GatewayAuthenticationHandler.AuthenticateEntraTokenAsync` treats any
  validated token that carries the role as a global administrator, and the allowed-tenant set is the
  union of every active connection tenant and `Gateway:Entra:AllowedTenants`. If the gateway API app
  registration is multi-tenant, a Global Administrator in a *customer* tenant can assign themselves
  the app role in their own enterprise application and gain control of every tenant’s agents,
  policies, approvals and audit.
- **Current status:** Missing (M). No tenant filter exists in `AdminEndpoints.cs`.
- **Proposed improvement:** (1) new required setting `Admin:HomeTenantId` outside Development;
  (2) reject admin-role tokens whose `tid` differs; (3) later, optional `Admin:TenantScopes` mapping
  an admin group to tenant IDs, enforced in every admin query.
- **User workflow:** Operator sets the home tenant once; startup fails without it when Entra admin is
  enabled. Diagnostics shows the effective admin tenant.
- **Technical implementation:** Check in the handler before building the admin principal; add an
  integration test with a signed foreign-tenant admin token; add an `admin.cross_tenant_denied` audit
  reason.
- **Microsoft APIs:** none at runtime; Entra app roles.
- **Authentication model:** Entra access token for the gateway API (delegated, admin user).
- **Permissions:** app role `Gateway.Administrator` on the gateway API app.
- **Security considerations:** must not break single-tenant deployments; document single-tenant app
  registration as the recommended default.
- **Policy requirements:** none. **Approval requirements:** none.
- **UI/UX:** Diagnostics → Identity shows home tenant and rejected admin attempts.
- **Dependencies:** none. Prerequisite for AGW-SEC-001 and AGW-AUTH-017.
- **Acceptance criteria:** foreign-tenant admin token → 401/403 with safe code and audit event;
  home-tenant admin → 200; startup refuses Entra admin without home tenant in Production.
- **Testing:** unit (handler), integration (signed fixtures for two tenants), live (second tenant in
  the Phase 2 validation run).
- **Complexity:** 3 · **Effort:** S · **Scores:** 10 / 6 / 9 / 9 / 5 / 4 · **Confidence:** High
- **MoSCoW:** Must · **Target:** M1 (0.2.0)
- **Rationale:** Cross-tenant privilege escalation in the control plane outweighs every feature.
- **Evidence:** `src/M365Gateway.Server/Authentication/GatewayAuthenticationHandler.cs`,
  `src/M365Gateway.Server/Endpoints/AdminEndpoints.cs`, `AUTHENTICATION.md`.

### AGW-AUTH-002: Encrypt the Data Protection key ring

- **Category:** Authentication and identity · **Primary users:** operators, security teams
- **Description:** Protect Data Protection keys with a certificate or Azure Key Vault key and store
  them separately from the database.
- **User problem:** `DependencyInjection.cs` calls `PersistKeysToFileSystem(data/keys)` with no
  `ProtectKeysWith*`. On Linux containers the XML keys are plaintext in the same volume as
  `gateway.db`. Anyone with the volume or a backup can decrypt approval arguments and Mode A MSAL
  caches, which contain refresh tokens.
- **Current status:** Missing (M).
- **Proposed improvement:** `Gateway:DataProtection` section with `KeyStore` (FileSystem, AzureBlob)
  and `KeyProtection` (Certificate, AzureKeyVault, Dpapi). Production profile refuses unprotected
  keys. Health and Security pages report the protection mode.
- **Technical implementation:** `Azure.Extensions.AspNetCore.DataProtection.Keys` /
  `.Blobs` packages; certificate option for non-Azure. Migration: existing keys re-encrypted on first
  start with a backup prompt.
- **Microsoft APIs:** Azure Key Vault keys (optional), managed identity.
- **Authentication model:** managed identity or certificate for Key Vault.
- **Permissions:** Key Vault `wrapKey`/`unwrapKey` on one key.
- **Security considerations:** key loss makes approvals and sessions unreadable; backup procedure
  must include key escrow (AGW-FND-006).
- **Policy / approval requirements:** none.
- **UI/UX:** Security Center finding "Key ring not protected" (High) until configured.
- **Dependencies:** AGW-FND-001.
- **Acceptance criteria:** with protection configured, keys on disk contain no plaintext
  `<masterKey>`; without it, Production startup fails with a message that explains how to fix it.
- **Testing:** integration test inspects the persisted XML; restart test proves decryptability.
- **Complexity:** 5 · **Effort:** M · **Scores:** 10 / 4 / 8 / 8 / 7 / 3 · **Confidence:** High
- **MoSCoW:** Must · **Target:** M1
- **Rationale:** Encryption at rest is currently cosmetic outside Windows.
- **Evidence:** `src/M365Gateway.Infrastructure/DependencyInjection.cs`,
  `src/M365Gateway.Infrastructure/Security/PayloadProtector.cs`.

### AGW-AUTH-003: MCP Protected Resource Metadata and challenges

- **Category:** MCP / identity · **Primary users:** developers integrating MCP clients
- **Description:** Serve `/.well-known/oauth-protected-resource` (RFC 9728) naming Entra as the
  authorization server and the gateway API scope; return `WWW-Authenticate: Bearer
  resource_metadata=…, scope=…` on 401 and `error="insufficient_scope"` on 403.
- **User problem:** MCP clients that implement the 2026-07-28 authorization profile cannot discover
  how to obtain a token, so Mode B requires manual client configuration and most clients fall back
  to static agent keys.
- **Current status:** Partial (P). Metadata is served when `Gateway:McpOAuthMetadata:Enabled` is set.
  `/mcp` 401 challenges carry `resource_metadata`; an authenticated caller refused for scope or role on
  `/mcp` gets `403` with `error="insufficient_scope"`, and a validly signed Entra token that lacks the
  gateway scope gets the same 403. Challenges carry no `scope` parameter, and no live MCP client has
  been validated.
- **Proposed improvement:** metadata from configuration (authority, audience, scopes); challenge
  helper used by the handler. Do **not** implement an authorization server, DCR or token issuance.
- **Microsoft APIs:** Entra v2 endpoints (as the advertised authorization server).
- **Authentication model:** delegated (Mode B).
- **Security considerations:** metadata must not leak tenant lists for multi-tenant gateways;
  advertise `organizations` or the home tenant only.
- **UI/UX:** Diagnostics shows the published metadata.
- **Dependencies:** AGW-AUTH-001.
- **Acceptance criteria:** official MCP SDK client discovers Entra from metadata and completes a call
  with a user token in an integration test; 401 responses include `resource_metadata`.
- **Testing:** protocol test with the TypeScript SDK auth helper against fixture Entra metadata;
  live test with one real client in Phase 2.
- **Complexity:** 5 · **Effort:** M · **Scores:** 8 / 8 / 9 / 7 / 5 / 6 · **Confidence:** Medium
  (client support for Entra as AS varies; Entra does not support RFC 8707 `resource` in the same way)
- **MoSCoW:** Must · **Target:** M1
- **Evidence:** `docs/research/MCP_SECURITY.md` §3, `FEATURES.md` interface table,
  `src/M365Gateway.Server/Authentication/GatewayAuthenticationHandler.cs`,
  `tests/M365Gateway.Tests/McpOAuthMetadataTests.cs`.

### AGW-AUTH-007: Mode A agent assignment

- **Category:** Authentication · **Primary users:** tenant admins
- **Description:** Each Mode A agent lists the users or Entra groups allowed to start a delegated
  session; the callback rejects anyone else. Diagnostics warns when the gateway enterprise app does
  not have "Assignment required" enabled.
- **User problem:** `/oauth/delegated/authorize?agentId=…` is anonymous. Agent IDs are not secrets
  (they appear in links, audit and the console), so any tenant user can create a session for any
  Mode A agent and choose the one with the broadest policy.
- **Current status:** Partial (P). Per-agent user object IDs (`AgentEntity.AllowedUserObjectIdsJson`)
  are enforced at the callback and on every use of an existing session. The opt-in
  `Gateway:DelegatedOAuth:RequireAgentUserAssignment` refuses sign-in, callbacks and existing sessions
  for agents with an empty list. Entra group assignment is not implemented; it needs a product decision
  and a live tenant.
- **Technical implementation (group assignment, not implemented):** check after token redemption
  using the `groups` claim of the ID token (requires `groupMembershipClaims` on the app
  registration). On group overage, fail closed unless a membership-check permission has been
  consented; the least-privilege Graph permission for that check must be confirmed during Phase 2
  live validation (not verified in this audit).
- **Authentication model:** delegated (Mode A).
- **Security considerations:** group overage (more than 200 groups) needs a Graph call; fail closed
  when membership cannot be resolved.
- **Acceptance criteria:** non-assigned user completes Entra sign-in but receives "not assigned to
  this agent"; no session row is created; audit `delegated.authorization_failed` with reason
  `user_not_assigned`.
- **Complexity:** 4 · **Effort:** S · **Scores:** 9 / 5 / 7 / 9 / 4 / 4 · **Confidence:** High
- **MoSCoW:** Must · **Target:** M1
- **Evidence:** `src/M365Gateway.Server/Endpoints/DelegatedOAuthEndpoints.cs`,
  `src/M365Gateway.Infrastructure/Security/DelegatedOAuthService.cs` (`StartAsync`).

### AGW-SEC-001: Administrative RBAC

- **Category:** Security · **Primary users:** security teams, auditors, approvers
- **Description:** Four roles: `Gateway.Administrator` (configuration), `Gateway.Approver`
  (approve/reject only), `Gateway.Auditor` (read audit and security, export), `Gateway.Operator`
  (read-only operations, revoke sessions, emergency stop). Bootstrap key maps to Administrator only.
- **User problem:** One role can change policy, approve writes and read every audit record.
- **Current status:** Missing (M). `Program.cs` defines `AdminOnly` and `AgentOnly` only.
- **Technical implementation:** authorization policies per endpoint group; app roles documented
  for the gateway API app; console hides actions by role (server still enforces).
- **Dependencies:** AGW-AUTH-001. Enables AGW-APR-002, AGW-POL-004, AGW-AGT-009.
- **Acceptance criteria:** each endpoint has a test proving the minimum role; approver cannot edit
  policy; auditor cannot approve.
- **Complexity:** 5 · **Effort:** M · **Scores:** 10 / 6 / 8 / 7 / 4 / 6 · **Confidence:** High
- **MoSCoW:** Must · **Target:** M1
- **Evidence:** `src/M365Gateway.Server/Program.cs`, `src/M365Gateway.Core/Auth/AuthenticationModels.cs`.

### AGW-AGT-009: Emergency stop

- **Category:** Agents · **Primary users:** security operations
- **Description:** Gateway-wide switch with three levels: `writes-frozen` (all write tools denied,
  pending approvals frozen), `read-only-allowlist` (only listed tools), `halt` (all tool calls
  denied). Optional per-tenant scope.
- **User problem:** Incident response currently means disabling agents one by one.
- **Technical implementation:** a single row in a new `GatewayState` table read at structural-check
  time (cached for at most 5 seconds); admin endpoint requires Operator or Administrator; audit event
  with reason.
- **Acceptance criteria:** within 5 s of activation, a write tool call returns `policy_denied` with
  reason `emergency_stop`; `tools/list` hides writes; reversal is audited.
- **Complexity:** 3 · **Effort:** S · **Scores:** 10 / 6 / 8 / 9 / 8 / 5 · **Confidence:** High
- **MoSCoW:** Must · **Target:** M1
- **Evidence:** no such control in `ToolExecutionPipeline.cs` or `AdminEndpoints.cs`.

### AGW-TOOL-003: Policy argument constraints

- **Category:** Tool routing / policy · **Primary users:** security teams
- **Description:** Typed, per-tool constraints declared in the catalogue and set in policy:
  `recipientDomains` (allow/deny) for mail, `teamIds`/`channelIds` allowlists, `siteIds`/`driveIds`
  allowlists, maximum recipients, maximum date range.
- **User problem:** `m365_send_email` has no `ResourceArgument`; the only exfiltration control is the
  human reviewer reading raw JSON. Resource prefixes match a single argument string.
- **Technical implementation:** constraint descriptors on `ToolDefinition`; evaluator support in the
  built-in engine and Rego; simulation shows which constraint failed; approval preview flags
  external recipients (AGW-APR-006).
- **Policy requirements:** default policy templates deny external recipients unless allowed.
- **Acceptance criteria:** external recipient with an internal-only policy → denied before approval
  is created; parity tests in both engines.
- **Complexity:** 6 · **Effort:** M · **Scores:** 10 / 7 / 8 / 7 / 4 / 8 · **Confidence:** High
- **MoSCoW:** Must · **Target:** M3
- **Evidence:** `src/M365Gateway.Infrastructure/Tools/ToolCatalog.cs` (`m365_send_email`),
  `src/M365Gateway.Core/Policy/PolicyModels.cs`.

### AGW-APR-002 and AGW-APR-003: Separation of duties and queue caps

- **Description:** Refuse approval when the approver’s `oid` equals the approval’s `UserObjectId`
  (configurable only off in Development); cap pending approvals per agent (default 20) and per user
  (default 10) with a clear `approval_queue_full` result.
- **Current status:** Missing. `ApprovalService.ApproveAsync` and `CreatePendingAsync` have neither
  check.
- **Acceptance criteria:** self-approval → 409 `self_approval_not_allowed` and audit; 21st pending
  request → denied without creating a row.
- **Complexity:** 2 · **Effort:** XS each · **Scores:** APR-002 9 / 4 / 7 / 10 / 4 / 5;
  APR-003 8 / 4 / 6 / 10 / 7 / 3 · **Confidence:** High · **MoSCoW:** Must · **Target:** M1

### AGW-APR-005: Requester self-confirmation for low-risk delegated writes

- **Category:** Approvals · **Primary users:** end users of delegated agents
- **Description:** Policy can mark a write as `confirmBy: requester` (for example drafts, self-email,
  posting to a team the user belongs to). The user confirms in the gateway web UI after signing in
  with Entra; the gateway checks `oid` equals the bound user.
- **User problem:** Every delegated write currently needs a gateway administrator, which does not
  scale beyond a pilot.
- **Security considerations:** confirmation never happens in the MCP client (elicitation is client
  controlled, see AGW-WONT-009); the confirmation page renders the canonical arguments; same
  binding, expiry and single-consumption rules as admin approval.
- **Dependencies:** AGW-AUTH-017 (browser sign-in), AGW-APR-002, AGW-POL-003.
- **Acceptance criteria:** a different user cannot confirm; an agent key cannot confirm; replay
  needs a new confirmation.
- **Complexity:** 6 · **Effort:** M · **Scores:** 6 / 9 / 8 / 6 / 4 / 8 · **Confidence:** Medium
- **MoSCoW:** Should · **Target:** M6

### AGW-POL-003: Policy rules that require approval

- **Description:** Add `effect: requireApproval` (and `confirmBy`) to rules so reads or specific
  resources can be gated; the pipeline already handles the outcome type.
- **Current status:** Broken (B): `PolicyOutcome.RequireApproval` is declared and counted as allowed
  in `PolicyDecision.IsAllowed`, but no evaluator returns it and approval is decided only by
  `ToolDefinition.RequiresApproval`.
- **Acceptance criteria:** a rule requiring approval for `m365_list_mail_metadata` on a VIP user
  creates a pending approval; parity across engines.
- **Complexity:** 5 · **Effort:** M · **Scores:** 8 / 6 / 7 / 7 / 4 / 6 · **MoSCoW:** Should · **Target:** M3

### AGW-SPO-003: Sites.Selected for application mode

- **Description:** Support resource-specific application access: the connection lists approved
  site IDs; the gateway verifies `Sites.Selected` in the app token and denies other sites before
  calling Graph.
- **User problem:** App-mode tools need tenant-wide `Sites.Read.All`/`Files.Read.All`, which most
  security teams will not grant to an AI agent.
- **Microsoft APIs:** Graph `sites/{id}/permissions` (granted by an admin out of band).
- **Authentication model:** application (client credentials).
- **Constraint:** Microsoft documents that `Sites.Selected` is **not supported** for site search
  (`GET /sites?search=`) or drive-item search ([MICROSOFT_PERMISSIONS.md](../research/MICROSOFT_PERMISSIONS.md)).
  In Sites.Selected connections `m365_list_sites` must be replaced by a gateway-side listing of the
  connection’s configured sites, and search tools must be hidden.
- **Acceptance criteria:** get/list-drives/file-metadata for an approved site succeed; an unapproved
  site is denied by the gateway with `resource_not_allowed`, not by a Graph 403; search tools are not
  listed for the connection.
- **Complexity:** 6 · **Effort:** M · **Scores:** 10 / 5 / 8 / 6 / 4 / 7 · **Confidence:** Medium
  (per-site grant behaviour for drives and items must be verified live)
- **MoSCoW:** Must · **Target:** M2

### AGW-GRAPH-004: Microsoft Search API for files

- **Description:** Replace or complement `/me/drive/root/search` with `POST /search/query`
  (`driveItem` entity type) so results include SharePoint sites the user can access.
- **User problem:** The current tool silently searches only the user’s OneDrive.
- **Permissions:** expected delegated `Files.Read.All` or `Sites.Read.All` for `driveItem` search,
  which is broader than the current `Files.Read`; confirm against the Microsoft Search API permission
  table before implementation. Application mode is out of scope for this tool.
- **Security considerations:** results are permission-trimmed by Microsoft Search; keep output
  metadata-only.
- **Acceptance criteria:** live test returns a SharePoint document; tool version increments.
- **Complexity:** 5 · **Effort:** M · **Scores:** 5 / 9 / 8 / 7 / 5 / 6 · **MoSCoW:** Should · **Target:** M2

### AGW-WIQ-001: Work IQ as an upstream provider

- **Description:** A `workiq` provider that calls the Work IQ remote MCP server with an OBO or
  Mode A token for the signed-in user, exposing only reviewed Work IQ tools (`ask`, entity reads)
  under gateway policy, approvals and audit.
- **Authentication model:** delegated only (Mode A or OBO). Application-only is unsupported
  (AGW-WONT-003).
- **Permissions:** Work IQ delegated scopes per `docs/research/WORK_IQ_LIMITATIONS.md` §3; tenant
  enablement and Copilot licensing prerequisites.
- **Security considerations:** Work IQ output is generated text grounded in tenant data; mark as
  untrusted (AGW-TOOL-004); never forward the user’s gateway token upstream (token passthrough
  forbidden).
- **Acceptance criteria:** with tenant enablement detected, an `ask` call completes and is audited;
  without enablement, tools are hidden and diagnostics explain why.
- **Complexity:** 8 · **Effort:** L · **Scores:** 7 / 8 / 9 / 5 / 4 / 8 · **Confidence:** Low
  (no tenant access to Work IQ in this audit)
- **MoSCoW:** Should · **Target:** M5

### AGW-ADM-002: Policy Studio rule builder

- **Description:** Structured editor: rule list with effect, tools, operations, users/groups,
  tenants, resources, constraints and time windows; inline validation; JSON tab for advanced users;
  saved test scenarios (AGW-POL-005); version diff (AGW-POL-006); impact analysis (AGW-INNO-002).
- **User problem:** The current editor is a JSON textarea (`PoliciesPage.tsx`).
- **Acceptance criteria:** a non-developer can create "read-only mail metadata for group X, business
  hours" without touching JSON; saving runs tests and shows a diff.
- **Complexity:** 7 · **Effort:** L · **Scores:** 7 / 9 / 8 / 6 / 3 / 8 · **MoSCoW:** Should · **Target:** M4

### AGW-ADM-004: Authentication troubleshooter

- **Description:** Paste or capture (from a failed call’s correlation ID) the safe facts of a
  failure: identity mode, expected vs presented audience/issuer/tenant/client, scopes and roles
  present vs required, consent status for the connection, and the likely cause. Never displays raw
  tokens or signatures.
- **Acceptance criteria:** the 8 most common failures (wrong audience, v1 token, missing scope,
  unregistered client, wrong tenant, missing admin consent, missing app role, expired) each produce a
  specific diagnosis in tests.
- **Complexity:** 6 · **Effort:** M · **Scores:** 6 / 9 / 8 / 7 / 4 / 8 · **MoSCoW:** Should · **Target:** M4

### AGW-AUTH-017: Entra sign-in for the console

- **Description:** MSAL.js authorization code + PKCE in the console for the gateway API scope;
  tokens held in memory; bootstrap key login only when enabled.
- **User problem:** Operators must paste a raw access token or the bootstrap key into a text box.
- **Security considerations:** keep bearer header model (no cookies) to avoid CSRF; strict CSP
  already present.
- **Complexity:** 5 · **Effort:** M · **Scores:** 8 / 8 / 8 / 7 / 4 / 4 · **MoSCoW:** Must · **Target:** M4

### AGW-TOOL-004: Untrusted-content marking

- **Description:** Add `meta.contentTrust: "untrusted-tenant-content"` and per-field provenance in
  the envelope; wrap free-text fields (subjects, names, descriptions) in a documented structure;
  publish client guidance.
- **Acceptance criteria:** every tool that returns tenant text declares untrusted fields in its
  schema; prompt-injection corpus tests (AGW-SEC-010) assert marking.
- **Complexity:** 3 · **Effort:** S · **Scores:** 8 / 5 / 7 / 9 / 3 / 7 · **MoSCoW:** Should · **Target:** M2

## Domain coverage notes

Every mandatory domain (A–T) has at least five items. Research gaps per domain are listed in
[FEATURE_GAP_ANALYSIS.md](FEATURE_GAP_ANALYSIS.md#research-gaps).
