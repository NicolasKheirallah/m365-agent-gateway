# ADR 0005: Approval bound to the exact invocation and consumed once

**Status:** Accepted for alpha.

## Context

Write tools such as sending email or posting a Teams message are irreversible. A generic "agent is
approved for writes" flag or argument omission would let an approved action be replayed or
substituted.

## Decision

For every write and every tool marked `RequiresApproval`, the pipeline computes a canonical JSON
representation of the arguments and a SHA-256 argument hash. The approval binding includes agent,
policy and version, connection, tenant, user object ID, client app ID, authentication mode, tool and
version, and the argument hash. Arguments are encrypted at rest with ASP.NET Data Protection.

The pending request is reused only for the exact binding and only while unexpired. Approval and
rejection use conditional updates. Immediately before the provider call, the approval is atomically
transitioned from `Approved` to `Consumed`, superseding sibling approved/pending requests for the
same binding. The provider is called once; transient outcomes after consumption are marked
`Indeterminate` and are never retried automatically. Replay of the identical call after consumption
creates a new pending request rather than executing again. A policy version change invalidates a
previous approval binding. Expiry is enforced at approval and consumption and swept by a hosted
worker.

## Consequences

- Human approval is bound to what the reviewer saw, not just the tool name.
- Ambiguous write failures are visible for reconciliation instead of inviting duplicate side effects.
- Exactly-once delivery to Microsoft 365 is not claimed: a timeout or invalid provider response after
  a write is `Indeterminate`; operators must verify the target resource.
