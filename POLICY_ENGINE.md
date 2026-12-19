# Policy engine and human approvals

The gateway authorizes every tool call from persisted state. Policy evaluation is **deny-by-default**:
a call is allowed only when the tool is assigned, structural bounds match, and an explicit allow
rule matches without a denying rule. There are no client-supplied identity or policy inputs. This
document covers the policy document, ordering, the two evaluation engines, and how policy interacts
with approvals and rate limiting.

## Structural invariants (non-waivable)

Before policy evaluation, `ToolExecutionPipeline` resolves the active agent, connection, and active
policy and enforces:

- the agent is active and its key/principal matches the connection's explicit authentication mode;
- the tool exists in the reviewed catalog and input matches its strict JSON schema;
- the tool is assigned to the agent (`agent.allowedTools`);
- the agent's tenant list contains the connection tenant and the policy's `allowedTenants`
  contains that tenant;
- the tool supports the connection's authentication mode and has a permission contract for it;
- the policy's `allowedAuthModes` contains that mode.

An allow rule cannot override these checks. `PolicyEngine` resolves the configured engine name;
an unknown engine name denies (`policy_engine_not_configured`), not falls back.

## Policy document

Strict JSON, `schemaVersion: 1`:

```json
{
  "schemaVersion": 1,
  "description": "Finance read-only",
  "allowedTools": ["m365_user_profile", "m365_search_files"],
  "deniedTools": [],
  "allowedTenants": ["11111111-1111-1111-1111-111111111111"],
  "allowedAuthModes": ["mockDelegated"],
  "rules": [
    {
      "id": "allow-assigned-reads",
      "effect": "allow",
      "tools": ["*"],
      "operations": ["read"],
      "authModes": [],
      "riskLevels": ["low", "medium"],
      "dataSensitivities": ["public", "internal", "confidential"],
      "tenants": [],
      "users": [],
      "resourcePrefixes": [],
      "timeWindowsUtc": [{ "start": "08:00", "end": "18:00" }]
    }
  ],
  "rateLimits": { "read": 60, "search": 30, "write": 5 },
  "approvalTtlMinutes": 15
}
```

Fields and semantics:

- **allowedTools / deniedTools**: exact tool name, `*` (all), or trailing wildcard prefix (`m365_*`).
  Other wildcard placements are invalid. Denied patterns override allowed patterns.
- **allowedTenants**: explicit tenant IDs; `*` or blank entries are invalid. An agent can only be
  bound to one connection tenant and policy evaluation requires it to be allowed here.
- **allowedAuthModes**: one or more of `mockDelegated`, `onBehalfOf`, `application`, `delegated`,
  `workIqDelegated`; no mode means no access. Only mock, onBehalfOf and application can execute in this
  slice.
- **rules**: ordered list. Each rule can constrain `tools` (required, non-empty), `operations`
  (`read`/`write`), `authModes`, `riskLevels`, `dataSensitivities`, `tenants`, `users`,
  `resourcePrefixes` (non-empty prefix match against the tool's designated resource argument), and
  `timeWindowsUtc` (`start`/`end` `HH:mm` in UTC; start must precede end, no overnight wrap; empty
  list means no time restriction). Empty optional lists mean "no constraint".
- **effect**: `allow` or `deny`. Evaluation denies on the first matching `deny` rule; otherwise
  allows on the first matching `allow` rule. No matching allow rule denies
  (`no_matching_allow_rule`). An explicitly denied tool or out-of-bound attribute yields stable
  reason codes before rules.
- **rateLimits**: integer limits per category (`read`, `search`, `write`) per agent per minute.
  The policy's rate category for each tool must be present; missing rate limit denies fail-closed.
  A limit of 0 or negative is invalid. Limits are enforced by a process-local fixed-window limiter.
- **approvalTtlMinutes**: approval validity window (validated range). Writes always require
  approval regardless of rule effect; a rule allowing a write still requires human approval.

`PolicyJson.Deserialize` is strict (unknown fields and enum values rejected).
`PolicyValidator.Validate` rejects invalid wildcard use, missing categories, unknown tools,
duplicate rule IDs, invalid TTL/time windows, blank tenants, and empty allowed auth modes; it emits
warnings for things such as an allow rule shadowed by a later/earlier deny rule. Warnings do not
block saving but are shown in console/API.

## Decision contract

`IPolicyEngine.EvaluateAsync` returns:

```json
{
  "outcome": "allow | deny",
  "reasonCode": "allowed | denied_by_rule | no_matching_allow_rule | ...",
  "matchedRuleId": "allow-assigned-reads | null",
  "engine": "builtin | opa"
}
```

`IPolicyEngine.Name` is `builtin` or `opa`. `CheckHealthAsync` is used by readiness/diagnostics.

## Built-in evaluator

`BuiltInPolicyEvaluator` is the in-process reference. It implements structural ordering and rule
matching in C#. It is the default (`Gateway:Policy:Engine = BuiltIn`).

## OPA/Rego decision point

`OpaPolicyEvaluator` POSTs JSON to:

```
POST {OpaBaseUrl}/v1/data/{OpaDecisionPath}
{"input": { ...PolicyEvaluationInput... }}
```

Default: `http://127.0.0.1:8181/v1/data/m365/gateway/decision`, timeout 1500 ms, path
`m365/gateway/decision`. The Rego package `m365.gateway` in
[policies/rego/gateway.rego](policies/rego/gateway.rego) returns
`{"outcome":"allow|deny","reason_code":"...","matched_rule_id":"..."}`. Only an explicit
`outcome: "allow"` with a valid shape is allowed. HTTP errors, network failures, timeouts (the
inner timeout, not caller cancellation), malformed JSON, missing result, or unknown outcome produce
a deny decision (`opa_unavailable`, `opa_timeout`, `opa_invalid_response`) and are recorded.

OPA native tests (`policies/rego/gateway_test.rego`, 16 tests) and a shared C# case table (27
scenarios covering structural bounds, rule ordering, risk/sensitivity/operation/auth/user/tenant/
resource/time-window, wildcard patterns, missing rate limits, shadowing) are exercised against the
built-in evaluator and a real OPA process. Configure OPA with `Gateway:Policy:Engine=Opa`; see
[scripts/verify-policies.mjs](scripts/verify-policies.mjs) and [DEVELOPMENT.md](DEVELOPMENT.md).

