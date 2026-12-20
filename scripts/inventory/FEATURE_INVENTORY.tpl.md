# Feature inventory

**Date:** 2026-12-19 · **Baseline:** `main` at `aa1a6dc` (`0.1.0-alpha`) · **Items:** {{ITEM_COUNT}}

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

{{INVENTORY_SUMMARY}}

## Inventory by domain
{{DOMAIN_TABLES}}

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
