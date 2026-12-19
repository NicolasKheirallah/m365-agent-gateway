# ADR 0015: Optional global allowlist guards for delegated users and outbound email

**Status:** Accepted for alpha; offline-verified on 2026-12-19. These are conservative gateway-level
guards, not replacements for per-agent user assignment or the policy engine.

## Context

Mode A interactive delegated OAuth can issue a gateway session to any validated tenant user who
completes consent for an eligible delegated agent. Some deployments have a tightly limited set of
users who should obtain sessions, but per-agent user assignment is not yet modelled. Likewise, every
`m365_send_email` write is human-approved, yet operators may want a hard pre-approval restriction on
recipient domains to reduce mistaken or prompt-influenced external exfiltration even if a reviewer
might approve it.

Policy documents are shared between the BuiltIn and OPA engines with strict versioned schema and
parity tests. Adding new recipient/user semantics to those schemas in the same change would expand
the policy contract and require Rego/BuiltIn parity. A smaller optional gateway guard can provide
fail-closed controls while the policy model remains stable.

## Decision

1. Add `Gateway:Email:AllowedRecipientDomains` (ordered env entries or appsettings array; default
   empty disables). Startup accepts only lowercase ASCII exact hostnames with valid labels and at
   least one dot; whitespace, uppercase, empty, leading/trailing dots, underscores or invalid hyphen
   boundaries fail startup. An active guard is checked in `ToolExecutionPipeline` for
   `m365_send_email` after policy allow and before rate-limit acquisition/approval creation.
   Recipients are parsed fail-closed (missing/non-string/empty arrays, whitespace/control, multiple
   `@`, empty local/domain, domain dots at edges rejected); domains match configured entries exactly
   and case-insensitively. Disallowed calls return `denied` / `recipient_domain_not_allowed`
   (category `policy`) with no approval row and persist a `tool.invocation` deny audit. Because the
   check precedes approval lookup, a previously pending/approved binding for a now-disallowed
   recipient cannot execute or be consumed. Subdomains require explicit entries. This guard is
   outside BuiltIn/OPA schemas and covers only this tool.
2. Add `Gateway:DelegatedOAuth:AllowedUserObjectIds` (GUID entries; default empty allows any
   validated user in the connected tenant). Invalid GUIDs fail startup. Mode A callback validates
   tenant/user identity after code exchange, then checks the normalized allowlist before consent
   completeness and before session/token creation. Nonmatching users receive `400` HTML, no gateway
   token/session row, and persisted `delegated.authorization_failed` audit reason
   `delegated_user_not_allowed`. Existing Mode A sessions are re-checked against the allowlist on
   MCP authentication after restart; a removed user's unexpired session receives generic `401` with
   `delegated_session_user_not_allowed` auth-failure audit. The check is global, does not affect
   Mode B/OBO/admin tokens and does not assign users to specific agents.
3. Surface Production diagnostics: Mode A enabled with an empty user allowlist raises medium
   `delegated_user_allowlist_disabled`; configuration is visible in appsettings defaults and
   `.env.example`. Email allowlist is intentionally not flagged when empty because many deployments
   require external recipients.

## Consequences

- Operators gain global, fail-closed, auditable restrictions without a schema migration or changes
  to existing policy contracts.
- No policy-engine parity exists for the email allowlist; OPA cannot override or introspect it.
  Future external-send tools must integrate the guard explicitly.
- The delegated-user allowlist cannot express per-agent eligibility. An allowed tenant user can
  still obtain a session for any eligible agent; per-agent assignment remains open in TT-07.
- Both lists are static configuration (restart to change); there is no admin UI or dynamic update,
  and no live Entra/Graph call was needed for the offline fixture tests.
