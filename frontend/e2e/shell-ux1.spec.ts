import { expect, test } from '@playwright/test';
import { signIn } from './support';

// Change run UX1, Round A, on the live stack (UI Standard v2 section 9): the menu by keyboard only (groups, active item,
// favorites with Undo, the icon rail), quick find (Ctrl K, grouped results, keyboard, opening an asset), the bell by
// keyboard (panel, Mark all read with Undo, Esc back to the bell), view options remembered on the server (dark mode after
// a reload), and no design aid anywhere in the app. Signed in as the seeded acme administrator; seed asset CWP-01.

test.describe.configure({ mode: 'default' });

test.beforeEach(async ({ page }) => {
  await signIn(page, 'acme', 'admin@acme.test', 'Avery Admin');
});

const menu = (page: import('@playwright/test').Page) => page.getByRole('navigation', { name: 'Main navigation' });

test('9.1/9.7: the menu works by keyboard only; groups toggle, the active item is marked, a favorite is pinned and Undo restores it', async ({ page }) => {
  await page.goto('/assets');
  const assets = menu(page).getByRole('button', { name: 'Assets', exact: true });
  const admin = menu(page).getByRole('button', { name: 'Admin', exact: true });
  await expect(assets).toHaveAttribute('aria-expanded', 'true');
  await expect(menu(page).getByRole('link', { name: 'Assets', exact: true })).toHaveAttribute('aria-current', 'page');

  // open Admin with the keyboard (it may be open already from an earlier visit: groups are remembered) and follow a link
  if ((await admin.getAttribute('aria-expanded')) === 'true') {
    await admin.focus();
    await page.keyboard.press('Enter');
    await expect(admin).toHaveAttribute('aria-expanded', 'false');
  }
  await admin.focus();
  await page.keyboard.press('Enter');
  await expect(admin).toHaveAttribute('aria-expanded', 'true');
  await menu(page).getByRole('link', { name: 'Users', exact: true }).focus();
  await page.keyboard.press('Enter');
  await expect(page.getByRole('heading', { name: 'Users', level: 1 })).toBeVisible();
  await expect(menu(page).getByRole('link', { name: 'Users', exact: true })).toHaveAttribute('aria-current', 'page');

  // Space toggles a group closed
  await menu(page).getByRole('button', { name: 'Assets', exact: true }).focus();
  await page.keyboard.press('Space');
  await expect(menu(page).getByRole('button', { name: 'Assets', exact: true })).toHaveAttribute('aria-expanded', 'false');
  await page.keyboard.press('Space');

  // pin Transfers with its star, then remove it and Undo
  const pin = menu(page).locator('button[aria-pressed="false"]', { hasText: 'Favorite: Transfers' });
  await pin.focus();
  await page.keyboard.press('Enter');
  await expect(menu(page).getByText('Favorites')).toBeVisible();
  await expect(menu(page).getByRole('link', { name: 'Transfers', exact: true })).toHaveCount(2);
  await menu(page).locator('button[aria-pressed="true"]', { hasText: 'Favorite: Transfers' }).first().click();
  await expect(page.getByRole('status').filter({ hasText: 'Removed Transfers from favorites.' })).toBeVisible();
  await page.getByRole('button', { name: 'Undo' }).click();
  await expect(menu(page).getByRole('link', { name: 'Transfers', exact: true })).toHaveCount(2);

  // remembered on the server: still pinned after a reload (saved 300 ms after the change)
  await page.waitForTimeout(800);
  await page.evaluate(() => localStorage.clear());
  await page.reload();
  await expect(menu(page).getByRole('link', { name: 'Transfers', exact: true })).toHaveCount(2);
  await menu(page).locator('button[aria-pressed="true"]', { hasText: 'Favorite: Transfers' }).first().click();
  await page.waitForTimeout(800);
});

test('9.1: the icon rail keeps every label as the accessible name', async ({ page }) => {
  await page.goto('/assets');
  await page.getByRole('banner').getByRole('button', { name: 'Menu' }).click();
  await expect(page.locator('.ww-side.is-rail')).toBeVisible();
  await expect(menu(page).getByRole('link', { name: 'Assets', exact: true })).toBeVisible();
  await menu(page).getByRole('link', { name: 'Locations', exact: true }).focus();
  await expect(menu(page).getByRole('tooltip').filter({ hasText: 'Locations' })).toBeVisible();
  await page.getByRole('banner').getByRole('button', { name: 'Menu' }).click();
  await expect(page.locator('.ww-side.is-rail')).toHaveCount(0);
});

