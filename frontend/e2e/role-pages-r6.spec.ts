import { existsSync, readFileSync } from 'node:fs';
import { Browser, Page, Response, expect, test } from '@playwright/test';
import { signIn } from './support';

// Round R6i on the live stack (PLT-53, AST-24): the asset page a person reaches by scanning a label requests only the
// sections their role may view. A badge-signed operator/driver (assets.view and meters only), a technician limited to
// one site and the read-only auditor each scan CWP-01 by typed code and land on the asset with no permission banner and
// no failed request (status >= 400). Also W2: the notification templates page renders without a page error.

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);

/** CO-R7-18 row 26 (lead E4): a site name is matched literally, never as a pattern (regex characters escaped). */
const escapeRegExp = (s: string): string => s.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
const DENIED = 'You do not have permission to do this';

/** Collects every API/page response with status >= 400 and every uncaught page error from now on. */
function watch(page: Page): { failed: string[]; errors: string[] } {
  const out = { failed: [] as string[], errors: [] as string[] };
  page.on('response', (r: Response) => {
    if (r.status() >= 400) out.failed.push(`${r.status()} ${r.request().method()} ${new URL(r.url()).pathname}`);
  });
  page.on('pageerror', (e) => out.errors.push(e.message));
  return out;
}

/** Scan CWP-01 by typed code on the phone scan screen and land on its asset page. */
async function scanCwp(page: Page): Promise<void> {
  await page.goto('/assets/scan');
  await expect(page.getByRole('heading', { name: 'Scan label', level: 1 })).toBeVisible();
  await page.getByLabel(/^Enter code by typing/).fill('CWP-01');
  await page.getByRole('button', { name: 'Open asset' }).click();
  await expect(page.getByRole('heading', { level: 1 })).toContainText('CWP-01');
}

/** The asset page is useful (identity, status, location) and clean (no banner, no failed request, no page error). */
async function assertCleanAssetPage(page: Page, seen: { failed: string[]; errors: string[] }, location: string): Promise<void> {
  await expect(page.getByRole('heading', { level: 1 })).toContainText('Chilled water pump set 1');
  await expect(page.locator('.ww-pagehead')).toContainText(location);
  await expect(page.getByTestId('status')).toHaveText(/\S/); // the status chip
  await page.waitForLoadState('networkidle');
  expect(seen.errors, 'page errors').toEqual([]);
  expect(seen.failed, 'responses with status >= 400').toEqual([]);
  await expect(page.getByText(DENIED)).toHaveCount(0);
}

async function cwpFacts(page: Page): Promise<{ id: string; site: string; location: string }> {
  const res = await page.request.get('/api/v1/scan/resolve?code=CWP-01');
  expect(res.ok()).toBe(true);
  const id = (await res.json()).assetId as string;
  const detail = await (await page.request.get(`/api/v1/assets/${id}`)).json();
  return { id, site: detail.siteName as string, location: detail.locationPath as string };
}

let facts: { id: string; site: string; location: string } | undefined;

/**
 * The badge to sign in with: the seeded one (WW_E2E_BADGE_FILE, the dev_badge.txt seed-dev writes beside the password
 * file: lines "code: ..." and "pin: ...", read at run time, never printed) or, without it, one issued here by the acme
 * administrator through the user screen (as labels-r5 does).
 */
async function badgeFor(page: Page): Promise<{ code: string; pin: string }> {
  const file = process.env['WW_E2E_BADGE_FILE'];
  if (file && existsSync(file)) {
    const text = readFileSync(file, 'utf8');
    const code = /^code:\s*(\S+)/m.exec(text)?.[1];
    const pin = /^pin:\s*(\S+)/m.exec(text)?.[1];
    if (code && pin) return { code, pin };
  }
  await signIn(page, 'acme', 'admin@acme.test', 'Avery Admin');
  await page.goto('/admin/users');
  await page.getByRole('link', { name: 'Dana Driver' }).click();
  await page.locator('#t-badge').getByRole('button', { name: /^Issue (a new )?badge$/ }).click();
  const pinDialog = page.getByRole('dialog');
  await pinDialog.getByLabel(/^New PIN/).fill('2580');
  await pinDialog.getByLabel(/^Confirm PIN/).fill('2580');
  await pinDialog.getByRole('button', { name: 'Issue badge' }).click();
  return { code: (await page.getByTestId('badge-issued').locator('dd.ww-mono').textContent())!.trim(), pin: '2580' };
}

test('PLT-53 AST-24: a badge-signed operator scans CWP-01 and sees the asset with no permission banner and no failed request', async ({ page, browser }) => {
  const b = await badgeFor(page);
  const device = await browser.newContext();
  const op = await device.newPage();
  await op.goto('/badge?org=acme');
  await op.getByLabel(/^Enter badge code by typing/).fill(b.code);
  await op.getByRole('button', { name: 'Next' }).click();
  await op.getByLabel(/^PIN/).fill(b.pin);
  await op.getByRole('button', { name: 'Sign in' }).click();
  await expect(op.getByRole('heading', { name: 'Signed in as Dana Driver' })).toBeVisible();
  const seen = watch(op);
  await op.getByRole('link', { name: 'Scan an asset' }).click();
  await op.getByLabel(/^Enter code by typing/).fill('CWP-01');
  await op.getByRole('button', { name: 'Open asset' }).click();
  await expect(op.getByRole('heading', { level: 1 })).toContainText('CWP-01');
  facts ??= await cwpFacts(op); // assets.view is in the operator role
  await assertCleanAssetPage(op, seen, facts.location);
  // sections the role may not view are not rendered at all; meters.view is in the role
  await expect(op.locator('#t-documents')).toHaveCount(0);
  await expect(op.locator('#t-labels')).toHaveCount(0);
  await expect(op.locator('#t-meters')).toBeVisible();
  await expect(op.getByRole('navigation', { name: 'Sections' }).getByRole('link', { name: 'Documents' })).toHaveCount(0);
  // the asset's timeline, one link away, is clean for the operator too
  await op.getByRole('link', { name: 'Open timeline' }).first().click();
  await expect(op.getByRole('heading', { level: 1 })).toBeVisible();
  await op.waitForLoadState('networkidle');
  expect(seen.errors, 'page errors on the timeline').toEqual([]);
  expect(seen.failed, 'responses with status >= 400 on the timeline').toEqual([]);
  await expect(op.getByText(DENIED)).toHaveCount(0);
  await device.close();
});

