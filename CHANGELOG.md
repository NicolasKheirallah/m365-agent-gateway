# Changelog

All notable changes to this project are documented here. Format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/). The project uses alpha versions; APIs,
schemas, and behavior may change. This is **not** a production release.

## [Unreleased]

### Breaking

- **New and rotated agent keys now expire after 90 days by default.** Each agent key gets its own expiry when it is created or rotated (`keyLifetimeDays`, 1 to 3650 days; never beyond `Gateway:AgentKeys:MaxAgeDays` when that is set). An expired key is refused with the generic `401` and audited as `agent_key_expired`. Existing agents are not expired by this change: their current keys have no per-key expiry, so only the global limit applies to them until they are rotated. Automation that creates or rotates agent keys must rotate before the lifetime ends or send `keyLifetimeDays`. See docs/API.md, "Agent key expiry".
- Production refuses to start until an administrator tenant (`Gateway:Entra:AdminTenantIds`), a key-ring
  certificate (`Gateway:DataProtection:CertificatePath`) and an agent key lifetime
  (`Gateway:AgentKeys:MaxAgeDays`) are configured. See "Required in Production" in DEPLOYMENT.md before
  upgrading. The Helm chart gains `production.*` values and Compose mounts `secrets/keyring`. The
  security findings for the last two are removed, because that state can no longer occur.
- The agent `enhancedAudit` switch is removed (AGW-AGT-003). It was stored and returned but never read,
  so it had no effect. `POST /api/admin/agents`, `PUT /api/admin/agents/{id}` and agent responses no
  longer read or return `enhancedAudit`. An older client that still sends it is not rejected: the
  property is ignored and the request succeeds, so only a client that reads the field from a response
  is affected. The admin console control is removed. The migration `RemoveAgentEnhancedAudit` drops
  `Agents.EnhancedAudit`; existing agent rows and other data are kept. See docs/API.md.
- Startup configuration validation (AGW-FND-001) refuses these existing deployments. Each one must change the setting listed before it starts:
  - Production with `Gateway:PublicBaseUrl` unset or not HTTPS (the default is `http://localhost:5080`). Set `Gateway__PublicBaseUrl` to the public HTTPS origin. The Dockerfile, `deploy/docker-compose.yml` and the Helm chart do not set it, so they are affected until it is set.
  - Production with `Gateway:DeploymentMode` left at its default `LocalDeveloper`, or set to `Demo`. Set a production mode such as `SingleNode`, `DockerSingleNode` or `KubernetesSingleNode`. The shipped Dockerfile, Compose and Helm files already set one.
  - Production with `Gateway:DelegatedOAuth:Enabled=true` and a `RedirectUri` that is not HTTPS. These previously failed on each sign-in.
  - Any environment with `Gateway:Policy:Engine` set to a value other than `BuiltIn` or `Opa`. These previously denied every tool call.
  - Any environment with `Gateway:DelegatedOAuth:Enabled=true` and `SessionTtlMinutes` outside 5 to 1440, or `AuthorizationRequestTtlMinutes` outside 1 to 30. These previously failed on each sign-in.
  - Any environment with a `Gateway:Admin:BootstrapKey` while `Gateway:Admin:AllowBootstrapKey` is not `true`. Outside Production this key was previously accepted; set the flag to `true` or remove the key.
  - Any non-Development environment, for example Staging, that relied on the generated local bootstrap key. The bootstrap administrator is now off unless `Gateway:Admin:AllowBootstrapKey=true`. Development is covered by `appsettings.Development.json`.

### Changed

- `/mcp` refusals for an authenticated caller that lacks the agent role, and for a validly signed Entra token that lacks the
  gateway scope, now answer `403` with `WWW-Authenticate: Bearer error="insufficient_scope"` (AGW-AUTH-003). The scope case
  used to answer `401`. `resource_metadata` is included when metadata is enabled, as on 401. Which requests are allowed or
  refused does not change, and admin and other 403 responses carry no challenge header.
- The bootstrap administrator is disabled by default in code (`Gateway:Admin:AllowBootstrapKey` defaults to `false`, SR-10). The Development configuration enables it for local work. Automatic retirement after an Entra administrator exists is not implemented; see DEPLOYMENT.md.
- Approver, auditor and operator users can now sign in to the admin console. `GET /api/admin/session` is the only endpoint whose authorization changed: it admits all four admin roles and returns the caller's own effective role, so the identity line shows it. Agent keys, delegated sessions and valid tokens without an admin role are still refused, and every other `/api/admin` route is unchanged.
- The console shows each role only the views and actions its endpoints allow, and lands each role on a view it can read. Roles never request an endpoint they are refused, including the overview, catalog, and audit reads from the shell and from pages. Direct URLs to other views show the existing not-found state. Administrator views and appearance are unchanged.
- Raised the admin console total JavaScript budget from 950 KiB to 1,000 KiB to fit the emergency controls and allowed-users screens. The other budgets are unchanged.

### Added

