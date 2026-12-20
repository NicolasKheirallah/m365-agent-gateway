# Microsoft 365 Agent Gateway

**A self-hosted, local-first MCP gateway for reviewed Microsoft 365 tools, with explicit identity
modes, deny-by-default policy, human approval for writes, and a hash-chained audit trail.**

> **Alpha / private-preview quality. This repository is not production-ready.**
> The offline-tested slice is built. On 2026-12-19, core Mode A (delegated OAuth), Mode B (Entra
> JWT + OBO), and Mode C (application permissions with a client secret, certificate or assertion)
> paths were live-validated in one private tenant. The ephemeral apps were deleted afterward; see
> the [sanitized report](docs/LIVE_VALIDATION.md). All eleven reviewed tools were exercised,
> including one approval-gated Teams channel message.
>
> Broader Teams workflows, Work IQ, MFA/Conditional Access challenge denial, wrong-tenant paths
> and other tenants remain unverified. Authorization-request expiry and five-minute session expiry
> with cache scrub were validated live. Docker, Compose, Helm and Kubernetes were not run.
> Read [QUALITY_SCORECARD.md](QUALITY_SCORECARD.md) before relying on the gateway.

## What is in this repository

- **Stateless MCP server** at `POST /mcp` using the official .NET MCP SDK 2.5.0 (Streamable HTTP;
  no legacy SSE; no protocol sessions).
- **Optional stdio bridge** (`apps/mcp-stdio-bridge`) for hosts that support stdio MCP servers but
  not remote Streamable HTTP with custom headers (some local-LLM hosts). It forwards tools and
  cancellation to the gateway over HTTPS/loopback HTTP using an env-only agent key; policy,
  approvals, and execution stay in the gateway.
- **Twenty-four reviewed tools**: twenty read tools, including the people and Teams lookups (`m365_find_people`,
  `m365_list_joined_teams`, `m365_list_team_channels`), and four approval-gated writes (`m365_send_email`,
  `m365_post_teams_message`, `m365_create_meeting`, `m365_create_planner_task`) with pinned JSON input/output schemas, least-privilege permission
  contracts, risk, sensitivity, and timeouts. One read, `m365_read_file_text`, is off unless an administrator enables file text. One write, `m365_upload_text_file`, is off unless an administrator enables file upload, and every upload needs approval. One read, `m365_read_mail_body`, is off unless an administrator enables mail body retrieval. No raw Graph request tool exists.
- **Three authentication paths that execute today** (fixture-tested; Mode A core flow also live-validated):
  - synthetic mock agent keys → labelled synthetic data (local demo/evaluation);
  - validated Entra user tokens bound to an **On-Behalf-Of** agent, or explicit agent keys for
    **Application** connections with server-side credentials;
  - opt-in **Mode A interactive delegated OAuth** (authorization code + PKCE, `form_post` callback)
    issuing one-time opaque `m365dlg_` gateway sessions bound to user, agent, connection, tenant,
    and permission scopes; upstream MSAL tokens stay encrypted server-side, revoke/expiry scrub
    caches and are enforced on every request, and the console generates delegated sign-in links.
  There is **no fallback** between identities.
- **Deny-by-default policy engine** with structural invariants, a strict versioned JSON policy
  document, per-agent/category rate limits, and two decision points: built-in C# and optional
  OPA/Rego (shared parity cases; OPA errors/timeouts fail closed).
- **Human approval gate** for every write: exact canonical arguments are encrypted at rest and
  bound with agent, policy version, tool version, connection, tenant, user, client, and auth mode.
  Approval is consumed atomically once immediately before the provider call; ambiguous writes are
  marked `Indeterminate`, never auto-retried.
- **Hash-chained append-only audit events** with verification, safe reason codes, no token or
  argument leakage, and a tamper-detection test.
- **Versioned persistence with operations guardrails**: EF Core migrations applied at startup,
  SQLite WAL mode, busy timeout, unique audit-predecessor and Entra-binding constraints.
- **Fluent UI React v9 admin console** (light/dark, responsive, keyboard command palette, 10 views)
  for agent lifecycle, connections, reviewed tools/schemas, policy authoring/simulation/history,
  approvals, audit, security, diagnostics, and read-only settings.
