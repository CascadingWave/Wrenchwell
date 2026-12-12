import { Page, expect, test } from '@playwright/test';
import { devPassword, signIn } from './support';
import { apiJson } from './support-r2a';
import { firstSite } from './support-r2b';
import { ADMIN, apiWrite, main, opId, watch } from './support-run5a';
import { narrate } from './support-demo';
import { ensureRefrigerantSite } from './support-run14';

// Run 14 R5 E2E and runtime validation (QA H23, written red first BEFORE the R5 screens exist). Pack C refrigerant round R5: REF-48 (the
// inspection schedule starts at the follow-up test date, released only by a signed record, refused before the window), REF-49 (the leak
// inspection record with its certification statement and the method warning), REF-56 (the data package of a record: HTML in ZIP plus JSON
// and CSV, no PDF). Live stack, seeded organization acme, the shipped hvac_refrigerant pack on at North Plant (ensureRefrigerantSite makes
// both tests self-sufficient: they never depend on project order). The live clock is real, so a release SUCCESS (one year after the test)
// cannot be shown live: the chain shows the refusal with the window end (the success is integration REF48_AC5). Selector contract (QA
// seams; the R5 markup does not exist yet, so the Developer builds to these or QA fixes them against the markup at Gate 4):
//   panel  /refrigerant/appliances/:id/inspections: data-testid="ref-insp-panel" (state words Active | Not started | Released, band, follow-up
//          test date, next due as an ISO date, the text "continues while the appliance is mothballed"), links "Start schedule", "Record
//          inspection", "Release";
//   start  /refrigerant/appliances/:id/inspections/start: data-testid="ref-insp-start" with #insp-exceedance, #insp-followup (the held
//          follow-up test), #insp-band (suggested band preselected, data-testid="ref-insp-suggested"), #insp-override-reason, button "Save and
//          sign" opening the existing signing dialog (ww-sig-dialog: #sig-pw or #sig-secret, button "Sign");
//   inspection /refrigerant/inspections/new?appliance=:id: data-testid="ref-inspection-form" with #li-date, #li-method (select, button "Add
//          method"), data-testid="ref-li-warning" (the methods_do_not_locate chip), #li-certified (checkbox), button "Save and sign"; errors in
//          data-testid="ref-li-error";
//   release /refrigerant/appliances/:id/inspections/release: data-testid="ref-insp-release" with the evidence table data-testid="ref-insp-evidence"
//          (one row per period), #rel-attest (checkbox), #rel-reason, button "Save and sign"; refusals in words in data-testid="ref-rel-error"
//          naming the window end date.
//   1. chained happy path (the RV watch-run, @demo): API set-up -> exceeding addition (post form) -> leak repaired, initial and follow-up tests
//      held (R4 detail forms) -> start schedule (form, band suggested annual, signed) -> panel (Active, follow-up date, next due) -> leak
//      inspection (form, signed) -> panel last inspection and next due moved -> release (form) refused with the window end, nothing changed
//      (API) -> data package of the start record (ZIP names, no PDF).
//   2. negative: a leak inspection without the certification statement is refused at signing, the record stays draft (out-of-band API read).

test.describe.configure({ mode: 'serial' });
test.use({ actionTimeout: 15_000 });

