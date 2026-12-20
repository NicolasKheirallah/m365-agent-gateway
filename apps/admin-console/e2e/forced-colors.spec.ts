import AxeBuilder from '@axe-core/playwright';
import { expect, test, type Locator, type Page } from '@playwright/test';
import { goTo, login } from './fixtures';

// AGW-UX-002: Windows high contrast (forced colors). Under forced colors the browser replaces background tints and most
// decorative colour with system colours, so each cue a sighted user reads from a tint must keep a drawn border or outline.
// These checks run the console under forced-colors emulation. They prove the emulation is active, that the cues remain in
// computed style, that warning banners differ from information banners, and that axe finds no WCAG A or AA violation.
// They do not prove the rendering on Windows; docs/OPERATIONS.md lists that as a manual check.
test.use({ forcedColors: 'active' });

test.describe('Windows high contrast (forced colors)', () => {
  test('emulates forced colors and keeps the keyboard focus outline visible', async ({ page }) => {
    await login(page);
    expect(await page.evaluate(() => window.matchMedia('(forced-colors: active)').matches)).toBe(true);
    await page.getByRole('link', { name: /^Agents/ }).focus();
    await page.keyboard.press('Tab');
    const focus = await page.evaluate(() => {
      const style = getComputedStyle(document.activeElement as Element);
      return { tag: document.activeElement?.tagName ?? '', style: style.outlineStyle, width: parseFloat(style.outlineWidth) };
    });
    expect(focus.tag, 'focus must move to a focusable element').not.toBe('BODY');
    expect(focus.style, `focused ${focus.tag} has no outline in forced colors`).not.toBe('none');
    expect(focus.width, 'focus outline is too thin to see in forced colors').toBeGreaterThanOrEqual(2);
  });

  test('keeps status dots, status badges, buttons, switches, selected rows and severity tiles drawn', async ({ page }) => {
    await login(page);
    await expectDrawnBoundary(page.locator('.status-dot'), 'sidebar mode status dot');

    await goTo(page, 'Agents');
    await expectDrawnBoundary(page.getByRole('button', { name: 'New agent' }), 'New agent button');
    await expectDrawnBoundary(page.locator('.status-badge').first(), 'agent status badge');

    await page.locator('.row-title-button').first().click();
    await expectDrawnBoundary(page.locator('tr.row-selected > *').first(), 'selected agent row cells');
    await page.keyboard.press('Escape');
    await expect(page.getByRole('button', { name: 'Close agent details' })).toBeHidden();

    await goTo(page, 'Security');
    await expectDrawnBoundary(page.locator('.severity-count'), 'severity tile');

    await goTo(page, 'Emergency controls');
    await expectDrawnBoundary(page.locator('.fui-Switch__indicator').first(), 'emergency control switch track');
  });

  test('keeps warning banners visually different from information banners', async ({ page }) => {
    await login(page);
    await expect(page.locator('.context-bar').first()).toBeAttached();
    const information = await boundarySignature(page.locator('.context-bar').first());
    await goTo(page, 'Diagnostics');
    await expect(page.locator('.context-warning').first()).toBeAttached();
    const warning = await boundarySignature(page.locator('.context-warning').first());
    expect(warning, `warning banner must not draw the same boundary as an information banner (${information})`).not.toBe(information);
  });

  test('has no automatically detectable WCAG A or AA violations on main views in forced colors', async ({ page }) => {
    await page.goto('/admin/');
    await expect(page.getByRole('heading', { name: 'Administration console' })).toBeVisible();
    await assertNoAxeViolations(page, 'sign in');
    await login(page);
    await assertNoAxeViolations(page, 'overview');
    for (const [label, surface] of [
      ['Agents', 'agents'],
      ['Connections', 'connections'],
      ['Tools', 'tools'],
      ['Policies', 'policies'],
      ['Approvals', 'approvals'],
      ['Activity', 'activity'],
      ['Security', 'security'],
      ['Diagnostics', 'diagnostics'],
      ['Settings', 'settings'],
      ['Emergency controls', 'emergency controls'],
    ] as const) {
      await goTo(page, label);
      await assertNoAxeViolations(page, surface);
    }
  });
});

/** True when the element, or its ::before or ::after box, draws a border or outline at least one pixel wide. */
function drawsBoundary(element: Element): boolean {
  return [undefined, '::before', '::after'].some((pseudo) => {
    const style = getComputedStyle(element, pseudo);
    if (pseudo && style.content === 'none') return false;
    const outline = style.outlineStyle !== 'none' && parseFloat(style.outlineWidth) >= 1;
    const border = style.borderTopStyle !== 'none' && parseFloat(style.borderTopWidth) >= 1;
    return outline || border;
  });
}

function boundarySignature(locator: Locator): Promise<string> {
  return locator.evaluate((element) => {
    const style = getComputedStyle(element);
    return `outline ${style.outlineStyle} ${style.outlineWidth}; border ${style.borderTopStyle} ${style.borderTopWidth}`;
  });
}

// Soft assertions report every missing cue in one run. Waiting for the first element avoids checking before data loads.
async function expectDrawnBoundary(locator: Locator, label: string): Promise<void> {
  await expect(locator.first(), `${label}: not rendered`).toBeAttached();
  const count = await locator.count();
  for (let index = 0; index < count; index += 1) {
    const drawn = await locator.nth(index).evaluate(drawsBoundary);
    expect.soft(drawn, `${label} (#${index + 1}) has no border or outline in forced colors`).toBe(true);
  }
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
    nodes: violation.nodes.slice(0, 4).map((node) => ({ target: node.target, html: node.html.slice(0, 300), summary: node.failureSummary })),
  }));
  expect(summary, `WCAG violations in forced colors on ${surface}: ${JSON.stringify(summary, null, 2)}`).toEqual([]);
}