- **Deployment assets and CI**: multi-stage non-root Dockerfile, Docker Compose with OPA sidecar,
  Helm chart, GitHub Actions workflows, Dependabot, and example configuration. These are
  statically validated and the Helm chart is linted/rendered offline; no container or cluster was run.

## Evidence snapshot (2026-12-19)

| Check | Result | Scope |
|---|---|---|
| Backend xUnit tests | **147 passed** | Unit + in-process gateway integration; categories MCP 11, Security 105, Policy 15, OPA 4; includes opt-in RFC 9728 MCP protected-resource metadata, migrations/WAL, readiness, Mode A OAuth tests, application `.default` scope, singleton MSAL cache, managed-identity claim binding, bounded auth-failure audit and culture-invariant policy window tests |
| MCP protocol | **10 passed** with official C# SDK client | initialize/discover, filtered list, read, schema error, denial, rate limit, approval/replay/policy change, expiry/sweep, tools-list tenant consistency |
| Entra/token/approval security | **50 passed** | Signed JWT validation, tenant/client/scope/role, forged/expired tokens, OBO/application fixture flows, no fallback, approval replay/substitution/expiry/version, valid and cancelled writes, indeterminate output, Entra-admin onboarding, Mode A PKCE/state/scope/session/revoke/expiry/refresh/concurrency/scope-snapshot/deny-rule/client-IP tests, application `.default` scope/singleton MSAL cache tests, managed-identity tenant/client claim binding, bounded auth-failure audit persistence, and MSAL failed-build cache eviction/retry, unknown-kid metadata refresh/key-rollover boundary |
| Policy / OPA | **15 built-in + 4 OPA tests**, **16/16 Rego tests**, `opa check --strict` | Shared 27-case parity table, OPA fail-closed paths, local OPA HTTP decision point, culture-invariant `HH:mm` window input regression |
| Admin console unit tests | **25 passed** (Vitest) | Formatting, API client/session behavior and audit download auth/filename/cleanup, policy templates, login component, delegated-session revoke workflow, agent filter, approvals pending/history load-more, Activity relative-window anchor, load-more pagination and stale-row protection on failed filter loads |
| Admin console E2E | **13 passed** (Playwright + Chrome) | Full UI workflows, approvals, policies, accessibility, mobile, screenshot capture, and stdio bridge round trip through the official TypeScript SDK |
| Stdio bridge unit checks | **3 passed** (`node:test`) | No stdout diagnostics, no credential printing, HTTPS requirement for remote URLs |
| Real CLI compatibility smoke (`node scripts/verify-clients.mjs`) | **3 CLIs exercised; 1 not run** | Isolated Development mock gateway/temp configs: Claude Code v2.1.310 connected both directly via HTTP MCP and via the bundled stdio bridge (`mcp list`/`get`), OpenCode v2.0.6 connected (`mcp list`), Codex 0.154.0 config accepted/listed; Hermes Agent live CLI not run; no model turn/API call |
| Dependency vulnerability audit (2026-12-19) | **No known vulnerabilities found** | `dotnet list M365AgentGateway.sln package --vulnerable --include-transitive`: none across Core/Infrastructure/Server/Tests; `pnpm audit --prod`: none in admin-console or mcp-stdio-bridge |
| Accessibility | **0 axe WCAG A/AA violations** on 6 core surfaces | Automated check only; not a manual audit |
| Screenshots | **17 captured** | 13 light/dark/mobile synthetic + 4 live Microsoft 365 tenant captures ([index](docs/screenshots/README.md)) |
| Live Microsoft 365 | **Core Modes A/B/C validated 2026-12-19; all 11 reviewed tools live-exercised** | Private operator-authorized tenant with ephemeral apps deleted afterward: Mode A real consent/code exchange/encrypted refresh/five reads/self-email/concurrency/revoke+cache scrub, plus a restricted Files.Read+Mail.ReadBasic run for search_files/get_file_metadata/list_mail_metadata/get_message_metadata; Mode B real Entra JWT validation, OBO exchange/five reads/self-email, user token `403` admin/`401` tampered; Mode C app-only `list_sites`/`get_site`/`list_drives` after live-found `.default` fix, plus client-certificate app-only `list_sites`/`get_site` with `list_drives` correctly denied for missing `Files.Read.All`, plus client-assertion-file app-only `list_sites`/`get_site`, plus an approval-gated Teams channel message using only delegated `ChannelMessage.Send`, plus Gateway.Administrator Entra-role onboarding and role-removal denial with bootstrap disabled (one synthetic message remains in a private test channel). See [docs/LIVE_VALIDATION.md](docs/LIVE_VALIDATION.md). MFA/CA denial, other tenants, broader Teams workflows, Work IQ, and runtime deployment remain unverified |
| Containers / Kubernetes | **Not run** | Docker/Helm/K8s unavailable in the authoring environment; assets statically validated |
| Helm chart | **Linted/rendered offline** with Helm 3.19.0 | Strict lint, default/alternate renders, schema guards; no Kubernetes cluster install |

