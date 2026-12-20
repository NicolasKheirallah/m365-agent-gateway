import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { FluentProvider, webLightTheme } from '@fluentui/react-components';
import { MemoryRouter } from 'react-router-dom';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { AgentsPage } from './AgentsPage';
import { AccessContext, OPERATOR_ROLE } from '../lib/access';
import type { AgentView, ConnectionView, PolicyView, ToolView } from '../lib/types';

const TENANT_ID = 'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa';
const USER_A = '3f2504e0-4f89-41d3-9a0c-0305e82c3301';
const USER_B = '6b1d4e0a-2c3f-4a5b-8c9d-0e1f2a3b4c5d';

const connection: ConnectionView = {
  id: 'conn_delegated',
  name: 'Contoso delegated',
  description: '',
  provider: 'graph',
  tenantId: TENANT_ID,
  tenantName: 'Contoso',
  clientId: 'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb',
  authenticationMode: 'delegated',
  credentialReference: '',
  effectiveCredentialReference: null,
  credentialConfigured: true,
  credentialKind: null,
  graphBaseUrl: 'https://graph.microsoft.com/v1.0',
  status: 'active',
  isSynthetic: false,
  liveVerified: false,
  simulatedDelegatedPermissions: [],
  activeAgentCount: 1,
  createdAt: '2026-12-19T10:00:00Z',
  updatedAt: '2026-12-19T10:00:00Z',
};

const policy: PolicyView = {
  id: 'pol_read',
  name: 'read-only-standard',
  description: 'Read-only mail access',
  version: 1,
  isActive: true,
  createdAt: '2026-12-19T10:00:00Z',
  createdBy: 'admin-object-id',
  updatedAt: '2026-12-19T10:00:00Z',
  updatedBy: 'admin-object-id',
  assignedAgentCount: 1,
  document: {
    schemaVersion: 1,
    description: '',
    allowedTools: ['m365_mail_read'],
    deniedTools: [],
    allowedTenants: [TENANT_ID],
    allowedAuthModes: ['delegated'],
    rules: [],
    rateLimits: {},
    approvalTtlMinutes: 15,
  },
  warnings: [],
};

const readTool: ToolView = {
  name: 'm365_mail_read',
  title: 'Read mail',
  description: 'Reads mail',
  inputSchema: {},
  outputSchema: null,
  requiredDelegatedPermissions: [],
  requiredApplicationPermissions: [],
  supportedAuthenticationModes: ['delegated'],
  operation: 'read',
  risk: 'low',
  requiresApproval: false,
  rateLimitCategory: 'standard',
  dataSensitivity: 'internal',
  provider: 'graph',
  version: '1.0.0',
  timeoutSeconds: 30,
  liveValidated: false,
};

function agentView(overrides: Partial<AgentView> = {}): AgentView {
  return {
    id: 'agt_fixture',
    name: 'Mail reader',
    description: '',
    owner: 'Finance',
    clientType: 'mcp-client',
    connectionId: connection.id,
    connectionName: connection.name,
    policyId: policy.id,
    policyName: policy.name,
    authenticationMode: 'delegated',
    allowedTools: ['m365_mail_read'],
    allowedTenants: [TENANT_ID],
    allowedUserObjectIds: [USER_A],
    entraClientId: null,
    status: 'active',
    enhancedAudit: false,
    keyPrefix: 'm365agt_fixt',
    toolCount: 1,
    delegatedPermissions: ['Mail.Read'],
    applicationPermissions: [],
    createdAt: '2026-12-19T10:00:00Z',
    updatedAt: '2026-12-19T10:00:00Z',
    lastUsedAt: null,
    keyRotatedAt: null,
    liveVerified: false,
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

// Dialogs and async API results can take longer than the one-second default when the suite runs in parallel.
const UI_TIMEOUT = { timeout: 5000 };
// Each wizard test walks six steps; the default five-second test budget is too tight when the suite runs in parallel.
const PAGE_TEST_TIMEOUT = 30_000;

interface RecordedRequest {
  method: string;
  url: string;
  body: Record<string, unknown> | null;
}

/** Serves the admin API endpoints the agents page reads and records every request it makes. */
function stubAdminApi(agent: AgentView, respondToPut: (body: Record<string, unknown>) => Promise<Response> = () => jsonResponse(agent)) {
  const requests: RecordedRequest[] = [];
  vi.stubGlobal(
    'fetch',
    vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = init?.method ?? 'GET';
      const body = init?.body ? (JSON.parse(String(init.body)) as Record<string, unknown>) : null;
      requests.push({ method, url, body });
      if (method === 'GET' && url === '/api/admin/agents') return jsonResponse([agent]);
      if (method === 'GET' && url === '/api/admin/connections') return jsonResponse([connection]);
      if (method === 'GET' && url === '/api/admin/policies') return jsonResponse([policy]);
      if (method === 'GET' && url === '/api/admin/tools') {
        return jsonResponse({ catalogVersion: 'test', liveValidation: 'none', tools: [readTool] });
      }
      if (method === 'PUT' && url === `/api/admin/agents/${agent.id}`) return respondToPut(body ?? {});
      if (method === 'POST' && url === '/api/admin/agents') {
        return jsonResponse({
          agent: agentView({ id: 'agt_created', name: String(body?.name), allowedUserObjectIds: [USER_A, USER_B] }),
          apiKey: 'm365agt_test_fixture_not_a_real_credential',
          warning: 'Store this agent API key now. It is shown once and cannot be recovered.',
        });
      }
      return Promise.reject(new Error(`Unexpected fetch: ${method} ${url}`));
    }),
  );
  return requests;
}

