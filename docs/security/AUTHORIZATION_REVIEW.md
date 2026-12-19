# Authorization review

**Date:** 2026-12-19 · **Baseline:** `aa1a6dc`. Policy language design is in
[POLICY_ENGINE.md](../architecture/POLICY_ENGINE.md); identity concepts in
[IDENTITY_MODEL.md](../architecture/IDENTITY_MODEL.md).

## The authorization stack as implemented

A tool call passes eight gates. Each is evaluated in order and fails closed.

| # | Gate | Code | Decides | Can policy override? |
|---|---|---|---|---|
| 1 | Ingress authentication and role | `GatewayAuthenticationHandler.cs`; `Program.cs` `AgentOnly` | Is this a known agent credential? | No |
| 2 | Credential ↔ connection-mode binding | `ToolExecutionPipeline.cs` stage 2, `PrincipalMatchesConnection` | Does the credential kind match the connection’s identity mode, agent, tenant and client? | No |
| 3 | Tool contract and schema | stage 3, `SchemaValidation.cs` | Known tool, valid arguments, no extra fields | No |
| 4 | Structural invariants | `StructuralDenial` | Tool assigned to agent, tenant allowed for agent, mode supported by tool and allowed by policy, permission contract exists | No |
| 5 | Policy decision | `BuiltInPolicyEvaluator.cs` / `OpaPolicyEvaluator.cs` | Deny-by-default rules | It *is* the policy |
| 6 | Rate limit | `InMemoryRateLimiter.cs` | Per agent and category per minute | Limits come from policy |
| 7 | Human approval | `ApprovalService.cs` | Every write and every `RequiresApproval` tool | No (cannot be waived) |
| 8 | Effective Microsoft permission check | stage 8 | Token scopes/roles cover the tool’s declared permissions | No |
| 9 | Microsoft enforcement | Graph | The user or app actually has access to the resource | Outside the gateway |

**Verdict:** the data plane is layered correctly. The gateway narrows what an identity may do and
never widens it: gates 2, 4, 7 and 8 cannot be relaxed by any policy, and gate 9 always remains.
This is the right design: the gateway does not duplicate Microsoft’s permission enforcement, it adds
an agent-specific restriction on top.

## Answers to the review questions

| Question | Answer | Evidence |
|---|---|---|
| Can an agent bypass authorization? | **Not on the data plane**, provided it does not hold an admin credential. Every MCP call goes through `ToolExecutionPipeline`; no raw Graph tool exists. In Mode A an agent’s *policy* can be chosen by the user (SR-04). | `McpGatewayEndpoint.CallToolAsync`; `DelegatedOAuthEndpoints.cs` |
| Are delegated and application permissions separated? | **Yes.** Each tool declares separate delegated and application permission lists; `RequiredPermissionsFor(mode)` selects one; application mode rejects user tokens and delegated modes reject agent keys. | `ToolCatalog.cs`; `OboAndApplicationModeTests.cs` |
| Can one tenant access another tenant’s data? | **Data plane: no** (agent → connection → tenant binding checked at ingress and in the pipeline; token tenant must match). **Admin plane: yes**, via SR-01. | `GatewayAuthenticationHandler.cs:231-254` |
| Can approvals be replayed? | **No.** Conditional `Approved → Consumed` update, sibling supersede, binding includes policy and tool versions. | `ApprovalService.TryConsumeAsync`; `McpProtocolTests` |
| Are tools appropriately restricted? | **Reads: yes. Writes: only by a human.** No argument constraints exist (SR-05); approval is per tool, not per policy (`RequireApproval` outcome unused). | `PolicyModels.cs:18`; `ToolExecutionPipeline.cs:463` |
| Are we duplicating Microsoft controls? | **Mostly no.** The effective-permission check (gate 8) duplicates Graph’s own 403, but deliberately: it turns a consent gap into a clear pre-call error and keeps unconsented calls out of Graph logs. Keep it. | stage 8 |

## Administrative plane

The admin plane is where the authorization model is weakest.

### Current

| Endpoint group | Required today |
|---|---|
| All of `/api/admin/*` | `Administrator` role (bootstrap key or Entra admin token from any allowed tenant) |
| `/oauth/delegated/authorize` | Anonymous (rate limited per IP) |
| `/oauth/delegated/callback` | Anonymous, one-time state |
| `/mcp` | `Agent` role |
| `/health/*` | Anonymous |

### Proposed role model (AGW-SEC-001)

| Capability | Administrator | Approver | Auditor | Operator |
|---|:-:|:-:|:-:|:-:|
| Create/update agents, connections, policies | ✓ | | | |
| Rotate/revoke agent keys | ✓ | | | ✓ (revoke only) |
| Revoke delegated sessions | ✓ | | | ✓ |
| Emergency stop (AGW-AGT-009) | ✓ | | | ✓ |
| View pending approvals with decrypted arguments | ✓ | ✓ | | |
| Approve / reject | | ✓ | | |
| View audit, export, verify chain | ✓ | | ✓ | ✓ |
| View security findings and diagnostics | ✓ | | ✓ | ✓ |
| Read policies | ✓ | ✓ | ✓ | ✓ |

Rules:

1. **Administrators do not approve by default.** A deployment may grant both roles to one person,
   but self-approval (approver `oid` = requester `oid`) is always refused outside Development
   (AGW-APR-002).
2. **Tenant scope** (AGW-AUTH-001): admin tokens are accepted only from the home tenant; an optional
   mapping limits an admin group to specific connection tenants, enforced as a filter in every
   query; a UI-only filter is insufficient.
3. **Bootstrap key = Administrator only**, disabled automatically after the first Entra
   administrator signs in when `Admin:RetireBootstrapAfterEntraAdmin=true` (default in the
   Enterprise profile).
4. **Policy changes** that widen access (new allowed tool, new tenant, removed deny rule) require a
   second Administrator’s approval when `Policy:RequireReview=true` (AGW-POL-004).

## Agent-level authorization gaps

| Gap | Effect | Feature |
|---|---|---|
| No per-agent user/group assignment in Mode A | Users pick agents | AGW-AUTH-007 |
| No argument constraints | Writes are only human-gated | AGW-TOOL-003 |
| No policy-driven approval | Sensitive reads cannot be gated | AGW-POL-003 |
| No group targeting | Per-user lists do not scale | AGW-POL-008 |
| No quotas beyond per-minute | Slow exfiltration not bounded | AGW-AGT-005 |
| No kill switch | Incident response is manual | AGW-AGT-009, AGW-POL-007 |
| Agent bound to exactly one connection | Multi-tenant agents need duplicates | Accepted (simpler, safer); see DEC-007 in [DECISION_LOG.md](../planning/DECISION_LOG.md) |

## Things to keep exactly as they are

- No fallback between identity modes.
- Structural invariants evaluated before policy.
- Approval mandatory for every write regardless of policy.
- Tokens never returned to agents.
- Policy engine errors deny.
