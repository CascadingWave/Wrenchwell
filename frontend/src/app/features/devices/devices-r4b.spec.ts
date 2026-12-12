import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Route, Router, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Component } from '@angular/core';
import { Session } from '../../core/session';
import { Toast } from '../../shell/toast';
import { leaveGuard } from '../../shell/dirty';
import { routes as appRoutes } from '../../app.routes';

/**
 * Run 8 R4b WEB (QA Engineer, red first: the devices screens do not exist yet). MR8-21 (+ MR8-20 push settings, MOB-20 wipe, MOB-22 mode flag,
 * MOB-23 registry columns, PLT-19-R8 settings bounds). Every screen is reached through the ONE lazy parent the app declares at 'admin/devices'
 * (app.routes, loadChildren; K8-50), found at run time: while it is missing every screen test lands on the blank page and fails on its own
 * assertion (no import of a file that does not exist yet, no component class name guessed).
 *
 * Sole UI source: design/ui-spec/scr-dev-list, -detail, -quarantine, -conflicts, -settings, -push-settings. Rulings override the mockups (SA-4):
 *  - K8-50: conflicts is a CHILD route /admin/devices/conflicts (mockup /devices/conflicts) guarded work_orders.edit, so the parent cannot be
 *    guarded devices.view (a planner reaches conflicts, MR8-21-AC3); every other child is guarded devices.view (its own guard).
 *  - K8-50: the quarantine LIST is devices.view (mockup: devices.administer); accept/reject need devices.administer.
 *  - K8-49 / K8-61(1): a settings save writes a RULE DRAFT (200 {status:'pending_approval'}), so the screen says it waits for approval
 *    (the mockup's "Settings saved ... devices pick up the new values" state is superseded); a second pending draft is 409; an out-of-range
 *    value is 422 with the bound stated by the server (MobileSettingBounds.BoundMessage), shown at the field.
 *  - K8-56: an ENABLING push change is a proposal another administrator approves; cw_relay needs the hosted acknowledgement; non-fake needs a
 *    credential; the credential is only ever "Set" (PushSettingsView.Credential).
 *  - K8-57: the mode flag is PUT /devices/{id}/mode {mode}, devices.administer (the mockup has no mode control: QA names it, below).
 *  - K8-61(3): revoke is allowed on a device mid-wipe (wipe_requested, RevokedAt null).
 * K8-62 (Developer ruling on the QA findings, amended in this file): settings adds refresh idle / absolute days and the daily upload quota in
 * the mockup's field pattern, auto-lock in MINUTES (seconds in the PUT), no late-entry margin, helper text = the server's bounds; the mode
 * control is ABSENT without devices.administer; quarantine rows carry deviceName, kind, recordLabel; conflict rows carry workOrderNumber
 * (additive server fields, backend reds in backend/tests/Wrenchwell.Tests.Integration/Run8/R4bDtoTests.cs).
 * Server contract (built, read from source - the built shape wins):
 *   GET /devices?kind&status&page&pageSize -> {items: DeviceRow[], total}; DeviceRow {id, kind native|browser, userId, userName, deviceName,
 *     platform, appVersion, mode, status active|revoked|wipe_requested|wipe_acknowledged|wiped, lastSignInAt, lastSyncAt, unsyncedCount, stale}.
 *     No search parameter exists (a q is ignored by the server, so this fixture ignores it too); GET /devices/{id} 404s a browser row.
 *   GET /devices/{id} -> {row: DeviceRow, revokedAt, revokedReason, wipeRequestedAt, rowVersion}
 *   POST /devices/{id}/revoke {reason} (3+ chars) | /wipe {finalSync, reason} | /cancel-wipe {reason?} ; PUT /devices/{id}/mode {mode}
 *   GET /devices/quarantine -> {items: QuarantineItemRow[]} (devices.view); POST /devices/quarantine/{id}/accept|reject {reason} (3..500)
 *   GET /sync-conflicts -> {items: SyncConflictRow[]}; POST /sync-conflicts/{id}/resolve {choice server|device|merged, reason (3..500)}
 *   GET|PUT /devices/settings (devices.administer) DeviceSettingsView / DeviceSettingsUpdate (any subset)
 *   GET|PUT /devices/push-settings, POST /devices/push-settings/{id}/approve (devices.administer)
 * Selector contract the builder must honour (QA proposals, listed in the QA report): h1 "Devices" / the device name / "Held entries" /
 * "Sync conflicts" / "Mobile settings" / "Push settings"; list filters labelled "Search" and "State"; detail buttons "Revoke device",
 * "Wipe device", "Cancel wipe"; dialogs carry a field labelled "Reason"; the wipe dialog's two radio choices (wait = finalSync true, the
 * default; "Wipe now" = finalSync false with the loss-accepted wording); the mode control is a select or radio group labelled /mode/ with
 * Personal and Workstation; forms keyed data-ww-form: dev-list filter (role="search"), dev-revoke, dev-wipe, dev-mode, dev-quarantine-decision,
 * dev-conflict-resolve, dev-settings, dev-push-settings (8 forms; MEASURED_FORMS 334 -> 342).
 */

const ME = 'u-me';
const SITE = { id: 's1', name: 'Northgate Plant', shortCode: 'NG1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const ADMIN = ['devices.view', 'devices.administer', 'work_orders.view', 'work_orders.edit'];
const VIEWER = ['devices.view'];
const PLANNER = ['work_orders.view', 'work_orders.edit'];
const TECH = ['work_orders.view', 'work_orders.execute'];

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: ME, name: 'Avery Admin', email: 'admin@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions, sites: [SITE],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

const path = (r: { url: string }) => r.url.split('?')[0];
const tick = (ms = 0) => new Promise((r) => setTimeout(r, ms));

function param(req: TestRequest, key: string): string | null {
  return req.request.params.get(key) ?? new URLSearchParams(req.request.urlWithParams.split('?')[1] ?? '').get(key);
}

async function request(http: HttpTestingController, url: string, method: string, h?: { detectChanges(): void }): Promise<TestRequest> {
  for (let i = 0; i < 100; i++) {
    const found = http.match((r) => path(r) === url && r.method === method);
    if (found.length) return found[found.length - 1];
    await tick(i < 20 ? 0 : 25);
    h?.detectChanges();
  }
  throw new Error(`no ${method} request to ${url}`);
}

const seen: TestRequest[] = [];

/** A GET answered with an error status by pump. */
class Fail {
  constructor(readonly status: number, readonly body: object) {}
}

async function pump(http: HttpTestingController, table: Record<string, unknown>, rounds = 8): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    for (const r of http.match((x) => x.method === 'GET' && path(x) in table)) {
      seen.push(r);
      const body = table[path(r.request)];
      if (body instanceof Fail) r.flush(body.body, { status: body.status, statusText: 'Error' });
      else r.flush((typeof body === 'function' ? (body as (q: TestRequest) => unknown)(r) : body) as object);
    }
    await tick();
  }
}

async function settle(h: { detectChanges(): void }): Promise<void> {
  for (let i = 0; i < 6; i++) {
    await tick();
    h.detectChanges();
  }
}

const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();
const nameOf = (b: Element) => b.getAttribute('aria-label') || text(b);
const buttons = (root: ParentNode, name: RegExp) => [...root.querySelectorAll('button')].filter((b) => name.test(nameOf(b))) as HTMLButtonElement[];
const isOff = (c: HTMLElement) => c.matches(':disabled') || c.getAttribute('aria-disabled') === 'true';
const enabledButtons = (root: ParentNode, name: RegExp) => buttons(root, name).filter((b) => !isOff(b));

type Control = HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement;

function fields(root: ParentNode, label: RegExp): Control[] {
  const out: Control[] = [];
  for (const l of [...root.querySelectorAll('label')]) {
    if (!label.test(text(l))) continue;
    const id = l.getAttribute('for');
    const c = id ? (root.querySelector(`[id="${id}"]`) ?? l.ownerDocument.getElementById(id)) : l.querySelector('input, select, textarea');
    if (c && !out.includes(c as Control)) out.push(c as Control);
  }
  return out;
}

