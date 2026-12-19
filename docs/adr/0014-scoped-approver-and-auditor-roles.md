# ADR 0014: Scoped Entra approver and auditor roles

**Status:** Accepted for alpha; offline-verified on 2026-12-19. Optional role separation does not
provide mandatory dual control, tenant-scoped delegation or a dedicated UI.

## Context

The original gateway administrator role combined policy/configuration changes with approval
decisions and decrypted approval detail. That made least-privilege operation difficult: an auditor
who only needs audit metadata or an approver who only needs to decide a pending action had to hold
full administrator access. Adding an auditor view also risked accidentally exposing decrypted tool
arguments or approval decisions.

The admin console continues to use administrator credentials. Entra app roles are carried in the
validated token's `roles` claim and should map to explicit gateway capabilities, with fail-closed
defaults and no wildcard or prefix matching.

## Decision

1. Keep `Gateway.Administrator` as the full administrator role. Its configured alias
   (`Gateway:Admin:AdministratorRole`) is validated at startup and canonicalized to the internal
   administrator role. Blank, padded or case-insensitive reserved names (`Gateway.Agent`,
   `Gateway.Auditor`, `Gateway.Approver`) are rejected.
2. Add fixed exact scoped roles:
   - `Gateway.Auditor`: read/export/verify audit metadata and list approval metadata without
     decrypted arguments.
   - `Gateway.Approver`: list approvals, read decrypted approval detail and approve/reject actions.
3. Role priority is administrator, then approver, then auditor. A token with several scoped roles
   receives only its effective canonical highest-role claim and principal role set; administrators
   retain validated roles plus canonical administrator. `AdminTenantIds` pinning applies to all
   three roles.
4. Authorization endpoints:
   - Approval metadata list: administrator, approver or auditor.
   - Decrypted approval detail and approve/reject: administrator or approver.
   - Audit query/export/verify: administrator or auditor.
   - All other admin reads and every mutation/configuration route: administrator only.
5. Approval decisions still use the token object ID as actor identity. An approver cannot approve
   an action initiated by the same object ID (`403`, `self_approval_forbidden`, persistent approval
   unchanged). Approval decision and self-denial audit events record `actorType=Approver` for
   dedicated approver tokens and `actorType=Administrator` for administrator/bootstrap paths, with
   the actor ID retained; lower-priority scoped roles on the token do not widen access. The pending
   queue remains per-agent capped at 20; expiry and consume invariants are unchanged.
6. Retain the existing console and API without requiring the new roles. Administrators can still
   widen policy and approve; dedicated approvers cannot create/update policy, rotate keys or read
   security/audit/settings views. The roles are global, with no per-tenant/per-approval grants and
   no approver/auditor console. Mandatory separation of duties is an operator policy choice, not
   enforced by schema or startup.

## Consequences

- Operators can assign least-privilege Entra app roles to dedicated identities and keep sensitive
  policy/key administration with administrators.
- Self-approval is blocked for both administrator and approver token paths; other administrators
  or approvers can decide, and rejection remains available.
- Threat-model items THR-05/THR-09 remain partial because no mandatory dual control exists; TT-04
  has an explicit tested endpoint minimum-role matrix. THR-29 remains partial because sensitive
  approval detail still lacks per-approval/tenant scoping and administrators can read all arguments.
- Tests validate role priority, auditor metadata-only behavior, approver detail/decision access,
  denied mutation/security views, self-approval denial, custom admin alias canonicalization and
  reserved role rejection. No live Entra app-role assignment was exercised for these new roles.
