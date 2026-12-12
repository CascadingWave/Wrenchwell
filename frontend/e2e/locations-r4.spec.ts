import { Page, expect, test } from '@playwright/test';
import { signIn } from './support';

// Round 4 structure on the live stack: the location tree (AST-01, PLT-11 AC5) and asset classes with criticality and the
// class downtime rate (AST-09, AST-10, AST-29). Data is created through the UI; values are asserted as visible text.
// Signed in as the seeded acme administrator (the dev seed provides Building/Floor/Room types under North Plant and
// South Depot). One chained happy path plus two negative specs (excluded from the watch run by name).

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);

test.beforeEach(async ({ page }) => {
  await signIn(page, 'acme', 'admin@acme.test', 'Avery Admin');
});

const sidebar = (page: Page) => page.getByRole('navigation', { name: 'Main navigation' });

async function addLocation(page: Page, name: string, type: string, parentSearch: string, parentPath: string, code: string): Promise<void> {
  await page.getByRole('link', { name: 'Add location' }).first().click();
  await expect(page.getByRole('heading', { name: 'Add location', level: 1 })).toBeVisible();
  await page.getByLabel(/^Find a parent location/).fill(parentSearch);
  await page.getByLabel(/^Find a parent location/).press('Enter');
  await page.getByLabel(/^Parent location/).selectOption({ label: parentPath });
  await page.getByLabel(/^Node type/).selectOption({ label: type });
  await page.getByLabel(/^Name/).fill(name);
  await page.getByLabel(/^Short code/).fill(code);
  await page.getByRole('button', { name: 'Save location' }).click();
  await expect(page.getByRole('heading', { name, level: 1 })).toBeVisible();
}