const field = (root: ParentNode, label: RegExp): Control | null => fields(root, label)[0] ?? null;
const labelOf = (c: HTMLElement) => text(c.id ? c.ownerDocument.querySelector(`label[for="${c.id}"]`) : null) || text(c.closest('label'));

function set(c: Control, value: string): void {
  c.value = value;
  c.dispatchEvent(new Event('input', { bubbles: true }));
  c.dispatchEvent(new Event('change', { bubbles: true }));
}

function fill(root: ParentNode, label: RegExp, value: string): void {
  const c = field(root, label);
  if (!c) throw new Error(`no field labelled ${label}`);
  set(c, value);
}

/** Chooses by value or by words in a select or in a radio group whose legend / aria-label matches. */
function choose(root: ParentNode, label: RegExp, value: string, words: RegExp): void {
  const s = fields(root, label).find((c) => c.tagName === 'SELECT') as HTMLSelectElement | undefined;
  if (s) {
    const o = [...s.options].find((x) => x.value === value) ?? [...s.options].find((x) => words.test(text(x)));
    if (!o) throw new Error(`no option ${value} in ${labelOf(s)}`);
    s.value = o.value;
    s.dispatchEvent(new Event('change', { bubbles: true }));
    return;
  }
  const radios = ([...root.querySelectorAll('fieldset, [role="radiogroup"], [role="group"]')] as HTMLElement[])
    .filter((g) => label.test(text(g.querySelector('legend')) || g.getAttribute('aria-label') || ''))
    .flatMap((g) => [...g.querySelectorAll('input[type="radio"]')] as HTMLInputElement[]);
  const r = radios.find((x) => x.value === value) ?? radios.find((x) => words.test(labelOf(x)));
  if (!r) throw new Error(`no select or radio group ${label} with ${value}`);
  r.click();
}

function check(root: ParentNode, label: RegExp, on = true): void {
  const c = fields(root, label).find((x) => (x as HTMLInputElement).type === 'checkbox' || x.getAttribute('role') === 'switch') as HTMLInputElement | undefined;
  if (!c) throw new Error(`no checkbox labelled ${label}`);
  if (c.checked !== on) c.click();
}

function describedText(c: HTMLElement): string {
  const ids = (c.getAttribute('aria-describedby') ?? '').split(/\s+/).filter(Boolean);
  return ids.map((id) => text(c.ownerDocument.getElementById(id))).join(' ');
}

/** The error text bound to a control: its aria-describedby, or the .ww-error / alert inside its field. */
function errorAt(c: Element | null | undefined): string {
  if (!c) return '';
  const box = c.closest('.ww-field, fieldset, [role="group"]');
  return `${describedText(c as HTMLElement)} ${[...(box?.querySelectorAll('.ww-error, [role="alert"], .ww-hint') ?? [])].map((e) => text(e)).join(' ')}`.trim();
}

function form(...keys: string[]): HTMLFormElement | null {
  for (const key of keys) {
    const f = document.querySelector(`form[data-ww-form="${key}"]`) as HTMLFormElement | null;
    if (f) return f;
  }
  return null;
}

/** An open dialog (Material overlay, native dialog or an inline alertdialog), else null. */
const dialog = () => document.querySelector('[role="alertdialog"], [role="dialog"], dialog[open]') as HTMLElement | null;

/** The smallest table row / list item / card holding the needle. */
const rowOf = (root: ParentNode, needle: string) =>
  ([...root.querySelectorAll('tbody tr, li, .ww-card, [role="row"]')].filter((r) => text(r).includes(needle)).sort((a, b) => text(a).length - text(b).length)[0] as HTMLElement | undefined);

const visible = (el: Element) => `${text(el)} ${text(document.querySelector('.cdk-overlay-container'))} ${TestBed.inject(Toast).current()?.text ?? ''}`;
const alerts = (el: Element) => [...el.querySelectorAll('[role="alert"], .ww-banner--error'), ...document.querySelectorAll('.cdk-overlay-container [role="alert"]')].map((e) => text(e)).join(' | ');
const routerUrl = () => TestBed.inject(Router).url;

function problem(status: number, detail: string, errors?: Record<string, string[]>) {
  return { type: status === 422 ? 'urn:wrenchwell:problem:validation' : 'urn:wrenchwell:problem:conflict', title: status === 422 ? 'Validation failed' : 'Conflict', status, detail, traceId: 't', ...(errors ? { errors } : {}) };
}
const statusText = (s: number) => ({ 403: 'Forbidden', 409: 'Conflict', 422: 'Unprocessable Entity' } as Record<number, string>)[s] ?? 'Error';

// ------------------------------------------------------------------------------------------------ fixtures (synthetic)

const API = '/api/v1';
const DEVICES_URL = `${API}/devices`;
const DEVICE_URL = (id: string) => `${DEVICES_URL}/${id}`;
const QUARANTINE_URL = `${DEVICES_URL}/quarantine`;
const CONFLICTS_URL = `${API}/sync-conflicts`;
const SETTINGS_URL = `${DEVICES_URL}/settings`;
const PUSH_URL = `${DEVICES_URL}/push-settings`;

const now = Date.now();
const ago = (h: number) => new Date(now - h * 3600_000).toISOString();

const ROW = (o: Record<string, unknown> = {}) => ({
  id: 'd1', kind: 'native', userId: 'u-rex', userName: 'Rex Operator', deviceName: 'iPhone 15 (Rex)', platform: 'ios', appVersion: '1.0.3',
  mode: 'personal', status: 'active', lastSignInAt: ago(2), lastSyncAt: ago(2), unsyncedCount: 2, stale: false, ...o,
});
const D1 = ROW();
const D2 = ROW({ id: 'd2', userId: 'u-tess', userName: 'Tess Technician', deviceName: 'Stores tablet 2', platform: 'android', appVersion: '1.0.1',
  mode: 'workstation', lastSignInAt: ago(24 * 20), lastSyncAt: ago(24 * 20), unsyncedCount: 7, stale: true });
const D3 = ROW({ id: 'd3', userId: 'u-jo', userName: 'Jo Mechanic', deviceName: 'Galaxy A54 (Jo)', platform: 'android', appVersion: '1.0.2',
  status: 'revoked', unsyncedCount: 4 });
const B1 = ROW({ id: 'b1', kind: 'browser', userId: 'u-me', userName: 'Avery Admin', deviceName: 'Chrome on Windows', platform: null, appVersion: null,
  mode: null, lastSyncAt: null, unsyncedCount: null });

/** GET /devices honouring the server's two filters (kind, status); a search parameter is ignored exactly as the server ignores it. */
function deviceList(r: TestRequest) {
  const kind = param(r, 'kind');
  const status = param(r, 'status');
  const items = [D1, D2, D3, B1].filter((d) => (!kind || d.kind === kind) && (!status || (d.kind === 'native' && d.status === status)));
  return { items, total: items.length };
}

const DETAIL = (row: Record<string, unknown>, o: Record<string, unknown> = {}) => ({ row, revokedAt: null, revokedReason: null, wipeRequestedAt: null, rowVersion: 3, ...o });

const HELD = (o: Record<string, unknown> = {}) => ({
  id: 'q1', kind: 'time_entry', method: 'POST', path: '/api/v1/work-orders/w1284/time', reasonCode: 'device_revoked', status: 'held', deviceId: 'd3',
  userId: 'u-jo', userName: 'Jo Mechanic', deviceName: 'Galaxy A54 (Jo)', recordLabel: 'WO-001284', occurredAt: ago(5), createdAt: ago(3), decidedBy: null, decidedAt: null, decisionReason: null, ...o,
});
const QUARANTINE = { items: [HELD(), HELD({ id: 'q2', kind: 'note', path: '/api/v1/work-orders/w1260/notes', userId: ME, userName: 'Avery Admin', deviceId: 'd9', deviceName: 'Pixel 8 (Avery)', recordLabel: 'WO-001260' })] };