function renderPage() {
  render(
    <FluentProvider theme={webLightTheme}>
      <MemoryRouter>
        <AgentsPage />
      </MemoryRouter>
    </FluentProvider>,
  );
}

async function openEditor(user: ReturnType<typeof userEvent.setup>, name: string) {
  await user.click(await screen.findByRole('button', { name: `More actions for ${name}` }, UI_TIMEOUT));
  await user.click(await screen.findByRole('menuitem', { name: 'Edit' }, UI_TIMEOUT));
  return screen.findByRole('dialog', { name: `Edit ${name}` }, UI_TIMEOUT);
}

async function goToAuthenticationStep(user: ReturnType<typeof userEvent.setup>, wizard: HTMLElement) {
  await user.click(within(wizard).getByRole('button', { name: 'Next' }));
  await user.click(within(wizard).getByRole('button', { name: 'Next' }));
  await within(wizard).findByRole('heading', { name: 'Authentication' }, UI_TIMEOUT);
}

async function goToReview(user: ReturnType<typeof userEvent.setup>, wizard: HTMLElement) {
  // Bounded so that a validation stop fails the test instead of looping.
  for (let attempt = 0; attempt < 4 && within(wizard).queryByRole('button', { name: 'Next' }); attempt += 1) {
    await user.click(within(wizard).getByRole('button', { name: 'Next' }));
  }
  await within(wizard).findByRole('heading', { name: 'Review & create' }, UI_TIMEOUT);
}

