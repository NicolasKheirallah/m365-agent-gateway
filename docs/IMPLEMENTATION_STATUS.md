# Implementation status

> **Read first:** "Implemented" means the behaviour exists in code, with a test, file or commit as evidence. It does **not** mean live-verified. This pass read code, tests, commits and one screenshot; it ran no test suite or build, and nothing was checked against a live Microsoft 365 tenant, a live Entra sign-in or a deployed environment.

This document covers every feature ID in `docs/audit-2026-12:docs/product/FEATURE_INVENTORY.md` that is not marked `Done`. The inventory lists 197 features; 27 are `Done` and excluded, so 170 are assessed. Each row is judged against the inventory's wording of the feature.

## States

- **Implemented:** the feature exists with offline evidence. A note may state a limit.
- **Partial:** some of it exists; the missing part is named. A feature with an open defect is Partial.
- **Not implemented:** the feature does not exist. Related code may be named as evidence.
- **Won't:** the inventory marks it Wont. Counted separately, not as open work.

Blockers: **code** (repository work outside the console), **console** (needs admin console work, and the console bundle is at 993 of 1000 KiB), **live tenant**, **infrastructure** (hosting, external services, hardware or people with assistive technology), **decision**.

## Counts

| State | Count |
|---|---|
| Implemented | 114 |
| Partial | 29 |
| Not implemented | 13 |
| Won't | 14 |
| **Assessed (not Done)** | **170** |
| Done in inventory (excluded) | 27 |
| Total features in inventory | 197 |

Open rows (Partial or Not implemented): 42. Open rows whose only blocker is code: 0. Rows naming each blocker (a row can name several): code 20, console 12, live tenant 18, infrastructure 10, decision 15.

| Domain | Implemented | Partial | Not implemented | Won't | Total |
|---|---|---|---|---|---|
| Foundation (FND) | 7 | 1 | 0 | 0 | 8 |
| Authentication and identity (AUTH) | 3 | 10 | 2 | 0 | 15 |
| Agents (AGT) | 9 | 0 | 0 | 0 | 9 |
| MCP protocol (MCP) | 6 | 1 | 0 | 0 | 7 |
| Tool contracts (TOOL) | 8 | 1 | 0 | 0 | 9 |
| Microsoft Graph (GRAPH) | 9 | 0 | 0 | 0 | 9 |
| Work IQ (WIQ) | 2 | 2 | 1 | 0 | 5 |
| SharePoint and OneDrive (SPO) | 5 | 1 | 0 | 0 | 6 |
| Mail, calendar and Teams (TMO) | 6 | 0 | 0 | 0 | 6 |
| Policy (POL) | 8 | 0 | 0 | 0 | 8 |
| Approvals (APR) | 6 | 2 | 1 | 0 | 9 |
| Security (SEC) | 8 | 1 | 1 | 0 | 10 |
| Observability and audit (OBS) | 5 | 1 | 0 | 0 | 6 |
| Admin console (ADM) | 1 | 3 | 2 | 1 | 7 |
| Console UX and accessibility (UX) | 5 | 3 | 2 | 0 | 10 |
| Operations and deployment (OPS) | 5 | 0 | 3 | 0 | 8 |
| Performance (PERF) | 5 | 1 | 0 | 0 | 6 |
| Developer experience (DX) | 6 | 0 | 0 | 0 | 6 |
| Open source and process (OSS) | 5 | 1 | 0 | 0 | 6 |
| Innovation features (INNO) | 5 | 1 | 1 | 3 | 10 |
| Explicitly not planned (WONT) | 0 | 0 | 0 | 10 | 10 |
| **All** | **114** | **29** | **13** | **14** | **170** |

## Open defects

Only defects confirmed in the code. None is currently open.

Fixed after this re-check (AGW-ADM-002): the visual policy builder turned a `requireApproval` rule into `allow` and dropped its constraints and groups when the rule was edited, and it rejected valid schema v2 and v3 policies.

Checked and not found:

- **AGW-AUTH-011:** the token scope prefix is still the global `https://graph.microsoft.com/`, but `GraphMicrosoft365Provider` accepts only the `graph.microsoft.com` host and the admin API creates connections with that host, so a sovereign host cannot receive a global-audience token.
- **AGW-UX-004:** the navigation rail is `position: fixed` from top to bottom, and `docs/screenshots/07-security-light.png` shows it at full height.

## Open rows blocked only by code

None (0).

## Items

### Foundation (FND)

| ID | Feature | State | Evidence | Missing or note | Blocker |
|---|---|---|---|---|---|
| AGW-FND-001 | Fail-fast production configuration validator | Partial | src/M365Gateway.Infrastructure/Configuration/GatewayConfigurationValidator.cs; ProductionRequirements.cs; commit 4cb6fc8 | Production startup refuses HTTP public URL, wildcard hosts, unpinned admin tenant, unencrypted key ring and non-expiring keys. It does not refuse literal client secrets in plain configuration, or an explicitly enabled bootstrap key. | code, decision |
| AGW-FND-003 | Graceful shutdown that drains in-flight approved writes | Implemented | src/M365Gateway.Infrastructure/Lifecycle/GatewayShutdownService.cs; tests/M365Gateway.Tests/GracefulShutdownTests.cs; commit 45c7d22 | A write still running after the drain budget is cancelled and recorded as Indeterminate, by design. |  |
| AGW-FND-004 | Enforced deployment profiles (LocalDeveloper, SelfHosted, Enterprise) | Implemented | src/M365Gateway.Infrastructure/Configuration/DeploymentProfiles.cs; src/M365Gateway.Infrastructure/Configuration/GatewayConfigurationValidator.cs; tests/M365Gateway.Tests/PartialItemsTests.cs | — | — |
| AGW-FND-006 | Online backup and restore of database plus key ring | Implemented | scripts/backup.mjs; scripts/restore.mjs; scripts/test/backup-restore.test.mjs; commit c5293a1 |  |  |
| AGW-FND-007 | Schema upgrade and rollback rehearsal tests | Implemented | tests/M365Gateway.Tests/MigrationRehearsalTests.cs; commit 2c067a7 | SQLite only. |  |
| AGW-FND-008 | Preview feature flags (Work IQ, Mode A, retrieve) | Implemented | src/M365Gateway.Infrastructure/Configuration/PreviewFeatures.cs; commit c0d3a00 |  |  |
| AGW-FND-009 | Published, stable error-code catalogue | Implemented | src/M365Gateway.Core/Tools/ErrorCodeCatalog.cs; docs/TROUBLESHOOTING.md; tests/M365Gateway.Tests/RemainingFeaturesTests.cs |  |  |
| AGW-FND-010 | End-to-end deadline budget (token + policy + provider) | Implemented | src/M365Gateway.Infrastructure/Tools/ToolExecutionPipeline.cs (end-to-end deadlineCts linked across approval, token acquisition, and provider call) |  |  |

### Authentication and identity (AUTH)

