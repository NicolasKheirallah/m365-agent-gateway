import { mkdirSync } from 'node:fs';
import path from 'node:path';
import { expect, test, type Page } from '@playwright/test';
import { goTo, login } from './fixtures';
import { createPendingApprovalViaMcp } from './mcp-helpers';

// Captures documentation screenshots from the real built console and isolated E2E gateway.
// Run with: pnpm --dir apps/admin-console screenshots
const screenshotDir = path.resolve(process.cwd(), '../../docs/screenshots');

async function captureFullHeight(page: Page, name: string): Promise<void> {
  await page.waitForLoadState('networkidle').catch(() => undefined);
  await page.evaluate(() => {
    window.scrollTo(0, 0);
    if (document.activeElement instanceof HTMLElement) document.activeElement.blur();
  });
  await page.waitForTimeout(200);
  const original = page.viewportSize()!;
  const contentHeight = await page.evaluate(() =>
    Math.max(document.documentElement.scrollHeight, document.body.scrollHeight),
  );
  // Expand the viewport to the document height so fixed shell regions (sidebar and topbar)
  // appear once at their real position, then capture without viewport stitching.
  await page.setViewportSize({ width: original.width, height: Math.min(Math.max(contentHeight, 640), 2800) });
  await page.waitForTimeout(180);
  await page.screenshot({ path: path.join(screenshotDir, name), fullPage: false, animations: 'disabled' });
  await page.setViewportSize(original);
  await page.waitForTimeout(120);
}

test('capture light, dark, and mobile screenshots of the built admin console', async ({ page }) => {
  mkdirSync(screenshotDir, { recursive: true });
  await createPendingApprovalViaMcp();
  await login(page);

  await captureFullHeight(page, '01-overview-light.png');

  await goTo(page, 'Agents');
  await expect(page.getByText('Demo Standard Agent')).toBeVisible();
  await captureFullHeight(page, '02-agents-light.png');

  await goTo(page, 'Tools');
  await expect(page.getByRole('heading', { name: 'Get signed-in user profile' })).toBeVisible();
  await captureFullHeight(page, '03-tools-light.png');

  await goTo(page, 'Policies');
  await page.getByRole('button', { name: /read-only-standard/ }).click();
  await expect(page.getByText('Version 1', { exact: true }).first()).toBeVisible();
  await expect(page.getByRole('heading', { name: 'Access scope' })).toBeVisible();
  await captureFullHeight(page, '04-policy-studio-light.png');

  await goTo(page, 'Approvals');
  await expect(page.getByRole('heading', { name: 'Exact arguments submitted' })).toBeVisible();
  await expect(page.locator('.approval-detail')).toContainText('Exact arguments submitted');
  await captureFullHeight(page, '05-approvals-light.png');

  await goTo(page, 'Activity');
  await expect(page.getByText('Audit chain verified.').first()).toBeVisible();
  await captureFullHeight(page, '06-activity-light.png');

  await goTo(page, 'Security');
  await expect(page.getByText('Synthetic demo data is active')).toBeVisible();
  await captureFullHeight(page, '07-security-light.png');

  await goTo(page, 'Diagnostics');
  await expect(page.locator('.matrix-table')).toBeVisible();
  await captureFullHeight(page, '08-diagnostics-light.png');

  // Dark theme.
  await page.getByRole('button', { name: 'Switch to dark theme' }).click();
  await expect(page.locator('html')).toHaveAttribute('data-theme', 'dark');
  await goTo(page, 'Overview');
  await expect(page.getByText('Gateway ready')).toBeVisible();
  await captureFullHeight(page, '09-overview-dark.png');

  await goTo(page, 'Policies');
  await page.getByRole('button', { name: /standard-with-approvals/ }).click();
  await page.getByRole('tab', { name: 'Simulation' }).click();
  await page.getByLabel('Tool').click();
  await page.getByRole('option', { name: /Send email/ }).click();
  await page.getByRole('button', { name: 'Run simulation' }).click();
  await expect(page.locator('.decision-card')).toContainText('Approval would be required');
  await captureFullHeight(page, '10-policy-simulation-dark.png');

  // Mobile viewport.
  await page.getByRole('button', { name: 'Switch to light theme' }).click();
  await expect(page.locator('html')).toHaveAttribute('data-theme', 'light');
  await page.setViewportSize({ width: 390, height: 844 });
  await goTo(page, 'Overview');
  await expect(page.getByText('Gateway ready')).toBeVisible();
  await captureFullHeight(page, '11-overview-mobile.png');

  await page.getByRole('button', { name: 'Open navigation' }).click();
  await expect(page.getByRole('complementary', { name: 'Primary navigation' })).toHaveClass(/open/);
  await page.screenshot({ path: path.join(screenshotDir, '12-navigation-mobile.png'), fullPage: false, animations: 'disabled' });

  await page.getByRole('link', { name: /^Agents/ }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Agents' })).toBeVisible();
  await expect(page.getByText('Demo Standard Agent')).toBeVisible();
  await captureFullHeight(page, '13-agents-mobile.png');
});
