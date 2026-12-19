import { expect, test } from '@playwright/test';
import AxeBuilder from '@axe-core/playwright';
import { readFile } from 'node:fs/promises';
import { E2E_ADMIN_KEY, goTo, login } from './fixtures';
import { clearPendingApprovalsViaAdminApi, createPendingApprovalViaMcp } from './mcp-helpers';

test.describe('Agent Gateway admin console', () => {
  test('signs in with an isolated admin key, renders overview provenance, and opens command palette', async ({ page }) => {
    await login(page);
    await expect(page.getByText('Synthetic demo data', { exact: true }).first()).toBeVisible();
    await expect(page.getByText('Data mode: Synthetic demo data')).toBeVisible();
    await expect(page.getByText('Gateway ready')).toBeVisible();
    const activeAgents = page.locator('.metric-card').filter({ hasText: 'Active agents' });
    await expect(activeAgents.locator('.metric-value')).toHaveText('2');
    await expect(page.getByText('Microsoft-billed usage: not metered')).toBeVisible();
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
    await expect(page.getByRole('heading', { level: 2, name: 'Agent identities and tool access' })).toBeVisible();
  });

  test('navigates every administration view and switches between light and dark Fluent themes', async ({ page }) => {
    const pageErrors: string[] = [];
    page.on('pageerror', (error) => pageErrors.push(error.message));
    await login(page);

    const views: Array<[string, string]> = [
      ['Agents', 'Agent identities and tool access'],
      ['Connections', 'Tenant connections and explicit identity'],
      ['Tools', 'Reviewed tool contracts'],
      ['Policies', 'Versioned access policy'],
      ['Approvals', 'Human review for sensitive writes'],
      ['Activity', 'Audit trail and policy decisions'],
      ['Security', 'Security posture and permission exposure'],
      ['Diagnostics', 'Runtime diagnostics and evidence boundaries'],
      ['Settings', 'Read-only runtime settings'],
      ['Overview', 'Gateway posture at a glance'],
    ];
    for (const [label, heading] of views) {
      await goTo(page, label);
      await expect(page.getByRole('heading', { level: 2, name: heading })).toBeVisible();
      await expect(page.getByRole('heading', { level: 1, name: label })).toBeVisible();
    }

    await expect(page.locator('html')).toHaveAttribute('data-theme', 'light');
    await page.getByRole('button', { name: 'Switch to dark theme' }).click();
    await expect(page.locator('html')).toHaveAttribute('data-theme', 'dark');
    await expect(page.getByRole('button', { name: 'Switch to light theme' })).toBeVisible();
    await page.getByRole('button', { name: 'Switch to light theme' }).click();
    await expect(page.locator('html')).toHaveAttribute('data-theme', 'light');
    expect(pageErrors).toEqual([]);
  });

  test('creates an agent, reveals its key once, rotates, disables, re-enables, and revokes it', async ({ page }) => {
    await login(page);
    await goTo(page, 'Agents');
    await page.getByRole('button', { name: 'New agent' }).first().click();
    await page.getByLabel(/Display name/).fill('E2E Governance Agent');
    await page.getByLabel('Owner team').fill('Platform Governance');
    await page.getByLabel('Purpose').fill('Created by the automated browser test to inspect only read tools.');
    await expect(page.getByText(/Read-only tools|read-only/i).first()).toBeVisible();
    await page.getByRole('button', { name: 'Create agent & issue key' }).click();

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

    // Rotate the key: the replacement is new, shown once, and previous raw key is never displayed.
    await row.getByRole('button', { name: 'Rotate key' }).click();
    const confirm = page.getByRole('dialog', { name: 'Confirm agent action' });
    await expect(confirm).toContainText('The current key stops working immediately.');
    await confirm.getByRole('button', { name: 'Rotate key' }).click();
    await expect(secretDialog).toBeVisible();
    const rotatedKey = await secretDialog.getByLabel('New agent API key').inputValue();
    expect(rotatedKey).toMatch(/^m365agt_/);
    expect(rotatedKey).not.toBe(firstKey);
    await secretDialog.getByRole('button', { name: 'I have stored this key' }).click();
    await expect(page.getByText(rotatedKey)).toHaveCount(0);

    await row.getByRole('button', { name: 'Disable' }).click();
    await confirm.getByRole('button', { name: 'Disable agent' }).click();
    await expect(page.getByText(/Disabled E2E Governance Agent/)).toBeVisible();
    await expect(row).toContainText('Disabled');
    await row.getByRole('button', { name: 'Enable' }).click();
    await confirm.getByRole('button', { name: 'Enable agent' }).click();
    await expect(page.getByText(/Enabled E2E Governance Agent/)).toBeVisible();
    await expect(row).toContainText('Active');

    await row.getByRole('button', { name: 'Revoke' }).click();
    await expect(confirm).toContainText('This is terminal.');
    await confirm.getByRole('button', { name: 'Revoke permanently' }).click();
    await expect(page.getByText(/Revoked E2E Governance Agent/)).toBeVisible();
    await expect(row).toContainText('Revoked');
    await expect(row.getByRole('button', { name: 'Edit' })).toBeDisabled();
    await expect(row.getByRole('button', { name: 'Rotate key' })).toBeDisabled();
  });

  test('tool explorer validates arguments against the real schema without executing a tool', async ({ page }) => {
    await login(page);
    await goTo(page, 'Tools');
    await expect(page.getByRole('heading', { name: 'Reviewed tool contracts' })).toBeVisible();
    await expect(page.getByText('Static catalog · no live validation claim')).toBeVisible();
    const validateButton = page.getByRole('button', { name: 'Validate arguments' });

    await page.getByRole('button', { name: /signed-in user profile/ }).click();
    await validateButton.click();
    await expect(page.getByText('Valid input for this schema.')).toBeVisible();
    await expect(page.getByText(/No tool was executed/).last()).toBeVisible();

    await page.getByRole('button', { name: /Send email/ }).click();
    await expect(page.getByRole('heading', { name: 'Send email' })).toBeVisible();
    await page.getByLabel(/Example arguments/).fill('{}');
    await validateButton.click();
    await expect(page.getByText('Invalid input for this schema.')).toBeVisible();
    await expect(page.getByText(/Invalid input for this schema\./).locator('..')).toContainText(/to|required/i);

    await page.getByLabel(/Example arguments/).fill('{"to":["not-an-email"],"subject":"Hello"}');
    await validateButton.click();
    await expect(page.getByText('Invalid input for this schema.')).toBeVisible();
  });

  test('policy studio simulates allow and approval decisions, then saves an immutable version and history', async ({ page }) => {
    await login(page);
    await goTo(page, 'Policies');
    await expect(page.getByRole('heading', { name: 'Versioned access policy' })).toBeVisible();

    // Roving-tab keyboard navigation: Arrow/Home/End move focus and selection together.
    await page.getByRole('tab', { name: 'Document' }).focus();
    await page.keyboard.press('ArrowRight');
    await expect(page.getByRole('tab', { name: 'Simulate' })).toBeFocused();
    await expect(page.getByRole('tab', { name: 'Simulate' })).toHaveAttribute('aria-selected', 'true');
    await page.keyboard.press('End');
    await expect(page.getByRole('tab', { name: 'History' })).toHaveAttribute('aria-selected', 'true');
    await page.keyboard.press('Home');
    await expect(page.getByRole('tab', { name: 'Document' })).toHaveAttribute('aria-selected', 'true');

    await page.getByRole('button', { name: /read-only-standard/ }).click();
    await page.getByRole('tab', { name: 'Simulate' }).click();
    await expect(page.getByText('Simulation evaluates the saved active policy')).toBeVisible();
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
    await page.getByRole('tab', { name: 'Simulate' }).click();
    await page.getByLabel('Tool').click();
    await page.getByRole('option', { name: /Send email/ }).click();
    await page.getByRole('button', { name: 'Run simulation' }).click();
    await expect(page.locator('.decision-card')).toContainText('Approval would be required');
    await expect(page.locator('.decision-card')).toContainText('require_approval');
    await expect(page.locator('.decision-card')).toContainText('Nothing was created by this simulation.');

    // Edit the standard policy and save version 2; invalid JSON is rejected without a save.
    await page.getByRole('tab', { name: 'Document' }).click();
    const editor = page.getByLabel('Document (JSON)');
    await expect(editor).toContainText('"schemaVersion": 1');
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
    await expect(card).toContainText('Not configured');
    await expect(card).toContainText('Live unverified');
    await expect(card).toContainText('Application permissions');
    await card.getByRole('button', { name: 'Test configuration' }).click();
    await expect(page.getByText(/No server-side client credential is configured/).first()).toBeVisible();
    await card.getByRole('button', { name: 'Disable' }).click();
    await expect(card).toContainText('Disabled');
    await card.getByRole('button', { name: 'Enable' }).click();
    await expect(card).toContainText('Active');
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

    const downloadPromise = page.waitForEvent('download');
    await page.getByRole('button', { name: 'Export matching audit events as JSON' }).click();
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
    await page.getByRole('button', { name: 'Verify audit chain' }).click();
    await expect(page.getByText('Hash chain verified just now')).toBeVisible();
    await expect(page.getByText('Synthetic delegated (mock)').first()).toBeVisible();
    await expect(page.getByText('Not live verified').first()).toBeVisible();
    await expect(page.getByRole('heading', { name: 'Delegated sessions (Mode A)' })).toBeVisible();
    await expect(page.getByText('No delegated sessions')).toBeVisible();

    await goTo(page, 'Diagnostics');
    await expect(page.locator('.matrix-table')).toBeVisible();
    await expect(page.locator('.matrix-table')).toContainText('Interactive delegated Mode A OAuth');
    await expect(page.locator('.matrix-table')).toContainText(/Reference live validated/i);
    await expect(page.locator('.matrix-table')).toContainText(/Reference partially live validated/i);
    await expect(page.locator('.matrix-table')).toContainText('Not implemented');
    await expect(page.locator('.matrix-table')).toContainText(/exercised by automated tests/i);
    await expect(page.getByText('Maintainer live validation does not replace your deployment check')).toBeVisible();
    await expect(page.getByText(/Broader Teams workflows beyond one channel message, Work IQ, MFA\/CA denial paths, and other tenants remain live-unverified/)).toBeVisible();

    await goTo(page, 'Settings');
    await expect(page.getByText('Read-only runtime settings')).toBeVisible();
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
    await page.getByRole('button', { name: 'Approve…' }).click();
    const approveDialog = page.getByRole('dialog', { name: 'Confirm approval' });
    await approveDialog.getByLabel(/Approval comment/).fill('Reviewed recipient and synthetic content.');
    await approveDialog.getByRole('button', { name: 'Record approval' }).click();
    await expect(page.getByText(new RegExp(`Approved ${approved.id}`))).toBeVisible();
    await expect(history).toContainText('Approved');
    await expect(history).toContainText('Awaiting agent retry');
    await expect(history).toContainText('Reviewed recipient and synthetic content.');
  });

  test('has no automatically detectable WCAG A or AA violations on core surfaces', async ({ page }) => {
    await page.goto('/admin/');
    await expect(page.getByRole('heading', { name: 'Administration console' })).toBeVisible();
    await assertNoAxeViolations(page, 'sign in');
    await login(page);
    await assertNoAxeViolations(page, 'overview');
    await goTo(page, 'Agents');
    await assertNoAxeViolations(page, 'agents');
    await goTo(page, 'Policies');
    await assertNoAxeViolations(page, 'policies');
    await goTo(page, 'Approvals');
    await assertNoAxeViolations(page, 'approvals');
    await goTo(page, 'Security');
    await assertNoAxeViolations(page, 'security');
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
    await expect(page.getByRole('heading', { level: 2, name: 'Agent identities and tool access' })).toBeVisible();
    await expect(page.getByRole('button', { name: 'New agent' })).toBeVisible();
    await expectNoPageOverflow(page, 'agents');
    await goTo(page, 'Policies');
    await expect(page.getByRole('heading', { name: 'Versioned access policy' })).toBeVisible();
    await expect(page.getByLabel('Document (JSON)')).toBeVisible();
    await expectNoPageOverflow(page, 'policies');
    await goTo(page, 'Settings');
    await expect(page.getByRole('heading', { name: 'Read-only runtime settings' })).toBeVisible();
    await expectNoPageOverflow(page, 'settings');
  });
});

async function assertNoAxeViolations(page: import('@playwright/test').Page, surface: string): Promise<void> {
  // Wait for lazy route data and paint to settle before scanning. Route headings update
  // immediately; loading states must finish so controls are in their persistent enabled state.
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
    nodes: violation.nodes.slice(0, 4).map((node) => ({ target: node.target, html: node.html.slice(0, 300), summary: node.failureSummary })),
  }));
  expect(summary, `WCAG violations on ${surface}: ${JSON.stringify(summary, null, 2)}`).toEqual([]);
}

async function expectNoPageOverflow(page: import('@playwright/test').Page, surface: string): Promise<void> {
  const metrics = await page.evaluate(() => ({
    scrollWidth: document.documentElement.scrollWidth,
    clientWidth: document.documentElement.clientWidth,
  }));
  expect(metrics.scrollWidth, `Page-level horizontal overflow on ${surface}: ${JSON.stringify(metrics)}`).toBeLessThanOrEqual(metrics.clientWidth + 1);
}
