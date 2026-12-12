import { Page, Request, expect, test } from '@playwright/test';
import { randomUUID } from 'node:crypto';
import { signIn } from './support';
import { apiJson } from './support-r2a';
import { cwp01, step } from './support-r4a';
import { ADMIN, TECH, as, main, publishedWithSafety, userId, view } from './support-r4b';
import { apiWrite, watch } from './support-run5a';
import { requireRun9Fixtures } from './support-run9';

// Run 9 Gate 4 (QA, K772): the work-order safety panel "Add permit" dialog after Gate 4 H1 (frontend/src/app/features/work-orders/wo-safety.ts).
// The dialog now looks up the newest published version of the chosen permit template and sends permitTemplateVersionId; it sends no issue or
// expiry time (the server issues the permit at the database clock and times it by the version's maximum duration). Live stack, seeded
// organization acme; Avery Admin sets up through the product API (never SQL; names carry the run stamp, so the spec self-isolates):
// a legally required permit template (validity 8 h) with one published version (no fields, no signer slots, maximum duration 240 minutes -
// deliberately different from the template's 8 h so the stored expiry shows which rule timed it), a published checklist whose safety panel
// requires that permit, and an Approved order on CWP-01 assigned to Toni Tech (technician at North Plant), who works it on /work/:id.
//   1. chained happy path (@demo, the RV watch-run): acknowledge the panel; Start work is refused on screen naming the permit (409
//      wo_gate_blocked); Add permit through the dialog (K773: no Issued or Expires input any more) - the request carries the published version
//      id and no times; the panel lists the permit Current with its number; the API shows it current under that version, issued at the server
//      clock of the request (not the typed day-old time) and expiring 240 minutes later; Start work then succeeds (In progress).
//   2. negative (second category, excluded from the watch-run): a start with the legally required permit missing is refused on screen with
//      409 wo_gate_blocked and nothing changes (status, row version, permits, acknowledgement as before).
//   3. K773 chain on the dev-seeded "Hot work (dev seed R7)": the version's required "Work location" input is filled, 201, Current, stored with
//      fieldValues.location_detail under the published version; the start then goes through.
//   4. negative K773: the required field left empty shows its own error under that input; nothing is sent or stored.
// Fixed behaviours only: durations and instants are compared as numbers, never as displayed digits.

test.describe.configure({ mode: 'serial' });

// Run 16 R3 (FX16-3): the dev-seed fixtures this file reads must exist (one precondition and message)
test.beforeAll(async ({ browser }) => { test.setTimeout(180_000); await requireRun9Fixtures(browser); });

const stamp = Date.now().toString(36);
const VERSION_MINUTES = 240;
const TRANSITIONS = /\/api\/v1\/work-orders\/[0-9a-f-]{36}\/transitions$/;
const PERMITS = /\/api\/v1\/work-orders\/[0-9a-f-]{36}\/permits$/;

type Permit = { id: string; status: string; current: boolean; permitNumber: string | null; issuedAt: string | null; expiresAt: string | null; permitTemplateVersionId?: string | null };

/** A legally required permit template with one published version (no fields, no signer slots); returns both ids. */
async function versionedPermit(admin: Page, name: string): Promise<{ templateId: string; versionId: string }> {
  const t = await apiJson<{ id: string }>(admin, 'POST', '/api/v1/checklists/permit-templates', { id: null, name, legallyRequired: true, validityHours: 8, requiresNumber: true, active: true });
  expect(t.status, JSON.stringify(t.body)).toBe(201);
  const v = await apiWrite<{ id: string }>(admin, 'POST', `/api/v1/checklists/permit-templates/${t.body.id}/versions`, {
    fieldsSchema: [], signerSlots: [], maxDurationMinutes: VERSION_MINUTES, minWaitMinutes: null, earlyClose: null, cancelRequiresSignature: false,
    reminderLeadMinutes: [], retentionMonths: null,
  }, `e2e-run9-g4-${randomUUID()}`);
  expect(v.status, JSON.stringify(v.body)).toBeLessThan(300);
  const pub = await apiWrite(admin, 'POST', `/api/v1/checklists/permit-template-versions/${v.body.id}/publish`, {}, `e2e-run9-g4-${randomUUID()}`);
  expect(pub.status, JSON.stringify(pub.body)).toBeLessThan(300);
  return { templateId: t.body.id, versionId: v.body.id };
}

