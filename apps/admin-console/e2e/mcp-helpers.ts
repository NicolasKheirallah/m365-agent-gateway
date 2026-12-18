import { Client } from '@modelcontextprotocol/sdk/client/index.js';
import { StreamableHTTPClientTransport } from '@modelcontextprotocol/sdk/client/streamableHttp.js';
import { E2E_ADMIN_KEY, E2E_BASE_URL, E2E_STANDARD_AGENT_KEY } from './fixtures';

interface ToolEnvelope {
  ok: boolean;
  status: string;
  error?: { code: string; message: string } | null;
  approval?: { approvalId: string; status: string } | null;
}

export interface PendingApprovalFixture {
  id: string;
  subject: string;
  recipient: string;
}

export async function createPendingApprovalViaMcp(): Promise<PendingApprovalFixture> {
  const client = new Client({ name: 'gateway-admin-e2e-fixture', version: '1.0.0' });
  const transport = new StreamableHTTPClientTransport(new URL(`${E2E_BASE_URL}/mcp`), {
    requestInit: {
      headers: { Authorization: `Bearer ${E2E_STANDARD_AGENT_KEY}` },
    },
  });
  const subject = `E2E approval fixture ${Date.now()}-${Math.floor(Math.random() * 1000)}`;
  const recipient = 'e2e.reviewer@contoso.example';
  try {
    await client.connect(transport);
    const result = await client.callTool({
      name: 'm365_send_email',
      arguments: {
        to: [recipient],
        subject,
        body_text: 'Synthetic E2E review fixture. No real email is sent.',
      },
    });
    const content = result.content as Array<{ type?: string; text?: string }>;
    const text = content.find((item) => item.type === 'text')?.text ?? '';
    const envelope = JSON.parse(text) as ToolEnvelope;
    if (envelope.status !== 'approval_required' || !envelope.approval?.approvalId) {
      throw new Error(`MCP fixture did not create a pending approval: ${text.slice(0, 500)}`);
    }
    return { id: envelope.approval.approvalId, subject, recipient };
  } finally {
    await client.close().catch(() => undefined);
  }
}

export async function clearPendingApprovalsViaAdminApi(): Promise<void> {
  const headers = { Authorization: `Bearer ${E2E_ADMIN_KEY}`, 'Content-Type': 'application/json' };
  const listResponse = await fetch(`${E2E_BASE_URL}/api/admin/approvals?status=pending`, { headers });
  if (!listResponse.ok) throw new Error(`Could not list pending approvals: HTTP ${listResponse.status}`);
  const pending = (await listResponse.json()) as Array<{ id: string }>;
  for (const approval of pending) {
    const response = await fetch(`${E2E_BASE_URL}/api/admin/approvals/${encodeURIComponent(approval.id)}/reject`, {
      method: 'POST',
      headers,
      body: JSON.stringify({ comment: 'E2E fixture cleanup before approval workflow test.' }),
    });
    if (!response.ok && response.status !== 409) {
      throw new Error(`Could not clear pending approval ${approval.id}: HTTP ${response.status}`);
    }
  }
}
