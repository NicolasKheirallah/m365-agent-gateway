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
    await waitFor(() => expect(requests).toContain('/api/admin/overview'));
    expect(requests).not.toContain('/api/admin/controls');
    expect(screen.queryByRole('link', { name: 'Emergency controls' })).toBeNull();
    expect(screen.queryByRole('note', { name: 'Emergency controls are active' })).toBeNull();
  });
});
