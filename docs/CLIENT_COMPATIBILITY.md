# MCP client compatibility

The gateway speaks **MCP Streamable HTTP** at `http://<gateway>:5080/mcp` (or your HTTPS
origin) using the official .NET SDK 2.5.0, with **Bearer credentials in the `Authorization`
header**. It exposes tools only; resources, prompts, sampling, and elicitation are not
implemented. Opt-in Mode A delegated OAuth is a separate browser authorization-code flow whose
one-time gateway session token can then be sent as a bearer credential; it is not MCP OAuth
authorization-server discovery/DCR (see limits below). There is no legacy SSE endpoint.

Issue each agent its own gateway API key (`m365agt_…`) and store it in the client's
environment/secret store. The raw key is returned once by the admin console. Do not commit it.

## Compatibility matrix

| Client / host | Transport + credential support | Evidence | Notes |
|---|---|---|---|
| Official MCP C# SDK 2.5.0 client | Streamable HTTP + custom headers | **Executed**: 10 MCP protocol tests in backend suite | Covers filtered discovery, calls, schema validation, policy denial, rate limit, approval round trip/replay, expiry sweep, tools-list/policy tenant consistency |
| Official MCP TypeScript SDK 1.32.3 client (`@modelcontextprotocol/sdk`) | Streamable HTTP + custom headers | **Executed**: E2E helpers create a pending approval through `/mcp`; the stdio bridge E2E lists tools and calls `m365_user_profile`, exercising official TypeScript output-schema validation | Not the same as testing every desktop/CLI host; the schema fix was validated through this client |
| Claude Code | Remote HTTP; `claude mcp add --transport http … --header "Authorization: Bearer …"` or `.mcp.json` `type: "http"` with `headers` | **Executed 2026-12-19** in Claude Code v2.1.310 via `scripts/verify-clients.mjs`: isolated `CLAUDE_CONFIG_DIR`, HTTP add accepted, `mcp list` and `mcp get` reported **Connected** to the local gateway; a stdio-bridge server (`claude mcp add --transport stdio … -e M365_GATEWAY_URL=… -e M365_GATEWAY_AGENT_KEY=… -- node apps/mcp-stdio-bridge/bridge.mjs`) also reported **Connected** in the same health check | Use [`claude-code.mcp.json`](../examples/clients/claude-code.mcp.json). Environment expansion `${VAR}` is supported in `url`/`headers`; project `.mcp.json` requires workspace trust. When using `mcp add`, place `<name> <url>` before `--header` (the variadic option can otherwise consume them) |
| Codex CLI / IDE extension | Streamable HTTP; `[mcp_servers.<name>]` with `url` and `bearer_token_env_var` | **Executed config acceptance 2026-12-19** in codex-cli 0.154.0: isolated `CODEX_HOME`, `codex mcp add … --url … --bearer-token-env-var M365_AGENT_KEY`, then `codex mcp list --json` confirmed enabled `streamable_http` URL and env-var reference | Use [`codex.config.toml`](../examples/clients/codex.config.toml). `mcp list` exposes no health-check subcommand, so no Codex protocol handshake/model turn was executed; configured bearer token takes precedence over OAuth discovery |
| OpenCode (V2 config) | Remote server with `type: "remote"`, `url`, `oauth: false`, `headers` using `{env:VAR}` | **Executed 2026-12-19** in OpenCode v2.0.6 via `scripts/verify-clients.mjs`: isolated `XDG_CONFIG_HOME`, `opencode mcp add --url … --header "Authorization=Bearer …" m365-gateway` plus `--global`; `opencode mcp list` reported **connected** after its daemon initialized | Use [`opencode.json`](../examples/clients/opencode.json). Older OpenCode releases use a different `mcp` schema. In v2.0.6 an explicit `--global` registration plus a list refresh was required in the isolated test; verify your version/config path |
| Hermes Agent | `mcp_servers.<name>` with `url` and `headers`; `${VAR}` resolved at connect time | Fields checked against official Hermes Agent MCP docs 2026-12-19; **not executed in Hermes here** | Use [`hermes.config.yaml`](../examples/clients/hermes.config.yaml); keep key in environment / `~/.hermes/.env` |
| Other standards-compliant Streamable HTTP clients | JSON-RPC over Streamable HTTP with custom `Authorization` header | Generic configuration [`mcp-client.http.example.json`](../examples/mcp-client.http.example.json) | Client must send `Accept: application/json, text/event-stream` for SDK-managed transports; must support custom headers or env-based bearer header |
| Local LLM hosts — native Streamable HTTP | Requires host support for custom headers (or its own client bridge) | **Not executed against specific local LLM hosts** | Use the generic HTTP configuration; gateway has no model-provider dependency |
| Stdio-only local LLM / MCP hosts | Bundled optional [`mcp-stdio-bridge`](../apps/mcp-stdio-bridge/README.md): Node 22 runs on the host and forwards stdio MCP ↔ Streamable HTTP | **Executed bridge transport**: stdio E2E lists 11 tools and calls `m365_user_profile` via official TypeScript `StdioClientTransport`; 3 bridge unit checks; **real Claude Code v2.1.310** health-check connected a bridge-backed stdio server | Use [`stdio-bridge.mcp.json`](../examples/clients/stdio-bridge.mcp.json); set `M365_GATEWAY_URL` and `M365_GATEWAY_AGENT_KEY` in the host environment. Not executed inside specific local-LLM hosts |

