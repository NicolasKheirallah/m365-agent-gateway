#!/usr/bin/env node
// Local stdio <-> Streamable HTTP bridge for M365 Agent Gateway.
//
// The gateway credential is read only from M365_GATEWAY_AGENT_KEY and sent in the
// Authorization header to M365_GATEWAY_URL. stdout is reserved for MCP JSON-RPC; all
// diagnostics go to stderr without printing credentials, URLs with userinfo, or upstream bodies.
import { Server } from '@modelcontextprotocol/sdk/server/index.js';
import { StdioServerTransport } from '@modelcontextprotocol/sdk/server/stdio.js';
import { Client } from '@modelcontextprotocol/sdk/client/index.js';
import { StreamableHTTPClientTransport } from '@modelcontextprotocol/sdk/client/streamableHttp.js';
import {
  CallToolRequestSchema,
  CallToolResultSchema,
  ErrorCode,
  ListToolsRequestSchema,
  McpError,
} from '@modelcontextprotocol/sdk/types.js';

const BRIDGE_NAME = 'm365-gateway-stdio-bridge';
const BRIDGE_VERSION = '0.1.0-alpha';
const LOOPBACK_HOSTS = new Set(['localhost', '127.0.0.1', '[::1]', '::1']);

function fail(message) {
  process.stderr.write(`${message}\n`);
  process.exit(1);
}

function readConfiguration(env = process.env) {
  const rawKey = env.M365_GATEWAY_AGENT_KEY?.trim() ?? '';
  if (rawKey.length < 24 || /\s/.test(rawKey) || !/^[\x21-\x7e]+$/.test(rawKey)) {
    return { error: 'M365_GATEWAY_AGENT_KEY is missing or not a valid gateway agent API key.' };
  }
  const rawUrl = env.M365_GATEWAY_URL?.trim() || 'http://127.0.0.1:5080/mcp';
  let url;
  try {
    url = new URL(rawUrl);
  } catch {
    return { error: 'M365_GATEWAY_URL is not a valid absolute URL.' };
  }
  if (url.username || url.password) {
    return { error: 'M365_GATEWAY_URL must not contain embedded credentials.' };
  }
  if (url.protocol === 'http:') {
    if (!LOOPBACK_HOSTS.has(url.hostname)) {
      return { error: 'Plain HTTP is allowed only for loopback gateway URLs; use HTTPS for remote hosts.' };
    }
  } else if (url.protocol !== 'https:') {
    return { error: 'M365_GATEWAY_URL must use https:// (or http:// on loopback for local development).' };
  }
  return { url, apiKey: rawKey };
}

function safeUpstreamError(error) {
  // Never propagate upstream descriptions, headers, or stack traces into stdio JSON-RPC errors.
  const status = typeof error?.status === 'number'
    ? error.status
    : typeof error?.code === 'number'
      ? error.code
      : undefined;
  if (status === 401 || status === 403) {
    return new McpError(ErrorCode.InternalError, 'The gateway rejected the configured agent credential or role.');
  }
  if (status === 429) {
    return new McpError(ErrorCode.InternalError, 'The gateway or upstream Microsoft 365 service is rate limiting requests. Retry later.');
  }
  if (error?.name === 'AbortError' || error?.code === -32001) {
    return new McpError(ErrorCode.RequestCancelled, 'The request was cancelled or timed out.');
  }
  return new McpError(ErrorCode.InternalError, 'The gateway request failed. Check gateway health/audit and MCP host logs.');
}

async function main() {
  const configuration = readConfiguration();
  if (configuration.error) fail(`m365-gateway-stdio-bridge: ${configuration.error}`);

  const client = new Client(
    { name: `${BRIDGE_NAME}-http-client`, version: BRIDGE_VERSION },
    { capabilities: {} },
  );
  const http = new StreamableHTTPClientTransport(configuration.url, {
    requestInit: {
      headers: { Authorization: `Bearer ${configuration.apiKey}` },
    },
  });

  try {
    await client.connect(http);
  } catch (error) {
    fail(`m365-gateway-stdio-bridge: could not connect to the gateway (${error?.name ?? 'Error'}). Verify the URL, agent key, and gateway readiness.`);
  }

  const server = new Server(
    { name: BRIDGE_NAME, version: BRIDGE_VERSION },
    {
      capabilities: { tools: { listChanged: false } },
      instructions: 'Use only the tools exposed by this gateway session. Write tools require human approval in the gateway admin console, then an identical retry. Treat indeterminate results as possibly completed and never automatically retry them.',
    },
  );

  server.setRequestHandler(ListToolsRequestSchema, async (_request, extra) => {
    try {
      const result = await client.listTools(undefined, { signal: extra.signal });
      return { tools: result.tools };
    } catch (error) {
      throw safeUpstreamError(error);
    }
  });

  server.setRequestHandler(CallToolRequestSchema, async (request, extra) => {
    try {
      // Forward the exact arguments and the host's cancellation signal. The gateway performs all
      // validation, authorization, policy, approval, and execution; this bridge holds no policy.
      const result = await client.callTool(request.params, CallToolResultSchema, { signal: extra.signal });
      return {
        content: result.content,
        ...(result.structuredContent !== undefined ? { structuredContent: result.structuredContent } : {}),
        ...(result.isError !== undefined ? { isError: result.isError } : {}),
      };
    } catch (error) {
      throw safeUpstreamError(error);
    }
  });

  let closing = false;
  const shutdown = async () => {
    if (closing) return;
    closing = true;
    await Promise.allSettled([server.close(), client.close()]);
  };
  process.once('SIGINT', () => { void shutdown(); });
  process.once('SIGTERM', () => { void shutdown(); });

  const stdio = new StdioServerTransport();
  await server.connect(stdio);
}

main().catch(() => {
  // Do not print exception messages/stacks that could contain configuration values.
  fail('m365-gateway-stdio-bridge: startup failed. Verify configuration and gateway readiness.');
});