- **AGW-SPO-006: text file upload, off twice and approval-bound.** `m365_upload_text_file` creates one new plain-text file (`.txt`, `.md`, `.csv` or `.json`) in an existing OneDrive or SharePoint folder. It is delegated `Files.ReadWrite` only, with no application mode. It is off unless `Gateway:FileWrite:Enabled` is set (default false) and no default agent or policy assigns it. Every execution needs an unexpired, single-use approval bound to the exact arguments, so changed text needs a new approval. The gateway creates an upload session with `conflictBehavior` `fail`, so an existing name is never replaced or renamed, then sends the whole text in one PUT without the bearer token. The session URL must be https on port 443 with no credentials and an allow-listed host; that host rule is an inference from Learn and is not verified live. Text is capped in UTF-8 bytes by `Gateway:FileWrite:MaxBytes` (default 262144, ceiling 1048576). Folders are named by item identifier, never by path, and names exclude separators, colons, dots in the base name and leading dots. Nothing is retried. Tests are synthetic (scripted Graph and mock data); nothing ran against a live tenant.
- **AGW-TMO-007: mail body retrieval as plain text, off by default.** `m365_read_mail_body` returns the plain-text body of one message by ID for the signed-in user. It is delegated `Mail.ReadBasic` only, with no application mode and no approval. It is off unless `Gateway:MailBody:Enabled` is set (default false) and no default agent or policy assigns it. The gateway asks Graph for text with `Prefer: outlook.body-content-type="text"` (Microsoft Learn, message-get) and refuses any reply whose body is not text, so HTML is never converted. The text is cut at `Gateway:MailBody:MaxCharacters` (default 8000, ceiling 20000) without splitting a surrogate pair, and it is labelled untrusted tenant content. The body is never written to the audit log. Tests are synthetic and nothing ran against a live tenant. Whether `Mail.ReadBasic` returns the body was not confirmed on Learn's permissions reference page, which was not read to its Mail section.
- **AGW-AUTH-006: agent client authentication with `private_key_jwt`, opt-in per agent.** An agent registers PEM public keys (RS256, PS256 or ES256; RSA at least 2048 bits; ES256 on P-256) with `PUT /api/admin/agents/{id}/assertion-keys`, up to four, and then signs a fresh assertion per request with `typ` `m365agt+jwt`. The gateway pins each key to one algorithm, requires an exact `aud` from `Gateway:AgentAssertions:Audience` (empty refuses all), requires `iss` and `sub` to equal the agent, caps `exp` minus `iat` at 300 s with 60 s of skew, and records each `jti` durably per agent (table `AgentAssertionReplays`, pruned after expiry plus skew). Refusals return the generic 401 and an `auth.failure` reason. Switching an agent is one-way through the API and replaces its bearer key hash. Rotate-key refuses such agents. Bearer-key agents and Entra tokens are unchanged. No JWKS fetching. Mutual TLS is not implemented: the reverse proxy terminates TLS. Migration `AddAgentPrivateKeyJwt` adds two `Agents` columns and the replay table, and recreates the registry update trigger. Scripted and in-process tests; not run against a live tenant.
- **AGW-SPO-005: plain-text file read tool, off twice.** `m365_read_file_text` returns the text of one plain-text OneDrive or SharePoint file (`text/plain`, `text/csv`, `text/markdown`, `application/json`). It is off unless `Gateway:FileText:Enabled` is set (default false) and no default agent or policy assigns it. Reads are capped by `Gateway:FileText:MaxBytes` (default 262144) and `MaxCharacters` (default 32768), with streaming that stops early. The sensitivity-label check from AGW-SPO-007 runs before content is requested. A download redirect is followed once, by hand, only to an allow-listed https host, with no token and no cookies. The tool requires delegated `Files.Read` and `Files.Read.All`. Learn pages: `driveitem-get-content`, `driveitem-extractsensitivitylabels`. Synthetic mock data only; not run against a live tenant.
- **AGW-SPO-007: sensitivity-label check for file reads (used by AGW-SPO-005).** `Gateway:FileText:SensitivityLabels:Enforce` (on by default) reads a file's labels with Microsoft Learn's `driveItem: extractSensitivityLabels` action (`POST /drives/{drive-id}/items/{item-id}/extractSensitivityLabels`, no body). The read is refused when a label listed in `BlockedLabelIds` applies, and also when the labels cannot be determined, including a 423 for an encrypted file or any non-success answer. Learn lists `Files.Read.All` as the least-privileged delegated permission for this action and does not list `Files.Read`. Offline tests only: request shape, parsing, bounds, gate decisions and configuration validation. Not run against a live tenant, and no tool calls it yet.
- **AGW-SEC-011: audit identifier minimisation and clearing.** Off by default. `Gateway:Audit:Identity:Pseudonymize` stores an HMAC-SHA256 pseudonym of the user object identifier in new events instead of the identifier, with a key file. `Gateway:Audit:Identity:ClearAfterDays` clears the identifier of old events after a SHA-256 digest is recorded, so the chain and archives still verify; each clearing run is audited as `audit.identity_cleared`. Self-approval checks are unchanged. Archive segments and exports already written keep the identifiers they captured. See docs/OPERATIONS.md, "Audit identity minimisation and clearing".
- **AGW-PERF-003: versioned cache for agent, connection and policy lookups.** Authorization reads use an in-process snapshot that is reused only while a database registry version, bumped by triggers on every write to the decision-relevant columns, still matches. A revoked, disabled, rotated, expired or edited agent, connection or policy is refused on the next request. Time-based checks run per request. The Entra path and admin reads are not cached. See docs/OPERATIONS.md, "Registry cache and invalidation".
- **AGW-PERF-002: audit appends run concurrently.** The process-wide audit lock no longer covers ordinary appends. Each append links to the chain tail it read; the unique `PreviousHash` index refuses a fork and the losing append retries, falling back to the exclusive gate after three conflicts. Serialized operations still exclude appends. Timestamps never decrease along the chain. Chain verification and API responses are unchanged. See docs/OPERATIONS.md, "Audit append concurrency".
- **AGW-PERF-005: per-connection circuit breaker for Microsoft Graph outages.** Five consecutive outage failures (`provider_unavailable`, `provider_timeout`) open a connection's circuit for 30 seconds. While open, calls are refused before they are sent with error code `provider_circuit_open` and `retryAfterSeconds`, audited as `graph_circuit_open`. One probe is admitted afterwards. Throttling, cancellation and other errors do not count. Refusals happen before quota reservation and approval consumption, so a refused approved write stays usable. Writes are never retried by the breaker. Healthy connections behave as before. The state is per process. See docs/OPERATIONS.md, "Graph outage circuit breaker".
- **AGW-AUTH-010: client secret references (`env:` and `file:`).** `Gateway:ConnectionCredentials:<id>:ClientSecretReference` names an environment variable or an absolute file instead of holding the secret. It is read when the connection's credential is first built and is refused, not replaced by another source, when it cannot be read, is relative, is over 8 KB, or sits next to a literal secret. Other stores (Key Vault, AWS, Google) are refused with `secret_store_not_supported` because they would need a cloud SDK package this build does not reference. The connection test and the startup credential check report the same codes, never the value. See docs/OPERATIONS.md, "Secrets and credential handling".
- **AGW-FND-007: schema upgrade and rollback rehearsal tests.** `MigrationRehearsalTests` applies each migration to a populated SQLite install, rolls it back and applies it again. After each step the schema is compared structurally with the one recorded for that step, audit rows must survive, and the audit chain must verify at the head. The rehearsal found one rollback deviation: the `RemoveAgentEnhancedAudit` rollback restores `Agents.EnhancedAudit` with `DEFAULT 0`. It is recorded as a named exception, not changed, because SQLite cannot add a populated NOT NULL column without a default and rebuilding `Agents` is riskier. No runtime behaviour changes. See docs/OPERATIONS.md, "Migration rehearsal".
- **AGW-APR-008: opt-in two-approver rule for high-risk tools.** Off by default (`Gateway:Approvals:TwoApprover:Enabled`). When on, a write whose tool risk is at or above `MinimumRisk` (High by default, or Critical) needs two approvals from two distinct approvers, neither of them the requester. The first approval is recorded and the request stays pending; one rejection still rejects; both decisions are audited (`approval.first_approved` and `approval.approved`); and execution still consumes one approved record once. Migration `AddTwoApproverRequirement` adds `Approvals.RequiredApprovals` (existing rows get 1, so their behaviour is unchanged), `FirstApprovedBy`, `FirstApprovedAt` and `FirstApprovalComment`. The approval webhook carries `requiredApprovals` only for a two-approver request. See docs/API.md and docs/OPERATIONS.md.
- **AGW-AGT-004: agent owner and backup owner bound to Entra object IDs.** `ownerObjectId` and `backupOwnerObjectId` are optional GUIDs on `POST /agents` and `PUT /agents/{id}`, returned on agent responses (`null` when unset). A backup needs an owner and must differ from it. The free-text `owner` is kept. An owner ID grants no rights. Migration `AddAgentOwnerObjectIds` adds two nullable `Agents` columns and changes no other data. See docs/API.md and docs/OPERATIONS.md.
- **gateway.approval.transitions is now recorded.** `ApprovalService` adds one count after each committed human decision, with the low-cardinality tag `transition`: `approved`, `partially_approved` (the first of two approvals), `rejected` or `reconciled`. Refused decisions, expiry and execution outcomes are not counted. See the "Observability" section of docs/OPERATIONS.md and deploy/observability/README.md.
- **AGW-OPS-002: Helm install test on kind in CI (not executed in this repository).** The `helm-kind-install` job in `ci.yml` lints and renders the chart, builds the image, creates a kind cluster, generates a key ring inside the job, installs the chart with the Production settings in `deploy/helm/ci/kind-values.yaml`, and probes `/health/ready` and `/health/live` inside the gateway container. `verify-deploy.mjs` checks the action pins and that the rendered environment satisfies the Production startup rules. Docker, kind and GitHub Actions were not run here.
- **AGW-OPS-006: reverse-proxy and TLS reference configs (not executed).** `deploy/reverse-proxy/nginx.conf.example` and `Caddyfile.example` terminate TLS 1.2 and 1.3, redirect HTTP, overwrite `X-Forwarded-For` and `X-Forwarded-Proto`, expose only the gateway routes, keep `/health/*` private, restrict the administrator routes by network, and rate-limit Mode A OAuth at the edge. `verify-deploy.mjs` checks these rules statically; nginx and Caddy were not run. DEPLOYMENT.md lists the settings the proxy must match.
- **AGW-OPS-008: opt-in egress NetworkPolicy for gateway pods.** `networkPolicy.egress.enabled` restricts gateway egress to DNS, the OPA sidecar on TCP 8181 and HTTPS to `networkPolicy.egress.ipBlocks` (Entra and Graph ranges that you supply). The chart refuses to render without ranges and refuses `0.0.0.0/0` and `::/0`. Default off. Verified only by offline rendering in `verify-deploy.mjs`; not applied on a cluster.
- **AGW-OPS-007: Azure reference deployment (not executed).** `deploy/azure/main.bicep` defines a single-replica Container App with a user-assigned managed identity, Key Vault (RBAC, purge protection, deny-by-default network ACL) for the key-ring password, Azure Files shares for `/data` and `keyring.pfx`, and Production settings. No secret value is in the template or the parameter example. Bicep was not compiled and nothing was deployed; `verify-deploy.mjs` checks the structure statically. SQLite on Azure Files is not validated.
- **AGW-SEC-009 and AGW-OBS-006: security alert rules and a dashboard (not executed).** `deploy/observability/` adds six Prometheus alert rules for authentication-failure spikes, denial and policy-deny bursts, approval-request surges and indeterminate writes, plus a ten-panel Grafana dashboard. Every metric and label value comes from `GatewayTelemetry.cs` and the code paths that record it, and `verify-deploy.mjs` checks that offline. Thresholds are starting points. `gateway.approval.transitions` was declared but not recorded when this was written, so no alert uses it; it is recorded now (see the approval transitions entry below). Nothing was loaded into Prometheus or Grafana.
- **AGW-PERF-001: load and soak harness for the MCP endpoint.** `scripts/load/mcp-load.mjs` uses Node built-ins only. It starts the Release server locally in Development mode with the mock provider, runs a short bounded load (default 10 seconds, 4 clients), and reports measured latency, throughput and outcome counts with their conditions. `docs/PERFORMANCE.md` lists five single runs from one Apple M4 machine. The seeded read policy caps tool calls at 60 per minute, so the tool-call numbers measure the limiter path. No SLO is published, and no soak run was executed.
- **AGW-OBS-003: stream audit events to a SIEM.** Off by default (`Gateway:AuditSiem`). When enabled, a background worker sends each new audit event as an OTLP/HTTP JSON log record to an HTTPS collector, in id order, with the same redacted body as the admin export. A persisted cursor moves only after a 2xx response, so outages delay events rather than dropping them, and a retry can duplicate a batch (de-duplicate on `audit.event_id`). The sender uses the approval webhook's address policy, holds no audit gate, and retention keeps events the sink has not acknowledged. See docs/OPERATIONS.md, "Streaming audit events to a SIEM."
- **AGW-OBS-002 and AGW-OBS-004: audit checkpoints, incremental verification, and retention with archives.** Checkpoints record the chain head every 5,000 events and are signed with HMAC-SHA256 only when `Gateway:Audit:Checkpoints:SigningKeyFile` names an explicit key. `/api/admin/audit/verify` checks checkpoint pins and archive segments as well as every event; `mode=incremental` checks only the events after the latest checkpoint. Retention is off by default. When `Gateway:Audit:Retention:Enabled` is set, events older than `RetainDays` are archived to a verified segment and removed in one transaction with a retention checkpoint, and any failure removes nothing. The stream export reports archived ranges with a `gap` line. See docs/OPERATIONS.md, "Audit checkpoints and retention."
- **AGW-FND-003: graceful shutdown for tool calls.** On stop the gateway refuses new tool calls at once (`denied`, `gateway_shutting_down`, audited), lets in-flight calls finish for `Gateway:Shutdown:DrainSeconds` (default 20), then cancels what remains. A cancelled write ends `indeterminate` (`shutdown_deadline`) and is never re-executed. At startup, approvals left `consumed` by a crash are recorded `indeterminate` (`interrupted_by_restart`) before calls are accepted. Settings: `Gateway:Shutdown:DrainSeconds` and `ForceStopGraceSeconds`. Compose sets `stop_grace_period`, and the Helm chart gains `terminationGracePeriodSeconds`. See docs/OPERATIONS.md, "Graceful shutdown (AGW-FND-003)".
- **AGW-GRAPH-009: group membership tool.** `m365_list_my_groups` lists the groups the signed-in user is a direct member of (`GET /me/memberOf`, delegated `GroupMember.Read.All`, no application mode). It is a read with no approval and takes no argument that names another user. Only group entries are returned, in pages of at most 25 within a bound of 500 directory objects. Group names are labelled untrusted tenant content, and names Graph does not return are reported as null. The permission is requested only for an agent an administrator assigns the tool to. Offline-verified with scripted Graph responses and the synthetic mock; not run against a live tenant.
- **AGW-GRAPH-008: Planner task creation tool (approval required).** `m365_create_planner_task` creates one task in an existing plan (`POST /planner/tasks`, delegated `Tasks.ReadWrite`, no application mode). Every execution needs a single-use human approval bound to the exact arguments, and an approved execution sends one request that is never retried. The task is created unassigned. A policy can limit the plans by an identifier allow list. The tool is assigned to no existing agent or policy. Offline-verified with scripted Graph responses and the synthetic mock; not run against a live tenant.
- **AGW-TMO-006: meeting creation tool (approval required).** `m365_create_meeting` creates a calendar event with 1 to 10 attendees (`POST /me/events`, delegated `Calendars.ReadWrite`, no application mode). Every execution needs a single-use human approval bound to the exact arguments, and an approved execution sends one request that is never retried. Attendees are checked against the global `Email:AllowedRecipientDomains` allowlist and against policy recipient constraints, as `m365_send_email` is. Times must carry an explicit offset and the meeting lasts 15 minutes to 24 hours. The tool is assigned to no existing agent or policy. Offline-verified with scripted Graph responses and the synthetic mock; not run against a live tenant.
- **AGW-TMO-005: free/busy and meeting time suggestion tools.** `m365_get_free_busy` (`POST /me/calendar/getSchedule`, delegated `Calendars.ReadBasic`) returns each address's time blocks and status for one UTC window of at most 14 days, with up to 10 addresses and 100 blocks per schedule. `m365_suggest_meeting_times` (`POST /me/findMeetingTimes`, delegated `Calendars.Read.Shared`) returns up to 10 suggested times with each attendee's availability. Both are read-only, delegated only, and return no subjects, locations, bodies or suggestion reasons. A schedule that Graph reports as failed, or with a time that is not in UTC, is returned as unavailable and never as free. Neither tool creates an event; AGW-TMO-006 is not implemented. No existing agent or policy receives the tools. Unverified: live tenant behavior, and whether `Calendars.Read.Shared` is needed for findMeetingTimes in practice. Learn lists it as the least privileged delegated permission, and it is wider than `Calendars.ReadBasic`.
- **AGW-SPO-004: SharePoint list and list-item read tools.** `m365_list_sharepoint_lists` (`GET /sites/{site-id}/lists`) and `m365_list_sharepoint_list_items` (`GET /sites/{site-id}/lists/{list-id}/items` with `$expand=fields`) are read-only, delegated only, and request `Sites.Read.All`. Neither offers application mode or declares `Sites.Selected`, because Learn does not document it for these endpoints. Item field values are untrusted tenant content: only scalar values are returned, each text value is cut at 256 characters, at most 25 fields are returned per item, and object-valued, `_`- or `@`-prefixed and system fields are dropped. The list tool excludes system lists. Pages are bounded at 500 and paged locally. No existing agent or policy receives the tools. Unverified: live tenant behavior and the admin-consent status of `Sites.Read.All`. Known limitation: the response sanitizer removes keys named body, content or attachments, so a list column with one of those names is not returned.
- **AGW-GRAPH-007: Planner task read tool.** `m365_list_planner_tasks` lists the Planner tasks assigned to the signed-in user (`GET /me/planner/tasks`). It is read-only, delegated only, and requests `Tasks.Read`; it has no application permission. It returns task identifiers, the title, plan and bucket IDs, progress, priority and dates, and never returns task details, checklists or assignees. The title is labelled untrusted tenant content. No existing agent or policy receives the tool. Microsoft Learn documents no query options for this request, so the gateway pages locally, bounded at 500 tasks. Unverified: live tenant behavior, the paging of this list, and the admin-consent status of `Tasks.Read` (repository research only). The catalog now has 16 tools.
- **AGW-AGT-005: per-agent daily and monthly call budgets.** Each agent can have an optional `dailyCallQuota` and `monthlyCallQuota` (1 to 10000000; default none; `0` removes a budget). Counters are kept per UTC day and UTC month in `AgentQuotaCounters`, checked and incremented in one transaction, and survive restarts. A call that reaches the provider counts; denied calls, approval-pending calls and calls refused by the per-minute limit do not. A refused call returns `rate_limited` with `quota_exceeded`, the budget name and the reset time, and does not consume its approval. Migration `AddAgentCallQuotas` adds the columns and table; existing agents get no budget. Verification: .NET tests 690 to 705 (15 new in `AgentCallQuotaTests` and `AgentCallQuotaMigrationTests`). Console controls for budgets are not part of this change.
- **AGW-APR-009: operators record the verified outcome of an indeterminate write.** An approver or administrator calls `POST /api/admin/approvals/{id}/reconcile` with `confirmedExecuted` or `confirmedNotExecuted` and a required note (1 to 500 characters). Only `indeterminate` approvals can be reconciled, and the requesting user cannot reconcile their own write (`self_reconciliation_forbidden`, the same identity rule as self-approval). Reconciliation never executes or retries anything, is audited as `approval.reconciled`, and is final. Migration `AddApprovalReconciliation` adds three nullable columns to `Approvals`. The admin console has no reconcile action in this change. Verification: .NET tests 705 to 716 (11 new in `ApprovalReconciliationTests` and `ApprovalReconciliationMigrationTests`).
- **AGW-APR-004: optional signed webhook for new approval requests.** Off by default (`Gateway:ApprovalWebhook:Enabled`). When enabled, the gateway sends one HTTPS POST per newly created approval request to the configured public HTTPS URL, with a generic JSON body or a Microsoft Teams Workflows Adaptive Card (`Format`=`teamsWorkflow`). The body carries only the approval id, tool name, agent name, risk, expiry and console link. Requests are signed with HMAC-SHA256 over timestamp and body, using a secret of at least 32 characters. Queueing never blocks or fails a tool call; transient failures are retried a bounded number of times; redirects are not followed; loopback, private and link-local destinations are refused at connect time unless `AllowPrivateAddresses` is set. Delivery counters appear under `approvalWebhook` in `GET /api/admin/diagnostics`. No email or chat delivery is included. Verification: .NET tests 716 to 770 (54 new: 33 in `ApprovalWebhookTests`, 21 in `GatewayConfigurationValidatorTests`). Live delivery to a Teams Workflows endpoint and to a public TLS receiver is not verified in this change.
- **AGW-UX-002: Windows high contrast (forced colors) in the admin console.** Under `forced-colors: active` the console keeps the keyboard focus outline, sidebar status dots, selected table rows, severity tiles and warning banners drawn with system colours (a warning banner has a dashed border, a danger banner a thicker one). Status badges, buttons and switches keep the borders the components draw. A Playwright check runs the console under forced-colors emulation and checks those cues and axe WCAG A/AA on the main views. Only emulation was verified: rendering on Windows high contrast themes is a manual check (see `docs/OPERATIONS.md`). No Fluent token migration was made (AGW-UX-001 is separate).
- **AGW-ADM-005: effective-access view per agent.** `GET /api/admin/agents/{id}/effective-access` and an "Effective access" section in the agent view list every catalog tool once, with its assignment, the policy decision on example arguments (and whether other arguments can change it), approval, permission readiness and the single blocking reason. The read is read-only: no provider call, no token, no write, no audit event. Administrator and operator tokens may read it. See docs/API.md and docs/OPERATIONS.md.
- **AGW-AGT-010: effective tools on the agent detail.** The same read gives each agent's effective tools. Permission readiness is never shown as ready, because consent is not read there. Activity and delegated sessions on the agent detail are not part of this change.
- **AGW-DX-002: OpenAPI document for the admin API.** `GET /api/admin/openapi.json` returns an OpenAPI 3 document for every `/api/admin` route and method, generated from the running gateway. It is served under the administrator policy, like the other administrator reads, and contains only `/api/admin` paths, no examples and no credentials. Adds `Microsoft.AspNetCore.OpenApi` 10.0.16 (MIT; with Microsoft.OpenApi 2.13.0), listed in `THIRD-PARTY-NOTICES.md`. Verification for this change: .NET tests 675 to 679 (4 new in `AdminOpenApiTests`).
- **AGW-OBS-007: streaming audit export.** `GET /api/admin/audit/export/stream` returns every matching audit event as NDJSON (`application/x-ndjson`), oldest first, in keyset pages of `pageSize` rows (default 500, at most 1,000), so memory is bounded by one page. Each stream has a header, one line per event and a trailer that reports completion. `cursor` resumes after the last event delivered, and `through` fixes the snapshot so rows appended during the export are left out. It has the same role checks, filters and redaction as `/audit/export`, which is unchanged. Verification for this change: .NET tests 661 to 675 (14 new in `AuditExportStreamTests`).
- **AGW-POL-004: two-person review for policy changes.** With `Gateway:Policy:TwoPersonReview` set to `true` (default `false`), a policy create or update, or an agent move to another policy, is stored as a pending change and takes effect only after a different administrator approves it. Approval re-checks the base version, agent state and blocking scenarios; refused approvals leave the change pending. Proposer and reviewer identities are enforced server-side, and every step is audited (`policy.change_*`). Migration `AddPolicyChangeReview` adds the `PolicyChanges` table. Endpoints: `GET /api/admin/policy-changes`, `GET /api/admin/policy-changes/{id}`, and `POST` approve, reject and withdraw under `/api/admin/policy-changes/{id}`. Console: Pending policy changes panel on the Policies page, with a line diff. Verification for this change: .NET tests 645 to 661 (16 new, `Category=Policy`); Policy and OPA tests 122 to 138 in `verify-policies.mjs`; Vitest 86 to 90 in `verify-ui.mjs`.
- **AGW-POL-005: saved policy test scenarios.** Scenarios are stored with the policy (migration `AddPolicyScenarios` adds `ScenariosJson` to `Policies` and `PolicyRevisions`) and run on every create and update. Each result is returned as `scenarioResults`. A failing scenario is a warning unless it is marked `blocking`; a failing blocking scenario refuses the save with `422 scenario_blocked` and writes nothing. Saved scenarios appear in the policy and its history, and save audit metadata records `scenarioCount` and `scenarioFailures`. Console: Scenarios tab.
- **AGW-POL-006: policy version diff.** `GET /api/admin/policies/{id}/diff?from=&to=` returns a line diff between two stored versions. Console: History tab, Compare versions.
- **AGW-INNO-002: impact analysis.** `POST /api/admin/policies/{id}/impact` reports what saving a draft would change, across the agents assigned to the policy, their catalog tools, and the saved scenarios. It is bounded and read-only: no provider call, no write, no audit event. Console: Preview impact.
- **AGW-POL-009: decision explanations.** Administrator simulation returns the guard sequence, each rule's unmet conditions and constraint states, and the step that decided. The built-in engine provides the trace. OPA returns only the outcome, and the response says the explanation is unavailable. Runtime responses are unchanged and do not include explanations.
- **AGW-POL-010: policy document cache.** Each policy document is parsed once per version. A cached entry is used only when both the version and the exact stored text match.
- Verification: .NET tests 616 to 645 (29 new, all tagged `Category=Policy`); Policy and OPA tests 93 to 122 in `verify-policies.mjs`; Vitest 80 to 86 in `verify-ui.mjs`.

