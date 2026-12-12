import { Browser, BrowserContext, Locator, Page, expect, test } from '@playwright/test';
import { signIn } from './support';
import { apiJson } from './support-r2a';
import { fitsWidth, items, selectByText } from './support-r2b';
import { TEMPLATES, WO_TEMPLATES, barUnit, completedInspection, steps } from './support-r4a';

// Run 3 round R4a on the live stack (scripts/dev/stack.ps1), seeded organization acme: Avery Admin (publishes: checklists.approve),
// Pat Planner (builds templates and orders: checklists.create/edit, no publish - spec 12). WOM-13 templates and steps, WOM-01
// "Start from template", WOM-48 inspection record. The execute and my-work screens are R4b: completion is API-driven here.
//   1. chained happy path (RV watch-run): Pat builds a checklist (check, number in bar 0-10, photo) on scr-chk-template-editor and
//      saves the draft -> Avery publishes it -> Avery makes a work order template carrying it on the Work order templates tab ->
//      Pat starts a work order from that template on scr-wom-add (title prefilled), saves -> the detail's Steps section shows the
//      three steps and "0 of 3 done".
//   2. an inspection on CWP-01 completed through the API -> scr-chk-inspection-record shows the date, inspector, equipment
//      identifier at the time, result and the reading as typed with its unit; no edit control.
//   @phone (320 px): the inspection record read view, no sideways scroll.
// Negative (second category, excluded from the RV watch-run): Publish with a number step that has no unit is refused naming the
// step and the version stays a draft; a work order template without a name is refused at the field and not created.
// Selectors: design/ui-spec/scr-chk-template-list.html ("Checklist templates", "Add template"), scr-chk-template-editor.html
// ("Name", "Add step", "Step text", "Type" with "Pass / fail" / "Number" / "Photo", "Required to complete the checklist",
// "Save step", "Save draft", "Publish version", dialog "Publish", "is published and locked"), scr-chk-inspection-record.html
// ("Inspection record", "Equipment", "Inspector", "Readings"), scr-wom-add.html ("Create from" with "Template"), scr-wom-detail.html
// (Steps section); form key chk-template (contract). QA assumptions on markup the mockups do not draw: a number step's side form
// has "Unit", "Minimum" and "Maximum"; the template's "Applies to" is optional (no attachment is made here so no other spec's orders
// gain steps); after "Create from: Template" a "Template" select appears; the work order template form has "Name", "Title", "Type",
// "Priority", "Checklist" and "Save"; progress reads "n of m done".

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);
const ADMIN = { email: 'admin@acme.test', name: 'Avery Admin' };
const PLANNER = { email: 'planner@acme.test', name: 'Pat Planner' };
const LOCATION = /North Plant \/ Building A \/ Floor 1 \/ Pump room/;
const CHECKLIST = `E2E R4a pump weekly check ${stamp}`;
const WOT = `E2E R4a monthly pump PM ${stamp}`;
const WOT_TITLE = `Monthly pump PM ${stamp}`;
const STEPS = ['Coupling guard in place', 'Discharge pressure', 'Photo of nameplate'];

const main = (page: Page) => page.getByRole('main');

async function as(browser: Browser, who: { email: string; name: string }, width?: number): Promise<{ ctx: BrowserContext; page: Page }> {
  const ctx = await browser.newContext({ baseURL: test.info().project.use.baseURL, ...(width ? { viewport: { width, height: 760 } } : {}) });
  const page = await ctx.newPage();
  await signIn(page, 'acme', who.email, who.name);
  return { ctx, page };
}

type TemplateRow = { id: string; name: string; kind: string; status: string };

async function templateByName(page: Page, name: string): Promise<TemplateRow | undefined> {
  const res = await apiJson<unknown>(page, 'GET', `${TEMPLATES}?pageSize=200`);
  expect(res.status).toBe(200);
  return items<TemplateRow>(res.body).find((t) => t.name === name);
}

