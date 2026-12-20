# Implementation status

> **Read first:** "Implemented" in this file means the code, a test or a commit for the behaviour exists and was read in this pass. It does **not** mean live-verified. Nothing here was checked against a live Microsoft 365 tenant, a live Entra sign-in or a deployed environment. The inventory codes (V, I, P, B, PL, M) are shown for comparison only.

This document covers every feature ID in `docs/audit-2026-12:docs/product/FEATURE_INVENTORY.md` that is not marked `Done`. The inventory lists 197 features; 27 are `Done` and are excluded, so 170 are assessed here. Statuses were checked against source files, tests and commits on the branch, not against CHANGELOG.md or the inventory text.

Status meanings: **Implemented** means the behaviour exists with offline evidence (a file, a test or a commit). **Partial** means some of it exists and the missing part is named. **Not implemented** means no code was found, or the item is explicitly out of scope (Won't). An open defect is recorded as Partial.

## Counts

| Status | Count |
|---|---|
| Implemented | 58 |
| Partial | 50 |
| Not implemented | 62 |
| **Assessed (not Done)** | **170** |
| Done in inventory (excluded) | 27 |
| Total features in inventory | 197 |

Of the 170 assessed items, 92 have an inventory code that does not match the code found in this pass. The inventory is out of date for those rows. Partial items with an open defect: 2.

| Domain | Implemented | Partial | Not implemented | Total |
|---|---|---|---|---|
| Foundation (FND) | 3 | 5 | 0 | 8 |
| Authentication and identity (AUTH) | 1 | 6 | 8 | 15 |
| Agents (AGT) | 5 | 3 | 1 | 9 |
| MCP protocol (MCP) | 1 | 2 | 4 | 7 |
| Tool contracts (TOOL) | 4 | 4 | 1 | 9 |
| Microsoft Graph (GRAPH) | 7 | 0 | 2 | 9 |
| Work IQ (WIQ) | 1 | 2 | 2 | 5 |
| SharePoint and OneDrive (SPO) | 4 | 1 | 1 | 6 |
| Mail, calendar and Teams (TMO) | 4 | 0 | 2 | 6 |
| Policy (POL) | 5 | 1 | 2 | 8 |
| Approvals (APR) | 4 | 3 | 2 | 9 |
| Security (SEC) | 5 | 4 | 1 | 10 |
| Observability and audit (OBS) | 2 | 4 | 0 | 6 |
| Admin console (ADM) | 1 | 2 | 4 | 7 |
| Console UX and accessibility (UX) | 0 | 7 | 3 | 10 |
| Operations and deployment (OPS) | 5 | 0 | 3 | 8 |
| Performance (PERF) | 2 | 1 | 3 | 6 |
| Developer experience (DX) | 1 | 1 | 4 | 6 |
| Open source and process (OSS) | 2 | 2 | 2 | 6 |
| Innovation features (INNO) | 1 | 2 | 7 | 10 |
| Explicitly not planned (WONT) | 0 | 0 | 10 | 10 |
| **All** | **58** | **50** | **62** | **170** |

## Items

Columns: the inventory code is as the inventory states it (V, I, P, B, PL, M). Evidence names a file, test or commit that was read. Missing or blocker says what is absent and what stops it.

### Foundation (FND)

| ID | Feature | Inventory code | Status | Evidence | Missing or blocker |
|---|---|---|---|---|---|
| AGW-FND-001 | Fail-fast production configuration validator | P | Partial | src/M365Gateway.Infrastructure/Configuration/GatewayConfigurationValidator.cs refuses a non-HTTPS PublicBaseUrl in Production and unsafe OAuth metadata settings; ProductionRequirements.cs lists the admin tenant pin as required | I found no check that refuses plain-config client secrets or an unprotected key ring, which the inventory lists as unsafe |
| AGW-FND-003 | Graceful shutdown that drains in-flight approved writes | P | Partial | src/M365Gateway.Infrastructure/Lifecycle/GatewayShutdownCoordinator.cs and ToolExecutionPipeline.cs (gateway_shutdown_deadline: an approved write that has not started stays Approved) | A write still running at the shutdown deadline is cancelled and ends Indeterminate, so a restart mid-write still needs manual reconciliation (APR-009) |
| AGW-FND-004 | Enforced deployment profiles (LocalDeveloper, SelfHosted, Enterprise) | P | Partial | src/M365Gateway.Infrastructure/Configuration/GatewaySettings.cs:9 DeploymentMode defaults to LocalDeveloper and is read by BootstrapAdminProvider.cs, DevDataSeeder.cs and GatewayConfigurationValidator.cs | The value only gates a few checks; no profile sets a complete set of safe defaults |
| AGW-FND-006 | Online backup and restore of database plus key ring | M | Implemented | scripts/backup.mjs (online SQLite snapshot, then a separate key ring copy into a non-overlapping root), scripts/restore.mjs, scripts/test/backup-restore.test.mjs | Not run in this pass; the test file is the evidence |
| AGW-FND-007 | Schema upgrade and rollback rehearsal tests | PL | Implemented | tests/M365Gateway.Tests/MigrationRehearsalTests.cs: every migration rolls back and reapplies; a populated first schema upgrades to head with the audit chain verified | SQLite only; there is no PostgreSQL migration path (OPS-003) |
| AGW-FND-008 | Preview feature flags (Work IQ, Mode A, retrieve) | P | Implemented | src/M365Gateway.Infrastructure/Configuration/PreviewFeatures.cs: one flag model covering WorkIq, WorkIqRetrieve, DelegatedOAuth and the tool-gated preview features | None for the stated scope |
| AGW-FND-009 | Published, stable error-code catalogue | P | Partial | Error codes are inline strings in src/M365Gateway.Infrastructure/Tools/ToolExecutionPipeline.cs and src/M365Gateway.Server/Authentication/GatewayAuthenticationHandler.cs; docs/API.md lists some | No published catalogue with a remediation for every code |
| AGW-FND-010 | End-to-end deadline budget (token + policy + provider) | P | Partial | Per-tool TimeoutSeconds in src/M365Gateway.Infrastructure/Tools/ToolCatalog.cs and an OPA timeout in OpaPolicyEvaluator.cs | I found no deadline of its own in src/M365Gateway.Infrastructure/Security/MsalConnectionTokenService.cs, so a slow Entra call can outlast the tool budget |

### Authentication and identity (AUTH)

| ID | Feature | Inventory code | Status | Evidence | Missing or blocker |
|---|---|---|---|---|---|
| AGW-AUTH-001 | Pin administrator tokens to a home tenant; tenant-scope the admin plane | M | Partial | src/M365Gateway.Server/Authentication/GatewayAuthenticationHandler.cs: admin roles only from Graph-connection tenants, the onboarding list and AdminTenantIds; administrator_tenant_not_allowed when pinned; ProductionRequirements.cs requires the pin | No tenant-scoped admin plan; without a pin, any tenant with an active Graph connection can hold the administrator role |
| AGW-AUTH-002 | Encrypt the Data Protection key ring at rest; external key store option | M | Partial | src/M365Gateway.Infrastructure/DependencyInjection.cs:84 persists keys to data/keys; :121 protects them with a certificate when Gateway:DataProtection:CertificatePath is set | Protection is opt-in; the default key ring is plain XML beside gateway.db |
| AGW-AUTH-003 | MCP Protected Resource Metadata (RFC 9728) and WWW-Authenticate challenges | PL | Implemented | src/M365Gateway.Infrastructure/Security/OAuthProtectedResourceMetadata.cs; resource_metadata challenge in GatewayAuthenticationHandler.cs; tests/M365Gateway.Tests/McpOAuthMetadataTests.cs | Opt-in and off by default; not checked against a live MCP client |
| AGW-AUTH-004 | Continuous Access Evaluation (cp1) and claims-challenge propagation | M | Not implemented | No WithClientCapabilities, claims challenge or CAE handling in src (searched) | CAE client capability and claims challenge propagation; Graph 401 maps to downstream_authentication_failed |
| AGW-AUTH-005 | Agent key expiry, rotation reminders and optional source-network binding | P | Partial | src/M365Gateway.Infrastructure/Data/Entities.cs:60 KeyExpiresAt; GatewayAuthenticationHandler.cs:358-363 refuses an expired key with agent_key_expired | No source-network (CIDR) binding; rotation reminders not verified |
| AGW-AUTH-006 | Agent client authentication with private_key_jwt or mTLS | M | Partial | src/M365Gateway.Server/Authentication/GatewayAuthenticationHandler.cs (private_key_jwt agent authentication); tests/M365Gateway.Tests/AgentAssertionEndToEndTests.cs and AgentAssertionVerifierTests.cs | mTLS is not implemented |
| AGW-AUTH-007 | Mode A: per-agent allowed users/groups and assignment-required check | M | Not implemented | No per-agent allowed users or groups field in src (searched) | DelegatedOAuthEndpoints.cs /oauth/delegated/authorize is anonymous and takes agentId, so any consenting user can start a session for any Mode A agent |
| AGW-AUTH-008 | Bounded, partitioned OBO token cache | M | Not implemented | src/M365Gateway.Infrastructure/Security/MsalClientApplicationFactory.cs builds one confidential client per connection with the default unbounded in-memory token cache | No size bound or eviction on the OBO cache |
| AGW-AUTH-009 | Credential hot reload (secret/cert rotation without restart) | M | Not implemented | MsalClientApplicationFactory.cs caches clients by connection id with no reload; the certificate is loaded once | Credential rotation still needs a restart |
| AGW-AUTH-010 | Secret references to Key Vault and external secret stores | PL | Not implemented | No KeyVault or SecretClient reference in src (searched) | Secrets come from IConfiguration (Gateway:ConnectionCredentials); no secret-store integration |
| AGW-AUTH-011 | Consistent sovereign-cloud profile (authority, Graph host, scope prefix) | B | Partial | src/M365Gateway.Infrastructure/Security/MsalConnectionTokenService.cs:57 and DelegatedOAuthClient.cs:94 hard-code https://graph.microsoft.com/. Defect: a sovereign-cloud Graph host is accepted by the provider but its tokens would request the global audience | Sovereign-cloud scope prefix is not derived from the configured host; the row is an open defect |
| AGW-AUTH-016 | Microsoft Entra Agent ID identities as agent credentials | M | Not implemented | No agent-identity model in src; the phrase appears only in an error message in src/M365Gateway.Server/Mcp/McpGatewayEndpoint.cs:89 | Entra Agent ID identities |
| AGW-AUTH-017 | Entra sign-in for the admin console (OIDC + PKCE in the browser) | M | Not implemented | apps/admin-console/src/components/LoginScreen.tsx:81 asks for the bootstrap key or a raw Entra access token | Browser sign-in with OIDC and PKCE for the admin console |
| AGW-AUTH-018 | Live validation of CA/MFA denial, wrong-tenant and guest paths | PL | Partial | tests/M365Gateway.Tests/OperatorRoleTests.cs refuses a token from a non-pinned tenant (administrator_tenant_not_allowed, audited); AdminOnboardingTests.cs covers onboarding | No live tenant run; no conditional access or MFA denial path; no guest path |
| AGW-AUTH-019 | Guest (B2B) and multi-tenant identity rules documented and tested | M | Not implemented | No guest or #EXT# handling in src or tests (searched) | Explicit guest rules and tests |

### Agents (AGT)

| ID | Feature | Inventory code | Status | Evidence | Missing or blocker |
|---|---|---|---|---|---|
| AGW-AGT-002 | Record agent last-used time | B | Implemented | src/M365Gateway.Server/Authentication/GatewayAuthenticationHandler.cs: LastUsedAt written with a throttled ExecuteUpdate (LastUsedWriteInterval) | None for the feature; the inventory's stale-agent view is not checked here |
| AGW-AGT-003 | Remove or implement the EnhancedAudit flag | B | Implemented | The EnhancedAudit column was dropped by migration 20261220083657_RemoveAgentEnhancedAudit; no property in src/M365Gateway.Infrastructure/Data/Entities.cs | None; the inventory's defect is resolved by removal |
| AGW-AGT-004 | Agent ownership bound to Entra objects (owner, backup owner) | P | Partial | src/M365Gateway.Infrastructure/Data/Entities.cs:39 Owner (string), :41 OwnerObjectId (Entra object id) and the backup owner field | Owner is still free text for the primary owner; approval routing and reviews do not use the Entra object |
| AGW-AGT-005 | Agent quotas (daily and monthly call budgets) | M | Implemented | src/M365Gateway.Infrastructure/Quotas/AgentQuotaService.cs with daily and monthly limits (AgentQuotaLimits); tests/M365Gateway.Tests/AgentCallQuotaTests.cs | None for the feature |
| AGW-AGT-006 | Agent labels, groups and trust tiers for policy targeting | M | Not implemented | No label, group or trust-tier field in src/M365Gateway.Infrastructure/Data/Entities.cs (searched) | Label and tier model, and policy targeting by them |
| AGW-AGT-007 | Per-client configuration export (Claude Code, Codex, OpenCode, stdio bridge) | P | Partial | apps/admin-console/src/pages/SettingsPage.tsx:313-324 config snippets; examples/clients | Per-client export for each client type not verified; the key is shown once |
| AGW-AGT-008 | Agent onboarding wizard (identity mode, tools, policy, client snippet) | M | Implemented | apps/admin-console/src/pages/AgentsPage.tsx WIZARD_STEPS: profile, client configuration, authentication, tenant access and tools, policy and audit, review | Not run in a browser here |
| AGW-AGT-009 | Emergency stop: freeze all agents or force read-only gateway-wide | M | Implemented | src/M365Gateway.Infrastructure/Tools/ToolExecutionPipeline.cs:576-594 and EmergencyControlDenial (gateway_frozen, tool_disabled, gateway_read_only); admin controls in src/M365Gateway.Server/Endpoints/AdminEndpoints.cs (Emergency controls) | None for the stated scope; enforcement not exercised in this pass |
| AGW-AGT-010 | Agent detail page with activity, sessions and effective tools | P | Partial | apps/admin-console/src/pages/AgentsPage.tsx uses AgentEffectiveAccessView for effective tools | Sessions are not on the agent detail view |

### MCP protocol (MCP)

| ID | Feature | Inventory code | Status | Evidence | Missing or blocker |
|---|---|---|---|---|---|
| AGW-MCP-002 | Validate Origin on /mcp (DNS-rebinding protection) | M | Implemented | src/M365Gateway.Server/Middleware/McpOriginValidationMiddleware.cs, wired in src/M365Gateway.Server/Program.cs:150 | Depends on the configured allowed origins; not tested against a live browser |
| AGW-MCP-003 | MCP 2026-07-28 conformance suite (discover, version errors, header mirroring) | P | Partial | tests/M365Gateway.Tests/McpProtocolTests.cs includes negative cases: invalid arguments, unknown tools, unauthenticated calls, read-only escalation | No MCP 2026-07-28 conformance suite; no version-negotiation tests |
| AGW-MCP-005 | MCP resources for file and site metadata | M | Not implemented | Only tools are registered in src/M365Gateway.Server (no WithResources) | MCP resources |
| AGW-MCP-006 | MCP prompts (curated, read-only task templates) | M | Not implemented | No WithPrompts in src/M365Gateway.Server | MCP prompts |
| AGW-MCP-007 | Progress notifications for long tool calls | M | Not implemented | No progress notifications in src/M365Gateway.Server | Progress tokens for long calls |
| AGW-MCP-008 | Change notifications when an agent’s visible tool list changes | M | Not implemented | No list-changed or tool-list notifications in src/M365Gateway.Server (stateless server) | Change notifications |
| AGW-MCP-011 | Real-client compatibility run in CI | P | Partial | scripts/verify-clients.mjs exists | .github/workflows/ci.yml does not run verify-clients |

### Tool contracts (TOOL)

| ID | Feature | Inventory code | Status | Evidence | Missing or blocker |
|---|---|---|---|---|---|
| AGW-TOOL-002 | Per-tool semantic versions that change with contract changes | I | Partial | src/M365Gateway.Core/Tools/ToolContracts.cs:120 ToolDefinition.Version (default 1.0.0) | Nothing ties the version to a contract change; no check that it changes |
| AGW-TOOL-003 | Policy argument constraints (recipient domains, site/team allowlists, ranges) | M | Partial | src/M365Gateway.Core/Policy/PolicyModels.cs:65-69 ArgumentConstraint with Domains (recipient domains) | Site and team allowlists as argument constraints not found |
| AGW-TOOL-004 | Mark Microsoft 365 content in tool output as untrusted | M | Implemented | ContentTrust UntrustedTenantContent on the tool definitions in src/M365Gateway.Infrastructure/Tools/ToolCatalog.cs; applied in ToolExecutionPipeline.cs | None for the stated scope |
| AGW-TOOL-005 | Per-connection tool readiness preflight (consent and permission check) | P | Partial | src/M365Gateway.Infrastructure/Tools/ToolReadinessPreflight.cs checks application roles and delegated consent from stored configuration; tests/M365Gateway.Tests/ToolReadinessPreflightTests.cs | User consent is reported as unknown (ReasonUserConsentNotVerifiable), not checked against Entra |
| AGW-TOOL-006 | Opaque pagination cursors for list tools | M | Implemented | src/M365Gateway.Infrastructure/Providers/PaginationCursors.cs used by the providers | None found |
| AGW-TOOL-007 | Tool deprecation and sunset metadata | M | Implemented | src/M365Gateway.Core/Tools/ToolContracts.cs:171-197 deprecation and sunset metadata; src/M365Gateway.Infrastructure/Tools/ToolReferenceRenderer.cs | None found |
| AGW-TOOL-008 | Recorded-response contract tests for every Graph tool | P | Partial | tests/M365Gateway.Tests/GraphRecordedResponseContractTests.cs covers m365_user_profile only | Recorded-response contract tests for the other Graph tools |
| AGW-TOOL-009 | Provider SDK for third-party Microsoft providers | M | Not implemented | No provider SDK or extension contract for third-party providers in src | Provider SDK |
| AGW-TOOL-010 | Generated tool reference docs from the catalogue | P | Implemented | src/M365Gateway.Infrastructure/Tools/ToolReferenceRenderer.cs generates docs/TOOL_REFERENCE.md; ToolReferenceDocumentTests fails on drift | None found |

### Microsoft Graph (GRAPH)

| ID | Feature | Inventory code | Status | Evidence | Missing or blocker |
|---|---|---|---|---|---|
| AGW-GRAPH-002 | Honour Retry-After; bounded jittered retry for reads only | P | Implemented | src/M365Gateway.Infrastructure/Providers/GraphTransport.cs:43-44: GET reads only, Retry-After honoured, jittered backoff otherwise | None for the stated scope |
| AGW-GRAPH-003 | Pass client-request-id and capture Graph request-id | M | Implemented | src/M365Gateway.Infrastructure/Providers/GraphTransport.cs:13-14 client-request-id on every attempt; request-id captured from the response | None found |
| AGW-GRAPH-004 | Microsoft Search API for files across SharePoint and OneDrive | M | Implemented | src/M365Gateway.Infrastructure/Providers/GraphMicrosoft365Provider.cs:241-242 POST /search/query over driveItems | Not live-verified |
| AGW-GRAPH-005 | Graph JSON batching for multi-item reads | M | Not implemented | No $batch in src | JSON batching for multi-item reads |
| AGW-GRAPH-006 | People and user lookup tool (User.ReadBasic.All / People.Read) | M | Implemented | m365_find_people in src/M365Gateway.Infrastructure/Tools/ToolCatalog.cs (User.ReadBasic.All) | None found |
| AGW-GRAPH-007 | Planner task read tool | M | Implemented | m365_list_planner_tasks in ToolCatalog.cs (Tasks.Read) | None found |
| AGW-GRAPH-008 | Planner task create (approval) | M | Implemented | m365_create_planner_task in ToolCatalog.cs (Write, RequiresApproval true) | None found |
| AGW-GRAPH-009 | Group membership read | M | Implemented | m365_list_my_groups in ToolCatalog.cs (GroupMember.Read.All); lists the signed-in user's groups | None found |
| AGW-GRAPH-010 | Graph error detail mapping with inner error codes | P | Not implemented | No innerError handling in src (searched) | Mapping of Graph inner error codes |

### Work IQ (WIQ)

| ID | Feature | Inventory code | Status | Evidence | Missing or blocker |
|---|---|---|---|---|---|
| AGW-WIQ-001 | Work IQ MCP as an upstream provider behind gateway policy (delegated only) | PL | Partial | Commit 1776ec1; src/M365Gateway.Infrastructure/WorkIq/WorkIqToolProvider.cs and WorkIqMcpClient.cs; ToolCatalog.cs (m365_workiq_ask, m365_workiq_retrieve); tests/M365Gateway.Tests/WorkIqEndToEndTests.cs | No live tenant run and no live OBO exchange; the admin API cannot create a workiq connection; no tenant detection (WIQ-002) |
| AGW-WIQ-002 | Tenant capability detection (enablement, policy toggle, licence prerequisites) | M | Not implemented | Commit 7ab3687 records why: Learn documents no endpoint that reports tenant enablement | A tenant enablement check; no source exists to build it from |
| AGW-WIQ-003 | Pin Work IQ tools to a reviewed allowlist; never auto-expose discovered tools | M | Partial | src/M365Gateway.Infrastructure/WorkIq/WorkIqToolCatalog.cs pins the 12 documented tools with a decision each (commit 956fc5e) | No reviewed schema hash per tool; no runtime check that discovered tools match the pinned list |
| AGW-WIQ-004 | Work IQ retrieve behind a preview flag | M | Implemented | m365_workiq_retrieve in ToolCatalog.cs with RequiresWorkIqRetrieveEnabled (PreviewFeatures.cs); commit b1f8910; tests/M365Gateway.Tests/WorkIqToolWiringTests.cs | Behind its flag, off by default; not live-verified; retrieve is a Microsoft preview |
| AGW-WIQ-005 | Work IQ usage visibility that links to Microsoft cost tools | M | Not implemented | Commit 7ab3687 records why: the gateway has no source for tenant usage or cost | Gateway-observed usage counts and links to cost tools |

### SharePoint and OneDrive (SPO)

| ID | Feature | Inventory code | Status | Evidence | Missing or blocker |
|---|---|---|---|---|---|
| AGW-SPO-003 | Sites.Selected for application mode | M | Partial | src/M365Gateway.Infrastructure/Tools/ToolReadinessPreflight.cs:85-91 hides or refuses tools on Sites.Selected connections and checks the grant | No Sites.Selected application-mode support; per-site grants are not enforced by the gateway |
| AGW-SPO-004 | List and list-item read | M | Implemented | m365_list_sharepoint_lists and m365_list_sharepoint_list_items in ToolCatalog.cs | None found |
| AGW-SPO-005 | File text retrieval with size caps and label checks | M | Implemented | m365_read_file_text in ToolCatalog.cs; GraphMicrosoft365Provider.cs:1118-1146 byte cap and label gate before the content request | None found |
| AGW-SPO-006 | File create/upload (approval) | M | Implemented | m365_upload_text_file in ToolCatalog.cs (Write, RequiresApproval true, FileWrite flag) | Behind its flag, off by default; not live-verified |
| AGW-SPO-007 | Sensitivity label awareness for file reads | M | Implemented | GraphMicrosoft365Provider.cs:1144 SensitivityLabelGate.EnforceAsync before content is requested; src/M365Gateway.Infrastructure/Providers/SensitivityLabels.cs | Applies to m365_read_file_text; other read tools do not fetch file content |
| AGW-SPO-008 | Version history read | M | Not implemented | No version-history tool in ToolCatalog.cs | Version list and version read |

### Mail, calendar and Teams (TMO)

| ID | Feature | Inventory code | Status | Evidence | Missing or blocker |
|---|---|---|---|---|---|
| AGW-TMO-003 | Create mail draft (reversible alternative to send) | M | Not implemented | No draft tool in ToolCatalog.cs; m365_send_email is the only mail write | Mail draft creation |
| AGW-TMO-004 | Teams and channel discovery | M | Implemented | m365_list_joined_teams and m365_list_team_channels in ToolCatalog.cs | None found |
| AGW-TMO-005 | Free/busy and meeting time suggestions | M | Implemented | m365_get_free_busy and m365_suggest_meeting_times in ToolCatalog.cs | None found |
| AGW-TMO-006 | Meeting creation (approval) | M | Implemented | m365_create_meeting in ToolCatalog.cs (Write, RequiresApproval true) | Not live-verified |
| AGW-TMO-007 | Mail body retrieval (opt-in, sanitized) | M | Implemented | m365_read_mail_body in ToolCatalog.cs behind the MailBody flag (PreviewFeatures.cs) | Opt-in and off by default |
| AGW-TMO-008 | Teams chat message read | M | Not implemented | Only m365_post_teams_message exists; no chat read tool in ToolCatalog.cs | Teams chat message read |

### Policy (POL)

| ID | Feature | Inventory code | Status | Evidence | Missing or blocker |
|---|---|---|---|---|---|
| AGW-POL-003 | Policy rules that require approval (reads, users, resources) | B | Implemented | src/M365Gateway.Infrastructure/Policy/BuiltInPolicyEvaluator.cs:142-145 RequireApproval rule effect (OpaPolicyEvaluator.cs has the same rule) | None found for the stated scope |
| AGW-POL-004 | Two-person review for policy changes | M | Implemented | src/M365Gateway.Infrastructure/Admin/PolicyChangeService.cs: a proposed change is stored and applied only when a different administrator approves | None found |
| AGW-POL-005 | Saved policy test scenarios run on every save | P | Implemented | src/M365Gateway.Infrastructure/Admin/PolicyChangeService.cs stores and runs scenario results on save; src/M365Gateway.Core/Policy/PolicyScenario.cs | None found |
| AGW-POL-006 | Policy version diff view | M | Implemented | PolicyDiffResult and PolicyDiffLine used in apps/admin-console/src/pages/PoliciesPage.tsx:74-75 | None found |
| AGW-POL-007 | Tool-level kill switch across all policies | M | Implemented | src/M365Gateway.Infrastructure/Tools/ToolExecutionPipeline.cs:576-594: DisabledTools gives tool_disabled gateway-wide, before policy evaluation | None found |
| AGW-POL-008 | Entra group targeting in policy rules | M | Not implemented | No Entra group targeting in src/M365Gateway.Infrastructure/Policy (searched) | Group targeting in policy rules |
| AGW-POL-009 | Decision explanations (matched rule, unmet conditions) | P | Partial | BuiltInPolicyEvaluator.cs trace names the matched rule (approval_rule with rule id); PolicyDecision in src/M365Gateway.Core/Policy/PolicyModels.cs | No explanation of unmet conditions |
| AGW-POL-010 | Parse-once policy cache keyed by policy version | M | Not implemented | No policy cache in src/M365Gateway.Infrastructure/Policy (searched) | Parse-once cache keyed by policy version |

### Approvals (APR)

| ID | Feature | Inventory code | Status | Evidence | Missing or blocker |
|---|---|---|---|---|---|
| AGW-APR-002 | Block self-approval (approver must differ from requesting user) | M | Implemented | src/M365Gateway.Infrastructure/Approvals/ApprovalService.cs:124 IsSelfApproval and :390-392 approval.self_approval_denied audit event | None found |
| AGW-APR-003 | Cap pending approvals per agent and per user | M | Implemented | ApprovalService.cs:112 MaxPendingPerAgent = 20; :188 per-agent check; :196 MaxPendingPerUser per-user check | None found |
| AGW-APR-004 | Approval notifications (email, Teams webhook, generic webhook) | M | Partial | src/M365Gateway.Infrastructure/Notifications/ApprovalWebhookSender.cs and ApprovalWebhookWorker.cs (generic and Teams webhooks) | No email notification |
| AGW-APR-005 | Requester self-confirmation path for low-risk delegated writes | M | Not implemented | No requester self-confirmation path for low-risk writes in src (searched) | Self-confirmation for low-risk delegated writes |
| AGW-APR-006 | Rich approval preview (rendered email, external-recipient warning, diff) | P | Not implemented | No rendered preview, external-recipient warning or diff in src/M365Gateway.Infrastructure/Approvals or Notifications | Rich approval preview |
| AGW-APR-007 | Approval delegation and escalation | M | Partial | src/M365Gateway.Infrastructure/Approvals/ApprovalExpiryWorker.cs:46-54 one escalation notice per long-pending request | No delegation of approval rights |
| AGW-APR-008 | Two-approver rule for high-risk tools | M | Implemented | ApprovalService.cs:253-257 RequiredApprovalsFor high risk; :397-409 a different approver must give the second approval | Off unless Approvals:TwoApprover is enabled; not live-verified |
| AGW-APR-009 | Indeterminate-write reconciliation workflow | P | Implemented | src/M365Gateway.Server/Endpoints/AdminEndpoints.cs:114 POST /approvals/{id}/reconcile records the verified outcome of an Indeterminate write and executes nothing | None for the stated scope |
| AGW-APR-010 | Approvals through Teams Adaptive Cards | M | Partial | src/M365Gateway.Infrastructure/Notifications/ApprovalWebhookPayload.cs builds a Teams Workflows Adaptive Card message | Approving or rejecting from inside Teams is not built; the card is outbound only |

### Security (SEC)

| ID | Feature | Inventory code | Status | Evidence | Missing or blocker |
|---|---|---|---|---|---|
| AGW-SEC-001 | Admin RBAC: Administrator, Approver, Auditor, Operator | M | Implemented | GatewayRoles in src/M365Gateway.Core/Auth/AuthenticationModels.cs; scoped role checks in GatewayAuthenticationHandler.cs; tests/M365Gateway.Tests/AuditorRoleTests.cs and OperatorRoleTests.cs | None found |
| AGW-SEC-002 | Bootstrap key retirement once an Entra admin exists | P | Partial | src/M365Gateway.Infrastructure/Security/BootstrapAdminProvider.cs: the bootstrap key is written only in Development or LocalDeveloper; Production needs explicit configuration | No retirement step once an Entra administrator exists |
| AGW-SEC-005 | Secret scanning in CI (gitleaks or equivalent) | P | Implemented | .github/workflows/security.yml runs gitleaks | None found |
| AGW-SEC-006 | Signed container images with provenance attestations | PL | Implemented | .github/workflows/release.yml: cosign signing and build provenance attestation on the tagged publish path | Workflow only; not executed in this pass (dry run is the default) |
| AGW-SEC-007 | Publish SBOM with releases | I | Implemented | .github/workflows/release.yml SBOM step; scripts/verify-sbom.mjs | Workflow only; not executed in this pass |
| AGW-SEC-008 | Independent penetration test and threat-model review | PL | Partial | docs/security/THREAT_MODEL.md, SECURITY_REVIEW.md and AUTHORIZATION_REVIEW.md (internal reviews) | No independent penetration test |
| AGW-SEC-009 | Security alerting (auth-failure spikes, denial spikes, approval anomalies) | M | Not implemented | No alerting code for auth-failure, denial or approval spikes; src/M365Gateway.Infrastructure/Audit/AuditSiemDeliverer.cs only forwards events | Alert rules and thresholds |
| AGW-SEC-010 | Prompt-injection test corpus for tool outputs | P | Partial | tests/M365Gateway.Tests/PromptInjectionBoundaryTests.cs (4 facts over a small corpus) | The corpus covers few injection patterns; no broader tool-output corpus |
| AGW-SEC-011 | PII minimisation and retention for audit identity fields | M | Partial | src/M365Gateway.Infrastructure/Audit/AuditEventRecord.cs redacted projection for export and SIEM; AuditRetentionService.cs | Minimisation of identity fields in the audit store not found |
| AGW-SEC-012 | Pre-authentication request limiting per client IP | P | Implemented | src/M365Gateway.Server/Middleware/PreAuthenticationRateLimitMiddleware.cs (per remote address, before authentication) | None found |

### Observability and audit (OBS)

| ID | Feature | Inventory code | Status | Evidence | Missing or blocker |
|---|---|---|---|---|---|
| AGW-OBS-002 | Scalable audit chain (checkpoints, signed anchors, incremental verify) | M | Partial | src/M365Gateway.Infrastructure/Audit/AuditChainOptions.cs: checkpoints, optional HMAC signing key (:11, :42-43) | Signing is optional; no incremental verification or signed anchors found |
| AGW-OBS-003 | Stream audit events to SIEM (OTLP logs, syslog, Sentinel) | PL | Partial | src/M365Gateway.Infrastructure/Audit/AuditSiemDeliverer.cs delivers redacted events over HTTPS; the OTLP exporter in src/M365Gateway.Server/Program.cs:112 is for traces | No syslog, OTLP log or Sentinel-native transport |
| AGW-OBS-004 | Audit retention, archival and pruning with chain continuity | M | Implemented | src/M365Gateway.Infrastructure/Audit/AuditRetentionService.cs and AuditArchive.cs; tests/M365Gateway.Tests/AuditRetentionTests.cs and AuditRetentionExportTests.cs | None found |
| AGW-OBS-005 | OpenTelemetry spans for policy, token, approval and provider stages | P | Partial | src/M365Gateway.Infrastructure/Observability/GatewayTelemetry.cs; one StartActivity in ToolExecutionPipeline.cs | No spans found for the policy, token, approval and provider stages |
| AGW-OBS-006 | Dashboard and alert bundle (Grafana JSON, Azure Monitor workbook) | M | Partial | deploy/observability/grafana-dashboard.json and prometheus-alerts.yaml | No Azure Monitor workbook |
| AGW-OBS-007 | Streaming NDJSON audit export with cursor | I | Implemented | src/M365Gateway.Server/Endpoints/AdminEndpoints.cs:1247-1330 streamed NDJSON audit export with a cursor | None found |

### Admin console (ADM)

| ID | Feature | Inventory code | Status | Evidence | Missing or blocker |
|---|---|---|---|---|---|
| AGW-ADM-002 | Policy Studio structured rule builder with JSON as advanced mode | M | Implemented | apps/admin-console/src/pages/PoliciesPage.tsx:92 tabs: builder, scenarios, simulate, history and json (advanced) | None found |
| AGW-ADM-003 | Connection setup wizard with consent checklist and live test | P | Not implemented | No setup wizard, consent checklist or live test in apps/admin-console/src/pages/ConnectionsPage.tsx | Connection setup wizard |
| AGW-ADM-004 | Authentication troubleshooter (decoded claims, aud/scp/roles checks, no secrets) | M | Not implemented | No claims troubleshooter in apps/admin-console/src/pages/DiagnosticsPage.tsx | Decoded claims and aud/scp/roles checks |
| AGW-ADM-005 | Effective-access view per agent (tools × mode × consent × policy) | M | Partial | src/M365Gateway.Infrastructure/Admin/AgentEffectiveAccessService.cs and the effective-access view in AgentsPage.tsx | Consent is reported as not verifiable (ToolReadinessPreflight.cs:249), so the view does not check consent |
| AGW-ADM-006 | Tenant view (connections, agents and sessions per tenant) | M | Not implemented | No tenant page among the 11 pages in apps/admin-console/src/pages | Per-tenant view of connections, agents and sessions |
| AGW-ADM-007 | Entity search in the command palette | P | Partial | apps/admin-console/src/components/CommandPalette.tsx (page navigation: Agents, Policies, Activity) | No entity search for agents, policies or tools |
| AGW-ADM-008 | Editable runtime settings in the console | M | Not implemented | No editable runtime settings in the admin console | Not planned (Wont) |

### Console UX and accessibility (UX)

| ID | Feature | Inventory code | Status | Evidence | Missing or blocker |
|---|---|---|---|---|---|
| AGW-UX-001 | Move styling to Fluent tokens and makeStyles; remove hard-coded colours | I | Partial | @fluentui/react-icons and Fluent components in apps/admin-console (App.tsx, package.json); styles.css holds hard-coded values | No makeStyles or token migration |
| AGW-UX-002 | Windows high contrast / forced-colors support | M | Partial | apps/admin-console/src/styles.css has one forced-colors rule | No full forced-colors review |
| AGW-UX-003 | Fluent Table/DataGrid with sorting, sizing and keyboard navigation | P | Not implemented | No sortable grid found in apps/admin-console/src/pages/ActivityPage.tsx (checked) | Sorting, sizing and keyboard grid navigation |
| AGW-UX-004 | Fix shell layout: full-height navigation rail | B | Partial | Shell layout in apps/admin-console/src/components/AppShell.tsx; the rail-height defect is recorded in the inventory | Defect; not re-verified visually in this pass |
| AGW-UX-005 | Action-first Overview (needs attention, posture, recent failures) | I | Partial | apps/admin-console/src/pages/OverviewPage.tsx has a needs-attention section | Posture and recent-failure summary not verified |
| AGW-UX-006 | One provenance-badge pattern instead of repeated disclaimers | I | Partial | One provenance element in apps/admin-console/src/components/AppShell.tsx | No shared badge pattern across pages |
| AGW-UX-007 | Loading, empty and error state system (skeletons, retry) | P | Partial | apps/admin-console/src/components/Feedback.tsx and Primitives.tsx provide skeleton and retry states | Not confirmed on every page |
| AGW-UX-008 | Manual screen-reader and keyboard audit (NVDA, JAWS, VoiceOver) | PL | Not implemented | docs/design/ACCESSIBILITY_REVIEW.md:134 states no NVDA, JAWS, VoiceOver or Narrator session was performed | The manual screen-reader and keyboard audit |
| AGW-UX-009 | Reduced-motion coverage | P | Partial | One prefers-reduced-motion rule in apps/admin-console/src/styles.css | Coverage across animations is incomplete |
| AGW-UX-010 | Localization readiness (string extraction) | M | Not implemented | apps/admin-console/src/lib/format.ts uses locale formatting only | String extraction and translations |

### Operations and deployment (OPS)

| ID | Feature | Inventory code | Status | Evidence | Missing or blocker |
|---|---|---|---|---|---|
| AGW-OPS-001 | Container build and smoke test executed in CI | P | Implemented | .github/workflows/ci.yml job container-smoke: docker build, run and /health/ready | CI run not checked in this pass |
| AGW-OPS-002 | Helm install test on kind in CI | P | Implemented | .github/workflows/ci.yml job helm-kind-install on a kind cluster with deploy/helm/ci/kind-values.yaml | CI run not checked in this pass |
| AGW-OPS-003 | PostgreSQL persistence | PL | Not implemented | No Npgsql or PostgreSQL provider in the infrastructure project | PostgreSQL persistence |
| AGW-OPS-004 | Distributed rate limits and Mode A refresh lock | PL | Not implemented | src/M365Gateway.Infrastructure/RateLimiting/InMemoryRateLimiter.cs is per process; no shared store | Distributed rate limits and a Mode A refresh lock |
| AGW-OPS-005 | Multi-replica high availability | PL | Not implemented | Single process design; no high-availability configuration found | Multi-replica operation |
| AGW-OPS-006 | Reverse-proxy and TLS reference configs | P | Implemented | deploy/reverse-proxy/Caddyfile.example and nginx.conf.example | Reference configs; not run behind a live proxy |
| AGW-OPS-007 | Azure reference deployment (Container Apps, managed identity, Key Vault) | M | Implemented | deploy/azure/main.bicep (Container Apps, Key Vault references) and deploy/azure/README.md | Not deployed in this pass; the gateway itself does not read Key Vault (AUTH-010) |
| AGW-OPS-008 | Kubernetes egress NetworkPolicy to Entra, Graph and OPA only | P | Implemented | deploy/helm/m365-agent-gateway/templates/networkpolicy.yaml: opt-in egress block; refuses 0.0.0.0/0 and ::/0 | Operator supplies the Entra and Graph address ranges |

### Performance (PERF)

| ID | Feature | Inventory code | Status | Evidence | Missing or blocker |
|---|---|---|---|---|---|
| AGW-PERF-001 | Load and soak test harness with published SLOs | M | Partial | scripts/load/mcp-load.mjs; docs/PERFORMANCE.md | docs/PERFORMANCE.md:8 states no service-level objective is published |
| AGW-PERF-002 | Remove global audit semaphore from the hot path | M | Not implemented | src/M365Gateway.Infrastructure/Audit/AuditService.cs:414, :427 and :445 still take a global lock on the audit path | Removal of the global lock from the hot path |
| AGW-PERF-003 | Cache agent/connection/policy lookups with version invalidation | M | Not implemented | No memory cache for agent, connection or policy lookups in src (searched) | Version-invalidated lookup cache |
| AGW-PERF-004 | Per-agent in-flight concurrency limit | M | Implemented | src/M365Gateway.Infrastructure/RateLimiting/AgentConcurrencyLimiter.cs used by src/M365Gateway.Server/Mcp/McpGatewayEndpoint.cs | None found |
| AGW-PERF-005 | Per-connection circuit breaker during Graph outages | M | Implemented | src/M365Gateway.Infrastructure/Providers/GraphCircuitBreaker.cs: per connection, open for 30 seconds, probe abandoned after 60 seconds | None found |
| AGW-PERF-006 | SocketsHttpHandler with pooled connection lifetime for Graph | P | Not implemented | SocketsHttpHandler is set only for the Work IQ client (src/M365Gateway.Infrastructure/DependencyInjection.cs:195) | Pooled connection lifetime for the Graph client |

### Developer experience (DX)

| ID | Feature | Inventory code | Status | Evidence | Missing or blocker |
|---|---|---|---|---|---|
| AGW-DX-001 | One-command demo (compose up with mock provider) | P | Partial | deploy/docker-compose.yml (DockerSingleNode deployment mode) | The compose file does not configure the mock provider; not run in this pass |
| AGW-DX-002 | OpenAPI document for the admin API | M | Implemented | src/M365Gateway.Server/Endpoints/AdminEndpoints.cs:38-59 AddOpenApi and MapOpenApi for the admin API | None found |
| AGW-DX-003 | CLI for agents, keys, policy tests and client configs | M | Not implemented | No gateway CLI in the repository (searched) | CLI for agents, keys, policy tests and client configs |
| AGW-DX-004 | Mock provider fault injection (403, 404, 429, timeout, indeterminate) | P | Not implemented | src/M365Gateway.Infrastructure/Providers/MockMicrosoft365Provider.cs has no fault modes (no 403, 429, timeout or indeterminate) | Fault injection |
| AGW-DX-005 | Troubleshooting guide indexed by error code | P | Not implemented | No troubleshooting guide indexed by error code in docs/ | Guide indexed by error code |
| AGW-DX-006 | Dev container | M | Not implemented | No .devcontainer folder | Dev container |

### Open source and process (OSS)

| ID | Feature | Inventory code | Status | Evidence | Missing or blocker |
|---|---|---|---|---|---|
| AGW-OSS-001 | Release automation (tags, notes, artifacts) | M | Implemented | .github/workflows/release.yml (tags, release notes, artifacts; dry run is the default) | Workflow only; not executed in this pass |
| AGW-OSS-002 | Versioning and compatibility policy for tool contracts and admin API | M | Partial | docs/API.md:64 states protocol behaviour is compatibility-negotiated | No versioning and compatibility policy for tool contracts or the admin API |
| AGW-OSS-003 | Issue and pull-request templates | M | Implemented | .github/ISSUE_TEMPLATE and .github/pull_request_template.md | None found |
| AGW-OSS-004 | Documentation consolidation and single status source | I | Partial | docs/IMPLEMENTATION_STATUS.md is now the single status source for the inventory IDs | README.md and docs/product/FEATURE_INVENTORY.md still overlap with it |
| AGW-OSS-005 | Consolidate verification scripts and regex-based doc checks | I | Not implemented | The seven scripts/verify-*.mjs scripts remain separate; verify-docs.mjs still uses regex checks | Consolidation |
| AGW-OSS-006 | "Adding a tool" contributor checklist | M | Not implemented | No adding-a-tool checklist in docs; the phrase appears only in planning and product files | Contributor checklist |

### Innovation features (INNO)

| ID | Feature | Inventory code | Status | Evidence | Missing or blocker |
|---|---|---|---|---|---|
| AGW-INNO-001 | Interactive permission graph (agent → tool → permission → consent → policy) | M | Not implemented | No permission graph in the console or src (searched) | Interactive permission graph |
| AGW-INNO-002 | Policy impact analysis ("what changes if I save this") | P | Implemented | src/M365Gateway.Infrastructure/Admin/PolicyImpactService.cs (impact of a save) used by PolicyChangeService | Console display not checked in this pass |
| AGW-INNO-003 | Least-privilege recommendations from audit history | M | Not implemented | No least-privilege recommendation code in src (searched) | Recommendations from audit history |
| AGW-INNO-004 | Tenant capability discovery report | M | Partial | src/M365Gateway.Infrastructure/Admin/TenantCapabilityReport.cs reports gates and tools; tenant state is reported as not_checked | No tenant discovery (WIQ-002) |
| AGW-INNO-005 | MCP compatibility self-test report | P | Not implemented | scripts/verify-clients.mjs is a script, not a product report | MCP compatibility self-test report in the product |
| AGW-INNO-006 | Per-correlation activity timeline (request → policy → approval → Graph) | P | Partial | apps/admin-console/src/pages/ActivityPage.tsx:525 shows the correlation ID on each event | No timeline across request, policy, approval and provider |
| AGW-INNO-007 | Security posture report (Zero Trust checklist from configuration) | P | Not implemented | No security posture report in src or the console (searched) | Zero Trust posture report from configuration |
| AGW-INNO-008 | Behavioural anomaly detection for agents | M | Not implemented | No anomaly-detection code in src (searched) | Behavioural anomaly detection (Wont) |
| AGW-INNO-009 | LLM-generated policy recommendations | M | Not implemented | No recommendation generator in src (searched) | LLM-generated policy recommendations (Wont) |
| AGW-INNO-010 | Agent cost attribution in currency | M | Not implemented | No cost-attribution code in src (searched) | Agent cost attribution in currency (Wont) |

### Explicitly not planned (WONT)

| ID | Feature | Inventory code | Status | Evidence | Missing or blocker |
|---|---|---|---|---|---|
| AGW-WONT-001 | Raw or unrestricted Microsoft Graph proxy tool | M | Not implemented | No raw Graph proxy tool in ToolCatalog.cs; all 28 tools are named operations | Not built, by design (Wont) |
| AGW-WONT-002 | Aggregating arbitrary third-party MCP servers | M | Not implemented | No MCP aggregation code in src (searched) | Not built, by design (Wont) |
| AGW-WONT-003 | Application-only Work IQ or application-only mail send | M | Not implemented | Work IQ tools are delegated only; m365_send_email has no application permission (RequiredApplicationPermissions empty) | Not built, by design (Wont) |
| AGW-WONT-004 | Graph change notifications and delta sync | M | Not implemented | No delta or subscription code in src (searched) | Not built, by design (Wont) |
| AGW-WONT-005 | File delete and sharing-link creation tools | M | Not implemented | No file delete or sharing-link tool in ToolCatalog.cs | Not built, by design (Wont) |
| AGW-WONT-006 | Agent orchestration, planning or memory features | M | Not implemented | No orchestration or memory code in src (searched) | Not built, by design (Wont) |
| AGW-WONT-007 | Full A2A protocol server | M | Not implemented | No A2A server code in src (searched) | Not built, by design (Wont) |
| AGW-WONT-008 | Admin-authored arbitrary Rego and OPA bundle management | M | Not implemented | AdminEndpoints.cs:1763 reports OPA health only; no Rego authoring endpoint | Not built, by design (Wont) |
| AGW-WONT-009 | MCP elicitation as a substitute for human approval | M | Not implemented | No elicitation code in src (searched) | Not built, by design (Wont) |
| AGW-WONT-010 | Reimplementing Entra features (own user directory, own MFA, own consent) | M | Not implemented | Sign-in is delegated to Entra: src/M365Gateway.Server/Authentication/GatewayAuthenticationHandler.cs validates Entra tokens; the gateway holds no user directory or MFA | Not built, by design (Wont) |
