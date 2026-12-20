#!/usr/bin/env node
/**
 * M365 Agent Gateway CLI (AGW-DX-003)
 * Zero-dependency CLI for managing agents, rotating keys, running policy simulations,
 * and generating MCP client configurations.
 *
 * Environment:
 *   M365_GATEWAY_URL       Base URL of the gateway (default: http://127.0.0.1:5080)
 *   M365_GATEWAY_ADMIN_KEY Admin bearer key or Entra token (required for admin commands)
 */
import process from 'node:process';

const baseUrl = (process.env.M365_GATEWAY_URL || 'http://127.0.0.1:5080').replace(/\/+$/, '');
const adminKey = process.env.M365_GATEWAY_ADMIN_KEY || '';

function usage() {
  console.log(`Usage: node scripts/gateway-cli.mjs <command> [args]

Commands:
  health                                Check /health/ready
  agents list                           List registered agents
  agents rotate-key <agentId>           Rotate an agent API key (prints new key once)
  policies list                         List policies
  policies simulate <agentId> <tool> [argsJson]
                                        Run a read-only policy simulation
  client-config <claude-code|codex|opencode|stdio> [agentKeyEnv]
                                        Print a client MCP configuration snippet
`);
}

async function api(method, path, body) {
  if (!adminKey) {
    console.error('Error: set M365_GATEWAY_ADMIN_KEY before calling admin API commands.');
    process.exit(1);
  }
  const res = await fetch(`${baseUrl}${path}`, {
    method,
    headers: {
      Accept: 'application/json',
      Authorization: `Bearer ${adminKey}`,
      ...(body !== undefined ? { 'Content-Type': 'application/json' } : {}),
    },
    body: body !== undefined ? JSON.stringify(body) : undefined,
  });
  const text = await res.text();
  let json;
  try { json = text ? JSON.parse(text) : null; } catch { json = text; }
  if (!res.ok) {
    console.error(`HTTP ${res.status}:`, typeof json === 'string' ? json : JSON.stringify(json, null, 2));
    process.exit(1);
  }
  return json;
}

function printClientConfig(client, keyEnv = 'M365_GATEWAY_AGENT_KEY') {
  const mcpUrl = `${baseUrl}/mcp`;
  switch (client) {
    case 'claude-code':
      console.log(`claude mcp add --transport http m365-gateway ${mcpUrl} --header "Authorization: Bearer \${${keyEnv}}"`);
      return;
    case 'codex':
      console.log(`[mcp_servers.m365_gateway]\nurl = "${mcpUrl}"\nbearer_token_env_var = "${keyEnv}"`);
      return;
    case 'opencode':
      console.log(JSON.stringify({ mcp: { 'm365-gateway': { type: 'remote', url: mcpUrl, headers: { Authorization: `Bearer {env:${keyEnv}}` } } } }, null, 2));
      return;
    case 'stdio':
      console.log(JSON.stringify({
        mcpServers: {
          'm365-gateway': {
            command: 'node',
            args: ['apps/mcp-stdio-bridge/bridge.mjs'],
            env: { M365_GATEWAY_URL: baseUrl, M365_GATEWAY_AGENT_KEY: `\${${keyEnv}}` },
          },
        },
      }, null, 2));
      return;
    default:
      console.error(`Unknown client '${client}'. Use claude-code, codex, opencode, or stdio.`);
      process.exit(1);
  }
}

const [, , cmd, sub, ...rest] = process.argv;
if (!cmd || cmd === '--help' || cmd === '-h') {
  usage();
  process.exit(0);
}

if (cmd === 'health') {
  const res = await fetch(`${baseUrl}/health/ready`);
  console.log(await res.text());
  process.exit(res.ok ? 0 : 1);
} else if (cmd === 'agents' && sub === 'list') {
  console.log(JSON.stringify(await api('GET', '/api/admin/agents'), null, 2));
} else if (cmd === 'agents' && sub === 'rotate-key' && rest[0]) {
  console.log(JSON.stringify(await api('POST', `/api/admin/agents/${encodeURIComponent(rest[0])}/rotate-key`, {}), null, 2));
} else if (cmd === 'policies' && sub === 'list') {
  console.log(JSON.stringify(await api('GET', '/api/admin/policies'), null, 2));
} else if (cmd === 'policies' && sub === 'simulate' && rest[0] && rest[1]) {
  const args = rest[2] ? JSON.parse(rest[2]) : {};
  console.log(JSON.stringify(await api('POST', '/api/admin/policies/simulate', { agentId: rest[0], tool: rest[1], arguments: args }), null, 2));
} else if (cmd === 'client-config' && sub) {
  printClientConfig(sub, rest[0]);
} else {
  usage();
  process.exit(1);
}
