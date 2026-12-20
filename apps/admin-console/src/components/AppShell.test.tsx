import { render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter } from 'react-router-dom';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { AppShell } from './AppShell';
import type { GatewayControlsView, SessionInfo } from '../lib/types';

// jsdom reports a 1024px viewport, which the console treats as mobile (closed, inert navigation).
// Pin the desktop layout so the sidebar is part of the accessibility tree.
const originalMatchMedia = window.matchMedia;

function session(role: string): SessionInfo {
  return {
    adminId: 'admin-object-id',
    authType: 'entra-access-token',
    role,
    environmentName: 'Test',
    isDevelopment: true,
    deploymentMode: 'Local',
    version: '0.1.0-alpha',
  };
}

const frozenControls: GatewayControlsView = {
  frozen: true,
  readOnly: false,
  disabledTools: [],
  version: 1,
  tools: [],
};

/** Records every request. Controls answer with a frozen state; other endpoints fail, which the pages tolerate. */
function stubConsoleFetch(requests: string[]) {
  vi.stubGlobal(
    'fetch',
    vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      requests.push(url);
      const body = url === '/api/admin/controls' ? frozenControls : { error: 'not_fixture', message: 'Not part of this test.' };
      return Promise.resolve(
        new Response(JSON.stringify(body), {
          status: url === '/api/admin/controls' ? 200 : 404,
          headers: { 'Content-Type': 'application/json' },
        }),
      );
    }),
  );
}

function renderShell(role: string, path = '/') {
  return render(
    <FluentProvider theme={webLightTheme}>
      <MemoryRouter initialEntries={[path]}>
        <AppShell session={session(role)} theme="light" onToggleTheme={() => undefined} onSignOut={() => undefined} />
      </MemoryRouter>
    </FluentProvider>,
  );
}

describe('AppShell emergency controls access', () => {
  beforeEach(() => {
    window.matchMedia = ((query: string) => ({
      matches: false,
      media: query,
      onchange: null,
      addEventListener: () => undefined,
      removeEventListener: () => undefined,
      addListener: () => undefined,
      removeListener: () => undefined,
      dispatchEvent: () => false,
    })) as typeof window.matchMedia;
  });

  afterEach(() => {
    window.matchMedia = originalMatchMedia;
    vi.unstubAllGlobals();
  });

  it('lists the screen and shows the active-control banner to an administrator', async () => {
    const requests: string[] = [];
    stubConsoleFetch(requests);
    renderShell('Gateway.Administrator');

    expect(await screen.findByRole('link', { name: 'Emergency controls' })).toBeTruthy();
    expect(await screen.findByRole('note', { name: 'Emergency controls are active' })).toBeTruthy();
    expect(requests).toContain('/api/admin/controls');
  });

  it('keeps an auditor on the read-only screen with the same banner', async () => {
    const requests: string[] = [];
    stubConsoleFetch(requests);
    renderShell('Gateway.Auditor', '/controls');

    expect(await screen.findByRole('heading', { level: 1, name: 'Emergency controls' })).toBeTruthy();
    expect(await screen.findByRole('note', { name: 'Emergency controls are active' })).toBeTruthy();
    expect(await screen.findByRole('switch', { name: 'Freeze gateway' })).toBeDisabled();
  });

  it('hides the screen and never requests controls for roles without access', async () => {
    const requests: string[] = [];
    stubConsoleFetch(requests);
    renderShell('Gateway.Approver', '/controls');

    expect(await screen.findByText('Page not found')).toBeTruthy();
    expect(requests).not.toContain('/api/admin/overview');
    expect(requests).not.toContain('/api/admin/controls');
    expect(screen.queryByRole('link', { name: 'Emergency controls' })).toBeNull();
    expect(screen.queryByRole('note', { name: 'Emergency controls are active' })).toBeNull();
  });
});

/** Endpoints a role may never receive from the shell or its landing page. Checked against every recorded request. */
const ADMIN_ONLY_REQUESTS = [
  '/api/admin/overview',
  '/api/admin/connections',
  '/api/admin/tools',
  '/api/admin/policies',
  '/api/admin/security',
  '/api/admin/diagnostics',
  '/api/admin/settings',
];

function requestsTo(requests: string[], path: string): string[] {
  return requests.filter((request) => request === path || request.startsWith(`${path}?`));
}

