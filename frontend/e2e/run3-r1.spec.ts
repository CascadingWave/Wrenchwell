import { Locator, Page, expect, test } from '@playwright/test';
import { signIn } from './support';

// Run 3 round R1a on the live stack (scripts/dev/stack.ps1), signed in as the seeded acme administrator (Avery Admin).
// Work order core: WOM-02, WOM-03, WOM-04, WOM-05, WOM-08, WOM-41, WOM-42 (R1a contract section 6, E2E line).
//   1. chained happy path (RV watch-run): create a work order through the Add work order form (create through the UI, not
//      seed) -> the number is shown -> Approve -> Schedule -> Put on hold with a reason -> Release returns to Scheduled; each
//      step asserted as visible text and against the API (out-of-band GET);
//   2. illegal statuses are not offered (no Start/Complete on a Draft; no Close on In progress);
//   3. a safety-critical type gives the safety flag banner on the detail;
//   4. the work order type list shows the seeded types with their closeout levels;
//   5. hiding a needed status (Draft) is blocked with the reason stated;
//   @phone: 320 px detail has large (>= 44 px) start/hold/complete buttons, the tracker wraps, no sideways scroll.
// Negative (second category, excluded from the RV watch-run): the add form without a title is refused at the field and no
// record is created (out-of-band GET /api/v1/work-orders?q=).
// Labels and texts from design/ui-spec/scr-wom-list.html, scr-wom-add.html, scr-wom-detail.html, scr-wom-type-list.html,
// scr-wom-status-reasons.html. Where the mockups name values the spec replaced (closeout levels "Quick/Standard/Signed",
// priority "Normal", button "Resume work order"), the selectors accept the spec words too (spec wins; QA assumption).

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);
const NAME = 'Avery Admin';
const LOCATION = 'North Plant / Building A / Floor 1 / Pump room';
const sidebar = (page: Page) => page.getByRole('navigation', { name: 'Main navigation' });

/** Selects the first option whose text matches (labels in the mockups and the seeds differ in places). */
async function selectByText(select: Locator, text: RegExp): Promise<string> {
  const option = select.locator('option').filter({ hasText: text }).first();
  const label = ((await option.textContent()) ?? '').trim();
  expect(label, `an option matching ${text}`).not.toBe('');
  await select.selectOption({ label });
  return label;
}

/** Creates a work order through scr-wom-add (Save as Draft) and returns its id and number from the detail page. */
async function addWorkOrder(page: Page, title: string, type: RegExp): Promise<{ id: string; number: string }> {
  await page.goto('/work-orders/new');
  await expect(page.getByRole('heading', { name: 'Add work order', level: 1 })).toBeVisible();
  const form = page.locator('form[data-ww-form="wom-add"]');
  await form.getByLabel(/^Title/).fill(title);
  await selectByText(form.getByLabel(/^Type/), type);
  await selectByText(form.getByLabel(/^Priority/), /Routine|Normal/);
  await selectByText(form.getByLabel(/^Location/), new RegExp(LOCATION.replace(/[/]/g, '\\/')));
  await form.getByRole('radio', { name: 'Unplanned work' }).check(); // R7a F128/F133 (disclosed QA edit): planned or unplanned is required, no default (scr-wom-add a-plan2)
  await form.getByRole('button', { name: 'Save as Draft' }).click();
  const heading = page.getByRole('heading', { level: 1, name: new RegExp(`^WO-\\d{6} ${title}$`) });
  await expect(heading).toBeVisible();
  const number = ((await heading.textContent()) ?? '').trim().split(' ')[0];
  expect(number).toMatch(/^WO-\d{6}$/);
  const id = new URL(page.url()).pathname.split('/').pop()!;
  return { id, number };
}

async function apiView(page: Page, id: string): Promise<{ status: string; priorStatus?: string; safetyFlag: boolean; number: string }> {
  const res = await page.request.get(`/api/v1/work-orders/${id}`);
  expect(res.status()).toBe(200);
  return res.json();
}

/** Clicks a transition button; when a dialog opens (reason, scheduled start), fills it and confirms. */
async function takeTransition(page: Page, button: RegExp, fill?: (dialog: Locator) => Promise<void>): Promise<void> {
  // scoped to main: with the Admin menu group open, /hold/i also matches the menu star "Favorite: Legal holds" (disclosed test edit R1)
  await page.getByRole('main').getByRole('button', { name: button }).first().click();
  const dialog = page.getByRole('dialog');
  if (await dialog.isVisible().catch(() => false)) {
    if (fill) await fill(dialog);
    await dialog.getByRole('button', { name: /^(Save|Confirm|Put on hold|Hold|Schedule|Cancel work order|OK)$/ }).last().click();
    await expect(dialog).toBeHidden();
  }
}

const statusHeading = (page: Page, label: string) => page.getByRole('heading', { name: new RegExp(`^Status: ${label}`) });