Full scoring, gaps, and honest readiness levels are in [QUALITY_SCORECARD.md](QUALITY_SCORECARD.md).

## Admin console screenshots (live Microsoft 365 tenant)

Captured on **2026-12-20** against an isolated Release gateway connected to a live Microsoft 365 tenant (`Avarante`, application permissions `Sites.Read.All` + `Files.Read.All` via an ephemeral Entra app deleted immediately afterward). See [docs/screenshots/README.md](docs/screenshots/README.md) for the full 17-image index (including dark mode and mobile).

| Overview (live Graph activity) | Connections (live Entra token & tool readiness) |
|---|---|
| ![Live Overview](docs/screenshots/14-live-overview-light.png) | ![Live Connections](docs/screenshots/15-live-connections-light.png) |

| Agents (live agent detail drawer) | Activity (verified hash-chained audit log) |
|---|---|
| ![Live Agents](docs/screenshots/16-live-agents-light.png) | ![Live Activity](docs/screenshots/17-live-activity-light.png) |

## Not implemented / not claimed

- Live-tenant verification beyond the recorded 2026-12-19 core Mode A/B/C validation: MFA/CA
  challenge/denial paths (live user consent denial is validated), cross-tenant rejection, managed-identity
  credential kind (ClientSecret, ClientCertificate and ClientAssertionFile are live-validated),
  broader Teams workflows beyond one message, other tenants, and
  your own deployment configuration remain unverified.
- **Work IQ** tools. Research and live 2026-12-19 MCP discovery only; no authenticated tool call or gateway integration. See [WORK_IQ_LIMITATIONS.md](docs/research/WORK_IQ_LIMITATIONS.md).
- Live validation beyond the recorded Mode A/OBO/application core runs: broader Teams workflows,
  managed-identity credential (ClientSecret, ClientCertificate and ClientAssertionFile are live-validated), denial flows, and multi-node
  deployment.
- PostgreSQL, Redis/Valkey, distributed rate limiting, multi-replica coordination, or HA.
- Historical schema upgrade/rollback rehearsals beyond the initial migration (startup applies
  versioned EF Core migrations; SQLite only).
- Microsoft billing/cost metering (the console reports `not_metered`).
- Gateway-as-MCP-OAuth-authorization-server (dynamic client registration / resource metadata), DPoP,
  arbitrary policy bundles, or an OPA management plane.
- WORM/external audit sink; the hash chain is tamper-evident, not tamper-proof against database write
  access.
- Production readiness, SLAs, security certification, or a legal/compliance assessment.

## Quick start

Prerequisites: .NET SDK 10.0.203 (`global.json`, roll-forward latest feature), Node.js 22 + pnpm
12.29 (Corepack works), Chrome for Playwright, and OPA 1.23.3 for policy checks. Docker is optional
and only for the static deployment assets. See [DEVELOPMENT.md](DEVELOPMENT.md) for details.