const CONFLICT = (o: Record<string, unknown> = {}) => ({
  id: 'c1', recordType: 'work_order', recordId: 'w1290', workOrderNumber: 'WO-001290', field: 'priority', deviceValue: 'High', serverValue: 'Medium', status: 'open',
  raisedBy: 'u-tess', raisedByName: 'Tess Technician', raisedAt: ago(1), resolvedBy: null, resolvedAt: null, resolutionReason: null, ...o,
});
const CONFLICTS = { items: [CONFLICT(), CONFLICT({ id: 'c2', recordId: 'w1296', workOrderNumber: 'WO-001296', field: 'scheduledDate', deviceValue: '2026-11-15', serverValue: '2026-11-18', raisedByName: 'Jo Mechanic' })] };

const SETTINGS = { horizonDays: 7, storageLimitMb: 500, offlineSignInHours: 48, autoLockSeconds: 120, pinFailures: 5, workstationIdleMinutes: 5,
  finalSyncWindowSeconds: 120, uploadQuotaMbPerDay: 500, refreshIdleDays: 14, refreshAbsoluteDays: 30, accessMinutes: 15,
  // K8-62 ruling: GET /devices/settings carries the server's bounds keyed by field {min, max, unit} (MobileSettingBounds, MobileContracts.cs:92-101)
  bounds: {
    horizonDays: { min: 1, max: 30, unit: 'days' }, storageLimitMb: { min: 100, max: 4096, unit: 'megabytes' },
    offlineSignInHours: { min: 1, max: 336, unit: 'hours' }, autoLockSeconds: { min: 30, max: 900, unit: 'seconds' },
    pinFailures: { min: 3, max: 10, unit: 'failed attempts' }, workstationIdleMinutes: { min: 1, max: 30, unit: 'minutes' },
    finalSyncWindowSeconds: { min: 30, max: 600, unit: 'seconds' }, uploadQuotaMbPerDay: { min: 50, max: 4096, unit: 'megabytes' },
    refreshIdleDays: { min: 1, max: 30, unit: 'days' }, refreshAbsoluteDays: { min: 1, max: 60, unit: 'days' },
  } as Record<string, { min: number; max: number; unit: string }>,
};
/** The same view with bounds no client could hard-code: proves the helper text is READ from the response. */
const SETTINGS_ODD_BOUNDS = { ...SETTINGS, bounds: { ...SETTINGS.bounds,
  horizonDays: { min: 2, max: 21, unit: 'days' }, refreshIdleDays: { min: 3, max: 27, unit: 'days' },
  refreshAbsoluteDays: { min: 4, max: 57, unit: 'days' }, uploadQuotaMbPerDay: { min: 64, max: 3072, unit: 'megabytes' } } };

const PUSH = (o: Record<string, unknown> = {}) => ({ provider: 'fake', payloadMode: 'minimal', enabled: false, credential: null, hostedExceptionAcknowledgedAt: null,
  hostedExceptionAcknowledgedBy: null, quietHoursRespected: true, badgeCountEnabled: false, version: 0, pending: null, ...o });
const PENDING = (o: Record<string, unknown> = {}) => ({ proposalId: 'p1', version: 3, provider: 'expo', payloadMode: 'minimal', enabled: true, credentialSet: true,
  proposedBy: 'u-olivia', proposedByName: 'Olivia Admin', proposedAt: ago(1), ...o });

const COMMON: Record<string, unknown> = {
  [DEVICES_URL]: deviceList,
  [DEVICE_URL('d1')]: DETAIL(D1),
  [DEVICE_URL('d2')]: DETAIL(D2),
  [DEVICE_URL('d3')]: DETAIL(D3, { revokedAt: ago(3), revokedReason: 'Phone reported lost' }),
  [QUARANTINE_URL]: QUARANTINE,
  [CONFLICTS_URL]: CONFLICTS,
  [SETTINGS_URL]: SETTINGS,
  [PUSH_URL]: PUSH(),
  [`${API}/sites`]: [SITE],
};

@Component({ template: '' })
class Blank {}

/** Every route declared at 'admin/devices' anywhere in app.routes. */
function devicesParents(list: Routes = appRoutes, out: Route[] = []): Route[] {
  for (const r of list) {
    if (r.path === 'admin/devices') out.push(r);
    if (r.children) devicesParents(r.children, out);
  }
  return out;
}

/** Every route path of the whole app tree (eager), to prove no devices route is declared eagerly elsewhere. */
function allPaths(list: Routes = appRoutes, prefix = '', out: string[] = []): string[] {
  for (const r of list) {
    const full = [prefix, r.path ?? ''].filter(Boolean).join('/');
    out.push(full);
    if (r.children) allPaths(r.children, full, out);
  }
  return out;
}

async function lazyChildren(): Promise<Routes> {
  const p = devicesParents().find((r) => !!r.loadChildren);
  if (!p) throw new Error("no lazy route 'admin/devices' (loadChildren) in app.routes");
  const loaded = (await (p.loadChildren as () => Promise<unknown>)()) as Routes | { default?: Routes; routes?: Routes };
  const list = Array.isArray(loaded) ? loaded : (loaded.default ?? loaded.routes);
  if (!Array.isArray(list)) throw new Error('admin/devices loadChildren did not answer a route table');
  return list;
}

function bed(): HttpTestingController {
  const parent = devicesParents().find((r) => !!r.loadChildren);
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
      ...(parent ? [{ path: 'admin/devices', loadChildren: parent.loadChildren, canMatch: parent.canMatch, canActivate: parent.canActivate } as Route] : []),
      { path: 'denied', component: Blank },
      { path: '**', component: Blank },
    ])],
  });
  return TestBed.inject(HttpTestingController);
}

type Opened = { el: HTMLElement; h: RouterTestingHarness; http: HttpTestingController; table: Record<string, unknown> };

async function open(url: string, table: Record<string, unknown> = {}, permissions = ADMIN): Promise<Opened> {
  seen.length = 0;
  const http = bed();
  signInAs(permissions);
  const all = { ...COMMON, ...table };
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl(url);
  await pump(http, all);
  await nav;
  await settle(h);
  await pump(http, all, 4);
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, h, http, table: all };
}

/** Answers the GETs a step makes after a click (with an optional changed table), then renders. */
async function step(o: Opened, table: Record<string, unknown> = {}): Promise<HTMLElement> {
  o.table = { ...o.table, ...table };
  await settle(o.h);
  await pump(o.http, o.table, 4);
  await settle(o.h);
  o.el = o.h.routeNativeElement as HTMLElement;
  return o.el;
}

const h1 = (el: Element) => text(el.querySelector('h1'));

/** Submits a form the way a person does: its primary submit button when there is one, else a submit event. */
function submit(f: HTMLFormElement, name?: RegExp): void {
  const b = (name ? buttons(f, name).pop() : undefined) ?? (f.querySelector('button[type="submit"]') as HTMLButtonElement | null);
  if (b) b.click();
  else f.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
}

afterEach(() => {
  document.querySelectorAll('.cdk-overlay-container').forEach((c) => (c.innerHTML = ''));
});

// ================================================================================================ route table (K8-50)

