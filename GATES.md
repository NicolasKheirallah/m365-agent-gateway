# Engineering Gates: m365-agent-gateway

Scope: Phase 0 research/architecture plus the first production-shaped, testable gateway slice (MCP ingress, identity validation, policy, approvals, audit, mock/live provider adapters, Fluent admin console, deployment and OSS baseline). Live Microsoft tenant calls remain marked unverified except the explicitly recorded 2026-12-19 Mode A private-tenant validation below; no gate treats mock verification as live verification.

- [x] G0.1: Repository initialized and architecture skeleton in place.
  CHECK: `git rev-parse --is-inside-work-tree`
  EXPECT: true

- [x] G0.2: All nine Phase 0 research deliverables exist, cite primary sources, and classify capability status.
  CHECK: `node scripts/verify-research.mjs`
  EXPECT: research verification passed
  EVIDENCE (2026-12-18): passed: 9 briefs, each 23–62 KB with 18–70 primary-source URLs and status taxonomy.

- [x] G0.3: Architecture, ADRs, feature inventory, roadmap, and threat model written and consistent with code.
  CHECK: `node scripts/verify-docs.mjs`
  EXPECT: documentation verification passed
  EVIDENCE (2026-12-19): passed: 38 required deliverables, 11 ADRs (incl. Mode A), 13 screenshots, 45 Markdown files, 213 relative links resolved, including the sanitized private-tenant validation record docs/LIVE_VALIDATION.md. This is structural/claim/link validation, not an independent human audit.

- [x] G1.1: .NET solution restores, builds warning-free, and all backend tests pass.
  CHECK: `dotnet build M365AgentGateway.sln -c Release --no-incremental --nologo && dotnet test M365AgentGateway.sln -c Release --no-build --nologo`
  EXPECT: `Passed!  - Failed:     0, Passed:    83`
  EVIDENCE (2026-12-19): Release build 0 warnings/0 errors (`TreatWarningsAsErrors=true`), full suite 147 passed / 0 failed / 0 skipped. Includes migrations/WAL/idempotence for two migrations, readiness fault handling, Entra-admin onboarding, valid-write replay, cancelled-write terminal bookkeeping, 8 Mode A fixture tests, trusted-proxy IP tests, and 2 MSAL application tests (`.default` scope and singleton client cache). Offline fixtures plus separate recorded private-tenant live runs below.

- [x] G1.2: MCP Streamable HTTP protocol tests pass end to end with a real SDK client: initialize, list filtered tools, call read tool, deny, validate, rate limit, approval round trip.
  CHECK: `dotnet test tests/M365Gateway.Tests/M365Gateway.Tests.csproj -c Release --no-build --filter Category=MCP --logger "console;verbosity=minimal"`
  EXPECT: Passed!
  EVIDENCE (2026-12-19): 10 passed / 0 failed using the official C# MCP SDK client against the in-process stateless gateway; includes expiry worker sweep (pending and approved-unconsumed), tools-list policy tenant-bound consistency, approval replay, and hoisting root `$defs` in published output schemas. E2E also uses the official TypeScript MCP client for pending-write creation, bridge stdio tools/call with official output-schema validation, and validates root schema references.

- [x] G1.3: Security gates pass: forged/invalid tokens, tenant isolation, no token passthrough/fallback, approval replay/argument substitution/expiry/policy change, audit chain integrity.
  CHECK: `dotnet test tests/M365Gateway.Tests/M365Gateway.Tests.csproj -c Release --no-build --filter Category=Security --logger "console;verbosity=minimal"`
  EXPECT: Passed!
  EVIDENCE (2026-12-19): 105 passed / 0 failed. Includes forged/expired/wrong-tenant JWT cases, Entra validation, OBO/application fixture flows, no fallback, approval substitution/replay/policy-version/expiry, valid write once, in-flight cancellation → Indeterminate, indeterminate write output, four Entra-admin onboarding tests, eight Mode A tests, trusted-proxy client IP resolution, and two MSAL application tests (`.default` scope, singleton cache). Separate private-tenant runs recorded live Entra token validation/OBO/application core flows below; CA/MFA/denial paths and other tenants remain live-unverified.