```bash
# 1. OPA binary for policy tests (.tools/ is ignored)
bash scripts/bootstrap-tools.sh

# 2. Restore, build (warnings are errors), and test the backend
dotnet restore M365AgentGateway.sln
dotnet build M365AgentGateway.sln -c Release
dotnet test M365AgentGateway.sln -c Release --no-build

# 3. Admin console: install, unit tests, build into Server/wwwroot/admin
corepack enable
pnpm --dir apps/admin-console install --frozen-lockfile
pnpm --dir apps/admin-console test
pnpm --dir apps/admin-console build

# 4. Run the local gateway (Development seeds synthetic demo data)
dotnet run --project src/M365Gateway.Server/M365Gateway.Server.csproj -c Release
```

Open **http://localhost:5080/admin/** and sign in with the bootstrap key generated at
`src/M365Gateway.Server/data/dev-admin-key` (created with owner-only permissions; never commit it).
The console explains this is local operator access, not Entra.

The Development seeder creates three policies and two agents (`agt_demo_readonly`,
`agt_demo_standard`). Their raw keys are written to `data/dev-readonly-agent-key` and
`data/dev-agent-key` (or can be supplied through `Gateway:DevSeedReadOnlyAgentKey` /
`Gateway:DevSeedAgentKey`). No raw key is logged. Delete `src/M365Gateway.Server/data/` to reset the
demo; stop the gateway first.

The seeded **mock** connection returns deterministic Contoso data and makes no Microsoft network
call. Use the MCP endpoint at `http://localhost:5080/mcp` with `Authorization: Bearer <agent key>`
(see [example client config](examples/mcp-client.http.example.json); schema varies by MCP client).

For console HMR, run `pnpm --dir apps/admin-console dev` and open `http://localhost:5173/admin/`.
(Vite proxies `/api`, `/health`, `/mcp` to port 5080).

On startup the gateway applies EF Core migrations and enables SQLite WAL. An early alpha database
created by `EnsureCreated` has no migration history; use a fresh data directory or back it up and
recreate it before upgrading this pre-release checkout.

## Verification commands

```bash
node scripts/verify-research.mjs   # nine research briefs, primary sources, status labels
node scripts/verify-docs.mjs       # architecture, ADRs, docs links, feature/roadmap honesty
node scripts/verify-policies.mjs   # OPA strict check, Rego tests, built-in/OPA parity + fail closed
node scripts/verify-deploy.mjs     # Dockerfile/Compose/Helm/workflows/example static validation
node scripts/verify-ui.mjs         # typecheck, Vitest, build, Playwright E2E/Axe/mobile/screenshots
node scripts/verify-scorecard.mjs  # scorecard structure, evidence counts, honesty checks
node scripts/verify-hygiene.mjs    # clean tracked tree, no secrets/generated artifacts, commit exists
```

[GATES.md](GATES.md) records each gate's exact command and status. Passing gates marked "offline"
do not imply live Microsoft verification.

## Documentation map

| Start here | Details |
|---|---|
| [ARCHITECTURE.md](ARCHITECTURE.md) · [diagrams & trust boundaries](docs/architecture/README.md) · [ADRs](docs/adr/README.md) | System design, request lifecycle, data model, trade-offs |
| [FEATURES.md](FEATURES.md) · [code ↔ evidence inventory](docs/architecture/FEATURE_INVENTORY.md) | What is implemented, synthetic, unverified, or absent |
| [DEVELOPMENT.md](DEVELOPMENT.md) · [CONTRIBUTING.md](CONTRIBUTING.md) · [TESTING notes](docs/architecture/FEATURE_INVENTORY.md) | Local workflow, tests, conventions, DCO |
| [AUTHENTICATION.md](AUTHENTICATION.md) · [POLICY_ENGINE.md](POLICY_ENGINE.md) | Identity modes, OBO/app setup, policy language and approval semantics |
| [API.md](docs/API.md) · [OPERATIONS.md](docs/OPERATIONS.md) | MCP envelope, admin API, runbook, incident response |
| [DEPLOYMENT.md](DEPLOYMENT.md) · [deploy/README.md](deploy/README.md) · [examples/](examples/) | Single-node deployment, Compose, Helm, credential configuration |
| [CLIENT_COMPATIBILITY.md](docs/CLIENT_COMPATIBILITY.md) · [examples/clients/](examples/clients/) | Official SDK evidence, real-CLI smoke results for Claude Code/OpenCode and Codex config, Hermes config example, transport limits |
| [apps/mcp-stdio-bridge/](apps/mcp-stdio-bridge/README.md) | Env-only stdio ↔ Streamable HTTP bridge for stdio-only / local-LLM hosts |
| [THREAT_MODEL.md](THREAT_MODEL.md) · [SECURITY.md](SECURITY.md) · [QUALITY_SCORECARD.md](QUALITY_SCORECARD.md) | Implemented controls, residual risks, reporting, evidence |
| [ROADMAP.md](ROADMAP.md) · [CHANGELOG.md](CHANGELOG.md) | Phases to live validation, scale-out, and GA |
| [docs/research/](docs/research/README.md) | Nine dated Phase 0 research briefs with primary sources |
| [docs/screenshots/](docs/screenshots/README.md) | Captured light, dark, and mobile console views |
| [LICENSE](LICENSE) · [NOTICE](NOTICE) · [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) | Apache-2.0 and dependency attributions |