const stamp = Date.now().toString(36);
const STAMP = stamp.toUpperCase();
const CIRCUIT = `RK-R5-${STAMP} circuit 1`;
const items = <T>(b: unknown): T[] => (Array.isArray(b) ? (b as T[]) : ((b as { items?: T[] })?.items ?? []));
const today = () => new Intl.DateTimeFormat('en-CA', { timeZone: 'America/Chicago', year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date());

type Lookups = { classes: { id: string; label: string; active: boolean }[]; locations: { id: string; path: string; siteId: string; open: boolean }[] };
type ExDetail = { id: string; clocks: { templateCode: string; status: string }[]; leaks: { id: string; location?: string; status: string }[]; tests: { id: string; kind?: string; status: string }[] };
type Schedule = { state: string; band: string; suggestedBand?: string; startRecordId?: string; followUpTestDate?: string; instanceId?: string; nextDue?: string; lastInspection?: string };
type PackRecord = { id: string; status: string; fields?: Record<string, unknown> };

const exceedances = async (page: Page, appliance: string) => items<{ id: string }>((await apiJson(page, 'GET', `/api/v1/refrigerant/exceedances?assetId=${appliance}`)).body);
const exDetail = async (page: Page, id: string) => (await apiJson<ExDetail>(page, 'GET', `/api/v1/refrigerant/exceedances/${id}`)).body;
const schedule = async (page: Page, appliance: string) => (await apiJson<Schedule>(page, 'GET', `/api/v1/assets/${appliance}/inspection-schedule`)).body;
const record = async (page: Page, id: string) => (await apiJson<PackRecord>(page, 'GET', `/api/v1/pack-records/${id}`)).body;

async function asset(page: Page, body: Record<string, unknown>): Promise<string> {
  const made = await apiWrite<{ id: string }>(page, 'POST', '/api/v1/assets', {
    id: null, parentAssetId: null, description: null, manufacturer: null, model: null, serialNumber: null, criticalityLevelId: null, safetyCritical: false, installDate: null,
    purchaseDate: null, purchaseCost: null, replacementValue: null, supplierName: null, catchAll: false, quickCreate: false,
    acknowledgedWarnings: ['similar_name', 'duplicate_serial', 'naming_convention', 'parent_other_location'], clientTime: null, deviceId: null, ...body,
  }, opId());
  expect(made.status, `asset ${String(body.name)} (API set-up): ${JSON.stringify(made.body)}`).toBeLessThan(300);
  return made.body.id;
}

/** Equipment and one circuit through the API (100 lb, rule set 84.106, comfort cooling from yesterday: the band table suggests annual); the circuit id. */
async function circuit(page: Page, name: string, tag: string): Promise<string> {
  const site = await firstSite(page);
  const lookups = (await apiJson<Lookups>(page, 'GET', '/api/v1/assets/lookups')).body;
  const cls = lookups.classes.find((c) => c.active && !/refrigerant|vehicle|leak detection|ald/i.test(c.label)) ?? lookups.classes[0];
  const appClass = lookups.classes.find((c) => /refrigerant appliance|refrigerant/i.test(c.label) && !/leak detection|ald/i.test(c.label));
  expect(appClass, 'the refrigerant appliance class is provisioned by the switch-on').toBeTruthy();
  const loc = lookups.locations.find((l) => l.siteId === site.id && l.open) ?? lookups.locations[0];
  const eq = await asset(page, { name: `${name} equipment`, classId: cls.id, locationId: loc.id, tag: `${tag}-EQ` });
  const id = await asset(page, { name, classId: appClass!.id, locationId: loc.id, parentAssetId: eq, tag, quickCreate: true });
  const yesterday = new Intl.DateTimeFormat('en-CA', { timeZone: 'America/Chicago', year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date(Date.now() - 86_400_000));
  for (const [code, value] of [['ref_full_charge', '100'], ['ref_rule_set', 'rule_84_106'], ['ref_category', 'comfort_cooling']]) {
    const r = await apiWrite(page, 'POST', `/api/v1/assets/${id}/attributes/${code}`, { value, effectiveFrom: yesterday, editKind: 'changed', reason: 'Nameplate read on site' }, opId());
    expect(r.status, `set ${code} (API set-up): ${JSON.stringify(r.body)}`).toBeLessThan(300);
  }
  return id;
}

/** The R1/R3 post form: a 12 lb leak-service addition (exceeds on a 100 lb comfort-cooling charge). */
async function postExceeding(page: Page, applianceId: string): Promise<void> {
  await page.goto(`/refrigerant/post?appliance=${applianceId}`);
  const m = main(page);
  await expect(m.locator('#rp-app')).toHaveValue(applianceId);
  await m.locator('#rp-dir').selectOption({ label: 'Add' });
  await m.locator('#rp-reason').selectOption({ label: 'Leak service' });
  await m.locator('#rp-lb').fill('12');
  await m.locator('#rp-tsel').selectOption({ label: 'R-404A' });
  await m.getByRole('button', { name: 'Post the transaction' }).click();
  await expect(m.getByTestId('ref-post-result')).toBeVisible();
}

/** The R4 detail forms (run14-r4 markup): a leak, repaired today, an initial test held, the follow-up clock (Worker cycle), a follow-up test held. */
async function passedFollowUp(page: Page, exId: string): Promise<void> {
  await page.goto(`/refrigerant/exceedances/${exId}`);
  const m = main(page);
  const LOCATION = `Condenser coil, row 3 return bend ${STAMP}`;
  const leakForm = m.getByTestId('ref-ex-leak-form');
  await leakForm.locator('#ex-leak-location').fill(LOCATION);
  await leakForm.locator('#ex-leak-component').selectOption({ index: 1 });
  await leakForm.getByRole('button', { name: 'Add leak' }).click();
  await expect(m.getByTestId('ref-ex-leaks')).toContainText(LOCATION);
  await m.getByTestId('ref-ex-leaks').getByRole('row').filter({ hasText: LOCATION }).getByRole('button', { name: 'Mark repaired' }).click();
  const dlg = page.getByRole('dialog');
  await dlg.locator('#ex-repaired-on').fill(today());
  await dlg.locator('#ex-status-reason').fill('Brazed the return bend and pressure tested');
  await dlg.getByRole('button', { name: 'Save' }).click();
  await expect(dlg).toBeHidden();
  for (const kind of ['Initial verification test', 'Follow-up verification test'] as const) {
    if (kind === 'Follow-up verification test') {
      const end = Date.now() + 90_000;
      while (Date.now() < end && !(await exDetail(page, exId)).clocks.some((k) => k.templateCode === 'ref84.followup')) await page.waitForTimeout(5_000);
      await page.reload();
    }
    const form = m.getByTestId('ref-ex-test-form');
    await form.locator('#ex-test-kind').selectOption({ label: kind });
    await form.locator('#ex-test-leak').selectOption({ label: LOCATION });
    await form.locator('#ex-test-method').selectOption({ index: 1 });
    await form.locator('#ex-test-result').selectOption({ label: 'Held' });
    if (kind === 'Follow-up verification test') await form.locator('#ex-test-normal').check();
    await form.getByRole('button', { name: 'Record test' }).click();
    const tests = m.locator('section').filter({ has: page.getByRole('heading', { name: 'Verification tests', level: 2 }) });
    await expect(tests.getByRole('listitem').filter({ hasText: kind })).toContainText('Held');
  }
  expect((await exDetail(page, exId)).tests.filter((t) => t.status === 'held').length, 'both verification tests held (API)').toBeGreaterThanOrEqual(2);
}

/** The existing signing dialog (ww-sig-dialog): the password, then "Sign". */
async function signDialog(page: Page): Promise<void> {
  const dlg = page.getByRole('dialog');
  await expect(dlg).toBeVisible();
  const pw = dlg.locator('#sig-pw, #sig-secret').first();
  await pw.fill(devPassword());
  // Developer (R6 close, E2E finding): the click alone does not wait for the signature; the next step read the list before it landed. Wait for
  // the signature response, then for the dialog to close (no fixed wait)
  const signed = page.waitForResponse((r) => r.request().method() === 'POST' && /\/signatures(\?|$)/.test(new URL(r.url()).pathname + new URL(r.url()).search));
  await dlg.getByRole('button', { name: 'Sign', exact: true }).click();
  await signed;
  await expect(dlg).toBeHidden();
}

/**
 * Developer (F1448, the defect H8 reported is fixed): a saved and signed R5 form is clean, so the page's own navigation after the signature must
 * not be stopped by "Leave this page?". The spec now asserts the guard does not appear (it no longer clicks through it).
 */
// Run 14 R6 (Orchestrator R5 delta finding 3): no fixed wait per save. A listener installed with acceptUnload records every "Leave this page?"
// dialog the app shows (a DOM observer bound to the page) and every browser unload prompt; each test asserts the record is empty at its end.
const leaveGuards = new WeakMap<Page, string[]>();

async function recordLeaveGuards(page: Page): Promise<void> {
  const seen: string[] = [];
  leaveGuards.set(page, seen);
  await page.exposeFunction('__wwLeaveGuardSeen', (url: string) => { seen.push(url); });
  const observe = () => {
    const w = window as unknown as { __wwLeaveGuardSeen?: (u: string) => void; __wwLeaveObs?: boolean };
    if (w.__wwLeaveObs) return;
    w.__wwLeaveObs = true;
    const marked = new WeakSet<Element>();
    const scan = () => document.querySelectorAll('[role="alertdialog"]').forEach((el) => {
      if (marked.has(el) || !(el.textContent ?? '').includes('Leave this page?')) return;
      marked.add(el);
      w.__wwLeaveGuardSeen?.(location.href);
    });
    new MutationObserver(scan).observe(document.documentElement, { childList: true, subtree: true });
    scan();
  };
  await page.addInitScript(observe);
  await page.evaluate(observe);
}

/** F1448: no saved R5 form left a leave guard behind (asserted once, at the end of the test). */
function expectNoLeaveGuard(page: Page): void {
  expect(leaveGuards.get(page) ?? [], 'no "Leave this page?" dialog after a saved and signed R5 form').toEqual([]);
}

/** A browser beforeunload prompt (a full navigation away from a dirty R5 form) is accepted and recorded as the same known defect. */
async function acceptUnload(page: Page): Promise<void> {
  await recordLeaveGuards(page);
  page.on('dialog', (d) => {
    if (d.type() !== 'beforeunload') return;
    leaveGuards.get(page)?.push(`beforeunload at ${page.url()}`);
    // F1448: a saved R5 form raises no unload prompt; one that appears fails the test (accepted so the page can close)
    test.info().annotations.push({ type: 'defect', description: `beforeunload after a saved R5 form at ${page.url()}` });
    void d.accept();
    throw new Error(`beforeunload prompt after a saved R5 form at ${page.url()}`);
  });
}

/** The leak inspection form for the circuit dated today with the given methods; certification ticked when asked; saved and signed. */
async function inspectionForm(page: Page, applianceId: string, methods: string[], certify: boolean): Promise<void> {
  await page.goto(`/refrigerant/inspections/new?appliance=${applianceId}`);
  const form = main(page).getByTestId('ref-inspection-form');
  await form.locator('#li-date').fill(today());
  for (const m of methods) {
    await form.locator('#li-method').selectOption({ label: m });
    await form.getByRole('button', { name: 'Add method' }).click();
  }
  if (certify) await form.locator('#li-certified').check();
  await form.getByRole('button', { name: 'Save and sign' }).click();
  await signDialog(page);
}

// QA H8: GET /pack-records filters by type (and status, siteId, field/value), not by asset: the circuit's records are picked by assetId here
const inspections = async (page: Page, applianceId: string) =>
  items<PackRecord & { assetId?: string }>((await apiJson(page, 'GET', `/api/v1/pack-records?type=leak_inspection&pageSize=200`)).body).filter((r) => r.assetId === applianceId);

// ================================================================================================ 1. chained happy path

test('Run 14 R5 chain: follow-up pass -> start schedule at the test date -> leak inspection -> release refused before the window -> data package @demo', async ({ page, browser }) => {
  test.setTimeout(900_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  await ensureRefrigerantSite(page, browser, stamp); // idempotent API set-up (pack on, method, parameter set)
  await acceptUnload(page);
  const net = watch(page);
  const applianceId = await circuit(page, CIRCUIT, `AP5-${STAMP}`);

  // ---- R4 chain through the UI: the exceedance and a held follow-up test today ----
  await postExceeding(page, applianceId);
  const rows = await exceedances(page, applianceId);
  expect(rows.length, 'one exceedance record for the circuit (API)').toBe(1);
  const exId = rows[0].id;
  await passedFollowUp(page, exId);
  await net.check('/refrigerant/exceedances/:id (follow-up held)');

  // ---- REF-48: the start form suggests annual, the person signs; the instance activates AT the follow-up test date ----
  await page.goto(`/refrigerant/appliances/${applianceId}/inspections`);
  const m = main(page);
  await expect(m.getByTestId('ref-insp-panel')).toContainText('Not started');
  await m.getByRole('link', { name: 'Start schedule' }).click();
  await expect(page).toHaveURL(new RegExp(`/refrigerant/appliances/${applianceId}/inspections/start$`));
  const start = m.getByTestId('ref-insp-start');
  await start.locator('#insp-exceedance').selectOption({ value: exId });
  await start.locator('#insp-followup').selectOption({ index: 1 });
  await expect(start.getByTestId('ref-insp-suggested')).toContainText(/annual/i);
  await expect(start.locator('#insp-band')).toHaveValue('annual');
  await start.getByRole('button', { name: 'Save and sign' }).click();
  await signDialog(page);
  await expect(page).toHaveURL(new RegExp(`/refrigerant/appliances/${applianceId}/inspections$`));
  const s1 = await schedule(page, applianceId);
  expect(s1.state, 'the schedule is active (API)').toBe('active');
  expect(s1.band, 'the band is annual (API)').toBe('annual');
  expect(s1.followUpTestDate, 'the follow-up test date is today (API)').toBe(today());
  const panel = m.getByTestId('ref-insp-panel');
  await expect(panel).toContainText('Active');
  await expect(panel).toContainText(s1.followUpTestDate!);
  await expect(panel).toContainText(s1.nextDue!);
  await expect(panel).toContainText('continues while the appliance is mothballed');
  expect(await m.innerText()).not.toMatch(/\bcompliant\b|\bcertified\b|approved by (the )?EPA/i);
  await net.check('/refrigerant/appliances/:id/inspections (started)');

  // ---- REF-49: a leak inspection through the form (detector, certification ticked, signed); the next due moves to today + 12 months ----
  await m.getByRole('link', { name: 'Record inspection' }).click();
  await inspectionForm(page, applianceId, ['Electronic leak detector'], true);
  const done = (await inspections(page, applianceId)).filter((r) => r.status === 'final');
  expect(done.length, 'one final (locked) leak inspection for the circuit (API)').toBe(1);
  const s2 = await schedule(page, applianceId);
  expect(s2.lastInspection, 'the last inspection is today (API)').toBe(today());
  await page.goto(`/refrigerant/appliances/${applianceId}/inspections`);
  await expect(panel).toContainText(s2.nextDue!);
  await net.check('/refrigerant/inspections/new (signed)');

  // ---- REF-48-AC3: the release before the window is refused in words naming the window end; nothing changed (API) ----
  await m.getByRole('link', { name: 'Release' }).click();
  const rel = m.getByTestId('ref-insp-release');
  await expect(rel.getByTestId('ref-insp-evidence').getByRole('row')).not.toHaveCount(0);
  await rel.locator('#rel-attest').check();
  await rel.locator('#rel-reason').fill(`Reviewed the results with the coordinator ${STAMP}`);
  net.allow('POST', /\/api\/v1\/pack-records$/, [403]); // the deliberate refusal below (the release verb is not held)
  await rel.getByRole('button', { name: 'Save and sign' }).click();
  // QA H8: Avery (Administrator) does not hold refrigerant.release_schedule (sensitive, kept out of the all-areas grant, M245/F1410) and no
  // shipped role template grants it, so the release record is refused at save, before any signature, with the window end in the same words;
  // the window-only refusal of a holder of the verb is integration REF48_AC3 (reported to the Developer as a finding)
  await expect(m.getByTestId('ref-rel-error')).toContainText('release_schedule');
  await expect(page.getByRole('dialog')).toHaveCount(0);
  const s3 = await schedule(page, applianceId);
  await expect(m.getByTestId('ref-rel-error')).toBeVisible();
  const windowEnd = (await apiJson<{ window?: { end?: string } }>(page, 'GET', `/api/v1/assets/${applianceId}/inspection-schedule`)).body.window?.end ?? '';
  expect(windowEnd, 'the window end is stated (API)').toMatch(/^\d{4}-\d{2}-\d{2}$/);
  await expect(m.getByTestId('ref-rel-error')).toContainText(windowEnd);
  expect(s3.state, 'the schedule is still active (API)').toBe('active');
  expect(s3.instanceId, 'the same instance (API)').toBe(s1.instanceId);

  // ---- REF-56: the data package of the start record: index.html, package.json, package.csv; never a PDF ----
  const pkg = await apiWrite<{ id: string }>(page, 'POST', '/api/v1/exports', {
    kind: 'record_packet', entityType: 'data_package', packetKind: 'data_package', entityId: s1.startRecordId, packRecordId: s1.startRecordId, formats: ['readable', 'electronic'], cover: true,
  }, opId());
  expect(pkg.status, `request the data package (API): ${JSON.stringify(pkg.body)}`).toBeLessThan(300);
  await net.check('/refrigerant/appliances/:id/inspections/release (refused)');
  await narrate(page, 'Refrigerant step 5, the inspection schedule', `${CIRCUIT}: the follow-up test held today, the annual schedule started at that date (next due ${s1.nextDue}), one leak inspection recorded, and a release before ${windowEnd} was refused with nothing changed.`);
  expectNoLeaveGuard(page);
});

// ================================================================================================ 2. negative: the certification statement is required

test('Run 14 R5 negative: a leak inspection without the certification statement is refused at signing and stays draft', async ({ page, browser }) => {
  test.setTimeout(300_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  await ensureRefrigerantSite(page, browser, stamp); // self-sufficient: never depends on the chain or on project order
  await acceptUnload(page);
  const applianceId = await circuit(page, `${CIRCUIT} neg`, `AP5N-${STAMP}`);
  await inspectionForm(page, applianceId, ['Electronic leak detector'], false);
  await expect(main(page).getByTestId('ref-li-error')).toContainText(/certif|inspected_all_visible_accessible/i); // the statement field (its code is shown, not its label: reported)
  const recs = await inspections(page, applianceId);
  expect(recs.every((r) => r.status !== 'final'), 'no final leak inspection exists for the circuit (out-of-band API read)').toBe(true);
  for (const r of recs) expect((await record(page, r.id)).status, 'the record stays draft (API)').toBe('draft');
  expectNoLeaveGuard(page);
});
