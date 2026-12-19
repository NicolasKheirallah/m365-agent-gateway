# ADR 0018: Policy requireApproval effect and declared argument constraints

**Status:** Accepted for alpha; offline-verified on 2026-12-19. Extends ADR 0015 and ADR 0017 without
changing approval binding or consumption. Live Microsoft Graph behaviour is not verified here.

## Context

The policy engine could only allow or deny a call. Two gaps followed from that:

- A rule could not add human approval to a call that would otherwise be allowed. Reads of sensitive
  data could not be routed to a reviewer without denying them outright (AGW-POL-003).
- A rule could not constrain the arguments of a tool. An allow rule for `m365_send_email` permitted
  every recipient. The only guard was the global outbound domain allowlist from ADR 0015, which
  checks `to` alone and is not per agent or per rule. Team, channel, site, drive and calendar
  windows had no per-rule limits either (AGW-TOOL-003).

The audit specification (IMPLEMENTATION_PLAN WP-10 and WP-11) predates about 100 commits. Structural
write approval, exact-argument approval binding, atomic `TryConsumeAsync`, and the emergency-control
checks were already in place, and the code kept them.

## Decision

1. **Schema version 2.** `PolicyDocument` accepts `schemaVersion` 1 or 2. A `requireApproval` rule or
   any rule `constraints` requires version 2, and the validator rejects them in a version 1 document.
   Version 1 documents still validate and serialize byte-for-byte, which a golden test pins.
2. **Effect ordering: deny, then requireApproval, then allow.** A matching deny wins. A
   `requireApproval` rule applies only to a call that a matching allow rule already permits, so it
   cannot grant access alone. It adds approval through the existing approval gate, and it applies to
   reads as well as writes. Structural approval for writes stays. Policy can add approval but never
   remove it.
3. **Constraints on allow rules only, and only on declared arguments.** `ToolDefinition.Constraints`
   declares which arguments are constrainable and their type (`recipients`, `identifier`, `dateSpan`).
   Save fails for a constraint on an undeclared argument, a wrong form, or a constraint on a deny or
   requireApproval rule. A rule whose constrained argument the tool does not declare does not match.
4. **Fail closed.** A missing, wrong-typed or malformed value for a declared constrained argument
   denies the call (`constraint_not_evaluable`). Another allow rule cannot rescue it. A violated
   constraint only stops that rule from matching (`constraint_not_satisfied`).
5. **Recipients.** A value must be a bare ASCII address matching one strict pattern. The domain must
   equal an allowed domain, compared case-insensitively. Display-name forms, whitespace, commas,
   quotes, trailing dots, non-ASCII and non-string values are malformed. `m365_send_email` declares
   only `to`, because its schema has no `cc` or `bcc`, so those fail schema validation before policy.
6. **Identifiers.** `team_id`, `channel_id`, `site_id` and `drive_id` use exact, case-sensitive
   allow lists. A case variant is refused, never allowed.
7. **Calendar windows.** `start` and `end` must be RFC 3339 with an explicit offset
   (years 1900-2199, offsets up to 14:00, the range both engines parse). A reversed span,
   or a span longer than `maxDays`, is violated.
8. **Two engines, one meaning.** `ArgumentConstraintEvaluator` is the reference. The Rego rules mirror
   it, and the shared parity cases run both engines against a real OPA binary. The OPA input carries
   only the declared constrained values and the declared descriptors, never message bodies.
9. **Outdated OPA policy.** An allow from `gateway.rego` carries `policy_schema: 2`. When a document uses
   constraints or `requireApproval` and the allow lacks that version, the gateway denies with
   `opa_policy_outdated`. Otherwise an older Rego file would ignore those rules and allow the call.
10. **Pipeline.** Declared argument values are extracted into the policy context. Approval is required
   when `PolicyApprovalRules.RequiresHumanApproval` says so: structural write approval, the tool's
   own `requiresApproval`, or a `requireApproval` outcome. Approval binding, `TryConsumeAsync`, and
   both emergency-control checks (before policy, and after token acquisition before consumption) are
   unchanged. No EF migration is needed.

## Alternatives considered

- **Constraints on deny and requireApproval rules.** Rejected. A deny constraint only fires when its
  value matches, so a malformed value would fall through to allow. The asymmetry is a fail-open path.
- **Case-insensitive identifiers.** Rejected. Graph identifiers and thread IDs are case-sensitive, so
  a case-insensitive match could allow a different resource. Exact matching can only refuse too much.
- **Adding `cc` and `bcc` to `m365_send_email`.** Deferred. It needs Graph provider changes, and the
  provider currently sends only `ToRecipients`, so the fields would be silently dropped.

## Consequences

- Per-rule recipient domain limits now cover `to`, and every bypass form tested (case, whitespace,
  display names, newlines, homoglyphs) is refused. `cc` and `bcc` are refused by schema.
- A policy can route reads of sensitive tools to a reviewer. Each approved call is single-use under the
  existing exact-argument binding.
- Version 1 documents are unaffected. Existing stored policies keep their meaning and serialization.
- Limits: constraints work only on allow rules. Numeric `max` and `top` constraints, and group overage
  checks, are not implemented. Tool visibility (`ListVisibleToolsAsync`) still lists a tool when an
  allow rule matches its base conditions, even if its constraints would refuse every call. Identifier
  matching is exact, so legitimate case variants are refused until they are listed.
- Not verified here: live tenant behaviour and Graph behaviour for recipient fields. Both are
  offline-verified only.