describe('app.routes, Run 8 R4b devices group (K8-50, MR8-21-AC3/AC4)', () => {
  const CHILDREN = ['', ':id', 'quarantine', 'settings', 'push-settings', 'conflicts'];

  it('R8R4B_ROUTES_GivenAppRoutes_WhenResolved_ThenAdminDevicesIsOneLazyParentWithNoEagerComponent', () => {
    const p = devicesParents();
    expect(p.length, "exactly one 'admin/devices' route").toBe(1);
    expect(!!p[0].loadChildren, 'it loads its children lazily (MR8-21-AC4: devices is a lazy chunk)').toBe(true);
    expect(p[0].component, 'no eager component').toBeUndefined();
    expect(p[0].loadComponent, 'a parent of children, not a single lazy page').toBeUndefined();
    expect(allPaths().filter((x) => x.startsWith('admin/devices/') || x.startsWith('devices/')), 'no device child declared eagerly, no separate /devices prefix').toEqual([]);
  });

  it('R8R4B_ROUTES_GivenTheLazyTable_WhenLoaded_ThenTheSixScreensExistOnceAreGuardedLeaveGuardedAndTitled', async () => {
    const list = await lazyChildren();
    for (const c of CHILDREN) {
      const all = list.filter((r) => (r.path ?? '') === c);
      expect(all.length, `exactly one route '${c}' under /admin/devices`).toBe(1);
      const r = all[0];
      expect(!!r.loadComponent || !!r.component, `'${c}' renders a page`).toBe(true);
      expect((r.canActivate ?? []).length + (r.canMatch ?? []).length, `'${c}' carries its own guard (the parent cannot: conflicts is work_orders.edit)`).toBeGreaterThan(0);
      expect(r.canDeactivate ?? [], `'${c}' asks before losing unsaved changes (UX1 9.10)`).toContain(leaveGuard);
      expect(String(r.title ?? ''), `'${c}' is titled "<screen> - Wrenchwell"`).toMatch(/ - Wrenchwell$/);
    }
    const at = (p: string) => list.findIndex((r) => (r.path ?? '') === p);
    for (const literal of ['quarantine', 'settings', 'push-settings', 'conflicts']) {
      expect(at(literal), `'${literal}' is matched before ':id'`).toBeLessThan(at(':id'));
    }
  });

  it('R8R4B_ROUTES_GivenATechnician_WhenTheDeviceUrlsAreOpened_ThenTheExistingDeniedPage (MR8-21-AC3 negative)', async () => {
    for (const url of ['/admin/devices', '/admin/devices/d1', '/admin/devices/quarantine', '/admin/devices/conflicts']) {
      TestBed.resetTestingModule();
      await open(url, {}, TECH);
      expect(routerUrl(), `${url} for a technician`).toBe('/denied');
    }
  });

  it('R8R4B_ROUTES_GivenAPlanner_WhenOpened_ThenConflictsIsReachedButTheRegistryIsDenied (MR8-21-AC3)', async () => {
    const o = await open('/admin/devices/conflicts', {}, PLANNER);
    expect(routerUrl(), 'the planner reaches the conflicts list').toBe('/admin/devices/conflicts');
    expect(seen.some((r) => path(r.request) === CONFLICTS_URL), 'the conflicts list was asked for').toBe(true);
    expect(text(o.el)).toContain('High');
    TestBed.resetTestingModule();
    await open('/admin/devices', {}, PLANNER);
    expect(routerUrl(), 'the registry needs devices.view').toBe('/denied');
  });

  it('R8R4B_ROUTES_GivenDevicesViewOnly_WhenOpened_ThenRegistryAndQuarantineListOpenButConflictsIsDenied (K8-50)', async () => {
    await open('/admin/devices', {}, VIEWER);
    expect(routerUrl()).toBe('/admin/devices');
    TestBed.resetTestingModule();
    await open('/admin/devices/quarantine', {}, VIEWER);
    expect(routerUrl(), 'the quarantine LIST is devices.view (K8-50 overrides the mockup)').toBe('/admin/devices/quarantine');
    TestBed.resetTestingModule();
    await open('/admin/devices/conflicts', {}, VIEWER);
    expect(routerUrl(), 'conflicts need work_orders.edit').toBe('/denied');
  });
});

// ================================================================================================ wiring (standing rule)

describe('wiring: the app route /admin/devices loads the devices feature', () => {
  it('R8R4B_WIRING_GivenTheRealAppRouteEntry_WhenNavigated_ThenTheDevicesListRendersFromGetDevices', async () => {
    const o = await open('/admin/devices');
    expect(seen.some((r) => path(r.request) === DEVICES_URL), 'GET /api/v1/devices was made by the routed page').toBe(true);
    expect(h1(o.el)).toBe('Devices');
    expect(text(o.el)).toContain('Stores tablet 2');
  });
});

// ================================================================================================ scr-dev-list (MR8-21-AC1, AC5; MOB-23)

describe('scr-dev-list (MR8-21-AC1, MOB-23)', () => {
  it('R8R4B_LIST_GivenThreeDevicesOneStale_WhenOpened_ThenEveryColumnAndTheStaleWord', async () => {
    const o = await open('/admin/devices');
    const heads = [...o.el.querySelectorAll('thead th')].map((t) => text(t));
    for (const col of [/^Device$/, /^User$/, /^Platform$/, /^App version$/, /^Last sync$/, /^Unsynced/, /^State$/]) {
      expect(heads.some((t) => col.test(t)), `column ${col}`).toBe(true);
    }
    const rex = rowOf(o.el, 'iPhone 15 (Rex)')!;
    const tablet = rowOf(o.el, 'Stores tablet 2')!;
    const jo = rowOf(o.el, 'Galaxy A54 (Jo)')!;
    expect(rex && tablet && jo, 'the three native devices are listed').toBeTruthy();
    expect(text(rex)).toContain('Rex Operator');
    expect(text(rex)).toContain('iOS');
    expect(text(rex)).toContain('1.0.3');
    expect(text(rex)).toMatch(/(^|\D)2(\D|$)/);
    expect(text(tablet)).toContain('Android');
    expect(text(tablet), 'unsynced count of the stale device').toMatch(/(^|\D)7(\D|$)/);
    expect(text(tablet), 'the stale device reads "Stale" (MR8-21-AC1)').toMatch(/\bStale\b/);
    expect(text(rex), 'a fresh device is not marked stale').not.toMatch(/\bStale\b/);
    expect(text(jo)).toMatch(/Revoked/);
    expect(text(rex)).toMatch(/Active/);
    // the device name opens its page
    expect(rex.querySelector('a[href="/admin/devices/d1"]'), 'the row links to /admin/devices/d1').toBeTruthy();
  });

  it('R8R4B_LIST_GivenABrowserSessionRow_WhenListed_ThenItNeverLinksToADevicePage (GET /devices/{id} 404s a browser session)', async () => {
    const o = await open('/admin/devices');
    expect(o.el.querySelector('a[href="/admin/devices/b1"]')).toBeNull();
  });

  it('R8R4B_LIST_GivenTheStateFilter_WhenRevokedIsChosen_ThenTheServerIsAskedWithStatusRevokedAndOnlyThatRowShows', async () => {
    const o = await open('/admin/devices');
    const s = field(o.el, /^State$/) as HTMLSelectElement;
    expect(s, 'a State filter').toBeTruthy();
    const revoked = [...s.options].find((x) => x.value === 'revoked' || /Revoked/.test(text(x)))!;
    expect(revoked, 'a Revoked option').toBeTruthy();
    set(s, revoked.value);
    const f = s.closest('form');
    if (f) f.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    await step(o);
    expect(seen.some((r) => path(r.request) === DEVICES_URL && param(r, 'status') === 'revoked'), 'GET /devices?status=revoked').toBe(true);
    expect(text(o.el)).toContain('Galaxy A54 (Jo)');
    expect(text(o.el)).not.toContain('Stores tablet 2');
  });

  it('R8R4B_LIST_GivenASearchForAUser_WhenTyped_ThenOnlyTheirDeviceShows (the server has no search parameter)', async () => {
    const o = await open('/admin/devices');
    const q = field(o.el, /^Search$/) as HTMLInputElement;
    expect(q, 'a Search field').toBeTruthy();
    set(q, 'Tess');
    const f = q.closest('form');
    if (f) f.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    await step(o);
    expect(text(o.el)).toContain('Stores tablet 2');
    expect(text(o.el)).not.toContain('iPhone 15 (Rex)');
  });

  it('R8R4B_LIST_GivenTheServiceUnavailable_WhenOpened_ThenTheErrorIsShownNotAnEmptyList', async () => {
    const o = await open('/admin/devices', { [DEVICES_URL]: new Fail(503, { title: 'Unavailable', status: 503, type: 'x', detail: 'down' }) });
    expect(o.el.querySelector('.ww-empty'), 'an unavailable registry is never shown as empty').toBeNull();
    expect(o.el.querySelector('[role="alert"], .ww-banner--unavailable, .ww-banner--error')).toBeTruthy();
  });
});