- **AGW-GRAPH-004: `m365_search_sharepoint_files`.** A new delegated tool that searches SharePoint and OneDrive through Microsoft Search (`POST /search/query`, entity `driveItem`). It requests `Files.Read.All`, returns metadata only (no hit summary and no file contents), and pages with the sealed cursor. `m365_search_files` is unchanged and no agent receives the new tool by default. The mock provider returns the same shape. Not live-verified.
- **AGW-SPO-003: Sites.Selected for application connections (opt-in).** `POST /api/admin/connections` accepts `sitesSelected` for application connections only. It defaults to `false` and is fixed at creation. On such a connection `m365_list_sites` is hidden from `tools/list` and refused with `policy_denied` before any token request, and the connection test reports it as `not_supported`. `m365_get_site`, `m365_list_drives` and `m365_get_file_metadata` stay offered and report `unknown` until a granted site is read. The gateway grants no site; the administrator steps are in docs/OPERATIONS.md. Per-site enforcement and the approved-site allowlist (`resource_not_allowed`) are not implemented.
- Database: migration `AddConnectionSitesSelected` adds `Connections.SitesSelected` (default `false`). Existing connections keep it off.

- Lookup tools for recipient and Teams destination resolution (AGW-GRAPH-006, AGW-TMO-004): `m365_find_people`
  (`User.ReadBasic.All`, a display-name `$search` on `GET /users`), `m365_list_joined_teams` (`Team.ReadBasic.All`,
  `GET /me/joinedTeams`) and `m365_list_team_channels` (`Channel.ReadBasic.All`, requires `team_id`). All three are
  read-only, delegated only, not offered in Application mode, labelled untrusted tenant content, and have a synthetic
  mock. The catalog now has 14 tools (12 read, 2 approval-gated writes). Existing agents and policies do not receive
  the new tools, the demo seed agents keep their original eleven, and an agent's sign-in requests a lookup scope only
  when it is assigned that tool. Dev databases seeded before this change keep their stored synthetic grants, so the
  new mock tools are refused with `permission_denied` until the synthetic data is re-seeded (from reading
  `ToolExecutionPipeline`; not tested). Unverified: live tenant behavior, the admin-consent status of
  `User.ReadBasic.All` and `Team.ReadBasic.All` on the permissions reference (repository research only), and how Graph
  combines several words in a people search.
- Per-connection tool readiness preflight (AGW-TOOL-005). `POST /api/admin/connections/{id}/test` keeps its existing fields and adds `toolReadiness`, one entry per catalog tool. For an application connection, a tool is `ready` when the app-only token's `roles` claim carries every application permission it declares, and `missing_permission` names the missing permission. Delegated and On-Behalf-Of tools are `unknown`, because their consent is per user, and no token is requested for them. Mock tools are `synthetic`, and delegated-only tools on an application connection are `not_supported`. The test still makes no Graph call and never returns or stores the token. A token failure reports a safe code and no raw provider text. The admin console shows the table on the connection test result, and the test wording now says it reads app roles. See docs/API.md, "Connection test and tool readiness", and docs/OPERATIONS.md. Tests: 11 backend (`ToolReadinessPreflightTests`) and 3 console (`toolReadiness.test.ts`) were added.
- Tool results carry `meta.contentTrust` (`level` and `source`) for every catalog tool (AGW-TOOL-004). The value is declared per tool in the reviewed catalog. `untrusted` / `tenant-content` marks results with text that people or other tenant principals wrote, such as mail subjects, file and site names and calendar subjects. `structured` / `service-metadata` marks results with only service-generated identifiers, timestamps and counts. The field is in `meta` of `structuredContent` and the text content, and `meta.contentTrust` is listed as required in each tool's output schema. Existing fields are unchanged. It is a label for clients, not a prevention control, and it does not change or filter content. See docs/API.md, "Content trust label".
- Opt-in `Gateway:DelegatedOAuth:RequireAgentUserAssignment` (default `false`, AGW-AUTH-007). When `true`, a Mode A agent
  with an empty per-agent user list cannot start sign-in, complete a callback or use an existing delegated session.
  Entra group assignment is not implemented; it needs a product decision and a live tenant.
- The Production `delegated_user_allowlist_disabled` finding also reports active Mode A agents with no per-agent user list,
  and states the requirement when it is on. It remains one finding.
- Per-key expiry for local agent API keys (AGW-AUTH-005). Each agent stores its own `KeyExpiresAt`, set at create and at rotate from `keyLifetimeDays` (1 to 3650, default 90, capped by `Gateway:AgentKeys:MaxAgeDays` when set). The API returns `keyExpiresAt` on every agent view, and rotate accepts an optional body. The security overview lists keys expiring within 14 days (`agent_key_expiring_soon`) and expired keys (`agent_key_expired`). The admin console shows each key's expiry with a badge inside 14 days, offers the lifetime on create and rotate, and reads the limits from `GET /api/admin/settings` (`agentKeyLifetime`). EF migration `AddAgentKeyExpiry` adds a nullable `Agents.KeyExpiresAt`; existing rows stay NULL, so their keys get no per-key expiry and only the global limit applies. Backend: 453 tests pass in `M365AgentGateway.sln` (9 added: 8 in `AgentKeyLifetimeTests`, 1 upgrade test in `ReadinessAndMigrationTests`). Console: 77 Vitest tests (14 added).
- Startup configuration validation (AGW-FND-001): one validator reports every configuration problem in a single startup error, naming each setting and its fix. Messages never include configured secrets. Production also refuses a plain HTTP public origin, a development or demo deployment mode, and a plain HTTP delegated OAuth callback.
- `scripts/backup.mjs` and `scripts/restore.mjs` for the database and key ring, with upgrade and rollback notes in
  docs/OPERATIONS.md. Tested with synthetic data only, not against a running gateway.
- MCP conformance tests for `/mcp`.

- Release workflow for version tags: image smoke test, SBOM, keyless signing and GitHub release, with a dry run
  by default on manual dispatch. It has not run on GitHub yet. See docs/RELEASING.md.
- Fixed two CI action pins (pnpm/action-setup, CodeQL) that did not exist upstream.

- Operator audit export API: `GET /api/admin/audit/export` (admin bearer) returns a bounded JSON
  attachment of audit metadata (max 5,000 newest matching events; same `agentId`/`tool`/
  `decision`/`outcome`/`since` filters as audit query) with `formatVersion`, `exportedAt`,
  `totalMatching`, `exported`, `truncated` and `items`. Downloads are not WORM; credentials and
  tool arguments remain excluded. Integration test covers attachment headers, metadata counts,
  seeded event, and filter-to-zero (77 backend / 39 Security total). Activity console adds an Export JSON button using the current filters, authenticated blob download with server filename and status message. API client Vitest covers RFC 5987/5986 filename parsing precedence, bearer header, deferred object-URL cleanup/anchor removal and authenticated 401 rejection (22 Vitest total).

- Admin console emergency controls screen: administrators change the gateway freeze, read-only mode and disabled tools through `/api/admin/controls`, after a confirmation that lists the changes. Auditors see the same state read-only, a status banner appears on every console page, and a 409 version conflict reloads the server state without resubmitting. Vitest covers the save payload, auditor read-only, the 409 path, the banner and role gating; Playwright covers the read-only toggle and banner.

- Admin console per-agent allowed users: the agent create and edit forms (Authentication step) manage `allowedUserObjectIds`. Pasted lists (newline, comma or space separated) are validated, duplicates are ignored case-insensitively, and any non-GUID rejects the whole paste. An edit omits the field unless the list changed; clearing a stored list shows a warning in the form and the review step. The detail view lists the IDs, or states that an empty list means any user in the tenant. The console states where the list applies: Mode A sign-in and on-behalf-of user tokens, not API-key agents. Vitest 45 tests (was 35); the Playwright wizard test adds one synthetic GUID and checks it in the detail view.

- Delegated Mode A sessions can be filtered server-side by `status` (`active`, `expired`,
  `revoked`, or `all`) and `agentId`, with bounded `limit` (1–200) / `offset`; the Security console
  adds a status filter and labels the active count as “in view”. Default unfiltered API behavior
  remains a JSON array capped at 200 most recent sessions. The Security console also offers an agent filter backed by `agentId`. SecurityPage Vitest asserts selecting an agent requests `?agentId=…` and renders the filtered empty state. The console requests `limit=50` and offers “Load more sessions” in 50-row steps up to the 200 server cap. SecurityPage Vitest verifies the initial `limit=50`, button visibility at 50 rows, and the next request uses `limit=100` (22 Vitest total). Mode A integration test now asserts `status` active/expired/revoked/unknown, `agentId`, `limit`, and `offset` filtering against real SQLite.

- Independent review fixes: managed-identity Graph tokens are accepted only when `tid` and
  `appid`/`azp` match the connection's configured tenant/client (otherwise
  `token_identity_mismatch`); unauthenticated `auth.failure` durable audit writes are throttled to
  5/client and 60/global per UTC minute while every failure increments telemetry and the next
  persisted row carries the suppressed count; diagnostics now distinguishes reference maintainer
  validation from validation of the current deployment; the Production bootstrap-admin finding
  fires whenever bootstrap is enabled in Production; policy time-window input uses
  `InvariantCulture`; real Graph profile output uses the validated identity tenant instead of an
  empty string. Added 3 regression tests (73 backend / 35 Security; Policy 14).
- MSAL client-application factory evicts a failed `Lazy` construction (missing/malformed credential or unreadable certificate) instead of caching the exception until restart; key/value removal targets only the failed `Lazy` instance. Corrected configuration can retry; the regression test covers sequential failure then retry (not concurrent races or client-assertion file reads, which occur later during token acquisition). (74 backend / 36 Security total at that point.)
- Explicit `Gateway:Entra:AllowedTenants` onboarding allowlist so a role-bearing Entra administrator
  can register the first Graph connection in Production without enabling the static bootstrap key;
  non-admin tokens still require an active bound agent/connection. Diagnostics/settings expose
  configured tenant counts. Covered by four signed-fixture onboarding tests.
- Versioned EF Core initial migration, startup migration bootstrapper, SQLite WAL mode, default
  busy timeout/foreign keys, unique Entra-client and audit-predecessor indexes, approval lookup
  index, and migration/WAL/idempotence tests. Local `dotnet-ef` pinned in `dotnet-tools.json`.
- Offline Helm 3.19 verification: strict lint, default and alternate renders, rendered-object/
  security/probe/policy assertions, `values.schema.json` guards against multiple replicas and
  `:latest`, and `policy.engine` defaulting to `Opa` only when the sidecar is enabled.
- Checksum-verified OPA and Helm downloads in `scripts/bootstrap-tools.sh`.
- Client compatibility matrix and examples for Claude Code, Codex, OpenCode (V2), Hermes Agent,
  and generic Streamable HTTP clients, checked against official docs on 2026-12-19 (not executed
  in those CLIs).
- Optional `apps/mcp-stdio-bridge` bridge for stdio-only/local-LLM hosts: env-only agent key,
  HTTPS required for remote gateway URLs, safe upstream error mapping, 3 `node:test` guards, and
  an executed official TypeScript `StdioClientTransport` E2E that lists tools and calls a synthetic
  profile.
- **Opt-in Mode A interactive delegated OAuth** (disabled by default): authorization code + PKCE
  S256, `response_mode=form_post` callback (16 KiB, 30/min/IP limiter), one-time hashed state
  consumed before exchange, policy-derived minimal delegated scopes, tenant/oid/full-consent
  validation, one-time `m365dlg_` gateway session credential rendered in a no-store/CSP/DENY page
  (only SHA-256 stored), Data-Protection-encrypted per-session MSAL user cache refreshed under a
  per-session lock, per-request binding/expiry/revocation checks, no fallback, hash-chained audit
  events, admin list/revoke APIs, and a confirmed Security console revoke dialog with a Vitest
  component test. Eight offline fixture tests (`DelegatedOAuthModeATests`) cover issue/replay,
  wrong tenant/partial consent/denial/state expiry, read + approved write, cache rotation,
  revoke/expiry/disabled agent, encrypted-cache scrubbing on revocation and expired-session
  maintenance, and safety of disabled/unsafe configuration. The Security console can also generate
  and copy a delegated agent sign-in link. Core Mode A was live-validated on 2026-12-19 in one
  private operator tenant; Mode B/C core runs followed (below). Denial paths, expiry sweep,
  Teams channel write, and other tenants remain unverified.
