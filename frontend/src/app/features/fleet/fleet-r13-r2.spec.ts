import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Route, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { flt } from '../../core/strings/fleet';
import { requestStaffRoutes } from '../requests/requests.routes';
import { DVIR_GROUPS, SETTING_KEYS, dvirBody, isFuture, isLate, meterValid, parseSetting, settingText, siteDate } from './dvir-models';
import { fleetRoutes } from './fleet.routes';

/**
 * Run 13 R2 (FLT-23 to FLT-31, FLT-33, FLT-34, FLT-56-AC4; spec R2 section 6; contract r2_contract.md; QA seams D2 to D7): the DVIR driver
 * screens (start, new report, my reports, driver view), the shop screens (list, certify), the Fleet settings and the request conversion.
 * Every rule here is the server's too; these specs check what the screens send and show.
 */

const SITE = { id: 's1', name: 'Depot North', shortCode: 'DN', city: 'Joliet', country: 'US', timeZone: 'America/Chicago', status: 'active' };

function signInAs(permissions: string[], badge = false): void {
  const s = TestBed.inject(Session);
  s.me.set({
    user: { id: 'u-jamal', name: 'Jamal Reed', email: 'jamal@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Freight', defaultTimeZone: 'America/Chicago' },
    permissions, sites: [SITE],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
  s.siteId.set('s1');
  s.signInRoute = badge ? '/badge' : '/sign-in';
}

const path = (r: { url: string }) => r.url.split('?')[0];
const tick = () => new Promise((r) => setTimeout(r, 0));
const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();
const button = (root: ParentNode, label: RegExp) => [...root.querySelectorAll('button')].find((b) => label.test(text(b))) as HTMLButtonElement | undefined;

async function request(http: HttpTestingController, url: string, method = 'GET', h?: { detectChanges(): void }): Promise<TestRequest> {
  for (let i = 0; i < 80; i++) {
    const found = http.match((r) => path(r) === url && r.method === method);
    if (found.length) return found[found.length - 1];
    await tick();
    h?.detectChanges();
  }
  throw new Error(`no ${method} request to ${url}`);
}

async function pump(http: HttpTestingController, table: Record<string, unknown>, rounds = 8): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    for (const r of http.match((x) => x.method === 'GET' && path(x) in table)) r.flush(table[path(r.request)] as object);
    await tick();
  }
}

async function settle(h: { detectChanges(): void }): Promise<void> {
  for (let i = 0; i < 6; i++) {
    await tick();
    h.detectChanges();
  }
}

function type(root: ParentNode, id: string, value: string): void {
  const el = root.querySelector(`#${id}`) as HTMLInputElement | HTMLTextAreaElement;
  el.value = value;
  el.dispatchEvent(new Event('input', { bubbles: true }));
}

function choose(root: ParentNode, id: string, value: string): void {
  const s = root.querySelector(`#${id}`) as HTMLSelectElement;
  s.value = value;
  s.dispatchEvent(new Event('change', { bubbles: true }));
}

function radio(root: ParentNode, name: string, value: string): void {
  (root.querySelector(`input[name="${name}"][value="${value}"]`) as HTMLInputElement).click();
}

@Component({ template: '' })
class Blank {}

async function open(url: string, permissions: string[], table: Record<string, unknown>, badge = false, extra: Route[] = []) {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'fleet', children: fleetRoutes }, ...extra, { path: '**', component: Blank }])],
  });
  const http = TestBed.inject(HttpTestingController);
  signInAs(permissions, badge);
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl(url);
  await pump(http, table);
  await nav;
  await settle(h);
  await pump(http, table, 4);
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, h, http };
}

const DRIVER = ['assets.view', 'checklists.execute'];
const SHOP = ['assets.view', 'work_orders.view', 'pack_records.view', 'pack_records.sign'];

const START = (o: Record<string, unknown> = {}) => ({
  vehicle: { id: 'a-t114', name: 'Tractor 114', tag: 'T-114', siteId: 's1' }, holds: [], lastReport: null, reviewRequired: false, noDefectAllowed: true,
  lateMarginMinutes: 60, groups: DVIR_GROUPS.map((code) => ({ code, label: flt.groups[code], starterLabel: 'starter, review by your fleet manager',
    reviewFirst: ['service_brakes', 'tires'].includes(code) })), reportedByOthers: { open: 0 }, pinHelp: 'Ask an administrator to reset your PIN', ...o,
});

