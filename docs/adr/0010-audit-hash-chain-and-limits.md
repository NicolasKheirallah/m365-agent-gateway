# ADR 0010: Audit hash chain in the application database, with explicit limits

**Status:** Accepted for alpha; external WORM sink proposed.

## Context

Operators need a correlated, tamper-evident record of authentication, policy decisions, approvals,
and tool invocations without storing credentials or raw message content. A local-first deployment
should not require an external SIEM to function.

## Decision

Store audit events in the gateway database in append order with a SHA-256 hash that commits canonical
event fields and the previous event hash. Expose filtered queries and a `verify` endpoint that
recomputes the chain and reports the first broken event. Never write credentials, bearer tokens,
tool arguments, or Graph response bodies to audit metadata. Log authentication failures with safe
reason categories and separately protected failure categories for tool calls.

The chain is tamper-evident, not tamper-proof: an actor with arbitrary database write access can
rewrite records and recompute the chain. The application has no database-level trigger preventing
updates, and no external append-only sink or clock authority is shipped yet.

## Consequences

- In-database tampering is detectable by the verify endpoint and Security page when events are not
  fully recomputed; deletions or consistent rewrites require an external anchor to detect.
- Operators must restrict database file access and ship audit events to an append-only external
  sink for stronger guarantees. This is a production-hardening requirement in the threat model and
  roadmap.
- Audit write failure before an action fails closed; failure after an irreversible side effect is
  logged critically and may leave a side effect without an application audit row.