// ================================================================================================ scr-dev-detail (MR8-21-AC1, MOB-20, MOB-22, K8-57, K8-61)

describe('scr-dev-detail (MR8-21-AC1, MOB-20, K8-57, K8-61)', () => {
  it('R8R4B_DETAIL_GivenADevice_WhenOpened_ThenItsFactsAndTheAdministratorActions', async () => {
    const o = await open('/admin/devices/d2');
    expect(h1(o.el)).toContain('Stores tablet 2');
    const t = text(o.el);
    for (const label of ['App version', 'Last sync', 'Unsynced', 'State']) expect(t, label).toContain(label);
    expect(t).toContain('1.0.1');
    expect(t).toContain('Tess Technician');
    expect(t).toMatch(/(^|\D)7(\D|$)/);
    expect(t).toMatch(/\bStale\b/);
    expect(enabledButtons(o.el, /^Revoke device$/).length).toBe(1);
    expect(enabledButtons(o.el, /^Wipe device$/).length).toBe(1);
    expect(o.el.querySelector('a[href="/admin/devices"]'), 'breadcrumb back to Devices').toBeTruthy();
  });

  it('R8R4B_DETAIL_GivenRevoke_WhenConfirmedWithAReason_ThenTheDialogShowedTheUnsyncedCountThePostCarriesTheReasonAndTheStateReadsRevoked', async () => {
    const o = await open('/admin/devices/d2');
    enabledButtons(o.el, /^Revoke device$/)[0].click();
    await step(o);
    const d = dialog() ?? o.el;
    expect(text(d), 'the revoke dialog states the unsynced count (MR8-21-AC1)').toMatch(/(^|\D)7(\D|$)/);
    expect(text(d)).toMatch(/not (yet )?sent|held/i);
    // the reason is required: an empty reason sends nothing
    const confirm = buttons(d, /^Revoke device$/).pop() ?? buttons(d, /^Revoke/).pop()!;
    confirm.click();
    await step(o);
    expect(o.http.match((r) => path(r) === `${DEVICE_URL('d2')}/revoke`).length, 'no revoke without a reason').toBe(0);
    fill(dialog() ?? o.el, /^Reason/, 'Tablet reported missing');
    await settle(o.h);
    (buttons(dialog() ?? o.el, /^Revoke device$/).pop() ?? buttons(dialog() ?? o.el, /^Revoke/).pop()!).click();
    const post = await request(o.http, `${DEVICE_URL('d2')}/revoke`, 'POST', o.h);
    expect(post.request.body).toMatchObject({ reason: 'Tablet reported missing' });
    post.flush({ status: 'revoked' });
    const el = await step(o, { [DEVICE_URL('d2')]: DETAIL({ ...D2, status: 'revoked', stale: false }, { revokedAt: ago(0), revokedReason: 'Tablet reported missing' }) });
    expect(text(el)).toMatch(/Revoked/);
  });

  it('R8R4B_DETAIL_GivenWipe_WhenOpened_ThenWaitIsTheDefaultAndWipeNowSendsFinalSyncFalseWithTheReason (MOB-20-AC2)', async () => {
    const o = await open('/admin/devices/d2');
    enabledButtons(o.el, /^Wipe device$/)[0].click();
    await step(o);
    const d = dialog() ?? form('dev-wipe') ?? o.el;
    expect(text(d), 'the wipe dialog states the unsynced count').toMatch(/7 entr(y|ies)[^.]*not (yet )?sent/i);
    const radios = [...(form('dev-wipe') ?? d).querySelectorAll('input[type="radio"]')] as HTMLInputElement[];
    expect(radios.length, 'two choices: wait, or wipe now').toBe(2);
    const wait = radios.find((r) => /wait/i.test(labelOf(r)))!;
    const now_ = radios.find((r) => /wipe now/i.test(labelOf(r)))!;
    expect(wait && now_, 'labelled Wait ... and Wipe now ...').toBeTruthy();
    expect(wait.checked, 'waiting for the final send is the default').toBe(true);
    expect(labelOf(now_), 'the loss-accepted wording').toMatch(/lost|loss accepted/i);
    now_.click();
    fill(d, /^Reason/, 'Device stolen, will not reconnect');
    await settle(o.h);
    (buttons(dialog() ?? o.el, /^Wipe device$/).pop() ?? buttons(dialog() ?? o.el, /^Wipe/).pop()!).click();
    const post = await request(o.http, `${DEVICE_URL('d2')}/wipe`, 'POST', o.h);
    expect(post.request.body).toEqual({ finalSync: false, reason: 'Device stolen, will not reconnect' });
    post.flush({ status: 'wipe_requested' });
    await step(o);
  });

  it('R8R4B_DETAIL_GivenWipeWithTheDefault_WhenConfirmed_ThenFinalSyncTrue', async () => {
    const o = await open('/admin/devices/d2');
    enabledButtons(o.el, /^Wipe device$/)[0].click();
    await step(o);
    fill(dialog() ?? o.el, /^Reason/, 'Leaving the company');
    await settle(o.h);
    (buttons(dialog() ?? o.el, /^Wipe device$/).pop() ?? buttons(dialog() ?? o.el, /^Wipe/).pop()!).click();
    const post = await request(o.http, `${DEVICE_URL('d2')}/wipe`, 'POST', o.h);
    expect(post.request.body).toEqual({ finalSync: true, reason: 'Leaving the company' });
    post.flush({ status: 'wipe_requested' });
  });

  it('R8R4B_DETAIL_GivenAWipePending_WhenOpened_ThenTheBannerCancelWipeAndRevokeStillOffered (K8-61(3))', async () => {
    const pending = DETAIL({ ...D2, status: 'wipe_requested', stale: false }, { wipeRequestedAt: ago(1) });
    const o = await open('/admin/devices/d2', { [DEVICE_URL('d2')]: pending });
    expect(text(o.el)).toMatch(/wipe (requested|pending)/i);
    expect(enabledButtons(o.el, /^Wipe device$/).length, 'no second wipe').toBe(0);
    expect(enabledButtons(o.el, /^Revoke device$/).length, 'revoke is allowed mid-wipe (K8-61(3))').toBe(1);
    enabledButtons(o.el, /^Cancel wipe$/)[0].click();
    await step(o);
    const d = dialog();
    if (d) {
      const reason = field(d, /^Reason/);
      if (reason) set(reason, 'Device found');
      await settle(o.h);
      (buttons(d, /^Cancel wipe$/).pop() ?? buttons(d, /^(Confirm|Yes)/).pop())?.click();
    }
    const post = await request(o.http, `${DEVICE_URL('d2')}/cancel-wipe`, 'POST', o.h);
    post.flush({ status: 'active' });
  });

  it('R8R4B_DETAIL_GivenTheModeControl_WhenWorkstationIsChosen_ThenPutModeWorkstation (K8-57, MOB-22)', async () => {
    const o = await open('/admin/devices/d1');
    const f = form('dev-mode');
    expect(f, 'the mode form (data-ww-form="dev-mode")').toBeTruthy();
    choose(f!, /mode/i, 'workstation', /workstation|shared/i);
    await settle(o.h);
    submit(f!, /mode|save|change/i);
    const put = await request(o.http, `${DEVICE_URL('d1')}/mode`, 'PUT', o.h);
    expect(put.request.body).toEqual({ mode: 'workstation' });
    put.flush({ mode: 'workstation' });
    await step(o, { [DEVICE_URL('d1')]: DETAIL({ ...D1, mode: 'workstation' }) });
    expect(text(o.el)).toMatch(/workstation|shared/i);
  });

  it('R8R4B_DETAIL_GivenDevicesViewOnly_WhenOpened_ThenNoEnabledRevokeWipeCancelAndNoModeControl', async () => {
    const o = await open('/admin/devices/d2', {}, VIEWER);
    expect(text(o.el)).toContain('Stores tablet 2');
    for (const name of [/^Revoke device$/, /^Wipe device$/, /^Cancel wipe$/]) expect(enabledButtons(o.el, name).length, `${name}`).toBe(0);
    expect(form('dev-mode'), 'K8-62(5): the mode control is absent without devices.administer').toBeNull();
  });

  it('R8R4B_DETAIL_GivenARevokeRefused_WhenTheServerAnswers409_ThenTheServerSentenceIsShownAndTheStateIsUnchanged', async () => {
    const o = await open('/admin/devices/d2');
    enabledButtons(o.el, /^Revoke device$/)[0].click();
    await step(o);
    fill(dialog() ?? o.el, /^Reason/, 'Tablet reported missing');
    await settle(o.h);
    (buttons(dialog() ?? o.el, /^Revoke device$/).pop() ?? buttons(dialog() ?? o.el, /^Revoke/).pop()!).click();
    (await request(o.http, `${DEVICE_URL('d2')}/revoke`, 'POST', o.h)).flush(problem(409, 'This device is not active.'), { status: 409, statusText: statusText(409) });
    await step(o);
    expect(visible(o.el)).toContain('This device is not active.');
  });
});