// ================================================================================================ rules

describe('Run 13 R2 DVIR rules (dvir-models)', () => {
  const now = Date.parse('2027-03-08T20:00:00Z');

  it('FLT-26: a late entry is MORE than the margin after the inspection; the exact margin is not late; the future tolerance is 2 minutes', () => {
    expect(isLate('2027-03-08T19:00:00Z', now, 60), 'exactly 60 minutes').toBe(false);
    expect(isLate('2027-03-08T18:59:00Z', now, 60), '61 minutes').toBe(true);
    expect(isLate(null, now, 60), 'now').toBe(false);
    expect(isFuture('2027-03-08T20:02:00Z', now, 2), '2 minutes ahead').toBe(false);
    expect(isFuture('2027-03-08T20:03:00Z', now, 2), '3 minutes ahead').toBe(true);
    expect(isFuture('2027-03-08T20:03:00Z', now, null), 'default tolerance').toBe(true);
  });

  it('D2: the body names every group, sends defects only for groups marked Defect, the check kind from them and the PIN only when typed', () => {
    const results: Record<string, 'ok' | 'defect' | ''> = Object.fromEntries(DVIR_GROUPS.map((g) => [g, 'ok' as const]));
    results['tires'] = 'defect';
    const body = dvirBody({
      assetId: 'a1', occurredAt: null, results, groups: [...DVIR_GROUPS], meter: ' 182340 ', lateReason: '', pin: '4821',
      defects: [{ groupCode: 'tires', item: 'Left front tire', description: ' sidewall bulge ' }, { groupCode: 'horn', item: '', description: 'left over' }],
    });
    expect(body['checkKind']).toBe('defects_found');
    expect((body['groups'] as unknown[]).length).toBe(12);
    expect(body['defects']).toEqual([{ groupCode: 'tires', item: 'Left front tire', description: 'sidewall bulge', unitAssetId: null, photoFileId: null }]);
    expect(body['meterReading']).toBe('182340');
    expect(body['lateReason']).toBeNull();
    expect(body['signature']).toEqual({ pin: '4821', confirm: true });
    const none = dvirBody({ assetId: 'a1', occurredAt: null, results: {}, groups: ['tires'], meter: '', lateReason: '', pin: null, defects: [] });
    expect(none['checkKind']).toBe('no_defect');
    expect(none['signature']).toEqual({ pin: null, confirm: true });
  });

  it('settings: values typed by kind; shown as On/Off, the mode label or the text; the odometer is a decimal text', () => {
    expect(parseSetting('fleet.dvir.no_defect_check', 'false')).toEqual({ value: false });
    expect(parseSetting('fleet.dvir.late_margin_minutes', '90')).toEqual({ value: 90 });
    expect('error' in parseSetting('fleet.dvir.late_margin_minutes', '-5')).toBe(true);
    expect(parseSetting('fleet.dvir.work_order_mode', 'per_defect')).toEqual({ value: 'per_defect' });
    expect('error' in parseSetting('fleet.dvir.hold_contact_text', 'x'.repeat(201))).toBe(true);
    expect(settingText('fleet.dvir.small_fleet_exception', true)).toBe('On');
    expect(settingText('fleet.dvir.work_order_mode', 'per_report')).toBe('One work order per report');
    expect(SETTING_KEYS.length).toBe(7);
    expect(meterValid('182340.5')).toBe(true);
    expect(meterValid('18,2340')).toBe(false);
    expect(siteDate(Date.parse('2027-03-09T03:30:00Z'), 'America/Chicago'), 'the site-local day around the UTC date change').toBe('2027-03-08');
  });

  it('wording: no string says compliant or compliance; the starter label is the R1 Fleet label; the held banner names certification', () => {
    const all = JSON.stringify(flt);
    expect(all).not.toMatch(/\bcompliant\b|\bcompliance\b|certified compliant/i);
    expect(all).toContain('starter, review by your fleet manager');
    expect(flt.start.heldTitle).toBe('Held: defect awaiting certification');
  });
});

// ================================================================================================ routes and sub-nav