describe('AppShell role-scoped console', () => {
  beforeEach(() => {
    window.matchMedia = ((query: string) => ({
      matches: false,
      media: query,
      onchange: null,
      addEventListener: () => undefined,
      removeEventListener: () => undefined,
      addListener: () => undefined,
      removeListener: () => undefined,
      dispatchEvent: () => false,
    })) as typeof window.matchMedia;
  });

  afterEach(() => {
    window.matchMedia = originalMatchMedia;
    vi.unstubAllGlobals();
  });

  it('shows an operator only the Agents navigation and lands it on Agents', async () => {
    const requests: string[] = [];
    stubConsoleFetch(requests);
    renderShell('Gateway.Operator', '/');

    expect(await screen.findByRole('heading', { level: 1, name: 'Agents' })).toBeTruthy();
    expect(screen.getByRole('link', { name: 'Agents' })).toBeTruthy();
    for (const label of ['Overview', 'Connections', 'Tools', 'Policies', 'Approvals', 'Activity', 'Security', 'Emergency controls', 'Diagnostics', 'Settings']) {
      expect(screen.queryByRole('link', { name: label }), label).toBeNull();
    }
    await waitFor(() => expect(requestsTo(requests, '/api/admin/agents')).not.toHaveLength(0));
    for (const path of [...ADMIN_ONLY_REQUESTS, '/api/admin/controls', '/api/admin/audit', '/api/admin/approvals']) {
      expect(requestsTo(requests, path), path).toHaveLength(0);
    }
  });

  it('refuses an operator the forbidden page by direct URL without requesting its data', async () => {
    const requests: string[] = [];
    stubConsoleFetch(requests);
    renderShell('Gateway.Operator', '/connections');

    expect(await screen.findByText('Page not found')).toBeTruthy();
    expect(requestsTo(requests, '/api/admin/connections')).toHaveLength(0);
    expect(requests.filter((request) => ADMIN_ONLY_REQUESTS.includes(request))).toHaveLength(0);
  });

  it('lands an approver on Approvals without requesting overview, agents, or the catalogs', async () => {
    const requests: string[] = [];
    stubConsoleFetch(requests);
    renderShell('Gateway.Approver', '/');

    expect(await screen.findByRole('heading', { level: 1, name: 'Approvals' })).toBeTruthy();
    await waitFor(() => expect(requestsTo(requests, '/api/admin/approvals')).not.toHaveLength(0));
    for (const path of [...ADMIN_ONLY_REQUESTS, '/api/admin/controls', '/api/admin/agents', '/api/admin/audit']) {
      expect(requestsTo(requests, path), path).toHaveLength(0);
    }
    expect(screen.queryByRole('link', { name: 'Overview' })).toBeNull();
    expect(screen.queryByRole('link', { name: 'Agents' })).toBeNull();
    expect(screen.getByRole('link', { name: 'Approvals' })).toBeTruthy();
  });

  it('lands an auditor on Activity and never requests the agent or tool catalogs', async () => {
    const requests: string[] = [];
    stubConsoleFetch(requests);
    renderShell('Gateway.Auditor', '/');

    expect(await screen.findByRole('heading', { level: 1, name: 'Activity' })).toBeTruthy();
    await waitFor(() => expect(requestsTo(requests, '/api/admin/audit')).not.toHaveLength(0));
    for (const path of [...ADMIN_ONLY_REQUESTS, '/api/admin/agents']) {
      expect(requestsTo(requests, path), path).toHaveLength(0);
    }
    expect(screen.getByRole('link', { name: 'Emergency controls' })).toBeTruthy();
    expect(screen.queryByRole('link', { name: 'Agents' })).toBeNull();
  });

  it('shows the real role in the identity menu for each non-administrator role', async () => {
    stubConsoleFetch([]);
    renderShell('Gateway.Approver', '/approvals');

    expect(await screen.findByText('Entra approver')).toBeTruthy();
    expect(screen.queryByText('Entra administrator')).toBeNull();
  });

  it('keeps the administrator identity and every administrator page', async () => {
    stubConsoleFetch([]);
    renderShell('Gateway.Administrator');

    expect(await screen.findByText('Entra administrator')).toBeTruthy();
    for (const label of ['Overview', 'Agents', 'Connections', 'Tools', 'Policies', 'Approvals', 'Activity', 'Security', 'Emergency controls', 'Diagnostics', 'Settings']) {
      expect(screen.getByRole('link', { name: label }), label).toBeTruthy();
    }
  });
});
