import { Page, expect, test } from '@playwright/test';
import { signIn } from './support';

// Run 2 Round E on the live stack (scripts/dev/stack.ps1), signed in as the seeded acme administrator (Avery Admin).
// AST-30 / INV-29 custody, spec FunctionalSpec_Wrenchwell_Custody_v1 section 11 item 6 and the check-in acceptance:
//   1. the administrator adds a class marked "Portable (can be checked out)" through the class form (the dev seed has no
//      portable class) and adds an asset in it through the Add asset form (create through the UI, not seed);
//   2. at 320 px (phone width) the label scan landing /assets/custody/check-out?code=<short code> opens the check-out form with
//      the defaults filled (holder = me, a due-back date, condition Good) and ONE tap on Check out completes it (two taps from the
//      scan); the asset then shows the Out banner "Checked out to Avery Admin since ...";
//   3. check-in with condition Damaged and the out-of-service option ("Also take this item out of service" in the spec; the
//      mockup's "Take the asset out of service" select after "Report damage": both are handled) -> the asset shows Out of service;
//   4. cleanup: the asset is returned to In service, so the spec can run again (each run creates its own class and asset).
// Negative (second spec category, excluded from the RV watch-run): a due-back date in the past is refused at the field and no
// record is created (out-of-band GET /api/v1/assets/{id}/custody).
// Values are asserted as visible text (Standards Guide #1). Labels and texts from design/ui-spec/scr-ast-custody-*.html.

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);
const sidebar = (page: Page) => page.getByRole('navigation', { name: 'Main navigation' });
const NAME = 'Avery Admin';
const LOCATION = 'North Plant / Building A / Floor 1 / Pump room';

async function confirmInDialog(page: Page, button: string): Promise<void> {
  const dialog = page.getByRole('dialog');
  await expect(dialog).toBeVisible();
  await dialog.getByRole('button', { name: button, exact: true }).click();
  await expect(dialog).toBeHidden();
}

