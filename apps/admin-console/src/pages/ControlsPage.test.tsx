import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { ControlsPage } from './ControlsPage';
import type { GatewayControlsView } from '../lib/types';

const tools = [
  { name: 'm365_mail_read', title: 'Read mail', operation: 'read' as const },
  { name: 'm365_send_email', title: 'Send email', operation: 'write' as const },
];

function controlsView(overrides: Partial<GatewayControlsView> = {}): GatewayControlsView {
  return {
    frozen: false,
    readOnly: false,
    disabledTools: [],
    version: 3,
    updatedAt: '2026-12-19T10:00:00Z',
    updatedBy: 'admin-object-id',
    tools,
    ...overrides,
  };
}

function jsonResponse(body: unknown, status = 200): Promise<Response> {
  return Promise.resolve(
    new Response(JSON.stringify(body), {
      status,
      headers: { 'Content-Type': 'application/json' },
    }),
  );
}

function renderPage(canChange: boolean, onChanged = vi.fn()) {
  render(
    <FluentProvider theme={webLightTheme}>
      <ControlsPage canChange={canChange} onChanged={onChanged} />
    </FluentProvider>,
  );
  return { onChanged };
}

describe('ControlsPage', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it('shows a loading state until the current controls arrive', () => {
    vi.stubGlobal('fetch', vi.fn(() => new Promise<Response>(() => undefined)));
    renderPage(true);
    expect(screen.getByText('Loading emergency controls…')).toBeTruthy();
  });

  it('lets an administrator change controls and sends the exact payload after confirmation', async () => {
    const user = userEvent.setup();
    const puts: unknown[] = [];
    let current = controlsView();
    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        if (url === '/api/admin/controls' && init?.method === 'PUT') {
          puts.push(JSON.parse(String(init.body)));
          current = controlsView({ readOnly: true, disabledTools: ['m365_send_email'], version: 4, updatedBy: 'admin-object-id' });
          return jsonResponse(current);
        }
        if (url === '/api/admin/controls') return jsonResponse(current);
        return Promise.reject(new Error(`Unexpected fetch: ${url}`));
      }),
    );
    const { onChanged } = renderPage(true);

    await user.click(await screen.findByRole('switch', { name: 'Read-only mode' }));
    await user.click(screen.getByRole('checkbox', { name: /Send email/ }));
    await user.click(screen.getByRole('button', { name: 'Review changes…' }));

    const dialog = await screen.findByRole('dialog', { name: 'Confirm emergency controls' });
    expect(within(dialog).getByText('Read-only mode: Off → On')).toBeTruthy();
    expect(within(dialog).getByText('Disable for agents: m365_send_email')).toBeTruthy();
    expect(puts).toHaveLength(0);
    await user.click(within(dialog).getByRole('button', { name: 'Save changes' }));

    await waitFor(() => expect(puts).toHaveLength(1));
    expect(puts[0]).toEqual({ frozen: false, readOnly: true, disabledTools: ['m365_send_email'], expectedVersion: 3 });
    expect(onChanged).toHaveBeenCalledWith(expect.objectContaining({ version: 4, readOnly: true }));
    expect(await screen.findByText(/saved as version 4/)).toBeTruthy();
    expect(await screen.findByText('Version 4')).toBeTruthy();
  });

  it('shows an auditor the current state with every control read-only', async () => {
    const fetchMock = vi.fn((_input: RequestInfo | URL, _init?: RequestInit) =>
      jsonResponse(controlsView({ frozen: true, disabledTools: ['m365_send_email'] })),
    );
    vi.stubGlobal('fetch', fetchMock);
    renderPage(false);

    expect(await screen.findByRole('switch', { name: 'Freeze gateway' })).toBeDisabled();
    expect(screen.getByRole('switch', { name: 'Read-only mode' })).toBeDisabled();
    expect(screen.getByRole('checkbox', { name: /Send email/ })).toBeDisabled();
    expect(screen.queryByRole('button', { name: 'Review changes…' })).toBeNull();
    expect(screen.getByText('Read-only view. Only administrators can change emergency controls.')).toBeTruthy();
    expect(screen.getByText('On')).toBeTruthy();
    expect(fetchMock.mock.calls.every(([, init]) => !init?.method || init.method === 'GET')).toBe(true);
  });

  it('reports a 409 conflict, reloads the server state, and never resubmits the stale draft', async () => {
    const user = userEvent.setup();
    const puts: unknown[] = [];
    let current = controlsView();
    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        if (url === '/api/admin/controls' && init?.method === 'PUT') {
          puts.push(JSON.parse(String(init.body)));
          // Another administrator saved while this page was open.
          current = controlsView({ readOnly: true, version: 4, updatedBy: 'other-admin-object-id' });
          return jsonResponse(
            {
              error: 'conflict',
              code: 'version_conflict',
              message: 'Version conflict: expected 3, current version is 4. Reload and retry.',
              errors: ['Version conflict: expected 3, current version is 4. Reload and retry.'],
              warnings: [],
            },
            409,
          );
        }
        if (url === '/api/admin/controls') return jsonResponse(current);
        return Promise.reject(new Error(`Unexpected fetch: ${url}`));
      }),
    );
    renderPage(true);

    await user.click(await screen.findByRole('switch', { name: 'Freeze gateway' }));
    await user.click(screen.getByRole('button', { name: 'Review changes…' }));
    const dialog = await screen.findByRole('dialog', { name: 'Confirm emergency controls' });
    await user.click(within(dialog).getByRole('button', { name: 'Save changes' }));

    expect(await screen.findByText(/Someone else changed the emergency controls/)).toBeTruthy();
    expect(await screen.findByText('Version 4')).toBeTruthy();
    expect(screen.getByRole('switch', { name: 'Freeze gateway' })).not.toBeChecked();
    expect(screen.getByRole('switch', { name: 'Read-only mode' })).toBeChecked();
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Confirm emergency controls' })).toBeNull());
    expect(puts).toHaveLength(1);
  });
});
