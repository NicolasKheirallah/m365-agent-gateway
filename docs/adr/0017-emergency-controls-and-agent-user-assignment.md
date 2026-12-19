# ADR 0017: Emergency controls, per-agent Mode A user assignment, and throttled agent use

**Status:** Accepted for alpha; offline-verified on 2026-12-19. Extends ADR 0015 with per-agent
assignment. Live Microsoft Graph and multi-replica behaviour are not verified here.

## Context

Operators need to stop agent activity without a deploy: freeze all calls, put the gateway in read-only
mode, or disable one tool. These switches must hold even when the policy engine (OPA) is down, and an
approved write must not run after a switch has been turned on. ADR 0015 added only global Mode A user
allowlists, so an agent cannot be limited to its own users. Agents also had no record of last use.

Key lifetime and source-network restriction already exist as global settings (ADR 0013), so they are not
repeated per agent.

## Decision

1. **Emergency controls (AGW-AGT-009, AGW-POL-007).** One `GatewayControlState` row holds `Frozen`,
   `ReadOnly`, `DisabledTools` (tool names, validated against the catalogue) and an optimistic `Version`.
   `GET /api/admin/controls` is available to Administrator and Auditor. `PUT` requires Administrator.
   Every field is required, so an omitted switch cannot lift a control. A version mismatch returns `409`. A no-op save writes nothing. A real change writes the row, the
   version and a `gateway.controls_changed` audit event in one transaction.
2. **Check order.** The pipeline checks the controls after identity, binding and structural checks and
   before policy evaluation. It checks them again after downstream token acquisition and before the
   approval is consumed (`TryConsumeAsync`), so a refused approved write keeps its approval. `tools/list`
   filters with the same snapshot. The checks do not depend on OPA.
3. **Fail closed.** A row with unreadable `DisabledTools` is treated as frozen. A failed read refuses the
   call with `gateway_controls_unavailable` and lists no tools.
4. **Cache.** Each process caches the snapshot. A local change invalidates it. Other replicas re-read after
   `MaxStaleness` (2 seconds), which bounds cross-replica lag.
5. **Per-agent Mode A assignment (AGW-AUTH-007).** `AllowedUserObjectIds` on the agent holds Entra user
   object IDs only (GUIDs; no group support). Sign-in and every use of an existing delegated session must
   pass both this list and the global `Gateway:DelegatedOAuth:AllowedUserObjectIds` list, when each is
   non-empty. Entra on-behalf-of (OBO) user tokens must pass the per-agent list too. A refusal uses
   reason `user_not_assigned`. An empty list keeps the current behaviour. An
   unreadable stored list denies. An update that omits the list keeps the stored list. An explicit empty
   list clears it.
6. **`LastUsedAt` (AGW-AGT-002).** A successful agent authentication (agent key, delegated session, or
   Entra OBO agent resolution) updates `Agents.LastUsedAt` with a conditional write, at most once per
   agent per 5 minutes. A failed write is logged with the exception type only and never fails the request.
7. **Schema.** One migration, `M1EmergencyControlsAndAgentCredentials`, adds the `GatewayControlState`
   table with a singleton check constraint and the `Agents.AllowedUserObjectIdsJson` column with a
   database default of `'[]'`. Existing agents therefore start with an empty, tenant-wide list.

## Consequences

- Emergency switches work when OPA is unavailable and do not depend on policy documents.
- A freeze committed during an approved write's token acquisition stops that write before it is consumed.
- Admin clients that do not know `allowedUserObjectIds` cannot clear an assignment by accident.
- Per-agent assignment narrows, and never widens, the global list.

## Limits

- Cross-replica propagation of a control change takes up to 2 seconds. A replica that cannot reach the
  database keeps its last snapshot only until the staleness window passes, then fails closed.
- Per-agent assignment applies to Mode A sessions and OBO tokens. Agents that authenticate with an API key
  (application-only and mock) present no user, so the list has no effect on them.
- The admin console does not yet edit controls or per-agent lists. It is outside this change.
- Lists are object IDs only. Group membership and Entra group overage are not supported.
- `LastUsedAt` is a coarse last-seen indicator, not a usage counter.
