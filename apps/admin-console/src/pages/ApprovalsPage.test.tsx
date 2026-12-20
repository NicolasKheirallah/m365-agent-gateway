import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { ApprovalsPage } from './ApprovalsPage';
import { AccessContext, APPROVER_ROLE, AUDITOR_ROLE } from '../lib/access';
import type { ApprovalView } from '../lib/types';

function jsonResponse(body: unknown): Promise<Response> {
  return Promise.resolve(
    new Response(JSON.stringify(body), {
      status: 200,
      headers: { 'Content-Type': 'application/json' },
    }),
  );
}

function approval(id: string, status: ApprovalView['status']): ApprovalView {
  return {
    id,
    status,
    agentId: 'agt_fixture',
    agentName: 'Pagination fixture agent',
    toolName: 'm365_send_email',
    toolVersion: '1.0.0',
    tenantId: 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa',
    userObjectId: 'dddddddd-dddd-4ddd-8ddd-dddddddddddd',
    userPrincipalName: 'fixture.user@contoso.example',
    clientAppId: 'bbbbbbbb-bbbb-4bbb-b8bb-bbbbbbbbbbbb',
    authenticationMode: 'delegated',
    policyId: 'pol_fixture',
    policyVersion: 1,
    connectionId: 'conn_fixture',
    argumentsHash: 'hash_fixture',
    createdAt: '2026-12-19T01:00:00Z',
    expiresAt: '2026-12-19T02:00:00Z',
    isExpired: false,
  };
}

describe('ApprovalsPage pagination', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it('loads pending and decision history in 50-row steps up to the displayed limit', async () => {
    const user = userEvent.setup();
    const pendingRequests: string[] = [];
    const historyRequests: string[] = [];
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url.startsWith('/api/admin/approvals?status=pending')) {
        pendingRequests.push(url);
        const limit = Number(new URL(url, 'http://localhost').searchParams.get('limit'));
        const count = limit === 50 ? 50 : 51;
        return jsonResponse(Array.from({ length: count }, (_, index) => approval(`apr_pending_${index}`, 'pending')));
      }
      if (url.startsWith('/api/admin/approvals?status=processed')) {
        historyRequests.push(url);
        const limit = Number(new URL(url, 'http://localhost').searchParams.get('limit'));
        const count = limit === 50 ? 50 : 51;
        return jsonResponse(Array.from({ length: count }, (_, index) => approval(`apr_history_${index}`, 'rejected')));
      }
      if (url.endsWith('/api/admin/tools')) {
        return jsonResponse({ catalogVersion: 'fixture', tools: [] });
      }
      if (url.endsWith('/api/admin/approvals/apr_pending_0')) {
        return jsonResponse({ approval: approval('apr_pending_0', 'pending'), arguments: {} });
      }
      return Promise.reject(new Error(`Unexpected fetch: ${url}`));
    }));

    render(
      <FluentProvider theme={webLightTheme}>
        <ApprovalsPage />
      </FluentProvider>,
    );

    const loadPending = await screen.findByRole('button', { name: 'Load more pending' });
    const loadHistory = await screen.findByRole('button', { name: 'Load more history' });
    expect(pendingRequests[0]).toContain('status=pending&limit=50');
    expect(historyRequests[0]).toContain('status=processed&limit=50');
    expect(screen.getByText(/Showing 50 pending requests; more may exist/)).toBeTruthy();
    expect(screen.getByText(/Showing 50 decided requests; more history may exist/)).toBeTruthy();

    await user.click(loadPending);
    await waitFor(() => expect(pendingRequests.some((url) => url.includes('limit=100'))).toBe(true));
    await waitFor(() => expect(screen.queryByRole('button', { name: 'Load more pending' })).toBeNull());
    expect(screen.getByText(/51 pending/)).toBeTruthy();

    await user.click(loadHistory);
    await waitFor(() => expect(historyRequests.some((url) => url.includes('limit=100'))).toBe(true));
    await waitFor(() => expect(screen.queryByRole('button', { name: 'Load more history' })).toBeNull());
    expect(screen.getByText(/Latest 51 decided requests/)).toBeTruthy();
  });
});

describe('ApprovalsPage role access', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
  });

  function stubApprovals(requests: string[]) {
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      requests.push(url);
      if (url.startsWith('/api/admin/approvals?status=pending')) return jsonResponse([approval('apr_limited', 'pending')]);
      if (url.startsWith('/api/admin/approvals?status=processed')) return jsonResponse([]);
      return Promise.resolve(
        new Response(JSON.stringify({ error: 'not_fixture', message: 'Not part of this test.' }), {
          status: 404,
          headers: { 'Content-Type': 'application/json' },
        }),
      );
    }));
  }

  function renderAs(role: string) {
    render(
      <FluentProvider theme={webLightTheme}>
        <AccessContext.Provider value={role}>
          <ApprovalsPage />
        </AccessContext.Provider>
      </FluentProvider>,
    );
  }

  it('lets an auditor read the request list without requesting details, decisions, or catalogs', async () => {
    const requests: string[] = [];
    stubApprovals(requests);
    renderAs(AUDITOR_ROLE);

    expect((await screen.findAllByText('m365_send_email')).length).toBeGreaterThan(0);
    expect(await screen.findByText('Request details are limited to approvers')).toBeTruthy();
    expect(screen.queryByRole('button', { name: /Approve/ })).toBeNull();
    expect(screen.queryByRole('button', { name: /Reject/ })).toBeNull();
    expect(requests.some((url) => url.startsWith('/api/admin/approvals/'))).toBe(false);
    for (const path of ['/api/admin/tools', '/api/admin/policies', '/api/admin/connections']) {
      expect(requests, path).not.toContain(path);
    }
  });

  it('lets an approver open the exact request without reading the administrator catalogs', async () => {
    const requests: string[] = [];
    stubApprovals(requests);
    renderAs(APPROVER_ROLE);

    await waitFor(() => expect(requests).toContain('/api/admin/approvals/apr_limited'));
    expect(screen.queryByText('Request details are limited to approvers')).toBeNull();
    for (const path of ['/api/admin/tools', '/api/admin/policies', '/api/admin/connections']) {
      expect(requests, path).not.toContain(path);
    }
  });
});
