# Policy engine: current state and policy v2

**Date:** 2026-12-19.

## Current state (verified)

| Aspect | Today | Evidence |
|---|---|---|
| Model | `PolicyDocument` schema v1: `allowedTools`, `deniedTools`, `allowedTenants`, `allowedAuthModes`, `rules[]`, `rateLimits`, `approvalTtlMinutes`; unknown members rejected | `src/M365Gateway.Core/Policy/PolicyModels.cs` |
| Rule conditions | tools (exact or trailing `*`), operations, auth modes, risk, sensitivity, tenants, users (object IDs), resource prefixes, UTC time windows | `PolicyRule` |
| Outcomes | Allow / Deny. `RequireApproval` exists in the enum but nothing returns it | `PolicyOutcome` |
| Engines | Built-in evaluator (reference) and OPA via HTTP (`policies/rego/`), parity tests, fail closed on OPA error | `BuiltInPolicyEvaluator.cs`, `OpaPolicyEvaluator.cs` |
| Assignment | One policy per agent | `AgentEntity.PolicyId` |
| Versioning | Every save creates an immutable revision; approvals bind the version | `PolicyEngine.cs`, ADR 0004 |
| Simulation | Admin API simulates a call against a policy | `PolicySimulationService.cs` |
| Editing | Raw JSON textarea + templates in the console | `PoliciesPage.tsx`, `policyTemplates.ts` |
| Invariants outside policy | Writes always need approval; app mode cannot call `/me` tools; agent allowlists still apply | Pipeline stage 4 |

### Strengths to keep

- Deny by default, with structural rules that no policy can relax.
- Context built only from server data (`PolicyEvaluationContext` doc comment).
- Immutable revisions bound into approvals.
- OPA as an **optional** decision point with the built-in engine as the reference.

### Weaknesses

1. Policy cannot require approval (AGW-POL-003).
2. No argument constraints beyond one resource prefix (AGW-TOOL-003).
3. Users only by object ID; no Entra groups (AGW-POL-008).
4. No saved test cases, so a change can silently widen access (AGW-POL-005, AGW-INNO-002).
5. No emergency switch independent of policy (AGW-POL-007, AGW-AGT-009).
6. Any administrator can change any policy alone (AGW-POL-004, AGW-SEC-001).
7. Keeping OPA in parity doubles the cost of every new condition (DEC-006).
8. Policy JSON is parsed on every call (AGW-POL-010).

## Policy v2 (proposed schema version 2)

Backwards compatible: v1 documents load unchanged; v2 adds fields.

```jsonc
{
  "schemaVersion": 2,
  "description": "Finance assistants: read broadly, send only inside contoso.com",
  "allowedTools": ["m365_*"],
  "deniedTools": ["m365_post_teams_message"],
  "rules": [
    {
      "id": "mail-internal-only",
      "effect": "allow",
      "tools": ["m365_send_email", "m365_create_draft"],
      "groups": ["7f1c…-finance-staff"],                    // AGW-POL-008
      "constraints": {                                      // AGW-TOOL-003
        "recipients": { "domains": ["contoso.com"], "max": 10 }
      },
      "approval": { "mode": "requester", "ttlMinutes": 10 } // AGW-POL-003, AGW-APR-005
    },
    {
      "id": "large-search-needs-review",
      "effect": "requireApproval",                          // AGW-POL-003
      "tools": ["m365_search_files"],
      "constraints": { "top": { "max": 25 } },
      "approval": { "mode": "approver" }
    }
  ],
  "rateLimits": { "write": 10, "read": 120 },
  "concurrency": { "perAgent": 4 },                         // AGW-PERF-004
  "tests": [                                                // AGW-POL-005
    { "name": "external recipient denied",
      "call": { "tool": "m365_send_email", "args": { "to": ["x@fabrikam.com"] }, "groups": ["7f1c…"] },
      "expect": "deny" }
  ]
}
```

### Semantics

| Concept | Rule |
|---|---|
| Effects | `deny` > `requireApproval` > `allow`. Any matching deny wins; otherwise the strictest matching effect wins |
| Approval | Tool `RequiresApproval` and write operations **always** need approval (structural); policy can add approval, never remove it. `approval.mode`: `approver` (default) or `requester` (requesting user confirms in a gateway page, allowed only for delegated mode and low-risk writes such as drafts) |
| Constraints | Only arguments a tool declares in `Constraints[]` can be constrained; an unknown constraint name is a validation error. Constraint types: `domains`/`max` for email lists, `allow` list for resource IDs, `max` for numbers, `maxDays` for date spans |
| Groups | Read from the user token’s `groups` claim (Mode B) or captured at Mode A sign-in. **Overage** (`_claim_names`) fails closed with `groups_overage`; resolving overage through Graph is a later option needing `GroupMember.Read.All` (verify least privilege) |
| Tests | Run on save; a failing test blocks the save. Also runnable from CLI/CI (AGW-DX-003) |
| Explanations | Every decision returns matched rule, effect and the first unmet condition (AGW-POL-009) |

### Change control

- Policy edits require `Gateway.Administrator`; publish of a revision that widens access
  (detected by impact analysis, AGW-INNO-002) optionally needs a second administrator (AGW-POL-004).
- Each revision stores author, diff and test results; diffs are shown in Policy Studio (AGW-POL-006).

### Emergency controls (outside policy)

| Control | Scope | Effect | ID |
|---|---|---|---|
| Gateway freeze | All agents | Every call returns `gateway_frozen` | AGW-AGT-009 |
| Read-only mode | All agents | Writes return `gateway_read_only` | AGW-AGT-009 |
| Tool kill switch | One tool | Hidden from `tools/list`, calls denied | AGW-POL-007 |
| Agent disable / revoke | One agent | Existing | Shipped |

Stored in one settings row, cached with version invalidation, checked before policy, audited.

## OPA position

Keep OPA as an optional external decision point, but stop requiring feature parity for every v2
condition. Proposed rule (DEC-006): the built-in engine is authoritative for v2 features;
OPA receives the same input and may **only further restrict** (an OPA `deny` turns an allow into a
deny; an OPA allow cannot overturn a built-in deny). Arbitrary admin-authored Rego in the console is
out of scope (AGW-WONT-008).

## Performance

Parse once per revision and cache (AGW-POL-010). The evaluation itself is microseconds; OPA adds a
network hop and should be measured in AGW-PERF-001 before any optimisation.

## Tests required

- Property test: for random v2 documents, adding a `deny` rule never increases the allowed set.
- Approval cannot be removed by any document (existing invariant, extend to v2).
- Group overage fails closed.
- Constraint on an undeclared argument fails validation.
- Saved tests block publish when failing.
