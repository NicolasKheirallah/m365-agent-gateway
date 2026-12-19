# Implementation plan for the first two milestones

**Date:** 2026-12-19. The full phase plan is [PHASES.md](../planning/PHASES.md); this file turns
M1 and the first half of M3 into code-level work packages an engineer or coding agent can pick up.
Each package lists the files it touches so packages that share files are not run in parallel.

Rules for every package:

- Test first: write the failing security or behaviour test named in the package.
- No new configuration default may weaken production behaviour.
- Each package updates [FEATURES.md](../../FEATURES.md) and the inventory status only after its tests pass.
- Live-tenant claims stay "live-unverified" until recorded in [LIVE_VALIDATION.md](../LIVE_VALIDATION.md).

## M1 `0.2.0` — secure foundation

### WP-1 Admin home tenant (AGW-AUTH-001)

- **Change:** add `Entra:AdminTenantId` (required when Entra admin is enabled). In
  `GatewayAuthenticationHandler` (around lines 231–254) accept `Gateway.Administrator` only when
  `tid` equals it. Connection tenants never grant admin.
- **Files:** `GatewayAuthenticationHandler.cs`, `GatewaySettings.cs`, `appsettings*.json`,
  admin onboarding docs.
- **Tests:** admin token with correct role from a connection tenant → 403; from home tenant → 200;
  missing setting in Production → startup failure.
- **Effort:** S.

### WP-2 Admin roles (AGW-SEC-001)

- **Change:** app roles `Gateway.Administrator`, `Gateway.Approver`, `Gateway.Auditor`,
  `Gateway.Operator`; authorization policies per endpoint group in `Program.cs`; map each
  `AdminEndpoints` route to a role (table in [AUTHORIZATION_REVIEW.md](../security/AUTHORIZATION_REVIEW.md)).
  Bootstrap key keeps Administrator only.
- **Files:** `Program.cs`, `AdminEndpoints.cs`, console `api.ts`/navigation gating.
- **Tests:** route-by-role matrix test enumerating every mapped endpoint (fails if a new endpoint
  has no role).
- **Effort:** M. **Depends:** WP-1.

### WP-3 Approval integrity (AGW-APR-002, AGW-APR-003)

- **Change:** in `ApprovalService.ApproveAsync` refuse when approver `oid` equals the requesting
  user `oid` (`self_approval_forbidden`); bootstrap approver allowed only for mock connections.
  In `CreatePendingAsync` refuse beyond `Approvals:MaxPendingPerAgent` (default 20) and
  `MaxPendingPerUser` (default 10) with `approval_queue_full`.
- **Files:** `ApprovalService.cs`, `GatewaySettings.cs`.
- **Tests:** self-approval denied and audited; 21st pending refused; cap released on expiry.
- **Effort:** XS + XS.

### WP-4 Emergency controls (AGW-AGT-009, AGW-POL-007)

- **Change:** `GatewayControlState` row (`Frozen`, `ReadOnly`, `DisabledTools[]`, version);
  cached; checked in a new pipeline stage before policy and in `ListVisibleToolsAsync`. Admin
  endpoints with Administrator role; audited; console banner.
- **Files:** `Entities.cs` + migration, `ToolExecutionPipeline.cs`, `AdminEndpoints.cs`,
  `OverviewPage.tsx`/`AppShell.tsx`.
- **Tests:** frozen → every call `gateway_frozen`; read-only → writes refused, reads pass; disabled
  tool hidden and refused; state change audited; works while OPA is down.
- **Effort:** S + S.

### WP-5 Key ring protection (AGW-AUTH-002)

- **Change:** `DataProtection:Protection` = `Certificate` (thumbprint/path) | `AzureKeyVault` |
  `None` (refused in Production). Use `ProtectKeysWithCertificate` or
  `ProtectKeysWithAzureKeyVault`. Document key backup with the database (AGW-FND-006 later).
- **Files:** `DependencyInjection.cs` (line 51), settings, `docs/OPERATIONS.md`.
- **Tests:** Production with `None` fails startup; keys written encrypted (XML contains
  `encryptedSecret`).
