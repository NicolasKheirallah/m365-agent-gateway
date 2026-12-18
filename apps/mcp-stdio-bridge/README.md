# MCP stdio bridge

Optional local bridge for MCP hosts that support **stdio servers** but not remote MCP Streamable
HTTP with custom headers (typical of some local-LLM desktop/CLI hosts). It runs on the user's
machine, reads the gateway credential from the environment, forwards tool discovery/calls to
`/mcp`, and keeps stdout strictly for MCP JSON-RPC.

```bash
pnpm --dir apps/mcp-stdio-bridge install --frozen-lockfile
M365_GATEWAY_URL=http://127.0.0.1:5080/mcp \
M365_GATEWAY_AGENT_KEY=m365agt_… \
node apps/mcp-stdio-bridge/bridge.mjs
```

Configure via environment only:

- `M365_GATEWAY_URL`: default `http://127.0.0.1:5080/mcp`; HTTPS required for non-loopback hosts;
  URLs containing userinfo are rejected.
- `M365_GATEWAY_AGENT_KEY`: required gateway agent key. Use a dedicated agent key for each host;
  never pass keys as arguments, commit them, or expose them to the model/host config if the host
  supports environment-based secrets.

Behavior and limits:

- **Stateless forwarding only.** The bridge has no policy, approval, token-persistence, or retry
  logic. The gateway remains the only authorization/execution path. It forwards arguments and the
  host cancellation signal and returns MCP tool content/structuredContent/isError.
- **Safe errors.** Upstream error bodies/stack traces are not echoed into stdio. Configuration and
  connection failures go to stderr and exit non-zero without printing the key.
- **Tools only.** Resources/prompts are not bridged. Only tools exposed by the gateway for the
  configured agent are visible.
- **Human approval still required for writes.** If a host auto-retries tools it must not retry
  `indeterminate` results; the bridge does not add retries.
- Requires Node.js 22+ and the pinned `@modelcontextprotocol/sdk` installed for this package.
  Package is private and not published to npm; reference the checked-out `bridge.mjs` path.

Evidence: `pnpm --dir apps/mcp-stdio-bridge test` (3 static checks), `apps/admin-console/e2e/stdio-bridge.spec.ts`
(spawns the bridge through the official TypeScript SDK `StdioClientTransport`, lists tools and calls
`m365_user_profile` against the isolated gateway). Not executed inside specific local-LLM hosts.
