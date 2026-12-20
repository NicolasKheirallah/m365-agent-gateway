# Feature inventory and status

This is the product-facing inventory. **Offline-verified** means exercised by automated tests or
static validation in this repository, not verified against a live Microsoft tenant. **Synthetic-only**
means deterministic demo data with explicit provenance. **Live-unverified** means code path exists
but no credentialed Microsoft validation occurred. **Not implemented** means intentionally absent.

## Interfaces

| Feature | Status | Evidence / notes |
|---|---|---|
| `POST /mcp` MCP Streamable HTTP, stateless, official C# SDK 2.5.0 | Offline-verified | 10 MCP tests with official SDK client; E2E fixture client uses official TypeScript SDK; legacy SSE disabled |
| Stdio bridge for stdio-only MCP hosts/local LLMs | Offline-verified | Env-only `M365_GATEWAY_URL`/`M365_GATEWAY_AGENT_KEY`; HTTPS required remote; 3 `node:test` checks; official TypeScript `StdioClientTransport` E2E lists tools + calls profile without exposing key |
| Root-level `$defs` in published MCP output schemas | Offline-verified | C# test asserts definitions hoisted from nested data contract; TypeScript SDK output-schema validation passes in bridge E2E |
| `tools/list` filtered by authenticated agent/policy/connection | Offline-verified | Read-only vs standard agent tool counts; E2E startup check |
| `tools/call` structured envelope (`content` text + `structuredContent`) | Offline-verified | Envelope includes `data`, safe `error`, `approval`, `meta` provenance/audit |
| `X-Correlation-Id` propagation | Offline-verified | Normalized to safe request ID; audit correlation |
| Admin API `/api/admin/*` with administrator-only policy | Offline-verified | Session, overview, agents, connections, tools, policies, approvals, audit, security, diagnostics, settings; browser/API tests |
| MCP OAuth protected-resource discovery, DPoP, dynamic client registration | **Partial: opt-in RFC 9728 metadata implemented and offline-tested** | `Gateway:McpOAuthMetadata:Enabled` exposes `/.well-known/oauth-protected-resource/mcp` and MCP `WWW-Authenticate` `resource_metadata` URL from canonical `PublicBaseUrl`; DPoP, dynamic client registration, resource-indicator token binding and live client OAuth remain unimplemented. Bearer model in [AUTHENTICATION.md](AUTHENTICATION.md) |
| Admin console `/admin/` | Offline-verified | Fluent UI React v9; 10 views; light/dark; mobile; 25 Vitest + 13 Playwright |

## Identity and access