- [x] G1.4: OPA/Rego and in-process policy engines pass shared policy cases plus Rego unit tests.
  CHECK: `node scripts/verify-policies.mjs`
  EXPECT: policy verification passed
  EVIDENCE (2026-12-19): passed: OPA 1.23.3 `check --strict` clean, 16/16 Rego tests PASS, 19 C# Policy/OPA tests passed (15 built-in/validator + 4 OPA fail-closed/parity), shared 27 parity cases, plus a dedicated culture regression for invariant `nowTimeUtc`.

- [x] G1.5: Admin console typechecks, unit tests, builds, and passes Playwright E2E in light, dark, mobile, and keyboard-accessible flows with screenshots captured.
  CHECK: `node scripts/verify-ui.mjs`
  EXPECT: admin console verification passed
  EVIDENCE (2026-12-19): passed: 3 stdio bridge unit checks (`node:test`), TypeScript strict clean, 25 Vitest passed (incl. ApprovalsPage pending/history load-more, SecurityPage delegated-session revoke dialog + sign-in link generator), Vite production build emitted to ignored `Server/wwwroot/admin` (asset budgets passed: JS 789.7 KiB total / 232.9 KiB gzip / largest 548.1 KiB, CSS 42.8 KiB), Server Release build, 13 Playwright tests passed against the migrated/WAL startup (11 admin specs incl. Axe WCAG A/AA 0 violations on 6 surfaces, Security Mode A empty-state/session panel, connections form delegated option, Diagnostics updated matrix, MCP approval round trip, real Activity audit-export browser download parsed for attachment filename and metadata counts + 1 stdio bridge spec via official TypeScript `StdioClientTransport`), 13 valid PNG screenshots. Axe surface check repeated 4×, 4 passed. Automated accessibility testing is not a manual WCAG audit.

- [x] G1.6: Deployment assets validate syntactically (Dockerfiles, Compose, Helm, GitHub Actions) without claiming a container/Kubernetes cluster was run.
  CHECK: `node scripts/verify-deploy.mjs`
  EXPECT: deployment asset verification passed
  EVIDENCE (2026-12-19): passed: 274 checks across Dockerfile, .dockerignore, Compose (gateway+OPA), Helm chart (9 templates/helpers/policy byte-equality), rendered manifests, 2 workflows, Dependabot, env/appsettings/client/bridge/policy examples. Helm 3.19.0 `lint --strict` and default/alternate `template` renders pass offline; `values.schema.json` rejects multiple replicas, `:latest`, and non-HTTPS Mode A callbacks; rendered probes, single replica, policy URL/engine coupling, Mode A delegatedOAuth env default-disabled/HTTPS-variant, trusted-proxy default-empty/indexed variant, envFrom secret, existing claim, and ingress/network policy are asserted. OPA/Helm bootstrap downloads are vendor-SHA-256 verified. **Runtime was NOT exercised:** Docker image build, Compose up, Kubernetes cluster install, and GitHub Actions execution were not run.

- [x] G1.7: Installed real MCP client CLIs accept the documented remote gateway configuration and connect to an isolated gateway without touching user CLI profiles or invoking a model.
  CHECK: `node scripts/verify-clients.mjs`
  EXPECT: Client compatibility smoke verification passed
  EVIDENCE (2026-12-19): passed: 3 CLI(s) exercised, 1 skipped/not run. Claude Code v2.1.310 HTTP MCP `add` accepted and `mcp list`/`get` reported Connected; a second server registered as stdio via `node apps/mcp-stdio-bridge/bridge.mjs` also reported Connected in the combined health check; OpenCode v2.0.6 remote config accepted and `mcp list` reported connected after its daemon initialized; Codex 0.154.0 `mcp add --url --bearer-token-env-var` accepted and `mcp list --json` confirmed enabled `streamable_http` with env-var credential reference (CLI exposes no health-check). Hermes Agent was not isolated/live-run (would modify user Hermes install); config syntax remains docs-checked. Script starts an isolated Development mock gateway, uses temporary config/home directories, prints no key, and removes temp files/stops the gateway.

