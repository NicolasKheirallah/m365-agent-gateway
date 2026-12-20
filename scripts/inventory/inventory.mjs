// Single source of truth for the feature inventory. Generated docs read this file.
// Row: [id, name, status, moscow, effort, [sec, user, strat, feas, rel, diff], milestone, deps, evidence, rationale]
// status: V verified, I implemented-needs-improvement, P partial, B broken, PL planned, M missing, D deprecated, R remove
// moscow: Must, Should, Could, Wont, Done (shipped baseline that must be kept)
export const DOMAINS = {
  FND: 'A. Gateway foundation', AUTH: 'B. Authentication and identity', AGT: 'C. Agent identity and registration',
  MCP: 'D. MCP gateway', TOOL: 'E. Tool registry and routing', GRAPH: 'F. Microsoft Graph integration',
  WIQ: 'G. Work IQ integration', SPO: 'H. SharePoint and OneDrive', TMO: 'I. Teams and Outlook',
  POL: 'J. Authorization and policy engine', APR: 'K. Human approval workflows', SEC: 'L. Security and threat protection',
  OBS: 'M. Observability and auditing', ADM: 'N. Administration console', UX: 'O. Fluent 2 and UX quality',
  OPS: 'P. Deployment and operations', PERF: 'Q. Performance and reliability', DX: 'R. Developer experience',
  OSS: 'S. Open source and maintainability', INNO: 'T. Differentiating features', WONT: 'U. Explicitly out of scope',
};
export const STATUS = {
  V: 'Implemented and verified', I: 'Implemented, needs improvement', P: 'Partially implemented', B: 'Implemented but broken',
  PL: 'Planned, not implemented', M: 'Missing', D: 'Deprecated', R: 'Should be removed',
};
export const MILESTONES = {
  Shipped: 'Already in 0.1.0-alpha', M1: '0.2.0 Secure foundation', M2: '0.3.0 Graph core', M3: '0.4.0 Policy v2',
  M4: '0.5.0 Console v2', M5: '0.6.0 Work IQ and M365 expansion', M6: '0.7.0 Approvals and agent ops',
  M7: '0.8.0 Enterprise deployment', M8: '0.9.0 Differentiation', M9: '1.0.0 GA hardening', Never: 'Not scheduled',
};
const EP = 'src/M365Gateway.Infrastructure/';
const SV = 'src/M365Gateway.Server/';
export const ITEMS = [
  // A. Foundation
  ['AGW-FND-001', 'Fail-fast production configuration validator', 'P', 'Must', 'S', [9, 6, 7, 9, 8, 3], 'M1', '', `${SV}Program.cs validates only Entra AuthorityHost; ${EP}Security/BootstrapAdminProvider.cs checks the bootstrap key; DeploymentMode is display-only`, 'Unsafe production settings (HTTP PublicBaseUrl, unprotected key ring, client secrets in plain config, bootstrap key on) are accepted silently today.'],
  ['AGW-FND-002', 'Liveness and readiness probes (DB + policy engine)', 'V', 'Done', 'XS', [5, 5, 6, 10, 8, 2], 'Shipped', '', `${SV}Program.cs /health/live, /health/ready; tests/M365Gateway.Tests/ReadinessAndMigrationTests.cs`, 'Keep. Extend readiness with key-ring and credential checks under AGW-FND-001.'],
  ['AGW-FND-003', 'Graceful shutdown that drains in-flight approved writes', 'P', 'Should', 'S', [6, 4, 5, 8, 8, 2], 'M7', '', 'No IHostApplicationLifetime handling; cancellation marks consumed writes Indeterminate (ToolExecutionPipeline.cs)', 'A rolling restart mid-write produces Indeterminate approvals that need manual reconciliation.'],
  ['AGW-FND-004', 'Enforced deployment profiles (LocalDeveloper, SelfHosted, Enterprise)', 'P', 'Should', 'S', [8, 6, 6, 8, 6, 4], 'M1', 'AGW-FND-001', `${EP}Configuration/GatewaySettings.cs DeploymentMode is a free string used for display and one bootstrap check`, 'Profiles make safe defaults explicit instead of scattered environment checks.'],
  ['AGW-FND-005', 'Versioned EF Core migrations applied at startup', 'V', 'Done', 'XS', [4, 5, 6, 10, 8, 2], 'Shipped', '', `${EP}Migrations/*; ReadinessAndMigrationTests.cs`, 'Keep; add upgrade rehearsals (AGW-FND-007).'],
  ['AGW-FND-006', 'Online backup and restore of database plus key ring', 'M', 'Should', 'M', [7, 6, 6, 7, 9, 3], 'M7', 'AGW-AUTH-002', 'docs/OPERATIONS.md has a manual runbook only', 'Losing the key ring makes approvals and Mode A caches unreadable; backups must capture both consistently.'],
  ['AGW-FND-007', 'Schema upgrade and rollback rehearsal tests', 'PL', 'Should', 'M', [4, 4, 6, 7, 9, 2], 'M7', '', 'ROADMAP.md Phase 4 unchecked item', 'Needed before any user upgrades a populated database.'],
  ['AGW-FND-008', 'Preview feature flags (Work IQ, Mode A, retrieve)', 'P', 'Could', 'S', [6, 4, 5, 8, 5, 3], 'M5', '', `DelegatedOAuthSettings.Enabled exists; no general flag model`, 'Useful once preview APIs land; not needed before Work IQ.'],
  ['AGW-FND-009', 'Published, stable error-code catalogue', 'P', 'Should', 'S', [4, 7, 6, 9, 6, 4], 'M2', '', 'Codes are inline strings in ToolExecutionPipeline.cs and GatewayAuthenticationHandler.cs; docs/API.md lists some', 'Agents and operators need machine-stable codes with documented remediation.'],
  ['AGW-FND-010', 'End-to-end deadline budget (token + policy + provider)', 'P', 'Should', 'S', [5, 5, 5, 8, 8, 2], 'M2', '', 'Per-tool provider timeout and OPA timeout exist; token acquisition has no deadline of its own', 'A slow Entra endpoint can hold a request beyond the tool timeout.'],

  // B. Authentication
  ['AGW-AUTH-001', 'Pin administrator tokens to a home tenant; tenant-scope the admin plane', 'M', 'Must', 'S', [10, 6, 9, 9, 5, 4], 'M1', '', `${SV}Authentication/GatewayAuthenticationHandler.cs grants Administrator for the configured role from any tenant in (active connection tenants ∪ AllowedTenants); ${SV}Endpoints/AdminEndpoints.cs has no tenant filter`, 'If the gateway API app is multi-tenant, a customer tenant admin can assign themselves Gateway.Administrator and administer every tenant. Critical for any multi-tenant deployment.'],
  ['AGW-AUTH-002', 'Encrypt the Data Protection key ring at rest; external key store option', 'M', 'Must', 'M', [10, 4, 8, 8, 7, 3], 'M1', '', `${EP}DependencyInjection.cs PersistKeysToFileSystem(data/keys) with no ProtectKeysWith*; keys share the volume with gateway.db`, 'Approval arguments and Mode A refresh-token caches are only as safe as an unencrypted XML key next to the database. A copied volume or backup exposes them.'],
  ['AGW-AUTH-003', 'MCP Protected Resource Metadata (RFC 9728) and WWW-Authenticate challenges', 'PL', 'Must', 'M', [8, 8, 9, 7, 5, 6], 'M1', '', `FEATURES.md lists it Not implemented; HandleChallengeAsync writes bare "Bearer"; docs/research/MCP_SECURITY.md §3`, 'MCP 2026-07-28 requires PRM for servers that use the OAuth profile. Without it, standards-compliant clients cannot discover Entra and Mode B stays a manual setup.'],
  ['AGW-AUTH-004', 'Continuous Access Evaluation (cp1) and claims-challenge propagation', 'M', 'Should', 'M', [8, 5, 7, 6, 6, 6], 'M2', 'AGW-AUTH-003', `No WithClientCapabilities in ${EP}Security/MsalClientApplicationFactory.cs; Graph 401 mapped to downstream_authentication_failed in GraphMicrosoft365Provider.cs`, 'Without CAE, user disablement or location changes take up to token lifetime to take effect, and claims challenges surface as opaque failures.'],
  ['AGW-AUTH-005', 'Agent key expiry, rotation reminders and optional source-network binding', 'P', 'Must', 'S', [9, 5, 7, 9, 6, 4], 'M1', '', `${EP}Security/AgentKeyService.cs; AgentEntity has KeyRotatedAt but no ExpiresAt or allowed CIDRs`, 'A static non-expiring bearer key unlocks application-permission connections (tenant-wide Sites.Read.All). Expiry limits the damage of a leaked key.'],
  ['AGW-AUTH-006', 'Agent client authentication with private_key_jwt or mTLS', 'M', 'Should', 'L', [9, 4, 7, 6, 5, 7], 'M6', 'AGW-AUTH-005', 'Only bearer keys and Entra user tokens exist', 'Proof-of-possession removes the replayable shared secret for headless agents.'],
  ['AGW-AUTH-007', 'Mode A: per-agent allowed users/groups and assignment-required check', 'M', 'Must', 'S', [9, 5, 7, 9, 4, 4], 'M1', '', `${SV}Endpoints/DelegatedOAuthEndpoints.cs /oauth/delegated/authorize is anonymous and takes agentId; ${EP}Security/DelegatedOAuthService.cs StartAsync checks only agent/connection state`, 'Any user who can consent in the tenant can mint a session for any Mode A agent whose ID they know and pick the most permissive policy.'],
  ['AGW-AUTH-008', 'Bounded, partitioned OBO token cache', 'M', 'Should', 'S', [5, 3, 5, 8, 8, 2], 'M2', '', 'MsalClientApplicationFactory builds one ConfidentialClientApplication per connection with the default unbounded in-memory cache', 'OBO cache entries grow with every distinct user; long-running gateways leak memory.'],
  ['AGW-AUTH-009', 'Credential hot reload (secret/cert rotation without restart)', 'M', 'Should', 'S', [7, 5, 5, 8, 8, 2], 'M2', '', 'MsalClientApplicationFactory caches by connection.Id forever; certificate loaded once', 'Credential rotation currently requires a restart, which discourages rotation.'],
  ['AGW-AUTH-010', 'Secret references to Key Vault and external secret stores', 'PL', 'Should', 'M', [9, 5, 7, 7, 6, 4], 'M7', 'AGW-AUTH-009', 'ROADMAP.md Phase 5; credentials read from IConfiguration Gateway:ConnectionCredentials:{id}', 'Client secrets in environment variables are the weakest supported option.'],
  ['AGW-AUTH-011', 'Consistent sovereign-cloud profile (authority, Graph host, scope prefix)', 'B', 'Should', 'S', [6, 4, 5, 8, 6, 5], 'M2', '', `GraphScopePrefix is hard-coded to https://graph.microsoft.com/ in ${EP}Security/MsalConnectionTokenService.cs and DelegatedOAuthClient.cs, while GraphMicrosoft365Provider.cs allows .us and .cn Graph hosts`, 'A GCC High or 21Vianet connection would request tokens for the wrong audience. Either fix or declare sovereign clouds unsupported.'],
  ['AGW-AUTH-012', 'Local Entra JWT validation (signature, iss, aud, tid, azp, scp, roles)', 'V', 'Done', 'XS', [10, 5, 8, 10, 6, 4], 'Shipped', '', `${EP}Security/EntraTokenValidator.cs; tests/.../EntraTokenValidationTests.cs; docs/LIVE_VALIDATION.md`, 'Keep. Add v1-token diagnostics to the troubleshooter.'],
  ['AGW-AUTH-013', 'Mode B On-Behalf-Of exchange', 'V', 'Done', 'XS', [9, 8, 9, 10, 6, 7], 'Shipped', '', 'MsalConnectionTokenService.cs; OboAndApplicationModeTests.cs; live-validated 2026-12-19', 'Core differentiator; keep.'],
  ['AGW-AUTH-014', 'Mode C application permissions (secret, certificate, assertion file, managed identity)', 'I', 'Done', 'S', [8, 6, 7, 9, 6, 4], 'Shipped', '', 'Live-validated for secret/cert/assertion; managed identity live-unverified (docs/LIVE_VALIDATION.md)', 'Keep; validate managed identity live and prefer certificates/federation over secrets.'],
  ['AGW-AUTH-015', 'Mode A interactive delegated sessions (auth code + PKCE)', 'I', 'Done', 'S', [8, 8, 8, 8, 6, 7], 'Shipped', 'AGW-AUTH-007', 'DelegatedOAuthService.cs; DelegatedOAuthModeATests.cs; live-validated; refresh lock is process-local', 'Keep; close AGW-AUTH-007 and the process-local lock before multi-node.'],
  ['AGW-AUTH-016', 'Microsoft Entra Agent ID identities as agent credentials', 'M', 'Could', 'L', [7, 5, 8, 5, 4, 8], 'M8', 'AGW-AUTH-006', 'docs/research/AUTHENTICATION_MODELS.md §8', 'Aligns agent identity with Microsoft’s own model, but the surface is new; evaluate after core is stable.'],
  ['AGW-AUTH-017', 'Entra sign-in for the admin console (OIDC + PKCE in the browser)', 'M', 'Must', 'M', [8, 8, 8, 7, 4, 4], 'M4', 'AGW-AUTH-001, AGW-SEC-001', 'apps/admin-console/src/components/LoginScreen.tsx asks operators to paste the bootstrap key or a raw Entra access token', 'Pasting bearer tokens is unusable and trains admins in unsafe habits. Shared deployments need a real sign-in.'],
  ['AGW-AUTH-018', 'Live validation of CA/MFA denial, wrong-tenant and guest paths', 'PL', 'Must', 'M', [9, 4, 7, 6, 6, 3], 'M2', '', 'README.md "Not implemented / not claimed"; ROADMAP.md Phase 2 unchecked items', 'Negative identity paths are the ones attackers use; they are unverified against a real tenant.'],
  ['AGW-AUTH-019', 'Guest (B2B) and multi-tenant identity rules documented and tested', 'M', 'Should', 'S', [8, 4, 6, 8, 4, 3], 'M2', 'AGW-AUTH-001', 'No guest-specific tests in tests/M365Gateway.Tests', 'Guest tokens carry the resource tenant tid and a different oid; behaviour must be explicit.'],

  // C. Agents
  ['AGW-AGT-001', 'Agent registry lifecycle (create, disable, enable, revoke, rotate key)', 'V', 'Done', 'XS', [8, 7, 7, 10, 5, 4], 'Shipped', '', `${SV}Endpoints/AdminEndpoints.cs; ${EP}Admin/RegistryService.cs; AdminOnboardingTests.cs`, 'Keep.'],
  ['AGW-AGT-002', 'Record agent last-used time', 'B', 'Should', 'XS', [5, 6, 4, 10, 4, 2], 'M1', '', 'AgentEntity.LastUsedAt is returned by the admin API but never written anywhere in src/', 'The console shows a field that is always empty; stale-agent detection depends on it.'],
  ['AGW-AGT-003', 'Remove or implement the EnhancedAudit flag', 'V', 'Done', 'XS', [3, 2, 2, 10, 2, 1], 'M1', '', 'Removed: migration RemoveAgentEnhancedAudit drops Agents.EnhancedAudit; tests/M365Gateway.Tests/ReadinessAndMigrationTests.cs (upgrade keeps agent rows) and tests/M365Gateway.Tests/AgentEnhancedAuditRemovalTests.cs (legacy field ignored)', 'A visible setting that does nothing misleads administrators. Removed; an older client that still sends enhancedAudit is accepted and the field is ignored (docs/API.md).'],
  ['AGW-AGT-004', 'Agent ownership bound to Entra objects (owner, backup owner)', 'P', 'Should', 'S', [6, 6, 6, 8, 3, 4], 'M6', 'AGW-AUTH-017', 'AgentEntity.Owner is free text', 'Ownership drives approvals routing, reviews and incident contact.'],
  ['AGW-AGT-005', 'Agent quotas (daily and monthly call budgets)', 'M', 'Should', 'S', [6, 6, 6, 8, 7, 5], 'M6', '', `${EP}RateLimiting/InMemoryRateLimiter.cs is per-minute only`, 'Per-minute limits do not stop slow, sustained exfiltration.'],
  ['AGW-AGT-006', 'Agent labels, groups and trust tiers for policy targeting', 'M', 'Could', 'M', [5, 5, 6, 7, 3, 5], 'M8', 'AGW-POL-003', 'Policies attach one-per-agent only', 'Helps at 20+ agents; premature for current scale.'],
  ['AGW-AGT-007', 'Per-client configuration export (Claude Code, Codex, OpenCode, stdio bridge)', 'P', 'Should', 'S', [4, 8, 7, 9, 3, 6], 'M4', '', 'examples/clients/* are static files; console shows the key once', 'Most onboarding friction is copying the right snippet with the right env variable name.'],
  ['AGW-AGT-008', 'Agent onboarding wizard (identity mode, tools, policy, client snippet)', 'M', 'Should', 'M', [5, 8, 7, 7, 3, 6], 'M4', 'AGW-AGT-007', 'apps/admin-console/src/pages/AgentsPage.tsx is a single create dialog', 'Choosing between Modes A/B/C is the hardest decision for new operators.'],
  ['AGW-AGT-009', 'Emergency stop: freeze all agents or force read-only gateway-wide', 'M', 'Must', 'S', [10, 6, 8, 9, 8, 5], 'M1', '', 'Only per-agent disable and per-connection disable exist', 'Incident response needs one action that halts every write (and optionally every call) and is audited.'],
  ['AGW-AGT-010', 'Agent detail page with activity, sessions and effective tools', 'P', 'Should', 'S', [5, 7, 6, 8, 4, 5], 'M4', 'AGW-ADM-007', 'AgentsPage.tsx list + edit dialog; Activity filter by agent', 'Investigation currently spans three pages.'],

  // D. MCP
  ['AGW-MCP-001', 'Stateless Streamable HTTP endpoint via official .NET SDK', 'V', 'Done', 'XS', [6, 8, 9, 10, 7, 5], 'Shipped', '', `${SV}Mcp/McpGatewayEndpoint.cs (Stateless = true); McpProtocolTests.cs (10)`, 'Keep; track SDK releases.'],
  ['AGW-MCP-002', 'Validate Origin on /mcp (DNS-rebinding protection)', 'M', 'Must', 'XS', [7, 3, 6, 10, 4, 2], 'M1', '', `No Origin check in ${SV}; SecurityHeadersMiddleware.cs only sets COOP/CORP; MCP_SECURITY.md §4 says servers MUST validate Origin`, 'Spec MUST. Risk is reduced because agent keys are bearer headers, but a loopback gateway is the classic rebinding target.'],
  ['AGW-MCP-003', 'MCP 2026-07-28 conformance suite (discover, version errors, header mirroring)', 'P', 'Must', 'M', [5, 6, 8, 7, 7, 5], 'M1', '', 'McpProtocolTests.cs covers 10 behaviours with the SDK client; no negative protocol tests', 'Protocol drift between SDK versions breaks every client at once.'],
  ['AGW-MCP-004', 'stdio bridge for stdio-only hosts', 'V', 'Done', 'XS', [6, 7, 6, 10, 5, 5], 'Shipped', '', 'apps/mcp-stdio-bridge/bridge.mjs; stdio-bridge.spec.ts', 'Keep.'],
  ['AGW-MCP-005', 'MCP resources for file and site metadata', 'M', 'Could', 'M', [4, 5, 5, 7, 3, 5], 'M8', '', 'Only tools are exposed', 'Tools already cover the use cases; resources add a second authorization path.'],
  ['AGW-MCP-006', 'MCP prompts (curated, read-only task templates)', 'M', 'Could', 'S', [3, 6, 5, 8, 2, 5], 'M8', '', 'No prompts capability', 'Nice onboarding aid; low security value.'],
  ['AGW-MCP-007', 'Progress notifications for long tool calls', 'M', 'Could', 'S', [2, 5, 4, 7, 4, 3], 'M8', '', 'No progress tokens used', 'Current tools finish in under 30 s.'],
  ['AGW-MCP-008', 'Change notifications when an agent’s visible tool list changes', 'M', 'Could', 'M', [4, 5, 5, 6, 4, 4], 'M8', '', 'Stateless server; no subscriptions/listen', 'Policy edits currently require clients to re-list tools.'],
  ['AGW-MCP-009', 'Structured envelope with safe error codes and provenance', 'V', 'Done', 'XS', [7, 8, 7, 10, 6, 6], 'Shipped', '', 'McpGatewayEndpoint.cs BuildEnvelopeOutputSchema; ToolContracts.cs', 'Keep.'],
  ['AGW-MCP-010', 'Per-agent tool filtering in tools/list', 'V', 'Done', 'XS', [8, 7, 8, 10, 5, 6], 'Shipped', '', 'ToolExecutionPipeline.ListVisibleToolsAsync', 'Keep.'],
  ['AGW-MCP-011', 'Real-client compatibility run in CI', 'P', 'Should', 'S', [3, 6, 6, 7, 6, 4], 'M2', '', 'scripts/verify-clients.mjs runs locally; not in .github/workflows/ci.yml', 'Client regressions are found by users today.'],

  // E. Tools
  ['AGW-TOOL-001', 'Static, reviewed tool catalogue with strict schemas', 'V', 'Done', 'XS', [9, 6, 8, 10, 6, 6], 'Shipped', '', `${EP}Tools/ToolCatalog.cs (11 tools); SchemaValidation.cs; SanitizerAndSchemaTests.cs`, 'Keep the compile-time catalogue: it is a security property, not a limitation.'],
  ['AGW-TOOL-002', 'Per-tool semantic versions that change with contract changes', 'I', 'Should', 'XS', [6, 3, 5, 9, 5, 2], 'M2', '', 'ToolDefinition.Version defaults to "1.0.0" for every tool (ToolContracts.cs)', 'Approval binding includes ToolVersion, which only helps if versions actually change.'],
  ['AGW-TOOL-003', 'Policy argument constraints (recipient domains, site/team allowlists, ranges)', 'M', 'Must', 'M', [10, 7, 8, 7, 4, 8], 'M3', '', 'm365_send_email has no ResourceArgument; policies can only match one string prefix per tool (PolicyModels.cs ResourcePrefixes)', 'Email to arbitrary external recipients is the main exfiltration path; today only a human reviewer stands in the way.'],
  ['AGW-TOOL-004', 'Mark Microsoft 365 content in tool output as untrusted', 'M', 'Should', 'S', [8, 5, 7, 9, 3, 7], 'M2', '', `${EP}Tools/ResponseSanitizer.cs strips secrets/bodies but subjects, names and descriptions are returned unmarked`, 'Subjects and file names are attacker-controlled text that agents read as context.'],
  ['AGW-TOOL-005', 'Per-connection tool readiness preflight (consent and permission check)', 'P', 'Should', 'M', [6, 8, 7, 6, 5, 7], 'M2', '', '/api/admin/connections/{id}/test validates configuration only', 'Operators discover missing consent on the first failed agent call.'],
  ['AGW-TOOL-006', 'Opaque pagination cursors for list tools', 'M', 'Should', 'M', [4, 7, 6, 7, 4, 3], 'M2', '', 'GraphMicrosoft365Provider.cs caps top at 25 and drops @odata.nextLink', 'Agents cannot see past the first 25 results.'],
  ['AGW-TOOL-007', 'Tool deprecation and sunset metadata', 'M', 'Could', 'S', [3, 3, 4, 9, 4, 2], 'M8', 'AGW-TOOL-002', 'None', 'Needed only once tools are replaced.'],
  ['AGW-TOOL-008', 'Recorded-response contract tests for every Graph tool', 'P', 'Should', 'M', [5, 3, 6, 7, 8, 3], 'M2', '', 'Graph adapter exercised live once; offline tests use the mock provider', 'Graph response drift would otherwise surface as Indeterminate writes.'],
  ['AGW-TOOL-009', 'Provider SDK for third-party Microsoft providers', 'M', 'Could', 'XL', [4, 5, 6, 4, 3, 6], 'M8', 'AGW-TOOL-002, AGW-TOOL-008', `${EP}Providers/ProviderRegistry.cs resolves two built-in providers`, 'Opening the catalogue weakens the reviewed-tool guarantee; do it only after contract tests and signing exist.'],
  ['AGW-TOOL-010', 'Generated tool reference docs from the catalogue', 'P', 'Could', 'S', [2, 5, 4, 9, 2, 3], 'M4', '', 'FEATURES.md tool table is hand-maintained', 'Removes drift between code and docs.'],

  // F. Graph
  ['AGW-GRAPH-001', 'Typed Graph SDK adapter for the 11 reviewed tools', 'V', 'Done', 'XS', [7, 8, 8, 10, 6, 5], 'Shipped', '', `${EP}Providers/GraphMicrosoft365Provider.cs; all 11 tools live-exercised (docs/LIVE_VALIDATION.md)`, 'Keep.'],
  ['AGW-GRAPH-002', 'Honour Retry-After; bounded jittered retry for reads only', 'P', 'Should', 'S', [3, 6, 6, 8, 9, 3], 'M2', '', 'MapGraphError maps 429 to "throttled" and discards Retry-After', 'Agents retry blindly; Graph throttling guidance requires honouring Retry-After.'],
  ['AGW-GRAPH-003', 'Pass client-request-id and capture Graph request-id', 'M', 'Should', 'XS', [3, 5, 5, 10, 7, 3], 'M2', '', 'No client-request-id header set; Graph request-id not audited', 'Microsoft support cases need the Graph request-id.'],
  ['AGW-GRAPH-004', 'Microsoft Search API for files across SharePoint and OneDrive', 'M', 'Should', 'M', [5, 9, 8, 7, 5, 6], 'M2', '', 'm365_search_files calls /me/drive/root/search, which searches only the user’s own OneDrive', 'The tool name promises enterprise file search; users will expect SharePoint results.'],
  ['AGW-GRAPH-005', 'Graph JSON batching for multi-item reads', 'M', 'Could', 'M', [2, 4, 4, 6, 6, 3], 'M8', '', 'No $batch use', 'Only valuable once tools fan out.'],
  ['AGW-GRAPH-006', 'People and user lookup tool (User.ReadBasic.All / People.Read)', 'M', 'Should', 'S', [5, 8, 7, 8, 3, 4], 'M2', '', 'No directory lookup tool', 'Agents need recipient resolution before drafting mail or meetings.'],
  ['AGW-GRAPH-007', 'Planner task read tool', 'M', 'Should', 'M', [4, 6, 6, 7, 3, 4], 'M5', '', 'No Planner tool', 'Common agent use case; read-only first.'],
  ['AGW-GRAPH-008', 'Planner task create (approval)', 'M', 'Could', 'M', [5, 5, 5, 7, 3, 4], 'M5', 'AGW-GRAPH-007', 'None', 'Low-risk write; useful after read.'],
  ['AGW-GRAPH-009', 'Group membership read', 'M', 'Could', 'S', [4, 4, 4, 8, 3, 3], 'M5', '', 'None', 'Supporting tool for routing questions.'],
  ['AGW-GRAPH-010', 'Graph error detail mapping with inner error codes', 'P', 'Should', 'S', [4, 6, 5, 8, 5, 3], 'M2', '', 'MapGraphError uses HTTP status only', 'Distinguishes mailbox-not-found from consent problems.'],

  // G. Work IQ
  ['AGW-WIQ-001', 'Work IQ MCP as an upstream provider behind gateway policy (delegated only)', 'PL', 'Should', 'L', [7, 8, 9, 5, 4, 8], 'M5', 'AGW-AUTH-007, AGW-TOOL-003, AGW-WIQ-002', 'docs/research/WORK_IQ_LIMITATIONS.md; no Work IQ code in src/', 'Work IQ is GA and delegated-only; proxying it under gateway policy and approvals is a credible differentiator, but tenant licensing and enablement gate it.'],
  ['AGW-WIQ-002', 'Tenant capability detection (enablement, policy toggle, licence prerequisites)', 'M', 'Should', 'M', [5, 7, 7, 5, 5, 7], 'M5', '', 'WORK_IQ_LIMITATIONS.md §2', 'Prevents opaque 403s; nothing should be advertised to agents until detected.'],
  ['AGW-WIQ-003', 'Pin Work IQ tools to a reviewed allowlist; never auto-expose discovered tools', 'M', 'Should', 'M', [9, 5, 7, 7, 5, 6], 'M5', 'AGW-WIQ-001', 'WORK_IQ_LIMITATIONS.md §7 (tool count differs between Microsoft pages)', 'Upstream tool lists change; each tool needs a reviewed schema hash.'],
  ['AGW-WIQ-004', 'Work IQ retrieve behind a preview flag', 'M', 'Could', 'S', [4, 6, 6, 6, 3, 5], 'M5', 'AGW-FND-008', 'retrieve is Preview per WORK_IQ_LIMITATIONS.md §1', 'Preview terms; opt-in only.'],
  ['AGW-WIQ-005', 'Work IQ usage visibility that links to Microsoft cost tools', 'M', 'Could', 'S', [2, 5, 5, 7, 3, 4], 'M5', 'AGW-WIQ-001', 'LICENSING_AND_COST.md', 'Show gateway-observed counts and link out; never invent prices.'],

  // H. SharePoint / OneDrive
  ['AGW-SPO-001', 'Site discovery and site details', 'V', 'Done', 'XS', [5, 7, 6, 10, 5, 4], 'Shipped', '', 'm365_list_sites, m365_get_site', 'Keep.'],
  ['AGW-SPO-002', 'Drive and file metadata', 'V', 'Done', 'XS', [5, 7, 6, 10, 5, 4], 'Shipped', '', 'm365_list_drives, m365_get_file_metadata', 'Keep.'],
  ['AGW-SPO-003', 'Sites.Selected for application mode', 'M', 'Must', 'M', [10, 5, 8, 6, 4, 7], 'M2', '', 'Application tools require tenant-wide Sites.Read.All / Files.Read.All (ToolCatalog.cs)', 'Tenant-wide app permissions are rarely approvable by security teams; Sites.Selected scopes app access to named sites. Site and drive-item search do not support Sites.Selected, so search tools are hidden on such connections.'],
  ['AGW-SPO-004', 'List and list-item read', 'M', 'Should', 'M', [4, 7, 6, 7, 3, 4], 'M5', '', 'No list tools', 'SharePoint lists hold much of the structured data agents ask about.'],
  ['AGW-SPO-005', 'File text retrieval with size caps and label checks', 'M', 'Should', 'L', [7, 9, 8, 5, 4, 6], 'M5', 'AGW-SPO-007, AGW-TOOL-004', 'Sanitizer strips content keys by design', 'The most requested capability and the riskiest read; needs label awareness and output limits.'],
  ['AGW-SPO-006', 'File create/upload (approval)', 'M', 'Could', 'M', [6, 5, 5, 7, 3, 4], 'M5', 'AGW-TOOL-003', 'None', 'Writes after reads are proven.'],
  ['AGW-SPO-007', 'Sensitivity label awareness for file reads', 'M', 'Should', 'M', [9, 5, 7, 5, 3, 7], 'M5', '', 'No label handling', 'Label-aware denial is an enterprise expectation for content retrieval.'],
  ['AGW-SPO-008', 'Version history read', 'M', 'Could', 'S', [3, 4, 3, 8, 3, 2], 'M8', '', 'None', 'Low demand.'],

  // I. Teams and Outlook
  ['AGW-TMO-001', 'Mail and calendar metadata reads', 'V', 'Done', 'XS', [6, 8, 7, 10, 5, 4], 'Shipped', '', 'm365_list_mail_metadata, m365_get_message_metadata, m365_list_calendar_events', 'Keep.'],
  ['AGW-TMO-002', 'Send email (approval)', 'V', 'Done', 'XS', [7, 8, 7, 10, 5, 5], 'Shipped', 'AGW-TOOL-003', 'm365_send_email; live self-email via approval', 'Keep, but add recipient constraints (AGW-TOOL-003).'],
  ['AGW-TMO-003', 'Create mail draft (reversible alternative to send)', 'M', 'Should', 'S', [7, 8, 7, 8, 4, 6], 'M2', '', 'No draft tool; only send', 'A draft lets the user review in Outlook; safer default for most agent mail tasks.'],
  ['AGW-TMO-004', 'Teams and channel discovery', 'M', 'Should', 'S', [4, 8, 6, 8, 3, 3], 'M2', '', 'm365_post_teams_message needs team_id and channel_id but no tool lists them', 'The only Teams write tool is unusable without out-of-band IDs.'],
  ['AGW-TMO-005', 'Free/busy and meeting time suggestions', 'M', 'Should', 'S', [4, 7, 6, 8, 3, 4], 'M5', '', 'None', 'High-value scheduling read.'],
  ['AGW-TMO-006', 'Meeting creation (approval)', 'M', 'Should', 'M', [6, 7, 6, 7, 3, 4], 'M5', 'AGW-TMO-005, AGW-TOOL-003', 'None', 'Natural next write after email.'],
  ['AGW-TMO-007', 'Mail body retrieval (opt-in, sanitized)', 'M', 'Could', 'M', [8, 7, 6, 6, 3, 4], 'M5', 'AGW-TOOL-004', 'Bodies stripped by ResponseSanitizer.cs ContentKeys', 'High value, high injection risk; keep opt-in per policy.'],
  ['AGW-TMO-008', 'Teams chat message read', 'M', 'Could', 'M', [8, 6, 5, 6, 3, 4], 'M8', 'AGW-TOOL-004', 'None', 'Privacy-heavy; defer.'],
  ['AGW-TMO-009', 'Teams channel post (approval)', 'V', 'Done', 'XS', [6, 6, 6, 10, 5, 4], 'Shipped', 'AGW-TMO-004', 'm365_post_teams_message; one live post', 'Keep.'],

  // J. Policy
  ['AGW-POL-001', 'Deny-by-default built-in evaluator with structural invariants', 'V', 'Done', 'XS', [10, 6, 9, 10, 7, 7], 'Shipped', '', `${EP}Policy/BuiltInPolicyEvaluator.cs; PolicyTests.cs; 27 shared parity cases`, 'Keep as the reference engine.'],
  ['AGW-POL-002', 'OPA/Rego decision point with fail-closed parity', 'V', 'Done', 'XS', [7, 4, 6, 10, 5, 5], 'Shipped', '', 'OpaPolicyEvaluator.cs; policies/rego/gateway.rego; OpaPolicyTests.cs', 'Keep but freeze: parity maintenance doubles the cost of every policy feature.'],
  ['AGW-POL-003', 'Policy rules that require approval (reads, users, resources)', 'B', 'Should', 'M', [8, 6, 7, 7, 4, 6], 'M3', '', 'PolicyOutcome.RequireApproval exists in PolicyModels.cs but no evaluator produces it; rules are Allow/Deny only', 'Approval is fixed per tool; admins cannot require review for, say, mail reads of a VIP mailbox.'],
  ['AGW-POL-004', 'Two-person review for policy changes', 'M', 'Should', 'M', [8, 4, 6, 7, 4, 5], 'M3', 'AGW-SEC-001', 'Policy update by any administrator takes effect immediately', 'A single compromised admin can widen every agent’s access.'],
  ['AGW-POL-005', 'Saved policy test scenarios run on every save', 'P', 'Should', 'M', [8, 6, 7, 8, 6, 7], 'M3', '', 'PolicySimulationService.cs simulates one ad-hoc request', 'Regression tests for policy are what makes non-experts safe editing it.'],
  ['AGW-POL-006', 'Policy version diff view', 'M', 'Should', 'S', [6, 7, 5, 9, 3, 4], 'M3', '', 'History tab lists versions without a diff', 'Reviewers cannot see what changed.'],
  ['AGW-POL-007', 'Tool-level kill switch across all policies', 'M', 'Must', 'S', [9, 5, 7, 9, 7, 4], 'M1', 'AGW-AGT-009', 'Disabling a tool requires editing every policy', 'Needed when a tool or Graph API is found faulty.'],
  ['AGW-POL-008', 'Entra group targeting in policy rules', 'M', 'Should', 'M', [7, 6, 7, 6, 3, 5], 'M3', '', 'PolicyRule.Users matches object IDs only', 'Per-user lists do not scale; groups are how tenants manage access.'],
  ['AGW-POL-009', 'Decision explanations (matched rule, unmet conditions)', 'P', 'Should', 'S', [5, 7, 6, 8, 4, 6], 'M3', '', 'Reason code and matched rule are returned; unmet conditions are not', 'Shortens policy troubleshooting.'],
  ['AGW-POL-010', 'Parse-once policy cache keyed by policy version', 'M', 'Could', 'XS', [2, 2, 3, 10, 5, 1], 'M3', '', 'PolicyJson.Deserialize runs on every tools/list and tools/call', 'Cheap latency win.'],
  ['AGW-POL-011', 'Policy time windows, tenants, users, resource prefixes', 'V', 'Done', 'XS', [7, 5, 6, 10, 5, 5], 'Shipped', '', 'PolicyModels.cs PolicyRule', 'Keep.'],
  ['AGW-POL-012', 'Versioned policies with immutable history', 'V', 'Done', 'XS', [7, 5, 6, 10, 6, 4], 'Shipped', '', 'PolicyRevisionEntity; E2E saves v2', 'Keep.'],

  // K. Approvals
  ['AGW-APR-001', 'Exact-binding, single-use, encrypted approvals', 'V', 'Done', 'XS', [10, 7, 9, 10, 8, 9], 'Shipped', '', `${EP}Approvals/ApprovalService.cs; AuditAndApprovalUnitTests.cs; McpProtocolTests.cs`, 'Keep; this is the strongest part of the product.'],
  ['AGW-APR-002', 'Block self-approval (approver must differ from requesting user)', 'M', 'Must', 'XS', [9, 4, 7, 10, 4, 5], 'M1', '', 'ApprovalService.ApproveAsync never compares adminId with ApprovalEntity.UserObjectId', 'An Entra admin who is also the OBO/Mode A user can approve their own agent’s write.'],
  ['AGW-APR-003', 'Cap pending approvals per agent and per user', 'M', 'Must', 'XS', [8, 4, 6, 10, 7, 3], 'M1', '', 'CreatePendingAsync has no count check; only the write rate limit applies', 'An agent can fill the queue with near-identical requests (approval fatigue).'],
  ['AGW-APR-004', 'Approval notifications (email, Teams webhook, generic webhook)', 'M', 'Should', 'M', [4, 8, 7, 7, 5, 5], 'M6', 'AGW-SEC-001', 'Approvers must poll the console', 'Pending approvals expire unseen; TTL default is 15 minutes.'],
  ['AGW-APR-005', 'Requester self-confirmation path for low-risk delegated writes', 'M', 'Should', 'M', [6, 9, 8, 6, 4, 8], 'M6', 'AGW-AUTH-017, AGW-APR-002', 'Every write needs a gateway administrator (ApprovalService.cs)', 'A user drafting their own email should not need an admin. Confirmation must be authenticated by Entra in the gateway UI, never by the agent client.'],
  ['AGW-APR-006', 'Rich approval preview (rendered email, external-recipient warning, diff)', 'P', 'Should', 'S', [8, 8, 6, 8, 3, 6], 'M4', '', 'ApprovalsPage.tsx shows decrypted canonical arguments', 'Reviewers approve what they understand; raw JSON hides external recipients.'],
  ['AGW-APR-007', 'Approval delegation and escalation', 'M', 'Could', 'M', [4, 5, 5, 7, 4, 4], 'M6', 'AGW-APR-004', 'None', 'Useful for larger teams.'],
  ['AGW-APR-008', 'Two-approver rule for high-risk tools', 'M', 'Could', 'M', [8, 4, 5, 7, 3, 5], 'M6', 'AGW-SEC-001', 'Single decision only', 'High-assurance tenants ask for it; most do not need it.'],
  ['AGW-APR-009', 'Indeterminate-write reconciliation workflow', 'P', 'Should', 'S', [6, 6, 6, 8, 8, 5], 'M6', '', 'ApprovalStatus.Indeterminate exists; no operator action to record the verified outcome', 'Operators need a place to close the loop on uncertain writes.'],
  ['AGW-APR-010', 'Approvals through Teams Adaptive Cards', 'M', 'Could', 'L', [5, 7, 7, 4, 4, 7], 'M8', 'AGW-APR-004, AGW-AUTH-017', 'None', 'Needs a bot registration and Entra SSO in Teams; worth it after web approvals mature.'],

  // L. Security
  ['AGW-SEC-001', 'Admin RBAC: Administrator, Approver, Auditor, Operator', 'M', 'Must', 'M', [10, 6, 8, 7, 4, 6], 'M1', 'AGW-AUTH-001', `Program.cs defines one AdminOnly policy; GatewayRoles has Agent and Administrator only`, 'Approvers should not edit policy; auditors should not approve. Separation of duties is a baseline enterprise expectation.'],
  ['AGW-SEC-002', 'Bootstrap key retirement once an Entra admin exists', 'P', 'Must', 'S', [9, 4, 7, 9, 4, 3], 'M1', 'AGW-AUTH-001', `${EP}Security/BootstrapAdminProvider.cs requires AllowBootstrapKey=true in Production but never auto-disables`, 'A shared static admin key is the most valuable secret in the system.'],
  ['AGW-SEC-003', 'Response sanitization and size caps', 'V', 'Done', 'XS', [8, 5, 6, 10, 6, 5], 'Shipped', '', 'ResponseSanitizer.cs; SanitizerAndSchemaTests.cs', 'Keep.'],
  ['AGW-SEC-004', 'Outbound host allowlist and no-redirect Graph client', 'V', 'Done', 'XS', [8, 3, 5, 10, 5, 3], 'Shipped', '', 'GraphMicrosoft365Provider.cs AllowedGraphHosts, AllowAutoRedirect=false', 'Keep.'],
  ['AGW-SEC-005', 'Secret scanning in CI (gitleaks or equivalent)', 'P', 'Should', 'XS', [7, 2, 5, 10, 3, 2], 'M1', '', 'scripts/verify-hygiene.mjs has custom checks; no dedicated scanner in workflows', 'Cheap, standard control.'],
  ['AGW-SEC-006', 'Signed container images with provenance attestations', 'PL', 'Should', 'M', [7, 3, 6, 7, 4, 4], 'M9', 'AGW-OSS-001', 'ROADMAP.md Phase 5 (signed images open)', 'Required by many enterprise intake processes.'],
  ['AGW-SEC-007', 'Publish SBOM with releases', 'I', 'Should', 'S', [5, 3, 5, 9, 3, 3], 'M9', 'AGW-OSS-001', 'scripts/verify-sbom.mjs generates a local CycloneDX 1.5 file', 'Generation exists; publication does not.'],
  ['AGW-SEC-008', 'Independent penetration test and threat-model review', 'PL', 'Must', 'L', [10, 3, 7, 6, 4, 4], 'M9', '', 'ROADMAP.md Phase 6', 'Release gate for 1.0.'],
  ['AGW-SEC-009', 'Security alerting (auth-failure spikes, denial spikes, approval anomalies)', 'M', 'Should', 'M', [8, 5, 6, 7, 6, 5], 'M7', 'AGW-OBS-003', 'Metrics exist in GatewayTelemetry.cs; no alert rules', 'Detection matters as much as prevention.'],
  ['AGW-SEC-010', 'Prompt-injection test corpus for tool outputs', 'P', 'Should', 'S', [8, 4, 6, 8, 3, 6], 'M2', 'AGW-TOOL-004', 'No injection fixtures in tests/', 'Demonstrates the gateway’s claims about agent-facing data.'],
  ['AGW-SEC-011', 'PII minimisation and retention for audit identity fields', 'M', 'Should', 'M', [7, 3, 6, 7, 4, 4], 'M7', 'AGW-OBS-004', 'Audit stores UPN-derived identifiers and oid indefinitely', 'GDPR-style deletion and retention questions will come from every enterprise.'],
  ['AGW-SEC-012', 'Pre-authentication request limiting per client IP', 'P', 'Should', 'S', [7, 3, 5, 8, 7, 2], 'M1', '', 'Kestrel 256 KB body limit; AuthenticationFailureAuditLimiter limits audit writes, not requests', 'Invalid-token floods still cost a DB query and a JWT parse each.'],

  // M. Observability
  ['AGW-OBS-001', 'Hash-chained append-only audit with verify endpoint', 'V', 'Done', 'XS', [9, 6, 8, 10, 6, 7], 'Shipped', '', `${EP}Audit/AuditService.cs; /api/admin/audit/verify`, 'Keep.'],
  ['AGW-OBS-002', 'Scalable audit chain (checkpoints, signed anchors, incremental verify)', 'M', 'Should', 'M', [7, 3, 6, 6, 8, 6], 'M7', '', 'VerifyChainAsync scans every event; every append takes one global semaphore (AuditChainGate)', 'Verification time and append contention grow with history.'],
  ['AGW-OBS-003', 'Stream audit events to SIEM (OTLP logs, syslog, Sentinel)', 'PL', 'Should', 'M', [8, 6, 7, 7, 6, 5], 'M7', '', 'Only bounded JSON export of 5,000 newest events (/api/admin/audit/export)', 'An external copy is the real defence against chain rewrite by a DB owner.'],
  ['AGW-OBS-004', 'Audit retention, archival and pruning with chain continuity', 'M', 'Should', 'S', [6, 3, 5, 7, 7, 3], 'M7', 'AGW-OBS-002', 'No retention setting', 'SQLite growth is unbounded.'],
  ['AGW-OBS-005', 'OpenTelemetry spans for policy, token, approval and provider stages', 'P', 'Should', 'S', [4, 5, 6, 9, 7, 4], 'M2', '', 'One tool.invocation activity in ToolExecutionPipeline.cs', 'Gateway overhead cannot be separated from Graph latency today.'],
  ['AGW-OBS-006', 'Dashboard and alert bundle (Grafana JSON, Azure Monitor workbook)', 'M', 'Could', 'M', [4, 5, 5, 7, 6, 4], 'M7', 'AGW-OBS-005', 'None', 'Operators otherwise build their own.'],
  ['AGW-OBS-007', 'Streaming NDJSON audit export with cursor', 'I', 'Should', 'S', [5, 5, 5, 9, 5, 3], 'M3', '', 'Export capped at 5,000 rows', 'Investigations need full ranges.'],

  // N. Admin console
  ['AGW-ADM-001', 'Ten-view Fluent admin console', 'V', 'Done', 'XS', [5, 8, 8, 10, 4, 7], 'Shipped', '', 'apps/admin-console/src/pages/*; 25 Vitest + 13 Playwright', 'Keep; restructure per UX docs.'],
  ['AGW-ADM-002', 'Policy Studio structured rule builder with JSON as advanced mode', 'M', 'Should', 'L', [7, 9, 8, 6, 3, 8], 'M4', 'AGW-POL-005, AGW-POL-006', 'PoliciesPage.tsx edits a raw JSON textarea', 'Raw JSON is the main barrier for administrators who are not developers.'],
  ['AGW-ADM-003', 'Connection setup wizard with consent checklist and live test', 'P', 'Should', 'M', [6, 9, 7, 6, 5, 7], 'M4', 'AGW-TOOL-005', 'ConnectionsPage.tsx create dialog; test validates configuration only', 'Connection setup is where most first-run failures happen.'],
  ['AGW-ADM-004', 'Authentication troubleshooter (decoded claims, aud/scp/roles checks, no secrets)', 'M', 'Should', 'M', [6, 9, 8, 7, 4, 8], 'M4', '', 'DiagnosticsPage.tsx shows settings and a validation matrix', 'Token audience and scope mistakes are the most common Entra support issue.'],
  ['AGW-ADM-005', 'Effective-access view per agent (tools × mode × consent × policy)', 'M', 'Should', 'M', [7, 8, 8, 7, 3, 8], 'M4', 'AGW-TOOL-005', 'Not present', 'Answers "what can this agent actually do?" in one place; precursor to the permission graph.'],
  ['AGW-ADM-006', 'Tenant view (connections, agents and sessions per tenant)', 'M', 'Could', 'S', [5, 5, 5, 8, 3, 4], 'M4', 'AGW-AUTH-001', 'No tenant page', 'Useful once more than one tenant is connected.'],
  ['AGW-ADM-007', 'Entity search in the command palette', 'P', 'Could', 'S', [2, 6, 4, 8, 2, 4], 'M4', '', 'CommandPalette.tsx navigates to pages only', 'Quality-of-life.'],
  ['AGW-ADM-008', 'Editable runtime settings in the console', 'M', 'Wont', 'M', [3, 5, 3, 6, 3, 2], 'Never', '', 'SettingsPage.tsx is read-only', 'Configuration-as-code is safer and auditable through deployment tooling; keep Settings read-only.'],

  // O. UX
  ['AGW-UX-001', 'Move styling to Fluent tokens and makeStyles; remove hard-coded colours', 'I', 'Should', 'L', [3, 6, 6, 6, 4, 5], 'M4', '', 'apps/admin-console/src/styles.css is 3,169 lines with literal hex colours (#0f6cbd ×6, #b10e1c ×6); about 11 makeStyles/tokens uses against 652 className uses', 'Hard-coded colours break theme switching and high contrast and make the UI drift from Fluent 2.'],
  ['AGW-UX-002', 'Windows high contrast / forced-colors support', 'M', 'Must', 'M', [3, 6, 6, 7, 3, 4], 'M4', 'AGW-UX-001', 'No forced-colors media queries or high-contrast theme in src/', 'Accessibility requirement for Microsoft-ecosystem customers.'],
  ['AGW-UX-003', 'Fluent Table/DataGrid with sorting, sizing and keyboard navigation', 'P', 'Should', 'M', [2, 7, 5, 7, 3, 4], 'M4', '', '10 raw <table> elements; no DataGrid', 'Lists are the primary surface of an admin console.'],
  ['AGW-UX-004', 'Fix shell layout: full-height navigation rail', 'B', 'Should', 'XS', [1, 5, 3, 10, 2, 2], 'M1', '', 'docs/screenshots/01-overview-light.png and 04-policy-studio-light.png show the rail ending mid-page', 'Visible defect on every long page.'],
  ['AGW-UX-005', 'Action-first Overview (needs attention, posture, recent failures)', 'I', 'Should', 'M', [4, 8, 6, 8, 3, 6], 'M4', '', 'OverviewPage.tsx shows six equal KPI cards and a cost panel that reports "not metered"', 'The first screen should say what needs action, not restate counters.'],
  ['AGW-UX-006', 'One provenance-badge pattern instead of repeated disclaimers', 'I', 'Should', 'S', [3, 7, 5, 9, 2, 4], 'M4', '', 'Overview repeats synthetic/not-metered disclaimers in four places', 'Repetition trains users to ignore the one warning that matters.'],
  ['AGW-UX-007', 'Loading, empty and error state system (skeletons, retry)', 'P', 'Should', 'S', [2, 6, 4, 9, 4, 3], 'M4', '', '4 Spinner uses, no Skeleton', 'Consistency and perceived performance.'],
  ['AGW-UX-008', 'Manual screen-reader and keyboard audit (NVDA, JAWS, VoiceOver)', 'PL', 'Must', 'M', [2, 6, 6, 8, 3, 3], 'M9', '', 'Only automated axe checks on 6 surfaces', 'Automated checks catch roughly a third of issues.'],
  ['AGW-UX-009', 'Reduced-motion coverage', 'P', 'Could', 'XS', [1, 3, 2, 10, 2, 1], 'M4', '', 'One prefers-reduced-motion rule in styles.css', 'Cheap.'],
  ['AGW-UX-010', 'Localization readiness (string extraction)', 'M', 'Could', 'L', [1, 4, 4, 6, 2, 3], 'M9', '', 'Strings inline in components', 'Matters for broad adoption, not for MVP.'],

  // P. Operations
  ['AGW-OPS-001', 'Container build and smoke test executed in CI', 'P', 'Must', 'S', [6, 5, 7, 8, 8, 2], 'M1', '', '.github/workflows/ci.yml has a no-push image build job; no run/smoke step; README says containers were never run', 'Deployment assets that were never executed should not be offered to users.'],
  ['AGW-OPS-002', 'Helm install test on kind in CI', 'P', 'Should', 'M', [5, 4, 6, 7, 7, 2], 'M7', 'AGW-OPS-001', 'Helm chart linted/rendered offline only', 'Same reasoning for Kubernetes.'],
  ['AGW-OPS-003', 'PostgreSQL persistence', 'PL', 'Should', 'L', [5, 5, 7, 6, 8, 3], 'M7', '', 'ADR 0006 SQLite single node; ROADMAP Phase 4', 'Required for HA and for organisations that will not run SQLite in production.'],
  ['AGW-OPS-004', 'Distributed rate limits and Mode A refresh lock', 'PL', 'Should', 'M', [6, 3, 5, 6, 8, 2], 'M7', 'AGW-OPS-003', 'InMemoryRateLimiter.cs; DelegatedSessionRefreshLock.cs are process-local', 'Prerequisite for more than one replica.'],
  ['AGW-OPS-005', 'Multi-replica high availability', 'PL', 'Could', 'L', [4, 4, 5, 5, 9, 3], 'M9', 'AGW-OPS-003, AGW-OPS-004', 'Helm schema rejects replicas > 1', 'Most self-hosted users accept a single node with fast restart; do not let HA delay security work.'],
  ['AGW-OPS-006', 'Reverse-proxy and TLS reference configs', 'P', 'Should', 'S', [6, 6, 5, 9, 5, 2], 'M7', '', 'DEPLOYMENT.md covers trusted proxies; no proxy configs', 'Most deployments fail at TLS and forwarded headers.'],
  ['AGW-OPS-007', 'Azure reference deployment (Container Apps, managed identity, Key Vault)', 'M', 'Should', 'M', [7, 7, 7, 6, 6, 5], 'M7', 'AGW-AUTH-010', 'None', 'The Microsoft-centric audience will deploy on Azure first.'],
  ['AGW-OPS-008', 'Kubernetes egress NetworkPolicy to Entra, Graph and OPA only', 'P', 'Could', 'S', [7, 2, 4, 8, 4, 3], 'M7', '', 'deploy/helm/.../networkpolicy.yaml defines ingress only', 'Defence in depth against SSRF and exfiltration from a compromised pod.'],

  // Q. Performance
  ['AGW-PERF-001', 'Load and soak test harness with published SLOs', 'M', 'Should', 'M', [3, 4, 6, 7, 9, 3], 'M7', '', 'No load tests; ARCHITECTURE.md "no load/concurrency benchmark"', 'All performance claims are currently unverified.'],
  ['AGW-PERF-002', 'Remove global audit semaphore from the hot path', 'M', 'Should', 'M', [4, 4, 5, 6, 8, 2], 'M7', 'AGW-OBS-002', 'AuditService.AppendAsync takes AuditChainGate for every event, including auth failures', 'Serialises all tool calls on one lock.'],
  ['AGW-PERF-003', 'Cache agent/connection/policy lookups with version invalidation', 'M', 'Could', 'S', [3, 3, 4, 8, 6, 1], 'M7', '', 'Three DB reads per tools/call and per authentication', 'Small win; measure first.'],
  ['AGW-PERF-004', 'Per-agent in-flight concurrency limit', 'M', 'Should', 'S', [6, 3, 5, 8, 8, 2], 'M2', '', 'Only per-minute counting', 'Bursty agents can exhaust Graph throttling budgets for everyone.'],
  ['AGW-PERF-005', 'Per-connection circuit breaker during Graph outages', 'M', 'Could', 'S', [2, 4, 4, 8, 7, 2], 'M7', '', 'None', 'Fail fast instead of piling timeouts.'],
  ['AGW-PERF-006', 'SocketsHttpHandler with pooled connection lifetime for Graph', 'P', 'Could', 'XS', [2, 2, 3, 10, 6, 1], 'M2', '', 'Static HttpClient over HttpClientHandler in GraphMicrosoft365Provider.cs', 'Long-lived static handlers ignore DNS changes.'],

  // R. DX
  ['AGW-DX-001', 'One-command demo (compose up with mock provider)', 'P', 'Should', 'S', [2, 8, 7, 8, 3, 5], 'M2', 'AGW-OPS-001', 'Quick start needs .NET, Node, pnpm and OPA', 'First-run time decides adoption.'],
  ['AGW-DX-002', 'OpenAPI document for the admin API', 'M', 'Should', 'S', [3, 6, 5, 9, 3, 3], 'M3', '', 'docs/API.md is hand-written', 'Enables generated clients and automation.'],
  ['AGW-DX-003', 'CLI for agents, keys, policy tests and client configs', 'M', 'Could', 'M', [3, 6, 5, 7, 3, 5], 'M8', 'AGW-DX-002', 'None', 'Automation-friendly; after OpenAPI.'],
  ['AGW-DX-004', 'Mock provider fault injection (403, 404, 429, timeout, indeterminate)', 'P', 'Should', 'S', [4, 6, 5, 9, 6, 4], 'M2', '', 'MockMicrosoft365Provider.cs returns success fixtures', 'Lets client developers test error handling without a tenant.'],
  ['AGW-DX-005', 'Troubleshooting guide indexed by error code', 'P', 'Should', 'S', [3, 7, 5, 9, 4, 3], 'M2', 'AGW-FND-009', 'Guidance scattered across AUTHENTICATION.md and OPERATIONS.md', 'Pairs with the error catalogue.'],
  ['AGW-DX-006', 'Dev container', 'M', 'Could', 'S', [1, 5, 3, 9, 2, 2], 'M8', '', 'None', 'Convenience.'],

  // S. OSS
  ['AGW-OSS-001', 'Release automation (tags, notes, artifacts)', 'M', 'Should', 'S', [4, 5, 6, 9, 5, 2], 'M2', '', 'No release workflow in .github/workflows', 'Prerequisite for signed artifacts and SBOM publication.'],
  ['AGW-OSS-002', 'Versioning and compatibility policy for tool contracts and admin API', 'M', 'Should', 'S', [4, 5, 6, 9, 5, 3], 'M2', 'AGW-TOOL-002', 'None', 'Agents depend on tool schemas; breaking them silently breaks automations.'],
  ['AGW-OSS-003', 'Issue and pull-request templates', 'M', 'Should', 'XS', [2, 3, 4, 10, 2, 1], 'M1', '', '.github contains only dependabot.yml and workflows', 'Standard contributor hygiene.'],
  ['AGW-OSS-004', 'Documentation consolidation and single status source', 'I', 'Should', 'M', [3, 6, 6, 7, 3, 3], 'M3', '', 'Status claims repeated across README.md, FEATURES.md, QUALITY_SCORECARD.md, GATES.md, ROADMAP.md, docs/architecture/FEATURE_INVENTORY.md', 'Every change edits five files; drift is inevitable.'],
  ['AGW-OSS-005', 'Consolidate verification scripts and regex-based doc checks', 'I', 'Could', 'M', [2, 2, 4, 7, 4, 1], 'M3', 'AGW-OSS-004', 'scripts/verify-docs.mjs and verify-scorecard.mjs assert exact phrases such as "90 passed"', 'Phrase-matching checks make honest edits expensive.'],
  ['AGW-OSS-006', '"Adding a tool" contributor checklist', 'M', 'Should', 'S', [6, 4, 5, 9, 3, 3], 'M2', '', 'CONTRIBUTING.md has no tool-review checklist', 'Tool review is the core security process of the project.'],

  // T. Innovation
  ['AGW-INNO-001', 'Interactive permission graph (agent → tool → permission → consent → policy)', 'M', 'Could', 'L', [6, 7, 7, 5, 3, 9], 'M8', 'AGW-ADM-005', 'Not present', 'Strong differentiator; build the tabular effective-access view first.'],
  ['AGW-INNO-002', 'Policy impact analysis ("what changes if I save this")', 'P', 'Should', 'M', [7, 7, 7, 7, 4, 8], 'M3', 'AGW-POL-005', 'Simulation runs one request at a time', 'Replays recent audited requests against the draft policy.'],
  ['AGW-INNO-003', 'Least-privilege recommendations from audit history', 'M', 'Could', 'M', [7, 6, 7, 6, 3, 8], 'M8', 'AGW-INNO-002', 'None', 'Deterministic (unused tools/scopes), no LLM.'],
  ['AGW-INNO-004', 'Tenant capability discovery report', 'M', 'Should', 'M', [6, 7, 7, 5, 4, 8], 'M5', 'AGW-TOOL-005, AGW-WIQ-002', 'None', 'Shows consent, licences and Work IQ enablement before agents fail.'],
  ['AGW-INNO-005', 'MCP compatibility self-test report', 'P', 'Could', 'S', [2, 5, 5, 8, 4, 6], 'M8', 'AGW-MCP-003', 'scripts/verify-clients.mjs', 'Useful for client authors.'],
  ['AGW-INNO-006', 'Per-correlation activity timeline (request → policy → approval → Graph)', 'P', 'Could', 'S', [4, 6, 5, 8, 4, 6], 'M8', '', 'Activity drawer shows single events', 'Replay of what happened, not re-execution.'],
  ['AGW-INNO-007', 'Security posture report (Zero Trust checklist from configuration)', 'P', 'Could', 'M', [6, 6, 6, 7, 3, 6], 'M8', 'AGW-FND-001', 'SecurityPage.tsx findings are deterministic checks', 'Extend existing findings rather than build a new product.'],
  ['AGW-INNO-008', 'Behavioural anomaly detection for agents', 'M', 'Wont', 'L', [6, 4, 5, 4, 3, 6], 'Never', '', 'None', 'Low data volume and high false positives; Defender and Sentinel do this better from exported audit.'],
  ['AGW-INNO-009', 'LLM-generated policy recommendations', 'M', 'Wont', 'M', [2, 5, 4, 6, 2, 5], 'Never', '', 'None', 'A security control plane should not take policy advice from a model; deterministic recommendations (AGW-INNO-003) cover the need.'],
  ['AGW-INNO-010', 'Agent cost attribution in currency', 'M', 'Wont', 'M', [1, 4, 3, 3, 2, 3], 'Never', '', 'Console already states Microsoft billing is not metered', 'The gateway has no access to Microsoft billing data; any currency figure would be invented.'],

  // Won't-have items
  ['AGW-WONT-001', 'Raw or unrestricted Microsoft Graph proxy tool', 'M', 'Wont', 'S', [1, 6, 3, 9, 2, 1], 'Never', '', 'ARCHITECTURE.md design goal 1; ROADMAP non-goals', 'Defeats reviewed contracts, least privilege and approval binding.'],
  ['AGW-WONT-002', 'Aggregating arbitrary third-party MCP servers', 'M', 'Wont', 'L', [2, 6, 3, 6, 3, 2], 'Never', '', 'docs/research/EXISTING_SOLUTIONS.md lists mature aggregators (ContextForge, Docker MCP Gateway, Agent Router)', 'Generic MCP gateways exist; the project wins by being the best Microsoft 365 tool plane.'],
  ['AGW-WONT-003', 'Application-only Work IQ or application-only mail send', 'M', 'Wont', 'S', [1, 4, 2, 2, 2, 1], 'Never', '', 'WORK_IQ_LIMITATIONS.md §3.1; ToolCatalog.cs send tools are delegated-only', 'Unsupported or unacceptable identity model.'],
  ['AGW-WONT-004', 'Graph change notifications and delta sync', 'M', 'Wont', 'L', [3, 4, 3, 5, 3, 3], 'Never', '', 'None', 'Needs a public webhook endpoint and subscription lifecycle; turns the gateway into a sync engine.'],
  ['AGW-WONT-005', 'File delete and sharing-link creation tools', 'M', 'Wont', 'M', [1, 5, 3, 7, 2, 2], 'Never', '', 'None', 'Destructive or exfiltration-prone; revisit only with argument constraints and two-approver rules in production use.'],
  ['AGW-WONT-006', 'Agent orchestration, planning or memory features', 'M', 'Wont', 'XL', [1, 4, 2, 4, 2, 2], 'Never', '', 'None', 'Out of scope; Microsoft Agent Framework and the clients own orchestration.'],
  ['AGW-WONT-007', 'Full A2A protocol server', 'M', 'Wont', 'L', [3, 4, 4, 4, 3, 4], 'Never', '', 'MCP_SECURITY.md; Work IQ A2A exists upstream', 'No client demand evidenced; MCP covers tool access.'],
  ['AGW-WONT-008', 'Admin-authored arbitrary Rego and OPA bundle management', 'M', 'Wont', 'L', [3, 4, 4, 5, 3, 4], 'Never', '', 'FEATURES.md: Not implemented', 'Moves the trust boundary into user-supplied code; structured rules plus tests cover the need.'],
  ['AGW-WONT-009', 'MCP elicitation as a substitute for human approval', 'M', 'Wont', 'S', [1, 6, 3, 8, 2, 2], 'Never', '', 'docs/research/MCP_SECURITY.md (client-side features)', 'The agent host controls elicitation and can auto-accept it; it is not an authenticated human decision.'],
  ['AGW-WONT-010', 'Reimplementing Entra features (own user directory, own MFA, own consent)', 'M', 'Wont', 'XL', [1, 3, 2, 2, 2, 1], 'Never', '', 'None', 'Duplicates Microsoft’s controls and weakens them.'],
];