## Security summary

- **Agent keys** are high-entropy, gateway-issued, shown once, and stored as SHA-256 hashes. They
  cannot access `/api/admin`, OBO connections, or delegated interactive sessions. Each key has its own expiry (`keyLifetimeDays`, audited as `agent_key_expired`; rotation resets it). Operators may also enable a global maximum key age and an IPv4/IPv6 source CIDR allowlist (`agent_source_not_allowed`). The source CIDR allowlist is global; per-agent CIDRs are not implemented.
- **Mode A delegated users:** optional global `Gateway:DelegatedOAuth:AllowedUserObjectIds` GUID allowlist can reject nonmatching interactive delegated callbacks before any session is issued; each agent can also carry a per-agent user list (`allowedUserObjectIds`). The opt-in `Gateway:DelegatedOAuth:RequireAgentUserAssignment` refuses Mode A agents that have none. Entra group assignment is not implemented.
- **Entra user tokens** are validated locally (RS256 only, signature against tenant metadata,
  issuer, audience, lifetime, tenant registration, allowed client, scope, and optional admin role)
  and bound to an agent/connection before use. Raw assertions stay in memory for server-side OBO
  only and are never logged or returned.
- **Admin console** uses `sessionStorage` (not `localStorage`) and bearer headers (no cookies).
  Responses are protected by strict security headers. Admin UI and API are not a substitute for
  tenant-side security controls. Optional Entra app roles separate duties: `Gateway.Approver` can
  view approval detail and decide approvals but cannot edit policies or access other admin views;
  `Gateway.Auditor` can read/export/verify audit metadata and list approval metadata without
  decrypted arguments or mutation access. Administrators can still hold both roles.
  Production `/api/admin/security` highlights enabled bootstrap keys, unencrypted/unenforced Data Protection key rings, unbounded local agent-key lifecycle settings and disabled per-agent in-flight concurrency limits and enabled Mode A without a user allowlist.
- **Approvals** are human decisions bound to the exact call; replay/substitution/policy-version
  changes do not reuse an approved binding. Operators can optionally restrict outbound
  `m365_send_email` recipients to exact lowercase configured domains; disallowed recipients are
  denied before approval creation.
- **At-rest protection**: approval arguments and encrypted token caches use ASP.NET Core Data Protection. An optional PKCS#12 certificate encrypts new key-ring elements (`ProtectKeysWithCertificate`), with optional startup enforcement and validity checks. Newly created Unix data directories are restricted to `0700`; pre-existing directories and Windows ACLs remain operator-managed. Unencrypted key rings remain the default unless configured.
- **Audit metadata** is explicit and non-secret. `audit/verify` detects modification or deletion in
  the middle of the chain that was not consistently rewritten; it cannot stop a database
  administrator from rewriting the whole chain. See [THREAT_MODEL.md](THREAT_MODEL.md).

Do not open a public issue for a suspected vulnerability. Follow [SECURITY.md](SECURITY.md).

## License

Apache License 2.0. See [LICENSE](LICENSE) and [NOTICE](NOTICE). Third-party components are listed
in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). The project is not affiliated with Microsoft.