describe('AgentsPage allowed user object IDs', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it('sends the parsed list when a new agent is created', async () => {
    const user = userEvent.setup();
    const requests = stubAdminApi(agentView());
    renderPage();
    await waitFor(() => expect(screen.getByRole('button', { name: 'New agent' })).toBeEnabled(), UI_TIMEOUT);

    await user.click(screen.getByRole('button', { name: 'New agent' }));
    const wizard = await screen.findByRole('dialog', { name: 'Register an agent' }, UI_TIMEOUT);
    await user.type(within(wizard).getByLabelText(/Display name/), 'Finance reporting bot');
    await goToAuthenticationStep(user, wizard);

    await user.click(within(wizard).getByLabelText('Allowed user object IDs'));
    await user.paste(`${USER_A.toUpperCase()}, ${USER_B}\n${USER_A}`);
    await user.click(within(wizard).getByRole('button', { name: 'Add users' }));
    const listed = within(wizard).getByRole('list', { name: 'Listed user object IDs' });
    expect(within(listed).getAllByRole('listitem').map((item) => item.textContent)).toEqual([
      expect.stringContaining(USER_A),
      expect.stringContaining(USER_B),
    ]);
    expect(within(wizard).getByText('Added 2 user object IDs. 1 duplicate ignored.')).toBeTruthy();

    await goToReview(user, wizard);
    await user.click(within(wizard).getByRole('button', { name: 'Create agent & issue key' }));

    // The request body is the contract under test. The one-time key dialog that follows is checked by the
    // Playwright wizard test in a real browser; under jsdom it does not reliably mount in the same test.
    await waitFor(() => expect(requests.some((request) => request.method === 'POST')).toBe(true), UI_TIMEOUT);
    const post = requests.find((request) => request.method === 'POST');
    expect(post?.body).toEqual(
      expect.objectContaining({
        name: 'Finance reporting bot',
        connectionId: connection.id,
        allowedUserObjectIds: [USER_A, USER_B],
      }),
    );
  }, PAGE_TEST_TIMEOUT);

  it('rejects entries that are not GUIDs and adds none of them', async () => {
    const user = userEvent.setup();
    const requests = stubAdminApi(agentView());
    renderPage();
    await waitFor(() => expect(screen.getByRole('button', { name: 'New agent' })).toBeEnabled(), UI_TIMEOUT);

    await user.click(screen.getByRole('button', { name: 'New agent' }));
    const wizard = await screen.findByRole('dialog', { name: 'Register an agent' }, UI_TIMEOUT);
    await user.type(within(wizard).getByLabelText(/Display name/), 'Finance reporting bot');
    await goToAuthenticationStep(user, wizard);

    await user.click(within(wizard).getByLabelText('Allowed user object IDs'));
    await user.paste(`${USER_A} jane.doe@contoso.example`);
    await user.click(within(wizard).getByRole('button', { name: 'Add users' }));

    expect(await within(wizard).findByText(/Nothing was added\./, undefined, UI_TIMEOUT)).toBeTruthy();
    expect(within(wizard).getByText(/“jane\.doe@contoso\.example”/)).toBeTruthy();
    expect(within(wizard).queryByRole('list', { name: 'Listed user object IDs' })).toBeNull();
    expect(requests.some((request) => request.method === 'POST')).toBe(false);
  }, PAGE_TEST_TIMEOUT);

  it('omits the list from an edit that leaves it untouched', async () => {
    const user = userEvent.setup();
    const requests = stubAdminApi(agentView(), () => jsonResponse(agentView()));
    renderPage();
    const wizard = await openEditor(user, 'Mail reader');

    await goToAuthenticationStep(user, wizard);
    expect(within(wizard).getByRole('list', { name: 'Listed user object IDs' })).toHaveTextContent(USER_A);
    await goToReview(user, wizard);
    await user.click(within(wizard).getByRole('button', { name: 'Save changes' }));

    await waitFor(() => expect(requests.some((request) => request.method === 'PUT')).toBe(true), UI_TIMEOUT);
    const put = requests.find((request) => request.method === 'PUT');
    expect(put?.body).toEqual(expect.objectContaining({ name: 'Mail reader', connectionId: connection.id }));
    expect(put?.body).not.toHaveProperty('allowedUserObjectIds');
  }, PAGE_TEST_TIMEOUT);

  it('sends an explicit empty list when an edit clears a stored list', async () => {
    const user = userEvent.setup();
    const requests = stubAdminApi(agentView(), () => jsonResponse(agentView({ allowedUserObjectIds: [] })));
    renderPage();
    const wizard = await openEditor(user, 'Mail reader');

    await goToAuthenticationStep(user, wizard);
    await user.click(within(wizard).getByRole('button', { name: `Remove ${USER_A}` }));
    expect(within(wizard).getByText(/Saving with an empty list removes that restriction/)).toBeTruthy();
    await goToReview(user, wizard);
    expect(within(wizard).getByText(/Saving with an empty list removes the per-agent user restriction/)).toBeTruthy();
    await user.click(within(wizard).getByRole('button', { name: 'Save and remove user restriction' }));

    await waitFor(() => expect(requests.some((request) => request.method === 'PUT')).toBe(true), UI_TIMEOUT);
    const put = requests.find((request) => request.method === 'PUT');
    expect(put?.body?.allowedUserObjectIds).toEqual([]);
    expect(await screen.findByText(/The per-agent user restriction was removed/, undefined, UI_TIMEOUT)).toBeTruthy();
  }, PAGE_TEST_TIMEOUT);

  it('shows the server validation error, keeps the edited list, and does not report success', async () => {
    const user = userEvent.setup();
    const requests = stubAdminApi(agentView(), () =>
      jsonResponse(
        {
          error: 'validation_failed',
          message: 'The agent could not be updated.',
          errors: ['AllowedUserObjectIds must contain only Entra user object IDs (GUIDs).'],
        },
        400,
      ),
    );
    renderPage();
    const wizard = await openEditor(user, 'Mail reader');

    await goToAuthenticationStep(user, wizard);
    await user.click(within(wizard).getByLabelText('Allowed user object IDs'));
    await user.paste(USER_B);
    await user.click(within(wizard).getByRole('button', { name: 'Add users' }));
    await goToReview(user, wizard);
    await user.click(within(wizard).getByRole('button', { name: 'Save changes' }));

    expect(await within(wizard).findByText('AllowedUserObjectIds must contain only Entra user object IDs (GUIDs).', undefined, UI_TIMEOUT)).toBeTruthy();
    expect(within(wizard).getByText(USER_B)).toBeTruthy();
    expect(within(wizard).getByRole('button', { name: 'Save changes' })).toBeEnabled();
    expect(requests.filter((request) => request.method === 'PUT')).toHaveLength(1);
    expect(screen.queryByText(/Updated Mail reader/)).toBeNull();
  }, PAGE_TEST_TIMEOUT);
});

describe('AgentsPage role access', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it('lets an operator disable an agent but offers no create, edit, rotate, or revoke action', async () => {
    const user = userEvent.setup();
    const requests = stubAdminApi(agentView({ status: 'active' }));
    render(
      <FluentProvider theme={webLightTheme}>
        <MemoryRouter>
          <AccessContext.Provider value={OPERATOR_ROLE}>
            <AgentsPage />
          </AccessContext.Provider>
        </MemoryRouter>
      </FluentProvider>,
    );

    await user.click(await screen.findByRole('button', { name: 'More actions for Mail reader' }, UI_TIMEOUT));
    expect(await screen.findByRole('menuitem', { name: 'Disable' }, UI_TIMEOUT)).toBeTruthy();
    for (const name of ['Edit', 'Rotate key', 'Revoke']) {
      expect(screen.queryByRole('menuitem', { name })).toBeNull();
    }
    expect(screen.queryByRole('button', { name: 'New agent' })).toBeNull();
    // Only the registry is read. Connections, policies, tools, and audit need administrator or auditor access.
    const reads = requests.filter((request) => request.method === 'GET').map((request) => request.url);
    expect(reads).toEqual(['/api/admin/agents']);
  }, PAGE_TEST_TIMEOUT);
});