async function versions(page: Page, id: string): Promise<{ id: string; versionNo: number; state: string }[]> {
  const res = await apiJson<{ versions: { id: string; versionNo: number; state: string }[] }>(page, 'GET', `${TEMPLATES}/${id}`);
  expect(res.status, JSON.stringify(res.body)).toBe(200);
  return res.body.versions;
}

/** Adds one step through the editor's step side form ("Add step" ... "Save step"). */
async function addStep(page: Page, label: string, type: RegExp, extra?: (form: Locator) => Promise<void>): Promise<void> {
  await main(page).getByRole('button', { name: 'Add step' }).click();
  const form = page.getByRole('dialog').or(main(page).locator('form').filter({ has: page.getByLabel(/^Step text/) })).last();
  await form.getByLabel(/^Step text/).fill(label);
  await selectByText(form.getByLabel(/^Type/), type);
  if (extra) await extra(form);
  const required = form.getByRole('checkbox', { name: /Required to complete/ });
  if ((await required.count()) > 0) await required.check();
  await form.getByRole('button', { name: 'Save step' }).click();
  await expect(main(page).getByRole('cell', { name: label, exact: true }).or(main(page).getByText(label, { exact: true })).first()).toBeVisible();
}

/** Opens a new template on the list page and fills its name. */
async function newTemplate(page: Page, name: string): Promise<void> {
  await page.goto('/checklists/templates');
  await expect(page.getByRole('heading', { name: 'Checklist templates', level: 1 })).toBeVisible();
  await main(page).getByRole('button', { name: 'Add template' }).or(main(page).getByRole('link', { name: 'Add template' })).first().click();
  await main(page).getByLabel(/^Name/).first().fill(name);
}

async function publishInEditor(page: Page): Promise<void> {
  await main(page).getByRole('button', { name: 'Publish version' }).click();
  await page.getByRole('dialog').getByRole('button', { name: 'Publish', exact: true }).click();
}

// ================================================================================================ 1. chained happy path

