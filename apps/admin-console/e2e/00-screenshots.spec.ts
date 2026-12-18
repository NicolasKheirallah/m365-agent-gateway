import { mkdirSync } from 'node:fs';
import path from 'node:path';
import { expect, test } from '@playwright/test';
import { goTo, login } from './fixtures';
import { createPendingApprovalViaMcp } from './mcp-helpers';

// Captures documentation screenshots from the real built console and isolated E2E gateway.
// Run with: pnpm --dir apps/admin-console screenshots
const screenshotDir = path.resolve(process.cwd(), '../../docs/screenshots');

test('capture light, dark, and mobile screenshots of the built admin console', async ({ page }) => {
  mkdirSync(screenshotDir, { recursive: true });
  await createPendingApprovalViaMcp();
  await login(page);

  const capture = async (name: string) => {
    await page.waitForLoadState('networkidle').catch(() => undefined);
    await page.evaluate(() => {
      window.scrollTo(0, 0);
      if (document.activeElement instanceof HTMLElement) document.activeElement.blur();
    });
    await page.waitForTimeout(150);
    await page.screenshot({ path: path.join(screenshotDir, name), fullPage: true, animations: 'disabled' });
  };

  await capture('01-overview-light.png');

  await goTo(page, 'Agents');
  await expect(page.getByText('Demo Standard Agent')).toBeVisible();
  await capture('02-agents-light.png');

  await goTo(page, 'Tools');
  await expect(page.getByRole('heading', { name: 'Get signed-in user profile' })).toBeVisible();
  await capture('03-tools-light.png');

  await goTo(page, 'Policies');
  await page.getByRole('button', { name: /read-only-standard/ }).click();
  await expect(page.getByText('Version 1', { exact: true }).first()).toBeVisible();
  await capture('04-policy-studio-light.png');

  await goTo(page, 'Approvals');
  await expect(page.getByRole('heading', { name: 'Exact arguments submitted' })).toBeVisible();
  await capture('05-approvals-light.png');

  await goTo(page, 'Activity');
  await expect(page.getByText('Audit chain verified.').first()).toBeVisible();
  await capture('06-activity-light.png');

  await goTo(page, 'Security');
  await expect(page.getByText('Synthetic demo data is active')).toBeVisible();
  await capture('07-security-light.png');

  await goTo(page, 'Diagnostics');
  await expect(page.locator('.matrix-table')).toBeVisible();
  await capture('08-diagnostics-light.png');

  // Dark theme.
  await page.getByRole('button', { name: 'Switch to dark theme' }).click();
  await expect(page.locator('html')).toHaveAttribute('data-theme', 'dark');
  await goTo(page, 'Overview');
  await expect(page.getByText('Gateway ready')).toBeVisible();
  await capture('09-overview-dark.png');
  await goTo(page, 'Policies');
  await page.getByRole('button', { name: /standard-with-approvals/ }).click();
  await page.getByRole('tab', { name: 'Simulate' }).click();
  await page.getByLabel('Tool').click();
  await page.getByRole('option', { name: /Send email/ }).click();
  await page.getByRole('button', { name: 'Run simulation' }).click();
  await expect(page.locator('.decision-card')).toContainText('Approval would be required');
  await capture('10-policy-simulation-dark.png');

  // Mobile viewport.
  await page.getByRole('button', { name: 'Switch to light theme' }).click();
  await expect(page.locator('html')).toHaveAttribute('data-theme', 'light');
  await page.setViewportSize({ width: 390, height: 844 });
  await goTo(page, 'Overview');
  await expect(page.getByText('Gateway ready')).toBeVisible();
  await capture('11-overview-mobile.png');
  await page.getByRole('button', { name: 'Open navigation' }).click();
  await expect(page.getByRole('complementary', { name: 'Primary navigation' })).toHaveClass(/open/);
  await page.screenshot({ path: path.join(screenshotDir, '12-navigation-mobile.png'), fullPage: false, animations: 'disabled' });
  await page.getByRole('link', { name: /^Agents/ }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Agents' })).toBeVisible();
  await capture('13-agents-mobile.png');
});
