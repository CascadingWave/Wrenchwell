import { Locator, Page, expect, test } from '@playwright/test';
import { signIn } from './support';

// Run 3 round R1b on the live stack (scripts/dev/stack.ps1), signed in as the seeded acme administrator (Avery Admin).
// Items: WOM-06 (priority list, response clock), MOB-02 (phone/tablet layout, unsupported-browser notice, typed asset code),
// MOB-08 (retry after a lost response). R1b contract sections 1, 2, 4 and 8 (E2E line).
//   1. chained happy path (RV watch-run): open Work order priorities from the menu -> edit Urgent's response target through the
//      dialog (Cancel first: the typed value is discarded) -> saved value shown in the row and served by the API -> create an
//      Emergency work order through the Add form -> the detail header shows the priority and the remaining time, matching the
//      API clock (running);
//   2. MOB-02-AC4: with no camera API the asset picker offers typed code entry, which finds the asset;
//   3. MOB-02-AC5: at 768 px the list keeps the status and the primary action legible (not truncated);
//   @phone (320 px): WOM-06-AC5 detail shows priority and remaining time in the first screen without sideways scroll; MOB-02-AC2
//   list at 320 px has no sideways scroll; MOB-08-AC5 a create whose response is lost after the server committed: Retry shows one
//   record and the form text was kept.
// Negative (second category, excluded from the RV watch-run): a zero response target is refused in the dialog and nothing is
// saved (out-of-band GET); MOB-02-AC3 a browser missing the required features gets the plain notice and makes no data request.
// Labels from design/ui-spec/scr-wom-priority-list.html (h1 "Priorities", "Edit", dialog "Edit priority: <name>", "Respond within",
// Cancel/Save) and scr-wom-add.html ("Scan a label"); the typed-entry label reuses the label scanner's "Enter code by typing".
// The mockup counts targets in hours while the API counts minutes (contract 1): the dialog test reads the field's label and
// converts (hours x 60) when the label says hours. Self-isolating: the Urgent target is restored through the API at the end.

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);
const NAME = 'Avery Admin';
const LOCATION = 'North Plant / Building A / Floor 1 / Pump room';
const sidebar = (page: Page) => page.getByRole('navigation', { name: 'Main navigation' });
const REMAINING = /(\d+ h )?\d+ min left|\d+ h left/;

type Priority = { valueId: string; code: string; label: string; active: boolean; rank: number; emergency: boolean; responseTargetMinutes: number | null; clockBasis: string; breachAction: string; rowVersion: number };
type Clock = { state: string; startedAt: string | null; targetMinutes: number | null; remainingMinutes: number | null; basis: string };

async function priorities(page: Page): Promise<Priority[]> {
  const res = await page.request.get('/api/v1/work-orders/settings/priorities');
  expect(res.status()).toBe(200);
  return res.json();
}

async function restorePriority(page: Page, code: string, minutes: number | null): Promise<void> {
  const p = (await priorities(page)).find((x) => x.code === code)!;
  if (p.responseTargetMinutes === minutes) return;
  const xsrf = (await page.context().cookies()).find((c) => c.name === 'XSRF-TOKEN')?.value ?? '';
  const res = await page.request.put(`/api/v1/work-orders/settings/priorities/${p.valueId}`, {
    data: { ...p, responseTargetMinutes: minutes },
    headers: { 'X-XSRF-TOKEN': xsrf },
  });
  expect(res.status(), await res.text()).toBe(200);
}

async function selectByText(select: Locator, text: RegExp): Promise<string> {
  const option = select.locator('option').filter({ hasText: text }).first();
  const label = ((await option.textContent()) ?? '').trim();
  expect(label, `an option matching ${text}`).not.toBe('');
  await select.selectOption({ label });
  return label;
}

