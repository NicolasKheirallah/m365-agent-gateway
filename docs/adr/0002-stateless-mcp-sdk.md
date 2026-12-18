# ADR 0002: Stateless MCP Streamable HTTP through the official C# SDK

**Status:** Accepted for alpha.

## Context

MCP `2026-07-28` removed protocol-level sessions and the initialization handshake; `2025-11-25`
remains a compatibility baseline. Hand-rolling JSON-RPC framing and version negotiation would
increase protocol drift and security surface. The research notes also identified older SDK
stateful-session advisories; the pinned `ModelContextProtocol` / `ModelContextProtocol.AspNetCore`
2.5.0 release is the patch line used here.

## Decision

Expose `/mcp` using the official C# SDK with `AddMcpServer` and a stateless Streamable HTTP
transport (`Stateless = true`). Tool lists and calls are filtered per authenticated principal.
Legacy SSE is not enabled. Authorization filters require the gateway `AgentOnly` policy before MCP
handling.

## Consequences

- No MCP session state is held in the gateway; each call re-resolves principal, agent, connection,
  policy, rate limit, and approval state.
- `McpProtocolTests` exercise the endpoint with the official SDK client: filtered tool list, read
  call, schema failures, denial, approval round-trip, replay, rate limiting, and audit verification.
- Client compatibility is verified for the SDKs used in tests (C# 2.5.0 and JavaScript client used by
  the E2E fixture). Full MCP OAuth protected-resource discovery, DPoP, and every 2026-07-28 feature
  are not implemented; authorization uses a bearer credential as described in
  [AUTHENTICATION.md](../../AUTHENTICATION.md).