test('9.2: Ctrl K opens quick find; results are grouped; arrows and Enter open an asset; Esc closes', async ({ page }) => {
  await page.goto('/admin/users');
  await expect(page.getByRole('heading', { name: 'Users', level: 1 })).toBeVisible();
  await page.keyboard.press('Control+k');
  const box = page.getByRole('combobox', { name: 'Find a page or record' });
  await expect(box).toBeFocused();
  await box.fill('zzqq-nothing');
  await expect(page.getByText('Nothing found. Try a different word.')).toBeVisible();
  await page.keyboard.press('Escape');
  await expect(box).toHaveCount(0);

  await page.getByRole('banner').getByRole('button', { name: /^Find pages, assets, label codes/ }).click();
  await page.getByRole('combobox', { name: 'Find a page or record' }).fill('CWP-01');
  const listbox = page.getByRole('listbox');
  await expect(listbox.getByRole('option', { name: /CWP-01 Chilled water pump set 1/ })).toBeVisible();
  await expect(listbox.getByText('Assets', { exact: true })).toBeVisible();
  await expect(listbox.getByText('Label codes', { exact: true })).toBeVisible();
  await page.keyboard.press('ArrowDown');
  await page.keyboard.press('Enter');
  await expect(page).toHaveURL(/\/assets\/[0-9a-f-]{36}/);
  await expect(page.getByRole('heading', { level: 1 })).toContainText('CWP-01');

  // the opened asset is now a recent item in the menu
  await expect(menu(page).getByText('Recent')).toBeVisible();
  await expect(menu(page).getByRole('link', { name: /CWP-01 Chilled water pump set 1/ })).toBeVisible();
});

test('9.8: the bell opens by keyboard, lists notifications or says none, and Esc returns focus to the bell', async ({ page }) => {
  await page.goto('/assets');
  const bell = page.getByRole('banner').getByRole('button', { name: /^Notifications/ });
  await bell.focus();
  await page.keyboard.press('Enter');
  await expect(bell).toHaveAttribute('aria-expanded', 'true');
  const pop = page.getByRole('dialog', { name: 'Notifications' });
  await expect(pop.getByRole('link', { name: 'Open the full inbox' })).toBeVisible();
  const markAll = pop.getByRole('button', { name: 'Mark all read' });
  if (await markAll.isVisible()) {
    await markAll.click();
    await expect(page.getByRole('status').filter({ hasText: /Marked \d+ notifications? as read\./ })).toBeVisible();
    await expect(bell).toHaveAttribute('aria-label', 'Notifications');
    await page.getByRole('button', { name: 'Undo' }).click();
    await expect(bell).toHaveAttribute('aria-label', /^Notifications, \d+ unread$/);
  } else {
    await expect(pop.getByText('No notifications')).toBeVisible();
  }
  await bell.click(); // reopen if the toast closed it
  if ((await bell.getAttribute('aria-expanded')) !== 'true') await bell.click();
  await page.keyboard.press('Escape');
  await expect(bell).toHaveAttribute('aria-expanded', 'false');
  await expect(bell).toBeFocused();
});

test('9.11: dark mode and text size apply at once and are remembered on the server', async ({ page }) => {
  await page.goto('/assets');
  await page.getByRole('banner').getByRole('button', { name: 'View options' }).click();
  await page.getByText('Dark', { exact: true }).click();
  await expect(page.locator('html')).toHaveClass(/ww-dark/);
  await page.getByLabel('18px').check();
  await expect(page.locator('html')).toHaveClass(/ww-text-18/);
  await page.waitForTimeout(800); // the preference is saved 300 ms after the change
  await page.evaluate(() => localStorage.clear()); // prove the server copy, not the browser copy
  await page.reload();
  await expect(page.locator('html')).toHaveClass(/ww-dark/);
  await expect(page.locator('html')).toHaveClass(/ww-text-18/);
  // back to the defaults for the other specs
  await page.getByRole('banner').getByRole('button', { name: 'View options' }).click();
  await page.getByText('Light', { exact: true }).click();
  await page.getByLabel('16px').check();
  await expect(page.locator('html')).not.toHaveClass(/ww-dark/);
  await page.waitForTimeout(800);
});

test('9.9: no design aid appears in the built app', async ({ page }) => {
  for (const path of ['/assets', '/imports', '/admin/users', '/audit/events', '/notifications']) {
    await page.goto(path);
    await expect(page.getByRole('heading', { level: 1 })).toBeVisible();
    const text = await page.locator('body').innerText();
    for (const aid of ['States shown', 'Design aid', 'Viewing as', 'Sample role', 'Mockup:']) expect(text).not.toContain(aid);
    await expect(page.locator('.mock-aid')).toHaveCount(0);
  }
});
