# Security review

**Date:** 2026-12-19 · **Scope:** `main` at `aa1a6dc`, all code under `src/`, `apps/`, `deploy/`,
`.github/` · **Method:** manual source review, re-run of the backend (90 passed) and console unit
tests (25 passed), comparison with the project’s own [THREAT_MODEL.md](../../THREAT_MODEL.md) and
research briefs. No dynamic testing, fuzzing or live-tenant testing was performed for this review.

This document lists **findings**. The structured threat analysis is in
[THREAT_MODEL.md](THREAT_MODEL.md); authorization-specific analysis in
[AUTHORIZATION_REVIEW.md](AUTHORIZATION_REVIEW.md); token handling in
[TOKEN_SECURITY.md](TOKEN_SECURITY.md); tests per threat in
[THREAT_TEST_MATRIX.md](THREAT_TEST_MATRIX.md).

## Summary

The tool-execution path is well defended: single pipeline, deny-by-default policy, strict schemas,
exact-binding approvals, no token passthrough, no raw Graph proxy, sanitised outputs, fail-closed
policy evaluation. The weaknesses sit **around** that path: who counts as an administrator, how
secrets at rest are protected, how agent identity is established in Mode A, and how much a single
static credential can unlock.

| Severity | Count | Release blockers |
|---|---:|---|
| High | 3 | SR-01, SR-02, SR-03 block any shared or multi-tenant deployment |
| Medium | 7 | SR-04, SR-05, SR-06 block 1.0 |
| Low | 6 | none |
| Informational | 4 | none |

Severity uses likelihood × impact for a **self-hosted deployment with real tenant data**. Many
findings are lower risk in the documented local-demo mode.

## High

### SR-01 Administrator role accepted from any allowed tenant

- **Where:** `src/M365Gateway.Server/Authentication/GatewayAuthenticationHandler.cs:231-254`.
  Allowed tenants are active Graph connection tenants plus `Gateway:Entra:AllowedTenants`; a
  validated token carrying `Gateway.Administrator` becomes a global admin principal. Admin endpoints
  (`AdminEndpoints.cs`) apply no tenant filter.
- **Scenario:** the gateway API app registration is multi-tenant so that OBO agents in a customer
  tenant can call it. The customer’s Global Administrator assigns themselves the
  `Gateway.Administrator` app role on the gateway’s enterprise application in **their** tenant, signs
  in, and can now read every tenant’s audit, approve writes for other tenants, rotate keys and edit
  policies.
- **Preconditions:** multi-tenant API app and at least one connection to the attacker’s tenant. A
  single-tenant app registration blocks this (tokens cannot be issued for other tenants).
