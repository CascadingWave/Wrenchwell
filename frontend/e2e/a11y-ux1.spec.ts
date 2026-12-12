import { Page, expect, test } from '@playwright/test';
import { signIn } from './support';

// UX1 accessibility walk fixes (Orchestrator 2026-11-01). A1: the skip link moves focus to the page's main content on the
// current page (it never routes to /#main). A2: on the first load the first Tab reaches the skip link; after a route change
// inside the app focus is on the page h1. A3: the wizard step list has an accessible name; a step change moves focus to
// the step heading and announces "Step n of N: label". A4: the leave dialog's message is its accessible description.

test.describe.configure({ mode: 'default' });

const focused = (page: Page) => page.evaluate(() => {
  const el = document.activeElement as HTMLElement | null;
  return { tag: el?.tagName ?? '', id: el?.id ?? '', text: (el?.textContent ?? '').trim(), inMain: !!el?.closest('main') };
});

test('A1/A2: first Tab reaches the skip link; it focuses the page content without routing', async ({ page }) => {
  await signIn(page, 'acme', 'admin@acme.test', 'Avery Admin');
  await page.goto('/assets');
  await expect(page.getByRole('heading', { name: 'Assets', level: 1 })).toBeVisible();
  await page.keyboard.press('Tab');
  expect((await focused(page)).text).toBe('Skip to content');
  await page.keyboard.press('Enter');
  await expect(page).toHaveURL(/\/assets$/);
  await expect(page.getByRole('heading', { name: 'Assets', level: 1 })).toBeVisible();
  expect((await focused(page)).inMain).toBe(true);
});

test('A2: after a route change inside the app, focus is on the new page h1', async ({ page }) => {
  await signIn(page, 'acme', 'admin@acme.test', 'Avery Admin');
  await page.goto('/assets');
  await expect(page.getByRole('heading', { name: 'Assets', level: 1 })).toBeVisible();
  await page.getByRole('navigation', { name: 'Main navigation' }).getByRole('link', { name: 'Locations', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Locations', level: 1 })).toBeVisible();
  await expect.poll(async () => (await focused(page)).tag).toBe('H1');
  expect((await focused(page)).text).toBe('Locations');
});

test('A3: the import step list is named; Next moves focus to the step heading and announces the step', async ({ page }) => {
  await signIn(page, 'acme', 'admin@acme.test', 'Avery Admin');
  await page.goto('/imports/new');
  await expect(page.getByRole('list', { name: 'Import steps' })).toBeVisible();
  await page.getByLabel(/^Choose template/).selectOption({ label: 'Assets' });
  await page.locator('.ww-formfoot').getByRole('button', { name: 'Next', exact: true }).click();
  await expect.poll(async () => (await focused(page)).id).toBe('wz-step-h');
  await expect(page.locator('.wz-live')).toHaveText('Step 2 of 5: Upload CSV');
});

test('A4: the leave dialog describes itself with its message', async ({ page }) => {
  await signIn(page, 'acme', 'admin@acme.test', 'Avery Admin');
  await page.goto('/assets/new');
  await expect(page.getByRole('heading', { name: 'Add asset', level: 1 })).toBeVisible();
  await page.getByLabel(/^Name/).fill('A11y walk');
  await page.getByRole('navigation', { name: 'Main navigation' }).getByRole('link', { name: 'Locations', exact: true }).click();
  const dialog = page.getByRole('alertdialog');
  await expect(dialog).toBeVisible();
  const ids = ((await dialog.getAttribute('aria-describedby')) ?? '').split(/\s+/).filter(Boolean);
  expect(ids.length).toBeGreaterThan(0);
  const text = (await Promise.all(ids.map((id) => page.locator(`[id="${id}"]`).textContent()))).join(' ');
  expect(text).toContain('Your changes will be lost.');
  await dialog.getByRole('button', { name: 'Leave and discard' }).click();
});