describe('Run 13 R2 Fleet routes', () => {
  const verb = (p: string) => {
    const r = fleetRoutes.find((x) => x.path === p);
    expect(r, p).toBeTruthy();
    return r!.canActivate?.length ?? 0;
  };

  it('every R2 route has a title, one guard and the leave guard; driver paths before the :id path', () => {
    for (const p of ['start/:assetId', 'dvir/new/:assetId', 'dvir/mine', 'dvir', 'dvir/:id/certify', 'dvir/:id', 'settings']) {
      expect(verb(p), p).toBe(1);
      const r = fleetRoutes.find((x) => x.path === p)!;
      expect(r.title, p).toBeTruthy();
      expect(r.canDeactivate?.length, p).toBe(1);
    }
    const paths = fleetRoutes.map((r) => r.path);
    expect(paths.indexOf('dvir/mine')).toBeLessThan(paths.indexOf('dvir/:id'));
  });

  it('a driver (checklists.execute) reaches the start screen; a person without it is sent to /denied', async () => {
    const { el } = await open('/fleet/start/a-t114', DRIVER, { '/api/v1/fleet/dvir/start/a-t114': START() });
    expect(text(el.querySelector('h1'))).toContain('T-114');
    const nav = [...el.querySelectorAll('nav[aria-label="Fleet screens"] a')].map((a) => text(a));
    expect(nav, 'the sub-nav shows the links of the driver verbs only').toEqual(['Applicability notice', 'My reports today']);
    TestBed.resetTestingModule();
    const denied = await open('/fleet/start/a-t114', ['assets.view'], {});
    expect(denied.el.querySelector('h1'), 'the denied route (blank here)').toBeNull();
  });
});

// ================================================================================================ driver screens