async function fillAddForm(page: Page, title: string, priority: RegExp): Promise<Locator> {
  await page.goto('/work-orders/new');
  await expect(page.getByRole('heading', { name: 'Add work order', level: 1 })).toBeVisible();
  const form = page.locator('form[data-ww-form="wom-add"]');
  await form.getByLabel(/^Title/).fill(title);
  await selectByText(form.getByLabel(/^Type/), /Corrective/);
  await selectByText(form.getByLabel(/^Priority/), priority);
  await selectByText(form.getByLabel(/^Location/), new RegExp(LOCATION.replace(/[/]/g, '\\/')));
  await form.getByRole('radio', { name: 'Unplanned work' }).check(); // R7a F128/F133 (disclosed QA edit): planned or unplanned is required, no default (scr-wom-add a-plan2)
  return form;
}

/** Creates a work order through scr-wom-add (Save as Draft) and returns its id and number from the detail page. */
async function addWorkOrder(page: Page, title: string, priority: RegExp): Promise<{ id: string; number: string }> {
  const form = await fillAddForm(page, title, priority);
  await form.getByRole('button', { name: 'Save as Draft' }).click();
  const heading = page.getByRole('heading', { level: 1, name: new RegExp(`^WO-\\d{6} ${title}$`) });
  await expect(heading).toBeVisible();
  const number = ((await heading.textContent()) ?? '').trim().split(' ')[0];
  const id = new URL(page.url()).pathname.split('/').pop()!;
  return { id, number };
}

async function apiClock(page: Page, id: string): Promise<{ clock: Clock; priorityLabel: string }> {
  const res = await page.request.get(`/api/v1/work-orders/${id}`);
  expect(res.status()).toBe(200);
  return res.json();
}

/** Minutes shown in a "1 h 12 min left" / "45 min left" / "2 h left" text. */
function shownMinutes(text: string): number {
  const m = /(?:(\d+) h)?\s*(?:(\d+) min)?\s*left/.exec(text);
  expect(m, `a remaining-time text in "${text}"`).not.toBeNull();
  return Number(m![1] ?? 0) * 60 + Number(m![2] ?? 0);
}

async function noSidewaysScroll(page: Page, width: number): Promise<void> {
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(width);
}

async function notTruncated(locator: Locator, what: string): Promise<void> {
  await expect(locator, what).toBeVisible();
  const clipped = await locator.evaluate((el) => el.scrollWidth > el.clientWidth + 1);
  expect(clipped, `${what} is not truncated`).toBe(false);
}

test('WOM-06 happy path: edit Urgent in the priority list (Cancel discards), the saved target is shown and served; an Emergency order shows its priority and remaining time', async ({ page }) => {
  await signIn(page, 'acme', 'admin@acme.test', NAME);
  const urgent = (await priorities(page)).find((p) => p.code === 'urgent')!;
  try {
    // ---- 1. the list from the admin menu ----
    await sidebar(page).getByRole('link', { name: 'Work order priorities' }).click();
    await expect(page).toHaveURL(/\/admin\/work-order-priorities$/);
    await expect(page.getByRole('heading', { name: 'Priorities', level: 1 })).toBeVisible();
    for (const p of await priorities(page)) await expect(page.getByRole('row').filter({ hasText: p.label })).toBeVisible();

    // ---- 2. Cancel discards the typed value ----
    const row = page.getByRole('row').filter({ hasText: urgent.label });
    await row.getByRole('button', { name: /^Edit/ }).click();
    let dialog = page.getByRole('dialog');
    await expect(dialog.getByRole('heading', { name: new RegExp(`Edit priority: ${urgent.label}`) })).toBeVisible();
    let target = dialog.getByLabel(/Respond within|Response target/);
    const inHours = /hour/i.test((await dialog.getByText(/Respond within|Response target/).first().textContent()) ?? '');
    const shownBefore = await target.inputValue();
    await target.fill('999');
    await dialog.getByRole('button', { name: 'Cancel' }).click();
    await expect(dialog).toBeHidden();
    await row.getByRole('button', { name: /^Edit/ }).click();
    dialog = page.getByRole('dialog');
    target = dialog.getByLabel(/Respond within|Response target/);
    await expect(target).toHaveValue(shownBefore);

    // ---- 3. Save a new target ----
    const typed = inHours ? '5' : '300';
    await target.fill(typed);
    await dialog.getByRole('button', { name: 'Save' }).click();
    await expect(dialog).toBeHidden();
    await expect(page.getByRole('row').filter({ hasText: urgent.label })).toContainText(typed);
    expect((await priorities(page)).find((p) => p.code === 'urgent')!.responseTargetMinutes).toBe(300);

    // ---- 4. an Emergency order created through the form shows priority and remaining time (API truth -> screen) ----
    const { id } = await addWorkOrder(page, `E2E clock ${stamp}`, /Emergency/);
    const { clock, priorityLabel } = await apiClock(page, id);
    expect(clock.state).toBe('running');
    expect(clock.targetMinutes).toBe(60);
    const header = page.locator('main');
    await expect(header.getByText(priorityLabel, { exact: false }).first()).toBeVisible();
    const remaining = header.getByText(REMAINING).first();
    await expect(remaining).toBeVisible();
    const minutes = shownMinutes((await remaining.textContent()) ?? '');
    expect(Math.abs(minutes - (clock.remainingMinutes ?? -100))).toBeLessThanOrEqual(2);
  } finally {
    await restorePriority(page, 'urgent', urgent.responseTargetMinutes);
  }
});

