import { Page, expect, test } from '@playwright/test';
import { signIn } from './support';

// Round R6d named gaps on the live stack. Happy path through the UI: the administrator picks a site in the top-bar
// switcher and the asset list follows it (PLT-11 AC4), the choice survives a reload, then the pack content page shows the
// loaded core rule data with citations and the other packs show "No content installed" (PLT-37 AC7). Blocked path: a
// DELETE sent to an asset is refused with the record named, and the asset is still there (PLT-23 AC1, checked out of band).
// The dev seed provides Avery Admin in acme with at least two sites and the acme assets (CWP-01 ...).

test.describe.configure({ mode: 'serial' });

const sidebar = (page: Page) => page.getByRole('navigation', { name: 'Main navigation' });

interface SiteJson { id: string; name: string; shortCode: string | null }
interface MeJson { sites: SiteJson[] }
interface AssetJson { id: string; tag: string }

test('R6d happy path: site switcher narrows the asset list and is remembered; pack content shows loaded rule data', async ({ page }) => {
  await signIn(page, 'acme', 'admin@acme.test', 'Avery Admin');
  const me = (await (await page.request.get('/api/v1/auth/me')).json()) as MeJson;
  expect(me.sites.length).toBeGreaterThan(1);
  const site = me.sites[0];
  const label = site.shortCode ? `${site.name} (${site.shortCode})` : site.name;

  const switcher = page.getByLabel('Site', { exact: true });
  await expect(switcher.locator('option', { hasText: 'All my sites' })).toHaveCount(1);
  await sidebar(page).getByRole('link', { name: 'Assets', exact: true }).first().click();
  await switcher.selectOption({ label });
  await expect(page.getByText(new RegExp(`Site: ${site.name}`)).first()).toBeVisible();
  await page.reload();
  await expect(page.getByLabel('Site', { exact: true })).toHaveValue(site.id);

  await page.goto('/admin/packs/content');
  await expect(page.getByRole('heading', { name: 'Pack content versions', level: 1 })).toBeVisible();
  const core = page.locator('[data-pack="core"]');
  await expect(core.getByRole('heading', { name: 'Loaded rule data' })).toBeVisible();
  await expect(core.locator('[data-ruleset="platform.security_defaults"]')).toContainText('Wrenchwell platform default');
  // Run 15 G4 (disclosed amendment, RG-4): Run 15 R5 (RC2, F1607/F1674) ships Food content (food.pack.json, installed at start), so Food
  // now lists its content version; the empty state is asserted on a pack that still ships no content of its own (a Safety sub-pack)
  await expect(page.locator('[data-pack="food"]')).toContainText(/Installed version: \d+\.\d+\.\d+/);
  await expect(page.locator('[data-pack="food"]')).not.toContainText('No content installed');
  await expect(page.locator('[data-pack="safety_hazcom"]')).toContainText('No content installed');

  await switcher.selectOption({ label: 'All my sites' }).catch(() => undefined);
});

test('R6d blocked path: deleting an asset is refused by record and the asset stays', async ({ page }) => {
  await signIn(page, 'acme', 'admin@acme.test', 'Avery Admin');
  const list = (await (await page.request.get('/api/v1/assets?search=CWP-01')).json()) as { items: AssetJson[] };
  const asset = list.items.find((a) => a.tag === 'CWP-01')!;
  const xsrf = (await page.context().cookies()).find((c) => c.name === 'XSRF-TOKEN')?.value ?? '';
  const res = await page.request.delete(`/api/v1/assets/${asset.id}`, { headers: { 'X-XSRF-TOKEN': xsrf } });
  expect(res.status()).toBe(405);
  expect(((await res.json()) as { detail: string }).detail).toContain('Retire the asset instead');
  expect((await page.request.get(`/api/v1/assets/${asset.id}`)).status()).toBe(200);
  await page.goto(`/assets/${asset.id}`);
  await expect(page.getByRole('button', { name: /delete/i })).toHaveCount(0);
});
