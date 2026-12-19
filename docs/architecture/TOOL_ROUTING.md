# Tool routing and execution

**Date:** 2026-12-19. Describes how a `tools/call` reaches Microsoft today, what is wrong with it,
and the target design. Weaknesses are numbered in [ARCHITECTURE_REVIEW.md](ARCHITECTURE_REVIEW.md);
feature IDs refer to [FEATURE_INVENTORY.md](../product/FEATURE_INVENTORY.md).

## Current path (verified in source)

`McpGatewayEndpoint` (official MCP .NET SDK, stateless) hands every call to
`ToolExecutionPipeline.ExecuteAsync` (`src/M365Gateway.Infrastructure/Tools/ToolExecutionPipeline.cs`).
The numbered comments in that file are the stages:

| # | Stage | Fails with | Notes |
|---|---|---|---|
| 1 | Principal and agent resolution | `unauthenticated`, `agent_disabled` | Agent from key, session or `azp` |
| 2 | Mode binding | `auth_mode_mismatch` | Credential kind must match connection mode; no fallback |
| 3 | Tool contract + JSON-schema validation | `unknown_tool`, `invalid_arguments` | Static catalogue (`ToolCatalog.cs`) |
| 4 | Structural invariants | `structural_denial` | Rules no policy can waive (writes need approval, app mode refuses `/me` tools) |
| 5 | Policy evaluation | `policy_denied`, `policy_unavailable` | Built-in or OPA, fail closed |
| 6 | Rate limit | `rate_limited` + retry-after | In-memory, per agent/category, per minute |
| 7 | Approval gate | `approval_required`, `approval_*` | Writes and `RequiresApproval` tools only |
| 8 | Token acquisition + effective-permission check | `consent_required`, `insufficient_permissions` | Delegated `scp` / app `roles` compared to tool contract |
| 9 | Atomic consume of approval | `approval_already_consumed` | Conditional update Approved → Consumed |
| 10 | Provider call with per-tool timeout | `provider_*`, `indeterminate` | No retries |
| 11 | Output validation + sanitisation + audit | `output_contract_violation` | Hash-chained audit append |

Routing itself is trivial: `ProviderRegistry` maps the connection’s provider kind (`mock` or
`graph`) to one `IMicrosoft365Provider`, and the provider switches on tool name. That simplicity is
a strength — there is no dynamic dispatch an attacker can influence — and should be kept.

## Problems

| Ref | Problem | Evidence | Fix (ID) |
|---|---|---|---|
| R1 | Approval is decided only by the tool flag; policy cannot require approval for a read or for a user | `PolicyOutcome.RequireApproval` defined in `PolicyModels.cs` but never produced; stage 7 checks `tool.RequiresApproval`/operation only | AGW-POL-003 |
| R2 | No argument constraints: an allowed `send_email` may go to any recipient | Policy has `ResourcePrefixes` only (one resource field per tool) | AGW-TOOL-003 |
| R3 | Retries: none, and 429 `Retry-After` is discarded | `GraphMicrosoft365Provider.cs:389` | AGW-GRAPH-002 |
| R4 | One deadline per stage, not per request; token + OPA + Graph can exceed the client timeout | Separate timeouts | AGW-FND-010 |
| R5 | Every tool version is `1.0.0`, so approval binding to "tool version" cannot detect contract changes | `ToolDefinition.Version` default | AGW-TOOL-002 |
| R6 | Search tool is OneDrive-only though described as file search | `/me/drive/root/search` at `GraphMicrosoft365Provider.cs:151` | AGW-GRAPH-004 |
| R7 | No pagination beyond `top ≤ 25` | No `@odata.nextLink` handling | AGW-TOOL-006 |
| R8 | Provider output reaches the model as trusted text | Sanitiser removes secrets and markup, not instructions | AGW-TOOL-004 |
| R9 | No per-agent concurrency cap; a single agent can hold many Graph calls | Limiter counts per minute only | AGW-PERF-004 |
| R10 | Sovereign-cloud hosts are allowed but token scope prefix is hard-coded to the public cloud | `MsalConnectionTokenService.cs:45`, `DelegatedOAuthClient.cs:94` | AGW-AUTH-011 |

## Target pipeline

The stage order stays. Three stages change and one is added:

```mermaid
flowchart LR
  A[1 Authenticate] --> B[2 Mode binding]
  B --> C[3 Schema]
  C --> D[4 Structural]
  D --> K{{Kill switch\nAGW-AGT-009 / POL-007}}
  K --> E[5 Policy v2\nallow · deny · requireApproval\n+ constraints]
  E --> F[6 Rate + concurrency\nAGW-PERF-004]
  F --> G[7 Approval\npolicy- or tool-driven]
  G --> H[8 Token + permission]
  H --> I[9 Consume]
  I --> J[10 Provider\nRetry-After, read-only retry,\nrequest budget]
  J --> L[11 Output: validate,\nsanitise, mark untrusted, audit]
```

1. **Kill switch** before policy (AGW-AGT-009, AGW-POL-007): a single cached flag set; when active,
   all calls or all writes return `gateway_frozen`. Checked first so a broken policy cannot block it.
2. **Policy v2** returns `requireApproval` and evaluates **constraints** declared by tools (see
   [POLICY_ENGINE.md](POLICY_ENGINE.md)).
3. **Provider** gets a request budget (`CancellationToken` linked to a deadline from stage 1), reads
   retry at most twice with jitter honouring `Retry-After` up to the remaining budget; writes never
   retry and keep the indeterminate path.
4. **Output** wraps Microsoft 365 text fields in a `untrustedContent` envelope element and adds
   `"_provenance": {"source":"microsoft365","trusted":false}` (AGW-TOOL-004). This does not stop
   prompt injection; it lets well-behaved clients render it as data, and it is documented as such.

## Tool contract additions

Each `ToolDefinition` gains (all static, reviewed in code):

| Field | Purpose |
|---|---|
| `Version` (semver, bumped by a test that hashes schema + permissions) | Approval binding, client caching (AGW-TOOL-002) |
| `Constraints[]` — e.g. `recipients: emailList`, `site_id: resourceId`, `range: dateSpan` | Names the arguments policy can constrain (AGW-TOOL-003) |
| `Pagination: cursor` | Opaque, signed cursor wrapping `nextLink` (AGW-TOOL-006) |
| `Deprecated`, `SunsetAfter` | Lifecycle (AGW-TOOL-007) |
| `UntrustedFields[]` | Output fields wrapped as untrusted (AGW-TOOL-004) |

## Adding providers

Work IQ (AGW-WIQ-001) is the first provider that is itself an MCP server. It must be routed as a
**fixed, reviewed set of gateway tools** whose upstream call is an MCP `tools/call` to Work IQ with a
delegated token — never by forwarding Work IQ’s own `tools/list` to the agent (AGW-WIQ-003,
AGW-WONT-002). The provider contract (`IMicrosoft365Provider`) should be split into one interface
per provider with a shared result envelope before Work IQ lands; a public provider SDK
(AGW-TOOL-009) waits until two in-tree providers prove the interface.