- [x] G1.8: Dependency vulnerability audit completed against current registry advisory data for .NET and production JavaScript packages.
  CHECK: `dotnet list M365AgentGateway.sln package --vulnerable --include-transitive && pnpm --dir apps/admin-console audit --prod && pnpm --dir apps/mcp-stdio-bridge audit --prod`
  EXPECT: no vulnerable .NET packages and no known production JavaScript vulnerabilities
  EVIDENCE (2026-12-19): passed: NuGet reports no vulnerable packages for Core, Infrastructure, Server or Tests (direct/transitive); pnpm audit reports "No known vulnerabilities found" for admin-console and stdio bridge production dependencies. Point-in-time registry lookup only; no SBOM signing, SLSA provenance or CI scanner run.

- [x] G2.1: Critical self-review completed; findings fixed or recorded; quality scorecard and evidence audit regenerated from tested commit state.
  CHECK: `node scripts/verify-scorecard.mjs`
  EXPECT: scorecard verification passed
  EVIDENCE (2026-12-19): passed: scorecard 11 scored areas with evidence/gaps, honest readiness levels (offline slice 8.8/10 after evidence-based refresh of identity/approval/backend areas; live integration 3.0/10 reflecting one-tenant Mode A/B/C core validations; production readiness 3.0/10; **NOT production-ready**), critical/self-review findings recorded (incl. OPA serializer, expiry worker, indeterminate/cancelled writes, startup migrations/WAL, Entra-admin onboarding, Helm rendering/schema, checksum-verified tool downloads, FluentProvider overlay, policy tabs/Axe, axe transition stabilization, MCP output-schema `$defs`, opt-in Mode A sessions plus independent review fixes, ignored source Data directory, live-found application `.default`/MSAL cache fix, private-tenant live validation limits), 6 priority gaps. A second independent read-only review of core auth/token/policy/approval/admin/deployment code found six issues; fixed: ambient managed-identity tokens must match connection tenant/client claims; unauthenticated auth-failure audit flooding bounded via 5/client+60/global per-minute audit throttle with suppressed counts; diagnostics distinguishes upstream reference validation from this deployment; impossible Production bootstrap finding condition corrected; policy time-window input made culture-invariant; Graph profile `tenantId` populated from the validated identity. Three regression tests added; remaining live limits (managed-identity/certificate acquisition, CA/MFA denial, Teams write, multi-node runtime) stay unverified. This is internal review, not external audit.

- [x] G2.2: Working tree clean of secrets and generated artifacts that must not ship; git commit exists; final diff inspected.
  CHECK: `node scripts/verify-hygiene.mjs`
  EXPECT: repository hygiene verification passed
  EVIDENCE (2026-12-19): verified after the Mode A delegated-session commit. See the commit/run record. Final diff (`git show --stat`) inspected before reporting; .gitignore excludes local data, .env, .tools, nested node_modules, bin/obj, test output, generated Server/wwwroot/admin, and local SQLite WAL/SHM files. Known E2E/test fixture credentials are fixed non-functional test values and clearly labelled; local Development keys and any real OAuth tokens/caches are not in the commit.

## Evidence notes and limits of passing gates

- Passing G0–G2 above validates the **offline-verifiable slice and statically checked assets only**.
  No gate here substitutes fixtures/mocks for live Microsoft 365 verification. See the explicit
  non-claims below, [QUALITY_SCORECARD.md](QUALITY_SCORECARD.md), and [ROADMAP.md](ROADMAP.md) Phase 2.
- The recorded Graph contract tests (AGW-TOOL-008) replay Graph v1.0 response shapes written from the
  documentation, not captured from a tenant. They check request shape and output contracts offline; they
  are not live Microsoft Graph evidence.
- `quality scorecard and evidence audit regenerated from tested commit state`: the scorecard and
  gate evidence were refreshed after the final test/E2E runs and committed together; no source
  changes follow the recorded runs except committing the evidence. If any source changes later,
  rerun the relevant gates and update counts/evidence.