| Mode / feature | Status | Evidence / boundary |
|---|---|---|
| Mode B: Entra user token validation + MSAL On-Behalf-Of exchange | Offline-verified plus **core path live-validated 2026-12-19**; CA/MFA denial, expiry, admin-role tokens, other tenants remain live-unverified | 11 token validator tests; OBO fixture call succeeds; private-tenant run issued a real client-app user token for the gateway API scope, validated signature/issuer/exact audience/client/scope/tenant, mapped the OBO agent, completed five Graph reads + approval-gated self-email, rejected admin API `403` and tampered token `401` ([report](docs/LIVE_VALIDATION.md)) |
| Mode C: explicit Application connection (agent API key + server-side credential) | Offline-verified plus **core app-only path live-validated 2026-12-19 with ClientSecret, ClientCertificate and ClientAssertionFile**; ManagedIdentity/other tools/tenants remain live-unverified | Application mode rejects user tokens; effective app roles checked; credential configured out of band; live client-secret flow requests Graph `/.default` and completed `m365_list_sites` (5), `m365_get_site`, and `m365_list_drives` using ephemeral app roles; a fourth live run used `Kind=ClientCertificate` to complete `m365_list_sites` (5)/`m365_get_site` with only `Sites.Read.All`, while `m365_list_drives` was correctly denied for missing `Files.Read.All`; a fifth used `Kind=ClientAssertionFile` with a short-lived RS256 assertion to complete `m365_list_sites` (5)/`m365_get_site`; singleton MSAL client cache; 2 added Security scope/cache tests ([report](docs/LIVE_VALIDATION.md)) |
| Gateway agent API keys | Offline-verified | `m365agt_` 256-bit random, shown once, SHA-256 stored; rejected on admin API and on OBO/Delegated/WorkIq connections; rotate/disable/enable/revoke |
| Bootstrap administrator key | Offline-verified | `m365adm_`, local dev file or env; Production requires explicit `AllowBootstrapKey=true` and strong key; not Entra |
| Entra administrator tokens (`Gateway.Administrator` role) | **Live-validated 2026-12-19** (thirteenth and fourteenth runs) plus offline fixtures | Validated audience/issuer/tenant/allowed client/scope/role; role-bearing token accepted for admin API and refused by `/mcp`; removing the assignment led to `401` after token refresh propagation; live v2 token with separate audience, client, scope or tenant mismatch returned `401`; role required for admin API |
| Entra administrator onboarding before first connection | **Live-validated 2026-12-19** (thirteenth run) plus offline fixtures | Explicit `Gateway:Entra:AllowedTenants` GUID allowlist lets role-bearing admin tokens register first Graph connection without bootstrap enabled; non-admin tokens gain no agent access; malformed entries ignored |
| Mode A: interactive delegated OAuth sessions | Offline-verified plus **core flow live-validated 2026-12-19** ([sanitized report](docs/LIVE_VALIDATION.md)); disabled by default; consent denial live-validated in seventh run; five-minute session expiry rejection + background encrypted-cache scrub live-validated in eighth run; one-minute authorization-request expiry rejection live-validated in ninth run; CA/MFA challenge-denial/multi-node remain live-unverified | Auth-code + PKCE S256, `form_post` callback, one-time state (SHA-256), minimal scopes from policy-allowed assigned tools excluding unconditional deny rules, tenant/user/scope binding, encrypted per-session MSAL cache, opaque `m365dlg_` shown once (hash stored), singleton per-session refresh lock + scoped silent refresh + stored session-scope snapshot enforcement, trusted-proxy-aware rate limiting, revoke/expiry/agent-disable 401s, immediate revoke cache scrub + 1-minute expired-cache maintenance worker, correlated audit incl. replay/revocation, no fallback. 8 Mode A tests + IP resolver test; live private-tenant run exercised real consent/code exchange/refresh, five Graph reads, one approval-gated self-email, concurrent calls, and revoke/401/cache scrub. Admin API + Security console list/revoke confirm dialog and delegated sign-in link generator, with component tests |
| Work IQ delegated tools | **Not implemented** | 24-tool gateway catalog has no Work IQ tool. Live unauthenticated discovery confirmed MCP metadata and protocol behavior on 2026-12-19; a temporary delegated `WorkIQAgent.Ask` client listed 12 upstream tools but no `tools/call` or billing action was performed. See [research](docs/research/WORK_IQ_LIMITATIONS.md) |
| Mock delegated mode | Synthetic-only | Mock provider only; fails closed if principal/credential does not match; every result labelled synthetic |
| Directory, joined-team and channel lookup tools (AGW-GRAPH-006, AGW-TMO-004) | Offline-verified; Synthetic-only; Live-unverified | Scripted Graph tests for request shape, input refusal, nextLink and bounds; MCP end-to-end test with a new agent and policy; synthetic mock data. Not run against a live tenant. |
| Planner task read tool (AGW-GRAPH-007) | Offline-verified; Synthetic-only; Live-unverified | Scripted Graph tests for the request shape (no query options), field projection, bounded local paging, nextLink refusal and error mapping; catalog, scope and readiness tests; MCP end-to-end test with a new agent and policy; synthetic mock data. Not run against a live tenant. |
| SharePoint list and list-item read tools (AGW-SPO-004) | Offline-verified; Synthetic-only; Live-unverified | Scripted Graph tests for the request shapes (`$select`, `$expand=fields`, no `$top`), scalar-only field projection, size caps, system-list exclusion, nextLink refusal, dot-segment refusal and error mapping; catalog, scope and readiness tests; MCP end-to-end test with a new agent and policy; synthetic mock data. Not run against a live tenant. |
| Free/busy and meeting time suggestions (AGW-TMO-005) | Offline-verified; Synthetic-only; Live-unverified | Scripted Graph tests for the POST paths and bodies, the absence of any event-creating request, availability-only output, block and suggestion caps, fail-closed unavailable and non-UTC handling, bounded refusals, error mapping; catalog, scope and readiness tests; MCP end-to-end test with a new agent and policy; synthetic mock data. Not run against a live tenant. |
| Meeting creation with approval (AGW-TMO-006) | Offline-verified; Synthetic-only; Live-unverified | Scripted Graph tests for the single `POST /me/events` body (UTC times, text body, required attendees, no online meeting), offset and window bounds, no retry after a server error, forbidden mapping; MCP end-to-end tests with a new agent and policy covering approval, the global attendee allowlist, a policy constraint on attendees and approve-once replay refusal; synthetic mock data. Not run against a live tenant |
| Planner task creation with approval (AGW-GRAPH-008) | Offline-verified; Synthetic-only; Live-unverified | Scripted Graph tests for the single `POST /planner/tasks` body (plan, optional bucket, title, optional UTC due date, no assignments), identifier and title bounds, no retry after a server error, forbidden mapping; MCP end-to-end tests with a new agent and policy covering approval, a plan allow list and approve-once replay refusal; synthetic mock data. Not run against a live tenant |
| Agent private_key_jwt (AGW-AUTH-006) | Offline-verified; Synthetic-only; Live-unverified | Opt-in per agent with registered public keys (RS256, PS256 or ES256), a pinned algorithm per key, an exact audience, a 300 s lifetime cap, and a durable per-agent `jti` replay guard. Generic 401 and an `auth.failure` audit reason on refusal. Bearer-key agents are unchanged. Mutual TLS is not implemented. Scripted and in-process tests, not run against a live tenant |
| File text read (AGW-SPO-005) | Offline-verified; Synthetic-only; Live-unverified | Off unless `Gateway:FileText:Enabled` is set, and assigned to no agent by default. Plain-text MIME types only, with byte and character caps, streamed reads that stop early, the sensitivity-label check from AGW-SPO-007 before content is requested, and a download redirect allow-list. Scripted Graph tests and synthetic mock data. Not run against a live tenant |
| Group membership listing (AGW-GRAPH-009) | Offline-verified; Synthetic-only; Live-unverified | Scripted Graph tests for `GET /me/memberOf` with no query options, group-only filtering, null names when Graph returns only identifiers, paging and next-link handling, the 500-object bound and error mapping; MCP end-to-end test with a new agent that needs no approval; synthetic mock data. Not run against a live tenant |
| Tenant isolation | Offline-verified | Token tenant must be registered/active; agent/connection tenant match; policy tenant bound; cross-tenant identity fixtures rejected |