test('WOM-02/04/05 happy path: create through the form, number shown, approve, schedule, hold with a reason, release returns to Scheduled', async ({ page }) => {
  await signIn(page, 'acme', 'admin@acme.test', NAME);

  // ---- 1. the list and the add form (create through the UI) ----
  // the menu remembers collapsed groups (menu.groups preference): open the Work orders group when an earlier spec closed it
  // (Developer, disclosed test edit R1: order dependency seen when this spec ran after other specs)
  const group = sidebar(page).getByRole('button', { name: /Work orders/ }).first();
  if ((await group.getAttribute('aria-expanded')) === 'false') await group.click();
  await sidebar(page).getByRole('link', { name: 'Work orders', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Work orders', level: 1 })).toBeVisible();
  const title = `E2E replace seal ${stamp}`;
  const { id, number } = await addWorkOrder(page, title, /Corrective/);
  await expect(statusHeading(page, 'Draft')).toBeVisible();
  expect((await apiView(page, id)).number).toBe(number);

  // the list finds it by number (API truth -> screen visible)
  await page.goto('/work-orders');
  await page.getByLabel(/^Search/).fill(number);
  await page.getByRole('button', { name: 'Apply filters' }).click();
  await expect(page.getByRole('link', { name: number })).toBeVisible();
  await expect(page.getByRole('row').filter({ hasText: number })).toContainText(title);
  await page.getByRole('link', { name: number }).click();

  // ---- 2. approve and schedule ----
  await takeTransition(page, /^Approve/);
  await expect(statusHeading(page, 'Approved')).toBeVisible();
  await takeTransition(page, /^Schedule/, async (dialog) => {
    const start = dialog.getByLabel(/^Scheduled start/);
    const tomorrow = new Date(Date.now() + 24 * 3600 * 1000);
    const local = `${tomorrow.getFullYear()}-${String(tomorrow.getMonth() + 1).padStart(2, '0')}-${String(tomorrow.getDate()).padStart(2, '0')}T08:00`;
    await start.fill((await start.getAttribute('type')) === 'date' ? local.slice(0, 10) : local);
  });
  await expect(statusHeading(page, 'Scheduled')).toBeVisible();
  expect((await apiView(page, id)).status).toBe('scheduled');

  // ---- 3. hold with a reason from the list, then release ----
  await takeTransition(page, /hold/i, async (dialog) => {
    await selectByText(dialog.getByLabel(/^Reason/), /parts/i);
  });
  await expect(statusHeading(page, 'On hold')).toBeVisible();
  await expect(page.getByText(/parts/i).first()).toBeVisible();
  const held = await apiView(page, id);
  expect(held.status).toBe('on_hold');
  expect(held.priorStatus).toBe('scheduled');

  await takeTransition(page, /^(Release|Resume)/);
  await expect(statusHeading(page, 'Scheduled')).toBeVisible();
  expect((await apiView(page, id)).status).toBe('scheduled');

  // the History tab names the steps
  await page.getByRole('tab', { name: 'History' }).or(page.getByRole('link', { name: 'History', exact: true })).first().click();
  await expect(page.getByText(/Released|released/).first()).toBeVisible();
  await expect(page.getByText(/Held|held|On hold/).first()).toBeVisible();
});

test('WOM-04: illegal statuses are not offered (Draft has no Start or Complete; In progress has no Close)', async ({ page }) => {
  await signIn(page, 'acme', 'admin@acme.test', NAME);
  const { id } = await addWorkOrder(page, `E2E illegal ${stamp}`, /Routine PM|Planned maintenance/);
  await expect(statusHeading(page, 'Draft')).toBeVisible();
  // Run 13 R5 FX13-5: the transition is "Start work" by exact name ("Start timed entries", Run 9 R6, is another control and is never matched)
  await expect(page.getByRole('button', { name: 'Start work', exact: true })).toHaveCount(0);
  await expect(page.getByRole('button', { name: /^Complete/ })).toHaveCount(0);
  await expect(page.getByRole('button', { name: /^Approve/ })).toBeVisible();

  await takeTransition(page, /^Approve/);
  await takeTransition(page, /^Start work$/); // Run 13 R5 FX13-5: exact name, never "Start timed entries"
  await expect(statusHeading(page, 'In progress')).toBeVisible();
  await expect(page.getByRole('button', { name: /^Close/ })).toHaveCount(0);
  await expect(page.getByRole('button', { name: /^Complete/ })).toBeVisible();
  expect((await apiView(page, id)).status).toBe('in_progress');
});

test('WOM-08: a safety-critical type flags the order and the detail shows the safety flag banner', async ({ page }) => {
  await signIn(page, 'acme', 'admin@acme.test', NAME);
  const { id } = await addWorkOrder(page, `E2E guard missing ${stamp}`, /Safety/i);
  await expect(page.getByText(/Safety flag/).first()).toBeVisible();
  expect((await apiView(page, id)).safetyFlag).toBe(true);
});

test('WOM-03: the work order type list shows the seeded types with their closeout levels', async ({ page }) => {
  await signIn(page, 'acme', 'admin@acme.test', NAME);
  await page.goto('/admin/work-order-types');
  await expect(page.getByRole('heading', { name: 'Work order types', level: 1 })).toBeVisible();
  const types = (await (await page.request.get('/api/v1/work-orders/settings/types')).json()) as { label: string; code: string; closeoutLevel: string }[];
  expect(types.length).toBeGreaterThanOrEqual(5);
  const corrective = types.find((t) => t.code === 'corrective')!;
  // Developer fix (Run 13 R5 live run, FX13-5 sibling): Run 13 R3 (FLT-19) adds a required closeout field row naming the type ('Nature Corrective At
  // closeout'), so the type row is the row whose name starts with the label
  const row = page.getByRole('row', { name: new RegExp(`^${corrective.label} `) });
  await expect(row).toBeVisible();
  await expect(row).toContainText(/breakdown/i);
});

test('WOM-04-AC4: hiding a needed status (Draft) is blocked with the reason stated', async ({ page }) => {
  await signIn(page, 'acme', 'admin@acme.test', NAME);
  await page.goto('/admin/work-order-reasons');
  await expect(page.getByRole('heading', { name: 'Hold, cancel and decline reasons', level: 1 })).toBeVisible();
  await page.getByRole('tab', { name: 'Statuses' }).or(page.getByRole('link', { name: 'Statuses', exact: true })).first().click();
  const row = page.getByRole('row').filter({ hasText: /^\s*Draft/ });
  await expect(row).toBeVisible();
  const hide = row.getByRole('checkbox', { name: /Hid/ }).or(row.getByRole('button', { name: /Hide/ }));
  await hide.first().click();
  const save = page.getByRole('button', { name: 'Save' });
  if (await save.isVisible().catch(() => false)) await save.click();
  await expect(page.getByRole('alert').or(page.getByRole('status')).filter({ hasText: /needed|cannot be hidden|always/i }).first()).toBeVisible();
  const statuses = (await (await page.request.get('/api/v1/work-orders/settings/statuses')).json()) as { status: string; hidden: boolean }[];
  expect(statuses.find((s) => s.status === 'draft')!.hidden).toBe(false);
});

test('WOM-02-AC3 negative: the add form without a title is refused at the field and nothing is created', async ({ page }) => {
  await signIn(page, 'acme', 'admin@acme.test', NAME);
  const drafts = async () => ((await (await page.request.get('/api/v1/work-orders?status=draft&pageSize=1')).json()) as { total: number }).total;
  const before = await drafts();
  await page.goto('/work-orders/new');
  const form = page.locator('form[data-ww-form="wom-add"]');
  const description = `E2E no title ${stamp}`;
  await form.getByLabel(/^Description/).fill(description);
  await selectByText(form.getByLabel(/^Type/), /Corrective/);
  await selectByText(form.getByLabel(/^Priority/), /Routine|Normal/);
  await selectByText(form.getByLabel(/^Location/), new RegExp(LOCATION.replace(/[/]/g, '\\/')));
  await form.getByRole('button', { name: 'Save as Draft' }).click();
  await expect(page.getByText('Enter a title.')).toBeVisible();
  await expect(page.getByRole('heading', { name: 'Add work order', level: 1 })).toBeVisible();
  await expect(form.getByLabel(/^Description/)).toHaveValue(description); // entries are kept
  expect(await drafts()).toBe(before); // out-of-band: no draft was created
});

test('@phone WOM-04-AC6 / WOM-02-AC5: at 320 px the detail shows large start, hold and complete buttons, the tracker wraps and nothing scrolls sideways', async ({ page }) => {
  await signIn(page, 'acme', 'admin@acme.test', NAME);
  const { id, number } = await addWorkOrder(page, `E2E phone ${stamp}`, /Routine PM|Planned maintenance/);
  await takeTransition(page, /^Approve/);
  await expect(statusHeading(page, 'Approved')).toBeVisible();

  await page.setViewportSize({ width: 320, height: 640 });
  await page.goto(`/work-orders/${id}`);
  await expect(page.getByRole('heading', { level: 1, name: new RegExp(`^${number}`) })).toBeVisible();
  const big = async (name: RegExp) => {
    const b = page.getByRole('button', { name }).first();
    await expect(b).toBeVisible();
    const box = await b.boundingBox();
    expect(box!.height).toBeGreaterThanOrEqual(44);
  };
  await big(/^Start work$/); // Run 13 R5 FX13-5: exact name
  await big(/hold/i);
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(320);
  const tracker = page.locator('ww-status-tracker');
  await expect(tracker).toBeVisible();
  const tbox = await tracker.boundingBox();
  expect(tbox!.x + tbox!.width).toBeLessThanOrEqual(320);

  await page.getByRole('button', { name: 'Start work', exact: true }).click(); // Run 13 R5 FX13-5: exact name, one control
  await expect(statusHeading(page, 'In progress')).toBeVisible();
  await big(/^Complete/);
  await big(/hold/i);
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(320);
  expect((await apiView(page, id)).status).toBe('in_progress');
});
