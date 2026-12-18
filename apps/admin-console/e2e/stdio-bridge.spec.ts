import { expect, test } from '@playwright/test';
import { Client } from '@modelcontextprotocol/sdk/client/index.js';
import { StdioClientTransport } from '@modelcontextprotocol/sdk/client/stdio.js';
import { fileURLToPath } from 'node:url';
import { E2E_BASE_URL, E2E_STANDARD_AGENT_KEY } from './fixtures';

test('stdio bridge forwards filtered tools and calls through the gateway without exposing the agent key', async () => {
  const bridgePath = fileURLToPath(new URL('../../mcp-stdio-bridge/bridge.mjs', import.meta.url));
  const transport = new StdioClientTransport({
    command: process.execPath,
    args: [bridgePath],
    env: {
      M365_GATEWAY_URL: `${E2E_BASE_URL}/mcp`,
      M365_GATEWAY_AGENT_KEY: E2E_STANDARD_AGENT_KEY,
    },
    stderr: 'pipe',
  });
  const client = new Client({ name: 'gateway-stdio-e2e-host', version: '1.0.0' });
  try {
    await client.connect(transport);
    const listed = await client.listTools();
    const names = listed.tools.map((tool) => tool.name).sort();
    expect(names).toHaveLength(11);
    expect(names).toContain('m365_user_profile');
    expect(names).toContain('m365_send_email');
    expect(names).not.toContain('raw_graph_request');
    expect(JSON.stringify(listed)).not.toContain(E2E_STANDARD_AGENT_KEY);

    const raw = await client.callTool({ name: 'm365_user_profile', arguments: {} });
    const text = (raw.content as Array<{ type?: string; text?: string }>).find((item) => item.type === 'text')?.text ?? '';
    const envelope = JSON.parse(text) as { ok: boolean; status: string; meta: { dataSource: string; isSynthetic: boolean }; data: { id: string } };
    expect(raw.isError).not.toBe(true);
    expect(envelope.ok).toBe(true);
    expect(envelope.status).toBe('completed');
    expect(envelope.meta.dataSource).toBe('synthetic-mock');
    expect(envelope.meta.isSynthetic).toBe(true);
    expect(envelope.data.id).toBe('33333333-3333-3333-3333-333333333333');
    expect(JSON.stringify(raw)).not.toContain(E2E_STANDARD_AGENT_KEY);
    expect(JSON.stringify(raw)).not.toContain('Bearer ');
  } finally {
    await client.close().catch(() => undefined);
  }
});
