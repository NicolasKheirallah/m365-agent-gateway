# Architecture Decision Records

These ADRs capture decisions for the `0.1.0-alpha` gateway slice. They describe what is implemented
and what remains deliberately unverified; the [quality scorecard](../../QUALITY_SCORECARD.md) records
the current evidence state.

| ADR | Decision | Status |
|---|---|---|
| [0001](0001-modular-monolith-dotnet.md) | Modular monolith on ASP.NET Core 10 with a capability-only pipeline | Accepted for alpha |
| [0002](0002-stateless-mcp-sdk.md) | Stateless MCP Streamable HTTP through the official C# SDK | Accepted for alpha |
| [0003](0003-explicit-authentication-modes-no-fallback.md) | Explicit authentication modes with deny-by-default context binding and no fallback | Accepted for alpha |
| [0004](0004-deny-by-default-policy-builtin-opa.md) | Deny-by-default policy with built-in and OPA decision points | Accepted for alpha |
| [0005](0005-approval-binding-and-single-consumption.md) | Approval bound to the exact invocation and consumed once | Accepted for alpha |
| [0006](0006-sqlite-single-node-persistence.md) | SQLite, EF Core, and single-node process-local coordination | Accepted for alpha; revisit for scale-out |
| [0007](0007-fluent-react-admin-console.md) | Fluent UI React v9 admin console with labelled evidence states | Accepted for alpha |
| [0008](0008-offline-verification-and-live-unverified.md) | Offline fixture verification is distinct from live Microsoft verification | Accepted |
| [0009](0009-apache-2-license-and-dependency-licensing.md) | Apache-2.0 project license and reviewed dependency exclusions | Accepted |
| [0010](0010-audit-hash-chain-and-limits.md) | Append-only hash-chained audit in the application database, with explicit limits | Accepted for alpha; WORM external sink proposed |
| [0011](0011-opt-in-mode-a-delegated-oauth-sessions.md) | Opt-in Mode A authorization-code + PKCE with opaque hashed gateway sessions and encrypted per-session MSAL caches | Accepted for alpha; live validation and distributed refresh lock pending |
| [0012](0012-work-iq-integration-boundary.md) | Work IQ integration boundary, read-only first, explicit Work IQ audience and deferred until billing and permission controls are implemented | Proposed; deferred from alpha |
| [0013](0013-key-ring-encryption-and-agent-key-lifecycle.md) | Optional PKCS#12 key-ring encryption plus global agent-key max age/CIDR and Production diagnostics | Accepted for alpha; opt-in, offline-verified |
| [0014](0014-scoped-approver-and-auditor-roles.md) | Fixed Gateway.Auditor/Approver roles, priority, endpoint capabilities, self-approval guard and residual role limits | Accepted for alpha; offline-verified, optional global roles |
| [0015](0015-global-allowlist-guards.md) | Optional global Mode A user-object-ID and outbound email recipient-domain allowlists, validation, placement and parity limits | Accepted for alpha; offline-verified, global static config only |
| [0016](0016-scoped-operator-role.md) | Fixed Gateway.Operator role for agent disable/enable, lowest scoped priority, Operator audit actor; key rotation stays administrator-only | Accepted for alpha; offline-verified, not live-verified |
| [0017](0017-emergency-controls-and-agent-user-assignment.md) | Persisted emergency controls (freeze, read-only, tool kill switch) checked before policy and before approval consumption; per-agent Mode A object-ID assignment; throttled `LastUsedAt` | Accepted for alpha; offline-verified |
| [0018](0018-policy-require-approval-and-argument-constraints.md) | Policy schema v2 `requireApproval` effect (adds approval, never grants or removes it) and fail-closed per-rule argument constraints on declared tool arguments, with built-in and OPA parity | Accepted for alpha; offline-verified, not live-verified |
| [0020](0020-production-startup-requirements.md) | Production refuses to start without a pinned administrator tenant, an encrypted key ring and agent key expiry | Accepted for alpha; offline-verified |