- EF Core migration `AddDelegatedOAuthSessions` adds the encrypted cache/account/revocation columns,
  unique session token hash index, and `DelegatedOAuthRequests` table. Helm `delegatedOAuth.*`
  values/schema (HTTPS-only callback), schema guard test, Compose/.env/Production examples.
- Independent Mode A review fixes: tracked `src/M365Gateway.Infrastructure/Data/*.cs` (the prior
  unanchored `data/` ignore rule had excluded required source from clean checkout); singleton
  process-wide keyed refresh lock shared across scopes; stored session-scope snapshot enforced on
  delegated token acquisition; unconditional deny rules excluded from consent scope planning;
  trusted-proxy/CIDR-aware client IP resolution for OAuth rate-limit buckets (Helm
  `http.trustedProxies`); correlated lifecycle audit and attributed revocation; revoked session
  view returned directly by revoke API; MSAL account/object ID cross-checks.
- Private-tenant Mode A live validation record (`docs/LIVE_VALIDATION.md`): real Entra consent and
  code+PKCE callback, MSAL encrypted cache/silent refresh, six least-privilege scopes, five live
  Graph reads, one approval-gated self-addressed email, concurrent refresh, immediate revoke/401 +
  cache scrub, and audit-chain verification; ephemeral app deleted afterward. Diagnostics matrix
  updated to distinguish partial Graph live validation and this single-tenant Mode A evidence from
  still-live-unverified paths.
- Private-tenant Mode B/C live validation (`docs/LIVE_VALIDATION.md`): real client-app user token
  validated for gateway API scope with exact v2 `aud` (docs/examples corrected from `api://...`
  to the observed client-ID GUID), OBO agent mapping and exchange for five Graph reads plus one
  approval-gated self-addressed email, valid user token admin `403`, tampered token `401`;
  application-only `list_sites`/`get_site`/`list_drives` using client credentials. Live testing
  found and fixed application token acquisition requesting individual scopes instead of
  `https://graph.microsoft.com/.default`; `invalid_scope`/`invalid_client`/`unauthorized_client`
  now map to safe `token_configuration_error`; MSAL confidential clients/token caches moved to
  singleton `MsalClientApplicationFactory` across scoped request services. Added 2 Security tests
  (70 backend / 33 Security total). Ephemeral API and client apps deleted after the run.
- Third private-tenant Mode A validation (`docs/LIVE_VALIDATION.md`): dedicated ephemeral app
  with only `Files.Read` + `Mail.ReadBasic`, restricted read-only policy, four assigned read tools;
  live consent exposed only those two Graph permissions; `m365_search_files` →
  `m365_get_file_metadata` and `m365_list_mail_metadata` → `m365_get_message_metadata` completed
  through the official TypeScript MCP SDK; session revoked/cache cleared/`401` confirmed, audit
  chain valid, app deleted. Ten of eleven catalog tools are now live-exercised; only
  `m365_post_teams_message` (Teams channel write) remains unexercised.
- Repeatable real-CLI compatibility smoke verifier (`scripts/verify-clients.mjs`): starts an
  isolated Development mock gateway, uses temporary HOME/config directories, prints no credential,
  and cleans up. On 2026-12-19 Claude Code v2.1.310 connected via HTTP MCP (`mcp list`/`get`),
  OpenCode v2.0.6 connected via isolated global remote config (`mcp list`), and Codex 0.154.0
  accepted/listed the streamable HTTP bearer-env configuration (`mcp list --json`; no CLI health
  check available). Hermes Agent live CLI was not isolated/run; documented syntax unchanged.

- Fourth private-tenant Mode C validation (`docs/LIVE_VALIDATION.md`): **ClientCertificate**
  connection (ephemeral self-signed X.509 app with only `Sites.Read.All` app role) completed
  app-only `m365_list_sites` (5) and `m365_get_site` through the official TypeScript MCP SDK;
  `m365_list_drives` was correctly denied (`insufficient_application_permissions`) without
  `Files.Read.All` app role; audit chain valid, no persisted JWT/tokens, ephemeral app/certificate
  removed. `ClientAssertionFile` and `ManagedIdentity` remain live-unverified.

- Fifth private-tenant Mode C validation (`docs/LIVE_VALIDATION.md`): **ClientAssertionFile**
  connection using a short-lived RS256 assertion signed by an ephemeral app certificate with only
  `Sites.Read.All` completed app-only `m365_list_sites` (5) and `m365_get_site` through the
  official TypeScript MCP SDK; audit chain valid, zero JWT/persisted-token markers; ephemeral
  app/certificate/assertion removed. ManagedIdentity remains live-unverified (no Azure endpoint
  on this workstation); all other credential kinds are now live-exercised.

- Added Security integration tests covering diagnostics honesty (this deployment reports `liveValidationPerformed=false` while recording reference maintainer validation; matrix uses `reference-*` statuses) and the Production security overview flagging an enabled bootstrap administrator as `high`/`bootstrap_admin_production` (76 backend / 38 Security total).

- Focused recent-change review fixes: filtered delegated sessions no longer display previous rows while a new filter request is loading or after it fails (shared `useAsync` supports clear-on-dependency-change; deferred-rejection Vitest added); audit download removes its anchor in `finally`, defers blob URL revocation for browser consumption, and uses an RFC 6266/5987-safe filename parser (tested with `filename*`, quoted semicolons, literal percent, path/control stripping and malformed values); audit export count/rows share one SQLite read transaction snapshot for consistent `totalMatching`/`exported`/`truncated` metadata; export filename timestamp uses InvariantCulture; export activity status clears when filters change/refresh; stale evidence counts/categories/unverified credential lists reconciled (22 Vitest, 77 backend; only ManagedIdentity remains live-unverified credential kind).

- Sixth private-tenant Mode A validation (`docs/LIVE_VALIDATION.md`): approval-gated
  `m365_post_teams_message` with only delegated `ChannelMessage.Send` (+OIDC). First call
  `approval_required`; admin approval `200`; exact retry `completed` with `accepted`, non-empty
  `messageId`, `submittedAt`; independent delegated Graph read found the synthetic message in a
  clearly labeled private test team General channel. Audit chain valid with 11 events, approval
  consumed, session revoked/cache zeroed, zero JWT markers/persisted tokens; ephemeral app deleted
  (`204`, zero residual app/SP), temp secrets/data removed. Graph DELETE returned `404 NotFound`,
  so the single synthetic message remains for operator cleanup. **All eleven reviewed tools are
  now live-exercised**; Teams write coverage is one message only (no replies/attachments/edits/deletes).

- Playwright Activity E2E now downloads the filtered audit export through the real console and gateway, checks the `m365-audit-export-YYYYMMDDTHHMMSSZ.json` attachment filename, parses the downloaded JSON, verifies formatVersion/maxRows/exported count/items length/totalMatching consistency, and asserts the export status message. Closes the previous mocked-only download test gap.

- Audit export integration test now explicitly asserts anonymous requests receive `401` and a valid agent API key receives `403` before admin download checks; confirms export stays inside the admin-only group.

- Real-CLI compatibility smoke now also registers the bundled stdio bridge as a second Claude Code server (`--transport stdio ... -e M365_GATEWAY_URL -e M365_GATEWAY_AGENT_KEY -- node apps/mcp-stdio-bridge/bridge.mjs`); Claude Code v2.1.310 `mcp list` reported both direct HTTP and bridge-backed servers Connected. This exercises the stdio-only/local-LLM host path in a real host CLI without a model turn or API call.

- Security overview now inspects configured file-backed credentials for active Graph connections: missing/unreadable certificate or client-assertion files produce high `credential_file_unavailable` findings; PEM client certificates within 30 days of expiry produce medium `credential_certificate_expiring`, and expired certificates produce high `credential_certificate_expired` (PFX/P12 expiry is not inspected to avoid importing private keys into the host store; existence is still checked). Findings never include paths, passwords, or key material. Added unit coverage for missing files, assertion presence, expired/expiring/valid PEM certificates (78 backend / 40 Security total).

- Credential health now inspects `ClientAssertionFile`: missing/unreadable or oversized/non-JWT/missing-`exp` files → high `credential_assertion_unreadable`/`credential_file_unavailable`; expired assertion → high `credential_assertion_expired`; expiring within 2 minutes → medium `credential_assertion_expiring`. Documented that an external sidecar must refresh assertion files before expiry because the gateway only re-reads them and never mints assertions. Extended credential-health unit coverage (assertion still 78 backend tests total).

- Connection test (`POST /api/admin/connections/{id}/test`) now fails fast with the specific safe credential-file/certificate/assertion health code and message before attempting token acquisition for blocking findings (missing/unreadable/expired); expiring-soon warnings do not block a still-valid credential. This avoids unnecessary token endpoint calls and gives operators the actionable fix. Integration test now creates an Application connection, configures a missing certificate path, calls connection test and asserts failed/credential_file_unavailable with no path leakage (79 backend / 41 Security total).

- Seventh private-tenant Mode A validation (`docs/LIVE_VALIDATION.md`): real user consent prompt declined with Cancel; gateway callback reported Delegated sign-in failed / cancelled or denied / no session issued; admin session list empty; audit chain valid with 6 events including `delegated.authorization_requested` and `delegated.authorization_failed`; zero JWT markers; ephemeral app deleted (`204`, zero residual app/SP) and temp secrets/config/data removed. Live user consent denial now validated; MFA/CA challenge-denial, wrong-tenant/expiry sweep, ManagedIdentity and other tenants remain unverified.

- Supply-chain audit (2026-12-19): `dotnet list M365AgentGateway.sln package --vulnerable --include-transitive` found no vulnerable NuGet packages across Core/Infrastructure/Server/Tests; `pnpm audit --prod` found no known vulnerabilities in admin-console or mcp-stdio-bridge production dependencies. Point-in-time online advisory lookup; not SBOM signing/SLSA/continuous CI scanning.

- Security headers add `Cross-Origin-Opener-Policy: same-origin` and `Cross-Origin-Resource-Policy: same-origin` on all responses, and `Strict-Transport-Security: max-age=31536000; includeSubDomains` only when the request is HTTPS. Regression test covers HTTP (no HSTS) and HTTPS headers plus CSP presence (80 backend / 42 Security total).

- Audit export boundary test inserts 5001 additional audit rows (5002 matching with seeded event) and asserts export returns exactly 5000 newest items with `truncated=true`, `maxRows=5000`, `exported=5000`, `totalMatching=5002`, and the oldest exported row is the expected fixture event (81 backend / 43 Security total).

- Approval decision history is now server-side paginated: `GET /api/admin/approvals` accepts optional `agentId`, `limit` (1–200, default 100) and `offset`, plus `status=processed` for all non-pending decisions (approved awaiting execution, rejected, completed, expired, cancelled, indeterminate). Approvals console loads decided history in 50-row steps with “Load more history” up to 200, pending and history both request 50 rows and offer Load more up to 200; pending queue remains approval-first and empty when no requests are waiting; E2E approval workflows pass.

- Eighth private-tenant Mode A validation (`docs/LIVE_VALIDATION.md`): five-minute session TTL from real Entra consent; pre-expiry profile tool completed with encrypted cache and MSAL account id present; at expiry old session token rejected `401`, admin view reported `expired`; background maintenance scrub emptied cache/account id 43 s after expiry while retaining metadata/`RevokedAt=null`; audit chain valid with 8 events including session issued, tool invocation and auth failure; zero JWT markers; ephemeral app deleted (`204`, zero residual app/SP), temp secrets/config/data removed. Mode A expiry rejection and encrypted-cache scrub now live-validated; MFA/CA challenge-denial and wrong-tenant/issuer paths remain unverified.

- Ninth private-tenant Mode A validation (`docs/LIVE_VALIDATION.md`): one-minute authorization-request TTL; real Entra consent accepted after TTL elapsed; gateway callback rendered Delegated sign-in failed / request invalid or expired; admin sessions empty, zero session rows, request unconsumed and no exchange; audit chain valid with 6 events including authorization requested and failed; zero JWT markers; ephemeral app deleted (`204`, zero residual app/SP), temp secrets/config/data removed. Authorization-request expiry rejection now live-validated; real MFA/CA challenge-denial, wrong-tenant/issuer, ManagedIdentity and other tenants remain unverified.

- Expired or abandoned Mode A authorization requests now have their protected PKCE verifiers cleared immediately by the existing one-minute maintenance worker (`ScrubExpiredAuthorizationVerifiersAsync`) instead of retaining the encrypted verifier until the 24-hour metadata prune; request state metadata remains for one-time replay/expiry audit. Extended expiry-maintenance fixture test asserts the expired pending request's protected verifier is empty and `ConsumedAt=null` while session cache scrub still behaves (81 backend tests pass). Documented in authentication guide.

- Tenth supplemental live validation (`docs/LIVE_VALIDATION.md`): isolated gateway with one-minute authorization-request TTL; request-only flow stored protected PKCE verifier of 176 chars; one-minute maintenance worker cleared it to empty within ~53 s after expiry while retaining request metadata (`ConsumedAt=null`), zero sessions, audit chain valid 5 events including authorization requested, zero JWT markers; ephemeral app deleted (`204`, zero residual app/SP), temp data removed. No browser consent/exchange or tenant side effect. Confirms the Round 40 verifier-scrub change live.

- One-time authorization-request consumption now clears `ProtectedPkceVerifier` atomically with `ConsumedAt` in the same conditional update, so verifiers are not retained until request TTL expiry after successful, denied, or exchange-failed callbacks. Unconsumed expired requests remain cleared by maintenance. Extended authorize fixture to assert the consumed row has empty verifier and no plaintext code verifier (81 backend tests pass; this immediate-consumption scrub is fixture-verified, worker scrub from Round 41 is live-verified).