- Docker/Compose/CI assets pass static checks; Helm is also linted and rendered offline by
  Helm 3.19.0 with schema guards. No image build, Compose up, cluster install, Kubernetes
  admission/NetworkPolicy run, or GitHub Actions execution is claimed.

### Supplemental live validation: Mode A, B, and C core flows (2026-12-19)

- **Authorization:** operator explicitly authorized live testing in their private test tenant; a
  dedicated ephemeral single-tenant app was created solely for this run and deleted afterward
  (`204`; zero remaining app registrations/service principals for its client ID). No secrets or
  tokens are recorded here or in the repository; temp credential files and the test data directory
  were removed and the gateway session was revoked.
- **Executed:** real Entra authorize `302` with PKCE S256/`form_post`/`no-store`/`no-referrer`;
  exact six policy-derived scopes (declared Teams scope not requested); browser consent by the
  signed-in Global Administrator; live callback issued one-time `m365dlg_` session; admin list
  redacted; real MSAL code exchange/encrypted cache (16,176 bytes; no plaintext token markers)
  and silent refresh (`lastRefreshedAt` advanced); official TypeScript MCP SDK `tools/list`
  returned only six assigned tools; live Graph reads completed for profile, sites (5), file search
  (3), calendar view (0 events), and mail metadata (5); four parallel calls completed through the
  singleton per-session lock; `m365_send_email` first returned `approval_required`, admin approval
  `200`, exact retry `completed` with `accepted`/`messageId`/`submittedAt`, and a follow-up mail
  listing found the synthetic self-addressed test subject; admin revoke returned the revoked
  session view and cleared cache/account identifier to empty; old bearer `/mcp` returned `401`;
  `/api/admin/audit/verify` returned `valid=true` with correlated lifecycle events and zero
  JWT/session/admin-key markers in delegated audit metadata.
- **Evidence:** [docs/LIVE_VALIDATION.md](docs/LIVE_VALIDATION.md). This is a one-environment
  validation, not a production deployment or certification.
- **Second run, Mode B/C:** dedicated ephemeral API + client apps (deleted after; zero residual
  apps/SPs) and local callback server obtained a real Entra user token (`scp=access_as_user`,
  `aud` = API client-ID GUID; docs corrected from `api://...`). Real gateway JWT validation + OBO
  mapping completed five delegated Graph reads and one approval-gated self-addressed email;
  valid user token to admin API returned `403`, tampered token `401`, audit chain valid with 31
  events. Application agent key first hit `invalid_scope`/`consent_required`: the live run exposed
  client-credentials requesting individual scopes instead of `https://graph.microsoft.com/.default`;
  fixed with least-privilege granted-role checks and singleton MSAL client cache, added 2 tests
  (70/33 total), then `list_sites` (5), `get_site`, and `list_drives` completed app-only. Both
  agents re-confirmed after cache refactor. Full sanitized record:
  [docs/LIVE_VALIDATION.md](docs/LIVE_VALIDATION.md).
- **Third run, remaining Graph reads:** dedicated ephemeral Mode A app with only `Files.Read` +
  `Mail.ReadBasic`; consent page listed only file/mail reads + profile/offline; one session with
  exactly those two scopes; official TypeScript SDK listed the four restricted read tools;
  `m365_search_files` (count 5) led to completed `m365_get_file_metadata`; `m365_list_mail_metadata`
  (count 5) led to completed `m365_get_message_metadata`; revocation `200`, next `/mcp` `401`,
  cache/account zeroed; audit chain valid (10 events), zero JWT markers; app deleted (`204`, zero
  residual app/SP). Ten of eleven tools are now live-exercised. Record:
  [docs/LIVE_VALIDATION.md](docs/LIVE_VALIDATION.md).