async function inviteSiteTechnician(page: Page, browser: Browser, site: string): Promise<{ email: string; name: string; pw: string }> {
  const email = `e2e.tech.${stamp}@acme.test`;
  const name = `Tess Site ${stamp}`;
  await page.goto('/admin/users/new');
  await page.getByLabel('Email').fill(email);
  await page.getByLabel('Full name').fill(name);
  await page.getByLabel('Role').selectOption({ label: 'Technician' });
  await page.getByLabel('All sites').uncheck();
  // by accessible name (trimmed): the wrapping label's text starts with a space, so an anchored getByLabel never matches
  await page.getByRole('checkbox', { name: new RegExp(`^${escapeRegExp(site)} \\(`) }).check();
  await page.getByRole('button', { name: 'Send invitation' }).click();
  const link = (await page.getByTestId('invite-link').textContent())!.trim();
  const guest = await browser.newContext();
  const g = await guest.newPage();
  await g.goto(link);
  const pw = `E2e-${stamp}-pass-Ok`;
  await g.getByLabel(/^New password/).fill(pw);
  await g.getByLabel('Confirm new password').fill(pw);
  await g.getByRole('button', { name: 'Next', exact: true }).click(); // UX1 Round B: step 1 of the setup wizard (Run 1: 'Set password')
  await expect(g.getByText('Your password is set.')).toBeVisible();
  await guest.close();
  return { email, name, pw };
}

test('AST-24: the seeded technician (all sites) scans CWP-01 and sees a clean asset page', async ({ page }) => {
  await signIn(page, 'acme', 'ops@x.test', 'Toni Tech');
  const seen = watch(page);
  await scanCwp(page);
  await assertCleanAssetPage(page, seen, (facts ??= await cwpFacts(page)).location);
  await expect(page.locator('#t-documents')).toBeVisible(); // documents.view is in the technician role
});

test('AST-24: a technician limited to the asset site scans CWP-01 and sees a clean asset page', async ({ page, browser }) => {
  await signIn(page, 'acme', 'admin@acme.test', 'Avery Admin');
  facts ??= await cwpFacts(page);
  const t = await inviteSiteTechnician(page, browser, facts.site);
  const ctx = await browser.newContext();
  const tp = await ctx.newPage();
  await signIn(tp, 'acme', t.email, t.name, t.pw);
  const seen = watch(tp);
  await scanCwp(tp);
  await assertCleanAssetPage(tp, seen, facts.location);
  await expect(tp.locator('#t-documents')).toBeVisible(); // documents.view is in the technician role
  await ctx.close();
});

test('AST-24: the read-only auditor scans CWP-01 and sees a clean asset page', async ({ page }) => {
  await signIn(page, 'acme', 'auditor@acme.test', 'Audra Auditor');
  const seen = watch(page);
  await scanCwp(page);
  await assertCleanAssetPage(page, seen, (facts ??= await cwpFacts(page)).location);
});

test('W2: the notification templates page lists the templates with their channels and no page error', async ({ page }) => {
  // any person holding organization.view and notifications.view; the read-only auditor holds both
  await signIn(page, 'acme', 'auditor@acme.test', 'Audra Auditor');
  const seen = watch(page);
  await page.goto('/admin/settings/templates');
  await expect(page.getByRole('heading', { name: 'Notification templates', level: 1 })).toBeVisible();
  const table = page.getByRole('table');
  await expect(table.getByRole('row').nth(1)).toBeVisible();
  // API truth on screen: each type's default channels, in words
  const rows = (await (await page.request.get('/api/v1/notifications/templates')).json()) as { typeName: string; defaultChannels: string[] }[];
  expect(rows.length).toBeGreaterThan(0);
  // Developer fix (Run 13 R5 live run, FX13-5 sibling, disclosed): the seeded Emergency work order template also has the push channel, shown 'Push'
  const words: Record<string, string> = { email: 'Email', in_app: 'In-app', push: 'Push' };
  for (const r of rows) {
    // CO-R7-18 row 27 (lead E5): an empty list renders the dash (templateChannels); an empty expected string would always pass
    const expected = (r.defaultChannels ?? []).length ? r.defaultChannels.map((c) => words[c] ?? c).join(', ') : '-';
    // Developer fix (Run 13 R5 live run, disclosed): a type name can be a substring of another (New comment ... / New comment on a work order ...),
    // so the row is the one whose cell is exactly the type name
    await expect(table.getByRole('row').filter({ has: page.getByRole('cell', { name: r.typeName, exact: true }) }).first()).toContainText(expected);
  }
  await page.waitForLoadState('networkidle');
  expect(seen.errors, 'page errors').toEqual([]);
  expect(seen.failed, 'responses with status >= 400').toEqual([]);
});