test('WOM-06 negative: a zero response target is refused in the dialog and nothing is saved', async ({ page }) => {
  await signIn(page, 'acme', 'admin@acme.test', NAME);
  const before = (await priorities(page)).find((p) => p.code === 'routine')!;
  await page.goto('/admin/work-order-priorities');
  const row = page.getByRole('row').filter({ hasText: before.label });
  await row.getByRole('button', { name: /^Edit/ }).click();
  const dialog = page.getByRole('dialog');
  await dialog.getByLabel(/Respond within|Response target/).fill('0');
  await dialog.getByRole('button', { name: 'Save' }).click();
  await expect(dialog).toBeVisible(); // stays open with the error
  await expect(dialog.getByText(/Enter 1 or more|above 0|at least 1|whole number/i).first()).toBeVisible();
  const after = (await priorities(page)).find((p) => p.code === 'routine')!;
  expect(after.responseTargetMinutes).toBe(before.responseTargetMinutes);
  expect(after.rowVersion).toBe(before.rowVersion);
});

test('MOB-02-AC4: with no camera support the asset picker offers typed code entry, and the typed code finds the asset', async ({ page }) => {
  await page.addInitScript(() => {
    delete (window as unknown as { BarcodeDetector?: unknown }).BarcodeDetector;
    Object.defineProperty(navigator, 'mediaDevices', { value: undefined, configurable: true });
  });
  await signIn(page, 'acme', 'admin@acme.test', NAME);
  const assets = (await (await page.request.get('/api/v1/assets?pageSize=5')).json()) as { items: { shortCode: string; name: string }[] };
  const asset = assets.items[0];
  expect(asset, 'a seeded acme asset').toBeTruthy();

  await page.goto('/work-orders/new');
  const form = page.locator('form[data-ww-form="wom-add"]');
  await form.getByRole('button', { name: /Scan a label/ }).click();
  const typed = page.getByLabel(/Enter code by typing|asset code/i);
  await expect(typed).toBeVisible();
  await typed.fill(asset.shortCode);
  await typed.press('Enter');
  await expect(form.getByText(asset.name).first()).toBeVisible();
});

test('MOB-02-AC5: at 768 px the work order list keeps the status and the primary action legible', async ({ page }) => {
  await signIn(page, 'acme', 'admin@acme.test', NAME);
  const { number } = await addWorkOrder(page, `E2E tablet ${stamp}`, /Routine|Normal/);
  await page.setViewportSize({ width: 768, height: 1024 });
  await page.goto('/work-orders');
  await expect(page.getByRole('heading', { name: 'Work orders', level: 1 })).toBeVisible();
  await page.getByLabel(/^Search/).fill(number);
  await page.getByRole('button', { name: 'Apply filters' }).click();
  const row = page.getByRole('row').filter({ hasText: number });
  await expect(row).toBeVisible();
  await notTruncated(row.getByText('Draft', { exact: true }).first(), 'status Draft');
  await notTruncated(page.getByRole('link', { name: /Add work order/ }).or(page.getByRole('button', { name: /Add work order/ })).first(), 'the primary action');
  await notTruncated(row.getByRole('link', { name: number }), 'the number link');
  await noSidewaysScroll(page, 768);
});

