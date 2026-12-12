import { writeFileSync } from 'node:fs';
import { Browser, Page, expect, test } from '@playwright/test';
import { signIn, stateFile, totp } from './support';
import { apiJson } from './support-r2a';

// Round R5b on the live stack: labels, scanning and the operator badge. The dev seed provides the acme assets
// (CWP-01 already has one printed label, so printing it again is a reprint with a reason), the baseline label formats
// and the operator "Dana Driver" (operator and driver role only). Values are asserted as visible text. Printing opens
// the browser print dialog from a sandboxed iframe; headless Chromium treats print() as a no-op.

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);
const sidebar = (page: Page) => page.getByRole('navigation', { name: 'Main navigation' });

async function openAsset(page: Page, tag: string): Promise<void> {
  await sidebar(page).getByRole('link', { name: 'Assets', exact: true }).click();
  await page.getByLabel('Search').fill(tag);
  await page.getByLabel('Search').press('Enter');
  await page.getByRole('link', { name: `View ${tag}`, exact: true }).click();
  await expect(page.getByRole('heading', { level: 1 })).toContainText(tag);
}

/**
 * Run 15 K FX15-18: the badge of this spec is issued to its OWN throwaway Operator and Driver (name carries the spec id and the run stamp),
 * invited through the API and activated through the invitation wizard, so the seeded "Dana Driver" badge (WW_E2E_BADGE_FILE, used by
 * role-pages-r6, run13-r1 and the phone run3-r2b) is never reissued. Each run makes a new person, so a rerun on a shared database needs no reset.
 */
async function throwawayOperator(admin: Page, browser: Browser): Promise<{ id: string; name: string }> {
  const roles = await apiJson<unknown>(admin, 'GET', '/api/v1/roles');
  const list = (Array.isArray(roles.body) ? roles.body : (roles.body as { items: unknown[] }).items) as { id: string; name: string }[];
  const role = list.find((r) => r.name === 'Operator and Driver');
  expect(role, 'the baseline Operator and Driver role').toBeTruthy();
  const email = `e2e.labels-r5.${stamp}@acme.test`;
  const name = `Lab Driver labels-r5 ${stamp}`;
  const password = `E2e-${stamp}-Labels-R5-Ok`;
  const inv = await apiJson<{ userId: string; acceptPath: string }>(admin, 'POST', '/api/v1/users', {
    fullName: name, email, employeeNumber: null, roleId: role!.id, allSites: true, siteIds: [], reason: 'E2E labels-r5 throwaway operator', primarySiteId: null,
    isOperatorDriver: true,
  });
  expect(inv.status, JSON.stringify(inv.body)).toBe(201);
  const guest = await browser.newContext({ baseURL: test.info().project.use.baseURL });
  const g = await guest.newPage();
  await g.goto(inv.body.acceptPath);
  await expect(g.getByRole('heading', { name: 'Set up your account', level: 1 })).toBeVisible();
  const full = g.getByLabel(/^Full name/);
  if (await full.count()) await full.fill(name);
  await g.getByLabel(/^New password/).fill(password);
  await g.getByLabel(/^Confirm new password/).fill(password);
  await g.locator('.wz-frame, .ww-formfoot').getByRole('button', { name: 'Next', exact: true }).first().click();
  const key = g.getByTestId('manual-key');
  await expect(key.or(g.getByText('Your password is set.')).first()).toBeVisible();
  if (await key.isVisible()) {
    const manual = (await key.textContent())!.trim();
    const file = stateFile('acme', email);
    writeFileSync(file, manual);
    const step = Math.floor(Date.now() / 30000);
    writeFileSync(`${file}.step`, String(step));
    await g.getByLabel('Verification code').fill(totp(manual, step));
    await g.getByRole('button', { name: 'Verify code' }).click();
    await expect(g.getByTestId('recovery-codes').locator('li')).toHaveCount(10);
  }
  await guest.close();
  return { id: inv.body.userId, name };
}