// ================================================================================================ scr-dev-quarantine (MR8-21-AC2, K8-50)

describe('scr-dev-quarantine (MR8-21-AC2)', () => {
  /** Opens the decide controls of a held item: a Review button in its row when there is one; the scope is the dialog, the panel or the row. */
  async function review(o: Opened, needle: string): Promise<HTMLElement> {
    const row = rowOf(o.el, needle)!;
    expect(row, `a held row for ${needle}`).toBeTruthy();
    const r = buttons(row, /^Review/)[0];
    if (r) {
      r.click();
      await step(o);
    }
    return dialog() ?? (form('dev-quarantine-decision')?.closest('.ww-card, section') as HTMLElement | null) ?? form('dev-quarantine-decision') ?? row;
  }

  it('R8R4B_QUAR_GivenDevicesViewOnly_WhenOpened_ThenTheHeldEntriesAreListedWithoutDecideControls (K8-50)', async () => {
    const o = await open('/admin/devices/quarantine', {}, VIEWER);
    expect(h1(o.el)).toBe('Held entries');
    expect(text(o.el)).toContain('Jo Mechanic');
    for (const name of [/^Accept/, /^Reject/]) expect(enabledButtons(document.body, name).length, `${name}`).toBe(0);
  });

  it('R8R4B_QUAR_GivenAHeldEntry_WhenListed_ThenItsDeviceNameKindAndRecordLabelShow (K8-62(7))', async () => {
    const o = await open('/admin/devices/quarantine', {}, VIEWER);
    const row = rowOf(o.el, 'WO-001284')!;
    expect(row, 'the record label identifies WHAT is held').toBeTruthy();
    expect(text(row)).toContain('Galaxy A54 (Jo)');
    expect(text(row)).toContain('Jo Mechanic');
    expect(text(row), 'the entry kind in words').toMatch(/time/i);
    expect(text(row), 'never the raw API path').not.toContain('/api/v1/');
  });

  // K8-66 S4 (Developer, red-first): the server records the device owner and marks the author UNVERIFIED when the named author
  // never held a session on that device. The person deciding the entry must see that before accepting it.
  it('K866_S4_GivenAnUnverifiedAuthor_WhenListedAndReviewed_ThenTheScreenSaysTheAuthorIsNotVerified', async () => {
    const o = await open('/admin/devices/quarantine', {
      [QUARANTINE_URL]: { items: [HELD({ authorVerified: false }), HELD({ id: 'q2', recordLabel: 'WO-001260', authorVerified: true })] },
    });
    const row = rowOf(o.el, 'WO-001284')!;
    expect(row).toBeTruthy();
    expect(text(row), 'an unverified author is stated in words in the row').toMatch(/author not verified/i);
    expect(text(rowOf(o.el, 'WO-001260')!), 'control: a verified author carries no warning').not.toMatch(/not verified/i);
    const scope = await review(o, 'WO-001284');
    expect(text(scope), 'the decision view says it too, with what was recorded').toMatch(/author not verified.*device owner/i);
  });

  it('R8R4B_QUAR_GivenAnAdministrator_WhenOneIsAcceptedWithAReason_ThenPostAcceptWithTheReason', async () => {
    const o = await open('/admin/devices/quarantine');
    const scope = await review(o, 'Jo Mechanic');
    fill(scope, /^Reason/, 'Checked with Jo, time is right');
    await settle(o.h);
    enabledButtons(scope, /^Accept/)[0].click();
    const post = await request(o.http, `${QUARANTINE_URL}/q1/accept`, 'POST', o.h);
    expect(post.request.body).toEqual({ reason: 'Checked with Jo, time is right' });
    post.flush({ status: 'accepted' });
    await step(o, { [QUARANTINE_URL]: { items: [HELD({ status: 'accepted', decidedBy: ME, decidedAt: ago(0), decisionReason: 'Checked with Jo, time is right' }), QUARANTINE.items[1]] } });
  });

  it('R8R4B_QUAR_GivenAnAdministrator_WhenOneIsRejectedWithAReason_ThenPostRejectWithTheReason', async () => {
    const o = await open('/admin/devices/quarantine');
    const scope = await review(o, 'Jo Mechanic');
    fill(scope, /^Reason/, 'Duplicate of an office entry');
    await settle(o.h);
    enabledButtons(scope, /^Reject/)[0].click();
    const post = await request(o.http, `${QUARANTINE_URL}/q1/reject`, 'POST', o.h);
    expect(post.request.body).toEqual({ reason: 'Duplicate of an office entry' });
    post.flush({ status: 'rejected' });
  });

  it('R8R4B_QUAR_GivenAShortReason_WhenAccepted_ThenRefusedAtTheFieldAndNothingSent (reason 3 to 500 characters)', async () => {
    const o = await open('/admin/devices/quarantine');
    const scope = await review(o, 'Jo Mechanic');
    const reason = field(scope, /^Reason/)!;
    set(reason, 'ok');
    await settle(o.h);
    const accept = enabledButtons(scope, /^Accept/)[0];
    if (accept) accept.click();
    await step(o);
    // either the client refuses at the field or the server's 422 is shown there: never a silent accept
    const sent = o.http.match((r) => path(r) === `${QUARANTINE_URL}/q1/accept`);
    for (const s of sent) s.flush(problem(422, 'Give a reason (3 to 500 characters).', { reason: ['Give a reason (3 to 500 characters).'] }), { status: 422, statusText: statusText(422) });
    await step(o);
    expect(errorAt(field(dialog() ?? o.el, /^Reason/) ?? reason)).toMatch(/3 to 500|reason/i);
  });

  it('R8R4B_QUAR_GivenTheAuthorsOwnHeldEntry_WhenReviewed_ThenNoDecideButtonsAndTheReasonIsStated (MR8-21-AC2)', async () => {
    const o = await open('/admin/devices/quarantine');
    const row = rowOf(o.el, 'Avery Admin')!;
    expect(row, 'the own entry is listed').toBeTruthy();
    for (const name of [/^Accept/, /^Reject/]) expect(enabledButtons(row, name).length, `row ${name}`).toBe(0);
    const r = buttons(row, /^Review/)[0];
    if (r && !isOff(r)) {
      r.click();
      await step(o);
      const scope = dialog() ?? o.el;
      for (const name of [/^Accept/, /^Reject/]) expect(enabledButtons(scope, name).length, `review ${name}`).toBe(0);
    }
    expect(visible(o.el)).toMatch(/another administrator|cannot decide your own|your own entry/i);
  });
});

// ================================================================================================ scr-dev-conflicts (MOB-09, K8-50)