test('MOB-02-AC3 negative: a browser missing the required features gets a plain notice with the minimum versions and makes no data request', async ({ page }) => {
  const apiCalls: string[] = [];
  page.on('request', (r) => {
    if (new URL(r.url()).pathname.startsWith('/api/')) apiCalls.push(r.url());
  });
  await page.addInitScript(() => {
    delete (window as unknown as { structuredClone?: unknown }).structuredClone;
    if (window.CSS) window.CSS.supports = () => false;
  });
  await page.goto('/sign-in?org=acme');
  await expect(page.getByText(/not supported|update your browser|minimum/i).first()).toBeVisible();
  await expect(page.getByText(/(Chrome|Safari|Firefox|Edge)[^\n]{0,40}\d+/).first()).toBeVisible();
  await page.waitForTimeout(1500);
  await expect(page.getByRole('button', { name: 'Sign in', exact: true })).toHaveCount(0);
  expect(apiCalls, 'no data request from an unsupported browser').toEqual([]);
});

test('@phone WOM-06-AC5 / MOB-02-AC2: at 320 px an order with a running clock shows priority and remaining time in the first screen; detail and list never scroll sideways', async ({ page }) => {
  await signIn(page, 'acme', 'admin@acme.test', NAME);
  const { id, number } = await addWorkOrder(page, `E2E phone clock ${stamp}`, /Emergency/);
  const { clock, priorityLabel } = await apiClock(page, id);
  expect(clock.state).toBe('running');

  await page.setViewportSize({ width: 320, height: 640 });
  await page.goto(`/work-orders/${id}`);
  await expect(page.getByRole('heading', { level: 1, name: new RegExp(`^${number}`) })).toBeVisible();
  for (const el of [page.locator('main').getByText(priorityLabel).first(), page.locator('main').getByText(REMAINING).first()]) {
    await expect(el).toBeVisible();
    const box = (await el.boundingBox())!;
    expect(box.y + box.height, 'inside the first screen').toBeLessThanOrEqual(640);
    expect(box.x + box.width).toBeLessThanOrEqual(320);
  }
  await noSidewaysScroll(page, 320);

  await page.goto('/work-orders');
  await expect(page.getByRole('heading', { name: 'Work orders', level: 1 })).toBeVisible();
  await noSidewaysScroll(page, 320);
});

test('@phone MOB-08-AC5: the response is lost after the server committed; Retry shows one record and the form text is kept', async ({ page }) => {
  await signIn(page, 'acme', 'admin@acme.test', NAME);
  await page.setViewportSize({ width: 320, height: 640 });
  const title = `E2E retry ${stamp}`;
  let posts = 0;
  await page.route('**/api/v1/work-orders', async (route) => {
    if (route.request().method() !== 'POST') return route.continue();
    posts++;
    if (posts === 1) {
      await route.fetch(); // the server commits the create ...
      return route.abort('timedout'); // ... and the browser never sees the answer
    }
    return route.continue();
  });

  const form = await fillAddForm(page, title, /Routine|Normal/);
  await form.getByRole('button', { name: 'Save as Draft' }).click();
  const retry = page.getByRole('button', { name: /^Retry/ });
  await expect(retry).toBeVisible();
  await expect(form.getByLabel(/^Title/)).toHaveValue(title); // the entry is kept
  await expect(page.getByRole('status').filter({ hasText: /saved|created/i }).filter({ hasNotText: /not saved|failed/i })).toHaveCount(0); // never a success message on failure

  await retry.click();
  await expect(page.getByRole('heading', { level: 1, name: new RegExp(`^WO-\\d{6} ${title}$`) })).toBeVisible();
  expect(posts).toBe(2);
  const list = (await (await page.request.get(`/api/v1/work-orders?q=${encodeURIComponent(title)}`)).json()) as { total: number };
  expect(list.total, 'one record, not two').toBe(1);
});
