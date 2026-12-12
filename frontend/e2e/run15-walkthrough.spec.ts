import { existsSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { APIRequestContext, Browser, BrowserContext, Page, expect, request as pwRequest, test } from '@playwright/test';
import { freshCode, operatorKeyFile, required, signIn, stateFile, totp, answeredOk } from './support';
import { xsrf } from './support-r2a';
import { opId } from './support-run5a';
import { demoDir, demoNote, demoOn, narrate } from './support-demo';

/*
 * Run 15 walkthrough: Regulated records pack (R1 to R4) and Food pack (R5 to R8) in ONE organization, steps D1 to D25 of the demo contract
 * (docs/prebuild/FunctionalSpec_Wrenchwell_PackD_R8_RecordsRetentionPacketReports_v1.md section 15; Podium2_Demo_Mode_Standard v1.6).
 *
 * HOW TO RUN (from a fresh, run-scoped database; rule 16):
 *   1. Desktop starts the Developer stack on a NEW database name (web 4471, API 5472, Worker 5473), API first and its /healthz awaited, Worker
 *      second, then the production build served static with the API proxied (scripts/serve-static.mjs; never ng serve).
 *   2. Packs and content are loaded by the product's own loader (the stack bootstrap / load-packs). Nothing in this spec uses SQL (rule 7).
 *   3. powershell.exe -File scripts\dev\run15-e2e.ps1 -Database <run-scoped name, e.g. wrenchwell_run15_demo_20261201> -SkipSeed
 *      (or without -SkipSeed plus -SecretsDir and -SuperPasswordFile to run seed-dev first; this spec needs no dev seed, only the operator).
 *      The runner requires WW_E2E_OPERATOR_EMAIL, WW_E2E_OPERATOR_PASSWORD_FILE, WW_E2E_PASSWORD_FILE, WW_E2E_STATE_DIR and sets
 *      WW_E2E_BASE_URL to http://127.0.0.1:4471 when unset. Narrated output: set WW_DEMO_OUT (outside the repo); cards are held for the
 *      Cadence v2 times only when it is set. Watch run: WW_E2E_SLOWMO=250 and --headed.
 *   4. The run writes requests.json (every request: step, who, method, route, status, code, named negative) and timing.json (step and card
 *      records plus computed silent-gap records) to WW_DEMO_OUT/<stamp>/ or WW_E2E_STATE_DIR/run15-walkthrough/<stamp>/.
 *   The organizations "Cedar Valley Foods" and "Bravo" are provisioned through the operator API; a second run on the same database fails on the
 *   duplicate name (use a fresh database, as the contract says).
 *
 * PASS RULE: every response is 2xx or 3xx except the named negatives below, each matched by method, route, status and code and each seen
 * exactly once; any other 4xx/5xx (browser or script), console error or page error fails the run. A 401 on a scripted sign-in is a failure.
 *
 * REVIEW TABLE (rule 4): where the built code or the product differs from the contract text, the built behaviour wins and is listed here.
 * | Contract                                   | Built / scripted                                                                                  | Source        |
 * |--------------------------------------------|---------------------------------------------------------------------------------------------------|---------------|
 * | N1 same person second slot "code per R2"   | 403 signature_separation_of_duties                                                                | R2, PackRecordService |
 * | N2 edit after signature 409 record_sealed* | 409 record_sealed_regulated (all slots signed; one slot signed answers 409 record_partially_signed) | F1604, layout sealed_edit_answer |
 * | N3 service account 403 regulated_action_person_only (sign and create) | create: 403 regulated_action_person_only; sign: plain 403 with no code (the sign route needs pack_records.sign, which no machine scope can hold) | PD10, R4 |
 * | N4 API key flag 403 protected_attribute_person_only | as contract (POST /assets/{id}/flags)                                                       | F1617, R5 |
 * | N5 late entry "layout late code"           | calibration: 422 late_reason_required (field extension.lateReason; workorders late margin). Food record layouts use occurrence_late_reason_required | R6, F1685 |
 * | N6 return without pass 409                 | 409 return_requires_calibration (POST /assets/{id}/status in_service)                             | F1616 |
 * | N7 API key approve 403 regulated_action_person_only | as contract; plus N7b wrong-class user (staff Auditor) approve: plain 403; plus N7c API key on the retention-anchoring attribute use_discontinued_on: 403 attribute_protected_actor (no person guard is built on the retention proposal route) | F1690, F1707 |
 * | N8 external export 403                     | 403 generic forbidden body (no code) on POST /exports                                             | FDA-51 |
 * | N9 regulated row: dry-run row error        | as contract: outcome error, message text starts regulated_type_not_importable (HTTP 200)          | FDA-53 |
 * | N10 cross-org 404 same body as unknown id  | 404 urn:wrenchwell:problem:not-found; compared without traceId; unknown-id controls are N10c/N10d  | tenant isolation |
 * | N11 switch off blocked 409 with the list   | 409 pack_switch_blocked, items[] of open_regulated_record / open_review_task                      | F1708, F1709 |
 * | D1 switch on in the UI                     | API with the notice confirmed (the UI sends once without confirmation and gets a designed 422 notice_confirmation_required, which would break zero failed requests); the UI shows the pack card, the banner and the settings | packs.ts send() |
 * | D2 per-type signature level              | raised to part11 effective TOMORROW: the Food switch-on writes the pack default row ("simple") dated today and levels are unique per type and date (409 signature_level_exists for a same-day raise) | PackContentMaterializer.EnsureDefaultLevelAsync, uq_record_type_signature_level_date |
 * | D15 7 working days, citation, unverified  | the task view (/reviews/{id}) shows the count "+ 7 working days"; the citation with "unverified" is the clock template food.review_7wd (/clocks/templates/{id}, field ct-cit), shown by Elena | rvw-detail, clk-template-form |
 * | D3 "maintenance record"                    | regulated_records ships no maintenance type; the record is a Food corrective action (two slots: decision recorded by, verified by). Food is therefore switched on in prep; D9 shows it | content |
 * | D8 content_changed in a test copy          | NOT scripted: a changed signed copy can only be produced by SQL (rule 7 forbids it); covered by Run15R3 integration tests. D8 shows the bulk run with mismatchCount 0 | Run15R3Support |
 * | D12 Tom scans and records                  | scan landing in the UI; the calibration body (points, extension) is posted by Tom through the API; the record screen shows formula and result | cal-record.ts |
 * | D14 "failed step" offers the draft         | the out-of-tolerance calibration of D13 is the source (draft-from sourceKind calibration); Aisha records the decision and signs slot 1; the record stays open for D24 (the closed-record addendum is shown at D5) | R7 |
 * | D20 export                                 | the export CSV is requested by Ravi (staff Auditor holds reports.export); Aisha reads the eight definitions on screen | baseline roles |
 * | D21 tap count / scan to complete           | the floor list is shown and the taps from the list to the work screen are counted against food.floor_tap_target; completing by scan is not scripted (no fixed contract number) | FDA-55 |
 * | D21 Tom's floor item (G4 walk 3)          | prep gives Tom one Food job: an approved work order on Filler line 2 assigned to him (the filler takes the food-contact flag at D11), so the list holds at least one item and the tap is counted | FoodFloorService (a) |
 * | Operator prep (G4 walk 3)                 | the operator signs in through the operator API (GET /auth/xsrf, sign-in, enrol or code) on the page's request context; no console page is loaded, so the sign-in screen's signed-out session probe (a 401) is never made | operator sign-in.ts |
 * | D22 adequacy records stamped               | retire is scripted; the stamp is written by the Worker's retention pass and is read back only when present (noted, not failed) | FDA-50 |
 * | People                                     | Elena is the provisioned first administrator; Tom (Technician), Aisha (Supervisor/Approver), Sam (Administrator), Ravi (Read-only/Auditor) are invited; Tom and Aisha get the custom role "Food line signer" after their identity attestation; Ravi's external account is a second account "Ravi Menon (external)" | PD13, F1640 |
 * Demo profile overrides (rule 26) are set by the launcher, never here; this spec reads none.
 */

test.describe.configure({ mode: 'serial' });
test.use({ actionTimeout: 20_000 });

// ------------------------------------------------------------------------------------------------ constants
const stamp = Date.now().toString(36);
const TZ = 'America/Chicago';
const ORG_NAME = 'Cedar Valley Foods';
const ORG_CODE = `cedar-valley-${stamp}`;
const BRAVO_NAME = 'Bravo';
const BRAVO_CODE = `bravo-${stamp}`;
const SITE_NAME = 'Plant 1';
const SITE_CODE = 'P1';
const RR = 'regulated_records';
const FOOD = 'food';
const CA = 'fda_corrective_action';
const RR_NOTICES = [{ code: 'regulated_records.scope', version: 1 }];
const FOOD_NOTICES = [{ code: 'food_applicability', version: 1 }];
const FORBIDDEN = /\bcompliant\b|\bcertified\b|audit ready/i;
const UNKNOWN_ID = '00000000-0000-7000-8000-000000000000';
const SIGNER_PERMISSIONS = ['pack_records.view', 'pack_records.create', 'pack_records.edit', 'pack_records.sign', 'food.view', 'reviews.view',
  'inventory.view', 'inventory.create', 'inventory.edit', 'assets.view', 'reports.view'];
const EXTERNAL_PERMISSIONS = ['pack_records.view', 'inventory.view', 'assets.view'];
const CADENCE = { OPEN_MS: 8_000, CARD_MS: 5_000, SWITCH_MS: 3_000, CLOSE_MS: 10_000, TAIL_MS: 2_000, MAX_SILENT_MS: 2_000 };
const items = <T>(b: unknown): T[] => (Array.isArray(b) ? (b as T[]) : ((b as { items?: T[] })?.items ?? []));

/** Business dates in the product time zone, never UTC (rule 18). */
function businessDate(offsetDays = 0): string {
  return new Intl.DateTimeFormat('en-CA', { timeZone: TZ, year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date(Date.now() + offsetDays * 86_400_000));
}
/** A site-local wall time as an ISO instant with the zone offset of that date (e.g. 2026-11-30T06:00:00-06:00). */
function siteInstant(date: string, hhmm: string): string {
  const noon = new Date(`${date}T12:00:00Z`);
  const off = new Intl.DateTimeFormat('en-US', { timeZone: TZ, timeZoneName: 'longOffset' }).formatToParts(noon).find((p) => p.type === 'timeZoneName')?.value ?? 'GMT-06:00';
  const m = /GMT([+-]\d{2}):?(\d{2})?/.exec(off);
  return `${date}T${hhmm}:00${m ? `${m[1]}:${m[2] ?? '00'}` : '-06:00'}`;
}

// ------------------------------------------------------------------------------------------------ named negatives (matched by method + route + status + code)
type Neg = { id: string; step: string; method: string; route: RegExp; status: number; code: string | null; what: string; seen: number };
const NEGATIVES: Neg[] = [
  { id: 'N1', step: 'D4', method: 'POST', route: /^\/api\/v1\/pack-records\/[0-9a-f-]+\/signatures$/, status: 403, code: 'signature_separation_of_duties', what: 'the earlier signer signs slot 2', seen: 0 },
  { id: 'N2', step: 'D5', method: 'PATCH', route: /^\/api\/v1\/pack-records\/[0-9a-f-]+$/, status: 409, code: 'record_sealed_regulated', what: 'edit after signature', seen: 0 },
  { id: 'N3a', step: 'D6', method: 'POST', route: /^\/api\/v1\/pack-records\/[0-9a-f-]+\/signatures$/, status: 403, code: null, what: 'an API key signs', seen: 0 },
  { id: 'N3b', step: 'D6', method: 'POST', route: /^\/api\/v1\/pack-records$/, status: 403, code: 'regulated_action_person_only', what: 'an API key creates a regulated record', seen: 0 },
  { id: 'N4', step: 'D11', method: 'POST', route: /^\/api\/v1\/assets\/[0-9a-f-]+\/flags$/, status: 403, code: 'protected_attribute_person_only', what: 'an API key sets the food-contact flag', seen: 0 },
  { id: 'N5', step: 'D12', method: 'POST', route: /^\/api\/v1\/inventory\/calibration$/, status: 422, code: 'late_reason_required', what: 'late calibration entry without a reason', seen: 0 },
  { id: 'N6', step: 'D13', method: 'POST', route: /^\/api\/v1\/assets\/[0-9a-f-]+\/status$/, status: 409, code: 'return_requires_calibration', what: 'return to service without a passing calibration', seen: 0 },
  { id: 'N7a', step: 'D16', method: 'POST', route: /^\/api\/v1\/inventory\/calibration\/[0-9a-f-]+\/approve$/, status: 403, code: 'regulated_action_person_only', what: 'an API key approves a calibration', seen: 0 },
  { id: 'N7b', step: 'D16', method: 'POST', route: /^\/api\/v1\/inventory\/calibration\/[0-9a-f-]+\/approve$/, status: 403, code: null, what: 'a wrong-class user approves a calibration', seen: 0 },
  { id: 'N7c', step: 'D16', method: 'POST', route: /^\/api\/v1\/assets\/[0-9a-f-]+\/attributes\/use_discontinued_on$/, status: 403, code: 'attribute_protected_actor', what: 'an API key sets the retention anchor', seen: 0 },
  { id: 'N8', step: 'D18', method: 'POST', route: /^\/api\/v1\/exports$/, status: 403, code: null, what: 'the external auditor exports', seen: 0 },
  { id: 'N9', step: 'D19', method: 'POST', route: /^\/api\/v1\/imports\/[0-9a-f-]+\/dry-run$/, status: 200, code: 'regulated_type_not_importable', what: 'a regulated type row is refused in the dry run', seen: 0 },
  { id: 'N10a', step: 'D23', method: 'GET', route: /^\/api\/v1\/pack-records\/[0-9a-f-]+$/, status: 404, code: null, what: 'Bravo reads a Cedar Valley record', seen: 0 },
  { id: 'N10b', step: 'D23', method: 'GET', route: /^\/api\/v1\/assets\/[0-9a-f-]+$/, status: 404, code: null, what: 'Bravo reads a Cedar Valley instrument', seen: 0 },
  { id: 'N10c', step: 'D23', method: 'GET', route: /^\/api\/v1\/pack-records\/[0-9a-f-]+$/, status: 404, code: null, what: 'unknown record id (control)', seen: 0 },
  { id: 'N10d', step: 'D23', method: 'GET', route: /^\/api\/v1\/assets\/[0-9a-f-]+$/, status: 404, code: null, what: 'unknown asset id (control)', seen: 0 },
  { id: 'N11', step: 'D24', method: 'POST', route: /^\/api\/v1\/packs\/[0-9a-f-]+\/switch$/, status: 409, code: 'pack_switch_blocked', what: 'switch Food off with an open corrective action', seen: 0 },
];
const neg = (id: string): Neg => NEGATIVES.find((n) => n.id === id)!;

// ------------------------------------------------------------------------------------------------ request log, step table, timing log
type StepRow = { step: string; name: string; requests: number; named: number; unexpected: number; notes: string[]; startedAt: number; endedAt?: number };
type ReqLog = { t: number; step: string; who: string; method: string; path: string; status: number; code: string | null; negative: string | null; source: 'script' | 'browser' };
type Timing = { t: number; kind: string; step: string; text: string; ms?: number };
let current: StepRow = { step: 'prep', name: 'Demo prep through the product API (before the opening card, rule 24)', requests: 0, named: 0, unexpected: 0, notes: [], startedAt: Date.now() };
const table: StepRow[] = [current];
const requests: ReqLog[] = [];
const timing: Timing[] = [];
const mark = (kind: string, text: string, ms?: number) => timing.push({ t: Date.now(), kind, step: current.step, text, ms });

function begin(step: string, name: string): void {
  current.endedAt = Date.now();
  mark('step-end', current.name);
  current = { step, name, requests: 0, named: 0, unexpected: 0, notes: [], startedAt: Date.now() };
  table.push(current);
  mark('step-start', name);
}

function outDir(): string {
  const d = demoDir() ?? join(required('WW_E2E_STATE_DIR'), 'run15-walkthrough', stamp);
  mkdirSync(d, { recursive: true });
  return d;
}

/** Cards are held for the Cadence v2 times only in the narrated run (WW_DEMO_OUT set); a plain run never waits (rule 1). */
async function hold(page: Page, ms: number): Promise<void> {
  if (demoOn()) await page.waitForTimeout(ms);
}
async function card(page: Page, title: string, text: string, ms = CADENCE.CARD_MS): Promise<void> {
  mark('screen-card', `${title}: ${text}`, ms);
  await narrate(page, title, text);
  await hold(page, ms);
}
async function result(page: Page, text: string): Promise<void> {
  expect(text.length, `result line at most 120 characters (rule 22): ${text}`).toBeLessThanOrEqual(120);
  const ms = Math.min(10_000, Math.max(6_000, 4_000 + 50 * text.length));
  mark('result', text, ms);
  demoNote(`> ${current.step} result: ${text}`);
  await hold(page, ms);
}
async function wording(page: Page): Promise<void> {
  expect(await page.locator('body').innerText(), `forbidden wording on ${page.url()}`).not.toMatch(FORBIDDEN);
}

/** Every browser /api/ response is logged; a 4xx/5xx in the browser is never a named negative here (all negatives are scripted calls). */
function track(page: Page, who: string): void {
  page.on('response', (r) => {
    const u = new URL(r.url());
    if (!u.pathname.startsWith('/api/')) return;
    current.requests += 1;
    requests.push({ t: Date.now(), step: current.step, who, method: r.request().method(), path: u.pathname, status: r.status(), code: null, negative: null, source: 'browser' });
    if (r.status() >= 400) {
      current.unexpected += 1;
      current.notes.push(`${who} browser ${r.request().method()} ${u.pathname} ${r.status()}`);
    }
  });
  const answered = answeredOk(page); // Run 17 (F1950): a request Chrome reports cancelled AFTER a successful answer (an observation artifact of no-store fetches) is not a failed request
  page.on('requestfailed', (r) => {
    if (answered.has(r) && r.failure()?.errorText === 'net::ERR_ABORTED') return;
    if (/favicon/.test(r.url()) || r.url().startsWith('blob:') || r.url().startsWith('data:')) return;
    current.unexpected += 1;
    current.notes.push(`${who} requestfailed ${r.method()} ${r.url()}`);
  });
  page.on('console', (m) => {
    if (m.type() !== 'error' || /Failed to load resource/.test(m.text())) return;
    current.unexpected += 1;
    current.notes.push(`${who} console error: ${m.text().slice(0, 160)}`);
  });
  page.on('pageerror', (e) => {
    current.unexpected += 1;
    current.notes.push(`${who} unhandled: ${e.message.slice(0, 160)}`);
  });
}

// ------------------------------------------------------------------------------------------------ actors and the counted call
type Actor = { who: string; req: APIRequestContext; page?: Page; apiKey?: string };
type Res<T> = { status: number; body: T; text: string };
const pageActor = (who: string, page: Page): Actor => ({ who, req: page.request, page });

/** One counted API call. A status >= 400 (or the N9 row error) is expected only when `named` names the negative and method, route, status and code match. */
async function call<T = Record<string, unknown>>(a: Actor, method: 'GET' | 'POST' | 'PUT' | 'PATCH', url: string, data?: unknown, named?: string): Promise<Res<T>> {
  const headers: Record<string, string> = {};
  if (a.page) Object.assign(headers, await xsrf(a.page));
  if (a.apiKey) headers['X-Api-Key'] = a.apiKey;
  if (method !== 'GET') headers['X-Client-Operation-Id'] = opId();
  const t0 = Date.now();
  const res = await a.req.fetch(url, { method, data, headers });
  const text = await res.text();
  let body: unknown = null;
  try { body = text ? JSON.parse(text) : null; } catch { body = text; }
  const code = (body && typeof body === 'object' && typeof (body as { code?: unknown }).code === 'string') ? (body as { code: string }).code : null;
  const path = new URL(url, 'http://x').pathname;
  current.requests += 1;
  mark('call', `${a.who} ${method} ${path} ${res.status()}`, Date.now() - t0);
  let hit: string | null = null;
  if (named) {
    const n = neg(named);
    const ok = n.method === method && n.route.test(path) && n.status === res.status() && (n.status === 200 || n.code === code);
    if (ok && n.status !== 200) { n.seen += 1; current.named += 1; hit = n.id; }
    else if (!ok) { current.unexpected += 1; current.notes.push(`${named} expected ${n.method} ${n.status} ${n.code ?? '(no code)'}, got ${method} ${path} ${res.status()} ${code ?? ''}`); }
  } else if (res.status() >= 400) {
    current.unexpected += 1;
    current.notes.push(`${a.who} ${method} ${path} ${res.status()} ${code ?? ''} ${text.slice(0, 200)}`);
  }
  requests.push({ t: Date.now(), step: current.step, who: a.who, method, path, status: res.status(), code, negative: hit, source: 'script' });
  return { status: res.status(), body: body as T, text };
}
/** A call that must succeed (2xx/3xx); asserts with the body in the message. */
async function ok<T = Record<string, unknown>>(a: Actor, method: 'GET' | 'POST' | 'PUT' | 'PATCH', url: string, data?: unknown, what = ''): Promise<T> {
  const r = await call<T>(a, method, url, data);
  expect(r.status, `${what || `${method} ${url}`}: ${r.text.slice(0, 400)}`).toBeLessThan(300);
  return r.body;
}

async function pollUntil<T>(what: string, read: () => Promise<T>, done: (v: T) => boolean, ms = 180_000): Promise<T> {
  const end = Date.now() + ms;
  let v = await read();
  while (!done(v) && Date.now() < end) {
    await new Promise((r) => setTimeout(r, 3_000));
    v = await read();
  }
  expect(done(v), `${what} (waited on the request itself, no fixed sleep)`).toBe(true);
  return v;
}

// ------------------------------------------------------------------------------------------------ people
type Person = { key: string; name: string; email: string; password: string; org: string; userId?: string };
type Session = Person & { ctx: BrowserContext; page: Page; actor: Actor };

/** The invitation wizard (name, password, authenticator); the key is kept in the state folder for later codes (support.ts pattern). */
async function acceptInvitation(browser: Browser, acceptPath: string, p: Person): Promise<void> {
  const guest = await browser.newContext({ baseURL: test.info().project.use.baseURL });
  const g = await guest.newPage();
  track(g, `${p.name} (invitation)`);
  await g.goto(acceptPath);
  await expect(g.getByRole('heading', { name: 'Set up your account', level: 1 })).toBeVisible();
  await g.getByLabel(/^Full name/).fill(p.name);
  await g.getByLabel(/^New password/).fill(p.password);
  await g.getByLabel(/^Confirm new password/).fill(p.password);
  await g.locator('.wz-frame, .ww-formfoot').getByRole('button', { name: 'Next', exact: true }).first().click();
  const manual = (await g.getByTestId('manual-key').textContent())!.trim();
  const file = stateFile(p.org, p.email);
  writeFileSync(file, manual);
  const step = Math.floor(Date.now() / 30000);
  writeFileSync(`${file}.step`, String(step));
  await g.getByLabel('Verification code').fill(totp(manual, step));
  await g.getByRole('button', { name: 'Verify code' }).click();
  await expect(g.getByTestId('recovery-codes').locator('li')).toHaveCount(10);
  await guest.close();
}

async function open(browser: Browser, p: Person): Promise<Session> {
  const ctx = await browser.newContext({ baseURL: test.info().project.use.baseURL });
  const page = await ctx.newPage();
  await signIn(page, p.org, p.email, p.name, p.password);
  track(page, p.name);
  return { ...p, ctx, page, actor: pageActor(p.name, page) };
}

/** A fresh authenticator code for a person's signature (never a code of a step already used). */
async function code(s: Session): Promise<string> {
  const file = stateFile(s.org, s.email);
  return freshCode(s.page, file, readFileSync(file, 'utf8').trim());
}

type PackRecord = { id: string; status: string; recordVersion?: number; version?: number; rowVersion?: number; title?: string };
async function record(a: Actor, id: string): Promise<PackRecord> {
  return ok<PackRecord>(a, 'GET', `/api/v1/pack-records/${id}`);
}
const versionOf = (r: PackRecord) => r.recordVersion ?? r.version ?? 1;

/** A slot signature through the API (password and authenticator code; the slot fixes the meaning). */
async function signSlot(s: Session, id: string, slotNo: number, named?: string): Promise<Res<Record<string, unknown>>> {
  const r = await record(s.actor, id);
  return call(s.actor, 'POST', `/api/v1/pack-records/${id}/signatures`, { slotNo, recordVersion: versionOf(r), password: s.password, secondFactorCode: await code(s) }, named);
}

/** The pack record signing dialog in the UI ("Sign slot n"; #pk-s-password, #pk-s-code). */
async function signSlotInUi(s: Session, typeCode: string, id: string, slotNo: number): Promise<void> {
  await s.page.goto(`/records/pack/${typeCode}/${id}`);
  await s.page.getByRole('button', { name: `Sign slot ${slotNo}` }).click();
  const dlg = s.page.getByRole('dialog');
  await expect(dlg).toBeVisible();
  await dlg.locator('#pk-s-password').fill(s.password);
  // the code field is asked only at the part11 level (pack-detail codeAsked()); the simple level signs with the password alone
  if (await dlg.locator('#pk-s-code').count()) await dlg.locator('#pk-s-code').fill(await code(s));
  const signed = s.page.waitForResponse((r) => r.request().method() === 'POST' && /\/pack-records\/[0-9a-f-]+\/signatures$/.test(new URL(r.url()).pathname));
  await dlg.getByRole('button', { name: 'Sign', exact: true }).click();
  expect((await signed).status(), 'the signature is stored').toBeLessThan(300);
  await expect(s.page.getByText(`Slot ${slotNo} signed.`)).toBeVisible();
}

/**
 * The operator's sign-in through the operator API (the same steps the console's sign-in screen posts: sign-in, then the authenticator
 * enrolment on a fresh database or the code check, sharing the key file of support.ts operatorSignIn). The XSRF cookie comes from the public
 * GET /auth/xsrf (204), never from a signed-out /operator/auth/me probe.
 */
async function operatorApiSignIn(op: Actor, page: Page): Promise<void> {
  await ok(op, 'GET', '/api/v1/auth/xsrf', undefined, 'prime the XSRF cookie');
  const file = operatorKeyFile();
  const first = await ok<{ status: string; ticket?: string }>(op, 'POST', '/api/v1/operator/auth/sign-in',
    { email: required('WW_E2E_OPERATOR_EMAIL'), password: readFileSync(required('WW_E2E_OPERATOR_PASSWORD_FILE'), 'utf8').trim() }, 'operator sign-in');
  if (first.status === 'mfa_enrolment_required') {
    const en = await ok<{ enrolmentId: string; manualKey: string }>(op, 'POST', '/api/v1/operator/auth/mfa/enrol/start', { ticket: first.ticket }, 'operator authenticator enrolment');
    writeFileSync(file, en.manualKey);
    await ok(op, 'POST', '/api/v1/operator/auth/mfa/enrol/confirm', { ticket: first.ticket, enrolmentId: en.enrolmentId, code: await freshCode(page, file, en.manualKey) }, 'operator enrolment confirm');
  } else if (first.status === 'mfa_required') {
    if (!existsSync(file)) throw new Error(`No stored authenticator key for the operator ${required('WW_E2E_OPERATOR_EMAIL')}; reset the dev database (db-reset.ps1).`);
    const v = await ok<{ status: string }>(op, 'POST', '/api/v1/operator/auth/mfa/verify',
      { ticket: first.ticket, code: await freshCode(page, file, readFileSync(file, 'utf8').trim()), recoveryCode: null }, 'operator authenticator code');
    expect(v.status, 'the operator is signed in').toBe('signed_in');
  } else {
    expect(first.status, 'the operator is signed in').toBe('signed_in');
  }
  await ok(op, 'GET', '/api/v1/operator/auth/me', undefined, 'the operator session');
}

// ================================================================================================ the walk
test('Run 15 walkthrough D1-D25: regulated records and Food in Cedar Valley Foods, zero unexpected failed requests @demo', async ({ page, browser }: { page: Page; browser: Browser }) => {
  test.setTimeout(3_600_000);
  const baseURL = test.info().project.use.baseURL!;
  const today = businessDate(0);
  const pw = (k: string) => `Ww-${stamp}-${k}-Demo1!`;
  const mail = (k: string, domain: string) => `${k}.${stamp}@${domain}`;

  // ================================================================ prep (before the opening card; rule 24). API only, no SQL (rule 7).
  // -- the operator provisions both organizations
  // Run 15 G4 walk 3: the operator signs in through the operator API on the page's request context (no console page is loaded, so the
  // sign-in screen's signed-out session probe, a designed 401, never happens; every call below is counted and must be 2xx)
  track(page, 'operator');
  const operator = pageActor('operator', page);
  await operatorApiSignIn(operator, page);
  const templates = items<{ id: string; name: string; active: boolean; kind?: string }>(await ok(operator, 'GET', '/api/v1/operator/templates?active=true'));
  // a fresh database has no provisioning template: the operator creates one through the console API (as operator-r3 and OperatorSupport.TemplateAsync do)
  const template = templates.find((t) => t.active && (t.kind ?? 'production') === 'production')
    ?? await ok<{ id: string }>(operator, 'POST', '/api/v1/operator/templates', {
      name: `Run 15 demo template ${stamp}`, defaultConfig: JSON.stringify({ licensee_display_name: 'Cedar Valley Foods (demo)', diagnostics_opt_in: false }),
      defaultPackSwitches: JSON.stringify({ core: 'on' }), defaultRoles: JSON.stringify(['Administrator', 'Technician', 'Supervisor/Approver', 'Read-only/Auditor']),
      firstAdminInvitation: JSON.stringify({ subject: 'Welcome', message: 'Your organization is ready (demo).' }), rowVersion: null, kind: 'production',
    }, 'the operator creates a production provisioning template');
  expect(template, 'an active production provisioning template').toBeTruthy();
  const provision = async (name: string, codeName: string, adminEmail: string) => ok<{ organizationId: string; status: string; firstAdminAcceptPath: string }>(operator, 'POST', '/api/v1/operator/tenants',
    { templateId: template!.id, name, code: codeName, defaultTimeZone: TZ, firstAdminEmail: adminEmail, firstAdminName: null }, `provision ${name} (a fresh database is required)`);
  const elenaP: Person = { key: 'elena', name: 'Elena Ruiz', email: mail('elena.ruiz', 'cedarvalley.test'), password: pw('elena'), org: ORG_CODE };
  const nadiaP: Person = { key: 'nadia', name: 'Nadia Cole', email: mail('nadia.cole', 'bravo.test'), password: pw('nadia'), org: BRAVO_CODE };
  const cvf = await provision(ORG_NAME, ORG_CODE, elenaP.email);
  const bravo = await provision(BRAVO_NAME, BRAVO_CODE, nadiaP.email);
  await acceptInvitation(browser, cvf.firstAdminAcceptPath, elenaP);
  await acceptInvitation(browser, bravo.firstAdminAcceptPath, nadiaP);

  // -- Elena: site, people
  const elena = await open(browser, elenaP);
  const E = elena.actor;
  const site = await ok<{ id: string }>(E, 'POST', '/api/v1/sites', { name: SITE_NAME, shortCode: SITE_CODE, addressLine1: '100 Mill Road (synthetic)', addressLine2: null,
    city: 'Cedar Valley', region: 'IA', postalCode: '50000', country: 'US', timeZone: TZ, contactName: null, contactDetails: null }, 'create Plant 1');
  const roles = items<{ id: string; name: string }>(await ok(E, 'GET', '/api/v1/roles'));
  const roleId = (name: string) => { const r = roles.find((x) => x.name === name); expect(r, `the baseline role ${name}`).toBeTruthy(); return r!.id; };
  const invite = async (key: string, name: string, role: string): Promise<Person> => {
    const p: Person = { key, name, email: mail(key, 'cedarvalley.test'), password: pw(key), org: ORG_CODE };
    const inv = await ok<{ userId: string; acceptPath: string }>(E, 'POST', '/api/v1/users', { fullName: name, email: p.email, employeeNumber: null, roleId: roleId(role),
      allSites: true, siteIds: [], reason: `Run 15 demo person (${role})`, primarySiteId: null, isOperatorDriver: false }, `invite ${name}`);
    await acceptInvitation(browser, inv.acceptPath, p);
    return { ...p, userId: inv.userId };
  };
  const tomP = await invite('tom.becker', 'Tom Becker', 'Technician');
  const aishaP = await invite('aisha.khan', 'Aisha Khan', 'Supervisor/Approver');
  const samP = await invite('sam.ortega', 'Sam Ortega', 'Administrator');
  const raviP = await invite('ravi.menon', 'Ravi Menon', 'Read-only/Auditor');
  const users = items<{ id: string; email?: string }>(await ok(E, 'GET', '/api/v1/users?pageSize=200'));
  elenaP.userId = users.find((u) => (u.email ?? '').toLowerCase() === elenaP.email.toLowerCase())?.id;
  expect(elenaP.userId, 'Elena is listed').toBeTruthy();

  // -- Food on at Plant 1 in prep (the corrective action of D3 is a Food record; D9 shows the pack)
  const switches = items<{ packId: string; code: string }>(await ok(E, 'GET', '/api/v1/packs/switches'));
  const rrPack = switches.find((p) => p.code === RR);
  const foodPack = switches.find((p) => p.code === FOOD);
  expect(rrPack && foodPack, 'both packs are loaded by the product loader').toBeTruthy();
  await ok(E, 'POST', `/api/v1/packs/${foodPack!.packId}/switch`, { scope: 'site', siteId: site.id, state: 'on', reason: 'Plant 1 runs Food records (demo prep)', noticeConfirmations: FOOD_NOTICES }, 'Food on at Plant 1');

  const sam = await open(browser, { ...samP });
  const S = sam.actor;
  // the drafted tolerance set is approved by a person before any calibration point is saved (P17)
  const sets = items<{ id: string; code: string }>(await ok(S, 'GET', `/api/v1/calculations/parameter-sets?packCode=${FOOD}&status=draft`));
  for (const set of sets.filter((x) => x.code.endsWith('food.calibration.tolerance_compare'))) await ok(S, 'POST', `/api/v1/calculations/parameter-sets/${set.id}/approve`, {}, 'approve the tolerance set');

  // -- the custom role for the two line signers; the external reader role; the service account and its key
  const signerRole = await ok<{ id: string }>(E, 'POST', '/api/v1/roles', { name: 'Food line signer', description: 'Records and signs Food records (demo)', sessionTimeoutOverrideMinutes: null,
    permissions: SIGNER_PERMISSIONS, rowVersion: null }, 'role Food line signer');
  const externalRole = await ok<{ id: string }>(E, 'POST', '/api/v1/roles', { name: 'External reader', description: 'Outside auditor, read only (demo)', sessionTimeoutOverrideMinutes: null,
    permissions: EXTERNAL_PERMISSIONS, rowVersion: null }, 'role External reader');
  const account = await ok<{ id: string }>(E, 'POST', '/api/v1/service-accounts', { name: 'Line gateway (demo)', purpose: 'Integration stand-in for the demo', ownerUserId: elenaP.userId,
    scopes: ['assets.view', 'assets.edit', 'inventory.view', 'inventory.edit', 'pack_records.view', 'pack_records.create'] }, 'service account');
  const minted = await ok<{ id: string; key: string }>(E, 'POST', `/api/v1/service-accounts/${account.id}/keys`, { label: `demo ${stamp}`, scopes: null, expiresOn: businessDate(7) }, 'mint a key');
  const keyCtx = await pwRequest.newContext({ baseURL });
  const KEY: Actor = { who: 'API key (Line gateway)', req: keyCtx, apiKey: minted.key };

  // -- assets: classes from the Food switch-on, the instrument, the reference standard, a test probe and a filler
  type Lookups = { classes: { id: string; label: string; active: boolean }[]; locations: { id: string; siteId: string; open: boolean }[] };
  const lookups = await ok<Lookups>(E, 'GET', '/api/v1/assets/lookups');
  const instrClass = lookups.classes.find((c) => c.active && /food monitoring instrument/i.test(c.label));
  expect(instrClass, 'the Food switch-on provisioned "Food monitoring instrument"').toBeTruthy();
  const otherClass = lookups.classes.find((c) => c.active && c.id !== instrClass!.id) ?? instrClass!;
  const locationId = lookups.locations.find((l) => l.siteId === site.id && l.open)?.id ?? site.id;
  const asset = (name: string, tag: string, classId: string) => ok<{ id: string }>(E, 'POST', '/api/v1/assets', {
    id: null, name, classId, locationId, tag, parentAssetId: null, description: null, manufacturer: null, model: null, serialNumber: null, criticalityLevelId: null, safetyCritical: false,
    installDate: null, purchaseDate: null, purchaseCost: null, replacementValue: null, supplierName: null, catchAll: false, quickCreate: false,
    acknowledgedWarnings: ['similar_name', 'duplicate_serial', 'naming_convention', 'parent_other_location'], clientTime: null, deviceId: null,
  }, `asset ${tag}`);
  const instr = await asset('Cook kettle probe thermometer', 'TT-101', instrClass!.id);
  const ref01 = await asset('Reference thermometer', 'REF-01', instrClass!.id);
  const probe = await asset('Test probe (to be retired)', 'TP-9', instrClass!.id);
  const filler = await asset('Filler line 2', 'FL-2', otherClass.id);
  for (const a of [instr, ref01, probe]) await ok(E, 'PUT', `/api/v1/assets/${a.id}/measuring-instrument`, { measuringInstrument: true }, 'mark the measuring instrument');
  const attr = (assetId: string, codeName: string, value: string) => ok(E, 'POST', `/api/v1/assets/${assetId}/attributes/${codeName}`,
    { value, effectiveFrom: businessDate(-1), editKind: 'changed', reason: 'Instrument register entry (demo)', supersedesId: null }, `attribute ${codeName}`);

  // -- Tom's Food floor item for D21 (Run 15 G4 walk 3): an approved work order on the filler, assigned to Tom by Elena through the product API.
  // The filler gets the food-contact flag at D11, so at D21 the order is Food work at Plant 1 (FoodFloorService (a): assigned, open, flagged asset).
  const woLk = await ok<{ types: { valueId: string; code: string }[]; priorities: { valueId: string; code: string }[] }>(E, 'GET', '/api/v1/work-orders/lookups');
  const woType = woLk.types.find((t) => t.code === 'corrective') ?? woLk.types[0];
  const woPriority = woLk.priorities.find((x) => x.code === 'routine') ?? woLk.priorities[0];
  expect(woType && woPriority, 'work order type and priority lookups').toBeTruthy();
  const tomWo = await ok<{ id: string; number: string; rowVersion: number }>(E, 'POST', '/api/v1/work-orders', {
    title: 'Replace the seal on filler head 3', description: 'Filler line 2: head 3 seal replacement before the next run (synthetic).', typeId: woType!.valueId,
    priorityId: woPriority!.valueId, locationId, assetIds: [filler.id], plannedWork: null,
  }, 'a work order on the filler for Tom');
  await ok(E, 'POST', `/api/v1/work-orders/${tomWo.id}/transitions`, { transition: 'approve', rowVersion: tomWo.rowVersion }, 'approve the filler work order');
  await ok(E, 'POST', `/api/v1/work-orders/${tomWo.id}/assignments`, { userIds: [tomP.userId], teamId: null, acknowledgeWarnings: true, reason: 'Demo prep: Tom does the filler seal' },
    'assign the filler work order to Tom');

  // -- the opening card waits for nothing slow
  const tom = await open(browser, tomP);
  const aisha = await open(browser, aishaP);
  const ravi = await open(browser, raviP);
  const T = tom.actor;
  const A = aisha.actor;
  const R = ravi.actor;

  // ================================================================ D1 opening card; Regulated records on at Plant 1; notice; settings
  begin('D1', 'Regulated records on, notice read and confirmed, settings');
  await elena.page.goto('/admin/packs');
  await card(elena.page, 'Wrenchwell for Cedar Valley Foods',
    'Signed, dated maintenance records for a food plant. A pilot on made-up data; synthetic voice. Click this window\'s title bar, then press Space to pause or resume.', CADENCE.OPEN_MS);
  await ok(E, 'POST', `/api/v1/packs/${rrPack!.packId}/switch`, { scope: 'site', siteId: site.id, state: 'on', reason: 'Plant 1 keeps electronic signatures (demo)', noticeConfirmations: RR_NOTICES }, 'Regulated records on with the notice confirmed');
  await elena.page.reload();
  await expect(elena.page.locator(`section[data-pack="${RR}"]`)).toBeVisible();
  await elena.page.goto('/regulated-records/settings');
  await expect(elena.page.getByTestId('rr-notice')).toBeVisible();
  await expect(elena.page.getByTestId('rr-confirmed')).toBeVisible();
  await wording(elena.page);
  await card(elena.page, 'Regulated records settings (Elena, administrator)', 'Elena turns on signed records for Plant 1. The notice says what the pack does and does not do; she confirms she read it.');
  await result(elena.page, 'Signed records are on at Plant 1, with the notice read and confirmed.');

  // ================================================================ D2 content as data: meanings, statement, signature level, attestation
  begin('D2', 'Meaning list, signing statement placeholder, per-type signature level, identity attestation');
  const rrSettings = await ok<{ settings?: unknown[]; signersWithoutAttestation?: { userId: string }[] }>(E, 'GET', '/api/v1/regulated-records/settings');
  current.notes.push(`${(rrSettings.signersWithoutAttestation ?? []).length} signers without attestation before D2`);
  // the switch-on row (pack default "simple") already holds today's date and the level is one row per type and date, so the stricter level starts tomorrow
  await ok(E, 'POST', `/api/v1/records/record-types/${CA}/signature-levels`, { level: 'part11', effectiveFrom: businessDate(1), reason: 'Corrective actions are signed at the higher level (demo)' }, 'raise the signature level from tomorrow');
  const attest = (by: Actor, userId: string) => ok(by, 'POST', `/api/v1/users/${userId}/identity-attestations`, { methodCode: 'in_person_photo_id', verifiedOn: today, note: 'Photo ID seen in person (demo)' }, 'identity attestation');
  for (const p of [elenaP, tomP, aishaP]) await attest(S, p.userId!);
  await attest(E, samP.userId!);
  for (const p of [tomP, aishaP]) await ok(E, 'POST', `/api/v1/users/${p.userId}/role-assignments`, { roleId: signerRole.id, allSites: true, siteIds: [], reason: 'Signs Food records after identity attestation (demo)' }, `assign Food line signer to ${p.name}`);
  await ok(E, 'POST', '/api/v1/role-templates/food_record_reviewer/instances', { userId: aishaP.userId, siteId: site.id, reason: 'Records reviewer for Plant 1 (demo)' }, 'food_record_reviewer for Aisha');
  await elena.page.goto('/regulated-records/settings');
  await expect(elena.page.getByTestId('rr-statements')).toBeVisible();
  await expect(elena.page.getByTestId('rr-definitions')).toBeVisible();
  await wording(elena.page);
  await card(elena.page, 'Signature rules as data (Elena)', 'Meanings and the signing statement come from the pack content, not from code. A signer\'s identity is confirmed by another administrator first.');
  await result(elena.page, 'Corrective actions need the higher signature level from tomorrow; four people are identity-checked.');

  // ================================================================ D3 Tom completes and signs slot 1
  begin('D3', 'Tom completes a corrective action and signs it; the signing screen shows what is signed');
  const foundAt = new Date(Date.now() - 10 * 60_000).toISOString();
  const ca1 = await ok<{ id: string }>(E, 'POST', '/api/v1/pack-records', { recordTypeCode: CA, siteId: site.id, assetId: filler.id, locationNodeId: null, title: 'Filler line 2 seal leak',
    fields: { found_at: foundAt, trigger_kind: 'inspection', what_happened: 'Seal on filler head 3 found leaking at the pre-op check (synthetic).' } }, 'draft the corrective action');
  await ok(E, 'POST', `/api/v1/pack-records/${ca1.id}/status`, { toStatus: 'open', reason: 'Opened for the line crew (demo)' }, 'open it');
  const r1 = await record(T, ca1.id);
  await ok(T, 'PATCH', `/api/v1/pack-records/${ca1.id}`, { rowVersion: r1.rowVersion, fields: {
    steps_identify_correct: 'Line stopped, seal replaced, head 3 re-tested (synthetic).', steps_reduce_recurrence: 'Seal added to the weekly PM (synthetic).',
    evaluated_by: aishaP.userId, evaluation_conclusion: 'No product touched the leak point (synthetic).', prevented_from_commerce: 'no_affected_product', decided_by: tomP.userId,
  } }, 'Tom completes the record');
  await tom.page.goto(`/records/pack/${CA}/${ca1.id}`);
  await wording(tom.page);
  await card(tom.page, 'Corrective action (Tom, technician)', 'Tom records what happened and what was done, in his own words. Signing shows exactly what is signed and the meaning of the signature.');
  await signSlotInUi(tom, CA, ca1.id, 1);
  await result(tom.page, 'Tom signed slot 1 with his password and authenticator code.');

  // ================================================================ D4 second slot: the earlier signer is refused, Aisha signs
  begin('D4', 'Second slot by a different person; the earlier signer is refused (N1)');
  const n1 = await signSlot(tom, ca1.id, 2, 'N1');
  expect(n1.status, 'N1 the earlier signer cannot sign slot 2').toBe(403);
  await signSlotInUi(aisha, CA, ca1.id, 2);
  await expect.poll(async () => (await record(A, ca1.id)).status, { timeout: 30_000 }).toBe('closed');
  await card(aisha.page, 'Second signature (Aisha, supervisor)', 'A second person verifies the action. The person who signed first cannot also sign as verifier; the refusal is recorded.');
  await result(aisha.page, 'Two people, two signatures; the record closed and is now sealed.');

  // ================================================================ D5 edit refused, addendum only
  begin('D5', 'Edit after signature refused (N2); a dated addendum');
  const r5 = await record(T, ca1.id);
  const n2 = await call(T, 'PATCH', `/api/v1/pack-records/${ca1.id}`, { rowVersion: r5.rowVersion, fields: { what_happened: 'Changed after signing' } }, 'N2');
  expect(n2.status, 'N2 a signed record is not edited in place').toBe(409);
  await ok(T, 'POST', `/api/v1/pack-records/${ca1.id}/addenda`, { fieldCode: 'product_lot', newValue: 'No lots affected (synthetic)', reason: 'Lot check finished after closing (demo)',
    password: tom.password, secondFactorCode: await code(tom) }, 'Tom adds a dated addendum');
  await tom.page.goto(`/records/pack/${CA}/${ca1.id}`);
  // the sealed banner (pack-sealed-addendum) appears only after an edit refused in the UI, which would be a browser 409; the addenda table shows the addendum
  await expect(tom.page.getByRole('main')).toContainText('No lots affected (synthetic)');
  await card(tom.page, 'Closed record (Tom)', 'A signed record is never changed in place. A later fact is added as a dated addendum, with who, when and why.');
  await result(tom.page, 'The edit was refused; the lot note was added as a dated addendum.');

  // ================================================================ D6 a service account cannot sign or create
  begin('D6', 'Service account tries to sign and to create (N3a, N3b)');
  const r6 = await record(E, ca1.id);
  const n3a = await call(KEY, 'POST', `/api/v1/pack-records/${ca1.id}/signatures`, { slotNo: 1, recordVersion: versionOf(r6), password: 'none', secondFactorCode: '000000' }, 'N3a');
  const n3b = await call(KEY, 'POST', '/api/v1/pack-records', { recordTypeCode: CA, siteId: site.id, assetId: filler.id, locationNodeId: null, title: 'Made by a machine',
    fields: { found_at: new Date().toISOString(), trigger_kind: 'other', what_happened: 'Machine text' } }, 'N3b');
  expect([n3a.status, n3b.status], 'N3 a machine never signs or creates a regulated record').toEqual([403, 403]);
  await elena.page.goto('/admin/service-accounts');
  await card(elena.page, 'Service accounts (Elena)', 'Integrations use service accounts with scoped keys. A key can never sign, and can never create a regulated record; a person must.');
  await result(elena.page, 'Both machine attempts were refused and recorded.');

  // ================================================================ D7 Ravi: view as signed, inspection copy, find by signer
  begin('D7', 'View as signed, inspection copy with manifest, signature search by printed name');
  const found = items<Record<string, unknown>>(await ok(R, 'GET', `/api/v1/reports/regulated_records.signatures_by_signer/rows?from=${businessDate(-1)}&to=${businessDate(1)}&signerName=${encodeURIComponent('Tom Becker')}`));
  expect(found.length, 'Tom\'s signature is found by his printed name').toBeGreaterThan(0);
  const sigId = String(found[0]['signature_id'] ?? found[0]['signatureId']);
  await ravi.page.goto('/regulated-records/signatures');
  await ravi.page.locator('#ss-n').fill('Tom Becker');
  await ravi.page.getByRole('button', { name: 'Search', exact: true }).click();
  await expect(ravi.page.getByRole('main')).toContainText('Tom Becker');
  await ravi.page.goto(`/audit/signatures/record/${sigId}`);
  await ravi.page.locator('#sv-tab-signed').click();
  await wording(ravi.page);
  const copy = await ok<{ id: string }>(R, 'POST', '/api/v1/exports', { kind: 'record_packet', entityType: 'inspection_set', entityId: null, formats: ['readable', 'electronic'], from: businessDate(-1), to: businessDate(1),
    filter: { recordTypeCodes: [CA], from: businessDate(-1), to: businessDate(1), siteId: site.id } }, 'inspection copy');
  const copyJob = await pollUntil('the inspection copy is built', async () => ok<{ status?: string; state?: string }>(R, 'GET', `/api/v1/exports/${copy.id}`), (v) => /ready|succeeded|complete|done|fail|error/i.test(String(v.status ?? v.state)), 300_000);
  expect(String(copyJob.status ?? copyJob.state), 'the copy did not fail').not.toMatch(/fail|error/i);
  await card(ravi.page, 'Signed records (Ravi, auditor)', 'Ravi finds every signature by the printed name, sees the record exactly as signed, and requests an inspection copy with its manifest.');
  await result(ravi.page, 'Signature found by name, shown as signed, inspection copy built with its manifest.');

  // ================================================================ D8 bulk verify
  begin('D8', 'Bulk signature verification');
  const run = await ok<{ checked: number; mismatchCount: number }>(E, 'POST', '/api/v1/audit/verify-signatures', {}, 'bulk verify');
  expect(run.mismatchCount, 'all signatures verify').toBe(0);
  current.notes.push(`checked ${run.checked}; content_changed in a changed copy is shown by the Run15R3 tests only (no SQL in a demo, rule 7)`);
  await elena.page.goto('/audit/signatures');
  await card(elena.page, 'Signature check (Elena)', 'One run re-checks every stored signature against the record content it signed and lists any that no longer match.');
  await result(elena.page, `${run.checked} signatures checked; none changed since signing.`);

  // ================================================================ D9 Food pack, notice, settings
  begin('D9', 'Food pack on at Plant 1, the Food notice, settings (late margin, floor tap target)');
  await elena.page.goto('/admin/packs');
  await expect(elena.page.locator(`section[data-pack="${FOOD}"]`)).toBeVisible();
  await elena.page.goto('/food/notice');
  // /food/notice renders the shared ww-pack-notice (region "Applicability notice of Food"); the food-notice test id is the summary card on /food
  await expect(elena.page.getByRole('region', { name: 'Applicability notice of Food' })).toBeVisible();
  await wording(elena.page);
  const foodSettings = await ok<{ items?: { key: string; value: unknown }[] }>(E, 'GET', `/api/v1/food/settings?siteId=${site.id}`);
  const setting = (k: string) => items<{ key: string; value: unknown }>(foodSettings).find((s) => s.key === k)?.value;
  const tapTarget = Number(setting('food.floor_tap_target') ?? 3);
  current.notes.push(`late margin ${String(setting('food.late_margin_minutes'))} min, floor tap target ${tapTarget}`);
  await elena.page.goto('/food/settings');
  await expect(elena.page.getByTestId('setting-value').first()).toBeVisible();
  await card(elena.page, 'Food pack and settings (Elena)', 'The Food pack is on at Plant 1 with its notice confirmed. Settings such as the late-entry margin are protected and changed by two administrators.');
  await result(elena.page, `Food is on at Plant 1; late margin ${String(setting('food.late_margin_minutes') ?? 60)} minutes, floor tap target ${tapTarget}.`);

  // ================================================================ D10 instrument register and scan landing
  begin('D10', 'Instrument register entry and scan landing');
  for (const [c, v] of [['instrument_type', 'temperature'], ['range_min', '-20'], ['range_max', '120'], ['control_ref', 'CCP-2 cook step (synthetic)'], ['control_type', 'process']] as const) await attr(instr.id, c, v);
  await attr(ref01.id, 'instrument_type', 'temperature');
  const scanned = await ok<{ calibrationStatus?: string | null }>(E, 'GET', '/api/v1/scan/resolve?code=TT-101');
  expect(scanned.calibrationStatus, 'a new instrument reads "never"').toBe('never');
  await elena.page.goto('/assets/scan');
  await elena.page.getByLabel(/^Enter code by typing/).fill('TT-101');
  await elena.page.getByRole('button', { name: 'Open asset' }).click();
  await expect(elena.page.getByRole('main')).toContainText(/Not calibrated yet|TT-101/);
  await card(elena.page, 'Instrument register (Elena)', 'Each food monitoring instrument carries its type, range and the control it serves. A scan shows its calibration status in words.');
  await result(elena.page, 'TT-101 is registered for the cook step; the scan reads "Not calibrated yet".');

  // ================================================================ D11 food-contact flag: machine refused, person with reason
  begin('D11', 'Food-contact flag: an API key is refused (N4); Elena sets it with a reason');
  const n4 = await call(KEY, 'POST', `/api/v1/assets/${filler.id}/flags`, { code: 'food.food_contact_surface', note: 'Set by a machine' }, 'N4');
  expect(n4.status, 'N4 a key cannot set the food-contact flag').toBe(403);
  await ok(E, 'POST', `/api/v1/assets/${filler.id}/flags`, { code: 'food.food_contact_surface', note: 'Product touches the filler heads (demo)' }, 'Elena sets the flag');
  await elena.page.goto(`/assets/${filler.id}`);
  await wording(elena.page);
  await card(elena.page, 'Food-contact flag (Elena)', 'Whether equipment touches food is set by a person with a reason. An integration key is refused and the attempt is recorded.');
  await result(elena.page, 'The machine was refused; Elena set the food-contact flag with her reason.');

  // ================================================================ D12 Tom records a calibration next morning: late without reason refused, accepted with reason
  begin('D12', 'Calibration by scan: as-found, as-left, formula; late entry needs a reason (N5)');
  await tom.page.goto('/assets/scan');
  await tom.page.getByLabel(/^Enter code by typing/).fill('TT-101');
  await tom.page.getByRole('button', { name: 'Open asset' }).click();
  const yesterday = businessDate(-1);
  const point = (asFound: string, asLeft: string) => ({ nominalValue: 100, unit: 'degC', asFoundValue: Number(asFound), asLeftValue: Number(asLeft), toleranceMode: 'absolute', toleranceValue: '0.500000', span: null });
  const calBody = (occurredAt: string, performedOn: string, lateReason: string | null, pts: unknown[], noNextDue = false) => ({
    assetId: instr.id, performedOn, performedByUserId: tomP.userId, provider: null, standardUsed: 'Reference thermometer REF-01', standardCertificateRef: 'REF-01-2026', certificateFileId: null,
    nextDue: noNextDue ? null : businessDate(180), note: null, correctsRecordId: null, points: pts,
    extension: { recordKind: 'calibration', occurredAt, lateReason, procedureDocumentRevisionId: null, procedureText: 'CAL-01 rev 3 (synthetic)', standardAssetId: ref01.id,
      standardCertExpiry: businessDate(300), environmentText: null, adjustmentMade: false, correctionReason: null, sourceWorkOrderId: null },
  });
  const lateAt = siteInstant(yesterday, '06:00');
  const n5 = await call(T, 'POST', '/api/v1/inventory/calibration', calBody(lateAt, yesterday, null, [point('100.2', '100.2')]), 'N5');
  expect(n5.status, 'N5 a late entry needs a reason').toBe(422);
  const cal1 = await ok<{ id: string }>(T, 'POST', '/api/v1/inventory/calibration', calBody(lateAt, yesterday, 'Checked on the night shift, entered the next morning (demo)', [point('100.2', '100.2')]), 'calibration with a late reason');
  await tom.page.goto(`/parts/calibration/${cal1.id}`);
  // a draft record shows the stored formula under each point (data-point-calc: "As found: ..."); the "Formula in force" heading is the read-only view's
  await expect(tom.page.locator('[data-point-calc="1"]').getByText(/^As found: absolute:/)).toBeVisible();
  await wording(tom.page);
  await card(tom.page, 'Calibration record (Tom)', 'Tom scans the probe and records the readings before and after. The screen shows the formula used and the result; a late entry asks why.');
  await result(tom.page, 'Late entry refused without a reason, then saved with Tom\'s reason and flagged late.');

  // ================================================================ D13 Aisha approves; out of tolerance; return refused
  begin('D13', 'Approve; out of tolerance sets the instrument out of service; return without a pass refused (N6)');
  await ok(A, 'POST', `/api/v1/inventory/calibration/${cal1.id}/approve`, {}, 'Aisha approves the in-tolerance record');
  const cal2 = await ok<{ id: string }>(T, 'POST', '/api/v1/inventory/calibration', calBody(new Date(Date.now() - 5 * 60_000).toISOString(), today, null, [point('101.2', '101.2')], true), 'an out-of-tolerance record');
  // Aisha approves the out-of-tolerance record in the UI: the cal-oot banner is the approve answer's outcome (cal-record outcome()), shown once after approving
  await aisha.page.goto(`/parts/calibration/${cal2.id}`);
  const approved2 = aisha.page.waitForResponse((r) => r.request().method() === 'POST' && new URL(r.url()).pathname === `/api/v1/inventory/calibration/${cal2.id}/approve`);
  await aisha.page.getByRole('button', { name: 'Approve and seal', exact: true }).click();
  const appr2 = (await (await approved2).json()) as { outOfTolerance?: boolean };
  expect(appr2.outOfTolerance, 'the result is out of tolerance').toBe(true);
  await expect(aisha.page.getByTestId('cal-oot')).toBeVisible();
  const instrNow = await ok<{ status?: string; rowVersion?: number }>(E, 'GET', `/api/v1/assets/${instr.id}`);
  expect(String(instrNow.status), 'the instrument is out of service').toMatch(/out_of_service|Out of service/i);
  const n6 = await call(E, 'POST', `/api/v1/assets/${instr.id}/status`, { status: 'in_service', reasonValueId: null, reasonText: 'Back in use (demo)', effectiveAt: null, backdateReason: null, rowVersion: instrNow.rowVersion }, 'N6');
  expect(n6.status, 'N6 return to service needs a passing calibration').toBe(409);
  await card(aisha.page, 'Approval (Aisha)', 'Aisha approves; a reading outside the tolerance takes the probe out of service and tells the food safety lead. It returns only after a passing calibration.');
  await result(aisha.page, 'Out of tolerance: TT-101 is out of service; returning it without a pass was refused.');

  // ================================================================ D14 corrective action from the failure: Tom confirms the draft, Aisha decides and signs slot 1
  begin('D14', 'A corrective action drafted from the failure, confirmed by Tom; Aisha records the decision and signs');
  const ca2 = await ok<{ id: string }>(T, 'POST', '/api/v1/pack-records/draft-from', { sourceKind: 'calibration', sourceId: cal2.id, recordTypeCode: CA, clientRecordKey: `ca2-${stamp}` }, 'Tom confirms the offered draft');
  await ok(T, 'PATCH', `/api/v1/pack-records/${ca2.id}`, { rowVersion: (await record(T, ca2.id)).rowVersion, fields: { what_happened: 'TT-101 read 1.2 degC high against REF-01 (synthetic).' } }, 'Tom says what happened');
  await ok(T, 'POST', `/api/v1/pack-records/${ca2.id}/status`, { toStatus: 'open', reason: 'Opened from the calibration failure (demo)' }, 'open the corrective action');
  await ok(A, 'PATCH', `/api/v1/pack-records/${ca2.id}`, { rowVersion: (await record(A, ca2.id)).rowVersion, fields: {
    steps_identify_correct: 'Probe replaced; batches since the last pass held for review (synthetic).', steps_reduce_recurrence: 'Calibration interval shortened (synthetic).',
    evaluated_by: aishaP.userId, evaluation_conclusion: 'Held batches re-checked with REF-01 (synthetic).', prevented_from_commerce: 'yes', decided_by: aishaP.userId,
  } }, 'Aisha records the decision');
  await signSlotInUi(aisha, CA, ca2.id, 1);
  await expect(aisha.page.getByTestId('records-opened-from').or(aisha.page.getByRole('main')).first()).toBeVisible();
  await card(aisha.page, 'Corrective action from a failure (Tom, Aisha)', 'The failure offers a corrective action draft; nothing is created until Tom confirms. Aisha records the decision and signs it.');
  await result(aisha.page, 'Draft confirmed by Tom; decision recorded and signed by Aisha; verification is still open.');

  // ================================================================ D15 review task from the signed review record
  begin('D15', 'Review task completed by the signed review record (reviewed by, under oversight of; 7 working days, unverified)');
  type Task = { id: string; subjectId?: string | null; state?: string; templateCode?: string };
  const tasks = await pollUntil('a Food review task for the closed corrective action (Worker)', async () => items<Task>(await ok(A, 'GET', '/api/v1/reviews/tasks?state=open')),
    (v) => v.some((t) => t.subjectId === ca1.id), 240_000);
  const task = tasks.find((t) => t.subjectId === ca1.id)!;
  await aisha.page.goto('/food/reviews');
  const made = aisha.page.waitForResponse((r) => r.request().method() === 'POST' && new URL(r.url()).pathname === `/api/v1/food/review-tasks/${task.id}/record`);
  // the row of THIS task (its link is /reviews/<task id>); approved calibrations raise their own open review tasks in the same list
  await aisha.page.locator('tr', { has: aisha.page.locator(`a[href="/reviews/${task.id}"]`) }).getByRole('button', { name: 'Record the review' }).click();
  const review = (await (await made).json()) as { id: string };
  await ok(A, 'PATCH', `/api/v1/pack-records/${review.id}`, { rowVersion: (await record(A, review.id)).rowVersion, fields: { result: 'reviewed', reviewed_by: aishaP.userId, under_oversight_of: elenaP.userId } }, 'Aisha fills the review');
  await signSlotInUi(aisha, 'fda_record_review', review.id, 1);
  await pollUntil('the task is done', async () => ok<Task>(A, 'GET', `/api/v1/reviews/tasks/${task.id}`), (v) => !/open/i.test(String(v.state ?? '')), 60_000);
  await aisha.page.goto(`/reviews/${task.id}`);
  await expect(aisha.page.getByRole('main')).toContainText('+ 7 working days');
  // the task view shows how the due date was counted; the citation and the "unverified" label are on the clock template (food.review_7wd), shown by Elena
  const clocks = items<{ id: string; code: string }>(await ok(E, 'GET', '/api/v1/clocks/templates'));
  const wd7 = clocks.find((c) => c.code === 'food.review_7wd');
  expect(wd7, 'the Food 7 working day clock is provisioned by the Food switch-on').toBeTruthy();
  await elena.page.goto(`/clocks/templates/${wd7!.id}`);
  await expect(elena.page.locator('#ct-cit')).toHaveValue(/unverified/);
  await card(aisha.page, 'Records review (Aisha)', 'The review task is completed only by a signed review record naming who reviewed and under whose oversight. The 7 working days carry their source, marked unverified.');
  await result(aisha.page, 'The review was recorded and signed; the task closed from the record itself.');

  // ================================================================ D16 wrong-class user and API key on approve and on the retention anchor
  begin('D16', 'Wrong-class user and API key: calibration approve and the retention anchor (N7a, N7b, N7c)');
  const n7a = await call(KEY, 'POST', `/api/v1/inventory/calibration/${cal1.id}/approve`, {}, 'N7a');
  const n7b = await call(R, 'POST', `/api/v1/inventory/calibration/${cal1.id}/approve`, {}, 'N7b');
  const n7c = await call(KEY, 'POST', `/api/v1/assets/${probe.id}/attributes/use_discontinued_on`, { value: today, effectiveFrom: today, editKind: 'changed', reason: 'Machine sets it', supersedesId: null }, 'N7c');
  expect([n7a.status, n7b.status, n7c.status], 'N7 every attempt is refused').toEqual([403, 403, 403]);
  await elena.page.goto('/audit/events');
  await card(elena.page, 'Who may approve (Elena)', 'Approving a calibration and setting what anchors retention are a person\'s acts with the right role. Keys and read-only users are refused and recorded.');
  await result(elena.page, 'Three attempts refused: two by the key, one by the read-only auditor.');

  // ================================================================ D17 instrument packet
  begin('D17', 'Instrument packet with every calibration, facility name, as of, audit data');
  await ravi.page.goto(`/assets/${instr.id}`);
  const queued = ravi.page.waitForResponse((r) => r.request().method() === 'POST' && new URL(r.url()).pathname === '/api/v1/exports');
  await ravi.page.getByRole('button', { name: 'Request the instrument file' }).click();
  const packet = (await (await queued).json()) as { id: string };
  await expect(ravi.page.getByTestId('instrument-packet-queued')).toBeVisible();
  const pk = await pollUntil('the instrument packet is built', async () => ok<{ status?: string; state?: string }>(R, 'GET', `/api/v1/exports/${packet.id}`), (v) => /ready|succeeded|complete|done|fail|error/i.test(String(v.status ?? v.state)), 300_000);
  expect(String(pk.status ?? pk.state), 'the packet did not fail').not.toMatch(/fail|error/i);
  await ravi.page.goto('/reports/packets');
  await wording(ravi.page);
  await card(ravi.page, 'Instrument file (Ravi)', 'One packet per instrument: every calibration with its values and certificate, the facility name, the as-of time and the audit trail. A person hands it over.');
  await result(ravi.page, 'The TT-101 instrument file was built with both calibrations and its audit trail.');

  // ================================================================ D18 external auditor in a second window
  begin('D18', 'External auditor reads records and has no export (N8)');
  const ext: Person = { key: 'ravi.external', name: 'Ravi Menon (external)', email: mail('ravi.external', 'auditfirm.test'), password: pw('ravi-ext'), org: ORG_CODE };
  const extAcc = await ok<{ acceptPath: string }>(E, 'POST', '/api/v1/external-accounts', { name: ext.name, email: ext.email, roleId: externalRole.id, siteIds: [site.id], recordTypeCodes: [CA],
    dateFrom: businessDate(-30), dateTo: businessDate(30), expiresOn: businessDate(13) }, 'external account'); // at most 14 days (external_account_lifetime_exceeded)
  await acceptInvitation(browser, extAcc.acceptPath, ext);
  const external = await open(browser, ext);
  await card(external.page, 'Switching to Ravi\'s external account', 'Sign-in is secure. Ravi now uses a time-limited outside auditor account: read only, no export.', CADENCE.SWITCH_MS);
  await ok(external.actor, 'GET', `/api/v1/pack-records/${ca1.id}`, undefined, 'the external auditor reads the record');
  await external.page.goto(`/records/pack/${CA}/${ca1.id}`);
  const n8 = await call(external.actor, 'POST', '/api/v1/exports', { kind: 'record_packet', entityType: 'instrument', entityId: instr.id, formats: ['readable', 'electronic'], deliveredTo: null, cover: true }, 'N8');
  expect(n8.status, 'N8 the external account cannot export').toBe(403);
  await card(external.page, 'Outside auditor (Ravi, external)', 'An outside auditor gets a dated, read-only account limited to the records named. Exports stay with staff.');
  await result(external.page, 'The external account read the record; its export was refused.');

  // ================================================================ D19 CSV import of outside history
  begin('D19', 'CSV import: imported, unsigned rows; a regulated type row refused (N9); re-import gives no duplicates');
  const csv = ['external_key,site_code,record_kind,location,owner,reference,source_system,original_record_date,description',
    `K-1,${SITE_CODE},imported,Lab LIMS shelf 3,QA Lab,LOG-2025-061,Old CMMS,2025-06-10,Cooler log carried over (synthetic)`,
    `K-2,${SITE_CODE},outside,Supplier binder,Purchasing,COA-88,Supplier portal,2025-07-02,Supplier certificate (synthetic)`,
    `K-3,${SITE_CODE},${CA},Line 2,QA Lab,CA-OLD-1,Old CMMS,2025-08-01,An old corrective action (synthetic)`].join('\n') + '\n';
  const importOnce = async (dryNamed: boolean) => {
    const up = await ok<{ id: string }>(E, 'POST', '/api/v1/imports', { kind: 'food_outside_records', fileName: 'outside-records.csv', contentBase64: Buffer.from(csv).toString('base64') }, 'stage the CSV');
    const v1 = await ok<{ rowVersion: number }>(E, 'GET', `/api/v1/imports/${up.id}`);
    await call(E, 'POST', `/api/v1/imports/${up.id}/dry-run`, { mode: 'create_only', skipBadRows: true, rowVersion: v1.rowVersion }, dryNamed ? 'N9' : undefined);
    const bad = items<{ messages?: { text: string }[] }>(await ok(E, 'GET', `/api/v1/imports/${up.id}/rows?page=1&pageSize=50&outcome=error`));
    const v2 = await ok<{ rowVersion: number }>(E, 'GET', `/api/v1/imports/${up.id}`);
    await ok(E, 'POST', `/api/v1/imports/${up.id}/commit`, { mode: 'create_only', skipBadRows: true, rowVersion: v2.rowVersion }, 'commit the good rows');
    const all = items<{ outcome: string }>(await ok(E, 'GET', `/api/v1/imports/${up.id}/rows?page=1&pageSize=50`));
    return { id: up.id, bad, all };
  };
  const first = await importOnce(true);
  const refusedRow = first.bad.some((r) => (r.messages ?? []).some((m) => m.text.startsWith('regulated_type_not_importable')));
  expect(refusedRow, 'N9 the regulated type row is refused in the dry run').toBe(true);
  if (refusedRow) { neg('N9').seen += 1; current.named += 1; }
  const second = await importOnce(false);
  expect(second.all.filter((r) => /created|inserted/i.test(r.outcome)), 're-import creates no duplicates').toHaveLength(0);
  await elena.page.goto(`/imports/${first.id}`);
  await wording(elena.page);
  await card(elena.page, 'Outside records import (Elena)', 'Old paper and outside records come in by CSV, marked imported and unsigned. A regulated record type is never imported; a second import adds nothing twice.');
  await result(elena.page, 'Two outside records imported unsigned; the corrective action row refused; re-import added none.');

  // ================================================================ D20 the eight reports
  begin('D20', 'The eight reports with definition version and formula; export');
  const REPORTS = ['cmp_calibration', 'food.sanitation_vs_due', 'food.corrective_actions', 'food.review_tasks', 'food.skipped_release_steps', 'food.part_warnings', 'food.part_approvals'];
  const defs = items<{ code: string; formulaText?: string; definitionVersion?: number | string }>(await ok(A, 'GET', '/api/v1/reports/compliance'));
  for (const c of REPORTS) {
    const d = defs.find((x) => x.code === c);
    // hard again (Gate 4, D20 fixed: cmp_calibration carries formula text and definition version, 25e48836)
    expect(d?.formulaText ?? '', `${c} carries its formula text`).not.toBe('');
    await aisha.page.goto(`/reports/compliance/${c}`);
    await expect(aisha.page.getByTestId('report-formula')).toContainText(/Definition version/);
    await wording(aisha.page);
  }
  const csvCal = await call(R, 'GET', `/api/v1/inventory/calibration/export.csv?siteId=${site.id}`);
  expect(csvCal.status, 'the eighth: the calibration history CSV').toBeLessThan(300);
  const exp = await call(R, 'GET', `/api/v1/reports/food.corrective_actions/export.csv?siteId=${site.id}`);
  expect(exp.status, 'a report export').toBeLessThan(300);
  await card(aisha.page, 'Reports (Aisha)', 'Eight Food reports, each with its definition version and the formula in words, so a figure can be traced to how it is counted.');
  await result(aisha.page, 'Eight reports read with their formulas; the corrective action list exported.');

  // ================================================================ D21 Tom's floor list
  begin('D21', 'Food floor list for Tom: one list, tap count');
  await tom.page.goto('/food/floor');
  const siteSelect = tom.page.locator('#ff-site');
  if (await siteSelect.count()) await siteSelect.selectOption({ label: SITE_NAME }).catch(() => undefined);
  const floor = await ok<{ items: { kind: string; id: string }[] }>(T, 'GET', `/api/v1/food/floor?siteId=${site.id}`);
  let taps = 0;
  if (floor.items.length) {
    await expect(tom.page.getByTestId('food-floor')).toBeVisible();
    await tom.page.getByTestId('food-floor').getByRole('link').first().click();
    taps += 1;
    await expect(tom.page).toHaveURL(/\/(work-orders|reviews|parts\/calibration)\//);
    expect(taps, `taps from the list to the work screen within the target ${tapTarget}`).toBeLessThanOrEqual(tapTarget);
  } else await expect(tom.page.getByText('Nothing is assigned to you at this site.')).toBeVisible();
  current.notes.push(`${floor.items.length} floor items; ${taps} tap(s) to the work screen (target ${tapTarget})`);
  await card(tom.page, 'Floor list (Tom)', 'One list of Tom\'s Food work at Plant 1, overdue first. One tap opens the screen where the work is done.');
  await result(tom.page, `Tom's Food work in one list; ${taps || 'no'} tap to open it.`);

  // ================================================================ D22 retention view, retire a test instrument
  begin('D22', 'Retention defaults with citation and "unverified"; retire a test instrument');
  const ret = await call(E, 'GET', `/api/v1/pack-records/${ca1.id}/retention`);
  expect(ret.status, 'the retention panel').toBe(200);
  expect(ret.text, 'the retention source is marked unverified').toMatch(/unverified/i);
  await elena.page.goto(`/records/pack/${CA}/${ca1.id}`);
  await expect(elena.page.getByTestId('pack-retention-citation')).toBeVisible();
  const p9 = await ok<{ rowVersion?: number }>(E, 'GET', `/api/v1/assets/${probe.id}`);
  await ok(E, 'POST', `/api/v1/assets/${probe.id}/retire`, { reasonText: 'Test probe no longer used (demo)', children: null, rowVersion: p9.rowVersion, effectiveAt: null, backdateReason: null, reasonValueId: null }, 'retire TP-9');
  current.notes.push('adequacy stamps are written by the Worker retention pass (read back in the run report when present)');
  await card(elena.page, 'Retention (Elena)', 'Each record shows how long it is kept and the source of that rule, marked unverified until counsel confirms. Retiring an instrument starts its records\' clock.');
  await result(elena.page, 'Retention shown with its source; TP-9 retired, its records keep their retention.');

  // ================================================================ D23 Nadia: cross-org by id
  begin('D23', 'Second organization reads the first organization\'s record and instrument by id (N10)');
  const nadia = await open(browser, nadiaP);
  await card(nadia.page, 'Switching to Nadia at Bravo', 'Sign-in is secure. Nadia runs another company on the same installation and tries Cedar Valley ids directly.', CADENCE.SWITCH_MS);
  const N = nadia.actor;
  const x1 = await call<{ type?: string; title?: string; detail?: string }>(N, 'GET', `/api/v1/pack-records/${ca1.id}`, undefined, 'N10a');
  const x2 = await call<{ type?: string; title?: string; detail?: string }>(N, 'GET', `/api/v1/assets/${instr.id}`, undefined, 'N10b');
  const u1 = await call<{ type?: string; title?: string; detail?: string }>(N, 'GET', `/api/v1/pack-records/${UNKNOWN_ID}`, undefined, 'N10c');
  const u2 = await call<{ type?: string; title?: string; detail?: string }>(N, 'GET', `/api/v1/assets/${UNKNOWN_ID}`, undefined, 'N10d');
  const shape = (b: { type?: string; title?: string; detail?: string }) => ({ type: b?.type, title: b?.title, detail: b?.detail });
  expect(shape(x1.body), 'the cross-org record body equals the unknown-id body').toEqual(shape(u1.body));
  expect(shape(x2.body), 'the cross-org asset body equals the unknown-id body').toEqual(shape(u2.body));
  await result(nadia.page, 'Bravo sees "not found" for Cedar Valley ids, exactly as for ids that do not exist.');

  // ================================================================ D24 Food off: refused with the list; close; off; records readable
  begin('D24', 'Switch Food off with an open corrective action: refused with the list (N11); close it; switch off; records remain readable');
  const n11 = await call<{ items?: { kind: string; recordId: string }[] }>(E, 'POST', `/api/v1/packs/${foodPack!.packId}/switch`, { scope: 'site', siteId: site.id, state: 'off', reason: 'Plant 1 stops Food records (demo)', noticeConfirmations: null }, 'N11');
  expect(n11.status, 'N11 switch-off is refused while a corrective action is open').toBe(409);
  expect((n11.body.items ?? []).some((i) => i.recordId === ca2.id), 'the open corrective action is in the list').toBe(true);
  await elena.page.goto('/admin/packs');
  await card(elena.page, 'Turning Food off (Elena)', 'A pack cannot be turned off while its regulated records are still open. The refusal lists each one to close first.');
  await signSlotInUi(tom, CA, ca2.id, 2);
  await expect.poll(async () => (await record(E, ca2.id)).status, { timeout: 30_000 }).toBe('closed');
  type Blockers = { items?: { kind: string; recordId: string }[] };
  const blockersRead = async () => items<{ kind: string; recordId: string }>(await ok<Blockers>(E, 'GET', `/api/v1/packs/${foodPack!.packId}/switch-blockers?siteId=${site.id}`));
  // the closed corrective action and the approved calibrations raise review tasks (Worker); a person cancels them with a reason before the switch-off
  await pollUntil('the review task of the second corrective action is raised', async () => items<{ id: string; subjectId?: string | null }>(await ok(E, 'GET', '/api/v1/reviews/tasks?state=open')),
    (v) => v.some((t) => t.subjectId === ca2.id), 240_000).catch(() => current.notes.push('no review task raised for the second corrective action within 4 minutes'));
  for (const b of (await blockersRead()).filter((x) => x.kind === 'open_review_task')) {
    await ok(E, 'POST', `/api/v1/reviews/tasks/${b.recordId}/cancel`, { reason: 'Food records stop at Plant 1; review not needed (demo)' }, 'cancel an open review task');
  }
  expect(await blockersRead(), 'nothing blocks the switch-off now').toEqual([]);
  await ok(E, 'POST', `/api/v1/packs/${foodPack!.packId}/switch`, { scope: 'site', siteId: site.id, state: 'off', reason: 'Plant 1 stops Food records (demo)', noticeConfirmations: null }, 'Food off at Plant 1');
  await ok(E, 'GET', `/api/v1/pack-records/${ca1.id}`, undefined, 'records remain readable');
  await elena.page.goto(`/records/pack/${CA}/${ca1.id}`);
  await expect(elena.page.getByRole('main')).toContainText('Filler line 2 seal leak');
  await result(elena.page, 'Refused with the list; after closing it Food turned off, and every record still opens.');

  // ================================================================ D25 closing card
  begin('D25', 'Closing card');
  await card(elena.page, 'What you saw', [
    'Signatures with password and code, two people per record.', 'Signed records never change; addenda are dated.', 'Machines never sign or approve.',
    'Calibrations show their formula; late entries ask why.', 'Instrument files and inspection copies in one request.', 'Each company sees only its own records.',
  ].join(' '), CADENCE.CLOSE_MS);
  await hold(elena.page, CADENCE.TAIL_MS);

  // ================================================================ logs and the pass rule
  current.endedAt = Date.now();
  mark('step-end', current.name);
  const sorted = [...timing].sort((a, b) => a.t - b.t);
  for (let i = 1; i < sorted.length; i++) {
    const prevEnd = sorted[i - 1].t + (['screen-card', 'result'].includes(sorted[i - 1].kind) ? (sorted[i - 1].ms ?? 0) : 0);
    const gap = sorted[i].t - prevEnd;
    if (gap > CADENCE.MAX_SILENT_MS && sorted[i].step !== 'prep') timing.push({ t: prevEnd, kind: 'silent-gap', step: sorted[i].step, text: `${gap} ms before "${sorted[i].text.slice(0, 80)}"`, ms: gap });
  }
  const dir = outDir();
  writeFileSync(join(dir, 'requests.json'), JSON.stringify(requests, null, 2));
  writeFileSync(join(dir, 'timing.json'), JSON.stringify(timing.sort((a, b) => a.t - b.t), null, 2));
  const unexpected = table.reduce((n, r) => n + r.unexpected, 0);
  const lines = ['step | requests | named negatives | unexpected'];
  for (const r of table) lines.push(`${r.step} ${r.name} | ${r.requests} | ${r.named} | ${r.unexpected}${r.notes.length ? '  <- ' + r.notes.join('; ') : ''}`);
  for (const n of NEGATIVES) lines.push(`${n.id} (${n.step}) ${n.method} ${n.status} ${n.code ?? '(no code)'} ${n.what}: seen ${n.seen}`);
  lines.push(`silent gaps: ${timing.filter((t) => t.kind === 'silent-gap').length} (explained in the run report, rule 23)`);
  lines.push(`unexpected failures: ${unexpected}`);
  console.log(lines.join('\n'));
  writeFileSync(join(dir, 'summary.txt'), lines.join('\n'));
  await test.info().attach('run15 walkthrough summary', { body: lines.join('\n'), contentType: 'text/plain' });
  for (const s of [elena, sam, tom, aisha, ravi, external, nadia]) await s.ctx.close();
  await keyCtx.dispose();
  expect(unexpected, 'unexpected failures: 0').toBe(0);
  for (const n of NEGATIVES) expect(n.seen, `${n.id} seen exactly once`).toBe(1);
});