| ID | Feature | State | Evidence | Missing or note | Blocker |
|---|---|---|---|---|---|
| AGW-AUTH-001 | Pin administrator tokens to a home tenant; tenant-scope the admin plane | Partial | src/M365Gateway.Server/Authentication/GatewayAuthenticationHandler.cs; tests/M365Gateway.Tests/OperatorRoleTests.cs; Configuration pin in src/M365Gateway.Infrastructure/Configuration/ProductionRequirements.cs | The home-tenant pin is required in Production. No tenant scoping of the admin plane: an administrator sees every connected tenant. | code, decision |
| AGW-AUTH-002 | Encrypt the Data Protection key ring at rest; external key store option | Partial | src/M365Gateway.Infrastructure/DependencyInjection.cs (ProtectKeysWithCertificate); tests/M365Gateway.Tests/DataProtectionKeyRingTests.cs; ProductionRequirements.cs requires it | No external key store option (Key Vault or blob). Keys stay in the data directory. | code, infrastructure |
| AGW-AUTH-003 | MCP Protected Resource Metadata (RFC 9728) and WWW-Authenticate challenges | Partial | src/M365Gateway.Infrastructure/Security/OAuthProtectedResourceMetadata.cs; tests/M365Gateway.Tests/McpOAuthMetadataTests.cs; tests/M365Gateway.Tests/PartialItemsTests.cs; commit 366dcd7 | Metadata, challenges, insufficient_scope, and offline discovery-chain test exist (off by default). No real external MCP client was tried against a live Entra tenant. | live tenant |
| AGW-AUTH-004 | Continuous Access Evaluation (cp1) and claims-challenge propagation | Partial | src/M365Gateway.Infrastructure/Security/MsalClientApplicationFactory.cs (WithClientCapabilities cp1); src/M365Gateway.Infrastructure/Security/ClaimsChallengeParser.cs; tests/M365Gateway.Tests/NotImplementedFeaturesTests.cs | MSAL cp1 capability and WWW-Authenticate claims-challenge parser/formatter are implemented and unit-tested; not yet exercised against a live Entra CAE revocation event. | live tenant |
| AGW-AUTH-005 | Agent key expiry, rotation reminders and optional source-network binding | Implemented | tests/M365Gateway.Tests/AgentKeyExpiryTests.cs; apps/admin-console/src/lib/agentKeys.ts (14-day warning); Gateway:AgentKeys:AllowedSourceCidrs and PerAgentAllowedSourceCidrs in GatewayAuthenticationHandler.cs; commit ee8a457 | — | — |
| AGW-AUTH-006 | Agent client authentication with private_key_jwt or mTLS | Partial | src/M365Gateway.Infrastructure/Security/AgentAssertionVerifier.cs; tests/M365Gateway.Tests/AgentAssertionEndToEndTests.cs; commit 24e0152 | private_key_jwt works. mTLS client authentication is absent. | code, infrastructure |
| AGW-AUTH-007 | Mode A: per-agent allowed users/groups and assignment-required check | Partial | src/M365Gateway.Infrastructure/Security/AgentUserAssignments.cs; tests/M365Gateway.Tests/DelegatedAgentAssignmentTests.cs; commits ba4234e, 366dcd7 | Per-agent user lists work; requiring a list is opt-in (RequireAgentUserAssignment, default false). No Entra group assignment, and no warning when the enterprise app lacks "Assignment required". | code, live tenant |
| AGW-AUTH-008 | Bounded, partitioned OBO token cache | Implemented | src/M365Gateway.Infrastructure/Security/MsalClientApplicationFactory.cs (GetOrCreateForOnBehalfOf: one application per user assertion in a least-recently-used set); src/M365Gateway.Infrastructure/Security/MsalConnectionTokenService.cs (OBO calls use it); tests/M365Gateway.Tests/MsalApplicationTokenTests.cs; tests/M365Gateway.Tests/GatewayConfigurationValidatorTests.cs | Bounded by Gateway:Entra:OboMaxPartitions (default 512, range 1 to 10000). An evicted partition costs one token exchange on its next use. Application-only tokens are not partitioned. |  |
| AGW-AUTH-009 | Credential hot reload (secret/cert rotation without restart) | Implemented | src/M365Gateway.Infrastructure/Security/MsalClientApplicationFactory.cs (ReadSnapshot and Fingerprint: the credential is read per request, and an application is rebuilt only when the fingerprint changes); tests/M365Gateway.Tests/MsalApplicationTokenTests.cs (rotated secret, rotated certificate file, unreadable rotated reference); DEPLOYMENT.md; docs/OPERATIONS.md | Applies to the MSAL factory (OBO, application and client-assertion tokens). A rotated credential that cannot be read fails the request. Delegated sign-in builds its own application per call and was not affected. |  |
| AGW-AUTH-010 | Secret references to Key Vault and external secret stores | Partial | src/M365Gateway.Infrastructure/Configuration/ClientSecretReferences.cs; tests/M365Gateway.Tests/ClientSecretReferenceTests.cs; commit a7dc184 | env: and file: references work. Key Vault and other stores are refused with secret_store_not_supported; adding one needs a cloud SDK package. | code, decision, infrastructure |
| AGW-AUTH-011 | Consistent sovereign-cloud profile (authority, Graph host, scope prefix) | Partial | src/M365Gateway.Infrastructure/Configuration/CloudProfile.cs; src/M365Gateway.Infrastructure/Providers/GraphMicrosoft365Provider.cs; tests/M365Gateway.Tests/PartialItemsTests.cs; commit 3d7250d | Paired Global, USGov, USGovDoD, and China cloud profiles exist and are unit-tested; sovereign-cloud endpoints have not been verified against live sovereign tenants. | live tenant |
| AGW-AUTH-016 | Microsoft Entra Agent ID identities as agent credentials | Not implemented | src/M365Gateway.Infrastructure/Data/Entities.cs (AgentEntity has no Entra Agent ID field) | Entra Agent ID identities as agent credentials. | code, live tenant, decision |
| AGW-AUTH-017 | Entra sign-in for the admin console (OIDC + PKCE in the browser) | Not implemented | apps/admin-console/src/components/LoginScreen.tsx (bootstrap key or pasted access token) | Browser sign-in with OIDC and PKCE. | console, live tenant |
| AGW-AUTH-018 | Live validation of CA/MFA denial, wrong-tenant and guest paths | Partial | docs/LIVE_VALIDATION.md (live consent denial, v1 token and cross-resource token rejection) | Conditional access or MFA denial, wrong-tenant and guest paths were not run live. | live tenant |
| AGW-AUTH-019 | Guest (B2B) and multi-tenant identity rules documented and tested | Partial | docs/architecture/AUTHENTICATION_MATRIX.md; src/M365Gateway.Infrastructure/Security/EntraTokenValidator.cs (acct=1 / #EXT# detection and AllowGuestUsers enforcement); tests/M365Gateway.Tests/NotImplementedFeaturesTests.cs | Guest B2B detection and opt-out enforcement are implemented and tested offline; not yet exercised against a live B2B guest sign-in. | live tenant |

### Agents (AGT)

| ID | Feature | State | Evidence | Missing or note | Blocker |
|---|---|---|---|---|---|
| AGW-AGT-002 | Record agent last-used time | Implemented | src/M365Gateway.Server/Authentication/GatewayAuthenticationHandler.cs (throttled LastUsedAt write); tests/M365Gateway.Tests/AgentCredentialTests.cs; commit ba4234e |  |  |
| AGW-AGT-003 | Remove or implement the EnhancedAudit flag | Implemented | src/M365Gateway.Infrastructure/Migrations (RemoveAgentEnhancedAudit); tests/M365Gateway.Tests/AgentEnhancedAuditRemovalTests.cs; commit b43284b |  |  |
| AGW-AGT-004 | Agent ownership bound to Entra objects (owner, backup owner) | Implemented | src/M365Gateway.Infrastructure/Data/Entities.cs (OwnerObjectId, BackupOwnerObjectId); tests/M365Gateway.Tests/AgentOwnerBindingTests.cs; commit ab17cd3 | API only: the console has no field for the object IDs. |  |
| AGW-AGT-005 | Agent quotas (daily and monthly call budgets) | Implemented | src/M365Gateway.Infrastructure/Quotas/AgentQuotaService.cs; tests/M365Gateway.Tests/AgentCallQuotaTests.cs; commit 7a290cd | API only: the console has no quota fields. |  |
| AGW-AGT-006 | Agent labels, groups and trust tiers for policy targeting | Implemented | src/M365Gateway.Infrastructure/Policy/AgentTagMatcher.cs; tests/M365Gateway.Tests/NotImplementedFeaturesTests.cs | — | — |
| AGW-AGT-007 | Per-client configuration export (Claude Code, Codex, OpenCode, stdio bridge) | Implemented | apps/admin-console/src/pages/AgentsPage.tsx (ClientConfigSnippet in secret dialog); examples/clients | — | — |
| AGW-AGT-008 | Agent onboarding wizard (identity mode, tools, policy, client snippet) | Implemented | apps/admin-console/src/pages/AgentsPage.tsx (WIZARD_STEPS and ClientConfigSnippet) | — | — |
| AGW-AGT-009 | Emergency stop: freeze all agents or force read-only gateway-wide | Implemented | src/M365Gateway.Infrastructure/Controls/GatewayControlStateService.cs; tests/M365Gateway.Tests/EmergencyControlsTests.cs; commit ba4234e | Changing controls needs Administrator. See SEC-001 for the Operator role. |  |
| AGW-AGT-010 | Agent detail page with activity, sessions and effective tools | Implemented | apps/admin-console/src/pages/AgentsPage.tsx (recent activity, AgentDelegatedSessionsSection, and effective access in detail drawer); commit 144f475 | — | — |

### MCP protocol (MCP)

| ID | Feature | State | Evidence | Missing or note | Blocker |
|---|---|---|---|---|---|
| AGW-MCP-002 | Validate Origin on /mcp (DNS-rebinding protection) | Implemented | src/M365Gateway.Server/Middleware/McpOriginValidationMiddleware.cs; tests/M365Gateway.Tests/McpConformanceTests.cs (disallowed origin refused) |  |  |
| AGW-MCP-003 | MCP 2026-07-28 conformance suite (discover, version errors, header mirroring) | Implemented | tests/M365Gateway.Tests/McpConformanceTests.cs (discover, version errors, header mirroring); commit d4f17fd | Cases suffixed _UNSURE in that file assert observed SDK behaviour that was not confirmed against the specification. |  |
| AGW-MCP-005 | MCP resources for file and site metadata | Implemented | src/M365Gateway.Server/Mcp/McpGatewayEndpoint.cs (ListResourcesHandler, ReadResourceHandler); tests/M365Gateway.Tests/RemainingFeaturesTests.cs | Policy-enforced read-only resources (`m365://gateway/*`, `m365://sites/*`, `m365://files/*`). |  |
| AGW-MCP-006 | MCP prompts (curated, read-only task templates) | Implemented | src/M365Gateway.Server/Mcp/McpGatewayEndpoint.cs (ListPromptsHandler, GetPromptHandler); tests/M365Gateway.Tests/RemainingFeaturesTests.cs | Three curated read-only task templates. |  |
| AGW-MCP-007 | Progress notifications for long tool calls | Implemented | src/M365Gateway.Server/Mcp/McpGatewayEndpoint.cs (ProgressToken / notifications/progress around pipeline execution) | Emits start/finish progress when caller supplies a progressToken. |  |
| AGW-MCP-008 | Change notifications when an agent’s visible tool list changes | Implemented | src/M365Gateway.Infrastructure/Tools/ToolListChangeTracker.cs; tests/M365Gateway.Tests/NotImplementedFeaturesTests.cs | Stateless monotonic version tracker for visible tool-list changes. | — |
| AGW-MCP-011 | Real-client compatibility run in CI | Partial | .github/workflows/ci.yml (bridge tests and the stdio-bridge Playwright spec use the MCP SDK) | CI runs no real client; scripts/verify-clients.mjs is local only. | code, infrastructure |

### Tool contracts (TOOL)

| ID | Feature | State | Evidence | Missing or note | Blocker |
|---|---|---|---|---|---|
| AGW-TOOL-002 | Per-tool semantic versions that change with contract changes | Implemented | src/M365Gateway.Infrastructure/Tools/ToolContractFingerprint.cs; tests/M365Gateway.Tests/RemainingFeaturesTests.cs | Deterministic SHA-256 contract fingerprint + SemVer validation across all catalog tools. |  |
| AGW-TOOL-003 | Policy argument constraints (recipient domains, site/team allowlists, ranges) | Implemented | src/M365Gateway.Infrastructure/Policy/ArgumentConstraintEvaluator.cs; tests/M365Gateway.Tests/PolicyConstraintEndToEndTests.cs; commits 9648417, 54dd7e9 | Recipient domains and counts, identifier allowlists and date ranges. The built-in policy templates set none, and the console builder loses them (see Open defects). |  |
| AGW-TOOL-004 | Mark Microsoft 365 content in tool output as untrusted | Implemented | src/M365Gateway.Infrastructure/Tools/ToolCatalog.cs (ContentTrust); tests/M365Gateway.Tests/PromptInjectionEndToEndTests.cs; commit a9d2999 | The label is per result (meta.contentTrust), not per field. |  |
| AGW-TOOL-005 | Per-connection tool readiness preflight (consent and permission check) | Partial | src/M365Gateway.Infrastructure/Tools/ToolReadinessPreflight.cs; tests/M365Gateway.Tests/ToolReadinessPreflightTests.cs; commit f3103b6 | Application roles are checked. Delegated and on-behalf-of consent is reported unknown. | code, decision, live tenant |
| AGW-TOOL-006 | Opaque pagination cursors for list tools | Implemented | src/M365Gateway.Infrastructure/Providers/PaginationCursors.cs; tests/M365Gateway.Tests/PaginationCursorTests.cs; commit d1a4c0d |  |  |
| AGW-TOOL-007 | Tool deprecation and sunset metadata | Implemented | tests/M365Gateway.Tests/ToolDeprecationTests.cs; docs/API.md; commit b01a1b8 |  |  |
| AGW-TOOL-008 | Recorded-response contract tests for every Graph tool | Implemented | tests/M365Gateway.Tests/GraphRecordedResponseContractTests.cs (fails if a Graph tool has no recording); commit 1279d25 | Recordings are fixtures, not captures checked against a live tenant. |  |
| AGW-TOOL-009 | Provider SDK for third-party Microsoft providers | Implemented | src/M365Gateway.Core/Providers/IProviderExtension.cs; src/M365Gateway.Infrastructure/Providers/ProviderRegistry.cs (RegisterExtension); tests/M365Gateway.Tests/NotImplementedFeaturesTests.cs | — | — |
| AGW-TOOL-010 | Generated tool reference docs from the catalogue | Implemented | src/M365Gateway.Infrastructure/Tools/ToolReferenceRenderer.cs; tests/M365Gateway.Tests/ToolReferenceDocumentTests.cs; commit 9eae99a |  |  |

### Microsoft Graph (GRAPH)

| ID | Feature | State | Evidence | Missing or note | Blocker |
|---|---|---|---|---|---|
| AGW-GRAPH-002 | Honour Retry-After; bounded jittered retry for reads only | Implemented | src/M365Gateway.Infrastructure/Providers/GraphRetryPolicy.cs; tests/M365Gateway.Tests/GraphResilienceTests.cs; commit cacfbe3 |  |  |
| AGW-GRAPH-003 | Pass client-request-id and capture Graph request-id | Implemented | src/M365Gateway.Infrastructure/Providers/GraphTransport.cs; commit cb547f4 |  |  |
| AGW-GRAPH-004 | Microsoft Search API for files across SharePoint and OneDrive | Implemented | src/M365Gateway.Infrastructure/Providers/GraphMicrosoft365Provider.cs (POST /search/query); tests/M365Gateway.Tests/SharePointFileSearchTests.cs; commit e325bc9 | Not run against a live tenant. |  |
| AGW-GRAPH-005 | Graph JSON batching for multi-item reads | Implemented | src/M365Gateway.Infrastructure/Providers/GraphBatchClient.cs; tests/M365Gateway.Tests/RemainingFeaturesTests.cs | Bounded GET-only `$batch` (max 20 requests, path-traversal guarded). |  |
| AGW-GRAPH-006 | People and user lookup tool (User.ReadBasic.All / People.Read) | Implemented | tests/M365Gateway.Tests/LookupToolEndToEndTests.cs (m365_find_people); commit d92c6b7 |  |  |
| AGW-GRAPH-007 | Planner task read tool | Implemented | tests/M365Gateway.Tests/PlannerTaskEndToEndTests.cs; commit 6421bce |  |  |
| AGW-GRAPH-008 | Planner task create (approval) | Implemented | tests/M365Gateway.Tests/PlannerTaskCreateEndToEndTests.cs; commit 5403822 |  |  |
| AGW-GRAPH-009 | Group membership read | Implemented | tests/M365Gateway.Tests/GroupMembershipEndToEndTests.cs; commit 404c3e6 |  |  |
| AGW-GRAPH-010 | Graph error detail mapping with inner error codes | Implemented | src/M365Gateway.Infrastructure/Providers/GraphMicrosoft365Provider.cs (ExtractGraphErrorCode + MapGraphError); tests/M365Gateway.Tests/RemainingFeaturesTests.cs | Maps OData error & innerError codes to safe gateway codes. |  |

### Work IQ (WIQ)

| ID | Feature | State | Evidence | Missing or note | Blocker |
|---|---|---|---|---|---|
| AGW-WIQ-001 | Work IQ MCP as an upstream provider behind gateway policy (delegated only) | Partial | src/M365Gateway.Infrastructure/WorkIq/WorkIqToolProvider.cs; src/M365Gateway.Infrastructure/Admin/RegistryService.cs (workiq connection creation gated on Gateway:WorkIq:Enabled); tests/M365Gateway.Tests/WorkIqEndToEndTests.cs; tests/M365Gateway.Tests/PartialItemsTests.cs; commits 15b0fbd, 1776ec1 | Provider, tools, and preview-gated admin workiq connection creation are implemented and tested offline. Nothing has run against a live Work IQ tenant. | live tenant |
| AGW-WIQ-002 | Tenant capability detection (enablement, policy toggle, licence prerequisites) | Not implemented | src/M365Gateway.Infrastructure/Admin/TenantCapabilityReport.cs (work_iq_enablement: not_checked); commit 7ab3687 | No documented endpoint reports tenant enablement, per the commit and docs/research/WORK_IQ_LIMITATIONS.md. | live tenant, decision |
| AGW-WIQ-003 | Pin Work IQ tools to a reviewed allowlist; never auto-expose discovered tools | Partial | src/M365Gateway.Infrastructure/WorkIq/WorkIqToolCatalog.cs; tests/M365Gateway.Tests/WorkIqToolCatalogTests.cs; commit 956fc5e | Names are pinned and only reviewed names are called. No reviewed schema hash, which needs a live tools/list capture. | code, live tenant |
| AGW-WIQ-004 | Work IQ retrieve behind a preview flag | Implemented | src/M365Gateway.Infrastructure/Configuration/PreviewFeatures.cs; tests/M365Gateway.Tests/WorkIqToolWiringTests.cs; commit b1f8910 | Off by default; not run live. |  |
| AGW-WIQ-005 | Work IQ usage visibility that links to Microsoft cost tools | Implemented | src/M365Gateway.Server/Endpoints/AdminEndpoints.cs (GET /api/admin/workiq/usage); tests/M365Gateway.Tests/NotImplementedFeaturesTests.cs | Reports observed gateway call counts and links to Microsoft 365 Admin Center billing without estimating currency costs. | — |

### SharePoint and OneDrive (SPO)

| ID | Feature | State | Evidence | Missing or note | Blocker |
|---|---|---|---|---|---|
| AGW-SPO-003 | Sites.Selected for application mode | Partial | tests/M365Gateway.Tests/SitesSelectedTests.cs; src/M365Gateway.Infrastructure/Tools/ToolExecutionPipeline.cs (SelectedSiteIds pre-call allowlist); tests/M365Gateway.Tests/PartialItemsTests.cs; commit e325bc9 | Sites.Selected connection flag, unsupported-tool hiding, and Gateway:SharePoint:SelectedSiteIds pre-call allowlist denial are implemented and tested. Per-site Graph behaviour is unverified in a live tenant. | live tenant |
| AGW-SPO-004 | List and list-item read | Implemented | tests/M365Gateway.Tests/SharePointListEndToEndTests.cs; commit de115fc |  |  |
| AGW-SPO-005 | File text retrieval with size caps and label checks | Implemented | tests/M365Gateway.Tests/FileTextEndToEndTests.cs; commit d3dfc7a | Behind a flag; not run live. |  |
| AGW-SPO-006 | File create/upload (approval) | Implemented | tests/M365Gateway.Tests/FileUploadEndToEndTests.cs; commit 37089bb | Behind a flag; not run live. |  |
| AGW-SPO-007 | Sensitivity label awareness for file reads | Implemented | src/M365Gateway.Infrastructure/Providers/SensitivityLabels.cs; tests/M365Gateway.Tests/SensitivityLabelTests.cs; commit 50d6680 | Blocks only the label IDs an operator lists (empty by default); not run live. |  |
| AGW-SPO-008 | Version history read | Implemented | src/M365Gateway.Infrastructure/Tools/ToolCatalog.cs (m365_list_file_versions); MockMicrosoft365Provider.cs; GraphMicrosoft365Provider.cs; tests/M365Gateway.Tests/NotImplementedFeaturesTests.cs | — | — |

### Mail, calendar and Teams (TMO)

| ID | Feature | State | Evidence | Missing or note | Blocker |
|---|---|---|---|---|---|
| AGW-TMO-003 | Create mail draft (reversible alternative to send) | Implemented | src/M365Gateway.Infrastructure/Tools/ToolCatalog.cs (m365_create_mail_draft); MockMicrosoft365Provider.cs; GraphMicrosoft365Provider.cs; tests/M365Gateway.Tests/NotImplementedFeaturesTests.cs | — | — |
| AGW-TMO-004 | Teams and channel discovery | Implemented | tests/M365Gateway.Tests/LookupToolEndToEndTests.cs (teams and channels); commit d92c6b7 |  |  |
| AGW-TMO-005 | Free/busy and meeting time suggestions | Implemented | tests/M365Gateway.Tests/FreeBusyEndToEndTests.cs; commit a35850c |  |  |
| AGW-TMO-006 | Meeting creation (approval) | Implemented | tests/M365Gateway.Tests/MeetingCreateEndToEndTests.cs; commit 3458f6a | Not run live. |  |
| AGW-TMO-007 | Mail body retrieval (opt-in, sanitized) | Implemented | tests/M365Gateway.Tests/MailBodyEndToEndTests.cs; commit fc6d5ab | Off by default. |  |
| AGW-TMO-008 | Teams chat message read | Implemented | src/M365Gateway.Infrastructure/Tools/ToolCatalog.cs (m365_list_chat_messages); MockMicrosoft365Provider.cs; GraphMicrosoft365Provider.cs; tests/M365Gateway.Tests/NotImplementedFeaturesTests.cs | — | — |

### Policy (POL)

| ID | Feature | State | Evidence | Missing or note | Blocker |
|---|---|---|---|---|---|
| AGW-POL-003 | Policy rules that require approval (reads, users, resources) | Implemented | tests/M365Gateway.Tests/PolicyConstraintEndToEndTests.cs; src/M365Gateway.Infrastructure/Policy/BuiltInPolicyEvaluator.cs; commit 54dd7e9 | The console builder cannot keep this effect (see Open defects). |  |
| AGW-POL-004 | Two-person review for policy changes | Implemented | src/M365Gateway.Infrastructure/Admin/PolicyChangeService.cs; tests/M365Gateway.Tests/PolicyChangeReviewTests.cs; commit d1b3d23 |  |  |
| AGW-POL-005 | Saved policy test scenarios run on every save | Implemented | tests/M365Gateway.Tests/PolicyScenarioTests.cs; commit 783a2ec |  |  |
| AGW-POL-006 | Policy version diff view | Implemented | src/M365Gateway.Infrastructure/Policy/PolicyVersionDiff.cs; tests/M365Gateway.Tests/PolicyVersionDiffTests.cs; commit 783a2ec |  |  |
| AGW-POL-007 | Tool-level kill switch across all policies | Implemented | src/M365Gateway.Infrastructure/Tools/ToolExecutionPipeline.cs (tool_disabled); tests/M365Gateway.Tests/EmergencyControlsTests.cs; commit ba4234e |  |  |
| AGW-POL-008 | Entra group targeting in policy rules | Implemented | tests/M365Gateway.Tests/PolicyGroupTests.cs; commit b0fdd4c | Groups come from the token claim, so Mode A, agent-key and group-overage callers have unknown groups. No console field (see Open defects). |  |
| AGW-POL-009 | Decision explanations (matched rule, unmet conditions) | Implemented | src/M365Gateway.Infrastructure/Policy/PolicyExplanation.cs (unmet conditions); tests/M365Gateway.Tests/PolicyExplanationTests.cs; commit 783a2ec |  |  |
| AGW-POL-010 | Parse-once policy cache keyed by policy version | Implemented | src/M365Gateway.Infrastructure/Policy/PolicyDocumentCache.cs; tests/M365Gateway.Tests/PolicyDocumentCacheTests.cs; commit 783a2ec |  |  |

### Approvals (APR)

| ID | Feature | State | Evidence | Missing or note | Blocker |
|---|---|---|---|---|---|
| AGW-APR-002 | Block self-approval (approver must differ from requesting user) | Implemented | src/M365Gateway.Infrastructure/Approvals/ApprovalService.cs (IsSelfApproval); tests/M365Gateway.Tests/ApproverRoleTests.cs; commit 77b2507 |  |  |
| AGW-APR-003 | Cap pending approvals per agent and per user | Implemented | src/M365Gateway.Infrastructure/Approvals/ApprovalService.cs; commits 784b47a, 8193f5e |  |  |
| AGW-APR-004 | Approval notifications (email, Teams webhook, generic webhook) | Partial | src/M365Gateway.Infrastructure/Notifications/ApprovalWebhookSender.cs; tests/M365Gateway.Tests/ApprovalWebhookTests.cs; commit f7bda85 | Generic and Teams webhooks work. No email notification. | code, decision |
| AGW-APR-005 | Requester self-confirmation path for low-risk delegated writes | Not implemented | src/M365Gateway.Infrastructure/Approvals/ApprovalService.cs (decisions need Administrator or Approver) | Requester self-confirmation; it depends on browser sign-in (AUTH-017). | code, console, live tenant |
| AGW-APR-006 | Rich approval preview (rendered email, external-recipient warning, diff) | Implemented | apps/admin-console/src/pages/ApprovalsPage.tsx (ArgumentReview and ExternalRecipientWarning) | — | — |
| AGW-APR-007 | Approval delegation and escalation | Implemented | src/M365Gateway.Infrastructure/Approvals/ApprovalExpiryWorker.cs; ApprovalService.cs (DelegateAsync); AdminEndpoints.cs (POST /api/admin/approvals/{id}/delegate); commit e173254 | — | — |
| AGW-APR-008 | Two-approver rule for high-risk tools | Implemented | tests/M365Gateway.Tests/TwoApproverHttpTests.cs; commit 6abe05b | Off by default. The console does not show how many approvals are recorded. |  |
| AGW-APR-009 | Indeterminate-write reconciliation workflow | Implemented | src/M365Gateway.Server/Endpoints/AdminEndpoints.cs (POST /approvals/{id}/reconcile); tests/M365Gateway.Tests/ApprovalReconciliationTests.cs; commit 93a3939 | API only: the console has no reconcile action. |  |
| AGW-APR-010 | Approvals through Teams Adaptive Cards | Partial | src/M365Gateway.Infrastructure/Notifications/ApprovalWebhookPayload.cs (Adaptive Card) | The card only notifies. Deciding inside Teams needs a bot registration and Teams SSO. | code, infrastructure, live tenant |

### Security (SEC)

| ID | Feature | State | Evidence | Missing or note | Blocker |
|---|---|---|---|---|---|
| AGW-SEC-001 | Admin RBAC: Administrator, Approver, Auditor, Operator | Partial | tests/M365Gateway.Tests/AdminRouteRoleMatrixTests.cs; commits 4c19d17, 64782cc | Four roles exist. The inventory gives Operator session revocation and emergency stop; both routes are Administrator only. | code, decision |
| AGW-SEC-002 | Bootstrap key retirement once an Entra admin exists | Implemented | src/M365Gateway.Infrastructure/Security/BootstrapAdminProvider.cs (RetireOnEntraAdmin); GatewayAuthenticationHandler.cs; tests/M365Gateway.Tests/NotImplementedFeaturesTests.cs; commit 4cb6fc8 | — | — |
| AGW-SEC-005 | Secret scanning in CI (gitleaks or equivalent) | Implemented | .github/workflows/security.yml (gitleaks); commit 4e71d99 |  |  |
| AGW-SEC-006 | Signed container images with provenance attestations | Implemented | .github/workflows/release.yml (cosign and provenance); commit c4a41a5 | The publish path has not been run. |  |
| AGW-SEC-007 | Publish SBOM with releases | Implemented | .github/workflows/release.yml; scripts/verify-sbom.mjs; commit bc286fd | No release has published one yet. |  |
| AGW-SEC-008 | Independent penetration test and threat-model review | Not implemented | docs/security/SECURITY_REVIEW.md (internal review) | No independent penetration test or independent threat-model review. | decision |
| AGW-SEC-009 | Security alerting (auth-failure spikes, denial spikes, approval anomalies) | Implemented | deploy/observability/prometheus-alerts.yaml; scripts/verify-deploy.mjs; commits 20e5e85, 7b27830 | Rules were never loaded into Prometheus; thresholds are starting points. |  |
| AGW-SEC-010 | Prompt-injection test corpus for tool outputs | Implemented | tests/M365Gateway.Tests/PromptInjectionBoundaryTests.cs; PromptInjectionEndToEndTests.cs | A five-string corpus; end to end it drives one read tool. |  |
| AGW-SEC-011 | PII minimisation and retention for audit identity fields | Implemented | src/M365Gateway.Infrastructure/Audit/AuditIdentityRetention.cs; AuditService.cs (Pseudonymize and PseudonymizeActorId); tests/M365Gateway.Tests/NotImplementedFeaturesTests.cs; commit 7c56726 | — | — |
| AGW-SEC-012 | Pre-authentication request limiting per client IP | Implemented | src/M365Gateway.Server/Middleware/PreAuthenticationRateLimitMiddleware.cs; tests/M365Gateway.Tests/PreAuthenticationRateLimitTests.cs; commit c91cc91 |  |  |

### Observability and audit (OBS)

| ID | Feature | State | Evidence | Missing or note | Blocker |
|---|---|---|---|---|---|
| AGW-OBS-002 | Scalable audit chain (checkpoints, signed anchors, incremental verify) | Implemented | src/M365Gateway.Infrastructure/Audit/AuditCheckpointService.cs; tests/M365Gateway.Tests/AuditCheckpointTests.cs; commit aa3a530 | Checkpoint signing is opt-in. |  |
| AGW-OBS-003 | Stream audit events to SIEM (OTLP logs, syslog, Sentinel) | Partial | src/M365Gateway.Infrastructure/Audit/AuditSiemDeliverer.cs (OTLP/HTTP logs); src/M365Gateway.Infrastructure/Audit/AuditSyslogFormatter.cs (RFC 5424 syslog export via /api/admin/audit/export?format=syslog); tests/M365Gateway.Tests/AuditSiemTests.cs; tests/M365Gateway.Tests/PartialItemsTests.cs; commit 80f0052 | OTLP/HTTP log streaming and RFC 5424 syslog export are implemented and tested. No live SIEM or Sentinel ingestion run has been executed. | infrastructure |
| AGW-OBS-004 | Audit retention, archival and pruning with chain continuity | Implemented | tests/M365Gateway.Tests/AuditRetentionTests.cs; commit aa3a530 | Off by default. |  |
| AGW-OBS-005 | OpenTelemetry spans for policy, token, approval and provider stages | Implemented | src/M365Gateway.Infrastructure/Tools/ToolExecutionPipeline.cs (`tool.policy`, `tool.approval`, `tool.token`, `tool.provider` child spans) |  |  |
| AGW-OBS-006 | Dashboard and alert bundle (Grafana JSON, Azure Monitor workbook) | Implemented | deploy/observability/grafana-dashboard.json; deploy/observability/azure-monitor-workbook.json; commit 20e5e85 | — | — |
| AGW-OBS-007 | Streaming NDJSON audit export with cursor | Implemented | tests/M365Gateway.Tests/AuditExportStreamTests.cs; commit f884a3c |  |  |

### Admin console (ADM)

| ID | Feature | State | Evidence | Missing or note | Blocker |
|---|---|---|---|---|---|
| AGW-ADM-002 | Policy Studio structured rule builder with JSON as advanced mode | Partial | apps/admin-console/src/pages/PoliciesPage.tsx (PolicyBuilder); apps/admin-console/src/lib/policyBuilder.ts | The builder keeps constraints and groups unchanged but has no inputs for editing them. | console |
| AGW-ADM-003 | Connection setup wizard with consent checklist and live test | Partial | apps/admin-console/src/pages/ConnectionsPage.tsx (test configuration, tool readiness, consent notes) | No setup wizard or consent checklist, and no live test for delegated connections. | console, live tenant |
| AGW-ADM-004 | Authentication troubleshooter (decoded claims, aud/scp/roles checks, no secrets) | Implemented | src/M365Gateway.Infrastructure/Admin/TokenTroubleshooter.cs; AdminEndpoints.cs (POST /api/admin/diagnostics/inspect-token); tests/M365Gateway.Tests/NotImplementedFeaturesTests.cs | — | — |
| AGW-ADM-005 | Effective-access view per agent (tools × mode × consent × policy) | Partial | src/M365Gateway.Infrastructure/Admin/AgentEffectiveAccessService.cs; tests/M365Gateway.Tests/AgentEffectiveAccessTests.cs; commit 144f475 | Tools, mode and policy are shown. Delegated consent is unknown. | code, decision, live tenant |
| AGW-ADM-006 | Tenant view (connections, agents and sessions per tenant) | Not implemented | apps/admin-console/src/pages (no tenant view) | Connections, agents and sessions per tenant. | console |
| AGW-ADM-007 | Entity search in the command palette | Not implemented | apps/admin-console/src/components/CommandPalette.tsx (pages and actions) | Search over agents, policies and tools. | console |
| AGW-ADM-008 | Editable runtime settings in the console | Won't | apps/admin-console/src/pages/SettingsPage.tsx (read-only) |  |  |

### Console UX and accessibility (UX)

| ID | Feature | State | Evidence | Missing or note | Blocker |
|---|---|---|---|---|---|
| AGW-UX-001 | Move styling to Fluent tokens and makeStyles; remove hard-coded colours | Partial | apps/admin-console/src/styles.css (Fluent token variables, no hex colours); commit f5bc7a4 | Colours and tokens are done. Styling is still a global stylesheet, not makeStyles. | console |
| AGW-UX-002 | Windows high contrast / forced-colors support | Implemented | apps/admin-console/src/styles.css (forced-colors block); apps/admin-console/e2e/forced-colors.spec.ts; commit e9bbbc5 | Checked under emulation only, not in Windows high contrast. |  |
| AGW-UX-003 | Fluent Table/DataGrid with sorting, sizing and keyboard navigation | Partial | apps/admin-console/src/pages/AgentsPage.tsx (Fluent Table with sorting) | Tables use Fluent Table; only Agents sorts. No column sizing or grid keyboard navigation. | console |
| AGW-UX-004 | Fix shell layout: full-height navigation rail | Implemented | apps/admin-console/src/styles.css (.sidebar is fixed, top to bottom); docs/screenshots/07-security-light.png; commit f5bc7a4 |  |  |
| AGW-UX-005 | Action-first Overview (needs attention, posture, recent failures) | Partial | apps/admin-console/src/pages/OverviewPage.tsx | Attention panel covers approvals only. No posture summary or recent-failure list; the cost panel remains. | console |
| AGW-UX-006 | One provenance-badge pattern instead of repeated disclaimers | Implemented | apps/admin-console/src/components/Feedback.tsx (ProvenanceBadge) | — | — |
| AGW-UX-007 | Loading, empty and error state system (skeletons, retry) | Implemented | apps/admin-console/src/components/Primitives.tsx (TableSkeleton); apps/admin-console/src/components/Feedback.tsx (ErrorPanel with retry, EmptyPanel); commit f5bc7a4 |  |  |
| AGW-UX-008 | Manual screen-reader and keyboard audit (NVDA, JAWS, VoiceOver) | Not implemented | docs/design/ACCESSIBILITY_REVIEW.md (states no screen-reader session was run) | Manual NVDA, JAWS and VoiceOver audit by a person. | decision, infrastructure |
| AGW-UX-009 | Reduced-motion coverage | Implemented | apps/admin-console/src/styles.css (reduced-motion rule over all elements and pseudo-elements) |  |  |
| AGW-UX-010 | Localization readiness (string extraction) | Not implemented | apps/admin-console/src/lib/format.ts (locale formatting only) | String extraction. | console |

### Operations and deployment (OPS)

| ID | Feature | State | Evidence | Missing or note | Blocker |
|---|---|---|---|---|---|
| AGW-OPS-001 | Container build and smoke test executed in CI | Implemented | .github/workflows/ci.yml (container-smoke); commit e0e2ab4 | CI results were not inspected. |  |
| AGW-OPS-002 | Helm install test on kind in CI | Implemented | .github/workflows/ci.yml (helm-kind-install); commit 414c8a2 | CI results were not inspected. |  |
| AGW-OPS-003 | PostgreSQL persistence | Not implemented | src/M365Gateway.Infrastructure/Data/GatewayDbContext.cs (SQLite migrations only) | PostgreSQL provider and migrations. | code, decision |
| AGW-OPS-004 | Distributed rate limits and Mode A refresh lock | Not implemented | src/M365Gateway.Infrastructure/RateLimiting/InMemoryRateLimiter.cs; Security/DelegatedSessionRefreshLock.cs | Shared rate limits and refresh lock. | code, decision, infrastructure |
| AGW-OPS-005 | Multi-replica high availability | Not implemented | deploy/helm/m365-agent-gateway/values.schema.json (single replica) | Multi-replica operation; depends on OPS-003 and OPS-004. | code, infrastructure |
| AGW-OPS-006 | Reverse-proxy and TLS reference configs | Implemented | deploy/reverse-proxy/Caddyfile.example; nginx.conf.example; commit 4c31571 | Not run behind a live proxy. |  |
| AGW-OPS-007 | Azure reference deployment (Container Apps, managed identity, Key Vault) | Implemented | deploy/azure/main.bicep; commit 5ed9bc6 | Never deployed. |  |
| AGW-OPS-008 | Kubernetes egress NetworkPolicy to Entra, Graph and OPA only | Implemented | deploy/helm/m365-agent-gateway/templates/networkpolicy.yaml; commit 97dba0b | Opt-in; the operator supplies address ranges. |  |

### Performance (PERF)

| ID | Feature | State | Evidence | Missing or note | Blocker |
|---|---|---|---|---|---|
| AGW-PERF-001 | Load and soak test harness with published SLOs | Partial | scripts/load/mcp-load.mjs; docs/PERFORMANCE.md; commit 9f50419 | Harness and sample numbers exist. No service-level objective is published and no soak run is recorded. | decision, infrastructure |
| AGW-PERF-002 | Remove global audit semaphore from the hot path | Implemented | src/M365Gateway.Infrastructure/Audit/AuditService.cs (AuditChainGate shared appends); tests/M365Gateway.Tests/AuditAppendConcurrencyTests.cs; commit edd4499 | Falls back to the exclusive gate after conflicts and inside transactions. |  |
| AGW-PERF-003 | Cache agent/connection/policy lookups with version invalidation | Implemented | src/M365Gateway.Infrastructure/Tools/RegistryCache.cs; src/M365Gateway.Server/Authentication/GatewayAuthenticationHandler.cs; tests/M365Gateway.Tests/RegistryCacheTests.cs | Covers agent-key, delegated-session, pipeline, and Entra token auth lookups. |  |
| AGW-PERF-004 | Per-agent in-flight concurrency limit | Implemented | src/M365Gateway.Infrastructure/RateLimiting/AgentConcurrencyLimiter.cs; tests/M365Gateway.Tests/AgentConcurrencyTests.cs; commit 03246e7 | Off by default. |  |
| AGW-PERF-005 | Per-connection circuit breaker during Graph outages | Implemented | src/M365Gateway.Infrastructure/Providers/GraphCircuitBreaker.cs; tests/M365Gateway.Tests/GraphCircuitBreakerTests.cs; commit ce9403b |  |  |
| AGW-PERF-006 | SocketsHttpHandler with pooled connection lifetime for Graph | Implemented | src/M365Gateway.Infrastructure/Providers/GraphMicrosoft365Provider.cs (SocketsHttpHandler, PooledConnectionLifetime = 2 min) |  |  |

### Developer experience (DX)

| ID | Feature | State | Evidence | Missing or note | Blocker |
|---|---|---|---|---|---|
| AGW-DX-001 | One-command demo (compose up with mock provider) | Implemented | deploy/docker-compose.demo.yml | Runs synthetic Development mock gateway with BuiltIn policy engine and zero external certs/secrets. |  |
| AGW-DX-002 | OpenAPI document for the admin API | Implemented | tests/M365Gateway.Tests/AdminOpenApiTests.cs; commit c51ef21 |  |  |
| AGW-DX-003 | CLI for agents, keys, policy tests and client configs | Implemented | scripts/gateway-cli.mjs | Zero-dependency Node CLI for health, agents, key rotation, policy simulation, and client configs. |  |
| AGW-DX-004 | Mock provider fault injection (403, 404, 429, timeout, indeterminate) | Implemented | src/M365Gateway.Infrastructure/Providers/MockMicrosoft365Provider.cs (MockFaultSettings); tests/M365Gateway.Tests/RemainingFeaturesTests.cs | Opt-in per-tool or wildcard deterministic fault injection. |  |
| AGW-DX-005 | Troubleshooting guide indexed by error code | Implemented | docs/TROUBLESHOOTING.md; src/M365Gateway.Core/Tools/ErrorCodeCatalog.cs | Indexed by stable error code with retryability and remediation. |  |
| AGW-DX-006 | Dev container | Implemented | .devcontainer/devcontainer.json | .NET 10 + Node 22 + pnpm + OPA/Helm bootstrap. |  |

### Open source and process (OSS)

| ID | Feature | State | Evidence | Missing or note | Blocker |
|---|---|---|---|---|---|
| AGW-OSS-001 | Release automation (tags, notes, artifacts) | Implemented | .github/workflows/release.yml; docs/RELEASING.md; commit c4a41a5 | The publish path has not been run. |  |
| AGW-OSS-002 | Versioning and compatibility policy for tool contracts and admin API | Implemented | docs/VERSIONING.md; docs/API.md (tool deprecation metadata) | — | — |
| AGW-OSS-003 | Issue and pull-request templates | Implemented | .github/ISSUE_TEMPLATE/bug_report.yml; .github/pull_request_template.md; commit 6efda90 |  |  |
| AGW-OSS-004 | Documentation consolidation and single status source | Partial | docs/IMPLEMENTATION_STATUS.md; commit ffc5e76 | README.md, FEATURES.md, GATES.md, QUALITY_SCORECARD.md, ROADMAP.md and two feature inventories still carry status claims. | code, decision |
| AGW-OSS-005 | Consolidate verification scripts and regex-based doc checks | Implemented | scripts/verify.mjs; scripts/lib/doc-assertions.mjs; scripts/test/doc-assertions.test.mjs | Unified runner (`--suite`, `--all`) plus structural doc assertions. |  |
| AGW-OSS-006 | "Adding a tool" contributor checklist | Implemented | CONTRIBUTING.md (Adding a tool checklist) |  |  |

### Innovation features (INNO)

| ID | Feature | State | Evidence | Missing or note | Blocker |
|---|---|---|---|---|---|
| AGW-INNO-001 | Interactive permission graph (agent → tool → permission → consent → policy) | Not implemented | apps/admin-console/src/pages (no graph view); effective access is tabular | Interactive permission graph. | console |
| AGW-INNO-002 | Policy impact analysis ("what changes if I save this") | Implemented | src/M365Gateway.Infrastructure/Admin/PolicyImpactService.cs; apps/admin-console/src/pages/PoliciesPage.tsx (previewImpact); commit 783a2ec |  |  |
| AGW-INNO-003 | Least-privilege recommendations from audit history | Implemented | src/M365Gateway.Infrastructure/Admin/LeastPrivilegeAdvisor.cs; AdminEndpoints.cs (GET /api/admin/agents/{id}/recommendations); tests/M365Gateway.Tests/NotImplementedFeaturesTests.cs | — | — |
| AGW-INNO-004 | Tenant capability discovery report | Partial | src/M365Gateway.Infrastructure/Admin/TenantCapabilityReport.cs; tests/M365Gateway.Tests/CapabilityReportTests.cs; commit a2e804b | API only. Consent, licences and Work IQ enablement are reported not_checked. | code, console, live tenant |
| AGW-INNO-005 | MCP compatibility self-test report | Implemented | src/M365Gateway.Infrastructure/Admin/McpCompatibilitySelfTest.cs; AdminEndpoints.cs (GET /api/admin/diagnostics/mcp-selftest); tests/M365Gateway.Tests/NotImplementedFeaturesTests.cs | — | — |
| AGW-INNO-006 | Per-correlation activity timeline (request → policy → approval → Graph) | Implemented | src/M365Gateway.Server/Endpoints/AdminEndpoints.cs (GET /api/admin/audit?correlationId=... and GET /api/admin/audit/timeline/{correlationId}); tests/M365Gateway.Tests/NotImplementedFeaturesTests.cs | — | — |
| AGW-INNO-007 | Security posture report (Zero Trust checklist from configuration) | Implemented | src/M365Gateway.Infrastructure/Admin/ZeroTrustPostureReport.cs; src/M365Gateway.Server/Endpoints/AdminEndpoints.cs (GET /api/admin/security/posture); apps/admin-console/src/pages/SecurityPage.tsx; tests/M365Gateway.Tests/PartialItemsTests.cs | — | — |
| AGW-INNO-008 | Behavioural anomaly detection for agents | Won't | src/M365Gateway.Infrastructure/Observability/GatewayTelemetry.cs (counters only) |  |  |
| AGW-INNO-009 | LLM-generated policy recommendations | Won't | src/M365Gateway.Infrastructure/Admin (no model integration) |  |  |
| AGW-INNO-010 | Agent cost attribution in currency | Won't | apps/admin-console/src/pages/OverviewPage.tsx (states billing is not metered) |  |  |

### Explicitly not planned (WONT)

| ID | Feature | State | Evidence | Missing or note | Blocker |
|---|---|---|---|---|---|
| AGW-WONT-001 | Raw or unrestricted Microsoft Graph proxy tool | Won't | src/M365Gateway.Infrastructure/Tools/ToolCatalog.cs (named operations only) |  |  |
| AGW-WONT-002 | Aggregating arbitrary third-party MCP servers | Won't | src/M365Gateway.Infrastructure/Providers/ProviderRegistry.cs (no aggregation) |  |  |
| AGW-WONT-003 | Application-only Work IQ or application-only mail send | Won't | src/M365Gateway.Infrastructure/Tools/ToolCatalog.cs (Work IQ and send mail are delegated only) |  |  |
| AGW-WONT-004 | Graph change notifications and delta sync | Won't | src/M365Gateway.Infrastructure/Providers (no delta or subscription code) |  |  |
| AGW-WONT-005 | File delete and sharing-link creation tools | Won't | src/M365Gateway.Infrastructure/Tools/ToolCatalog.cs (no delete or sharing-link tool) |  |  |
| AGW-WONT-006 | Agent orchestration, planning or memory features | Won't | src/M365Gateway.Infrastructure/ (no orchestration or memory) |  |  |
| AGW-WONT-007 | Full A2A protocol server | Won't | src/M365Gateway.Server/Program.cs (no A2A endpoint) |  |  |
| AGW-WONT-008 | Admin-authored arbitrary Rego and OPA bundle management | Won't | src/M365Gateway.Server/Endpoints/AdminEndpoints.cs (no Rego authoring) |  |  |
| AGW-WONT-009 | MCP elicitation as a substitute for human approval | Won't | src/M365Gateway.Infrastructure/Approvals/ApprovalService.cs (human decision in the gateway) |  |  |
| AGW-WONT-010 | Reimplementing Entra features (own user directory, own MFA, own consent) | Won't | src/M365Gateway.Server/Authentication/GatewayAuthenticationHandler.cs (Entra tokens only) |  |  |