- Eleventh supplemental live validation (`docs/LIVE_VALIDATION.md`): request-only authorize state; direct POST callback with real state + `error=access_denied` returned HTTP 400 cancellation/denied page; request row `ConsumedAt` non-null and `ProtectedPkceVerifier` length 0 atomically; zero sessions; audit chain valid 6 events including authorization requested/failed; zero JWT markers; ephemeral app (no SP/secret) deleted (`204`, zero residual app), temp config/data removed. No browser consent/exchange or tenant side effect. Confirms Round 42 consumption-scrub change live for denied callbacks.

- The one-minute maintenance worker now also prunes authorization-request metadata rows whose expiry is more than 24 hours past (`PruneStaleAuthorizationRequestsAsync`), bounding abandoned-sign-in metadata even when no new authorization request starts; existing opportunistic start-time prune remains. Extended expiry-maintenance fixture to advance 25 hours after verifier scrub and assert the stale row is deleted (81 backend tests pass; live worker pruning of 24h-old rows not re-run).

- Focused review fixes: credential health and connection-test preflight now load password-encrypted PEM/CRT certificates with `CreateFromEncryptedPemFile` (matching runtime MSAL loaders) instead of falsely reporting `credential_file_unavailable`; non-object JWT assertion payloads (`[]`, string, number, null) return `credential_assertion_unreadable` instead of causing HTTP 500; HSTS is now also emitted behind a TLS-terminating proxy when the direct peer is in `Gateway:Http:TrustedProxies` and the rightmost `X-Forwarded-Proto` is `https` (untrusted clients/downgraded values cannot trigger it); approval list ordering now includes deterministic `Id` tie-breakers for pending/history/decided/default offset pagination. Extended credential-health/header tests for encrypted PEM valid/wrong-password, non-object assertion payloads, and trusted/untrusted/downgraded forwarded proto; all 81 backend tests and full UI verification pass.

- Added approvals integration test covering new list query parameters: `status=pending` with `limit=1` and offsets 0/1/2 returns deterministic first/second/empty pages; after approval, `status=processed&agentId=…` returns only the approved request and excludes pending; offset beyond and wrong agent return empty; pending list then contains only the undecided request (82 backend / 43 Security / 10 MCP / 4 OPA / 14 Policy + 11 untagged total). Corrected README category count to 43 Security.

- Added ApprovalsPage Vitest component test mocking `fetch`: asserts initial pending/history requests use `limit=50`, both Load more controls appear at 50 rows, clicking pending requests `limit=100` and updates badge to 51 pending with control hidden, clicking history requests `limit=100` and updates decision history subtitle to Latest 51 with control hidden. Stabilized SecurityPage sign-in-link test by waiting for a fresh enabled button then issuing a direct click (user-event pointer sequence intermittently swallowed the opening click in jsdom; repeated Vitest runs and full verify-ui pass). 23 Vitest tests across 6 files.

- Twelfth private-tenant Mode A validation (`docs/LIVE_VALIDATION.md`): dedicated ephemeral app with delegated User.Read + client secret; real Entra consent accepted; successful code exchange issued one-time m365dlg_ session while authorization request `ConsumedAt` non-null and `ProtectedPkceVerifier` length 0 atomically; session held encrypted cache (15,302 chars) and MSAL account id (73 chars), RevokedAt null; official TypeScript SDK `m365_user_profile` returned completed/ok true; admin revoke HTTP 200 scrubbed cache/account id to 0 and old token received 401; audit chain valid 9 events, zero JWT markers; app deleted 204 zero residual app/SP, temp secrets/config/data removed; no email/Teams side effect. Successful-code consumption scrub now live-validated alongside denied-callback/maintenance/session expiry scrub.

- Extended missing-certificate connection-test integration fixture to also fetch `/api/admin/security` and assert the configured active Graph connection surfaces a high `credential_file_unavailable` finding with the safe connection title, and that the missing file path is absent from the response. 82 backend tests pass.

- Startup now evaluates file-backed credential health for active Graph connections once after database seeding and emits structured warnings (`CredentialHealthStartup`: severity/code/connection id/description) for configured certificate/assertion findings so operators see missing, unreadable or expired credentials even before opening the admin console. Check failure logs only error type and never fails startup. 82 backend tests pass (helper and API wiring covered; startup emission not directly asserted).

- Startup credential-health logging smoke-verified locally: bootstrapped isolated gateway, registered active Application connection with nonexistent certificate path, restarted gateway and observed one `CredentialHealthStartup` warning carrying high/`credential_file_unavailable` plus safe connection id/description; missing path was absent from logs. Temporary data/config removed, listener closed. Logging regression tests remain unit/API-level.

- Extended audit export boundary test: after asserting 5,002 matching rows truncate to 5,000 with `truncated=true`, deletes two fixture events and asserts exactly 5,000 matching rows returns `exported=5000`, `totalMatching=5000`, `items=5000` and `truncated=false`. 82 backend tests pass.

- Startup credential-health logging now also warns for active Graph connections with no configured server-side credential (`connection_credential_missing`, high when an active agent references it else medium) instead of skipping them. Local smoke with isolated gateway/connection confirmed one safe `CredentialHealthStartup` warning at medium severity for an active Graph connection without credentials and no active agents; temporary data/listener cleaned. 82 backend tests pass.

- Credential health now opens/read-checks non-PEM certificate files (`.pfx`/`.p12` and other runtime loader formats) instead of only `File.Exists`; opaque-readable PFX fixture documents that content parsing/expiry remains intentionally deferred to the runtime loader at token acquisition to avoid importing keys into the host key store. Auth guide updated. Also advanced the deterministic clock by 1 ms between the two approval-pagination fixture requests so CreatedAt ordering assertions do not depend on ID sort when timestamps tie (82 backend tests pass).

- Focused review fixes: (1) `InMemoryRateLimiter` releases its window lock before cleanup takes the cleanup lock, removing a lock-order deadlock between concurrent first acquisitions; concurrency regression runs 8 workers × 250 acquisitions under a 5s bound. (2) OAuth start/callback/revoke transactions now append audit before any state write, and approval create/approve/reject/complete/fail/expire mutations run inside `IAuditService.ExecuteSerializedAsync` under the chain gate with state change + audit in one DB transaction, eliminating the audit-gate/SQLite-write lock inversion and post-commit missing-audit window (state changes roll back if audit fails). (3) Policy simulator uses a request sequence to discard stale in-flight results after agent/tool/arguments change, clears stale selections when an agent leaves the policy, and disables Run unless the selected agent exists. (4) Activity relative time window is anchored in state, recomputed on Refresh/filter change, and export computes `since` at export time instead of reusing an old query timestamp; query helper test added. (5) Mobile navigation marks the closed sidebar inert + aria-hidden, makes the background inert while open, moves focus to Close, traps Tab in the sidebar, restores focus to Open on Escape/close, and returns focus to main on route navigation; Playwright mobile test asserts inert/focus restoration. (6) PolicyValidator reports null rules and null time windows as validation errors instead of HTTP 500; Policy test added. (7) Agents console uses a shared client `policyAllowsTool` helper mirroring server `*`/trailing-wildcard and deniedTools semantics; Vitest added. Backend 83 tests (Policy 15); admin 25 Vitest across 7 files; full verify-ui passes 13 Playwright, 0 Axe on 6 surfaces.

- Registry mutations now persist state and audit atomically under the serialized audit gate: agent create/update/status/key-rotation, connection create/update/status, and policy create/update run inside `IAuditService.ExecuteSerializedAsync` plus one DB transaction (audit gate acquired before any write transaction; rollback on failed validation/conflict/audit). Policy-name conflict rolls back cleanly; policy updates write version, revision, and `policy.updated` audit in one commit. Backend 83 tests pass.

- Added registry audit-failure rollback integration test with a switchable `IAuditService` wrapper that throws on audit append: creating an agent through `RegistryService` fails, no agent row commits, no `agent.created` audit event remains, audit chain stays valid, and the serialized gate is released (84 backend tests / 44 Security total).

- Added approval audit-failure rollback regression: switchable audit wrapper lets `CreatePendingAsync` persist normally then fails audit on `ApproveAsync`; approval row remains Pending with DecidedAt/DecidedBy null, no `approval.approved` audit event persists, chain valid (85 backend tests / 45 Security total).

- Registry audit-failure rollback test now also clears the failure switch and appends a subsequent audit event under a 2s bound, proving `ExecuteSerializedAsync` releases the semaphore on exception and the scoped AuditService is reusable (85 backend tests pass).

- Added policy update audit-failure rollback regression: updating an active policy's description/note while audit append fails throws and rolls back version, description, updater, new revision row and `policy.updated` event; chain remains valid (86 backend tests / 46 Security total).

- Added OAuth authorization-start audit-failure rollback test: with switchable audit wrapper failing append, authorize endpoint returns non-redirect failure, no DelegatedOAuthRequests row or delegated.authorization_requested audit event commits, chain remains valid, and clearing failure allows a bounded recovery append (87 backend tests / 47 Security total).

- Added OAuth session revoke audit-failure rollback test: when audit append fails, revoke returns `revocation_failed`, session remains unrevoked with encrypted cache/account id intact and no `delegated.session_revoked` event; chain valid. Clearing failure lets the same service revoke successfully, scrubbing cache/account id and appending the event (88 backend tests / 48 Security total).

- Added OAuth callback session-issuance audit-failure rollback test: callback fails without exposing a session token, rolls back DelegatedSessions and delegated.session_issued, but keeps the one-time request consumed and PKCE verifier cleared; chain valid. Clearing failure still rejects replay of the consumed state with no second exchange/session (89 backend tests / 49 Security total).

- Stabilized command-palette Playwright test by waiting for the filtered Agents option to be marked `aria-selected=true` before pressing Enter, preventing navigation-before-filter race; full verify-ui passes (25 Vitest, 13 Playwright, 0 Axe violations on 6 surfaces, 13 refreshed screenshots).

- Extended registry audit-failure rollback regression to connection creation and policy creation: failing audit append rolls back connection row/audit and policy+revision/audit respectively, chain remains valid (89 backend tests pass).

- Security headers now add `X-Robots-Tag: noindex, nofollow` on all responses and defense-in-depth `Cache-Control: no-store` for `/oauth` in addition to `/api` and `/mcp`; header regression covers X-Robots and /oauth no-store (89 backend tests pass).

- Post-header-hardening full UI verification passed: 25 Vitest over 7 files, 13 Playwright E2E including mobile inert/focus, accessibility, approval, policy simulator and export download flows; 0 Axe violations on 6 surfaces; 13 screenshots refreshed. Backend 89 tests remain passing.

- Documented in `ARCHITECTURE.md` that admin registry mutations, approval transitions and Mode A request/session/revocation state changes acquire the serialized audit gate before DB write transactions and commit state + audit atomically with rollback on audit/transaction failure.

- Post-hardening real-CLI compatibility smoke re-run on current gateway: Claude Code v2.1.310 PASS for direct HTTP MCP and bundled stdio bridge (`mcp list`/`get` Connected), OpenCode v2.0.6 PASS connected, Codex 0.154.0 streamable HTTP bearer-env config accepted/enabled; Hermes Agent skipped (requires modifying user profile/install).

- Final post-hardening verification: `dotnet build M365AgentGateway.sln -c Release --no-incremental --nologo` succeeded with 0 warnings/0 errors; `pnpm --dir apps/admin-console audit --prod` and `pnpm --dir apps/mcp-stdio-bridge audit --prod` both report no known vulnerabilities. Existing 89 backend / 25 Vitest / 13 Playwright suites remain passing.

- Synced `docs/architecture/FEATURE_INVENTORY.md` with latest verified hardening: malformed policy validation, atomic audit/state rollback tests, rate-limiter lock-order concurrency test, export exact-boundary coverage, credential health/startup wiring and 25 Vitest across 7 files.

- Added `X-Permitted-Cross-Domain-Policies: none` to all gateway responses (blocks legacy cross-domain policy-file loading); header regression asserts it alongside X-Robots/no-store/COOP/CORP/HSTS (89 backend tests pass).

- Re-verified full console after adding `X-Permitted-Cross-Domain-Policies: none`: 25 Vitest across 7 files, 13 Playwright E2E, 0 Axe violations on 6 surfaces, 13 screenshots refreshed; backend 89 tests pass.

- `AuditService.AppendCoreAsync` now detaches the newly added AuditEvent entity when `SaveChangesAsync` throws, preventing a phantom `Added` entity from being retried by later persistence in the same scoped DbContext. Nested serialized-gate append path shares this behavior; 89 backend tests pass.

- Admin console HTML shell (`/admin/`, `/admin/index.html`) now receives `Cache-Control: no-store` in addition to APIs/MCP/OAuth; header test covers `/admin/`. Static hashed assets remain cacheable; 89 backend tests pass.

- Extended admin shell `Cache-Control: no-store` coverage to the no-trailing-slash `/admin` path and added a header regression assertion; 89 backend tests pass.

- Hardened Entra authority configuration: startup rejects missing/non-HTTPS `Gateway:Entra:AuthorityHost`, credentials/userinfo, query, fragment or extra path (must be explicit HTTPS origin); new `EntraAuthorityValidation` unit test covers valid tenant-cloud origins and invalid forms (90 backend tests / 50 Security total).

- Full UI regression re-verified after startup HTTPS authority hardening: 25 Vitest across 7 files, 13 Playwright E2E, 0 Axe violations on 6 surfaces, 13 screenshots refreshed; backend 90 tests pass.

- Added admin console build performance budgets to `verify-ui`: total emitted JS ≤ 950 KiB, gzip JS ≤ 350 KiB, largest JS chunk ≤ 640 KiB, CSS ≤ 64 KiB. Current measured build passes at JS 789.7 KiB / 232.9 KiB gzip / largest 548.1 KiB and CSS 42.8 KiB; full verify-ui passes 25 Vitest, 13 Playwright, 0 Axe on 6 surfaces, 13 screenshots refreshed.

- Pinned all GitHub Actions workflow steps to immutable full commit SHAs with version comments (`actions/checkout`, `setup-dotnet`, `setup-node`, `upload-artifact`, `pnpm/action-setup`, Docker buildx/build-push, CodeQL init/analyze, dependency-review-action v4.9.0); Dependabot github-actions monitoring remains enabled for updates. Addresses roadmap supply-chain pinning item. Updated `verify-deploy.mjs` action-pin rule to accept version tags or full 40-hex commit SHAs; verify-deploy passes 274 checks. Workflow execution itself remains unverified locally.