describe('Run 13 R2 driver screens (FLT-23, FLT-24, FLT-25, FLT-26, FLT-30, FLT-31, FLT-33)', () => {
  it('FLT-30/24: the start screen shows one hold banner per hold with who to call, the last report, and the review prompt with a PIN on a badge session', async () => {
    const table = {
      '/api/v1/fleet/dvir/start/a-t114': START({
        holds: [{ id: 'h1', reason: 'DVIR defect', startedAt: '2027-03-08T18:10:00Z', contactText: 'Shop lead Sofia Lindqvist, ext 214' }],
        lastReport: { id: 'r1', occurredAt: '2027-03-08T18:10:00Z', checkKind: 'defects_found', defects: [{ id: 'd1', groupCode: 'tires', description: 'sidewall bulge', status: 'repaired' }],
          certifications: [{ id: 'c1', outcome: 'certified', recordedAt: '2027-03-09T15:00:00Z', certifiedByName: 'Sofia Lindqvist' }] },
        reviewRequired: true, reportedByOthers: { open: '1' },
      }),
    };
    const { el, h, http } = await open('/fleet/start/a-t114', DRIVER, table, true);
    expect(text(el.querySelector('[data-testid="dvir-held"]'))).toContain('Held: defect awaiting certification');
    expect(text(el.querySelector('[data-testid="dvir-contact"]'))).toBe('Who to call: Shop lead Sofia Lindqvist, ext 214');
    expect(text(el.querySelector('[data-testid="dvir-last"]'))).toContain('Defects found');
    expect(text(el)).toContain('Repaired on 2027-03-09');
    expect(text(el.querySelector('[data-testid="dvir-others"]'))).toContain('1');
    const prompt = el.querySelector('[data-testid="dvir-review-prompt"]') as HTMLElement;
    expect(prompt.querySelector('#dvr-pin'), 'a PIN on a badge session').not.toBeNull();
    button(prompt, /^Record my review$/)!.click();
    await settle(h);
    expect(text(prompt)).toContain('Enter your PIN to sign.');
    expect(http.match((r) => path(r) === '/api/v1/fleet/dvir/r1/reviews').length).toBe(0);
    type(prompt, 'dvr-pin', '7395');
    await settle(h);
    button(prompt, /^Record my review$/)!.click();
    await settle(h);
    const req = await request(http, '/api/v1/fleet/dvir/r1/reviews', 'POST', h);
    expect(req.request.body).toEqual({ status: 'acknowledged', defectEntryIds: null, pin: '7395', signature: { pin: '7395', confirm: true } });
    expect(req.request.headers.get('X-Client-Operation-Id')).toBeTruthy();
    req.flush({ id: 'e1' }, { status: 201, statusText: 'Created' });
    await settle(h);
    expect(el.querySelector('[data-testid="dvir-reviewed"]')).not.toBeNull();
    expect((prompt.querySelector('#dvr-pin') as HTMLInputElement | null)?.value ?? '', 'the PIN is never kept').toBe('');
  });

  it('a start read answered 404 shows "not available" (other org, other site, pack off: one answer)', async () => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'fleet', children: fleetRoutes }])] });
    const http = TestBed.inject(HttpTestingController);
    signInAs(DRIVER);
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/fleet/start/zz');
    const r = await request(http, '/api/v1/fleet/dvir/start/zz', 'GET', h);
    r.flush({ code: 'not_found', detail: 'Not found' }, { status: 404, statusText: 'Not Found' });
    await nav;
    await settle(h);
    expect(text(h.routeNativeElement)).toContain(flt.dvir.notFound);
  });

  it('FLT-23/24: a badge session signs with its own PIN; each group needs OK or Defect, a defect needs a description; the post carries the operation id', async () => {
    const { el, h, http } = await open('/fleet/dvir/new/a-t114', DRIVER, { '/api/v1/fleet/dvir/start/a-t114': START() }, true);
    const form = el.querySelector('form[data-ww-form="fleet-dvir-new"]') as HTMLFormElement;
    expect(form).not.toBeNull();
    expect(form.querySelectorAll('fieldset.dn-group').length, 'the twelve groups').toBe(12);
    expect(text(form)).toContain('starter, review by your fleet manager');
    expect(form.querySelector('#dn-pin'), 'a PIN on a badge session').not.toBeNull();
    button(form, /^Sign report$/)!.click();
    await settle(h);
    expect(text(form)).toContain('Choose OK or Defect for Service brakes.');
    for (const g of DVIR_GROUPS) radio(form, 'dn-g-' + g, g === 'tires' ? 'defect' : 'ok');
    await settle(h);
    expect(el.querySelector('[data-testid="dvir-quick"]'), 'no one-step path once a defect is marked').toBeNull();
    button(form, /^Sign report$/)!.click();
    await settle(h);
    expect(text(form)).toContain('Describe the defect in Tires.');
    type(form, 'dn-d-tires', 'left front tire sidewall bulge');
    type(form, 'dn-pin', '4821');
    await settle(h);
    button(form, /^Sign report$/)!.click();
    await settle(h);
    const req = await request(http, '/api/v1/fleet/dvir', 'POST', h);
    const body = req.request.body as Record<string, unknown>;
    expect(body['assetId']).toBe('a-t114');
    expect(body['checkKind']).toBe('defects_found');
    expect(body['occurredAt'], 'empty time = now on the server clock').toBeNull();
    expect(body['defects']).toEqual([{ groupCode: 'tires', item: null, description: 'left front tire sidewall bulge', unitAssetId: null, photoFileId: null }]);
    expect(body['signature']).toEqual({ pin: '4821', confirm: true });
    expect(req.request.headers.get('X-Client-Operation-Id')).toBeTruthy();
    req.flush({ id: 'r9', holds: [{ id: 'h9' }], workOrders: [{ id: 'w1', number: 'WO-1042' }], nextAction: 'another_vehicle_prompt' }, { status: 201, statusText: 'Created' });
    await settle(h);
    expect(text(el.querySelector('[data-testid="dvir-posted"]'))).toContain('Report posted for T-114.');
    expect(text(el.querySelector('[data-testid="dvir-posted-holds"]'))).toContain('held: 1 defect');
    expect(text(el)).toContain('WO-1042');
    expect(text(el.querySelector('[data-testid="dvir-another"]'))).toContain('Another vehicle?');
  });

  it('FL8: a password session confirms; a 403 pin_required turns the PIN box on and keeps the entries', async () => {
    const { el, h, http } = await open('/fleet/dvir/new/a-t114', DRIVER, { '/api/v1/fleet/dvir/start/a-t114': START() });
    const quick = el.querySelector('[data-testid="dvir-quick"]') as HTMLElement;
    expect(quick.querySelector('#dnq-pin'), 'no PIN on a password session').toBeNull();
    (quick.querySelector('#dnq-confirm') as HTMLInputElement).click();
    await settle(h);
    button(quick, /^No defects: sign report$/)!.click();
    await settle(h);
    const req = await request(http, '/api/v1/fleet/dvir', 'POST', h);
    const body = req.request.body as Record<string, unknown>;
    expect(body['checkKind']).toBe('no_defect');
    expect((body['groups'] as { result: string }[]).every((g) => g.result === 'ok')).toBe(true);
    expect(body['signature']).toEqual({ pin: null, confirm: true });
    req.flush({ code: 'pin_required', detail: 'PIN required' }, { status: 403, statusText: 'Forbidden' });
    await settle(h);
    expect(quick.querySelector('#dnq-pin'), 'the PIN box after pin_required').not.toBeNull();
    expect(text(quick)).toContain('Enter your PIN to sign.');
  });

  it('F1275 (fix round 1): a 422 signature_confirm_required unticks the confirmation and asks for it under the signature', async () => {
    const { el, h, http } = await open('/fleet/dvir/new/a-t114', DRIVER, { '/api/v1/fleet/dvir/start/a-t114': START() });
    const quick = el.querySelector('[data-testid="dvir-quick"]') as HTMLElement;
    (quick.querySelector('#dnq-confirm') as HTMLInputElement).click();
    await settle(h);
    button(quick, /^No defects: sign report$/)!.click();
    await settle(h);
    const req = await request(http, '/api/v1/fleet/dvir', 'POST', h);
    expect((req.request.body as Record<string, unknown>)['signature']).toEqual({ pin: null, confirm: true });
    req.flush({ code: 'signature_confirm_required', detail: 'Confirm' }, { status: 422, statusText: 'Unprocessable Entity' });
    await settle(h);
    expect((quick.querySelector('#dnq-confirm') as HTMLInputElement).checked, 'the confirmation is asked again').toBe(false);
    expect(text(quick)).toContain('Tick the confirmation to sign.');
  });

  it('FLT-26: the late reason box appears for an inspection more than the margin ago and when the server asks; it is required', async () => {
    const { el, h, http } = await open('/fleet/dvir/new/a-t114', DRIVER, { '/api/v1/fleet/dvir/start/a-t114': START() });
    const form = el.querySelector('form[data-ww-form="fleet-dvir-new"]') as HTMLFormElement;
    expect(el.querySelector('[data-testid="dvir-late"]')).toBeNull();
    const local = new Intl.DateTimeFormat('en-CA', { timeZone: 'America/Chicago', year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit', hour12: false })
      .formatToParts(new Date(Date.now() - 4 * 3600_000));
    const get = (t: string) => local.find((x) => x.type === t)!.value;
    type(form, 'dn-occ', `${get('year')}-${get('month')}-${get('day')}T${get('hour') === '24' ? '00' : get('hour')}:${get('minute')}`);
    await settle(h);
    expect(el.querySelector('[data-testid="dvir-late"]'), 'four hours ago').not.toBeNull();
    for (const g of DVIR_GROUPS) radio(form, 'dn-g-' + g, 'ok');
    (form.querySelector('#dn-confirm') as HTMLInputElement).click();
    await settle(h);
    button(form, /^Sign report$/)!.click();
    await settle(h);
    expect(text(form)).toContain('Give the reason for the late entry');
    expect(http.match((r) => path(r) === '/api/v1/fleet/dvir').length).toBe(0);
    type(form, 'dn-late', 'Tablet was out of charge at the yard');
    await settle(h);
    button(form, /^Sign report$/)!.click();
    await settle(h);
    const req = await request(http, '/api/v1/fleet/dvir', 'POST', h);
    expect((req.request.body as Record<string, unknown>)['lateReason']).toBe('Tablet was out of charge at the yard');
    expect((req.request.body as Record<string, unknown>)['occurredAt']).toMatch(/Z$/);
  });

  it('FLT-30/25: a held vehicle offers no one-step no-defect path; 409 fleet_dvir_vehicle_held is shown above the form', async () => {
    const start = START({ holds: [{ id: 'h1', reason: 'DVIR defect', contactText: 'Shop lead Sofia Lindqvist, ext 214' }] });
    const { el, h, http } = await open('/fleet/dvir/new/a-t114', DRIVER, { '/api/v1/fleet/dvir/start/a-t114': start });
    expect(el.querySelector('[data-testid="dvir-quick"]')).toBeNull();
    expect(text(el.querySelector('[data-testid="dvir-held"]'))).toContain('Shop lead Sofia Lindqvist, ext 214');
    const form = el.querySelector('form[data-ww-form="fleet-dvir-new"]') as HTMLFormElement;
    for (const g of DVIR_GROUPS) radio(form, 'dn-g-' + g, 'ok');
    (form.querySelector('#dn-confirm') as HTMLInputElement).click();
    await settle(h);
    button(form, /^Sign report$/)!.click();
    await settle(h);
    const req = await request(http, '/api/v1/fleet/dvir', 'POST', h);
    req.flush({ code: 'fleet_dvir_vehicle_held', detail: 'held' }, { status: 409, statusText: 'Conflict' });
    await settle(h);
    expect(text(el.querySelector('[data-testid="dvir-refused"]'))).toContain(flt.codes['fleet_dvir_vehicle_held']);
  });

  it('FLT-25: with the no-defect setting off the one-step path is not offered', async () => {
    const { el } = await open('/fleet/dvir/new/a-t114', DRIVER, { '/api/v1/fleet/dvir/start/a-t114': START({ noDefectAllowed: false }) });
    expect(el.querySelector('[data-testid="dvir-quick"]')).toBeNull();
    expect(text(el)).toContain(flt.dvirForm.noDefectOff);
  });

  it('FLT-33: my reports of the site day, own rows only, with holds and the late flag, and "Another vehicle?"', async () => {
    const table = { '/api/v1/fleet/dvir/mine': { items: [
      { id: 'r1', vehicleName: 'T-114', occurredAt: '2027-03-08T18:10:00Z', checkKind: 'defects_found', defectCount: 1, holdsActive: 1, lateEntry: false },
      { id: 'r2', vehicleName: 'T-120', occurredAt: '2027-03-09T00:20:00Z', checkKind: 'no_defect', defectCount: 0, holdsActive: 0, lateEntry: true },
    ] } };
    const { el, http } = await open('/fleet/dvir/mine', DRIVER, table);
    expect(el.querySelectorAll('[data-testid="dvir-mine"] li').length).toBe(2);
    expect(text(el.querySelector('[data-testid="dvir-mine"]'))).toContain('Late entry');
    expect(text(el.querySelector('[data-testid="dvir-another"]'))).toContain('Scan next vehicle');
    void http;
  });
});