test('R4 happy path: a building and a room through the forms, move across sites, close and reopen, then a class with criticality and rate', async ({ page }) => {
  // ---- the tree: sites first, expand North Plant ----
  await sidebar(page).getByRole('link', { name: 'Locations', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Locations', level: 1 })).toBeVisible();
  const tree = page.getByRole('list', { name: 'Location tree' });
  await expect(tree.getByRole('link', { name: 'North Plant (NP)' })).toBeVisible();
  await tree.getByRole('button', { name: 'Expand North Plant (NP)' }).click();
  await expect(tree.getByRole('link', { name: 'Building A', exact: true })).toBeVisible();
  await expect(page.getByTestId('depth-notice')).toContainText('levels deep');

  // ---- add a building under North Plant, then a room under it (create through the UI) ----
  const building = `E2E Hall ${stamp}`;
  const room = `E2E Store ${stamp}`;
  const bcode = `H${stamp.slice(-5).toUpperCase()}`;
  await addLocation(page, building, 'Building', 'North Plant', 'North Plant', bcode);
  await expect(page.getByText(`Building under North Plant.`)).toBeVisible();
  await page.getByRole('link', { name: 'Add child location' }).click();
  await expect(page.getByLabel(/^Parent location/)).toHaveValue(/.+/);
  await page.getByLabel(/^Node type/).selectOption({ label: 'Room' });
  await page.getByLabel(/^Name/).fill(room);
  await page.getByLabel(/^Short code/).fill('ST1');
  await page.getByRole('button', { name: 'Save location' }).click();
  await expect(page.getByRole('heading', { name: room, level: 1 })).toBeVisible();
  await expect(page.getByText(`Room under North Plant / ${building}.`)).toBeVisible();

  // ---- search shows the full path ----
  await page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name: 'Locations' }).click();
  await page.getByLabel(/^Search/).fill(room);
  await page.getByRole('button', { name: 'Apply filters' }).click();
  const hit = page.getByRole('table', { name: 'Search results' }).getByRole('row', { name: new RegExp(room) });
  await expect(hit).toContainText(`North Plant / ${building} / ${room}`);

  // ---- move the building (with its room) to South Depot: one action, recorded in move history ----
  await page.getByLabel(/^Search/).fill(building);
  await page.getByRole('button', { name: 'Apply filters' }).click();
  await page.getByRole('table', { name: 'Search results' }).getByRole('link', { name: building, exact: true }).click();
  await page.getByRole('button', { name: 'Move location' }).click();
  const dialog = page.getByRole('dialog');
  await dialog.getByLabel(/^Find a parent location/).fill('South Depot');
  await dialog.getByLabel(/^Find a parent location/).press('Enter');
  await dialog.getByLabel(/^New parent location/).selectOption({ label: 'South Depot' });
  await dialog.getByLabel(/^Reason/).fill(`E2E layout change ${stamp}`);
  await dialog.getByRole('button', { name: 'Move location' }).click();
  await expect(page.getByRole('status').filter({ hasText: '2 location(s) moved with it' })).toBeVisible();
  await expect(page.getByText('Building under South Depot.')).toBeVisible();
  await page.getByRole('navigation', { name: 'Sections' }).getByRole('link', { name: 'Move history' }).click();
  const move = page.getByRole('table', { name: 'Moves' }).getByRole('row', { name: new RegExp(`E2E layout change ${stamp}`) });
  await expect(move).toContainText('North Plant');
  await expect(move).toContainText('South Depot');
  await expect(move).toContainText('Avery Admin');

  // ---- close the building (never delete); the room below cannot take new children; reopen ----
  await page.getByRole('navigation', { name: 'Sections' }).getByRole('link', { name: 'Overview' }).click();
  await page.getByRole('button', { name: 'Close location' }).click();
  await page.getByRole('dialog').getByLabel('Reason for change').fill(`E2E close ${stamp}`);
  await page.getByRole('dialog').getByRole('button', { name: 'Close location' }).click();
  await expect(page.getByRole('heading', { name: 'This location is closed and read only' })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Move location' })).toBeDisabled();
  await page.getByRole('button', { name: 'Reopen location' }).first().click();
  await page.getByRole('dialog').getByLabel('Reason for change').fill(`E2E reopen ${stamp}`);
  await page.getByRole('dialog').getByRole('button', { name: 'Reopen location' }).click();
  await expect(page.getByRole('status').filter({ hasText: 'Location reopened.' })).toBeVisible();

  // ---- an asset class with a default criticality (consequence shown beside it) and a downtime rate ----
  const cls = `E2E Compressors ${stamp}`;
  await sidebar(page).getByRole('link', { name: 'Asset classes', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Asset classes', level: 1 })).toBeVisible();
  await page.getByRole('link', { name: 'Add class' }).first().click();
  await page.getByLabel(/^Name/).fill(cls);
  await page.getByLabel(/^Naming convention/).fill('CMP-{site}-{nnn}');
  await page.getByLabel(/^Default criticality level/).selectOption({ label: 'B' });
  await expect(page.getByTestId('consequence')).toContainText('B: Production slows');
  await page.getByLabel(/^Downtime cost rate per hour/).fill('250.00');
  await page.getByRole('button', { name: 'Save class' }).click();
  await expect(page.getByRole('heading', { name: `Asset class: ${cls}`, level: 1 })).toBeVisible();
  await expect(page.getByText(/In force from \d{4}-\d{2}-\d{2}: USD 250\.00 per hour\./)).toBeVisible();
  await page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name: 'Asset classes' }).click();
  await page.getByLabel(/^Search/).fill(cls);
  await page.getByRole('button', { name: 'Apply filters' }).click();
  const row = page.getByRole('table', { name: 'Asset classes' }).getByRole('row', { name: new RegExp(cls) });
  await expect(row).toContainText('CMP-{site}-{nnn}');
  await expect(row).toContainText('USD 250.00');
  await expect(row).toContainText('Active');
});

test('negative: a location without a name or short code is refused at the fields and nothing is created', async ({ page }) => {
  await page.goto('/locations/new');
  await expect(page.getByRole('heading', { name: 'Add location', level: 1 })).toBeVisible();
  await page.getByLabel(/^Find a parent location/).fill('North Plant');
  await page.getByLabel(/^Find a parent location/).press('Enter');
  await page.getByLabel(/^Parent location/).selectOption({ label: 'North Plant' });
  await page.getByLabel(/^Node type/).selectOption({ label: 'Building' });
  await page.getByRole('button', { name: 'Save location' }).click();
  await expect(page.getByRole('alert').filter({ hasText: 'Fix 2 fields before saving' })).toBeVisible();
  await expect(page.getByText('Name is required.', { exact: true }).last()).toBeVisible();
  await expect(page.getByText('Short code is required.', { exact: true }).last()).toBeVisible();
  await expect(page.getByRole('heading', { name: 'Add location', level: 1 })).toBeVisible();
  // out of band: no node without a name exists under North Plant (the API refuses one)
  const res = await page.request.get(`/api/v1/locations?q=${encodeURIComponent(`E2E Unnamed ${stamp}`)}`);
  expect(res.ok()).toBe(true);
  expect((await res.json()).total).toBe(0);
});

test('negative: a class with a negative downtime rate is refused at the field and not listed', async ({ page }) => {
  const cls = `E2E Negative ${stamp}`;
  await page.goto('/assets/classes/new');
  await page.getByLabel(/^Name/).fill(cls);
  await page.getByLabel(/^Downtime cost rate per hour/).fill('-10');
  await page.getByRole('button', { name: 'Save class' }).click();
  await expect(page.locator('#cr-e')).toHaveText('The downtime cost rate cannot be negative.'); // the field error (the summary repeats it)
  await expect(page.getByRole('heading', { name: 'Add asset class', level: 1 })).toBeVisible();
  const res = await page.request.get(`/api/v1/asset-classes?q=${encodeURIComponent(cls)}`);
  expect(res.ok()).toBe(true);
  expect((await res.json()).total).toBe(0);
});