- ROADMAP supply-chain note updated: GitHub Action full-SHA pinning, Dependabot monitoring and least-privilege workflow permissions are implemented/verified statically; SBOM generation, signed images and base-image digest pinning remain open.

- Pinned all Dockerfile base images to multi-architecture manifest digests resolved from Docker Hub/MCR: Node 22-bookworm-slim `sha256:bb1bfa8e…`, .NET SDK 10.0 `sha256:75e4e163…`, ASP.NET 10.0 runtime `sha256:48d99854…`; `verify-deploy` passes 274 static checks (Docker build itself unexecuted locally, no Docker runtime). SBOM and signed images remain open.

- Added `scripts/verify-sbom.mjs`: builds deterministic path-free CycloneDX 1.5 JSON from resolved NuGet inventory (`dotnet list ... --format json`) and pnpm workspace license/version data, deduplicates 387 components (98 NuGet, 289 npm), asserts uniqueness/readback and writes ignored `artifacts/sbom.cdx.json` (deterministic SHA-256 `b82ee370…`). Local inventory only; not validated by a dedicated CycloneDX schema/signing tool. Update roadmap/scorecard.

- Documentation style pass across tracked Markdown: normalized prose and heading em dashes, converted list leads to colons, replaced padded wording ("additionally", "actionable", "robust"-class terms where they carried no technical meaning), tightened the README readiness summary, and corrected stale test counts in README/FEATURES. Preserved tables, fenced code, commands, links, quoted gateway error text and historical validation records.

- Live validation: thirteenth private-tenant run validated `Gateway.Administrator` Entra-role onboarding and role-removal enforcement using dedicated ephemeral apps in the Avarante Chrome profile. Role-bearing token passed live signature/issuer/audience/tenant/client/scope/role checks, accessed `/api/admin/overview` and connections (`200`), created a fixture connection (`201`), and was refused by `/mcp` (`403`). Removing the role assignment produced a token without `roles` after propagation; the same gateway returned `401` on admin and MCP endpoints. All temporary grants/apps/SPs and data were removed; no tenant write side effect remained. Updated live report, scorecard, gates, features and inventory.

### Fixed / hardened

- An identifier of `.` or `..` is now refused: it changed which Microsoft Graph path a tool called, including when posting a Teams message.
- Three MCP error responses (unauthenticated, cancelled, internal error) now carry the request's correlation ID.
- Recorded the actual test-project command (StaticWebAssetsEnabled=false) in scorecard executed evidence and added later backend-hardening snapshot to docs/product/FEATURE_INVENTORY.md (147/105) without rewriting historical product-audit 90-test snapshot; linked newer controls to architecture inventory/matrix. Static verifiers pass; no code/test change.

- Added Security regression for AdminTenantIds pinning on scoped roles: approver and auditor tokens from another explicitly allowed onboarding tenant return401, pinned approver lists approvals200. Backend147 tests (105 Security); update counts/evidence/auth/inventory/changelog.

- Strengthened recipient allowlist regression: seed a valid Approved external-recipient binding via ApprovalService, then call m365_send_email through MCP; guard denies recipient_domain_not_allowed and binding remains Approved with ConsumedAt null, proving tightened guard runs before approval lookup/consume. Backend146 tests (104 Security) unchanged; update TT13/inventory/deployment/ADR15/operations/changelog.

- Updated ADR 0014 to record approval audit actorType attribution (Approver vs Administrator/bootstrap) and highest-scope-only role effect alongside self-approval guard. No code/test-count change (146 tests / 104 Security); static docs verifiers pass.

- Enforced Mode A AllowedUserObjectIds on existing delegated sessions during MCP authentication: normalized session user must be listed when nonempty, otherwise generic401 with delegated_session_user_not_allowed auth-failure audit. Extended allowlist integration by inserting a valid unexpired session for a nonlisted user and asserting rejection/audit. Backend146 tests (104 Security) unchanged; docs/ADR/TT07/THR04/inventory/changelog updated.

- Added concurrency/audit Security regression `Fifty_concurrent_read_calls_complete_with_distinct_requests_and_valid_audit_chain`: 50 simultaneous official MCP profile reads complete under30s with 50 distinct request IDs, no token text, exactly50 tool.invocation audit rows and valid hash chain. Backend 146 tests (104 Security); TT-19/THR-19 Partial (single synthetic agent, no p95/50-agent soak), coverage15/15/1; update evidence/scorecard/inventory/changelog.

- Added ADR 0015 documenting optional global Mode A delegated-user GUID allowlist and outbound email recipient-domain allowlist, parser/config validation, enforcement ordering, audit/diagnostics behavior and scope/parity limits. Updated ADR index/count, roadmap progress and changelog. 145 backend tests (103 Security) unchanged; static verifiers pass.

- Production `/api/admin/security` now emits medium `delegated_user_allowlist_disabled` when Mode A interactive delegated OAuth is enabled with empty AllowedUserObjectIds, remediation naming GUID allowlist/per-agent limitation; omitted once valid GUID configured. Added Production integration test. Backend 145 tests (103 Security); update TT-07/THR-04/counts/auth/deployment/ops/readme/inventory/evidence/changelog.

- Reordered Mode A callback checks so nonempty AllowedUserObjectIds rejects a nonmatching validated user before consent-completeness, preventing inconsistent consent_incomplete classification; test fixture with empty GrantedScopes asserts user-not-allowed audit/no session and no consent audit. Backend 144 tests (102 Security) unchanged; docs/evidence/inventory/changelog updated.

- Added optional global Mode A `Gateway:DelegatedOAuth:AllowedUserObjectIds` GUID allowlist validated at startup. Callback rejects valid nonmatching Entra oid after consent check before session/token creation with 400, no row and persisted delegated.authorization_failed delegated_user_not_allowed; matching GUID normalized case-insensitively issues session. Security integration covers denial audit/no session, uppercase allowed match and invalid startup. Backend 144 tests (102 Security); TT-07/THR-04 Partial, coverage15/14/2; update auth/deployment/env/operations/README/inventory/scorecard/evidence/changelog.

- Added regression assertion to MCP approval flow that bootstrap administrator approval persists actorType=Administrator, actorId=bootstrap-admin, reasonCode=human_approved after actorType propagation change. 143 backend tests (101 Security) unchanged; update TT-04/changelog.

- Fixed approval audit attribution for dedicated approvers: ApprovalService Approve/Reject optional actorType (default Administrator for existing callers), endpoint derives Approver for CredentialKind.EntraApproverToken and Administrator otherwise; self-denial/approved/rejected events use it. Approver Security tests assert actorType=Approver and actorId=oid across decision/rejection/self-denial; admin behavior unchanged. Backend 143 tests (101 Security); update docs/API/operations/inventory/scorecard/evidence/changelog.

- Hardened email recipient parser to reject whitespace/control, multiple @, leading/trailing domain dots before matching; added direct Security helper Fact for malformed/missing/non-string/empty args and case-insensitive exact allowed recipients. Backend 143 tests (101 Security); update counts/evidence/deployment/inventory/changelog.

- Strengthened recipient-allowlist regression: denied external email asserts persisted `tool.invocation` audit with tool=m365_send_email, policyDecision=deny and reasonCode=recipient_domain_not_allowed in addition to no pending approval. Backend 142 tests (100 Security) unchanged; update TT-13/THR-13/inventory/changelog.

- Added optional global `Gateway:Email:AllowedRecipientDomains` exact-domain allowlist enforced in ToolExecutionPipeline for m365_send_email before rate limit/approval. Invalid lowercase/ASCII-domain config fails startup; disallowed recipients return denied/recipient_domain_not_allowed policy category and create no pending approval; exact case-insensitive domain allowed. Official MCP Security tests cover denial, no approval row, allowed pending, default-empty external allowed and invalid startup entries. Backend 142 tests (100 Security); TT-13 Missing→Partial (global guard only, not BuiltIn/OPA parity), coverage 15/13/3; docs/env/operations/readme/scorecard/inventory/evidence/changelog updated.

- Added ADR 0014 documenting scoped Entra approver/auditor roles, priority, endpoint matrix, canonical admin aliases, self-approval guard and residual limits; updated ADR index/count, roadmap progress and changelog. 140 backend tests (98 Security) baseline unchanged; static verifiers pass.

- Tightened scoped principal roles to carry only effective canonical highest role (approver/auditor) rather than raw validated role set; admin retains validated roles plus canonical admin. Added Security integration mixed Approver+Auditor token: detail 200, audit/security 403. Backend 140 tests (98 Security); update counts/evidence/auth/inventory/changelog.

- Added approver integration regression using TestSigningAuthority default oid `user-object-id-1` as pending initiator: Entra `Gateway.Approver` token receives 403 self_approval_forbidden on its own action and approval remains pending. Backend 139 tests (97 Security); update counts/TT04/inventory/operations/changelog.

- Added dedicated optional Entra `Gateway.Approver` role with handler priority admin>approver>auditor and `ApproverOnly`/`ApprovalMetadataRead` policies. Approvers can list approvals, read decrypted detail and approve/reject distinct-initiator actions; denied policies/keys/audit/security/settings/diagnostics/agents/overview. Updated audit/admin list policies so auditor still only metadata; reserved admin aliases now include Gateway.Approver (case-insensitive/padded rejected). Security integrations verify approver approval/rejection, denials, auditor non-decision and custom/invalid role behavior. Backend 138 tests (96 Security); TT-04 Exists coverage 15/12/4; THR-05/09 partial controls; docs/API role matrix/auth/deploy/README/operations/inventory/scorecard/evidence/changelog updated.

- Tightened admin role alias startup validation: reject surrounding whitespace and case-insensitive reserved Gateway.Agent/Gateway.Auditor variants in addition to blanks. Extended Security test values. 136 backend tests (94 Security) pass; docs/evidence/changelog updated; no count change.

- Refreshed scorecard audit/observability area 8→8.5 for optional read-only auditor role, custom admin role canonicalization/reserved-role startup rejection and 136-test evidence; offline mean 8.7→8.8. Live/production readiness stay 3.0/NOT production-ready. Added least-privilege Entra role step to OPERATIONS runbook; docs/static verifiers pass. No test count change.

- Fixed configurable `Gateway:Admin:AdministratorRole`: non-default custom admin role tokens previously failed canonical authorization checks. Handler now canonicalizes validated admin to `Gateway.Administrator` principal/claim for policies. Startup rejects blank/whitespace or reserved `Gateway.Agent`/`Gateway.Auditor` admin role names to prevent auditor elevation by misconfiguration. Security tests verify custom alias gets admin session, auditor stays non-admin audit-only, invalid values fail startup. Backend 136 tests (94 Security); update counts/evidence/auth/deployment/inventory/changelog.

- Added optional read-only Entra auditor role (`Gateway.Auditor` constant): handler maps exact auditor role (without admin role) to `CredentialKind.EntraAuditorToken` with same tenant pinning; new `AuditReadOnly` authorization policy allows admins or auditors only on GET audit/export/verify and approvals metadata list. Decrypted approval detail, approve/reject, security/settings/diagnostics/agents/policies remain admin-only. Security integration uses real validated Entra token fixture, creates pending approval, verifies auditor 200 metadata without arguments and 403 on detail/mutations/other admin views, admin detail still 200, pending unchanged, near-match role 401. Backend 134 tests (92 Security); TT-29/THR-29 Partial, coverage 14/12/5; update auth/deployment/API/README/inventory/scorecard/evidence/changelog.

- Exposed opt-in hardening defaults in appsettings.json: AgentKeys.MaxAgeDays=0, AgentKeys.AllowedSourceCidrs=[], Concurrency.MaxInFlightPerAgent=0, DataProtection.RequireEncryptedKeyRing=false. No behavior change; clarifies discoverable safe-preserving defaults. 133 backend tests (91 Security) and static verifiers pass; changelog updated.

- Added operations runbook "Production hardening checklist (opt-in controls)" covering Production security findings, PKCS#12 key-ring encryption/clearance of existing items, data-directory ownership/warnings, global agent-key max age/source CIDRs/rotation audit, process-local per-agent concurrency bound, and re-verification limits. No test-count change (133 tests / Security 91); all docs verifiers pass.

- Added non-mutating Unix data-directory permission inspection: existing configured directories with any group/other bits (or failed inspection) emit startup warning; owner-only 0700 does not. Helper `HasGroupOrOtherAccess` tested for 0700/0750-style/other-read. Backend 133 tests (91 Security); update counts/evidence/auth/deployment/ADR/inventory/changelog.

- Production `/api/admin/security` now emits low `agent_concurrency_limit_disabled` when MaxInFlightPerAgent=0, recommending bounded value and distributed limiter for replicas. Extend Production overview test; verified encrypted Production host with MaxInFlight=4 omits finding. 132 backend tests (90 Security); update deployment/readme/threat/inventory/changelog; no count change.

- Added optional process-local per-agent MCP in-flight bound `Gateway:Concurrency:MaxInFlightPerAgent` (0 disabled..1000). Singleton limiter releases lease in using/finally after pipeline; excess same-agent calls fail fast with MCP `rate_limited`/`agent_concurrency_limited`, category rate_limit, retryAfterSeconds=1; distinct agents independent. Security integration uses blocking provider TCS and official MCP clients to hold call, assert denial/other-agent success, then release and success; invalid range fails startup. Backend 132 tests (90 Security); TT-20 evidence remains Partial for process-local/opt-in/no HTTP header/Graph Retry-After; update docs/inventory/counts/changelog.

- Refreshed QUALITY_SCORECARD offline-verifiable mean from 8.6 to 8.7 with explicit evidence: identity stays 8.5 with expanded evidence for optional key lifecycles/source CIDR and certificate key-ring/startup hardening (policy caps this offline identity area below 9), approvals 9→9.5 (queue cap concurrency/expiry release and self-approval denial), backend 8.5→9 (130 tests, deterministic security regressions). Live 3.0, production 3.0 and NOT production-ready readiness unchanged; GATES summary aligned. No test count change; all static verifiers pass.

- Removed dead `Gateway:RateLimit:RetryAfterSeconds` setting/class from default appsettings (never read; actual retryAfterSeconds is computed per-agent/category from remaining minute window). Strengthened rate-limit Security/MCP test with fixed clock at :20 asserting exact 40-second retry and recovery after boundary. 130 backend tests (88 Security) unchanged; update TT-20/changelog.

