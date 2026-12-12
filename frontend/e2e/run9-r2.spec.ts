import { Browser, Page, expect, test } from '@playwright/test';
import { daysFromSiteToday } from './support-dates';
// FX17-6: future due dates relative to the site date (were fixed days of March and April of the next year)
const DUE_1 = daysFromSiteToday(100);
const DUE_2 = daysFromSiteToday(130);
import { devPassword, signIn } from './support';
import { apiJson, xsrf } from './support-r2a';
import { firstSite, fitsWidth } from './support-r2b';
import { ADMIN, apiWrite, asPerson, createPart, createStoreroom, fillReason, ledger, main, opId, openTab, part, reverseDialog, rowWith, secondAdmin, watch } from './support-run5a';
import { uuidV7 } from './support-run5b';
import { newAsset } from './support-run5d';
import { requireRun9Fixtures } from './support-run9';

// Run 9 round R2 (QA, red first: the screens do not exist yet; type-checked only until the live stack has them). Live stack, seeded
// organization acme, Avery Admin (Administrator; holds every pack_records verb, K525) plus a second Administrator invited for this run.
// Environment assumption (stated for the Developer, R2PackSupport P1): the run-scoped dev database registers the fixture pack test_pack
// (record types test_pack_corrective_action, test_pack_vehicle_service, ...; transaction types test_pack_add_to_appliance, ...; attribute
// full_charge) through the same owner seam as the integration tests, and the dev seed switches test_pack on for acme (fixture only, D30).
// Data set-up through the product API, never SQL; all data synthetic; every title and code carries the run stamp (self-isolating).
//   1. chained happy path (the RV watch-run): create a corrective action on /records/pack/test_pack_corrective_action/new, move it to In review,
//      sign it (meaning approved, password), close it, add an addendum with a reason (the stored field keeps its value, the effective view
//      shows the new one), export the single record, place a legal hold on it; propose a 6-month retention on the type, refused below the
//      1-year floor, saved with an acknowledgment, visible on the acknowledgments report; record an attribute and correct it on the asset's
//      Attributes tab; post a typed "Add to appliance" stock movement and reverse it from the ledger.
//   2. @phone: the pack record detail at 320 px has no sideways scroll and keeps its status and actions reachable.
//   3. negative: editing a closed record is not offered and a forced PATCH is refused; nothing changed (API).
//   4. negative: a shorter period with an acknowledgment reason under 10 characters is refused at the field; no proposal stored (API).
// Screen contract (QA readings, same as the vitest specs pack-records-r9.spec.ts and asset-attributes-r9.spec.ts):
// - forms: pack-record-new (Title, Site, one control per field label: Cause, Due, Cost), pack-record (Save), pack-status (New status;
//   Change status), pack-sign (Meaning, Password[, Authenticator code]; Sign), pack-addendum (Field, New value, Reason; Add addendum),
//   retention-propose (existing) and retention-ack (Reason; Save with acknowledgment), attr-changed (Value, Effective from; Save),
//   attr-correct (Value, Reason; Save correction), stk-pack (Transaction type, Bin, Quantity, Appliance, Reason; Post) opened by the part
//   detail action "Pack transaction"; the ledger row of a typed movement shows the type label; reversal is the existing stk-reverse dialog.
// - pack record detail: actions Export and Place legal hold; tables "Addenda" and "Signatures".

test.describe.configure({ mode: 'serial' });

// Run 16 R3 (FX16-3): the dev-seed fixtures this file reads must exist (one precondition and message)
test.beforeAll(async ({ browser }) => { test.setTimeout(180_000); await requireRun9Fixtures(browser); });

const stamp = Date.now().toString(36);
const TYPE = 'test_pack_corrective_action';
const PR = '/api/v1/pack-records';

type PackRecord = {
  id: string; title: string; status: string; fields: Record<string, string>; rowVersion: number; closedAt: string | null; sealedRegulated: boolean;
  addenda: { fieldCode: string; newValue: string; reason: string }[]; signatures: { meaning: string; level: string; hashAlg: string }[];
};
type RecordType = { id: string; code: string; name: string };

const items = <T>(b: unknown): T[] => (Array.isArray(b) ? (b as T[]) : ((b as { items?: T[] })?.items ?? []));
const form = (page: Page, key: string) => page.locator(`form[data-ww-form="${key}"]`);