## Rate limiting

After policy allow, the pipeline consumes a token from `InMemoryRateLimiter` keyed by agent +
category + fixed one-minute window based on the gateway clock. Denied responses include
`retryAfterSeconds` derived from remaining window time. This is a per-process limiter; it is not a
distributed quota and restarts reset windows. In the alpha, rejected/approval-pending attempts
consume a token for that minute; retry in the next window after `retryAfterSeconds`.

## Approval workflow

1. Writes (and any tool marked `requiresApproval`) compute canonical JSON arguments (object keys
   sorted recursively, arrays order-preserved, original string/number representation preserved) and
   a SHA-256 hash.
2. `ApprovalService` looks up an approved request for the exact binding: agent, policy ID +
   version, connection, tenant, user object ID, client app ID, auth mode, tool + version, argument
   hash. If none, it reuses an unexpired pending request with that binding or creates one with
   `ExpiresAt = now + policy.approvalTtlMinutes`, encrypting exact arguments with Data Protection
   (purpose `approval-arguments-v1`). The response envelope returns the approval ID/expiry; no
   token is acquired and no provider call occurs.
3. An administrator approves/rejects with optional comment. Conditional updates prevent deciding an
   expired/already decided/consumed request. Comments and actor admin ID are recorded; approval
   arguments are never included in audit metadata.
4. On retry, the pipeline re-resolves agent/policy/identity, re-evaluates policy, rechecks the
   binding, acquires the token, and verifies effective permissions. Immediately before provider
   invocation it atomically changes `Approved → Consumed` only if still approved and unexpired,
   and supersedes sibling pending/approved requests for that binding. Consumption fails closed if
   the condition is not met.
5. Expiry is enforced in decide/consume queries and by `ApprovalExpiryWorker`, which marks overdue
   pending requests `Expired` every 30 seconds and writes `approval.expired` audit events.
6. Final approval status is `Completed` on success, `Failed` on clean provider failure, or
   `Indeterminate` when a write may have taken effect. A retry requires a new human decision.

## Simulation and versioning

- `POST /api/admin/policies/simulate` evaluates schema + active persisted policy for an assigned
  agent/tool/arguments. It returns the outcome/reason/rule/approval requirement and never acquires
  tokens, creates approvals, executes providers, or writes audit events. Unsaved editor text is not
  simulated; save a version first.
- Updates require `expectedVersion`; a mismatch returns `409` and the UI refreshes. Every update
  stores an immutable revision snapshot with change note and actor; history is returned newest
  first. Policy version changes invalidate prior approval bindings by design.

## Explicit limits

- Only the reviewed structured JSON policy language is supported through the admin API. No
  arbitrary Rego uploaded by admins, OPA bundles/data documents, or external data fetching.
- OPA connectivity is an optional local/self-hosted decision point with fail-closed behavior; no
  policy distribution/control plane is included.
- The in-memory rate limiter is not durable or cluster-wide.
- Policy simulation uses saved state and single-call decisions; it does not prove multi-call or
  concurrency behavior.