/** An Approved order on CWP-01, assigned to Toni, whose published checklist's safety panel requires the permit. */
async function order(admin: Page, title: string, permitName: string, permitTemplateId: string): Promise<string> {
  const safety = [
    { kind: 'hazard', text: `Hot surface ${stamp}`, ppeValueId: null, permitTemplateId: null, documentRevisionId: null, required: true },
    { kind: 'permit', text: permitName, ppeValueId: null, permitTemplateId, documentRevisionId: null, required: true },
  ];
  const template = await publishedWithSafety(admin, `E2E G4 permit job ${stamp} ${title.slice(-8)}`, [step('check', 'Guard refitted')], safety);
  const asset = await cwp01(admin);
  const lk = await apiJson<{ types: { valueId: string; code: string }[]; priorities: { valueId: string; code: string }[] }>(admin, 'GET', '/api/v1/work-orders/lookups');
  const type = lk.body.types.find((x) => x.code === 'routine_pm') ?? lk.body.types[0];
  const priority = lk.body.priorities.find((p) => p.code === 'urgent') ?? lk.body.priorities[0];
  const made = await apiJson<{ id: string; rowVersion: number }>(admin, 'POST', '/api/v1/work-orders', {
    title, description: 'Weld bracket on the pump skid', typeId: type.valueId, priorityId: priority.valueId, locationId: asset.locationId, assetIds: [asset.id], checklistTemplateIds: [template],
  });
  expect(made.status, JSON.stringify(made.body)).toBe(201);
  const approved = await apiJson(admin, 'POST', `/api/v1/work-orders/${made.body.id}/transitions`, { transition: 'approve', rowVersion: made.body.rowVersion });
  expect(approved.status, JSON.stringify(approved.body)).toBe(200);
  const assigned = await apiJson(admin, 'POST', `/api/v1/work-orders/${made.body.id}/assignments`, { userIds: [await userId(admin, TECH.name)], teamId: null, acknowledgeWarnings: true, reason: 'E2E set-up' });
  expect(assigned.status, JSON.stringify(assigned.body)).toBe(200);
  return made.body.id;
}

const permitsOf = async (page: Page, id: string) => ((await view(page, id)).safety?.permits ?? []) as Permit[];

/** Taps Start work and returns the start answer (status and problem code). */
async function startWork(page: Page): Promise<{ status: number; code: string | null }> {
  const answer = page.waitForResponse((r) => r.request().method() === 'POST' && TRANSITIONS.test(new URL(r.url()).pathname));
  await main(page).getByRole('button', { name: /^Start work$/ }).first().click();
  const r = await answer;
  const body = (await r.json().catch(() => ({}))) as { code?: string };
  return { status: r.status(), code: body.code ?? null };
}

/** K773: the dev-seeded "Hot work (dev seed R7)" template (dev_scratch seed-r7.spec.ts) and its newest published version, which has a required field. */
async function devSeedHotWork(admin: Page): Promise<{ templateId: string; name: string; versionId: string; field: { key: string; label: string } }> {
  const list = await apiJson<{ items: { id: string; name: string }[] }>(admin, 'GET', '/api/v1/checklists/permit-templates');
  const t = list.body.items.find((x) => x.name === HOT_WORK);
  expect(t, `the dev seed "${HOT_WORK}" exists (seed-r7.spec.ts)`).toBeTruthy();
  const d = await apiJson<{ versions: { id: string; state: string; versionNo: number; fieldsSchema: { key: string; label: string; type: string; required: boolean }[] }[] }>(
    admin, 'GET', `/api/v1/checklists/permit-templates/${t!.id}`);
  const v = d.body.versions.filter((x) => x.state === 'published').sort((a, b) => b.versionNo - a.versionNo)[0];
  expect(v, 'a published version').toBeTruthy();
  const field = v.fieldsSchema.find((f) => f.key === 'location_detail');
  expect(field?.required, 'the version requires location_detail').toBe(true);
  return { templateId: t!.id, name: t!.name, versionId: v.id, field: { key: field!.key, label: field!.label } };
}

const HOT_WORK = 'Hot work (dev seed R7)';
const escape = (s: string) => s.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');

// ================================================================================================ 1. chained happy path