- **Effort:** M.

### WP-6 Configuration validator and profiles (AGW-FND-001, AGW-FND-004, TD-004)

- **Change:** one `IValidateOptions` set run at startup: Production refuses `AllowBootstrapKey`
  default true (flip C# default to false), unprotected keys, wildcard `AllowedHosts`, missing
  `AdminTenantId`, HTTP-only Mode A redirect URIs, mock provider. `DeploymentMode` selects a
  profile that sets these checks.
- **Files:** `GatewaySettings.cs`, `Program.cs`, new `ConfigurationValidator.cs`.
- **Tests:** one test per rule.
- **Effort:** S + S.

### WP-7 MCP transport hardening (AGW-MCP-002, AGW-AUTH-003, AGW-MCP-003)

- **Change:** Origin allowlist middleware on `/mcp` (absent Origin allowed for non-browser
  clients; present and not allowed → 403). Serve `/.well-known/oauth-protected-resource` for
  Mode B with Entra as authorization server and the gateway scope; return
  `WWW-Authenticate: Bearer resource_metadata="…", scope="…"` on 401 (line 404) and
  `error="insufficient_scope"` on 403. Add a conformance test project that runs the MCP
  2026-07-28 checklist with the official SDKs.
- **Files:** `Program.cs`, `GatewayAuthenticationHandler.cs`, new middleware, tests.
- **Effort:** XS + M + M.

### WP-8 Agent credentials and Mode A assignment (AGW-AUTH-005, AGW-AUTH-007)

- **Change:** `ExpiresAt` on keys (default 90 days, max configurable), warnings at 14 days,
  optional CIDR list. Mode A: agent `AllowedUserObjectIds`/`AllowedGroupIds`; `authorize` refuses
  users not assigned; recommend Entra "assignment required" on the app.
- **Files:** `AgentKeyService.cs`, `Entities.cs` + migration, `DelegatedOAuthService.cs`,
  `AgentsPage.tsx`.
- **Tests:** expired key 401 with `key_expired`; unassigned user cannot create a session;
  groups overage fails closed.
- **Effort:** S + S.

### WP-9 Quick fixes bundle

AGW-AGT-002 (write `LastUsedAt`, throttled), AGW-AGT-003 (remove EnhancedAudit), AGW-UX-004
(full-height nav rail), AGW-SEC-005 (gitleaks in CI), AGW-OSS-003 (templates), AGW-SEC-012
(pre-auth limiter), AGW-OPS-001 (build and run the container in CI, hit `/health/ready`).
See [QUICK_WINS.md](../planning/QUICK_WINS.md).

### M1 exit

SR-01 to SR-04 and SR-06 to SR-10 closed with tests (SR-05 closes in M3 with WP-10); `dotnet test`, console tests, Playwright and
container smoke green in CI; [SECURITY_REVIEW.md](../security/SECURITY_REVIEW.md) updated.

## M3 start — policy v2 core

### WP-10 Tool constraint descriptors (AGW-TOOL-003)

Add `Constraints[]` to `ToolDefinition`; declare `recipients` on `send_email` (to/cc/bcc),
`team_id`/`channel_id` on `post_teams_message`, `site_id`/`drive_id` on SharePoint reads, date span
on calendar. Evaluate in the built-in engine; pass to OPA as input. Tests: external recipient
denied; constraint on undeclared argument fails validation; approvals bind the constrained args
(already true because args are hashed).

### WP-11 `requireApproval` (AGW-POL-003)

Implement the effect ordering in [POLICY_ENGINE.md](POLICY_ENGINE.md); stage 7 uses
`decision.Outcome == RequireApproval || structural`. Tests: policy-required approval for a read;
policy cannot remove write approval (property test).

### WP-12 Saved tests and impact (AGW-POL-005, AGW-INNO-002)

`tests[]` in the document, run on save; impact analysis replays the last N days of audited
decisions (metadata only) against the draft and reports changed outcomes.
