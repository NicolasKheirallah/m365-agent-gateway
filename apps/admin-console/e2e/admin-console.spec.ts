import { expect, test, type Page } from '@playwright/test';
import AxeBuilder from '@axe-core/playwright';
import { readFile } from 'node:fs/promises';
import { E2E_ADMIN_KEY, E2E_BASE_URL, goTo, login } from './fixtures';
import { clearPendingApprovalsViaAdminApi, createPendingApprovalViaMcp } from './mcp-helpers';

test.describe('Agent Gateway admin console', () => {
  test('signs in with an isolated admin key, renders overview provenance, and opens command palette', async ({ page }) => {
    await login(page);
    await expect(page.getByText('Synthetic demo data', { exact: true }).first()).toBeVisible();
    await expect(page.getByRole('note', { name: 'Data provenance' })).toContainText('Synthetic demo data');
    await expect(page.getByRole('note', { name: 'Data provenance' })).toContainText('never contact Microsoft Graph');
    await expect(page.getByText('Gateway ready')).toBeVisible();
    const activeAgents = page.locator('.metric-card').filter({ hasText: 'Active agents' });
    await expect(activeAgents.locator('.metric-value')).toHaveText('2');
    await expect(page.getByText('Microsoft-billed usage')).toBeVisible();
    await expect(page.getByText('Not metered', { exact: true })).toBeVisible();
    await expect(page.getByText('Gateway counters are local throughput only.')).toBeVisible();
    await expect(page.getByText(E2E_ADMIN_KEY)).toHaveCount(0);

    // Command palette is keyboard accessible and navigates on Enter.
    await page.keyboard.press('Control+k');
    const palette = page.getByRole('dialog', { name: 'Command palette' });
    await expect(palette).toBeVisible();
    const search = page.getByLabel('Search commands');
    await expect(search).toBeFocused();
    await search.fill('Agents');
    await expect(page.getByRole('option', { name: /Agents/ }).first()).toHaveAttribute('aria-selected', 'true');
    await page.keyboard.press('Enter');
    await expect(page).toHaveURL(/\/admin\/agents$/);
    await expect(page.getByRole('heading', { level: 1, name: 'Agents' })).toBeVisible();
    await expect(page.locator('.page-description')).toContainText('Register agents, bind each to one connection and policy');
  });

  test('navigates every administration view and switches between light and dark Fluent themes', async ({ page }) => {
    const pageErrors: string[] = [];
    page.on('pageerror', (error) => pageErrors.push(error.message));
    await login(page);

    const views: Array<[string, RegExp]> = [
      ['Agents', /Register agents, bind each to one connection and policy/],
      ['Connections', /Connect Microsoft 365 tenants with explicit authentication modes/],
      ['Tools', /Explore the reviewed Microsoft 365 capabilities/],
      ['Policies', /Author deny-by-default access policies/],
      ['Approvals', /Review sensitive writes before they run/],
      ['Activity', /Investigate authentication, policy, approval, and tool events/],
      ['Security', /Review security findings, permission exposure, credential readiness/],
      ['Emergency controls', /Freeze agent tool calls, switch agents to read-only/],
      ['Diagnostics', /Review what this deployment runs/],
      ['Settings', /Review effective deployment settings/],
      ['Overview', /Monitor gateway health, connection provenance/],
    ];
    for (const [label, description] of views) {
      await goTo(page, label);
      await expect(page.getByRole('heading', { level: 1, name: label })).toBeVisible();
      await expect(page.locator('.page-header .page-description')).toContainText(description);
    }

    await expect(page.locator('html')).toHaveAttribute('data-theme', 'light');
    await page.getByRole('button', { name: 'Switch to dark theme' }).click();
    await expect(page.locator('html')).toHaveAttribute('data-theme', 'dark');
    await expect(page.getByRole('button', { name: 'Switch to light theme' })).toBeVisible();
    await page.getByRole('button', { name: 'Switch to light theme' }).click();
    await expect(page.locator('html')).toHaveAttribute('data-theme', 'light');
    expect(pageErrors).toEqual([]);
  });

  test('creates an agent through the guided wizard, reveals its key once, rotates, disables, re-enables, and revokes it', async ({ page }) => {
    await login(page);
    await goTo(page, 'Agents');
    await page.getByRole('button', { name: 'New agent' }).first().click();
    const wizard = page.getByRole('dialog', { name: 'Register an agent' });
    await expect(wizard).toBeVisible();
    await expect(wizard.getByRole('heading', { name: 'Agent profile' })).toBeVisible();

    await page.getByLabel(/Display name/).fill('E2E Governance Agent');
    await page.getByLabel('Owner team').fill('Platform Governance');
    await page.getByLabel('Purpose').fill('Created by the automated browser test to inspect only read tools.');
    await wizard.getByRole('button', { name: 'Next' }).click();

    await expect(wizard.getByRole('heading', { name: 'Client configuration' })).toBeVisible();
    await expect(page.getByLabel('Client type')).toHaveValue('mcp-client');
    await wizard.getByRole('button', { name: 'Next' }).click();

    await expect(wizard.getByRole('heading', { name: 'Authentication' })).toBeVisible();
    await expect(wizard).toContainText('Synthetic delegated (mock)');
    await expect(wizard).toContainText('Contoso (Synthetic)');
    const syntheticUserId = '3f2504e0-4f89-41d3-9a0c-0305e82c3301';
    await page.getByLabel('Allowed user object IDs').fill(syntheticUserId);
    await wizard.getByRole('button', { name: 'Add users' }).click();
    await expect(wizard.getByRole('list', { name: 'Listed user object IDs' })).toContainText(syntheticUserId);
    await wizard.getByRole('button', { name: 'Next' }).click();

    await expect(wizard.getByRole('heading', { name: 'Tenant access & tools' })).toBeVisible();
    await expect(wizard.getByText('9 selected')).toBeVisible();
    await expect(wizard).toContainText('Tools outside the selected policy or the connection mode are disabled with the reason shown.');
    await wizard.getByRole('button', { name: 'Next' }).click();

    await expect(wizard.getByRole('heading', { name: 'Policy & audit' })).toBeVisible();
    await expect(wizard).toContainText('read-only-standard');
    await wizard.getByRole('button', { name: 'Next' }).click();

    await expect(wizard.getByRole('heading', { name: 'Review & create' })).toBeVisible();
    await expect(wizard).toContainText('Effective tool scope');
    await expect(wizard).toContainText('E2E Governance Agent');
    await wizard.getByRole('button', { name: 'Create agent & issue key' }).click();

    const secretDialog = page.getByRole('dialog', { name: 'One-time agent API key' });
    await expect(secretDialog).toBeVisible();
    const firstKey = await secretDialog.getByLabel('New agent API key').inputValue();
    expect(firstKey).toMatch(/^m365agt_/);
    expect(firstKey).not.toContain(E2E_ADMIN_KEY);
    await secretDialog.getByRole('button', { name: 'Copy key' }).click();
    await expect(secretDialog.getByRole('button', { name: 'Copied' })).toBeVisible();
    await secretDialog.getByRole('button', { name: 'I have stored this key' }).click();
    await expect(secretDialog).toHaveCount(0);
    await expect(page.getByText(firstKey)).toHaveCount(0);

    await page.getByLabel('Search agents').fill('E2E Governance Agent');
    const row = page.locator('tbody tr').filter({ hasText: 'E2E Governance Agent' });
    await expect(row).toHaveCount(1);
    await expect(row).toContainText('Active');
    await expect(row).toContainText('9 assigned tools');
    await expect(row).not.toContainText(firstKey.slice(8, 30));

    await row.getByRole('button', { name: 'View details for E2E Governance Agent' }).click();
    await expect(page.locator('.agent-details')).toContainText('3f2504e0-4f89-41d3-9a0c-0305e82c3301');
    await expect(page.locator('.agent-details')).toContainText('Not applied to this connection');
    await page.getByRole('button', { name: 'Close agent details' }).click();

    const rowAction = async (name: string) => {
      await row.getByRole('button', { name: /More actions for E2E Governance Agent/ }).click();
      await page.getByRole('menuitem', { name, exact: true }).click();
    };

    // Rotate the key: the replacement is new, shown once, and the previous raw key is never displayed.
    await rowAction('Rotate key');
    const confirm = page.getByRole('dialog', { name: 'Confirm agent action' });
    await expect(confirm).toContainText('The current key stops working immediately.');
    await confirm.getByRole('button', { name: 'Rotate key' }).click();
    await expect(secretDialog).toBeVisible();
    const rotatedKey = await secretDialog.getByLabel('New agent API key').inputValue();
    expect(rotatedKey).toMatch(/^m365agt_/);
    expect(rotatedKey).not.toBe(firstKey);
    await secretDialog.getByRole('button', { name: 'I have stored this key' }).click();
    await expect(page.getByText(rotatedKey)).toHaveCount(0);

    await rowAction('Disable');
    await confirm.getByRole('button', { name: 'Disable agent' }).click();
    await expect(page.getByText(/Disabled E2E Governance Agent/)).toBeVisible();
    await expect(row).toContainText('Disabled');
    await rowAction('Enable');
    await confirm.getByRole('button', { name: 'Enable agent' }).click();
    await expect(page.getByText(/Enabled E2E Governance Agent/)).toBeVisible();
    await expect(row).toContainText('Active');

    await rowAction('Revoke');
    await expect(confirm).toContainText('This is terminal.');
    await confirm.getByRole('button', { name: 'Revoke permanently' }).click();
    await expect(page.getByText(/Revoked E2E Governance Agent/)).toBeVisible();
    await expect(row).toContainText('Revoked');
    await row.getByRole('button', { name: /More actions for E2E Governance Agent/ }).click();
    await expect(page.getByRole('menuitem', { name: 'Edit' })).toHaveAttribute('aria-disabled', 'true');
    await expect(page.getByRole('menuitem', { name: 'Rotate key' })).toHaveAttribute('aria-disabled', 'true');
    await page.keyboard.press('Escape');
  });

  test('tool explorer validates arguments against the real schema without executing a tool', async ({ page }) => {
    await login(page);
    await goTo(page, 'Tools');
    await expect(page.getByText('Static catalog · no live validation claim.')).toBeVisible();

    await page.getByRole('button', { name: /Get signed-in user profile/ }).click();
    await page.getByRole('tab', { name: 'Test arguments' }).click();
    const validateButton = page.getByRole('button', { name: 'Validate arguments' });
    await expect(page.getByRole('tab', { name: 'Contract' })).toHaveAttribute('aria-selected', 'false');
    await validateButton.click();
    await expect(page.getByText('Valid input for this schema.')).toBeVisible();
    await expect(page.getByText(/No tool was executed/).last()).toBeVisible();

    await page.getByRole('button', { name: /Send email/ }).click();
    await expect(page.getByRole('heading', { name: 'Send email (approval required)' })).toBeVisible();
    await page.getByRole('tab', { name: 'Test arguments' }).click();
    await page.getByLabel(/Example arguments/).fill('{}');
    await validateButton.click();
    await expect(page.getByText('Invalid input for this schema.')).toBeVisible();
    await expect(page.getByText(/Invalid input for this schema\./).locator('..')).toContainText(/to|required/i);

    await page.getByLabel(/Example arguments/).fill('{"to":["not-an-email"],"subject":"Hello"}');
    await validateButton.click();
    await expect(page.getByText('Invalid input for this schema.')).toBeVisible();
    await page.getByRole('tab', { name: 'Schemas' }).click();
    await expect(page.getByRole('heading', { name: 'Input schema' })).toBeVisible();
    await expect(page.getByRole('heading', { name: 'Output schema' })).toBeVisible();
  });

  test('policy builder has accessible tabs, simulates allow and approval decisions, and saves an immutable version', async ({ page }) => {
    await login(page);
    await goTo(page, 'Policies');
    await expect(page.locator('.page-description')).toContainText('Author deny-by-default access policies');

    // Roving-tab keyboard navigation: Arrow/Home/End move focus and selection together.
    await page.getByRole('tab', { name: 'Builder' }).focus();
    await page.keyboard.press('ArrowRight');
    await expect(page.getByRole('tab', { name: 'Simulation' })).toBeFocused();
    await expect(page.getByRole('tab', { name: 'Simulation' })).toHaveAttribute('aria-selected', 'true');
    await page.keyboard.press('End');
    await expect(page.getByRole('tab', { name: 'JSON' })).toHaveAttribute('aria-selected', 'true');
    await page.keyboard.press('Home');
    await expect(page.getByRole('tab', { name: 'Builder' })).toHaveAttribute('aria-selected', 'true');

    await page.getByRole('button', { name: /read-only-standard/ }).click();
    await expect(page.getByRole('heading', { name: 'Access scope' })).toBeVisible();
    await expect(page.getByText('Local pre-check passed')).toBeVisible();
    await page.getByRole('tab', { name: 'Simulation' }).click();
    await expect(page.getByText('Simulation evaluates the saved active policy.')).toBeVisible();
    await page.getByRole('button', { name: 'Run simulation' }).click();
    await expect(page.locator('.decision-card')).toContainText('Allowed');
    await expect(page.locator('.decision-card')).toContainText(/allowed/i);
    await expect(page.getByText(/No tool is executed/).first()).toBeVisible();

    // A write tool is not assigned to the read-only agent and is denied by policy.
    await page.getByLabel('Tool').click();
    await page.getByRole('option', { name: /Send email/ }).click();
    await page.getByRole('button', { name: 'Run simulation' }).click();
    await expect(page.locator('.decision-card')).toContainText('Denied');
    await expect(page.locator('.decision-card')).toContainText('tool_not_assigned_to_agent');

    // Standard policy requires approval for the write; simulation creates nothing.
    await page.getByRole('button', { name: /standard-with-approvals/ }).click();
    await page.getByLabel('Tool').click();
    await page.getByRole('option', { name: /Send email/ }).click();
    await page.getByRole('button', { name: 'Run simulation' }).click();
    await expect(page.locator('.decision-card')).toContainText('Approval would be required');
    await expect(page.locator('.decision-card')).toContainText('require_approval');
    await expect(page.locator('.decision-card')).toContainText('Nothing was created by this simulation.');

    // Edit the standard policy: blocked rules surface in the builder, and JSON errors never save.
    await page.getByRole('tab', { name: 'Builder' }).click();
    const ruleId = page.getByLabel('Rule ID').first();
    await ruleId.fill('bad id!');
    await expect(page.getByText(/Local pre-check · 1 blocking issue/)).toBeVisible();
    await expect(page.locator('.validation-summary')).toContainText('Rule “bad id!” needs an id of 1–80 letters, digits, “-”, or “_”.');
    await ruleId.fill('allow-reads');

    await page.getByRole('tab', { name: 'JSON' }).click();
    const editor = page.getByLabel('Document (JSON)');
    expect(await editor.inputValue()).toContain('"schemaVersion": 1');
    const original = await editor.inputValue();
    await editor.fill('{ broken');
    await page.getByRole('button', { name: /Save as version 2/ }).click();
    await expect(page.getByText(/not valid JSON/)).toBeVisible();
    await expect(page.getByRole('button', { name: /Save as version 2/ })).toBeVisible();

    const next = original.replace('"approvalTtlMinutes": 15', '"approvalTtlMinutes": 20');
    expect(next).not.toBe(original);
    await editor.fill(next);
    await page.getByLabel(/Change note for version 2/).fill('E2E: extend approval review window to twenty minutes.');
    await page.getByRole('button', { name: 'Save as version 2' }).click();
    await expect(page.getByText(/Saved standard-with-approvals as version 2/)).toBeVisible();
    await expect(page.getByText('Version 2', { exact: true }).first()).toBeVisible();

    await page.getByRole('tab', { name: 'History' }).click();
    await expect(page.locator('.history-item')).toHaveCount(2);
    await expect(page.locator('.history-item').first()).toContainText('Version 2');
    await expect(page.locator('.history-item').first()).toContainText('extend approval review window');
    await expect(page.locator('.history-item').nth(1)).toContainText('Version 1');
  });

  test('connection form creates a Graph connection that remains unconfigured until credentials exist out of band', async ({ page }) => {
    await login(page);
    await goTo(page, 'Connections');
    await page.getByRole('button', { name: 'New Graph connection' }).first().click();
    const dialog = page.getByRole('dialog', { name: 'Create Graph connection' });
    await expect(dialog).toBeVisible();
    await page.getByLabel(/Display name/).fill('E2E Graph Fixture');
    await page.getByLabel('Tenant display name').fill('E2E Test Tenant');
    await page.getByLabel(/Tenant ID/).fill('99999999-9999-4999-8999-999999999999');
    await page.getByLabel(/Gateway app client ID/).fill('88888888-8888-4888-8888-888888888888');
    await page.getByLabel(/Authentication mode/).click();
    await expect(page.getByRole('option', { name: /Delegated · opt-in authorization-code/ })).toBeVisible();
    await page.getByRole('option', { name: /Application permissions/ }).click();
    await dialog.getByRole('button', { name: 'Create connection' }).click();
    await expect(page.getByText(/Created E2E Graph Fixture/)).toBeVisible();
    const card = page.locator('.connection-card').filter({ hasText: 'E2E Graph Fixture' });
    const detail = page.locator('.connection-detail');
    await expect(card).toContainText('Not configured');
    await expect(card).toContainText('Live unverified');
    await expect(card).toContainText('Application permissions');
    await expect(detail).toContainText('Credential readiness');
    await expect(detail).toContainText('Not configured');
    await detail.getByRole('button', { name: 'Test configuration' }).click();
    await expect(page.getByText(/No server-side client credential is configured/).first()).toBeVisible();
    await detail.getByRole('button', { name: 'Disable' }).click();
    await expect(card).toContainText('Disabled');
    await detail.getByRole('button', { name: 'Enable' }).click();
    await expect(card).toContainText('Active');
    await detail.getByRole('button', { name: 'Edit details' }).click();
    const editDialog = page.getByRole('dialog', { name: 'Edit connection details' });
    await editDialog.getByLabel('Tenant display name').fill('E2E Test Tenant (renamed)');
    await editDialog.getByRole('button', { name: 'Save changes' }).click();
    await expect(detail).toContainText('E2E Test Tenant (renamed)');
  });

  test('activity audit chain verifies and event inspection exposes metadata and hashes', async ({ page }) => {
    await login(page);
    await goTo(page, 'Activity');
    await expect(page.getByText('Audit chain verified.').first()).toBeVisible();
    const inspect = page.getByRole('button', { name: /Inspect audit event/ }).first();
    await expect(inspect).toBeVisible();
    await inspect.click();
    await expect(page.getByRole('heading', { name: /Audit event #/ })).toBeVisible();
    await expect(page.getByText('Previous hash', { exact: true })).toBeVisible();
    await expect(page.getByText('Event hash', { exact: true })).toBeVisible();
    await page.getByRole('button', { name: 'Close event details' }).click();
    await expect(page.getByRole('heading', { name: /Audit event #/ })).toHaveCount(0);

    await page.getByRole('button', { name: 'Verify hash chain' }).click();
    await expect(page.getByText('Audit chain verified.').first()).toBeVisible();

    await expect(page.getByRole('button', { name: 'Clear filters' })).toBeDisabled();
    const downloadPromise = page.waitForEvent('download');
    await page.getByRole('button', { name: 'Export JSON' }).click();
    const download = await downloadPromise;
    expect(download.suggestedFilename()).toMatch(/^m365-audit-export-\d{8}T\d{6}Z\.json$/);
    const downloadPath = await download.path();
    expect(downloadPath).not.toBeNull();
    const exported = JSON.parse(await readFile(downloadPath!, 'utf8')) as {
      formatVersion: number;
      maxRows: number;
      exported: number;
      totalMatching: number;
      items: unknown[];
    };
    expect(exported.formatVersion).toBe(1);
    expect(exported.maxRows).toBe(5000);
    expect(exported.items.length).toBe(exported.exported);
    expect(exported.totalMatching).toBeGreaterThanOrEqual(exported.exported);
    await expect(page.getByText(/Exported audit metadata as m365-audit-export-/)).toBeVisible();
  });

  test('security findings, diagnostics matrix, and settings disclosures are visible and read-only', async ({ page }) => {
    await login(page);
    await goTo(page, 'Security');
    await expect(page.getByText('Synthetic demo data is active')).toBeVisible();
    await expect(page.getByText('No high-severity findings').first()).toBeVisible();
    await expect(page.getByText(/Local pre-check/)).toHaveCount(0);
    await page.getByRole('button', { name: 'Verify audit chain' }).click();
    await expect(page.getByText('Hash chain verified just now')).toBeVisible();
    await expect(page.getByText('Synthetic delegated (mock)').first()).toBeVisible();
    await expect(page.getByText('Not live verified').first()).toBeVisible();
    await expect(page.getByRole('heading', { name: 'Delegated sessions (Mode A)' })).toBeVisible();
    await expect(page.getByText('No delegated sessions')).toBeVisible();
    await expect(page.getByRole('button', { name: 'Get sign-in link' })).toBeDisabled();

    await goTo(page, 'Diagnostics');
    await expect(page.locator('.matrix-table')).toBeVisible();
    await expect(page.locator('.matrix-table')).toContainText('Interactive delegated Mode A OAuth');
    await expect(page.locator('.matrix-table')).toContainText(/Reference live validated/i);
    await expect(page.locator('.matrix-table')).toContainText(/Reference partially live validated/i);
    await expect(page.locator('.matrix-table')).toContainText('Not implemented');
    await expect(page.locator('.matrix-table')).toContainText(/exercised by automated tests/i);
    await expect(page.getByText('Maintainer live validation does not replace your deployment check.')).toBeVisible();
    await expect(page.getByText(/Broader Teams workflows beyond one channel message, Work IQ, MFA\/CA denial paths, and other tenants remain live-unverified/)).toBeVisible();

    await goTo(page, 'Settings');
    await expect(page.getByText('Read-only runtime settings.')).toBeVisible();
    await expect(page.getByText('Cost metering & disclosure')).toBeVisible();
    await expect(page.getByText('Metering mode')).toBeVisible();
    await expect(page.getByText('not_configured')).toBeVisible();
    await expect(page.getByText('Gateway__DataDirectory')).toBeVisible();
    await page.getByRole('button', { name: 'Copy name' }).first().click();
    await expect(page.getByRole('button', { name: 'Copied' }).first()).toBeVisible();
  });

  test('approval review decrypts exact arguments, records rejection, then approves a fresh request', async ({ page }) => {
    await clearPendingApprovalsViaAdminApi();
    const rejected = await createPendingApprovalViaMcp();
    await login(page);
    await goTo(page, 'Approvals');
    await expect(page.locator('.approval-list-item')).toHaveCount(1);
    const detail = page.locator('.approval-detail');
    await expect(detail).toContainText(rejected.id);
    await expect(detail.locator('.arguments-code')).toContainText(rejected.subject);
    await expect(detail.locator('.arguments-code')).toContainText(rejected.recipient);
    await expect(detail).toContainText('Exact arguments submitted');
    await expect(detail).toContainText('hash');
    await expect(detail.locator('.argument-body')).toContainText('No real email is sent.');

    await page.getByRole('button', { name: 'Reject…' }).click();
    const rejectDialog = page.getByRole('dialog', { name: 'Confirm rejection' });
    await expect(rejectDialog).toBeVisible();
    await rejectDialog.getByLabel(/Reason for rejection/).fill('Recipient is outside the approved audience.');
    await rejectDialog.getByRole('button', { name: 'Record rejection' }).click();
    await expect(page.getByText(new RegExp(`Rejected ${rejected.id}`))).toBeVisible();
    await expect(page.getByText('No approvals are waiting')).toBeVisible();
    const history = page.locator('.history-panel');
    await expect(history).toContainText('Rejected');
    await expect(history).toContainText('Recipient is outside the approved audience.');

    const approved = await createPendingApprovalViaMcp();
    await page.getByRole('button', { name: 'Refresh current data' }).click();
    await expect(page.locator('.approval-list-item')).toHaveCount(1);
    await expect(page.locator('.approval-detail')).toContainText(approved.subject);
    await expect(page.locator('.approval-detail')).not.toContainText('Recipient is outside the approved audience.');
    await page.getByRole('button', { name: 'Approve…' }).click();
    const approveDialog = page.getByRole('dialog', { name: 'Confirm approval' });
    await approveDialog.getByLabel(/Approval comment/).fill('Reviewed recipient and synthetic content.');
    await approveDialog.getByRole('button', { name: 'Record approval' }).click();
    await expect(page.getByText(new RegExp(`Approved ${approved.id}`))).toBeVisible();
    await expect(history).toContainText('Approved');
    await expect(history).toContainText('Awaiting agent retry');
    await expect(history).toContainText('Reviewed recipient and synthetic content.');
  });

  test('emergency controls turn read-only on, show the banner on every page, and restore the state', async ({ page }) => {
    await login(page);
    const banner = page.getByRole('note', { name: 'Emergency controls are active' });
    await expect(banner).toHaveCount(0);
    try {
      await goTo(page, 'Emergency controls');
      const dialog = page.getByRole('dialog', { name: 'Confirm emergency controls' });
      await page.getByRole('switch', { name: 'Read-only mode' }).click();
      await page.getByRole('button', { name: 'Review changes…' }).click();
      await expect(dialog).toContainText('Read-only mode: Off → On');
      await dialog.getByRole('button', { name: 'Save changes' }).click();
      await expect(page.getByText(/saved as version \d+\./)).toBeVisible();
      await expect(banner).toContainText('Read-only mode: agents cannot run write tools.');

      await goTo(page, 'Overview');
      await expect(banner).toBeVisible();
      await expect(banner.getByRole('link', { name: 'Review emergency controls' })).toBeVisible();

      await goTo(page, 'Emergency controls');
      await page.getByRole('switch', { name: 'Read-only mode' }).click();
      await page.getByRole('button', { name: 'Review changes…' }).click();
      await expect(dialog).toContainText('Read-only mode: On → Off');
      await dialog.getByRole('button', { name: 'Save changes' }).click();
      await expect(banner).toHaveCount(0);
    } finally {
      // The gateway instance is shared by every test in this run, so leave it with no controls active.
      await restoreEmergencyControlsViaAdminApi();
    }
  });

  test('has no automatically detectable WCAG A or AA violations on core surfaces', async ({ page }) => {
    await page.goto('/admin/');
    await expect(page.getByRole('heading', { name: 'Administration console' })).toBeVisible();
    await assertNoAxeViolations(page, 'sign in');
    await login(page);
    await assertNoAxeViolations(page, 'overview');
    await goTo(page, 'Agents');
    await assertNoAxeViolations(page, 'agents');
    await goTo(page, 'Connections');
    await assertNoAxeViolations(page, 'connections');
    await goTo(page, 'Tools');
    await assertNoAxeViolations(page, 'tools');
    await goTo(page, 'Policies');
    await assertNoAxeViolations(page, 'policies');
    await page.getByRole('button', { name: /read-only-standard/ }).click();
    await assertNoAxeViolations(page, 'policies builder');
    await goTo(page, 'Approvals');
    await assertNoAxeViolations(page, 'approvals');
    await goTo(page, 'Activity');
    await assertNoAxeViolations(page, 'activity');
    await goTo(page, 'Security');
    await assertNoAxeViolations(page, 'security');
    await goTo(page, 'Diagnostics');
    await assertNoAxeViolations(page, 'diagnostics');
    await goTo(page, 'Settings');
    await assertNoAxeViolations(page, 'settings');
    await goTo(page, 'Emergency controls');
    await assertNoAxeViolations(page, 'emergency controls');
  });

  test('mobile layout keeps navigation reachable without page-level horizontal overflow', async ({ page }) => {
    await page.setViewportSize({ width: 390, height: 844 });
    await login(page);
    await expectNoPageOverflow(page, 'overview');
    const nav = page.locator('#primary-navigation');
    const openNav = page.getByRole('button', { name: 'Open navigation' });
    await expect(nav).toHaveAttribute('inert');
    await openNav.click();
    await expect(nav).toHaveClass(/open/);
    await expect(nav).not.toHaveAttribute('inert');
    await expect(page.getByRole('button', { name: 'Close navigation' })).toBeFocused();
    await page.keyboard.press('Escape');
    await expect(nav).not.toHaveClass(/open/);
    await expect(nav).toHaveAttribute('inert');
    await expect(openNav).toBeFocused();
    await goTo(page, 'Agents');
    await expect(page.getByRole('heading', { level: 1, name: 'Agents' })).toBeVisible();
    await expect(page.getByRole('button', { name: 'New agent' })).toBeVisible();
    await expectNoPageOverflow(page, 'agents');
    await goTo(page, 'Connections');
    await expectNoPageOverflow(page, 'connections');
    await goTo(page, 'Policies');
    await page.getByRole('tab', { name: 'JSON' }).click();
    await expect(page.getByLabel('Document (JSON)')).toBeVisible();
    await expectNoPageOverflow(page, 'policies');
    await goTo(page, 'Security');
    await expectNoPageOverflow(page, 'security');
    await goTo(page, 'Settings');
    await expect(page.getByText('Read-only runtime settings.')).toBeVisible();
    await expectNoPageOverflow(page, 'settings');
  });
});

async function restoreEmergencyControlsViaAdminApi(): Promise<void> {
  const headers = { Authorization: `Bearer ${E2E_ADMIN_KEY}`, 'Content-Type': 'application/json' };
  const current = await fetch(`${E2E_BASE_URL}/api/admin/controls`, { headers });
  if (!current.ok) throw new Error(`Could not read emergency controls: HTTP ${current.status}`);
  const state = (await current.json()) as { frozen: boolean; readOnly: boolean; disabledTools: string[]; version: number };
  if (!state.frozen && !state.readOnly && state.disabledTools.length === 0) return;
  const response = await fetch(`${E2E_BASE_URL}/api/admin/controls`, {
    method: 'PUT',
    headers,
    body: JSON.stringify({ frozen: false, readOnly: false, disabledTools: [], expectedVersion: state.version }),
  });
  if (!response.ok) throw new Error(`Could not restore emergency controls: HTTP ${response.status}`);
}

async function assertNoAxeViolations(page: Page, surface: string): Promise<void> {
  await page.waitForLoadState('networkidle');
  await page.evaluate(() => new Promise<void>((resolve) => {
    requestAnimationFrame(() => requestAnimationFrame(() => resolve()));
  }));
  const results = await new AxeBuilder({ page })
    .withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa'])
    .analyze();
  const summary = results.violations.map((violation) => ({
    id: violation.id,
    impact: violation.impact,
    description: violation.description,
    nodes: violation.nodes.slice(0, 4).map((node) => ({
      target: node.target,
      html: node.html.slice(0, 300),
      summary: node.failureSummary,
    })),
  }));
  expect(summary, `WCAG violations on ${surface}: ${JSON.stringify(summary, null, 2)}`).toEqual([]);
}

async function expectNoPageOverflow(page: Page, surface: string): Promise<void> {
  const metrics = await page.evaluate(() => ({
    scrollWidth: document.documentElement.scrollWidth,
    clientWidth: document.documentElement.clientWidth,
  }));
  expect(metrics.scrollWidth, `Page-level horizontal overflow on ${surface}: ${JSON.stringify(metrics)}`).toBeLessThanOrEqual(metrics.clientWidth + 1);
}
