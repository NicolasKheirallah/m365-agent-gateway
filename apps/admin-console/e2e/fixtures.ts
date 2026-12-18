import { expect, type Page } from '@playwright/test';

// Test-only fixture keys; e2e-server.mjs passes the same values to its isolated instance.
export const E2E_ADMIN_KEY = 'm365adm_e2e_admin_fixture_not_a_real_credential_0123456789';
export const E2E_STANDARD_AGENT_KEY = 'm365agt_e2e_standard_fixture_not_a_real_credential_0123456789';
export const E2E_BASE_URL = 'http://127.0.0.1:5091';

export async function login(page: Page): Promise<void> {
  await page.goto('/admin/');
  await expect(page.getByRole('heading', { name: 'Administration console' })).toBeVisible();
  await page.getByLabel('Administrator credential').fill(E2E_ADMIN_KEY);
  await page.getByRole('button', { name: 'Connect to gateway' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Overview' })).toBeVisible();
  await expect(page.getByRole('heading', { level: 2, name: 'Gateway posture at a glance' })).toBeVisible();
}

export async function goTo(page: Page, label: string): Promise<void> {
  const isMobile = (page.viewportSize()?.width ?? 1440) <= 980;
  if (isMobile) {
    await page.getByRole('button', { name: 'Open navigation' }).click();
  }
  await page.getByRole('link', { name: new RegExp(`^${escapeRegExp(label)}`) }).click();
  await expect(page.getByRole('heading', { level: 1, name: label })).toBeVisible();
}

export function escapeRegExp(value: string): string {
  return value.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
}