- **Fourth run, Mode C with client certificate:** dedicated ephemeral app with an uploaded
  self-signed X.509 certificate and only `Sites.Read.All` app role (admin consent `True`, one Graph
  app-role assignment); isolated gateway connection `Kind=ClientCertificate`; official TypeScript
  SDK listed three assigned tools; `m365_list_sites` (count 5) and `m365_get_site` completed;
  `m365_list_drives` correctly returned `permission_denied`/`insufficient_application_permissions`
  for missing `Files.Read.All`; audit chain valid (7 events), zero JWT markers/persisted tokens;
  app deleted (`204`, zero residual app/SP), certificate/key/temp files removed. Record:
  [docs/LIVE_VALIDATION.md](docs/LIVE_VALIDATION.md).
- **Fifth run, Mode C with ClientAssertionFile:** dedicated ephemeral app with self-signed signing
  cert, loopback reply, admin consent `True`, only `Sites.Read.All`; short-lived RS256 assertion
  (`aud` token endpoint, `iss`/`sub` app ID, `jti`, `nbf`, `exp` +540s, `x5t`) signed privately;
  isolated gateway connection `Kind=ClientAssertionFile`; official TypeScript SDK listed exactly
  `m365_list_sites` and `m365_get_site`; both completed (`list_sites` count 5); audit chain valid
  with 6 events, zero JWT markers/persisted tokens; app deleted (`204`, zero residual app/SP),
  assertion/key/cert/temp data removed. Record: [docs/LIVE_VALIDATION.md](docs/LIVE_VALIDATION.md).
- **Sixth run, approval-gated Teams channel write:** dedicated ephemeral Mode A app with only
  delegated `ChannelMessage.Send` (+OIDC); agent/policy exposed only `m365_post_teams_message`
  requiring approval. Official TypeScript SDK listed exactly that tool; first call returned
  `approval_required`, admin approval `200`, exact retry `completed` (`accepted`, non-empty
  `messageId`, `submittedAt`); independent Graph read found the synthetic message in a clearly
  labeled private test team General channel. Audit chain valid (11 events), approval consumed,
  session revoked/cache zeroed, zero JWT markers/persisted tokens; app deleted (`204`, zero
  residual app/SP), temp secrets/data removed. Graph DELETE attempt returned `404 NotFound`; one
  synthetic message remains for operator cleanup. All eleven reviewed tools now live-exercised.
  Record: [docs/LIVE_VALIDATION.md](docs/LIVE_VALIDATION.md).
- **Seventh run, live consent denial:** dedicated ephemeral Mode A app with only delegated
  `User.Read`; real Entra consent declined via Avbryt/Cancel; callback page reported Delegated
  sign-in failed / cancelled or denied / no session issued; admin session list empty; audit chain
  valid with 6 events including `delegated.authorization_requested` and
  `delegated.authorization_failed`; zero JWT markers; app deleted (`204`, zero residual app/SP),
  temp secrets/config/data removed. User consent denial is now live-validated. Record:
  [docs/LIVE_VALIDATION.md](docs/LIVE_VALIDATION.md).
- **Eighth run, live five-minute Mode A session expiry and cache scrub:** dedicated ephemeral app
  with only delegated `User.Read`; session issued after real consent with encrypted cache/account
  id; `m365_user_profile` completed before expiry; at TTL expiry old session token rejected `401`
  and admin view reported `expired`; one-minute background maintenance scrubbed cache/account id
  to empty 43 s after expiry while retaining metadata and `RevokedAt=null`; audit chain valid
  with 8 events including `delegated.session_issued`, `tool.invocation` and `auth.failure`; zero
  `eyJ` markers; app deleted (`204`, zero residual app/SP), temp secrets/config/data removed.
  Five-minute session expiry/cache scrub is now live-validated. Record:
  [docs/LIVE_VALIDATION.md](docs/LIVE_VALIDATION.md).
- **Ninth run, live one-minute Mode A authorization-request expiry:** dedicated ephemeral app
  with only delegated `User.Read`; real Entra consent accepted after the 60-second request TTL;
  callback rejected with Delegated sign-in failed / request invalid or expired; admin session
  list empty and zero session rows; request unconsumed with no exchange; audit chain valid with
  6 events including authorization requested and failed; zero `eyJ` markers; app deleted
  (`204`, zero residual app/SP), temp secrets/config/data removed. Authorization-request expiry
  rejection is now live-validated. Record:
  [docs/LIVE_VALIDATION.md](docs/LIVE_VALIDATION.md).