/** Adds a portable class through the class form. */
async function addPortableClass(page: Page, cls: string): Promise<void> {
  await sidebar(page).getByRole('link', { name: 'Asset classes', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Asset classes', level: 1 })).toBeVisible();
  await page.getByRole('link', { name: 'Add class' }).first().click();
  await page.getByLabel(/^Name/).fill(cls);
  await page.getByLabel(/^Portable/).check(); // scr-ast-class-form: "Portable (can be checked out)"
  await page.getByRole('button', { name: 'Save class' }).click();
  await expect(page.getByRole('heading', { name: `Asset class: ${cls}`, level: 1 })).toBeVisible();
  await expect(page.getByLabel(/^Portable/)).toBeChecked();
}

/** Adds an asset of the class through the Add asset form; returns its detail path and short code. */
async function addAsset(page: Page, cls: string, name: string, tag: string): Promise<{ url: string; shortCode: string }> {
  await page.goto('/assets/new');
  await expect(page.getByRole('heading', { name: 'Add asset', level: 1 })).toBeVisible();
  await page.getByLabel(/^Name/).fill(name);
  await page.getByLabel(/^Class/).selectOption({ label: cls });
  await page.getByLabel(/^Location/).selectOption({ label: LOCATION });
  await page.getByLabel(/^Tag/).fill(tag);
  await page.getByRole('button', { name: 'Save asset' }).click();
  const heading = page.getByRole('heading', { name: `${tag} ${name}`, level: 1 });
  const acknowledge = page.getByLabel('Acknowledge warning (recorded as a data-quality item)');
  await expect(heading.or(acknowledge)).toBeVisible();
  if (await acknowledge.isVisible()) {
    await acknowledge.check();
    await page.getByRole('button', { name: 'Save asset' }).click();
  }
  await expect(heading).toBeVisible();
  const shortCode = (await page.getByLabel('Short code', { exact: true }).inputValue()).trim();
  expect(shortCode).not.toBe('');
  return { url: new URL(page.url()).pathname, shortCode };
}

/** Chooses Damaged and turns the out-of-service option on, whichever control the screen uses (checkbox or the mockup's select). */
async function damagedAndOutOfService(page: Page): Promise<void> {
  const form = page.locator('form[data-ww-form="ast-custody-checkin"]');
  await form.getByLabel(/^Condition now/).selectOption({ label: 'Damaged' });
  const oos = form.getByLabel(/take (this item|the asset) out of service/i);
  if (!(await oos.isVisible())) {
    const report = form.getByLabel(/^Report damage/);
    if (await report.isVisible()) await report.check();
  }
  await expect(oos).toBeVisible();
  await expect(oos).toBeEnabled(); // the administrator holds assets.edit at the site
  if ((await oos.evaluate((e) => e.tagName)) === 'SELECT') {
    const yes = ((await oos.locator('option').filter({ hasText: /^Yes/ }).first().textContent()) ?? '').trim();
    await oos.selectOption({ label: yes });
  } else {
    await oos.check();
  }
}

test('AST-30 happy path: portable class, scan landing at 320 px checks out in one tap, damaged check-in takes the asset out of service', async ({ page }) => {
  await signIn(page, 'acme', 'admin@acme.test', NAME);

  // ---- 1. a portable class and an asset in it, through the forms ----
  const cls = `E2E Hand tools ${stamp}`;
  const name = `E2E torque wrench ${stamp}`;
  const tag = `E2E-TW-${stamp}`.toUpperCase();
  await addPortableClass(page, cls);
  const { url: assetUrl, shortCode } = await addAsset(page, cls, name, tag);
  await expect(page.locator('nav.ww-tabs').getByRole('link', { name: 'Custody' })).toBeVisible(); // portable class: the Custody tab is offered

  // ---- 2. the label scan landing at phone width: defaults filled, one tap ----
  await page.setViewportSize({ width: 320, height: 640 });
  await page.goto(`/assets/custody/check-out?code=${encodeURIComponent(shortCode)}`); // what the label QR resolves to (tap 1: the scan)
  await expect(page.getByRole('heading', { name: 'Check out an asset', level: 1 })).toBeVisible();
  const form = page.locator('form[data-ww-form="ast-custody-checkout"]');
  await expect(form).toContainText(shortCode);
  await expect(form).toContainText(name);
  const holder = form.getByLabel(/^Holder/);
  if ((await holder.evaluate((e) => e.tagName)) === 'SELECT') await expect(holder.locator('option:checked')).toHaveText(NAME);
  else await expect(holder).toHaveValue(new RegExp(NAME));
  await expect(form.getByLabel(/^Due back/)).toHaveValue(/^\d{4}-\d{2}-\d{2}/);
  await expect(form.getByLabel(/^Condition now/).locator('option:checked')).toHaveText('Good');
  // single column at 320 px: the form does not overflow the viewport
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(320);
  await form.getByRole('button', { name: 'Check out', exact: true }).click(); // tap 2: done
  await expect(page.getByRole('status').filter({ hasText: /checked out to Avery Admin/ })).toBeVisible();

  // the asset shows the Out banner (API truth: the record is open)
  await page.goto(assetUrl);
  await expect(page.getByText(new RegExp(`Checked out to ${NAME} since \\d{4}-\\d{2}-\\d{2}, due back \\d{4}-\\d{2}-\\d{2}`))).toBeVisible();
  const assetId = assetUrl.split('/').pop()!;
  const open = await (await page.request.get(`/api/v1/assets/${assetId}/custody`)).json();
  expect(open.current?.holderName).toBe(NAME);
  expect(open.current?.status).toBe('out');

  // ---- 3. check-in Damaged with the out-of-service option ----
  await page.setViewportSize({ width: 1280, height: 800 });
  await page.locator('nav.ww-tabs').getByRole('link', { name: 'Custody' }).click();
  await expect(page.getByText('Current holder')).toBeVisible();
  await page.getByRole('link', { name: 'Check in', exact: true }).or(page.getByRole('button', { name: 'Check in', exact: true })).first().click();
  await expect(page.locator('form[data-ww-form="ast-custody-checkin"]')).toBeVisible();
  await damagedAndOutOfService(page);
  await page.locator('form[data-ww-form="ast-custody-checkin"]').getByLabel(/^Notes?/).fill(`E2E cracked housing ${stamp}`);
  await page.locator('form[data-ww-form="ast-custody-checkin"]').getByRole('button', { name: 'Check in', exact: true }).click();
  await expect(page.getByRole('status').filter({ hasText: /checked in/ })).toBeVisible();

  await page.goto(assetUrl);
  await expect(page.getByTestId('status')).toHaveText('Out of service');
  await expect(page.getByTestId('oos-banner')).toContainText('Out of service');
  await expect(page.getByText(/Checked out to/)).toHaveCount(0);
  const back = await (await page.request.get(`/api/v1/assets/${assetId}/custody`)).json();
  expect(back.current).toBeNull();
  expect(back.history?.[0]?.conditionIn).toBe('damaged');
  expect(back.history?.[0]?.outOfServiceSet).toBe(true);

  // ---- 4. cleanup: back to In service ----
  await page.getByRole('button', { name: 'Change status' }).click();
  await page.getByRole('dialog').getByLabel(/^New status/).selectOption({ label: 'In service' });
  await confirmInDialog(page, 'Change status');
  await expect(page.getByTestId('status')).toHaveText('In service');
});

test('AST-30 negative: a due-back date in the past is refused at the field and no record is created', async ({ page }) => {
  await signIn(page, 'acme', 'admin@acme.test', NAME);
  const cls = `E2E Meters ${stamp}`;
  const name = `E2E multimeter ${stamp}`;
  await addPortableClass(page, cls);
  const { url: assetUrl, shortCode } = await addAsset(page, cls, name, `E2E-MM-${stamp}`.toUpperCase());
  const assetId = assetUrl.split('/').pop()!;

  await page.goto(`/assets/custody/check-out?code=${encodeURIComponent(shortCode)}`);
  const form = page.locator('form[data-ww-form="ast-custody-checkout"]');
  await expect(form).toBeVisible();
  const due = form.getByLabel(/^Due back/);
  const type = await due.getAttribute('type');
  await due.fill(type === 'datetime-local' ? '2020-01-01T09:00' : '2020-01-01');
  await form.getByRole('button', { name: 'Check out', exact: true }).click();
  await expect(page.getByRole('alert').first()).toBeVisible();
  await expect(page.getByText(/Due back must be/).first()).toBeVisible();
  await expect(due).toHaveAttribute('aria-invalid', 'true');

  // out of band: nothing was checked out
  const view = await (await page.request.get(`/api/v1/assets/${assetId}/custody`)).json();
  expect(view.current).toBeNull();
  expect(view.history ?? []).toHaveLength(0);
});