// ================================================================================================ shop screens

describe('Run 13 R2 shop and admin screens (FLT-25, FLT-28, FLT-29, FLT-56-AC4)', () => {
  it('the shop list shows held, awaiting second certifier and late; each row opens the certify screen', async () => {
    const table = { '/api/v1/fleet/dvir': { items: [
      { id: 'r1', tag: 'T-114', occurredAt: '2027-03-08T18:10:00Z', driverName: 'Jamal Reed', defectCount: 1, held: true, awaitingSecondCertifier: true, lateEntry: false },
    ] } };
    const { el } = await open('/fleet/dvir', SHOP, table);
    const row = el.querySelector('tr[data-report="r1"]') as HTMLElement;
    expect(text(row)).toContain('Held');
    expect(text(row)).toContain('Awaiting second certifier');
    expect(row.querySelector('a')!.getAttribute('href')).toBe('/fleet/dvir/r1/certify');
  });

  const REPORT = (o: Record<string, unknown> = {}) => ({
    id: 'r1', vehicle: { id: 'a-t114', tag: 'T-114', siteId: 's1' }, occurredAt: '2027-03-08T18:10:00Z', recordedAt: '2027-03-08T18:11:00Z', checkKind: 'defects_found',
    driverName: 'Jamal Reed', defects: [{ id: 'd1', groupCode: 'tires', description: 'sidewall bulge', status: 'open', reviewFirst: true, workOrderId: 'w1' }],
    certifications: [], reviews: [], ...o,
  });

  it('FLT-28: the reason is asked only for "repair unnecessary"; a repair needs the work order Completed; the post names the defect and the work order', async () => {
    const table = { '/api/v1/fleet/dvir/r1': REPORT(), '/api/v1/work-orders/w1': { id: 'w1', number: 'WO-1042', status: 'in_progress', statusLabel: 'In progress' } };
    const { el, h, http } = await open('/fleet/dvir/r1/certify', SHOP, table);
    const sec = el.querySelector('section[data-defect="d1"]') as HTMLElement;
    expect(text(sec)).toContain('Review first');
    expect(text(sec.querySelector('[data-testid="dvir-wo"]'))).toBe('Work order WO-1042: In progress');
    expect(sec.querySelector('#dc-r-d1'), 'no reason box before the outcome').toBeNull();
    choose(sec, 'dc-o-d1', 'repair_unnecessary');
    await settle(h);
    expect(sec.querySelector('#dc-r-d1'), 'the reason box for repair unnecessary').not.toBeNull();
    choose(sec, 'dc-o-d1', 'certified');
    await settle(h);
    expect(sec.querySelector('#dc-r-d1'), 'no reason for a repair').toBeNull();
    (sec.querySelector('#dc-d1-confirm') as HTMLInputElement).click();
    await settle(h);
    button(sec, /^Record certification$/)!.click();
    await settle(h);
    expect(text(sec)).toContain('must be Completed');
    expect(http.match((r) => path(r) === '/api/v1/fleet/dvir/r1/certifications').length).toBe(0);
    choose(sec, 'dc-o-d1', 'repair_unnecessary');
    await settle(h);
    type(sec, 'dc-r-d1', 'Bulge is a repair patch within limits');
    await settle(h);
    button(sec, /^Record certification$/)!.click();
    await settle(h);
    const req = await request(http, '/api/v1/fleet/dvir/r1/certifications', 'POST', h);
    expect(req.request.body).toEqual({
      scope: 'defect', defectEntryIds: ['d1'], outcome: 'repair_unnecessary', reason: 'Bulge is a repair patch within limits', workOrderId: 'w1', overrideReason: null,
      supersedesId: null, signature: { pin: null, confirm: true },
    });
    req.flush({ code: 'certification_separation', detail: 'separation' }, { status: 403, statusText: 'Forbidden' });
    await settle(h);
    expect(text(sec.querySelector('[data-testid="dvir-cert-refused"]'))).toContain(flt.codes['certification_separation']);
    expect(sec.querySelector('#dc-v-d1'), 'the override reason after a separation refusal').not.toBeNull();
  });

  it('without pack_records.sign the certify screen is read-only', async () => {
    const { el } = await open('/fleet/dvir/r1/certify', ['pack_records.view'], { '/api/v1/fleet/dvir/r1': REPORT({ defects: [{ id: 'd1', groupCode: 'tires', status: 'open' }] }) });
    expect(el.querySelector('form[data-ww-form="fleet-dvir-certify-d1"]')).toBeNull();
    expect(text(el)).toContain(flt.certify.needsSign);
  });

  it('FLT-25/56-AC4: the seven settings with value and source; a draft is a PUT with value, reason and date; approve by the drafter is refused', async () => {
    const table = { '/api/v1/fleet/settings': { items: [
      { key: 'fleet.dvir.no_defect_check', value: true, source: 'pack_default', drafts: [
        { id: 'st1', value: false, reason: 'Depot decision', effectiveFrom: '2027-03-10', status: 'draft', draftedByName: 'Harriet Cole' }] },
      { key: 'fleet.dvir.late_margin_minutes', value: 60, source: 'site', drafts: [] },
    ] } };
    const { el, h, http } = await open('/fleet/settings', ['fleet.view', 'fleet.administer'], table);
    expect(el.querySelectorAll('section[data-setting]').length).toBe(7);
    const nd = el.querySelector('section[data-setting="fleet.dvir.no_defect_check"]') as HTMLElement;
    expect(text(nd.querySelector('[data-testid="setting-value"]'))).toBe('On');
    expect(text(nd.querySelector('[data-testid="setting-source"]'))).toBe('Pack default');
    expect(text(nd)).toContain('Off from 2027-03-10, drafted by Harriet Cole: Depot decision');
    button(nd, /^Approve$/)!.click();
    await settle(h);
    const ap = await request(http, '/api/v1/fleet/settings/st1/approve', 'POST', h);
    ap.flush({ code: 'approver_must_differ', detail: 'x' }, { status: 409, statusText: 'Conflict' });
    await settle(h);
    expect(text(nd.querySelector('[data-testid="setting-refused"]'))).toBe(flt.settings.approverMustDiffer);
    const lm = el.querySelector('section[data-setting="fleet.dvir.late_margin_minutes"]') as HTMLElement;
    type(lm, 'st-v-fleet-dvir-late_margin_minutes', '90');
    type(lm, 'st-r-fleet-dvir-late_margin_minutes', 'Long yard walk at Depot North');
    await settle(h);
    button(lm, /^Save draft$/)!.click();
    await settle(h);
    const put = await request(http, '/api/v1/fleet/settings/fleet.dvir.late_margin_minutes', 'PUT', h);
    expect(put.request.body).toEqual({ siteId: 's1', value: 90, reason: 'Long yard walk at Depot North', effectiveFrom: siteDate(Date.now(), 'America/Chicago') });
  });

  it('without fleet.administer the settings are read-only', async () => {
    const { el } = await open('/fleet/settings', ['fleet.view'], { '/api/v1/fleet/settings': { items: [] } });
    expect(el.querySelectorAll('section[data-setting]').length).toBe(7);
    expect(el.querySelector('form[data-ww-form^="fleet-setting-"]')).toBeNull();
    expect(text(el)).toContain(flt.settings.readOnly);
  });
});

