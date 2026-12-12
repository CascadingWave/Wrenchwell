import { Browser, Page, expect, test } from '@playwright/test';
import { devPassword, signIn } from './support';
import { xsrf } from './support-r2a';
import { firstSite } from './support-r2b';
import { ADMIN, opId } from './support-run5a';
import { narrate } from './support-demo';

// Run 13b (F1521, F1531; R4 spec section 10, the demo contract): the Healthcare walkthrough. It is the demo the orchestrator records at Gate 5 and the
// smoke test of the pack; it runs against a FRESH database after migrations and seed-dev, serially, as one chain. Every request it makes through
// call() and every API response a page receives is counted per step; a 4xx or 5xx is expected only when the step NAMES it (named negatives N1..N8,
// added by the rounds that build them); anything else, a console error or an unhandled page error is an unexpected failure and the test ends with
// "unexpected failures: 0" or fails. Synthetic data only: no patient information anywhere (HR29). The product records, calculates and reminds; no
// screen the script visits may say compliant, complies, compliance status or passed survey (HR27). No external host is called (PLT-04).
// Rounds: R1 steps 1 and 2 (pack on with the notice, a life-safety asset asked for its flag, the person sets it, the emergency supply marking and
// its report). R2 to R4 append their steps (impairment, doors, plans, agency, packet, auditor, switch-off) to this file.

test.describe.configure({ mode: 'serial' });
test.use({ actionTimeout: 15_000 });

const stamp = Date.now().toString(36);
const PACK = 'healthcare';
const NOTICES = [{ code: 'healthcare_applicability', version: 1 }];
const FORBIDDEN = /\bcompliant\b|\bcomplies\b|compliance status|passed survey/i;
const items = <T>(b: unknown): T[] => (Array.isArray(b) ? (b as T[]) : ((b as { items?: T[] })?.items ?? []));

type StepRow = { step: number; name: string; requests: number; failedExpected: number; failedUnexpected: number; notes: string[] };
let current: StepRow = { step: 0, name: 'set-up (sign-in)', requests: 0, failedExpected: 0, failedUnexpected: 0, notes: [] };
const table: StepRow[] = [current];

function begin(step: number, name: string): void {
  current = { step, name, requests: 0, failedExpected: 0, failedUnexpected: 0, notes: [] };
  table.push(current);
}

/** Counts every API response a page receives; console errors (other than the resource-load line of a counted response) and page errors are failures. */
function track(page: Page): void {
  page.on('response', (r) => {
    if (!new URL(r.url()).pathname.startsWith('/api/')) return;
    current.requests += 1;
    if (r.status() >= 400) {
      current.failedUnexpected += 1;
      current.notes.push(`${r.request().method()} ${new URL(r.url()).pathname} ${r.status()}`);
    }
  });
  page.on('console', (m) => {
    if (m.type() !== 'error' || /Failed to load resource/.test(m.text())) return;
    current.failedUnexpected += 1;
    current.notes.push(`console error: ${m.text().slice(0, 160)}`);
  });
  page.on('pageerror', (e) => {
    current.failedUnexpected += 1;
    current.notes.push(`unhandled: ${e.message.slice(0, 160)}`);
  });
}

type Res<T> = { status: number; body: T };

/** One counted API call through the page's session. A status >= 400 is expected only when it equals opts.expect (a NAMED negative step). */
async function call<T = unknown>(page: Page, method: 'GET' | 'POST' | 'PUT', url: string, data?: unknown, opts: { op?: string; expect?: number } = {}): Promise<Res<T>> {
  const headers: Record<string, string> = { ...(await xsrf(page)) };
  if (opts.op) headers['X-Client-Operation-Id'] = opts.op;
  const res = await page.request.fetch(url, { method, data, headers });
  const text = await res.text();
  current.requests += 1;
  if (res.status() >= 400) {
    if (res.status() === opts.expect) current.failedExpected += 1;
    else {
      current.failedUnexpected += 1;
      current.notes.push(`${method} ${url.split('?')[0]} ${res.status()}`);
    }
  } else if (opts.expect) {
    current.failedUnexpected += 1;
    current.notes.push(`${method} ${url.split('?')[0]} answered ${res.status()}, the named negative expected ${opts.expect}`);
  }
  let body: unknown = null;
  try { body = text ? JSON.parse(text) : null; } catch { body = text; }
  return { status: res.status(), body: body as T };
}

/** HR27: no screen the script visits says compliant, complies, compliance status or passed survey. */
async function wording(page: Page): Promise<void> {
  expect(await page.locator('body').innerText(), `forbidden wording on ${page.url()}`).not.toMatch(FORBIDDEN);
}

