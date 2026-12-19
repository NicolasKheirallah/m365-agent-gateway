# Quick wins

**Date:** 2026-12-19. Items sized XS or S with a priority score of at least 60, generated from
[FEATURE_INVENTORY.md](../product/FEATURE_INVENTORY.md). Several close findings from
[SECURITY_REVIEW.md](../security/SECURITY_REVIEW.md).

{{QUICK_TABLE}}

## Suggested first week

Order chosen so each change is independently reviewable and none needs a schema migration until
day 4.

| Day | Changes | Notes |
|---|---|---|
| 1 | AGW-APR-002 self-approval block; AGW-APR-003 pending caps | Two guard clauses in `ApprovalService.cs` plus tests |
| 2 | AGW-MCP-002 Origin validation; AGW-SEC-005 secret scanning; AGW-OSS-003 templates | Middleware for `/mcp`; workflow step |
| 3 | AGW-AGT-002 write `LastUsedAt` (throttled to once a minute); AGW-AGT-003 remove `EnhancedAudit` from UI and API | Avoid a DB write per request |
| 4 | AGW-AUTH-001 admin home tenant | New setting + handler check + signed-fixture tests |
| 5 | AGW-UX-004 shell rail; AGW-GRAPH-003 `client-request-id` | Screenshot refresh |

Not quick despite looking small: AGW-AUTH-002 (key ring protection needs a migration path for
existing keys) and AGW-SEC-001 (RBAC touches every endpoint and console page).
