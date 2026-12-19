# Technical debt inventory

**Date:** 2026-12-19. Debt is kept here, separate from features. Where a feature retires a debt
item, the feature ID is given. Security findings are tracked in
[SECURITY_REVIEW.md](../security/SECURITY_REVIEW.md) and only cross-referenced.

Severity: **Critical** (exploitable or data-losing now), **High** (blocks shared deployment or 1.0),
**Medium** (causes defects or slows work), **Low** (cleanliness).
**RB** = release blocker for 1.0.

| ID | Category | Item | Evidence | Severity | RB | Retired by |
|---|---|---|---|---|:-:|---|
| TD-001 | Security | Admin role accepted from any allowed tenant | `GatewayAuthenticationHandler.cs:231-254` (SR-01) | High | ✓ | AGW-AUTH-001 |
| TD-002 | Security | Data Protection keys stored unencrypted | `DependencyInjection.cs:51` (SR-02) | High | ✓ | AGW-AUTH-002 |
| TD-003 | Authorization | No self-approval check; one admin role | `ApprovalService.cs:262`, `Program.cs:51-54` (SR-03) | High | ✓ | AGW-APR-002, AGW-SEC-001 |
| TD-004 | Configuration | `AllowBootstrapKey` C# default is `true` (appsettings overrides to false); production checks only under `IsProduction()` | `GatewaySettings.cs`, `BootstrapAdminProvider.cs` | Medium | ✓ | AGW-FND-001 |
| TD-005 | Authorization | `PolicyOutcome.RequireApproval` defined but never produced | `PolicyModels.cs:18`, `ToolExecutionPipeline.cs:463` | Medium | | AGW-POL-003 |
| TD-006 | Authentication | Sovereign clouds: Graph scope prefix hard-coded to public cloud while sovereign hosts are allowed | `MsalConnectionTokenService.cs:45`, `DelegatedOAuthClient.cs:94`, `GraphMicrosoft365Provider.cs:34` | Medium (broken feature) | | AGW-AUTH-011 |
| TD-007 | Reliability | 429 `Retry-After` discarded; no read retry | `GraphMicrosoft365Provider.cs:389` | Medium | | AGW-GRAPH-002 |
| TD-008 | Functional | `m365_search_files` searches only the user’s OneDrive | `GraphMicrosoft365Provider.cs:151` | Medium | | AGW-GRAPH-004 (and rename/describe) |
| TD-009 | Functional | No `@odata.nextLink` pagination; `top ≤ 25` | Graph provider | Medium | | AGW-TOOL-006 |
| TD-010 | Performance | Static `HttpClient` over `HttpClientHandler` (DNS changes ignored) | `GraphMicrosoft365Provider.cs:43` | Low | | AGW-PERF-006 |
| TD-011 | Performance | Global `AuditChainGate` semaphore on every append; verify is a full scan | `AuditService.cs:63,83` | Medium | | AGW-PERF-002, AGW-OBS-002 |
| TD-012 | Incomplete | `AgentEntity.LastUsedAt` never written | `Entities.cs:43` | Low | | AGW-AGT-002 |
| TD-013 | Dead code | `EnhancedAudit` flag stored, never read | Entities, admin DTOs | Low | | AGW-AGT-003 |
| TD-014 | Resource | MSAL client cached per connection forever; OBO cache unbounded | `MsalClientApplicationFactory.cs` | Medium | | AGW-AUTH-008, AGW-AUTH-009 |
| TD-015 | Incomplete | Every tool version is `1.0.0`, so version binding detects nothing | `ToolDefinition.Version` | Medium | | AGW-TOOL-002 |
| TD-016 | Missing tests | No log-capture test proving secrets never reach logs; no test for SSRF host allowlist with redirects/IP literals | Test suite | Medium | ✓ | Add in M1 (THREAT_TEST_MATRIX TT rows) |
| TD-017 | Deployment | Container and Helm never executed in CI | `.github/workflows/ci.yml` | Medium | ✓ | AGW-OPS-001, AGW-OPS-002 |
| TD-018 | Documentation | Overlapping status sources: root `FEATURES.md`, `ROADMAP.md`, `QUALITY_SCORECARD.md`, `POLICY_ENGINE.md`, `THREAT_MODEL.md`, `docs/architecture/FEATURE_INVENTORY.md` and the new `docs/` files | Repository root | Medium | | AGW-OSS-004 |
| TD-019 | Documentation | Root `THREAT_MODEL.md` and `docs/research/THREAT_MODEL.md` do not link to [docs/security/THREAT_MODEL.md](../security/THREAT_MODEL.md) | Files | Low | | AGW-OSS-004 |
| TD-020 | Maintainability | Many verify scripts with regex checks over docs | `scripts/verify-*.mjs` | Low | | AGW-OSS-005 |
| TD-021 | UI | 3,169-line global stylesheet with literal colours | `apps/admin-console/src/styles.css` | Medium | | AGW-UX-001 |
| TD-022 | Accessibility | No forced-colours support | CSS | High | ✓ | AGW-UX-002 |
| TD-023 | UI | Navigation rail background stops on long pages | Screenshots 02, 05, 07 | Low | | AGW-UX-004 |
| TD-024 | UI | Raw tables, no sorting/sizing/grid keyboard model | 10 `<table>` | Medium | | AGW-UX-003 |
| TD-025 | UI | Large page components (Policies 881 lines, Agents 809) | `src/pages` | Low | | Split during AGW-ADM-002, AGW-AGT-010 |
| TD-026 | Security | Admin credential in `sessionStorage` | `api.ts:8-17` (SR-15) | Medium | ✓ | AGW-AUTH-017 |
| TD-027 | Configuration | `DeploymentMode` is display-only apart from one bootstrap check | `GatewaySettings.cs` | Medium | | AGW-FND-004 |
| TD-028 | Security | Missing Origin validation on `/mcp` | `Program.cs` (SR-07) | Medium | ✓ | AGW-MCP-002 |
| TD-029 | Security | No pending-approval cap | `ApprovalService.cs:115` (SR-09) | Medium | ✓ | AGW-APR-003 |
| TD-030 | Security | NetworkPolicy without egress rules | Helm template (SR-14) | Low | | AGW-OPS-008 |
| TD-031 | Reliability | Rate limits and Mode A refresh lock are process-local | `InMemoryRateLimiter.cs`, `DelegatedSessionRefreshLock.cs` | Low now; High with replicas | | AGW-OPS-004 |
| TD-032 | Misleading UI | Static "Live unvalidated" badges and union-of-permissions "exposure" shown as if effective | Tools, Security pages | Medium | | AGW-ADM-005 |
| TD-033 | Process | No issue or pull-request templates | `.github/` | Low | | AGW-OSS-003 |
| TD-034 | Error handling | Graph inner error codes dropped; WWW-Authenticate is bare `Bearer` | Graph provider; handler line 404 | Medium | | AGW-GRAPH-010, AGW-AUTH-003 |

## Summary

| Severity | Count | Release blockers |
|---|---:|---:|
| Critical | 0 | 0 |
| High | 4 | 4 |
| Medium | 20 | 6 |
| Low | 10 | 0 |

No Critical item was found: nothing in source lets an unauthenticated caller reach Microsoft 365
data. The High items matter as soon as more than one person or tenant uses the gateway.