### Repeatable real-CLI smoke check

`node scripts/verify-clients.mjs` starts an isolated `Development` gateway with a throwaway data
directory and the synthetic mock provider, then configures any installed **Claude Code**,
**OpenCode**, and **Codex CLI** using isolated temporary home/config directories. It never calls
a model provider, never reads or modifies the user's own CLI configuration, never prints the
agent key, and deletes its temp data and stops the gateway afterward. Missing CLIs are reported
as skipped. The 2026-12-19 run reported: Claude Code PASS (direct HTTP and stdio bridge both connected), OpenCode PASS (connected),
Codex PASS (config accepted/listed), Hermes Agent NOT RUN (an isolated live run would require
modifying the user Hermes profile/install; its config syntax remains docs-checked only).
`codex mcp list` has no health-check subcommand, so Codex evidence is configuration acceptance,
not an MCP handshake.

## Important limits

- **No MCP OAuth authorization-server discovery, DCR, or CIMD yet.** Clients that only support
  OAuth sign-in (no custom header / bearer token) cannot use the gateway's agent-key path or the
  pre-issued Mode A session credential. Static header configuration above avoids that limitation
  for these clients. Opt-in Mode A browser sign-in is implemented, but not inside the MCP OAuth
  discovery flow; Work IQ remains unimplemented.
- **Tools only.** Requests for prompts/resources/other capabilities are not advertised. Tools with
  `$defs` in output contracts (for example mail metadata) are published with root-level definitions
  so official TypeScript SDK output-schema validation resolves references; the bridge E2E guards
  this against regressions.
- **Synthetic/approval semantics.** Write tools return `approval_required` plus a JSON envelope;
  an admin approves the exact call in the console, then the client must retry identical arguments.
  Clients with automatic retries must not auto-retry `indeterminate` results (the envelope tells
  them not to, but client retry policy is outside gateway control).
- The official docs URLs checked on 2026-12-19:
  - Claude Code: <https://code.claude.com/docs/en/mcp>
  - Codex: <https://learn.chatgpt.com/docs/extend/mcp>
  - OpenCode: <https://opencode.ai/docs/mcp-servers/>
  - Hermes Agent: <https://hermesagent.com/docs/user-guide/features/mcp>

Configuration syntax in external clients can change. If a client rejects an example, check its
current documentation and open an issue with the client version and redacted error.