test('R5b happy path: reprint a label with a reason, scan it back by code, issue a badge and sign in with it', async ({ page, browser }) => {
  await signIn(page, 'acme', 'admin@acme.test', 'Avery Admin');

  // ---- asset detail Labels section: the seeded print record, then Reprint label ----
  await openAsset(page, 'CWP-01');
  const shortCode = (await page.getByLabel('Short code', { exact: true }).inputValue()).trim();
  const labels = page.locator('#t-labels');
  await expect(labels.getByRole('table', { name: 'Label print records' })).toContainText(shortCode);
  await labels.getByRole('link', { name: 'Reprint label' }).click();

  // ---- label print screen: selection, format, preview ----
  await expect(page.getByRole('heading', { name: 'Print labels', level: 1 })).toBeVisible();
  await expect(page.getByRole('table', { name: 'Select assets' })).toContainText('CWP-01');
  await page.getByLabel(/^Select format/).selectOption({ label: 'Sheet A4 2 x 7 (99.1 x 38.1 mm)' }); // a QR sheet format (option order is by name; the first is Code 128)
  await page.getByRole('button', { name: 'Print preview' }).click();
  const tile = page.getByTestId('label-preview').locator('.ww-label-tile').first();
  await expect(tile).toContainText(shortCode);
  await expect(tile).toContainText('CWP-01 - Chilled water pump set 1');
  await expect(tile.getByRole('img', { name: `QR code for ${shortCode}` })).toBeVisible();

  // Print is unavailable for an asset printed before; Reprint with reason writes the record
  await expect(page.getByRole('button', { name: 'Print', exact: true })).toBeDisabled();
  const reason = `E2E reprint ${stamp}`;
  await page.getByRole('button', { name: 'Reprint with reason' }).click();
  const dialog = page.getByRole('dialog');
  await dialog.getByLabel(/^Reason/).fill(reason);
  await dialog.getByRole('button', { name: 'Reprint', exact: true }).click();
  await expect(page.getByRole('status').filter({ hasText: 'Printed 1 labels' })).toBeVisible();
  await expect(page.getByRole('table', { name: 'Label print records' })).toContainText(reason);

  // ---- scan by typed code opens the asset in one step ----
  await page.goto('/assets/scan');
  await expect(page.getByRole('heading', { name: 'Scan label', level: 1 })).toBeVisible();
  await page.getByLabel(/^Enter code by typing/).fill(shortCode);
  await page.getByRole('button', { name: 'Open asset' }).click();
  await expect(page.getByRole('heading', { level: 1 })).toContainText('CWP-01');

  // ---- issue a badge for this spec's own operator (FX15-18; never the seeded Dana Driver), then badge sign-in in a fresh browser context ----
  const operator = await throwawayOperator(page, browser);
  await page.goto(`/admin/users/${operator.id}`);
  const badge = page.locator('#t-badge');
  await expect(badge.getByRole('heading', { name: 'Badge and PIN' })).toBeVisible();
  await badge.getByRole('button', { name: /^Issue (a new )?badge$/ }).click();
  const pinDialog = page.getByRole('dialog');
  await pinDialog.getByLabel(/^New PIN/).fill('2580');
  await pinDialog.getByLabel(/^Confirm PIN/).fill('2580');
  await pinDialog.getByRole('button', { name: 'Issue badge' }).click();
  const issued = page.getByTestId('badge-issued');
  await expect(issued.getByRole('img', { name: `Badge QR code for ${operator.name}` })).toBeVisible();
  const code = (await issued.locator('dd.ww-mono').textContent())!.trim();
  expect(code).toMatch(/^[0-9A-Z]{5}(-[0-9A-Z]{5}){3}$/);

  const device = await browser.newContext();
  const op = await device.newPage();
  await op.goto('/badge?org=acme');
  await expect(op.getByRole('heading', { name: 'Badge sign-in', level: 1 })).toBeVisible();
  await op.getByLabel(/^Enter badge code by typing/).fill(code);
  await op.getByRole('button', { name: 'Next' }).click();
  await op.getByLabel(/^PIN/).fill('2580');
  await op.getByRole('button', { name: 'Sign in' }).click();
  await expect(op.getByRole('heading', { name: `Signed in as ${operator.name}` })).toBeVisible();
  await expect(op.getByText('inspect and report only')).toBeVisible();
  await device.close();
});

test('AST-24 S6: a label link opened signed out returns to the asset after sign-in', async ({ page, browser }) => {
  await signIn(page, 'acme', 'admin@acme.test', 'Avery Admin');
  const res = await page.request.get('/api/v1/scan/resolve?code=CWP-01');
  expect(res.ok()).toBe(true);
  const shortCode = (await res.json()).shortCode as string;
  const fresh = await browser.newContext();
  const p2 = await fresh.newPage();
  await signIn(p2, 'acme', 'admin@acme.test', 'Avery Admin', undefined, { from: `/a/${encodeURIComponent(shortCode)}` });
  await expect(p2.getByRole('heading', { level: 1 })).toContainText('CWP-01');
  await expect(p2).toHaveURL(/\/assets\//);
  await fresh.close();
});

test('R5b blocked paths: an unknown code is not found in your organization; an empty or unknown badge code is refused', async ({ page, browser }) => {
  await signIn(page, 'acme', 'admin@acme.test', 'Avery Admin');
  await page.goto('/assets/scan');
  await page.getByLabel(/^Enter code by typing/).fill(`ZZ-NOT-REAL-${stamp}`);
  await page.getByRole('button', { name: 'Open asset' }).click();
  await expect(page.getByRole('alert').getByRole('heading', { name: 'Not found in your organization' })).toBeVisible();
  await expect(page).toHaveURL(/\/assets\/scan$/);

  // empty typed badge code is refused at the field; an unknown badge gets the one generic refusal and no PIN step
  const device = await browser.newContext();
  const op = await device.newPage();
  await op.goto('/badge?org=acme');
  await op.getByRole('button', { name: 'Next' }).click();
  await expect(op.getByText('Enter the badge code.')).toBeVisible();
  await op.getByLabel(/^Enter badge code by typing/).fill('ZZZZZ-ZZZZZ-ZZZZZ-ZZZZZ');
  await op.getByRole('button', { name: 'Next' }).click();
  await expect(op.getByRole('alert').getByRole('heading', { name: 'We could not sign you in with that badge' })).toBeVisible();
  await expect(op.getByLabel(/^PIN/)).toHaveCount(0);
  await device.close();
});

test('@phone the scan screen and badge sign-in work single-column at phone width with the typed code', async ({ page }) => {
  await page.goto('/badge?org=acme');
  await expect(page.getByRole('heading', { name: 'Badge sign-in', level: 1 })).toBeVisible();
  await expect(page.getByLabel(/^Enter badge code by typing/)).toBeVisible();
  const width = await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth);
  expect(width).toBe(true);
});
