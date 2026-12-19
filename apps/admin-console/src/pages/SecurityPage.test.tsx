import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { SecurityPage } from './SecurityPage';

function jsonResponse(body: unknown): Promise<Response> {
  return Promise.resolve(
    new Response(JSON.stringify(body), {
      status: 200,
      headers: { 'Content-Type': 'application/json' },
    }),
  );
}

describe('SecurityPage delegated sessions', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it('lists delegated session metadata without credentials and revokes after confirmation', async () => {
    const user = userEvent.setup();
    let revoked = false;
    const revokeBodies: Array<{ reason?: string }> = [];
    const sessionRequests: string[] = [];
    const session = {
      id: 'dls_fixture',
      agentId: 'agt_fixture',
      agentName: 'Delegated fixture agent',
      connectionId: 'conn_fixture',
      connectionName: 'Mode A fixture connection',
      tenantId: 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa',
      userObjectId: 'dddddddd-dddd-4ddd-8ddd-dddddddddddd',
      userPrincipalName: 'delegated.user@contoso.example',
      displayName: 'Delegated Fixture User',
      clientAppId: 'bbbbbbbb-bbbb-4bbb-b8bb-bbbbbbbbbbbb',
      scopes: ['User.Read', 'Mail.Send'],
      createdAt: '2026-12-18T21:00:00Z',
      expiresAt: '2026-12-19T05:00:00Z',
      revokedAt: null,
      revokedBy: null,
      revokeReason: null,
      status: 'active',
      protectedTokenCache: 'must-never-render',
      tokenHash: 'must-never-render-hash',
    };
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url.endsWith('/api/admin/security')) {
        return jsonResponse({
          generatedAt: '2026-12-18T21:00:00Z',
          auditChainValid: true,
          auditedEventsVerified: 4,
          auditChainSummary: 'Verified 4 audit events in a single unbroken hash chain.',
          findingCounts: {},
          findings: [],
          permissionExposure: [],
          credentialHealth: [],
        });
      }
      if (url.includes('/api/admin/delegated-sessions?') && (init?.method ?? 'GET') === 'GET') {
        sessionRequests.push(url);
        if (url.includes('agentId=agt_fixture')) return jsonResponse([]);
        return jsonResponse([
          revoked
            ? { ...session, status: 'revoked', revokedAt: '2026-12-18T21:02:00Z', revokedBy: 'bootstrap-admin', revokeReason: 'Lost laptop' }
            : session,
        ]);
      }
      if (url.endsWith('/api/admin/delegated-sessions') && (init?.method ?? 'GET') === 'GET') {
        return jsonResponse([
          revoked
            ? { ...session, status: 'revoked', revokedAt: '2026-12-18T21:02:00Z', revokedBy: 'bootstrap-admin', revokeReason: 'Lost laptop' }
            : session,
        ]);
      }
      if (url.endsWith('/api/admin/agents') && (init?.method ?? 'GET') === 'GET') {
        return jsonResponse([
          {
            id: 'agt_fixture',
            name: 'Delegated fixture agent',
            status: 'active',
            authenticationMode: 'delegated',
          },
        ]);
      }
      if (url.endsWith('/api/admin/delegated-sessions/dls_fixture/revoke') && init?.method === 'POST') {
        revoked = true;
        revokeBodies.push(JSON.parse(String(init.body)) as { reason?: string });
        return jsonResponse({ success: true, session: { ...session, status: 'revoked' } });
      }
      return Promise.reject(new Error(`Unexpected fetch: ${url}`));
    }));

    render(
      <FluentProvider theme={webLightTheme}>
        <SecurityPage />
      </FluentProvider>,
    );

    expect(await screen.findByText('delegated.user@contoso.example')).toBeInTheDocument();
    expect(screen.getByText('Delegated fixture agent')).toBeInTheDocument();
    expect(screen.getByText('Mode A fixture connection')).toBeInTheDocument();
    expect(screen.getByText('User.Read', { selector: 'code, span, li, *' })).toBeInTheDocument();
    expect(document.body.textContent).not.toContain('m365dlg_');
    expect(document.body.textContent).not.toContain('must-never-render');
    expect(document.body.textContent).not.toContain('must-never-render-hash');

    const revokeButton = screen.getByRole('button', { name: 'Revoke delegated session for delegated.user@contoso.example' });
    expect(revokeButton).toBeEnabled();
    await user.click(revokeButton);
    const dialog = await screen.findByRole('dialog', { name: 'Confirm delegated session revocation' });
    expect(dialog).toHaveTextContent('Revoke this delegated session?');
    await user.type(screen.getByLabelText('Reason for revocation (optional)'), 'Lost laptop');
    await user.click(screen.getByRole('button', { name: 'Revoke session' }));

    await waitFor(() => expect(revokeBodies).toHaveLength(1));
    expect(revokeBodies[0]).toEqual({ reason: 'Lost laptop' });
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(await screen.findByText('Revoked')).toBeInTheDocument();
    expect(screen.getByText(/Lost laptop/)).toBeInTheDocument();
    // Fluent restores the page from its modal aria-hidden wrapper just after the dialog unmounts.
    expect(await screen.findByRole('button', { name: 'Revoke delegated session for delegated.user@contoso.example' })).toBeDisabled();

    await user.click(screen.getByLabelText('Filter delegated sessions by agent'));
    await user.click(await screen.findByRole('option', { name: 'Delegated fixture agent' }));
    await waitFor(() => expect(sessionRequests.some((url) => url.includes('/api/admin/delegated-sessions?') && url.includes('agentId=agt_fixture'))).toBe(true));
    expect(await screen.findByText('No delegated sessions match these filters')).toBeInTheDocument();

    await waitFor(() => expect(screen.getByRole('button', { name: 'Get sign-in link' })).toBeEnabled());
    fireEvent.click(screen.getByRole('button', { name: 'Get sign-in link' }));
    const linkDialog = await screen.findByRole('dialog', { name: 'Delegated sign-in link' }, { timeout: 5000 });
    expect(linkDialog).toHaveTextContent('The URL contains only the agent identifier');
    expect(screen.getByLabelText('Sign-in URL')).toHaveValue(
      `${window.location.origin}/oauth/delegated/authorize?agentId=agt_fixture`,
    );
    expect(document.body.textContent).not.toContain('m365dlg_');
  });

  it('loads more delegated sessions in bounded 50-row steps', async () => {
    const user = userEvent.setup();
    const requestedLimits: number[] = [];
    const fixtureSessions = Array.from({ length: 50 }, (_, index) => ({
      id: `dls_page_${index}`,
      agentId: 'agt_page',
      agentName: 'Paged agent',
      connectionId: 'conn_page',
      connectionName: 'Paged connection',
      tenantId: 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa',
      userObjectId: `dddddddd-dddd-4ddd-8ddd-${String(index).padStart(12, '0')}`,
      userPrincipalName: `user${index}@contoso.example`,
      displayName: `Paged User ${index}`,
      clientAppId: 'bbbbbbbb-bbbb-4bbb-b8bb-bbbbbbbbbbbb',
      scopes: ['User.Read'],
      createdAt: '2026-12-18T21:00:00Z',
      expiresAt: '2026-12-19T05:00:00Z',
      revokedAt: null,
      revokedBy: null,
      revokeReason: null,
      status: 'active',
    }));
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url.endsWith('/api/admin/security')) {
        return jsonResponse({
          generatedAt: '2026-12-18T21:00:00Z',
          auditChainValid: true,
          auditedEventsVerified: 4,
          auditChainSummary: 'Verified 4 audit events in a single unbroken hash chain.',
          findingCounts: {},
          findings: [],
          permissionExposure: [],
          credentialHealth: [],
        });
      }
      if (url.includes('/api/admin/delegated-sessions?')) {
        requestedLimits.push(Number(new URL(url, 'http://localhost').searchParams.get('limit')));
        return jsonResponse(fixtureSessions);
      }
      if (url.endsWith('/api/admin/agents')) return jsonResponse([]);
      return Promise.reject(new Error(`Unexpected fetch: ${url}`));
    }));

    render(
      <FluentProvider theme={webLightTheme}>
        <SecurityPage />
      </FluentProvider>,
    );

    const loadMore = await screen.findByRole('button', { name: 'Load more sessions' });
    expect(requestedLimits).toEqual([50]);
    expect(screen.getByText(/Showing 50 sessions; more may exist/)).toBeInTheDocument();
    await user.click(loadMore);
    await waitFor(() => expect(requestedLimits).toEqual([50, 100]));
  });

  it('hides previous sessions while a new filter loads and does not restore them if that filter request fails', async () => {
    const user = userEvent.setup();
    let rejectFiltered: ((reason?: unknown) => void) | undefined;
    const fixture = {
      id: 'dls_stale_check',
      agentId: 'agt_stale',
      agentName: 'Stale-check agent',
      connectionId: 'conn_stale',
      connectionName: 'Stale-check connection',
      tenantId: 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa',
      userObjectId: 'dddddddd-dddd-4ddd-8ddd-dddddddddddd',
      userPrincipalName: 'stale.user@contoso.example',
      displayName: 'Stale Check User',
      clientAppId: 'bbbbbbbb-bbbb-4bbb-b8bb-bbbbbbbbbbbb',
      scopes: ['User.Read'],
      createdAt: '2026-12-18T21:00:00Z',
      expiresAt: '2026-12-19T05:00:00Z',
      revokedAt: null,
      revokedBy: null,
      revokeReason: null,
      status: 'active',
    };
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url.endsWith('/api/admin/security')) {
        return jsonResponse({
          generatedAt: '2026-12-18T21:00:00Z', auditChainValid: true, auditedEventsVerified: 4,
          auditChainSummary: 'Verified 4 audit events.', findingCounts: {}, findings: [], permissionExposure: [], credentialHealth: [],
        });
      }
      if (url.includes('/api/admin/delegated-sessions?')) {
        if (url.includes('agentId=agt_stale')) {
          return new Promise<Response>((_, reject) => { rejectFiltered = reject; });
        }
        return jsonResponse([fixture]);
      }
      if (url.endsWith('/api/admin/agents')) {
        return jsonResponse([{ id: 'agt_stale', name: 'Stale-check agent', status: 'active', authenticationMode: 'delegated' }]);
      }
      return Promise.reject(new Error(`Unexpected fetch: ${url}`));
    }));

    render(
      <FluentProvider theme={webLightTheme}>
        <SecurityPage />
      </FluentProvider>,
    );

    expect(await screen.findByText('stale.user@contoso.example')).toBeInTheDocument();
    await user.click(screen.getByLabelText('Filter delegated sessions by agent'));
    await user.click(await screen.findByRole('option', { name: 'Stale-check agent' }));
    await waitFor(() => expect(rejectFiltered).toBeDefined());
    expect(screen.queryByText('stale.user@contoso.example')).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Revoke delegated session for/ })).not.toBeInTheDocument();
    expect(screen.getByText('Loading delegated sessions…')).toBeInTheDocument();
    rejectFiltered!(new Error('Simulated filter outage'));
    expect(await screen.findByText(/could not be reached/i)).toBeInTheDocument();
    expect(screen.queryByText('stale.user@contoso.example')).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Revoke delegated session for/ })).not.toBeInTheDocument();
  });
});