- **Tenth run, live expired authorization-request verifier scrub:** supplemental request-only run
  from a20ae57; ephemeral app/connection; one-minute authorization request stored protected PKCE
  verifier length 176; no browser/consent exchange; maintenance tick cleared verifier to empty
  within ~53 s after expiry while metadata stayed with `ConsumedAt=null`; zero sessions; audit
  chain valid with 5 events including authorization requested; zero `eyJ` markers; app deleted
  (`204`, zero residual app/SP), temp data removed. Verifier scrub maintenance is now
  live-validated. Record: [docs/LIVE_VALIDATION.md](docs/LIVE_VALIDATION.md).
- **Eleventh run, live atomic verifier scrub on consumed denied state:** supplemental
  request/callback-only run from 6809a0b; ephemeral app without SP/secret; real authorize state;
  direct POST callback with `error=access_denied` returned HTTP 400 cancellation/denied page;
  request row `ConsumedAt` non-null and `ProtectedPkceVerifier` length 0 in same consumption;
  zero sessions; audit chain valid 6 events including requested and failed; zero `eyJ` markers;
  app deleted (`204`, zero residual app), temp config/data removed. No browser consent/exchange
  or tenant side effect. Record: [docs/LIVE_VALIDATION.md](docs/LIVE_VALIDATION.md).
- **Twelfth run, live successful Mode A consent with atomic consumed-verifier scrub and revocation:**
  ephemeral app with delegated `User.Read` + client secret; real Entra consent accepted; one-time
  session issued; authorization request `ConsumedAt` non-null and `ProtectedPkceVerifier` length 0
  atomically with successful exchange; session encrypted cache 15,302 chars + account id 73;
  official TypeScript SDK `m365_user_profile` completed; admin revoke HTTP 200 scrubbed
  cache/account id to 0 and old token `/mcp` returned 401; audit chain valid 9 events, zero `eyJ`
  markers; app deleted (`204`, zero residual app/SP), temp secrets/config/data removed. Successful
  callback verifier scrub and revocation now live-validated. Record:
  [docs/LIVE_VALIDATION.md](docs/LIVE_VALIDATION.md).
- **Thirteenth run, live Gateway.Administrator Entra-role onboarding and removal:** ephemeral API/public client apps with `access_as_user` scope and user role `Gateway.Administrator` assigned to the signed-in admin; Avarante Chrome profile completed loopback PKCE, decoded token claims had exact API client-ID `aud`, matching `tid`/`oid`/`azp`, `scp=access_as_user`, and role; gateway with bootstrap disabled accepted it for `/api/admin/overview` (`200`), connections list (`200`) and fixture connection create (`201`), while `/mcp` returned `403`. Removed role assignment; immediate refresh showed Entra propagation delay, next refreshed token had no role and both `/api/admin/overview` and `/mcp` returned `401`. Gateway stopped; grant/SPs/apps deleted (`204`, apps `404` after); temp tokens/data removed; no mail/Teams side effect. Administrator role onboarding and role-removal enforcement are now live-validated. Record: [docs/LIVE_VALIDATION.md](docs/LIVE_VALIDATION.md).
- **Still live-unverified:** broader Teams workflows (replies/attachments/edits/deletes);
  managed-identity credential kind (no Azure endpoint on this non-Azure host);
  Conditional Access/MFA challenge/denial paths;
  wrong-tenant rejection; other tenants/LLMs; multi-replica coordination/rate limiting;
  reverse-proxy trusted headers; Work IQ; and Docker/Compose/Kubernetes/CI execution.