- Added end-to-end Security/MCP regression `Provider_injection_reaches_mcp_only_in_data_and_never_gateway_envelope_fields`: test IProviderRegistry injects prompt text into mock profile data, official MCP client calls tool through real pipeline; injection appears only in text data.displayName and structuredContent data, status/meta gateway fields clean, error/approval absent, no tokens. Backend 130 tests (88 Security); TT-14 Exists, coverage 14/11/6; update threat/inventory/counts/evidence/changelog.

- Harden PKCS#12 certificate loading flags: use `EphemeralKeySet` on Linux/Windows to avoid importing private keys into an OS key store; retain platform-required `DefaultKeySet` on macOS. 129 backend tests (87 Security) pass on macOS branch; update auth/deployment/ADR/changelog. No count change.

- Added Security corpus regression `Prompt_injection_corpus_stays_in_untrusted_data_and_never_becomes_envelope_control_fields`: five instruction/tool-output injection patterns survive ResponseSanitizer only in data.subject/displayName, envelope status/meta unaffected and error/approval null. Backend 129 tests (87 Security); TT-14 Missing→Partial, coverage 13/12/6; update threat/inventory/counts/evidence/changelog. End-to-end pipeline fixture remains pending.

- Updated README security summary to distinguish optional global agent-key lifetime/source-CIDR policies from per-agent controls, describe Production security-overview findings, and state key-ring/inode at-rest defaults and residual limits. No test-count change (128 tests / Security 86); docs verifiers pass.

- Fixed owner-only Unix data-directory hardening to apply only to directories created by the process; pre-existing/configured directories are never chmodded (avoids changing mounts or root). Security test creates a pre-existing 0750-style directory, starts gateway and verifies mode unchanged; newly created test overrides DataDirectory. Backend 128 tests (86 Security); update docs/evidence/counts/changelog.

- Restricted created data directory on Unix-like hosts to owner-only 0700 permissions with warning if chmod fails (Windows ACLs operator-managed). Security integration verifies mode; docs clarify key-ring/backups and existing payload clearance. Backend 127 tests (85 Security); update counts/evidence/auth/deployment/ADR/inventory/changelog.

- Added ADR 0013 documenting opt-in PKCS#12 Data Protection key-ring encryption, global agent-key max age/source CIDRs, audit/error behavior, Production diagnostics and residual limits. Updated ADR index, roadmap progress and ADR count; static verifiers pass with 126 backend tests unchanged.

- Hardened key-ring certificate loading errors: wrap PKCS#12 CryptographicException in InvalidOperationException naming CertificatePath/CertificatePassword, preserving inner exception without echoing password. Security regression wrong-password startup asserts safe message and no secret in error text. Backend 126 tests (84 Security); update counts/evidence/auth/inventory/changelog.

- Production `/api/admin/security` now emits low `agent_key_source_restriction_disabled` when AgentKeys:AllowedSourceCidrs is empty, with exact egress CIDR remediation. Extended Production overview test; verified encrypted Production host with MaxAgeDays=30 and loopback CIDR omits both agent-key findings. 125 backend tests (83 Security); update auth/threat/inventory/scorecard stale MCP count/changelog.

- Production `/api/admin/security` now raises medium `agent_key_lifetime_unbounded` when AgentKeys:MaxAgeDays=0, with bounded-rotation remediation. Tests assert finding in default Production and omission when MaxAgeDays=30 on the encrypted Production host. 125 backend tests (83 Security); update auth/inventory/changelog.

- Production security overview now emits medium `data_protection_key_ring_requirement_not_enforced` when a key-ring certificate is configured but RequireEncryptedKeyRing is false. Key-ring Security test runs in Production and verifies enforced encrypted config omits unprotected finding while optional config reports medium. 125 backend tests (83 Security); no count change; update docs/changelog.

- Hardened Data Protection certificate validation: reject certificate outside NotBefore/NotAfter at startup. Tests verify expired PFX fails citing validity period and certificate-protected key ring clears Production `data_protection_unprotected_key_ring` finding. Backend 125 tests (83 Security); update counts/evidence/docs/changelog.

- Production `/api/admin/security` now emits high finding `data_protection_unprotected_key_ring` when Data Protection certificate path is unset, describing approval-argument/token-cache risk and remediation. Extended overview integration test to assert finding. 124 backend tests (82 Security); update threat/inventory/changelog. No count change.

- Added optional certificate encryption for persisted Data Protection key ring: `Gateway:DataProtection:CertificatePath` loads PKCS#12 private-key certificate and calls `ProtectKeysWithCertificate`; `RequireEncryptedKeyRing=true` fails startup without usable certificate. Security tests generate self-signed PFX, verify key XML contains `encryptedKey` and payload protect/unprotect works; startup failure tests missing cert. Backend 124 tests (82 Security); mark THR-11/TT-02 partial, coverage 13/11/7; update auth/deployment/inventory/docs/changelog. Default remains unencrypted unless configured.

- Extended agent-key rotation test: after rotating an expired key, the replacement authenticates while the old credential remains 401. No count change (122 tests / Security 80); update TT-06/changelog.

- Extended MCP Origin Security coverage to verify normalizing uppercase scheme/host with explicit default port `HTTPS://GATEWAY.EXAMPLE.TEST:443` matches configured origin and reaches auth. No count change (122 tests / Security 80); update TT-26/changelog.

- Added agent-key lifetime boundary regression: `MaxAgeDays=0` keeps key usable after 3650-day clock advance (disabled), while -1 and 3651 fail startup citing MaxAgeDays. Added commented AgentKeys settings to .env.example. Backend 122 tests (80 Security); update counts/evidence/TT-06/changelog.

- Added optional global agent-key source CIDR allowlist `Gateway:AgentKeys:AllowedSourceCidrs`. Invalid IP/CIDR entries fail startup; nonempty list resolves source via trusted-proxy-aware `ClientIpResolver` and rejects unmatched source with generic 401/audit `agent_source_not_allowed`. Added Security integration for denied source and invalid config, plus IPv4/IPv6 match/bounds assertions. Backend 121 tests (79 Security); update TT-06 evidence, threat/auth/deployment docs and counts/changelog. Per-agent CIDR/lifetimes remain pending. Extended Security test now asserts persisted auth.failure reasons agent_key_expired and agent_source_not_allowed, and assigns loopback RemoteIpAddress via test StartupFilter to verify an allowed source authenticates. Mark TT-06 Exists; coverage 13 Exists / 10 Partial / 8 Missing.

- Added optional global local-agent-key lifetime: `Gateway:AgentKeys:MaxAgeDays` (default disabled, 0..3650 validated at startup). Handler rejects `m365agt_` keys older than max age from `KeyRotatedAt` or `CreatedAt` with generic 401/audit `agent_key_expired`; rotating key resets lifetime. Security integration verifies pre-expiry auth, post-expiry 401 and rotation new key authenticates. Backend 120 tests (78 Security); update TT-06 partial/coverage 12/11/8, auth/deployment docs, counts/evidence and changelog.

- Added approval expiry-capacity Security regression: fill 20 pending TTL15m, verify 21st blocked, advance mutable clock 16m, verify new request succeeds; only one pending is unexpired while all 21 status rows remain for expiry worker/audit. Backend 119 tests (77 Security); update counts/evidence, TT-18 and changelog.

- Added concurrency Security regression for approval queue cap: 30 parallel CreatePendingAsync calls using separate DI scopes/services against same SQLite DB yield exactly 20 created, 10 ApprovalCapacityExceededException, and exactly 20 persisted pending. Backend 118 tests (76 Security); update counts/evidence, TT-18 and changelog.

- Extended Host-filtering Security integration to verify default IPv6 loopback `[::1]:5080` is accepted alongside localhost/127.0.0.1. No test-count change (117 passed / Security 75); update TT-26 evidence/changelog.

- Bounded provider response property names: `MaxPropertyNameLength=512`, checked before key normalization/writing so oversized names fail `response_too_large` instead of buffering/writing unbounded JSON field names. Added 513-char key regression. 117 backend tests (75 Security); no count change.

- Added `MaxObjectProperties=2000` bound to response sanitizer so wide provider objects fail early with `response_too_large` before scanning unbounded properties. Regression separates the 2001-property cap from the incremental 512 KiB byte bound using 100 x 8192-byte fields. 117 backend tests (75 Security); no count change.

- Made response sanitizer size bound incremental: after each object property and array item it checks `Utf8JsonWriter.BytesCommitted + BytesPending`, throwing `response_too_large` once output exceeds 512 KiB instead of buffering the entire serialized response first, without forcing a stream flush on every property. Added wide-object regression (7000 properties). 117 backend tests (75 Security); no count change.

- Expanded response sanitizer key defense-in-depth: sensitive keys now also strip privatekeypem/clientcertificate/certificatepassword/sharedsecret/encryptionkey/signingkey; content keys also strip bodycontent/rawbody/contentbody/mimecontent/encryptedcontent/singular attachment. Regression fixture asserts all are removed. 117 backend tests (75 Security); no count change.

- Extended approval-capacity persistence regression: after filling one agent to 20 and rejecting its 21st, a distinct second seeded agent can still create a pending request, proving capacity is per-agent. No count change (117 tests / Security 75); docs verifiers pass.

- Added normalized `uniquebody` to response sanitizer content-key stripping and extended regression fixture to confirm Graph-style uniqueBody objects are removed. 117 backend tests (75 Security) pass; no count change.

- Hardened response sanitizer content-key stripping with `bodytext` (covers bodyText/body_text), `htmlbody`, `textbody` and `rawcontent`. Extended sanitizer regression fixtures/assertions confirm each is removed while safe fields remain. No test-count change (117 passed / Security 75); update inventory and changelog.

- Verified Production Release Kestrel startup fail-fast with `AllowedHosts=*` (nonzero exit, message names AllowedHosts) and exact public host enforcement with `AllowedHosts=gateway.example.test` (matching Host health 200, localhost 400). Temp process/data removed; record in GATES/scorecard/changelog.

- Added Production metadata startup regression: enabled `McpOAuthMetadata` with HTTP loopback `PublicBaseUrl` throws InvalidOperationException even with valid strict AllowedHosts. Backend 117 tests (75 Security); update counts/evidence, inventory and changelog. Full docs verifier may remain blocked by parallel untracked docs/design broken links outside this change.

- Added per-agent pending approval queue cap of 20 unexpired requests in `ApprovalService.CreatePendingAsync` under the serialized audit gate. Identical pending binding still reuses existing request before capacity check; 21st distinct pending request throws `ApprovalCapacityExceededException`. Pipeline catches it as denied `approval_queue_full` with retry-after-resolution guidance. Added Security persistence test creating 20, verifying reuse does not consume capacity, and 21st refused with count unchanged. Backend 115 tests (74 Security); mark THR-18 mitigated/TT-18 Exists, coverage 12/10/9; update inventory, counts/evidence and changelog. Added official MCP client integration seeding 20 pending then writing a 21st distinct request: no provider execution, envelope Denied approval_queue_full, pending remains 20. Backend now 116 tests (MCP 11, Security 74); update counts and TT-18 evidence.

- Added Production startup validation: `AllowedHosts` must be nonempty and cannot contain `*`; wildcard or whitespace-only values throw `InvalidOperationException`. Security regression covers `localhost;*` and blank values in Production while existing Development tests stay green. Backend 114 tests (73 Security); update Host-filtering docs, THR-26/TT-26 evidence, inventory and changelog.

- Explicitly registered app-level `UseHostFiltering()` before security/auth middleware and verified Release Kestrel with strict server appsettings: foreign Host 400, localhost 200, foreign/opaque MCP Origin 403, same/no Origin reach auth 401, no unhandled log error. Temp process/data removed. Record local smoke in GATES/scorecard (Compose/Helm runtime still unverified).

- Added MCP Origin validation middleware: browser-originated `/mcp` requests with foreign, malformed, opaque `null` or multi-value Origin return `403 forbidden_origin`, while configured canonical PublicBaseUrl origin, exact request origin, and non-browser requests without Origin continue to bearer authentication. Added Security integration covering all five cases. Backend 113 tests (72 Security); mark THR-26 mitigated/TT-26 Exists and coverage 11/10/10; update DEPLOYMENT, inventory, counts/evidence and changelog.

- Hardened Host filtering for DNS rebinding: server `AllowedHosts` defaults to exact loopback hosts instead of `*`; unlisted Host returns 400. Compose forwards configurable `AllowedHosts` (default loopback); Helm appends configured ingress hosts and sets readiness/liveness probe Host headers to localhost. Added Security integration proving unlisted Host 400, allowed loopback 200 and untrusted X-Forwarded-Host cannot override. Backend 112 tests (71 Security); update DEPLOYMENT/.env example, THR-26/TT-26 partial, coverage 10/11/10, inventory and changelog. Origin rejection still pending.

- Restricted `GraphMicrosoft365Provider` to global `graph.microsoft.com/v1.0` until sovereign authority/token scope alignment exists. Token acquisition only requests global Graph scope, so sovereign hosts could previously reach provider validation despite mismatched resource. Added 8-case Security Theory rejecting sovereign, lookalike, HTTP, beta, userinfo and query URLs with `provider_configuration_error` before network. Backend 111 tests (70 Security); update TOKEN_SECURITY sovereign gap, TT-16 partial/coverage, inventory, counts/evidence and changelog.

- Live-validated explicit Entra v1 rejection with a real Azure CLI Graph token (`ver=1.0`): isolated Release gateway configured for its tenant/client/audience/scope returned `401` plain `Bearer` on admin overview and `/mcp`; persisted `auth.failure` audit reason `token_version_unsupported`, outcome rejected, category entra-token; logs had no JWT marker or signature exception. Temp process/data removed; no tenant resource changed. Recorded in LIVE_VALIDATION, scorecard, GATES, TOKEN_SECURITY, inventory and changelog.

- Extended self-approval Security coverage with persisted SQLite/audit integration: real `ApprovalService.CreatePendingAsync` produces pending approval; case-insensitive trimmed self id returns `self_approval_forbidden`, leaves status Pending and DecidedBy null, appends `approval.self_approval_denied` audit with reason; different admin then approves successfully. Backend 103 tests (62 Security); update counts, threat evidence and changelog. Extended same test with bootstrap-admin self-approval through `/api/admin/approvals/{id}/approve`: HTTP 403, `self_approval_forbidden`, unchanged pending state and denial audit; TT-03 now Exists (coverage 10 Exists / 9 Partial / 12 Missing), THR-05 remains partial for single-admin policy+approve chain.

