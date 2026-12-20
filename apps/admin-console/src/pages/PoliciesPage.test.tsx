import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { PolicyReviewQueue } from './PoliciesPage';
import type { PolicyChangeView } from '../lib/types';

function jsonResponse(body: unknown, status = 200): Promise<Response> {
  return Promise.resolve(
    new Response(JSON.stringify(body), {
      status,
      headers: { 'Content-Type': 'application/json' },
    }),
  );
}

function change(id: string, status: PolicyChangeView['status'] = 'pending'): PolicyChangeView {
  return {
    id,
    kind: 'policy_update',
    status,
    policyId: 'pol_fixture',
    agentId: null,
    targetName: 'Fixture read-only policy',
    baseVersion: 3,
    appliedVersion: status === 'applied' ? 4 : null,
    proposedBy: 'bootstrap-admin',
    proposedAt: '2026-12-20T09:00:00Z',
    decidedBy: null,
    decidedAt: null,
    decisionComment: null,
    changeNote: 'Tighten the tool list.',
  };
}

function renderQueue(onChanged = vi.fn()) {
  render(
    <FluentProvider theme={webLightTheme}>
      <PolicyReviewQueue revision={0} onChanged={onChanged} />
    </FluentProvider>,
  );
  return onChanged;
}

describe('PolicyReviewQueue', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it('explains that saves apply immediately when two-person review is off and nothing is waiting', async () => {
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => {
      if (String(input).startsWith('/api/admin/policy-changes?')) {
        return jsonResponse({ reviewRequired: false, items: [] });
      }
      return Promise.reject(new Error(`Unexpected fetch: ${String(input)}`));
    }));

    renderQueue();

    expect(await screen.findByText(/Two-person review is off/)).toBeInTheDocument();
  });

  it('lists a pending change and loads its line diff when it is opened', async () => {
    const user = userEvent.setup();
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url.startsWith('/api/admin/policy-changes?')) {
        return jsonResponse({ reviewRequired: true, items: [change('pch_1')] });
      }
      if (url === '/api/admin/policy-changes/pch_1') {
        return jsonResponse({
          change: change('pch_1'),
          diff: {
            identical: false,
            truncated: false,
            added: 1,
            removed: 1,
            lines: [
              { kind: 'removed', text: '"tools": ["m365_user_profile"]' },
              { kind: 'added', text: '"tools": ["m365_user_profile", "m365_list_teams"]' },
            ],
          },
        });
      }
      return Promise.reject(new Error(`Unexpected fetch: ${url}`));
    }));

    renderQueue();

    expect(await screen.findByText('Fixture read-only policy')).toBeInTheDocument();
    expect(screen.getByText(/Proposed by bootstrap-admin/)).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Show diff' }));
    expect(await screen.findByText(/m365_list_teams/)).toBeInTheDocument();
  });

  it('sends the reviewer comment to the approve endpoint and reports the version it applied', async () => {
    const user = userEvent.setup();
    const onChanged = vi.fn();
    const approveBodies: string[] = [];
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url.startsWith('/api/admin/policy-changes?')) {
        return jsonResponse({ reviewRequired: true, items: [change('pch_1')] });
      }
      if (url === '/api/admin/policy-changes/pch_1/approve' && init?.method === 'POST') {
        approveBodies.push(String(init.body));
        return jsonResponse({
          success: true,
          reasonCode: 'applied',
          message: 'Change applied.',
          change: change('pch_1', 'applied'),
        });
      }
      return Promise.reject(new Error(`Unexpected fetch: ${url}`));
    }));

    renderQueue(onChanged);

    await user.type(await screen.findByLabelText('Decision comment for pch_1'), 'Matches the ticket');
    await user.click(screen.getByRole('button', { name: 'Approve' }));

    await waitFor(() => expect(onChanged).toHaveBeenCalled());
    expect(JSON.parse(approveBodies[0])).toEqual({ comment: 'Matches the ticket' });
    expect(onChanged.mock.calls[0][0]).toBe('Approved policy change pch_1 and applied it as version 4.');
  });

  it('shows the refusal reason from the server when a decision is not allowed', async () => {
    const user = userEvent.setup();
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url.startsWith('/api/admin/policy-changes?')) {
        return jsonResponse({ reviewRequired: true, items: [change('pch_1')] });
      }
      if (url === '/api/admin/policy-changes/pch_1/approve' && init?.method === 'POST') {
        return jsonResponse({
          error: 'request_rejected',
          code: 'self_approval_forbidden',
          message: 'The administrator who proposed a change cannot approve it.',
          errors: ['The administrator who proposed a change cannot approve it.'],
          warnings: [],
        }, 403);
      }
      return Promise.reject(new Error(`Unexpected fetch: ${url}`));
    }));

    const onChanged = renderQueue();

    await user.click(await screen.findByRole('button', { name: 'Approve' }));

    expect(await screen.findByText('The administrator who proposed a change cannot approve it.')).toBeInTheDocument();
    expect(onChanged).not.toHaveBeenCalled();
  });
});
