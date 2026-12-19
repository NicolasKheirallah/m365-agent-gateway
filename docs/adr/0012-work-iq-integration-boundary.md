# 0012: Work IQ integration boundary and prerequisites

**Status:** Proposed; deferred from the alpha gateway catalog. The live discovery below is verified
input for a future implementation, not a claim that Work IQ tools exist.

## Context

The 0.1.0 alpha has no Work IQ tools. On 2026-12-19, an unauthenticated probe of
`https://workiq.svc.cloud.microsoft/mcp` and a temporary delegated `WorkIQAgent.Ask` client
established the remote server behavior:

- Protected-resource metadata is advertised at `/.well-known/oauth-protected-resource/mcp`.
- `initialize` rejects protocol `2026-07-28` with `-32022` and succeeds with `2025-11-25` as
  server `WorkIQ`, exposing `logging`, `tools` and `extensions` capabilities.
- `tools/list` returns 12 tools: `ask`, `call_function`, `create_entity`, `delete_entity`,
  `do_action`, `fetch`, `fetch_blob`, `get_schema`, `list_agents`, `retrieve`, `search_paths`
  and `update_entity`.
- `ask` carried `destructiveHint=true`; `list_agents`, `retrieve` and `fetch` carried
  `readOnlyHint=true`.

Work IQ uses delegated Entra tokens for `api://workiq.svc.cloud.microsoft`, separate from
Microsoft Graph audiences. Usage is metered through Copilot Credits and requires tenant enablement,
a spending policy and user coverage. Tool schemas and mutation controls can change independently
of the gateway. No `tools/call` or billing action was sent during discovery.

## Decision

Keep Work IQ out of the gateway catalog until a dedicated provider design passes review. Any
implementation must satisfy these constraints:

1. **Separate provider and token audience.** Add a Work IQ provider rather than routing through the
   Graph provider or accepting a Work IQ token at the gateway bearer handler. Token acquisition
   must use an explicit Work IQ resource scope and must never fall back to Graph, app-only or mock.
2. **Start read-only.** Candidate first tools are an explicit gateway wrapper around `retrieve` or
   a narrow `ask` contract. Exclude `create_entity`, `delete_entity`, `update_entity`,
   `do_action` and `call_function` from the initial catalog. Any future mutating Work IQ tool must
   use the normal approval gate and canonical binding.
3. **Do not trust upstream tool discovery at call time.** The gateway publishes its own fixed tool
   names and schemas. Upstream `tools/list` names are health evidence only and must not dynamically
   grant access.
4. **Respect protocol and response boundaries.** Use a client that negotiates protocol
   `2025-11-25` or the supported list returned by the server. Treat generated text, citations and
   blobs as untrusted content, validate output shape, cap size and redact secrets before audit or
   response.
5. **Fail closed on billing and permission errors.** `401`/`403` responses for consent, spending
   policy, exhaustion or tenant policy must map to safe errors without automatic retries. No
   request may be sent unless the connection is explicitly configured and policy allows it.
6. **Verify live behavior before claiming support.** At minimum, test `tools/list` and one
   separately approved, bounded read-only call in an authorized non-production tenant, recording
   sanitized usage evidence. Do not consume Copilot Credits in tests without explicit approval.

## Consequences

- The alpha remains limited to the 11 reviewed Graph and mock tools. Work IQ gaps and billing
  uncertainty stay visible in the scorecard and roadmap.
- The verified protocol, metadata path and tool inventory are preserved for a future provider
  without overstating current capability.
- Implementing Work IQ later requires token acquisition tests, fixed schemas, provider tests,
  policy classification, billing guardrails and live read-only validation before it can be marked
  supported.