async function record(page: Page, id: string): Promise<PackRecord> {
  const r = await apiJson<PackRecord>(page, 'GET', `${PR}/${id}`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return r.body;
}

async function recordByTitle(page: Page, title: string): Promise<PackRecord | undefined> {
  return items<PackRecord>((await apiJson(page, 'GET', `${PR}?type=${TYPE}`)).body).find((r) => r.title === title);
}

async function typeId(page: Page): Promise<string> {
  const t = items<RecordType>((await apiJson(page, 'GET', '/api/v1/records/record-types')).body).find((x) => x.code === TYPE);
  expect(t, 'the fixture type test_pack_corrective_action is registered (environment assumption)').toBeTruthy();
  return t!.id;
}

/** A closed corrective action made through the API (set-up for the negatives and the phone check). */
async function closedRecord(page: Page, title: string): Promise<string> {
  const site = await firstSite(page);
  const made = await apiWrite<{ id: string }>(page, 'POST', PR, { recordTypeCode: TYPE, siteId: site.id, assetId: null, locationNodeId: null, title, fields: { cause: 'Seal worn', due: DUE_1 } }, uuidV7());
  expect(made.status, JSON.stringify(made.body)).toBeLessThan(300);
  for (const toStatus of ['in_review', 'closed']) {
    const s = await apiWrite(page, 'POST', `${PR}/${made.body.id}/status`, { toStatus, reason: null }, uuidV7());
    expect(s.status, JSON.stringify(s.body)).toBe(200);
  }
  return made.body.id;
}

async function chain(browser: Browser, page: Page): Promise<void> {
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const net = watch(page);
  const site = await firstSite(page);
  const title = `CA-E2E-${stamp}`;

  // ---- 1. pack record: create through the form ----
  await page.goto(`/records/pack/${TYPE}`);
  await expect(main(page).getByRole('heading', { level: 1 })).toContainText('Corrective action');
  await main(page).getByRole('button', { name: 'New record' }).or(main(page).getByRole('link', { name: 'New record' })).click();
  const nf = form(page, 'pack-record-new');
  await nf.getByLabel('Title').fill(title);
  await nf.getByLabel('Site').selectOption(site.id);
  await nf.getByLabel('Cause').fill('Seal worn');
  await nf.getByLabel('Due').fill(DUE_1);
  await nf.getByRole('button', { name: /^(Create|Save)$/ }).click();
  await expect.poll(async () => (await recordByTitle(page, title))?.status, { message: 'record persisted (API)' }).toBe('open');
  const id = (await recordByTitle(page, title))!.id;
  await expect(page).toHaveURL(new RegExp(`/records/pack/${TYPE}/${id}$`));
  await expect(form(page, 'pack-record').getByLabel('Cause')).toHaveValue('Seal worn');

  // ---- 2. In review, sign, close ----
  const st = form(page, 'pack-status');
  await st.getByLabel('New status').selectOption({ label: 'In review' });
  await st.getByRole('button', { name: 'Change status' }).click();
  await expect.poll(async () => (await record(page, id)).status).toBe('in_review');
  await expect(main(page).getByText('In review', { exact: true }).first()).toBeVisible();
  await main(page).getByRole('button', { name: 'Sign' }).click();
  const sf = form(page, 'pack-sign');
  // Run 17 R1 (FX17-5, F1928): since Run 15 R1 (REC-08) the meaning is chosen from the organization's Signature meaning list when it has one
  // (a select of codes), else typed; the spec picks "approved" (or the first listed meaning) instead of typing into a select
  const meaningField = sf.getByLabel('Meaning');
  // the field is a text input until the signing policy arrives and then becomes the select (F1933): wait for the select before typing
  let tag = '';
  await expect.poll(async () => (tag = await meaningField.evaluate((e) => e.tagName)), { timeout: 5_000 }).toBe('SELECT').catch(() => undefined);
  if (tag === 'SELECT') {
    const codes = (await meaningField.locator('option').evaluateAll((os) => os.map((o) => (o as HTMLOptionElement).value))).filter((v) => v !== '');
    await meaningField.selectOption(codes.includes('approved') ? 'approved' : codes[0]);
  } else {
    await meaningField.fill('approved');
  }
  await sf.getByLabel('Password').fill(devPassword());
  await sf.getByRole('button', { name: 'Sign' }).click();
  await expect.poll(async () => (await record(page, id)).signatures.length).toBe(1);
  const signed = (await record(page, id)).signatures[0];
  const sigTable = main(page).getByRole('table', { name: 'Signatures' });
  await expect(sigTable).toContainText((signed as { meaningLabel?: string | null }).meaningLabel ?? signed.meaning);
  await expect(sigTable).toContainText(signed.hashAlg);
  await st.getByLabel('New status').selectOption({ label: 'Closed' });
  await st.getByRole('button', { name: 'Change status' }).click();
  await expect.poll(async () => (await record(page, id)).status).toBe('closed');
  await expect(main(page).getByRole('button', { name: 'Save' }), 'a closed record is not edited').toHaveCount(0);
  await expect(main(page).getByRole('button', { name: 'Reopen' }), 'a regulated closed record is not reopened').toHaveCount(0);

  // ---- 3. addendum: stored fields keep the value, the effective view shows the new one ----
  await main(page).getByRole('button', { name: 'Add addendum' }).click();
  const af = form(page, 'pack-addendum');
  await af.getByLabel('Field').selectOption({ label: 'Due' });
  await af.getByLabel('New value').fill(DUE_2);
  await af.getByLabel('Reason').fill('Due date corrected after supplier reply');
  await af.getByRole('button', { name: 'Add addendum' }).click();
  await expect.poll(async () => (await record(page, id)).addenda.length).toBe(1);
  const after = await record(page, id);
  expect(after.fields['due'], 'stored field unchanged (API)').toBe(DUE_1);
  const effective = (await apiJson<{ fields: Record<string, string> }>(page, 'GET', `${PR}/${id}/effective`)).body;
  expect(effective.fields['due']).toBe(DUE_2);
  const addenda = main(page).getByRole('table', { name: 'Addenda' });
  await expect(addenda).toContainText('Due date corrected after supplier reply');
  await expect(addenda).toContainText(after.addenda[0].newValue);

  // ---- 4. export the single record and place a legal hold ----
  await main(page).getByRole('button', { name: 'Export' }).click();
  await expect.poll(async () => items<{ kind: string; scopeSummary: string }>((await apiJson(page, 'GET', '/api/v1/exports?kind=single_record')).body)
    .some((e) => e.scopeSummary.includes(title) || e.scopeSummary.includes(id)), { message: 'a single-record export of the pack record (API)' }).toBe(true);
  await main(page).getByRole('button', { name: 'Place legal hold' }).or(main(page).getByRole('link', { name: 'Place legal hold' })).click();
  const hf = form(page, 'holds-place');
  await expect(hf.getByLabel('Scope target')).toHaveValue(id);
  await hf.getByLabel('Reason').fill(`E2E litigation hold ${stamp}`);
  await hf.getByRole('button', { name: /^Place hold$/ }).click();
  await expect.poll(async () => items<{ scopeRecordId: string | null; reason: string }>((await apiJson(page, 'GET', '/api/v1/records/holds?active=true')).body)
    .some((h) => h.scopeRecordId === id && h.reason.includes(stamp))).toBe(true);
  await expect(main(page)).toContainText(`E2E litigation hold ${stamp}`);

  // ---- 5. retention floor: 6 months is refused, then saved with an acknowledgment ----
  const rt = await typeId(page);
  const reason = `Records are also kept in the customer's archive system (${stamp})`;
  await page.goto(`/records/retention/${rt}`);
  const pf = form(page, 'retention-propose');
  // Run 9 R2 (QA test fix): the first save below is the deliberate floor refusal (422); declared so net.check accepts it
  net.allow('POST', /records\/proposals$/, [422]);
  await pf.getByLabel('Set period (value)').fill('6');
  await pf.getByLabel('Period unit').selectOption('month');
  await pf.getByRole('button', { name: 'Create new version' }).click();
  await expect(page.getByText('This is shorter than the 1 year the source requires. Record why before saving a shorter period.')).toBeVisible();
  const ack = form(page, 'retention-ack');
  await ack.getByLabel('Reason').fill(reason);
  await ack.getByRole('button', { name: 'Save with acknowledgment' }).click();
  await expect.poll(async () => items<{ recordTypeId: string; status: string; periodValue: number }>((await apiJson(page, 'GET', '/api/v1/records/proposals')).body)
    .some((p) => p.recordTypeId === rt && p.status === 'pending' && p.periodValue === 6), { message: 'pending proposal (API)' }).toBe(true);
  await page.goto('/admin/records/acknowledgments');
  const ackRow = rowWith(page, reason);
  await expect(ackRow).toContainText('1 year');
  await expect(ackRow).toContainText('6 months');
  await expect(ackRow).toContainText(ADMIN.name);
  // tidy up: the proposal is withdrawn by its author (the acknowledgment row is append-only and stays, run-stamped)
  const pending = items<{ id: string; recordTypeId: string; status: string }>((await apiJson(page, 'GET', '/api/v1/records/proposals')).body).filter((p) => p.recordTypeId === rt && p.status === 'pending');
  for (const p of pending) expect((await apiJson(page, 'POST', `/api/v1/records/proposals/${p.id}/withdraw`, { reason: 'E2E tidy up' })).status).toBe(204); // Run 9 R2 (QA test fix): withdraw answers 204 NoContent (since Run 1)

  // ---- 6. asset attribute: changed on a date, then corrected (was wrong from the start) ----
  const appliance = await newAsset(page, `RTU-${stamp}`.toUpperCase(), `E2E rooftop unit ${stamp}`);
  await page.goto(`/assets/${appliance.id}#t-attributes`);
  const attrs = main(page).locator('#t-attributes');
  // Run 17 R1 (FX17-7, F1929): with the HVAC refrigerant pack on (another spec may switch it on) the screen lists two attributes labelled
  // "Full charge (lb)"; the row of the test pack attribute full_charge is found by its position in the list the screen renders
  const attrList = (await apiJson<unknown>(page, 'GET', `/api/v1/assets/${appliance.id}/attributes`)).body as { code: string }[] | { items: { code: string }[] };
  const codes = (Array.isArray(attrList) ? attrList : attrList.items).map((a) => a.code);
  expect(codes, 'the test pack attribute full_charge is listed').toContain('full_charge');
  await expect(attrs.locator('tbody').first().getByRole('row')).toHaveCount(codes.length);
  const chargeRow = attrs.locator('tbody').first().getByRole('row').nth(codes.indexOf('full_charge'));
  await chargeRow.getByRole('button', { name: /^Changed on/ }).click();
  const cf = form(page, 'attr-changed');
  await cf.getByLabel('Value').fill('25.00');
  await cf.getByLabel('Effective from').fill('2026-01-01'); // r17-date-ok: a fixed date in the past (history), never compared with today
  await cf.getByRole('button', { name: 'Save' }).click();
  await expect(chargeRow).toContainText('25.00');
  await chargeRow.getByRole('button', { name: /^Correct \(was wrong from the start\)/ }).click();
  const xf = form(page, 'attr-correct');
  await xf.getByLabel('Value').fill('22.50');
  await xf.getByLabel('Reason').fill('Nameplate misread; photo attached');
  await xf.getByRole('button', { name: 'Save correction' }).click();
  await expect.poll(async () => items<{ value: string; editKind: string }>((await apiJson(page, 'GET', `/api/v1/assets/${appliance.id}/attributes/full_charge/history`)).body)
    .map((h) => `${h.editKind}:${h.value}`).sort().join(','), { message: 'both rows kept (API)' }).toBe('changed:25.00,correction:22.50');
  await expect(chargeRow).toContainText('22.50');
  await expect(attrs).toContainText('Nameplate misread; photo attached');

  // ---- 7. typed stock posting (Add to appliance) and its reversal ----
  const room = await createStoreroom(page, site.id, `E2E-R9-${stamp}`.toUpperCase().slice(0, 20), `E2E cylinders ${stamp}`);
  const cyl = await createPart(page, `R410A-${stamp}`.toUpperCase(), 'R-410A cylinder (synthetic)', { unitCode: 'lb' });
  const got = await apiWrite(page, 'POST', '/api/v1/inventory/stock/receive', { partId: cyl.id, binId: room.main.id, quantity: 40, unitId: null, unitCostUsd: null, expiresOn: null, reasonCodeId: null, reasonText: 'E2E opening cylinder', override: null }, opId());
  expect(got.status, JSON.stringify(got.body)).toBe(201);
  await page.goto(`/parts/${cyl.id}`);
  await main(page).getByRole('button', { name: 'Pack transaction' }).click();
  const sp = form(page, 'stk-pack');
  await sp.getByLabel('Transaction type').selectOption({ label: 'Add to appliance' });
  await sp.getByLabel('Bin').selectOption(room.main.id);
  await sp.getByLabel('Quantity').fill('-4.25');
  await sp.getByLabel('Appliance').fill(appliance.tag);
  await sp.getByRole('option', { name: new RegExp(appliance.tag) }).click().catch(() => undefined); // a picker lists matches; a plain field takes the tag
  await sp.getByLabel('Reason').fill('Topped up after leak repair');
  await sp.getByRole('button', { name: 'Post' }).click();
  await expect.poll(async () => (await part(page, cyl.id)).onHand, { message: 'balance 35.75 (API)' }).toBe(35.75);
  const typed = (await ledger(page, cyl.id)).find((r) => r.kind === 'issue')!;
  await openTab(page, 'Ledger');
  const typedRow = rowWith(page, 'Add to appliance');
  await expect(typedRow).toContainText('4.25');
  await typedRow.getByRole('button', { name: /^Reverse transaction$/ }).click();
  const rd = reverseDialog(page);
  await fillReason(rd, 'Posted to the wrong appliance');
  await rd.getByRole('button', { name: /^Reverse transaction$/ }).click();
  await expect.poll(async () => (await ledger(page, cyl.id)).filter((r) => r.reversesTransactionId === typed.id).length, { message: 'one linked reversal (API)' }).toBe(1);
  expect((await part(page, cyl.id)).onHand).toBe(40);
  await expect(main(page)).toContainText(/reversed/i);

  // a second administrator exists for the floor approval rule (the proposer cannot approve); only its presence is used here
  const ada = await secondAdmin(page, browser, stamp);
  const other = await asPerson(browser, ada);
  try {
    await other.page.goto(`/records/pack/${TYPE}/${id}`);
    await expect(main(other.page)).toContainText(title);
    await expect(main(other.page)).toContainText('Closed');
  } finally {
    await other.ctx.close();
  }

  await net.check('Run 9 R2 chained path');
}

test('Run 9 R2: pack record create, sign, close, addendum, export, hold; floor acknowledgment; attribute correction; typed stock and reversal @demo', async ({ browser, page }) => {
  test.setTimeout(300_000);
  await chain(browser, page);
});

test('Run 9 R2 phone: the pack record detail at 320 px keeps its status and actions without sideways scroll @phone', async ({ browser, page }) => {
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const title = `CA-E2E-PH-${stamp}`;
  const id = await closedRecord(page, title);
  const r = await record(page, id);
  const phone = await asPerson(browser, { email: ADMIN.email, name: ADMIN.name, password: devPassword() }, { width: 320, height: 640 });
  try {
    await phone.page.goto(`/records/pack/${TYPE}/${id}`);
    await expect(main(phone.page)).toContainText(r.title);
    await expect(main(phone.page).getByText('Closed', { exact: true }).first()).toBeVisible();
    await expect(main(phone.page).getByRole('button', { name: 'Add addendum' })).toBeVisible();
    await fitsWidth(phone.page, 'pack record detail at 320 px');
  } finally {
    await phone.ctx.close();
  }
});

test('Run 9 R2 negative: a closed record offers no edit and a forced edit is refused with the sealed message; nothing changed', async ({ page }) => {
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const net = watch(page);
  net.allow('PATCH', /\/api\/v1\/pack-records\/[0-9a-f-]{36}$/, [409]);
  const id = await closedRecord(page, `CA-E2E-NEG-${stamp}`);
  const before = await record(page, id);
  await page.goto(`/records/pack/${TYPE}/${id}`);
  await expect(main(page)).toContainText('Closed');
  await expect(main(page).getByRole('button', { name: 'Save' })).toHaveCount(0);
  const forced = await page.request.fetch(`${PR}/${id}`, { method: 'PATCH', data: { fields: { cause: 'Gasket worn' }, rowVersion: before.rowVersion }, headers: await xsrf(page) });
  expect(forced.status()).toBe(409);
  expect(await forced.text()).toContain('This record is closed. Add an addendum with a reason instead of editing it.');
  const after = await record(page, id);
  expect(after.fields['cause'], 'nothing changed (API)').toBe('Seal worn');
  expect(after.rowVersion).toBe(before.rowVersion);
  await net.check('Run 9 R2 negative closed record');
});

test('Run 9 R2 negative: an acknowledgment reason under 10 characters is refused at the field and no proposal is stored', async ({ page }) => {
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const rt = await typeId(page);
  const pendingBefore = items<{ recordTypeId: string; status: string }>((await apiJson(page, 'GET', '/api/v1/records/proposals')).body).filter((p) => p.recordTypeId === rt && p.status === 'pending').length;
  await page.goto(`/records/retention/${rt}`);
  const pf = form(page, 'retention-propose');
  await pf.getByLabel('Set period (value)').fill('6');
  await pf.getByLabel('Period unit').selectOption('month');
  await pf.getByRole('button', { name: 'Create new version' }).click();
  const ack = form(page, 'retention-ack');
  await ack.getByLabel('Reason').fill('Too short');
  await ack.getByRole('button', { name: 'Save with acknowledgment' }).click();
  await expect(ack.getByLabel('Reason')).toHaveAttribute('aria-invalid', 'true');
  await expect(ack).toContainText(/at least 10 characters/i);
  const pendingAfter = items<{ recordTypeId: string; status: string }>((await apiJson(page, 'GET', '/api/v1/records/proposals')).body).filter((p) => p.recordTypeId === rt && p.status === 'pending').length;
  expect(pendingAfter, 'no proposal stored (API)').toBe(pendingBefore);
});