describe('scr-dev-conflicts (MOB-09-R8, D11)', () => {
  it('R8R4B_CONF_GivenOpenConflicts_WhenOpened_ThenBothValuesAndWhoRaisedIt', async () => {
    const o = await open('/admin/devices/conflicts', {}, PLANNER);
    expect(h1(o.el)).toBe('Sync conflicts');
    const row = rowOf(o.el, 'High')!;
    expect(row).toBeTruthy();
    expect(text(row)).toContain('Medium');
    expect(text(row)).toMatch(/priority/i);
    expect(text(row)).toContain('Tess Technician');
    expect(text(row), 'K8-62(7): the work order number').toContain('WO-001290');
  });

  it('R8R4B_CONF_GivenAConflict_WhenTheTechnicianValueIsKeptWithAReason_ThenResolveChoiceDeviceWithTheReason', async () => {
    const o = await open('/admin/devices/conflicts', {}, PLANNER);
    const row = rowOf(o.el, 'High')!;
    buttons(row, /^Resolve/)[0].click();
    await step(o);
    const f = form('dev-conflict-resolve');
    expect(f, 'the resolve form (data-ww-form="dev-conflict-resolve")').toBeTruthy();
    const radios = [...f!.querySelectorAll('input[type="radio"]')] as HTMLInputElement[];
    expect(radios.some((r) => r.value === 'device' || /technician/i.test(labelOf(r))), 'keep the technician value').toBe(true);
    expect(radios.some((r) => r.value === 'server' || /office/i.test(labelOf(r))), 'keep the office value').toBe(true);
    expect(text(f), 'both values are shown in the choice').toMatch(/High[\s\S]*Medium|Medium[\s\S]*High/);
    choose(f!, /keep|value|choose/i, 'device', /technician/i);
    fill(f!, /^Reason/, 'Technician saw the leak on site');
    await settle(o.h);
    submit(f!, /^Resolve/);
    const post = await request(o.http, `${CONFLICTS_URL}/c1/resolve`, 'POST', o.h);
    expect(post.request.body).toEqual({ choice: 'device', reason: 'Technician saw the leak on site' });
    post.flush({ status: 'resolved' });
    await step(o, { [CONFLICTS_URL]: { items: [CONFLICTS.items[1]] } });
    expect(text(o.el)).not.toContain('High');
  });

  it('R8R4B_CONF_GivenNoReason_WhenResolved_ThenNothingIsSent', async () => {
    const o = await open('/admin/devices/conflicts', {}, PLANNER);
    buttons(rowOf(o.el, 'High')!, /^Resolve/)[0].click();
    await step(o);
    const f = form('dev-conflict-resolve')!;
    choose(f, /keep|value|choose/i, 'server', /office/i);
    await settle(o.h);
    submit(f, /^Resolve/);
    await step(o);
    expect(o.http.match((r) => path(r) === `${CONFLICTS_URL}/c1/resolve`).length).toBe(0);
    expect(errorAt(field(f, /^Reason/))).toMatch(/reason/i);
  });
});

// ================================================================================================ scr-dev-settings (MR8-21, PLT-19-R8, K8-49, K8-52, K8-61(1))

describe('scr-dev-settings (MR8-21, PLT-19-R8-AC3, K8-49)', () => {
  it('R8R4B_SET_GivenTheServerValues_WhenOpened_ThenEachFieldShowsItsEffectiveValue', async () => {
    const o = await open('/admin/devices/settings');
    expect(h1(o.el)).toBe('Mobile settings');
    const f = form('dev-settings');
    expect(f, 'the settings form (data-ww-form="dev-settings")').toBeTruthy();
    const expectValue = (label: RegExp, v: string) => expect((field(f!, label) as HTMLInputElement | null)?.value, `${label}`).toBe(v);
    expectValue(/download window/i, '7');
    expectValue(/storage limit/i, '500');
    expectValue(/offline sign-in/i, '48');
    expectValue(/workstation idle/i, '5');
    expectValue(/final[- ]sync/i, '120');
    // K8-62(4): the fields the entries and the server require, in the mockup's field pattern
    expectValue(/idle session|refresh idle|idle.*days/i, '14');
    expectValue(/absolute session|refresh absolute|absolute.*days/i, '30');
    expectValue(/upload/i, '500');
    const auto = field(f!, /auto-?lock/i) as HTMLInputElement;
    expect(auto, 'an auto-lock field').toBeTruthy();
    expect(labelOf(auto), 'auto-lock is shown in minutes (K8-62(4))').toMatch(/minute/i);
    expect(auto.value, 'autoLockSeconds 120 shown as 2 minutes').toBe('2');
    expect(field(f!, /late-?entry/i), 'no late-entry margin: not a /devices/settings value').toBeNull();
  });

  it('R8R4B_SET_GivenTheServersBounds_WhenRead_ThenTheHelperTextStatesThemFromTheResponse (K8-62(4), bounds ruling)', async () => {
    await open('/admin/devices/settings', { [SETTINGS_URL]: SETTINGS_ODD_BOUNDS });
    const f = form('dev-settings')!;
    const hint = (label: RegExp) => errorAt(field(f, label));
    const range = (min: number, max: number) => new RegExp(`\\b${min}\\b[^.]*\\b${max}\\b`);
    expect(hint(/download window/i), 'horizon from bounds.horizonDays').toMatch(range(2, 21));
    expect(hint(/download window/i), 'not the mockup bound and not a hard-coded server bound').not.toMatch(/\b(14|30)\b/);
    expect(hint(/idle session|refresh idle|idle.*days/i), 'from bounds.refreshIdleDays').toMatch(range(3, 27));
    expect(hint(/absolute session|refresh absolute|absolute.*days/i), 'from bounds.refreshAbsoluteDays').toMatch(range(4, 57));
    expect(hint(/upload/i), 'from bounds.uploadQuotaMbPerDay').toMatch(range(64, 3072));
  });

  it('R8R4B_SET_GivenAutoLockInMinutes_WhenSaved_ThenThePutCarriesSeconds (K8-62(4))', async () => {
    const o = await open('/admin/devices/settings');
    const f = form('dev-settings')!;
    fill(f, /auto-?lock/i, '3');
    await settle(o.h);
    submit(f, /^Save/);
    const put = await request(o.http, SETTINGS_URL, 'PUT', o.h);
    expect(put.request.body).toMatchObject({ autoLockSeconds: 180 });
    put.flush({ status: 'pending_approval', versionId: 'v9', versionIds: ['v9'] });
    await step(o);
    expect(visible(o.el)).toMatch(/waiting for approval/i);
  });

  it('R8R4B_SET_GivenTheScreen_WhenRead_ThenTheAllowListEffectOnPhonesIsStatedReadOnly (K8-52)', async () => {
    const o = await open('/admin/devices/settings');
    expect(text(o.el)).toMatch(/allow-list|allow list/i);
    expect(text(o.el)).toMatch(/mobile data|cellular/i);
  });

  it('R8R4B_SET_GivenAChangedValue_WhenSaved_ThenPutCarriesItAndTheScreenSaysItWaitsForADifferentApprover (K8-49)', async () => {
    const o = await open('/admin/devices/settings');
    const f = form('dev-settings')!;
    fill(f, /download window/i, '5');
    await settle(o.h);
    submit(f, /^Save/);
    const put = await request(o.http, SETTINGS_URL, 'PUT', o.h);
    expect(put.request.body).toMatchObject({ horizonDays: 5 });
    expect([undefined, null, 15], 'the access life is fixed (R8-44)').toContain((put.request.body as Record<string, unknown>)['accessMinutes']);
    put.flush({ status: 'pending_approval', versionId: 'v9', versionIds: ['v9'] });
    await step(o);
    const t = visible(o.el);
    expect(t, 'saved as a draft waiting for approval').toMatch(/waiting for approval|awaiting approval|pending approval/i);
    expect(t, 'never claims the devices already have it').not.toMatch(/pick up the new values/i);
  });

  it('R8R4B_SET_GivenAnOutOfRangeValue_WhenSaved_ThenTheServersBoundIsShownAtTheField (PLT-19-R8-AC3, 422)', async () => {
    const o = await open('/admin/devices/settings');
    const f = form('dev-settings')!;
    fill(f, /download window/i, '40');
    await settle(o.h);
    submit(f, /^Save/);
    const put = await request(o.http, SETTINGS_URL, 'PUT', o.h);
    expect(put.request.body).toMatchObject({ horizonDays: 40 });
    const bound = 'The download window must be between 1 and 30 days.';
    put.flush(problem(422, bound, { horizonDays: [bound] }), { status: 422, statusText: statusText(422) });
    await step(o);
    const horizon = field(form('dev-settings') ?? o.el, /download window/i)!;
    expect(errorAt(horizon), 'the bound text from the server, inline').toContain(bound);
    expect(horizon.getAttribute('aria-invalid')).toBe('true');
    expect((horizon as HTMLInputElement).value, 'the person keeps what they typed').toBe('40');
  });

  it('R8R4B_SET_GivenADraftAlreadyWaiting_WhenSaved_ThenThe409SentenceIsShown (K8-61(1))', async () => {
    const o = await open('/admin/devices/settings');
    const f = form('dev-settings')!;
    fill(f, /storage limit/i, '600');
    await settle(o.h);
    submit(f, /^Save/);
    const put = await request(o.http, SETTINGS_URL, 'PUT', o.h);
    put.flush(problem(409, 'A change to these settings is waiting for approval.'), { status: 409, statusText: statusText(409) });
    await step(o);
    expect(alerts(o.el), 'shown as a refusal, in the server words').toContain('A change to these settings is waiting for approval.');
  });
});