- Added approval self-approval guard: `ApprovalService.ApproveAsync` compares the deciding administrator identity with the approval initiating `UserObjectId` (trimmed, case-insensitive) before mutation. Matching pending requester gets `403 self_approval_forbidden`, no state change, and `approval.self_approval_denied` audit event; reject path remains allowed. Added Security unit matcher test. Backend 102 tests (61 Security); mark THR-05/TT-03 partial pending persisted endpoint integration test; update counts/evidence/changelog.

- Added optional `Gateway:Entra:AdminTenantIds` tenant allowlist for role-bearing Entra administrator tokens. When set, admin tokens from any other tenant are rejected even if that tenant has an active Graph connection; empty/unset preserves existing multi-tenant behavior. Extended onboarding Security test to register a second active tenant connection and confirm its admin is rejected with the pin while the designated tenant remains accepted. Documented recommended pin and residual default sharing; backend 101 tests (60 Security) pass.

- Pinned Entra administrator onboarding: `Entra:AllowedTenants` is now honored only while no active Graph connection exists. After onboarding creates an active connection, a role-bearing admin token from another configured-but-inactive tenant is rejected; the active tenant remains accepted. Updated onboarding Security test, AUTHENTICATION.md, token-security residual gap and THR-01/TT-01 to partial. Backend 101 tests (60 Security) still pass.

- Added optional `Gateway:Entra:GatewayAudienceAliases` exact-audience allowlist to support the same Entra API presenting both client-ID GUID and `api://` App ID URI audiences. Validator still requires primary `GatewayAudience` and rejects unlisted audiences; duplicates/whitespace normalized. Security test covers primary, alias and unrelated rejection. Backend 101 tests (60 Security); close token-security single-audience gap and update auth/deployment docs, counts and changelog.

- Added explicit fail-closed Entra v1 token rejection: `ver=1.0` returns `token_version_unsupported` with v2 guidance before any metadata fetch or signature validation. Added Security regression asserting no metadata call. Backend suite now 100 tests (59 Security); update counts/evidence, authentication guidance and changelog.

- Updated docs/API.md with opt-in RFC 9728 metadata contract, configuration gates, MCP-only challenge behavior, no-store discovery headers and explicit unimplemented resource-indicator/DPoP/client-flow gaps. Corrected stale Entra token live-validation statement to distinguish what was and was not live-validated.

- Local Release smoke on loopback verified opt-in RFC 9728 metadata returns `200` with `no-store`/`nosniff`, canonical loopback resource, Entra organizations auth server and API scope; unauthenticated `/mcp` returns `401` generic body with `resource_metadata` challenge; no unhandled log error. Temp process/data removed. Recorded in scorecard and GATES.

- Documented opt-in MCP OAuth metadata configuration in AUTHENTICATION.md and DEPLOYMENT.md: canonical PublicBaseUrl rules, audience/scope derivation, MCP-only challenge behavior, startup rejection and remaining resource-indicator/DPoP/client-flow gaps. Added signing-key rollover behavior to authentication validation docs.

- Added opt-in RFC 9728 MCP protected-resource metadata: `/.well-known/oauth-protected-resource/mcp` publishes canonical `resource`, Entra `authorization_servers`, API scope, header bearer method and resource name only when `Gateway:McpOAuthMetadata:Enabled=true` and `Gateway:PublicBaseUrl` is canonical HTTPS (loopback HTTP only in Development). `/mcp` 401 challenge adds `resource_metadata` URL; other endpoints retain `Bearer`; metadata responses are `no-store`. Tests cover enabled endpoint/challenge, default-off/plain bearer, GUID scope construction and insecure/noncanonical/invalid origin rejection. Backend 99 tests (58 Security): added startup failure for enabled noncanonical/insecure origin and OAuth scope-token character validation. Enabled-mode test also asserts admin `/api/admin/overview` 401 keeps plain `Bearer` rather than MCP `resource_metadata`. DPoP, dynamic client registration, resource-indicator binding and live client flow remain open.

- Added THR-31 and TT-31 to the security threat model and test matrix for signing-key rollover and unknown-key refresh flooding; updated token-security guidance with the one-retry refresh, manager replacement, 30-second cooldown, cancellation and outage behavior. Corrected matrix test-count baseline to 95.

- Added Security regression `Caller_cancellation_propagates_while_rollover_metadata_refresh_is_in_flight`: unknown-key retry waits on blocked metadata refresh, caller cancels, validator propagates OperationCanceledException instead of converting it to an authentication/config error. Backend suite now 95 tests (54 Security).

- Added loopback Security regression `Concurrent_unknown_keys_allow_one_rollover_fetch_and_only_real_new_key_succeeds`: fifteen distinct unknown-kid tokens plus one valid rotated-key token run concurrently against the real metadata/JWKS server. Only the valid token succeeds; rejects return `invalid_token`; exactly one JWKS fetch occurs. Backend suite now 94 tests (53 Security).

- Hardened Entra signing-key rollover: `EntraTokenValidator` requests one OpenID metadata refresh only when validation throws `SecurityTokenSignatureKeyNotFoundException`, then retries against refreshed keys; known-key bad signatures do not trigger refresh. Because `ConfigurationManager.RequestRefresh` is throttled by its interval, `EntraConfigurationSource` replaces the cached manager to fetch rotated JWKS immediately, with a 30-second per-tenant cooldown against unknown-kid refresh flooding; its regular refresh interval is five minutes. Security tests cover unknown-key rollover with one refresh, zero refresh for known-key bad signatures, a real loopback OpenID metadata/JWKS rotation through `ConfigurationManager`, and cooldown suppression of repeated unknown-kid refreshes. Backend suite now 93 tests (52 Security). Cooldown now uses an injected `TimeProvider`; the loopback test advances time by 31 seconds and confirms one subsequent metadata/JWKS refresh is allowed, then still rejects the attacker token. Added a rollover metadata-outage assertion: a second unknown key triggers exactly one refresh, metadata failure returns `configuration_unavailable`, and the token is rejected fail-closed.

- Added backend regression `Failed_audit_save_detaches_entity_so_retry_in_same_context_succeeds_without_duplicate` using a `SaveChangesInterceptor` that throws once: failed audit append detaches the Added entity, leaves no row, and a retry in the same DbContext commits one event with valid hash chain. Backend suite now 91 tests (12 untagged).

- Added ADR 0012 defining the Work IQ integration boundary from the live probe: separate provider and delegated token audience, read-only-only first scope, fixed gateway schemas, untrusted outputs, fail-closed billing/permission errors and required live validation before any claim. Work IQ remains absent from the alpha catalog.

- Feature inventory, README, roadmap and scorecard now reflect live Work IQ discovery: remote MCP/server/tool inventory verified, no authenticated `tools/call` or billing action, and Work IQ remains absent from the gateway catalog pending least-privilege mapping and billing design.

- Live authenticated Work IQ discovery with temporary delegated `WorkIQAgent.Ask` client: `initialize` rejected `2026-07-28` and succeeded with `2025-11-25` server `WorkIQ`; `tools/list` returned 12 tools (`ask`, `call_function`, `create_entity`, `delete_entity`, `do_action`, `fetch`, `fetch_blob`, `get_schema`, `list_agents`, `retrieve`, `search_paths`, `update_entity`). No `tools/call`, mutation or billing action sent. Ephemeral app/grant/SP and tokens deleted. Update live report and research notes; gateway Work IQ tools remain unimplemented.

- Live unauthenticated probe of Work IQ remote MCP: `/mcp` returned 401 and advertised metadata at `/.well-known/oauth-protected-resource/mcp`; metadata lists `organizations/v2.0` authorization server and `WorkIQAgent.Ask` scope. Corrected research notes that listed only base metadata path. Tenant service principal exposes Work IQ scopes, but no authenticated call or billing action was performed; gateway still has no Work IQ tools.

- Live validation: fourteenth private-tenant run checked live v2 token boundaries. A correctly configured gateway returned `200` on `/api/admin/overview`; separate fresh gateways with one mismatch each for audience, allowed client, expected scope or allowed tenant returned `401`. Gateway logs contained no JWT marker. Temporary apps, grant, role assignment, service principals and data were removed; no tenant side effect remained. Update live report, scorecard, gates, features and inventory.
- Supplemental live negative probe: an Azure CLI-issued v1 Microsoft Graph token was refused with `401` on both `/api/admin/overview` and `/mcp`; gateway logs recorded `SecurityTokenInvalidSignatureException` with no token marker, and temporary process/data were removed. This confirms cross-resource rejection but does not claim a full wrong-tenant v2 token test.

- Approved-but-unconsumed requests now expire with pending requests; expired requests are reported
  as expired on approve/reject; terminal approval transitions verify the conditional update count.
- After provider execution starts, terminal approval bookkeeping rejects/audit use bounded
  independent tokens so client cancellation/disconnect cannot leave a consumed write without an
  `Indeterminate`/failed terminal state or audit attempt (covered by in-flight cancellation test
  and a successful exactly-once write/replay test).
- Readiness catches all database/policy health exceptions and returns a structured 503 instead of
  an unhandled 500; liveness remains dependency-independent.
- Unknown tool names are collapsed in metric/span tags to avoid client-controlled cardinality;
  `tools/list` now applies agent/policy tenant structural bounds like execution.
- MCP published output schemas with local `$defs` (mail metadata) now hoist definitions to the
  schema root and remove duplicate nested definitions, fixing official TypeScript SDK
  output-schema reference resolution uncovered by the stdio bridge E2E.

### Still pending

Live tenant validation (including Mode A consent/MFA/refresh), gateway-as-MCP-OAuth-authorization-server,
Work IQ, PostgreSQL/distributed coordination (including distributed Mode A refresh locks),
Docker/Compose/Kubernetes/CI runtime execution, independent security audit, and
production-readiness claims remain outstanding. See [ROADMAP.md](ROADMAP.md).

## [0.1.0-alpha] - 2026-12-18

Initial offline-verifiable private-preview slice. No live Microsoft 365 tenant was contacted.

### Added

- ASP.NET Core 10 modular monolith (`Core`, `Infrastructure`, `Server`) with a single
  `ToolExecutionPipeline` and SQLite/EF Core persistence.
- Stateless MCP Streamable HTTP `/mcp` using official .NET MCP SDK 2.5.0; filtered `tools/list`,
  structured `tools/call` envelope, strict schema validation, safe errors, correlation IDs.
- Reviewed catalog of 11 Microsoft 365 tools (9 read, 2 approval-gated writes) with least-privilege
  delegated/application permission contracts, risk/sensitivity/timeouts, strict input/output
  schemas, sanitization, and mock/Graph provider implementations. Graph calls remain
  live-unverified; mock is labelled synthetic-only.
- Explicit authentication modes: gateway agent API keys, Entra user token validation with RSA/JWT
  checks, On-Behalf-Of MSAL exchange, application credential acquisition (client secret,
  certificate, client assertion, managed identity), bootstrap admin key; no identity fallback.
- Deny-by-default policy engine with structural invariants, strict versioned JSON policy documents,
  validator warnings, policy history/simulation API, per-agent/category rate limiting, and optional
  OPA/Rego decision point mirroring shared parity cases (fail-closed on errors/timeouts).
- Human approval for every write: canonical argument binding encrypted at rest with Data
  Protection, conditional atomic single-consumption before provider execution, sibling
  superseding, expiry enforcement plus `ApprovalExpiryWorker` sweep, replay/substitution/policy
  version invalidation, and `Indeterminate` handling for ambiguous write outcomes.
- Hash-chained audit events with query/pagination and verify endpoint; safe non-secret metadata;
  seeded security findings, diagnostics validation matrix, overview, and read-only settings APIs.
- Fluent UI React v9 admin console (light/dark, responsive, command palette, 10 views) for agents,
  connections, reviewed tools, policies, approvals, activity, security, diagnostics, and settings;
  sessionStorage bearer session.
- Apache-2.0 `LICENSE`, `NOTICE`, third-party notices; architecture diagrams, ADR set, feature
  inventory, API/operations/auth/policy/threat/development/deployment docs, env template, examples,
  and admin console screenshots from the E2E build.
- Verification scripts for research, docs, policies, UI/E2E, deployment assets, scorecard, and repo
  hygiene; GATES.md with evidence mapping.
- Static deployment/CI assets: multi-stage non-root Dockerfile, `.dockerignore`, Compose stack with
  OPA sidecar, Helm chart (single replica, persistence, hardened contexts, optional OPA/ingress/
  network policy/PDB), GitHub Actions CI/security workflows, Dependabot, and examples. **None of
  these runtime assets has been executed in the authoring environment.**

### Changed / fixed during alpha hardening

- Removed `JsonSchema.Net` in favor of NJsonSchema (MIT) after license review.
- Aligned OPA JSON serialization (enum/options serializer) with built-in decision input; fixed
  policy validation shadow handling; normalized parsed Entra client GUIDs to lowercase; omitted
  user object ID from safe token text.
- Hardened write path so an invalid provider response after execution marks the approval and result
  `Indeterminate` instead of a retryable failure.
- Removed a Fluent UI provider layout class that caused full-screen portal overlays to intercept
  clicks; fixed mobile navigation button specificity, tool argument reset ordering, policy history
  ordering, pending badge wrapping, and overview/mobile table sizing.
- Added provider registry, approval expiry worker, and deterministic policy parity fixture.

### Unverified / not implemented (explicitly not in this release)

- No live Microsoft Entra token issuance, OBO exchange, application consent/roles, or Microsoft
  Graph call was exercised. OBO/application/Graph paths are fixture/offline-verified or
  live-unverified.
- Interactive delegated Mode A sessions, Work IQ tools, MCP OAuth resource discovery/DPoP, external
  policy bundles/WORM audit sink, billing/cost metering, PostgreSQL/Redis/multi-replica support,
  production migrations, and Docker/Compose/Helm/Kubernetes/CI runtime execution are not
  implemented or not verified. See [QUALITY_SCORECARD.md](QUALITY_SCORECARD.md).

<!-- Release comparison links will be added when a public repository URL exists. -->