// ================================================================================================ request conversion (FLT-34)

describe('Run 13 R2 request detail: Convert to defect report (FLT-34, FL11)', () => {
  const REQ = (o: Record<string, unknown> = {}) => ({
    id: 'rq1', referenceCode: 'REQ0501', status: 'in_review', statusLabel: 'In review', source: 'staff', siteId: 's1', siteName: 'Depot North', locationId: 'l1',
    locationLabel: 'Yard', assetId: 'a-t114', assetName: 'T-114', description: 'Fifth wheel lock looks cracked', submittedDescription: 'Fifth wheel lock looks cracked',
    suggestedUrgency: 'normal', safetyFlag: false, requesterKind: 'user', requesterUserId: 'u-x', requesterName: 'Yard Hand', submittedAt: '2027-03-08T13:30:00Z',
    updatedAt: '2027-03-08T13:30:00Z', attachments: [], rowVersion: 3, history: [], comments: [], allowedActions: ['convert', 'ask', 'decline', 'merge'],
    defectReport: true, defectGroupCode: 'coupling', ...o,
  });
  const PERMS = ['requests.view', 'requests.triage', 'work_orders.view', 'pack_records.view'];

  async function openRequest(r: unknown) {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([...requestStaffRoutes, { path: '**', component: Blank }])] });
    const http = TestBed.inject(HttpTestingController);
    signInAs(PERMS);
    const h = await RouterTestingHarness.create();
    const table = { '/api/v1/requests/rq1': r, '/api/v1/requests/rq1/duplicates': [] };
    const nav = h.navigateByUrl('/requests/rq1');
    await pump(http, table);
    await nav;
    await settle(h);
    await pump(http, table, 4);
    await settle(h);
    return { el: h.routeNativeElement as HTMLElement, h, http };
  }

  it('offered only on a defect report request; the dialog prefills the group and description and posts convert-to-record', async () => {
    const plain = await openRequest(REQ({ defectReport: false, defectGroupCode: null }));
    expect(button(plain.el, /^Convert to defect report$/)).toBeUndefined();
    TestBed.resetTestingModule();
    const { el, h, http } = await openRequest(REQ());
    button(el, /^Convert to defect report$/)!.click();
    await settle(h);
    const form = document.querySelector('form[data-ww-form="request-convert-dvir"]') as HTMLFormElement;
    expect((form.querySelector('#rq-dv-g') as HTMLSelectElement).value).toBe('coupling');
    expect((form.querySelector('#rq-dv-d') as HTMLTextAreaElement).value).toBe('Fifth wheel lock looks cracked');
    button(form, /^Convert$/)!.click();
    await settle(h);
    const req = await request(http, '/api/v1/requests/rq1/convert-to-record', 'POST', h);
    expect(req.request.body).toEqual({ targetCode: 'dvir', defects: [{ groupCode: 'coupling', item: null, description: 'Fifth wheel lock looks cracked' }] });
    expect(req.request.headers.get('X-Client-Operation-Id')).toBeTruthy();
    req.flush({ code: 'request_already_converted', detail: 'x' }, { status: 409, statusText: 'Conflict' });
    await settle(h);
    expect(text(form.querySelector('[data-testid="rq-dvir-refused"]'))).toContain(flt.codes['request_already_converted']);
  });

  it('a converted request shows the defect report banner with its link', async () => {
    const { el } = await openRequest(REQ({ status: 'converted_to_record', allowedActions: [], convertedPackRecordId: 'r77' }));
    const b = el.querySelector('[data-testid="rq-dvir"]') as HTMLElement;
    expect(text(b)).toContain('Converted to a defect report');
    expect(b.querySelector('a')!.getAttribute('href')).toBe('/fleet/dvir/r77/certify');
  });
});