// ================================================================================================ scr-dev-push-settings (MR8-20, K8-56)

describe('scr-dev-push-settings (MR8-20, K8-56)', () => {
  const pushForm = () => form('dev-push-settings');
  const ENABLE = /enable(d)? push|push enabled|^enabled?\b/i;

  it('R8R4B_PUSH_GivenAStoredCredential_WhenOpened_ThenItReadsSetAndNoFieldHoldsAnyValue (MR8-20-AC3)', async () => {
    const o = await open('/admin/devices/push-settings', { [PUSH_URL]: PUSH({ provider: 'expo', enabled: true, credential: 'Set', version: 2 }) });
    expect(h1(o.el)).toBe('Push settings');
    const f = pushForm();
    expect(f, 'the push form (data-ww-form="dev-push-settings")').toBeTruthy();
    expect(text(o.el)).toMatch(/\bSet\b/);
    const cred = field(f!, /credential/i) as HTMLInputElement;
    expect(cred, 'a credential field to replace it').toBeTruthy();
    expect(cred.value, 'the credential is never echoed').toBe('');
    for (const i of [...o.el.querySelectorAll('input')] as HTMLInputElement[]) expect(i.value).not.toBe('Set');
  });

  it('R8R4B_PUSH_GivenEnablingWithACredential_WhenSaved_ThenAProposalWaitsForAnotherAdministratorAndTheProposerCannotApprove', async () => {
    const o = await open('/admin/devices/push-settings');
    const f = pushForm()!;
    choose(f, /provider/i, 'expo', /expo/i);
    await settle(o.h);
    fill(f, /credential/i, 'expo-key-123');
    check(f, ENABLE, true);
    await settle(o.h);
    submit(f, /request enable|propose|save/i);
    const put = await request(o.http, PUSH_URL, 'PUT', o.h);
    expect(put.request.body).toMatchObject({ provider: 'expo', enabled: true, credential: 'expo-key-123' });
    put.flush({ status: 'pending_approval', proposalId: 'p1' });
    await step(o, { [PUSH_URL]: PUSH({ pending: PENDING({ proposedBy: ME, proposedByName: 'Avery Admin' }) }) });
    expect(visible(o.el)).toMatch(/second administrator|different administrator|another administrator/i);
    expect(enabledButtons(o.el, /^Approve/).length, 'the proposer has no Approve (D41)').toBe(0);
    expect((field(pushForm() ?? o.el, /credential/i) as HTMLInputElement | null)?.value ?? '', 'the typed credential is not kept on screen').toBe('');
  });

  it('R8R4B_PUSH_GivenAProposalByAnotherAdministrator_WhenApproved_ThenPostApprove', async () => {
    const o = await open('/admin/devices/push-settings', { [PUSH_URL]: PUSH({ pending: PENDING() }) });
    expect(text(o.el)).toContain('Olivia Admin');
    const approve = enabledButtons(o.el, /^Approve/);
    expect(approve.length, 'a different administrator may approve').toBe(1);
    approve[0].click();
    await step(o);
    const d = dialog();
    if (d) (buttons(d, /^Approve/).pop() ?? buttons(d, /^(Confirm|Yes)/).pop())?.click();
    const post = await request(o.http, `${PUSH_URL}/p1/approve`, 'POST', o.h);
    post.flush({ status: 'applied', proposalId: 'p1' });
    await step(o, { [PUSH_URL]: PUSH({ provider: 'expo', enabled: true, credential: 'Set', version: 3 }) });
  });

  it('R8R4B_PUSH_GivenTheHostedRelay_WhenEnabling_ThenTheAcknowledgementIsRequiredAndSent (DE8c, K8-56)', async () => {
    const o = await open('/admin/devices/push-settings');
    let f = pushForm()!;
    choose(f, /provider/i, 'cw_relay', /relay|cascadingwave|hosted/i);
    await settle(o.h);
    f = pushForm()!;
    fill(f, /credential/i, 'relay-key-1');
    check(f, ENABLE, true);
    await settle(o.h);
    const ack = fields(f, /acknowledge/i).find((c) => (c as HTMLInputElement).type === 'checkbox') as HTMLInputElement | undefined;
    expect(ack, 'the hosted-exception acknowledgement is asked').toBeTruthy();
    expect(text(f)).toMatch(/exception/i);
    // without the acknowledgement nothing is proposed
    const save = buttons(f, /request enable|propose|save/i).pop() ?? (f.querySelector('button[type="submit"]') as HTMLButtonElement);
    if (!isOff(save)) save.click();
    await step(o);
    for (const r of o.http.match((x) => path(x) === PUSH_URL && x.method === 'PUT')) {
      r.flush(problem(422, 'x', { hostedExceptionAcknowledged: ['The CascadingWave relay is a hosted exception: acknowledge it to enable this provider.'] }), { status: 422, statusText: statusText(422) });
      throw new Error('a PUT was sent without the hosted acknowledgement');
    }
    ack!.click();
    await settle(o.h);
    submit(pushForm()!, /request enable|propose|save/i);
    const put = await request(o.http, PUSH_URL, 'PUT', o.h);
    expect(put.request.body).toMatchObject({ provider: 'cw_relay', enabled: true, hostedExceptionAcknowledged: true });
    put.flush({ status: 'pending_approval', proposalId: 'p2' });
  });

  it('R8R4B_PUSH_GivenANonFakeProviderWithoutACredential_WhenEnabling_ThenTheCredentialIsAskedForAtItsField (K8-56)', async () => {
    const o = await open('/admin/devices/push-settings');
    const f = pushForm()!;
    choose(f, /provider/i, 'fcm_apns', /fcm|apns|licensee|store/i);
    await settle(o.h);
    check(pushForm()!, ENABLE, true);
    await settle(o.h);
    submit(pushForm()!, /request enable|propose|save/i);
    await step(o);
    for (const r of o.http.match((x) => path(x) === PUSH_URL && x.method === 'PUT')) {
      r.flush(problem(422, 'Enter the provider credential to enable this provider.', { credential: ['Enter the provider credential to enable this provider.'] }), { status: 422, statusText: statusText(422) });
    }
    await step(o);
    expect(errorAt(field(pushForm() ?? o.el, /credential/i))).toMatch(/credential/i);
  });
});
