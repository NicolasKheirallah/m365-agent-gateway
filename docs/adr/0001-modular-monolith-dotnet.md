# ADR 0001: Modular monolith on ASP.NET Core 10

**Status:** Accepted for alpha.

## Context

The gateway must authenticate MCP clients, validate Microsoft Entra tokens, evaluate policy, gate
writes behind human approval, exchange tokens server-side, call Microsoft Graph or a mock provider,
and expose an administration API. A service-per-capability split would add network trust boundaries,
distributed transaction needs, and operational surface before a single-team pilot is validated.

## Decision

Build a single deployable ASP.NET Core 10 service with three projects:
`M365Gateway.Core` (contracts and domain records), `M365Gateway.Infrastructure` (persistence,
security, policy, approvals, audit, providers, pipeline), and `M365Gateway.Server` (host, MCP
endpoint, admin API, static admin console). `ToolExecutionPipeline` is the only executable path for
tools; there is no "raw Graph request" tool in the catalog.

## Consequences

- One deployable unit and one SQLite database simplify local evaluation and auditing.
- The pipeline can be tested end-to-end in process and still enforces a linear, fail-closed order.
- Scaling beyond one gateway replica requires replacing SQLite, rate limiting, and approval
  coordination (see [ADR 0006](0006-sqlite-single-node-persistence.md)); extraction into services is
  deliberately deferred until tenant demand is demonstrated.