test('WOM-13/WOM-01 chain: planner builds a checklist -> administrator publishes -> work order template -> order from the template shows the steps', async ({ page, browser }) => {
  test.setTimeout(300_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  await barUnit(page); // the 'bar' unit is test data, not a seed: make it exist on a fresh database (disclosed test edit R4a)
  const pat = await as(browser, PLANNER);
  try {
    const p = pat.page;

    // ---- 1. Pat builds the checklist on the editor and saves the draft ----
    await newTemplate(p, CHECKLIST);
    await addStep(p, STEPS[0], /Pass \/ fail/);
    await addStep(p, STEPS[1], /^Number/, async (form) => {
      await selectByText(form.getByLabel(/^Unit/), /^bar$/);
      await form.getByLabel(/^Minimum/).fill('0');
      await form.getByLabel(/^Maximum/).fill('10');
    });
    await addStep(p, STEPS[2], /^Photo/);
    await main(p).getByRole('button', { name: 'Save draft' }).click();
    await expect(p.getByText(/Draft v1 saved/)).toBeVisible();
    await expect(p).toHaveURL(/\/checklists\/templates\/[0-9a-f-]{36}$/);
    const made = await templateByName(page, CHECKLIST);
    expect(made, 'the template persisted').toBeTruthy();
    const [draft] = await versions(page, made!.id);
    expect(draft.state).toBe('draft');
    const saved = await apiJson<{ steps: { label: string; stepType: string }[] }>(page, 'GET', `${TEMPLATES}/${made!.id}/versions/${draft.id}`);
    expect(saved.body.steps.map((s) => s.label)).toEqual(STEPS);
    expect(saved.body.steps.map((s) => s.stepType)).toEqual(['check', 'number', 'photo']);

    // ---- 2. Avery (checklists.approve) publishes it; the version becomes read-only ----
    await page.goto(`/checklists/templates/${made!.id}`);
    await expect(page.getByRole('heading', { level: 1, name: new RegExp(CHECKLIST) })).toBeVisible();
    await publishInEditor(page);
    await expect(main(page).getByText(/is published and locked/)).toBeVisible();
    expect((await versions(page, made!.id)).find((v) => v.id === draft.id)!.state).toBe('published');

    // ---- 3. Avery makes a work order template carrying the checklist (Work order templates tab) ----
    await page.goto('/checklists/templates');
    await main(page).getByRole('tab', { name: 'Work order templates' }).click();
    await main(page).getByRole('button', { name: /New work order template/ }).click();
    const wot = page.getByRole('dialog').or(main(page).locator('form').filter({ has: page.getByLabel(/^Title/) })).last();
    await wot.getByLabel(/^Name/).fill(WOT);
    await wot.getByLabel(/^Title/).fill(WOT_TITLE);
    await selectByText(wot.getByLabel(/^Type/), /Routine PM/);
    await selectByText(wot.getByLabel(/^Priority/), /Routine|Normal/);
    await selectByText(wot.getByLabel(/^Checklist/), new RegExp(CHECKLIST));
    await wot.getByRole('button', { name: /^Save/ }).click();
    await expect(main(page).getByText(WOT, { exact: true })).toBeVisible();
    const wots = items<{ id: string; name: string; checklistTemplateId: string }>((await apiJson<unknown>(page, 'GET', WO_TEMPLATES)).body);
    expect(wots.find((w) => w.name === WOT)?.checklistTemplateId).toBe(made!.id);

    // ---- 4. Pat starts a work order from the template on scr-wom-add: the title is prefilled; the order is saved as a Draft ----
    await p.goto('/work-orders/new');
    await expect(p.getByRole('heading', { name: 'Add work order', level: 1 })).toBeVisible();
    const form = p.locator('form[data-ww-form="wom-add"]');
    await selectByText(form.getByLabel(/^Create from/), /^Template$/);
    await selectByText(form.getByLabel(/^Template/), new RegExp(WOT));
    await expect(form.getByLabel(/^Title/)).toHaveValue(WOT_TITLE);
    await selectByText(form.getByLabel(/^Location/), LOCATION);
    await form.getByRole('radio', { name: 'Unplanned work' }).check(); // R7a F128/F133 (disclosed QA edit): planned or unplanned is required, no default (scr-wom-add a-plan2)
    await form.getByRole('button', { name: 'Save as Draft' }).click();
    const heading = p.getByRole('heading', { level: 1, name: new RegExp(`^WO-\\d{6} ${WOT_TITLE}$`) });
    await expect(heading).toBeVisible();
    const woId = new URL(p.url()).pathname.split('/').pop()!;

    // ---- 5. the detail's Steps section lists the three steps (read-only) and the progress ----
    const stepsRegion = main(p).getByRole('region', { name: /^Steps$/ }).or(main(p).locator('section').filter({ has: p.getByRole('heading', { name: /^Steps$/ }) })).first();
    for (const label of STEPS) await expect(stepsRegion.getByText(label, { exact: true })).toBeVisible();
    await expect(stepsRegion.getByText(/0 of 3 done/)).toBeVisible();
    await expect(stepsRegion.getByRole('button', { name: /^(Pass|Fail)$/ })).toHaveCount(0); // read-only here; recording is scr-wom-execute (R4b)
    const api = await steps(page, woId);
    expect(api.all.map((s) => s.label)).toEqual(STEPS);
    expect(api.progress).toEqual({ done: 0, total: 3 });
    expect((await apiJson<{ source: string }>(page, 'GET', `/api/v1/work-orders/${woId}`)).body.source).toBe('template');
  } finally {
    await pat.ctx.close();
  }
});

// ================================================================================================ 2. inspection record

test('WOM-48: an inspection completed on CWP-01 renders as an inspection record with the reading as typed and no edit control', async ({ page }) => {
  test.setTimeout(180_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const done = await completedInspection(page, stamp);
  const rec = await apiJson<{ inspectorName: string; equipmentIdentifier: string; result: string }>(page, 'GET',
    `/api/v1/work-orders/${done.workOrderId}/inspection-records/${done.recordId}`);
  expect(rec.status).toBe(200);

  await page.goto(`/work-orders/${done.workOrderId}/inspection/${done.recordId}`);
  await expect(page.getByRole('heading', { name: 'Inspection record', level: 1 })).toBeVisible();
  await expect(main(page).getByText(rec.body.equipmentIdentifier).first()).toBeVisible();
  expect(rec.body.equipmentIdentifier).toBe(done.tag);
  await expect(main(page).getByText(rec.body.inspectorName).first()).toBeVisible();
  const readings = main(page).getByRole('table', { name: /Readings/ });
  const row = readings.getByRole('row').filter({ hasText: 'Discharge pressure' });
  await expect(row).toContainText('7.125');
  await expect(row).toContainText('bar');
  await expect(main(page).getByText(/^Pass$/).first()).toBeVisible();
  await expect(main(page).getByRole('link', { name: new RegExp(done.number) }).first()).toBeVisible(); // open the work order
  await expect(main(page).getByRole('button', { name: /^(Edit|Delete|Save)/ })).toHaveCount(0);
  await expect(main(page)).not.toContainText(/compliant|certified/i);
});

// ================================================================================================ @phone

test('@phone WOM-48-AC5: at 320 px the inspection record read view shows the record with no sideways scroll', async ({ browser }) => {
  test.setTimeout(180_000);
  const admin = await as(browser, ADMIN, 320);
  try {
    const done = await completedInspection(admin.page, `${stamp}p`);
    await admin.page.goto(`/work-orders/${done.workOrderId}/inspection/${done.recordId}`);
    await expect(admin.page.getByRole('heading', { name: 'Inspection record', level: 1 })).toBeVisible();
    await expect(main(admin.page).getByText('7.125').first()).toBeVisible();
    await fitsWidth(admin.page, 'inspection record');
  } finally {
    await admin.ctx.close();
  }
});

// ================================================================================================ negative (not in the RV watch-run)

test('negative WOM-13 TV3: Publish with a number step that has no unit is refused naming the step; the version stays a draft', async ({ page }) => {
  test.setTimeout(180_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const name = `E2E R4a no unit ${stamp}`;
  await newTemplate(page, name);
  await addStep(page, 'Shaft runout', /^Number/);
  await main(page).getByRole('button', { name: 'Save draft' }).click();
  await expect(page.getByText(/Draft v1 saved/)).toBeVisible();
  await publishInEditor(page);
  const alert = main(page).getByRole('alert').filter({ hasText: /Shaft runout/ });
  await expect(alert).toBeVisible();
  await expect(alert).toContainText(/unit/i);
  const t = await templateByName(page, name);
  expect(t, 'the draft persisted').toBeTruthy();
  expect((await versions(page, t!.id)).map((v) => v.state)).toEqual(['draft']);
});

test('negative WOM-01: a work order template without a name is refused at the field and not created', async ({ page }) => {
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const title = `E2E R4a nameless ${stamp}`;
  await page.goto('/checklists/templates');
  await main(page).getByRole('tab', { name: 'Work order templates' }).click();
  await main(page).getByRole('button', { name: /New work order template/ }).click();
  const wot = page.getByRole('dialog').or(main(page).locator('form').filter({ has: page.getByLabel(/^Title/) })).last();
  await wot.getByLabel(/^Title/).fill(title);
  await selectByText(wot.getByLabel(/^Type/), /Routine PM/);
  await selectByText(wot.getByLabel(/^Priority/), /Routine|Normal/);
  await wot.getByRole('button', { name: /^Save/ }).click();
  await expect(wot.getByText(/Enter a name/)).toBeVisible();
  await expect(wot.getByLabel(/^Title/)).toHaveValue(title); // entries kept
  const all = items<{ title: string }>((await apiJson<unknown>(page, 'GET', WO_TEMPLATES)).body);
  expect(all.some((w) => w.title === title)).toBe(false);
});