type Lookups = { classes: { id: string; label: string; active: boolean }[]; locations: { id: string; siteId: string; open: boolean; label?: string }[] };

const asset = (page: Page, body: Record<string, unknown>) => call<{ id: string }>(page, 'POST', '/api/v1/assets', {
  id: null, parentAssetId: null, description: null, manufacturer: null, model: null, serialNumber: null, criticalityLevelId: null, safetyCritical: false, installDate: null,
  purchaseDate: null, purchaseCost: null, replacementValue: null, supplierName: null, catchAll: false, quickCreate: false,
  acknowledgedWarnings: ['similar_name', 'duplicate_serial', 'naming_convention', 'parent_other_location'], clientTime: null, deviceId: null, ...body,
}, { op: opId() });

test('Run 13b walkthrough: Healthcare pack on -> life-safety asset and flag -> emergency supply marking, zero unexpected failures @demo', async ({ page, browser }: { page: Page; browser: Browser }) => {
  void browser;
  test.setTimeout(900_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  track(page);
  const site = await firstSite(page);
  const get = (u: string) => call(page, 'GET', u);

  // ================================================================ 1. pack on with the notice (HCF-06, HCF-07)
  begin(1, 'Healthcare pack on with the applicability notice');
  const packs = items<{ packId: string; code: string; sites?: { siteId: string; state: string; effective?: boolean }[] }>((await get('/api/v1/packs/switches')).body);
  const pack = packs.find((p) => p.code === PACK);
  expect(pack, 'the healthcare pack is loaded').toBeTruthy();
  // Run 17 R1 (FX17-7, F1933): "already on" is the pack's effective state at the site, not the presence of its class (adopted content stays
  // after another spec switched the pack on and off again)
  if (!pack!.sites?.find((s) => s.siteId === site.id)?.effective) {
    const on = await call(page, 'POST', `/api/v1/packs/${pack!.packId}/switch`,
      { scope: 'site', siteId: site.id, state: 'on', reason: `Hospital wing live (walkthrough ${stamp})`, noticeConfirmations: NOTICES }, { op: opId() });
    expect(on.status, `the administrator switches the pack on with the notice confirmed: ${JSON.stringify(on.body)}`).toBeLessThan(300);
  }
  await page.goto('/healthcare/notice');
  await expect(page.getByRole('heading', { name: 'Healthcare applicability notice' })).toBeVisible();
  // the notice in force is read per site: the site switcher names North Plant
  const switcher = page.getByRole('combobox', { name: 'Site' });
  const npLabel = (await switcher.locator('option').allTextContents()).find((t) => t.startsWith(site.name)) ?? site.name;
  await switcher.selectOption({ label: npLabel });
  await expect(page.getByText('Whether a requirement applies to a building is for your counsel or life-safety officer to decide.')).toBeVisible();
  await expect(page.getByTestId('hcf-no-frequency')).toBeVisible();
  await wording(page);
  await narrate(page, 'Healthcare 1, the pack is on', `The Healthcare pack is on for ${site.name}. Its notice says the pack ships structure only; the licensee owns every frequency.`);

  // ================================================================ 2. a life-safety asset asked for its flag; the person sets it; a supply marking (HCF-11, 12, 17)
  begin(2, 'Life-safety asset, its flag set by a person, an emergency supply marking');
  const lookups = (await get('/api/v1/assets/lookups')).body as Lookups;
  const sprinkler = lookups.classes.find((c) => c.label === 'Sprinkler system' && c.active);
  expect(sprinkler, 'the switch-on provisioned the Sprinkler system class').toBeTruthy();
  const loc = lookups.locations.find((l) => l.siteId === site.id && l.open) ?? lookups.locations[0];
  const made = await asset(page, { name: `Sprinkler riser A ${stamp}`, classId: sprinkler!.id, locationId: loc.id, tag: `SPR-A-${stamp}`, quickCreate: true });
  expect(made.status, `the riser is saved without the flag (never refused): ${JSON.stringify(made.body)}`).toBeLessThan(300);
  const riser = made.body.id;
  const unflagged = async () => items<{ assetId: string }>((await get(`/api/v1/reports/hcf_life_safety_unflagged/rows?siteId=${site.id}`)).body);
  expect((await unflagged()).some((r) => r.assetId === riser), 'the riser is listed as asked for the life-safety flag').toBe(true);
  await page.goto('/reports/compliance/hcf_life_safety_unflagged');
  await expect(page.getByText(`SPR-A-${stamp}`)).toBeVisible();
  await wording(page);
  const flagged = await call(page, 'POST', `/api/v1/assets/${riser}/flags`, { code: 'healthcare.life_safety', note: 'Set by the life-safety officer' }, { op: opId() });
  expect(flagged.status, `the person sets the life-safety flag: ${JSON.stringify(flagged.body)}`).toBeLessThan(300);
  expect((await unflagged()).some((r) => r.assetId === riser), 'the riser is no longer asked for the flag').toBe(false);
  const marking = await call<{ id: string }>(page, 'POST', '/api/v1/pack-records', {
    recordTypeCode: 'hcf_emergency_supply', siteId: site.id, locationNodeId: loc.id, title: 'Emergency supply marking',
    fields: { supply: 'yes', source_asset: null, battery_lamp: null, note: 'Marked by the walkthrough' },
  }, { op: opId() });
  expect([200, 201, 409], `the marking of the location (409 when an earlier run marked it): ${JSON.stringify(marking.body)}`).toContain(marking.status);
  if (marking.status === 409) { current.failedUnexpected -= 1; current.failedExpected += 1; current.notes.push('the location was marked by an earlier run (409 record_exists)'); }
  await page.goto('/reports/compliance/hcf_emergency_supply');
  await expect(page.getByText('supply source missing').first()).toBeVisible();
  await wording(page);
  await narrate(page, 'Healthcare 2, the life-safety flag and a marking', 'A riser saved without the flag is listed until a person sets it; a location marked "yes" with no source asset reads "supply source missing", per the customer\'s own marking.');

  // ================================================================ 3. an impairment over the limit, its response and restoration (HCF-19 to HCF-25)
  begin(3, 'Impairment opened, response recorded, restored after more than the limit');
  const now = Date.now();
  const startAt = new Date(now - (10 * 3600 + 60) * 1000).toISOString(); // shut down 10 h 1 min ago (synthetic)
  const opened = await call<{ id: string; limitHours: number }>(page, 'POST', '/api/v1/healthcare/impairments', {
    siteId: site.id, locationNodeId: loc.id, systemAssetId: riser, systemLabel: null, startAt, reason: 'Sprinkler riser valve replaced (synthetic demo)',
    lateReason: 'Entered after the shift (demo)', clientCapturedAt: null, clientRecordKey: `walk-${stamp}`,
  }, { op: opId() });
  expect(opened.status, `the life-safety officer opens the impairment: ${JSON.stringify(opened.body)}`).toBeLessThan(300);
  const imp = opened.body.id;
  const me = ((await get('/api/v1/auth/me')).body as { user: { id: string } }).user.id;
  const responded = await call(page, 'POST', `/api/v1/healthcare/impairments/${imp}/responses`, {
    choice: 'evacuated', decidedBy: me, carriedOutBy: me, occurredAt: new Date(now - 9 * 3600 * 1000).toISOString(), lateReason: 'Entered after the shift (demo)', clientCapturedAt: null,
  }, { op: opId() });
  expect(responded.status, `the response is recorded: ${JSON.stringify(responded.body)}`).toBeLessThan(300);
  const restored = await call<{ overLimit: boolean; elapsedMinutes: number }>(page, 'POST', `/api/v1/healthcare/impairments/${imp}/restoration`, {
    restoredAt: new Date(now).toISOString(), testNote: 'Flow test by the licensee (synthetic)', lateReason: null, clientCapturedAt: null,
  }, { op: opId() });
  expect(restored.status, `the restoration is recorded: ${JSON.stringify(restored.body)}`).toBeLessThan(300);
  expect(restored.body.overLimit, 'more than the limit, judged on the entered instants').toBe(true);
  await page.goto(`/healthcare/impairments/${imp}`);
  await expect(page.getByTestId('hcf-over')).toHaveText('Yes');
  await expect(page.getByTestId('hcf-response')).toHaveText('Building or portion evacuated');
  await wording(page);
  await narrate(page, 'Healthcare 3, an impairment over the limit', 'The riser was shut down 10 hours 1 minute before it was restored: more than the limit, judged on the times entered. The product records it; it does not judge the response.');

  // ================================================================ 4. named negatives: the repairer cannot sign (N1); a key cannot record (N2) (HCF-24, HCF-49)
  begin(4, 'Named negatives N1 (repairer signs) and N2 (an API key records)');
  // N1 on the remote on-call path, which refuses the repairer first (F1549: the slot path asks for the linked test before it reaches separation)
  const n1 = await call(page, 'POST', `/api/v1/healthcare/impairments/${imp}/sign-remote`,
    { method: 'phone', reason: 'Only person on shift tonight', at: new Date(now).toISOString(), password: devPassword() }, { op: opId(), expect: 403 });
  current.notes.push(`N1 the person who recorded the restoration signs: ${n1.status}`);
  // N2: a key minted for this run (healthcare.create only, the value held in memory and never printed), used without the session, then revoked
  const accounts = items<{ id: string; name: string }>((await get('/api/v1/service-accounts?search=Meter')).body);
  const gateway = accounts.find((a) => a.name === 'Meter gateway');
  if (gateway) {
    const minted = await call<{ id: string; key: string }>(page, 'POST', `/api/v1/service-accounts/${gateway.id}/keys`,
      { label: `walkthrough ${stamp}`, scopes: null, expiresOn: new Date(now + 7 * 86400000).toISOString().slice(0, 10) }, { op: opId() }); // the account's own scopes
    const keyless = await (await import('@playwright/test')).request.newContext({ baseURL: process.env['WW_E2E_BASE_URL'] });
    const res = await keyless.fetch(`/api/v1/healthcare/impairments/${imp}/restoration`, {
      method: 'POST', headers: { 'X-Api-Key': minted.body.key, 'X-Client-Operation-Id': opId() }, data: { restoredAt: new Date(now).toISOString() },
    });
    current.requests += 1;
    const code = ((await res.json().catch(() => ({}))) as { code?: string }).code ?? 'forbidden';
    current.notes.push(`N2 an API key records a restoration: ${res.status()} ${code}`);
    if (res.status() === 403) current.failedExpected += 1;
    else current.failedUnexpected += 1;
    await keyless.dispose();
    await call(page, 'POST', `/api/v1/service-accounts/${gateway.id}/keys/${minted.body.id}/revoke`, { reason: 'Walkthrough key, no longer needed' }, { op: opId() });
  } else current.notes.push('N2 skipped: no Meter gateway service account in the seed');
  await narrate(page, 'Healthcare 4, who may sign', 'The person who recorded the restoration is refused the sign-off; an API key cannot record a restoration. A different person signs after the linked test (round 4 of the demo).');

  // ================================================================ 5. a door with roller latch, flagged in bulk by a person, listed as a door exception (HCF-30, HCF-32, HCF-33)
  begin(5, 'Door with roller latch, corridor flag set in bulk, listed in door exceptions');
  const lookups5 = (await get('/api/v1/assets/lookups')).body as Lookups;
  const doorClass = lookups5.classes.find((c) => c.label === 'Door' && c.active);
  expect(doorClass, 'the switch-on provisioned the Door class').toBeTruthy();
  const door = await asset(page, {
    name: `Door D-114 ${stamp}`, classId: doorClass!.id, locationId: loc.id, tag: `D-114-${stamp}`, quickCreate: true,
    attributes: [{ code: 'door_hardware_type', value: 'roller_latch' }],
  });
  expect(door.status, `the door is saved with its recorded hardware: ${JSON.stringify(door.body)}`).toBeLessThan(300);
  const bulk = await call<{ counts: { set: number } }>(page, 'POST', '/api/v1/assets/pack-flags/bulk',
    { flagCode: 'hcf_door_corridor', set: true, assetIds: [door.body.id], reason: 'Corridor door survey, east wing (synthetic)' }, { op: opId() });
  expect(bulk.body.counts?.set, `the corridor flag is set by a person: ${JSON.stringify(bulk.body)}`).toBe(1);
  const detail = (await get(`/api/v1/assets/${door.body.id}`)).body as { valueCheckFindings?: { code: string }[] };
  expect((detail.valueCheckFindings ?? []).some((f) => f.code === 'prohibited_hardware'), 'the finding is derived on read').toBe(true);
  const doorRows = items<{ assetId: string; exceptionKinds: string[] }>((await get(`/api/v1/reports/hcf.door_exceptions/rows?siteId=${site.id}`)).body);
  expect(doorRows.some((r) => r.assetId === door.body.id && r.exceptionKinds.includes('prohibited_hardware')), 'the door is a door exception').toBe(true);
  await page.goto(`/assets/${door.body.id}`);
  await expect(page.getByTestId('value-check-findings')).toBeVisible();
  await wording(page);
  await narrate(page, 'Healthcare 5, a door exception', 'A corridor door with a roller latch recorded is listed as a door exception. The product shows the recorded facts; your life-safety officer decides what to do, and can open a work order from the finding.');

  // ================================================================ summary
  const unexpected = table.reduce((n, r) => n + r.failedUnexpected, 0);
  for (const r of table) console.log(`step ${r.step} ${r.name}: requests ${r.requests}, expected failures ${r.failedExpected}, unexpected ${r.failedUnexpected}${r.notes.length ? ' (' + r.notes.join('; ') + ')' : ''}`);
  console.log(`requests ${table.reduce((n, r) => n + r.requests, 0)}, named negatives hit ${table.reduce((n, r) => n + r.failedExpected, 0)}, unexpected failures: ${unexpected}`);
  expect(unexpected, 'unexpected failures: 0').toBe(0);
});