test('Gate 4 H1 chain: start refused for the missing permit -> Add permit dialog sends the published version and no times -> permit current under the version at the server clock -> start @demo', async ({ page, browser }) => {
  test.setTimeout(300_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const permitName = `E2E G4 hot work ${stamp}`;
  const { templateId, versionId } = await versionedPermit(page, permitName);
  const id = await order(page, `E2E G4 permit dialog ${stamp}`, permitName, templateId);
  const toni = await as(browser, TECH);
  const t = toni.page;
  const errors: string[] = [];
  t.on('pageerror', (e) => errors.push(e.message));
  const net = watch(t);
  net.allow('POST', TRANSITIONS, [409]);
  try {
    await t.goto(`/work/${id}`);
    await expect(main(t).getByRole('heading', { name: /Safety panel/ })).toBeVisible();
    await expect(main(t).getByText(permitName).first()).toBeVisible();
    await main(t).getByRole('button', { name: /I have read this/ }).or(main(t).getByRole('checkbox', { name: /I have read this/ })).first().click();
    await expect.poll(async () => (await view(t, id)).safety?.acknowledged ?? false).toBe(true);

    // ---- the start gate refuses: the permit is missing ----
    const refused = await startWork(t);
    expect(refused, 'start without the permit').toEqual({ status: 409, code: 'wo_gate_blocked' });
    await expect(t.getByRole('alert').filter({ hasText: permitName }).first()).toBeVisible();
    expect((await view(t, id)).status).toBe('approved');

    // ---- Add permit through the dialog; K773: the dialog has no Issued or Expires input any more (the server sets the times) ----
    await main(t).getByRole('button', { name: /^Add permit/ }).click();
    const dialog = t.getByRole('dialog').filter({ has: t.getByLabel(/^Permit number/) });
    await expect(dialog).toBeVisible();
    await dialog.getByLabel(/^Permit( \(required\))?$/).selectOption({ label: permitName }); // the label carries the "(required)" marker
    await dialog.getByLabel(/^Permit number/).fill(`HW-G4-${stamp}`);
    await expect(dialog.getByLabel(/^(Issued|Expires)/), 'K773: no client time inputs').toHaveCount(0);
    await expect(dialog.locator('[data-ww-permit-field]'), 'a version without fields shows no field inputs').toHaveCount(0);
    const sent = t.waitForRequest((r: Request) => r.method() === 'POST' && PERMITS.test(new URL(r.url()).pathname));
    const answered = t.waitForResponse((r) => r.request().method() === 'POST' && PERMITS.test(new URL(r.url()).pathname));
    await dialog.getByRole('button', { name: /^Save permit$/ }).click();
    const body = (await sent).postDataJSON() as Record<string, unknown>;
    expect(body['permitTemplateId']).toBe(templateId);
    expect(body['permitTemplateVersionId'], 'the newest published version is sent').toBe(versionId);
    expect(body['permitNumber']).toBe(`HW-G4-${stamp}`);
    expect('issuedAt' in body || 'expiresAt' in body, 'no client times are sent').toBe(false);
    const res = await answered;
    expect(res.status()).toBe(201);
    const serverNow = Date.parse(res.headers()['date']);
    await expect(dialog).toBeHidden();

    // ---- the panel shows it Current with its number; the API shows it current under the version, timed by the server ----
    const row = main(t).locator('li').filter({ hasText: `HW-G4-${stamp}` }).first();
    await expect(row).toBeVisible();
    await expect(row).toContainText(permitName);
    await expect(row.locator('.ww-chip')).toHaveText('Current');
    const stored = (await permitsOf(t, id)).filter((p) => p.permitNumber === `HW-G4-${stamp}`);
    expect(stored).toHaveLength(1);
    const p = stored[0];
    expect(p.status).toBe('current');
    expect(p.current).toBe(true);
    expect(p.permitTemplateVersionId).toBe(versionId);
    const issuedAt = Date.parse(p.issuedAt!);
    expect(Math.abs(issuedAt - serverNow), 'issued at the server clock of the request').toBeLessThan(120_000);
    expect(Date.parse(p.expiresAt!) - issuedAt, 'expiry = issue + the version maximum duration').toBe(VERSION_MINUTES * 60_000);

    // ---- now the start goes through ----
    const started = await startWork(t);
    expect(started.status).toBe(200);
    await expect.poll(async () => (await view(t, id)).status).toBe('in_progress');
    await expect(main(t).getByText(/In progress/).first()).toBeVisible();
    await net.check('scr-wom-execute (safety panel, Add permit dialog, start)');
    expect(errors, 'page errors').toEqual([]);
  } finally {
    await toni.ctx.close();
  }
});

// ================================================================================================ 2. negative (second category)

test('negative Gate 4 H8: a start with the legally required permit missing is refused on screen (409 wo_gate_blocked) and nothing changes', async ({ page, browser }) => {
  test.setTimeout(240_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const permitName = `E2E G4 confined space ${stamp}`;
  const { templateId } = await versionedPermit(page, permitName);
  const id = await order(page, `E2E G4 start negative ${stamp}`, permitName, templateId);
  const toni = await as(browser, TECH);
  const t = toni.page;
  const errors: string[] = [];
  t.on('pageerror', (e) => errors.push(e.message));
  const net = watch(t);
  net.allow('POST', TRANSITIONS, [409]);
  try {
    await t.goto(`/work/${id}`);
    await main(t).getByRole('button', { name: /I have read this/ }).or(main(t).getByRole('checkbox', { name: /I have read this/ })).first().click();
    await expect.poll(async () => (await view(t, id)).safety?.acknowledged ?? false).toBe(true);
    const before = await view(t, id);

    const refused = await startWork(t);
    expect(refused).toEqual({ status: 409, code: 'wo_gate_blocked' });
    await expect(t.getByRole('alert').filter({ hasText: permitName }).first()).toBeVisible();
    await expect(main(t).getByLabel(/reason/i), 'a legally required permit offers no override').toHaveCount(0);

    const after = await view(t, id);
    expect(after.status).toBe('approved');
    expect(after.rowVersion, 'the order did not change').toBe(before.rowVersion);
    expect(after.safety?.permits ?? []).toEqual(before.safety?.permits ?? []);
    expect(after.safety?.acknowledged).toBe(true);
    await net.check('scr-wom-execute (start refused)');
    expect(errors, 'page errors').toEqual([]);
  } finally {
    await toni.ctx.close();
  }
});

// ================================================================================================ 3. K773 version fields (dev seed)
// Run 9 Gate 4 K773 (PD-1 option a): the dialog renders one input per field of the chosen permit's newest published version and sends them as
// fieldValues. The dev-seeded "Hot work (dev seed R7)" (its version requires "Work location", key location_detail) could not be entered from
// the web app before K773 (422 fieldValues.location_detail shown only as "One or more fields are invalid.").

test('K773 chain: dev-seeded Hot work -> Add permit with the required Work location -> 201, Current, stored under the published version with fieldValues -> start goes through', async ({ page, browser }) => {
  test.setTimeout(300_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const hot = await devSeedHotWork(page);
  const id = await order(page, `E2E K773 ${stamp} fields ok`, hot.name, hot.templateId); // order() names its checklist by the title's last 8 characters
  const toni = await as(browser, TECH);
  const t = toni.page;
  const errors: string[] = [];
  t.on('pageerror', (e) => errors.push(e.message));
  const net = watch(t);
  net.allow('POST', TRANSITIONS, [409]);
  const number = `HW-K773-${stamp}`;
  const where = `Pump skid east side ${stamp}`;
  try {
    await t.goto(`/work/${id}`);
    await expect(main(t).getByRole('heading', { name: /Safety panel/ })).toBeVisible();
    await main(t).getByRole('button', { name: /I have read this/ }).or(main(t).getByRole('checkbox', { name: /I have read this/ })).first().click();
    await expect.poll(async () => (await view(t, id)).safety?.acknowledged ?? false).toBe(true);
    expect(await startWork(t), 'start without the permit').toEqual({ status: 409, code: 'wo_gate_blocked' });

    await main(t).getByRole('button', { name: /^Add permit/ }).click();
    const dialog = t.getByRole('dialog').filter({ has: t.getByLabel(/^Permit number/) });
    await expect(dialog).toBeVisible();
    await dialog.getByLabel(/^Permit( \(required\))?$/).selectOption({ label: hot.name });
    await dialog.getByLabel(/^Permit number/).fill(number);
    const location = dialog.getByLabel(new RegExp(`^${escape(hot.field.label)} \\(required\\)$`));
    await expect(location, 'the version field is rendered with its label and the required marker').toBeVisible();
    await location.fill(where);
    // Run 17 R1 (FX17-5, F1921): the dev pack Hot work template requires a duration (duration_required, Run 12 R2d SAF-48); the field is filled
    // within the template maximum shown beside it (this chain never ran in Run 16: an earlier serial failure skipped it)
    const dur = dialog.locator('#sf-d');
    await expect(dur).toBeVisible();
    const max = Number((await dur.getAttribute('max')) ?? '0');
    await dur.fill(String(max > 0 ? Math.min(60, max) : 60));
    const sent = t.waitForRequest((r: Request) => r.method() === 'POST' && PERMITS.test(new URL(r.url()).pathname));
    const answered = t.waitForResponse((r) => r.request().method() === 'POST' && PERMITS.test(new URL(r.url()).pathname));
    await dialog.getByRole('button', { name: /^Save permit$/ }).click();
    const body = (await sent).postDataJSON() as Record<string, unknown>;
    expect(body['permitTemplateVersionId']).toBe(hot.versionId);
    expect(body['fieldValues']).toEqual({ [hot.field.key]: where });
    expect('issuedAt' in body || 'expiresAt' in body, 'no client times are sent').toBe(false);
    const res = await answered;
    expect(res.status(), await res.text()).toBe(201);
    await expect(dialog).toBeHidden();

    const row = main(t).locator('li').filter({ hasText: number }).first();
    await expect(row).toBeVisible();
    await expect(row.locator('.ww-chip')).toHaveText('Current');
    const stored = (await permitsOf(t, id)).filter((p) => p.permitNumber === number);
    expect(stored).toHaveLength(1);
    expect(stored[0].current).toBe(true);
    expect(stored[0].permitTemplateVersionId).toBe(hot.versionId);
    const detail = await apiJson<{ status: string; permitTemplateVersionId: string; fieldValues: Record<string, unknown> | null }>(page, 'GET', `/api/v1/permits/${stored[0].id}`);
    expect(detail.status, JSON.stringify(detail.body)).toBe(200);
    expect(detail.body.status).toBe('current');
    expect(detail.body.permitTemplateVersionId).toBe(hot.versionId);
    expect(detail.body.fieldValues?.[hot.field.key], 'fieldValues.location_detail stored').toBe(where);

    const started = await startWork(t);
    expect(started.status).toBe(200);
    await expect.poll(async () => (await view(t, id)).status).toBe('in_progress');
    await expect(main(t).getByText(/In progress/).first()).toBeVisible();
    await net.check('scr-wom-execute (K773 Add permit with version fields, start)');
    expect(errors, 'page errors').toEqual([]);
  } finally {
    await toni.ctx.close();
  }
});

test('negative K773: the required Work location left empty shows its own error under that input and nothing is stored', async ({ page, browser }) => {
  test.setTimeout(240_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const hot = await devSeedHotWork(page);
  const id = await order(page, `E2E K773 ${stamp} field empty`, hot.name, hot.templateId);
  const toni = await as(browser, TECH);
  const t = toni.page;
  const errors: string[] = [];
  t.on('pageerror', (e) => errors.push(e.message));
  const net = watch(t);
  const posts: string[] = [];
  t.on('request', (r) => { if (r.method() === 'POST' && PERMITS.test(new URL(r.url()).pathname)) posts.push(r.url()); });
  try {
    await t.goto(`/work/${id}`);
    await expect(main(t).getByRole('heading', { name: /Safety panel/ })).toBeVisible();
    const before = await view(t, id);
    await main(t).getByRole('button', { name: /^Add permit/ }).click();
    const dialog = t.getByRole('dialog').filter({ has: t.getByLabel(/^Permit number/) });
    await dialog.getByLabel(/^Permit( \(required\))?$/).selectOption({ label: hot.name });
    await dialog.getByLabel(/^Permit number/).fill(`HW-K773-NEG-${stamp}`);
    const location = dialog.getByLabel(new RegExp(`^${escape(hot.field.label)} \\(required\\)$`));
    await expect(location).toBeVisible();
    await location.fill('   ');
    await dialog.getByRole('button', { name: /^Save permit$/ }).click();

    await expect(location).toHaveAttribute('aria-invalid', 'true');
    const describedBy = await location.getAttribute('aria-describedby');
    expect(describedBy, 'the error is associated with its input').toBeTruthy();
    await expect(dialog.locator(`[id="${describedBy}"]`)).toHaveText(`Enter ${hot.field.label}.`);
    await expect(location.locator('xpath=ancestor::div[contains(@class,"ww-field")][1]')).toHaveClass(/is-invalid/);
    await expect(dialog, 'the dialog stays open').toBeVisible();
    expect(posts, 'nothing sent').toEqual([]);

    // the server states the same rule for the same body without the field (API, nothing stored)
    const refused = await apiJson<{ errors?: Record<string, string[]> }>(page, 'POST', `/api/v1/work-orders/${id}/permits`,
      { permitTemplateId: hot.templateId, permitTemplateVersionId: hot.versionId, permitNumber: `HW-K773-API-${stamp}` });
    expect(refused.status, JSON.stringify(refused.body)).toBe(422);
    expect(refused.body.errors?.[`fieldValues.${hot.field.key}`]?.[0]).toBe(`Enter ${hot.field.label}.`);

    const after = await view(t, id);
    expect(after.safety?.permits ?? [], 'no permit stored').toEqual(before.safety?.permits ?? []);
    expect(after.rowVersion).toBe(before.rowVersion);
    await net.check('scr-wom-execute (K773 empty required field)');
    expect(errors, 'page errors').toEqual([]);
  } finally {
    await toni.ctx.close();
  }
});