## Tool catalog (24 reviewed tools)

All tools have strict input/output schemas (additionalProperties false on input, NJsonSchema
validation), least-privilege permission declarations, risk, sensitivity, rate category, and timeout.

| Tool | Operation | Risk / sensitivity | Delegated permissions | Application permissions | Approval |
|---|---|---|---|---|---|
| `m365_user_profile` | Read | Low / Internal | `User.Read` | — | No |
| `m365_search_files` | Read | Medium / Confidential | `Files.Read` | — | No |
| `m365_search_sharepoint_files` | Read | Medium / Confidential | `Files.Read.All` | — | No |
| `m365_get_file_metadata` | Read | Medium / Confidential | `Files.Read` | `Files.Read.All` | No |
| `m365_list_sites` | Read | Low / Internal | `Sites.Read.All` (requires `query`) | `Sites.Read.All` | No |
| `m365_get_site` | Read | Low / Internal | `Sites.Read.All` | `Sites.Read.All` | No |
| `m365_list_drives` | Read | Low / Internal | `Files.Read` | `Files.Read.All` | No |
| `m365_list_calendar_events` | Read | Medium / Confidential | `Calendars.ReadBasic` | — | No |
| `m365_list_mail_metadata` | Read | Medium / Confidential | `Mail.ReadBasic` | — | No |
| `m365_get_message_metadata` | Read | Medium / Confidential | `Mail.ReadBasic` | — | No |
| `m365_send_email` | Write | High / Confidential | `Mail.Send` | — (delegated only) | **Always** |
| `m365_post_teams_message` | Write | Medium / Confidential | `ChannelMessage.Send` | — (delegated only) | **Always** |
| `m365_find_people` | Read | Low / Internal | `User.ReadBasic.All` | — (delegated only) | No |
| `m365_list_joined_teams` | Read | Low / Internal | `Team.ReadBasic.All` | — (delegated only) | No |
| `m365_list_team_channels` | Read | Low / Internal | `Channel.ReadBasic.All` | — (delegated only) | No |
| `m365_list_planner_tasks` | Read | Medium / Confidential | `Tasks.Read` | — (delegated only) | No |
| `m365_list_sharepoint_lists` | Read | Low / Internal | `Sites.Read.All` | — (delegated only) | No |
| `m365_list_sharepoint_list_items` | Read | Medium / Confidential | `Sites.Read.All` | — (delegated only) | No |
| `m365_get_free_busy` | Read | Medium / Confidential | `Calendars.ReadBasic` | — (delegated only) | No |
| `m365_suggest_meeting_times` | Read | Medium / Confidential | `Calendars.Read.Shared` | — (delegated only) | No |
| `m365_create_meeting` | Write | High / Confidential | `Calendars.ReadWrite` | — (delegated only) | **Always** |
| `m365_create_planner_task` | Write | Medium / Confidential | `Tasks.ReadWrite` | — (delegated only) | **Always** |
| `m365_list_my_groups` | Read | Medium / Confidential | `GroupMember.Read.All` | — (delegated only) | No |
| `m365_read_file_text` | Read | High / Restricted | `Files.Read`, `Files.Read.All` | — (delegated only; off unless file text is enabled) | No |
| `m365_upload_text_file` | Write | High / Confidential | `Files.ReadWrite` | — (delegated only; off unless file upload is enabled) | **Always** |
| `m365_read_mail_body` | Read | High / Restricted | `Mail.ReadBasic` | — (delegated only; off unless mail body retrieval is enabled) | No |

