# ADR 0016: Scoped Entra operator role for agent state actions

**Status:** Accepted for alpha; offline-verified on 2026-12-19. The operator role does not provide
create, update, revoke, key-rotation, policy, connection or approval access, and it is not live-verified against
an Entra app-role assignment.

## Context

Disabling and enabling an agent are routine incident actions. Under
[ADR 0014](0014-scoped-approver-and-auditor-roles.md) they still required full administrator access,
so an incident responder also held policy and connection write access. This ADR extends the scoped
role model to agent state, using the same token-validation, tenant-pinning and priority rules.

## Decision

1. Add the fixed exact Entra app role `Gateway.Operator`. It has no configurable name. Like the other
   scoped roles it is subject to `Gateway:Entra:AdminTenantIds` pinning, and
   `Gateway:Admin:AdministratorRole` may not equal it (startup failure).
2. An operator may list agents, read one agent, and disable or enable an agent. Nothing else. Key
   rotation stays administrator-only because its response returns a usable agent credential, which
   would let an operator call `/mcp` as any agent. It cannot create, update or revoke agents, and it has no access to policies,
   connections, approvals, audit, security, settings, diagnostics or delegated sessions.
3. Priority is administrator, approver, auditor, operator. Operator is the lowest scoped role. A token
   holding Auditor or Approver together with Operator receives only the higher role. This fails
   closed: the combined token loses operator capability rather than gaining capability.
4. Agent disable and enable by an operator token are audited as `agent.disabled` and
   `agent.enabled` with `actorType=Operator` and the validated object ID as
   `actorId`. Administrator and bootstrap actions keep `actorType=Administrator`.
5. The `/api/admin` routes are grouped by policy. `OperatorOnly` (administrator or operator) covers the
   four agent-state routes. The route-matrix test enumerates every `/api/admin` endpoint from
   `EndpointDataSource`, evaluates each route's policies for every role, and compares the result with
   an explicit table. A new unmapped route, or a changed role set, fails the test.

## Consequences

- Responders can stop an agent without policy or connection write access.
- Re-keying a compromised agent needs an administrator; an operator can disable it meanwhile.
- An operator can re-enable an agent that an administrator disabled; only revoke is final.
- Multi-role tokens do not combine capabilities; operator is dominated by auditor and approver.
- Tenant pinning is enforced only when `AdminTenantIds` is configured, as for the other scoped roles.
  Unpinned deployments accept operator roles from any allowed tenant.
- No separation of duties is enforced by schema or startup.
