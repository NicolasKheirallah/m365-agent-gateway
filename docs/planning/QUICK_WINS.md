# Quick wins

**Date:** 2026-12-19. Items sized XS or S with a priority score of at least 60, generated from
[FEATURE_INVENTORY.md](../product/FEATURE_INVENTORY.md). Several close findings from
[SECURITY_REVIEW.md](../security/SECURITY_REVIEW.md).

| ID | Change | MoSCoW | Size | Score | Why it pays off |
|---|---|---|---|---:|---|
| [AGW-AGT-009](../product/FEATURE_INVENTORY.md#agw-agt-009) | Emergency stop: freeze all agents or force read-only gateway-wide | Must | S | 80 | Incident response needs one action that halts every write (and optionally every call) and is audited. |
| [AGW-AUTH-001](../product/FEATURE_INVENTORY.md#agw-auth-001) | Pin administrator tokens to a home tenant; tenant-scope the admin plane | Must | S | 77 | If the gateway API app is multi-tenant, a customer tenant admin can assign themselves Gateway.Administrator and administer every tenant. Critical for any multi-tenant deployment. |
| [AGW-FND-001](../product/FEATURE_INVENTORY.md#agw-fnd-001) | Fail-fast production configuration validator | Must | S | 74 | Unsafe production settings (HTTP PublicBaseUrl, unprotected key ring, client secrets in plain config, bootstrap key on) are accepted silently today. |
| [AGW-POL-007](../product/FEATURE_INVENTORY.md#agw-pol-007) | Tool-level kill switch across all policies | Must | S | 72 | Needed when a tool or Graph API is found faulty. |
| [AGW-AUTH-005](../product/FEATURE_INVENTORY.md#agw-auth-005) | Agent key expiry, rotation reminders and optional source-network binding | Must | S | 71 | A static non-expiring bearer key unlocks application-permission connections (tenant-wide Sites.Read.All). Expiry limits the damage of a leaked key. |
| [AGW-APR-002](../product/FEATURE_INVENTORY.md#agw-apr-002) | Block self-approval (approver must differ from requesting user) | Must | XS | 70 | An Entra admin who is also the OBO/Mode A user can approve their own agent’s write. |
| [AGW-APR-006](../product/FEATURE_INVENTORY.md#agw-apr-006) | Rich approval preview (rendered email, external-recipient warning, diff) | Should | S | 70 | Reviewers approve what they understand; raw JSON hides external recipients. |
| [AGW-TMO-003](../product/FEATURE_INVENTORY.md#agw-tmo-003) | Create mail draft (reversible alternative to send) | Should | S | 70 | A draft lets the user review in Outlook; safer default for most agent mail tasks. |
| [AGW-AUTH-007](../product/FEATURE_INVENTORY.md#agw-auth-007) | Mode A: per-agent allowed users/groups and assignment-required check | Must | S | 69 | Before per-agent lists, any user who can consent in the tenant could mint a session for any Mode A agent whose ID they know. Per-agent user lists are enforced; the opt-in requirement refuses agents with no list. Group assignment needs a product decision and a live tenant. |
| [AGW-TOOL-004](../product/FEATURE_INVENTORY.md#agw-tool-004) | Mark Microsoft 365 content in tool output as untrusted | Should | S | 68 | Subjects and file names are attacker-controlled text that agents read as context. |
| [AGW-APR-003](../product/FEATURE_INVENTORY.md#agw-apr-003) | Cap pending approvals per agent and per user | Must | XS | 67 | An agent can fill the queue with near-identical requests (approval fatigue). |
| [AGW-FND-004](../product/FEATURE_INVENTORY.md#agw-fnd-004) | Enforced deployment profiles (LocalDeveloper, SelfHosted, Enterprise) | Should | S | 67 | Profiles make safe defaults explicit instead of scattered environment checks. |
| [AGW-SEC-002](../product/FEATURE_INVENTORY.md#agw-sec-002) | Bootstrap key retirement once an Entra admin exists | Must | S | 66 | A shared static admin key is the most valuable secret in the system. |
| [AGW-APR-009](../product/FEATURE_INVENTORY.md#agw-apr-009) | Indeterminate-write reconciliation workflow | Should | S | 65 | Operators need a place to close the loop on uncertain writes. |
| [AGW-AGT-005](../product/FEATURE_INVENTORY.md#agw-agt-005) | Agent quotas (daily and monthly call budgets) | Should | S | 64 | Per-minute limits do not stop slow, sustained exfiltration. |
| [AGW-AGT-007](../product/FEATURE_INVENTORY.md#agw-agt-007) | Per-client configuration export (Claude Code, Codex, OpenCode, stdio bridge) | Should | S | 63 | Most onboarding friction is copying the right snippet with the right env variable name. |
| [AGW-GRAPH-006](../product/FEATURE_INVENTORY.md#agw-graph-006) | People and user lookup tool (User.ReadBasic.All / People.Read) | Should | S | 62 | Agents need recipient resolution before drafting mail or meetings. |
| [AGW-OPS-001](../product/FEATURE_INVENTORY.md#agw-ops-001) | Container build and smoke test executed in CI | Must | S | 62 | Deployment assets that were never executed should not be offered to users. |
| [AGW-POL-009](../product/FEATURE_INVENTORY.md#agw-pol-009) | Decision explanations (matched rule, unmet conditions) | Should | S | 62 | Shortens policy troubleshooting. |
| [AGW-SEC-010](../product/FEATURE_INVENTORY.md#agw-sec-010) | Prompt-injection test corpus for tool outputs | Should | S | 62 | Demonstrates the gateway’s claims about agent-facing data. |
| [AGW-AGT-010](../product/FEATURE_INVENTORY.md#agw-agt-010) | Agent detail page with activity, sessions and effective tools | Should | S | 61 | Investigation currently spans three pages. |
| [AGW-AUTH-009](../product/FEATURE_INVENTORY.md#agw-auth-009) | Credential hot reload (secret/cert rotation without restart) | Should | S | 61 | Credential rotation currently requires a restart, which discourages rotation. |
| [AGW-FND-009](../product/FEATURE_INVENTORY.md#agw-fnd-009) | Published, stable error-code catalogue | Should | S | 61 | Agents and operators need machine-stable codes with documented remediation. |
| [AGW-POL-006](../product/FEATURE_INVENTORY.md#agw-pol-006) | Policy version diff view | Should | S | 61 | Reviewers cannot see what changed. |
| [AGW-AUTH-019](../product/FEATURE_INVENTORY.md#agw-auth-019) | Guest (B2B) and multi-tenant identity rules documented and tested | Should | S | 60 | Guest tokens carry the resource tenant tid and a different oid; behaviour must be explicit. |


## Suggested first week

Order chosen so each change is independently reviewable and none needs a schema migration until
day 4.

| Day | Changes | Notes |
|---|---|---|
| 1 | AGW-APR-002 self-approval block; AGW-APR-003 pending caps | Two guard clauses in `ApprovalService.cs` plus tests |
| 2 | AGW-MCP-002 Origin validation; AGW-SEC-005 secret scanning; AGW-OSS-003 templates | Middleware for `/mcp`; workflow step |
| 3 | AGW-AGT-002 write `LastUsedAt` (throttled to once a minute) | Avoid a DB write per request |
| 4 | AGW-AUTH-001 admin home tenant | New setting + handler check + signed-fixture tests |
| 5 | AGW-UX-004 shell rail; AGW-GRAPH-003 `client-request-id` | Screenshot refresh |

Not quick despite looking small: AGW-AUTH-002 (key ring protection needs a migration path for
existing keys) and AGW-SEC-001 (RBAC touches every endpoint and console page).