- **Severity:** High; Critical where the API app is multi-tenant.
- **Fix:** [AGW-AUTH-001](../product/FEATURE_INVENTORY.md#agw-auth-001). Document single-tenant API
  app as the default in [AUTHENTICATION.md](../../AUTHENTICATION.md).
- **Test:** THREAT_TEST_MATRIX TT-01.

### SR-02 Data Protection key ring stored unencrypted beside the database

- **Where:** `src/M365Gateway.Infrastructure/DependencyInjection.cs:51`
  `PersistKeysToFileSystem(data/keys)` without `ProtectKeysWith*`.
- **Impact:** approval arguments (`approval-arguments-v1`) and Mode A MSAL caches (which include
  refresh tokens valid for up to 90 days) are encrypted with keys stored in plaintext on Linux. A
  copied volume, snapshot or backup yields everything needed to decrypt them. On Windows hosts,
  ASP.NET Core applies DPAPI automatically; the shipped container is Linux.
- **Severity:** High.
- **Fix:** [AGW-AUTH-002](../product/FEATURE_INVENTORY.md#agw-auth-002); separate volume for keys;
  backup guidance that never stores keys and database in the same archive unencrypted.
- **Test:** TT-02.

### SR-03 No separation of duties for approvals and administration

- **Where:** `src/M365Gateway.Server/Program.cs:51-54` (two policies only: AgentOnly, AdminOnly);
  `src/M365Gateway.Infrastructure/Approvals/ApprovalService.cs:262` (`ApproveAsync` never compares
  approver to requester).
- **Scenario A:** an Entra user who holds the admin role also uses an OBO agent; they approve their
  own agent’s `m365_send_email`. **Scenario B:** a compromised admin edits a policy to allow a tool,
  causes the write, and approves it, all without a second person.
- **Severity:** High for any deployment with more than one operator.
- **Fix:** [AGW-SEC-001](../product/FEATURE_INVENTORY.md#agw-sec-001),
  [AGW-APR-002](../product/FEATURE_INVENTORY.md#agw-apr-002),
  [AGW-POL-004](../product/FEATURE_INVENTORY.md#agw-pol-004).
- **Test:** TT-03, TT-04.

## Medium

### SR-04 Mode A agent selection is user-asserted

- **Where:** `src/M365Gateway.Server/Endpoints/DelegatedOAuthEndpoints.cs:22` (anonymous
  `GET /oauth/delegated/authorize?agentId=`), `DelegatedOAuthService.StartAsync` checks only that the
  agent and connection are active.
- **Impact:** any user able to consent in the tenant can obtain an `m365dlg_` session for any Mode A
  agent, including one bound to a more permissive policy than intended for them. They still only
  access their own Microsoft 365 data, so this is a policy bypass, not a data breach.
- **Fix:** [AGW-AUTH-007](../product/FEATURE_INVENTORY.md#agw-auth-007).

### SR-05 Write tools lack argument constraints

- **Where:** `ToolCatalog.cs:483` (`m365_send_email`, up to five arbitrary recipients, no
  `ResourceArgument`); `PolicyRule.ResourcePrefixes` matches one string argument only.
- **Impact:** a prompt-injected agent can draft exfiltration mail to external addresses; the only
  control is a reviewer reading canonical JSON.
- **Fix:** [AGW-TOOL-003](../product/FEATURE_INVENTORY.md#agw-tool-003),
  [AGW-APR-006](../product/FEATURE_INVENTORY.md#agw-apr-006).

### SR-06 Static, non-expiring bearer keys unlock application permissions

- **Where:** `AgentKeyService.cs`; `AgentEntity` has no expiry or network binding. Application-mode
  tools require tenant-wide `Sites.Read.All` / `Files.Read.All`.
- **Impact:** a leaked key from an agent host’s environment reads every site in the tenant until an
  admin notices and rotates it.
- **Fix:** [AGW-AUTH-005](../product/FEATURE_INVENTORY.md#agw-auth-005),
  [AGW-SPO-003](../product/FEATURE_INVENTORY.md#agw-spo-003), later
  [AGW-AUTH-006](../product/FEATURE_INVENTORY.md#agw-auth-006).

### SR-07 No Origin validation on the MCP endpoint

- **Where:** no Origin check in `src/M365Gateway.Server`; MCP 2026-07-28 says servers MUST validate
  Origin ([MCP_SECURITY.md](../research/MCP_SECURITY.md) §4).
- **Impact:** reduced because credentials are bearer headers, not cookies; still a spec violation and
  a DNS-rebinding foothold for local deployments.
- **Fix:** [AGW-MCP-002](../product/FEATURE_INVENTORY.md#agw-mcp-002).

### SR-08 No emergency stop

- **Impact:** during an incident, writes continue until each agent is disabled individually.
- **Fix:** [AGW-AGT-009](../product/FEATURE_INVENTORY.md#agw-agt-009),
  [AGW-POL-007](../product/FEATURE_INVENTORY.md#agw-pol-007).

### SR-09 Unbounded pending approvals

- **Where:** `ApprovalService.CreatePendingAsync` (line 115) has no count limit.
- **Impact:** approval fatigue: many near-identical requests make it likely a reviewer approves a
  malicious variant. Also unbounded table growth within the write rate limit.
- **Fix:** [AGW-APR-003](../product/FEATURE_INVENTORY.md#agw-apr-003).

### SR-10 Bootstrap administrator key never retires

- **Where:** `BootstrapAdminProvider.cs`. The C# default for `AllowBootstrapKey` is `true`
  (`GatewaySettings.cs`); shipped `appsettings.json` overrides it to `false`, and the Production check
  only applies when `IsProduction()` is true (a `Staging` environment accepts a configured key).
- **Impact:** a long-lived shared full-admin secret; the code default is the unsafe value.
- **Fix:** [AGW-SEC-002](../product/FEATURE_INVENTORY.md#agw-sec-002),
  [AGW-FND-001](../product/FEATURE_INVENTORY.md#agw-fnd-001); change the C# default to `false`
  (TD-004).

## Low

| ID | Finding | Evidence | Fix |
|---|---|---|---|
| SR-11 | No CAE / claims-challenge support; revocation waits for token expiry | No `WithClientCapabilities` in `MsalClientApplicationFactory.cs`; Graph 401 mapped to a generic error | [AGW-AUTH-004](../product/FEATURE_INVENTORY.md#agw-auth-004) |
| SR-12 | Pre-authentication requests are not rate limited per client | `AuthenticationFailureAuditLimiter.cs` limits audit writes only; each invalid token still costs DB/JWT work | [AGW-SEC-012](../product/FEATURE_INVENTORY.md#agw-sec-012) |
| SR-13 | Tenant-controlled text in tool output is not marked untrusted | `ResponseSanitizer.cs` keeps subjects, names, descriptions | [AGW-TOOL-004](../product/FEATURE_INVENTORY.md#agw-tool-004) |
| SR-14 | Kubernetes NetworkPolicy has no egress rules | `deploy/helm/.../templates/networkpolicy.yaml` | [AGW-OPS-008](../product/FEATURE_INVENTORY.md#agw-ops-008) |
| SR-15 | Admin bearer credential stored in `sessionStorage` | `apps/admin-console/src/lib/api.ts:8-17`; mitigated by strict CSP and no third-party scripts | Move to in-memory MSAL tokens with [AGW-AUTH-017](../product/FEATURE_INVENTORY.md#agw-auth-017) |
| SR-16 | Credential rotation requires restart, discouraging rotation | `MsalClientApplicationFactory.cs` caches per connection ID indefinitely | [AGW-AUTH-009](../product/FEATURE_INVENTORY.md#agw-auth-009) |

## Informational (verified as good)

- **No token passthrough.** Incoming user assertions are used only for OBO; agents never receive
  Microsoft tokens (`ToolExecutionPipeline.cs` stage 8).
- **SSRF surface is small.** Graph base URL is restricted to HTTPS v1.0 on four known hosts, redirects
  are disabled, and the Kiota token provider re-checks the host
  (`GraphMicrosoft365Provider.cs:34-46`, `StaticAccessTokenProvider`).
- **Fail-closed policy.** OPA errors, timeouts and malformed responses deny (`OpaPolicyTests.cs`).
- **Audit hygiene.** Arguments, tokens and bodies are excluded from audit; hash chain detects
  partial tampering (`AuditService.cs`, `AuditAndApprovalUnitTests.cs`).

## Comparison with the existing threat model

[THREAT_MODEL.md](../../THREAT_MODEL.md) (root, 2026-12-19) documents implemented controls and
residual risks well. It does **not** cover SR-01, SR-02 (beyond "DB-owner/Data Protection key
trust"), SR-03, SR-04, SR-05 or SR-09. The new [THREAT_MODEL.md](THREAT_MODEL.md) in this folder
extends it rather than replacing it; the root file should link here once Phase 1 starts (TD-019).

## Release blockers

- **Before any shared deployment:** SR-01, SR-02, SR-03.
- **Before 1.0:** SR-04 to SR-10, independent penetration test
  ([AGW-SEC-008](../product/FEATURE_INVENTORY.md#agw-sec-008)), live negative identity tests
  ([AGW-AUTH-018](../product/FEATURE_INVENTORY.md#agw-auth-018)).