Provider behavior: **mock** returns synthetic data for all 26; **Graph adapter** is implemented with
typed/metadata-only Graph SDK calls and one raw Kiota request for search. All eleven tools were live-exercised in the 2026-12-19 private-tenant runs, including one approval-gated
synthetic `m365_post_teams_message` channel post with only `ChannelMessage.Send`; broader Teams
workflows remain live-unverified. The three lookup tools are offline-verified against scripted Graph responses and the
synthetic mock; their Graph request shapes were checked against Microsoft Learn and have not run against a live tenant.
Output sanitization strips/redacts token, content, and message-body fields; envelope provenance
labels synthetic vs not.

Authentication-mode support is per tool: `m365_get_file_metadata`, `m365_list_sites`,
`m365_get_site`, and `m365_list_drives` support `mockDelegated`, `onBehalfOf`, `delegated`, and
`application`; the other tools are delegated modes only (`mockDelegated`, `onBehalfOf`, `delegated`).
Executable modes are mock, OBO (live-validated core: user JWT validation, exchange, five reads,
self-email), Application (live-validated core: list/get sites and list drives), and opt-in
`delegated` Mode A (live-validated core: consent/exchange/encrypted refresh, five reads,
self-email, concurrency, revoke). Remaining unverified areas are listed in
[docs/LIVE_VALIDATION.md](docs/LIVE_VALIDATION.md).

## Policy and approvals

| Feature | Status | Evidence / notes |
|---|---|---|
| Deny-by-default built-in evaluator | Offline-verified | Rule ordering, wildcards, tenants/users/resource prefixes/time windows, risk/sensitivity/auth mode/operations matching; 27 shared cases |
| OPA/Rego decision point | Offline-verified | Real OPA process parity across shared cases; 16 Rego tests; strict check; fail-closed HTTP/timeout/malformed/unknown outcome tests |
| Strict policy document validation | Offline-verified | Unknown fields/enums rejected; wildcard misuse/bad TTL/missing rate limits rejected; shadow warnings |
| Versioned policies and immutable history | Offline-verified | Update requires expected version; optimistic conflict handling; policy revision stored; E2E saves v2 and shows history |
| Per-agent/category rate limits | Offline-verified | Fixed per-minute in-memory; MCP 429-style envelope + E2E policy simulation; **single process only** |
| Policy simulation | Offline-verified | Read-only; no token/approval/execution/audit; allow, deny, and require-approval paths; E2E |
| Mandatory approval for every write | Offline-verified | Pipeline enforces; structural/policy denials before approval; no write bypass via agent tools |
| Exact-argument binding + encrypted at rest | Offline-verified | Canonical JSON + SHA-256; Data Protection purpose; identity, agent, policy/tool version, connection binding; argument substitution requires new approval |
| Single consumption + replay protection | Offline-verified | Conditional Approved→Consumed immediately before provider; replay needs new approval; concurrency guarded by conditional update and supersede siblings |
| Expiry and rejection | Offline-verified | Approval/consume re-check expiry; expiry worker marks overdue pending + audit; expired cannot be approved |
| Indeterminate writes | Offline-verified | Provider timeout/failure/cancel after consumption and invalid write output marked Indeterminate, no auto-retry; replay creates new pending |
| External policy bundles / admin Rego authoring | **Not implemented** | Only repo policy files loaded by OPA; admin API edits structured JSON policy |