- **Fourteenth run, live v2 token boundary checks:** fresh ephemeral API/client apps and role;
  v2 token with matching audience, client, scope and tenant returned `200` on
  `/api/admin/overview`. Four separate fresh gateways with one mismatch each (audience, allowed
  client, scope or allowed tenant) returned `401`; logs had no JWT marker. Grants, apps and
  service principals deleted (`204`, app reads `404`); temp processes/data removed; no tenant
  side effect. Audience/client/scope/tenant allowlist checks are live-validated; genuine
  wrong-issuer/second-tenant tokens remain unverified. Record:
  [docs/LIVE_VALIDATION.md](docs/LIVE_VALIDATION.md).

## Abandonments / explicit non-claims

- Live Microsoft Graph/OBO/application/Work IQ validation is **not** generally met. The recorded
  2026-12-19 supplemental runs live-validated core Mode A, B (gateway Entra JWT validation + OBO),
  and C (application permissions), covering all eleven reviewed tools in one private tenant
  (including one approval-gated Teams channel message with only `ChannelMessage.Send`).
  Broader Teams workflows, Work IQ, MFA/CA challenge-denial and expiry/wrong-tenant validation, managed-identity credential kind, other tenants, multi-node
  behavior, and production runtime remain unverified. They are required, documented steps and are
  scored as unverified; they are NOT marked as passing gates and no test substitutes mocks for them.
- Docker, Kubernetes, and `az`-based deployment execution are unavailable on this host. Assets may be validated statically and Helm rendered offline only; cluster deployment is not claimed.
- Work IQ is not implemented in this slice if official interface documentation is insufficient; its limitations must be documented in the research deliverable and roadmap instead of inventing an API.

### Local Release MCP metadata smoke (2026-12-19)

- **Result:** passed on an isolated Release server at loopback `5096` with opt-in protected-resource
  metadata, Development loopback public origin and temp SQLite data.
- **Observed:** metadata `GET` returned `200` with `Cache-Control: no-store`,
  `X-Content-Type-Options: nosniff`, loopback resource, Entra organizations authorization server
  and gateway API scope. Unauthenticated `POST /mcp` returned `401` with a generic body and
  `resource_metadata` challenge. No unhandled log error appeared.
- **Limit:** local gateway smoke only; not live Microsoft OAuth validation. Process stopped, port
  closed and temporary data removed.

### Live Entra v1 token rejection follow-up (2026-12-19)

- **Evidence:** real Azure CLI Graph token had `ver=1.0`; isolated Release gateway configured for
  its tenant/client/audience/scope returned `401` plain `WWW-Authenticate: Bearer` on admin overview
  and `/mcp`.
- **Audit:** persisted `auth.failure` row `reasonCode=token_version_unsupported`,
  `outcome=rejected`, category `entra-token`; gateway log contained no JWT marker or signature
  exception.
- **Limit/cleanup:** temp process stopped and data removed; no tenant resource changed. This does
  not replace MFA/Conditional Access denial or genuine second-tenant/wrong-issuer v2 validation.

### Local Release Host and MCP Origin filtering smoke (2026-12-19)

- **Result:** passed on an isolated Release Kestrel server (`127.0.0.1:5094`, Development, temp data,
  server content root so strict `appsettings.json` applies).
- **Observed:** `Host: attacker.example` → `400`; `Host: localhost` `/health/live` → `200`;
  `/mcp` with foreign Origin → `403 forbidden_origin` and `no-store`; opaque `Origin: null` → `403`;
  exact same request/Origin (`127.0.0.1:5094`) without token → `401`; no Origin → `401`. No
  unhandled log error. Process stopped, port closed and temp data removed.
- **Limit:** local Kestrel smoke; Docker/Helm runtime remains unverified.

### Production Release host-filtering smoke (2026-12-19)

- **Result:** passed on isolated Release Kestrel (`127.0.0.1:5093`, Production, server content root,
  temp data, bootstrap disabled).
- **Observed:** startup with `AllowedHosts=*` exited nonzero and emitted message naming
  `AllowedHosts`. With `AllowedHosts=gateway.example.test`, request `Host: gateway.example.test`
  to `/health/live` returned `200`; `Host: localhost` returned `400`. Process stopped, port closed
  and temp data removed.
- **Limit:** local Production Kestrel smoke only; Compose/Helm/Kubernetes runtime remains
  unverified.