## Audit, security, and diagnostics

| Feature | Status | Evidence / notes |
|---|---|---|
| Hash-chained audit events | Offline-verified | Append-only app path; canonical hash includes previous hash; tampering test detects first broken event |
| Safe audit content | Offline-verified | Credentials/tokens/arguments/message bodies excluded; metadata explicit non-secret; E2E checks token absence |
| Audit query/filter/pagination + chain verify | Offline-verified | Admin API + console Activity/Security; MCP/approval/expiry tests verify chain |
| WORM/external immutable audit sink | **Not implemented** | DB owner can rewrite chain consistently; no trigger; see [THREAT_MODEL.md](THREAT_MODEL.md) |
| Security findings, permission exposure, credential health | Offline-verified | Deterministic local checks; includes synthetic/info findings; E2E |
| Diagnostics validation matrix | Offline-verified | Explicit synthetic/exercised/live-unverified/not-implemented rows; console |
| Cost/billing metering | **Not implemented** | API/UI explicitly say `not_metered`; gateway counters are not billing |
| Versioned schema migrations, SQLite WAL, busy timeout | Offline-verified | Initial EF Core migration applied at startup; migration test verifies tables/history/WAL/idempotence; runtime and integration tests use migrations |
| Migration rollback automation, backup automation | **Not implemented** | No historical upgrade rehearsals or automated backup; manual backup runbook |
| MCP client compatibility examples / matrix | Docs verified against official sources; **Claude Code, Codex CLI config, and OpenCode executed 2026-12-19; Hermes/local-LLM CLIs not executed** | Official C# and TypeScript SDK clients exercised; stdio bridge executed as stdio server via official SDK transport; `scripts/verify-clients.mjs` connected Claude Code v2.1.310 and OpenCode v2.0.6 to an isolated gateway and confirmed Codex 0.154.0 accepted its streamable HTTP bearer-env config; see [CLIENT_COMPATIBILITY.md](docs/CLIENT_COMPATIBILITY.md) |

## Admin console views

Overview (data-mode/provenance, health, metrics, providers, cost disclosure, recent activity/denials),
Agents (search/filter, create/edit policy/tools/Entra binding, secret-once dialog, rotate/disable/
enable/revoke), Connections (create Graph OBO/Application, test configuration only, edit display
details, disable/enable), Tools (schema explorer + argument validation; never executes), Policies
(JSON editor, versioning, change note, conflict refresh, validation, simulation, immutable history),
Approvals (pending detail with exact decrypted arguments, approve/reject with comment, decision
history), Activity (filters, pagination, event drawer, chain verification), Security (findings,
exposure, credential health, verification), Diagnostics (runtime/auth settings, validation matrix),
Settings (read-only configuration, appearance, cost disclosure).

All console routes are lazy-loaded; the shell has skip link, keyboard command palette (Ctrl/Cmd+K),
theme persistence, sign-out, and mobile off-canvas navigation. Automated Axe (WCAG A/AA tags) reports
zero violations on login, Overview, Agents, Policies, Approvals, and Security. Tables scroll
horizontally within labelled regions on narrow screens.

## Deployment and operations assets

| Asset | Status | Boundary |
|---|---|---|
| Multi-stage Dockerfile (Node admin build + .NET publish + non-root ASP.NET runtime, healthcheck) | Static-validated only | Docker unavailable here; image not built/run |
| Compose with gateway + OPA sidecar, loopback port, read-only containers, health/WAL caveats | Static-validated only | Compose not run; `.env` required for real values |
| Helm chart (one replica, Recreate, PVC, probes, OPA deployment/service/ConfigMap, optional ingress/network policy/PDB, values schema) | **Linted/rendered offline; not installed** | Helm 3.19.0 strict lint and default/alternate renders validated by `verify-deploy.mjs`; schema rejects replicas>1 and `:latest`; no cluster was available |
| GitHub Actions CI + security workflows + Dependabot | Static-validated only | Workflows not executed on GitHub here |
| SQLite persistence / local data protection keys | Offline-verified in tests | Single-node only; alpha schema |
| PostgreSQL, Redis/Valkey, distributed rate limit/locks, HA | **Not implemented** | Required before multi-replica operation |

## Evidence tags used throughout

`Offline-verified` · `Synthetic-only` · `Live-unverified` · `Not implemented` · `Static-validated only`.
No feature is labelled "live-verified" or "production-ready".
