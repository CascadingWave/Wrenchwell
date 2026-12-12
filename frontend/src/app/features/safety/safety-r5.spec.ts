import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { saf } from '../../core/strings/safety';
import { safetyRoutes } from './safety.routes';

/**
 * Run 12 R5 (SAF-37 to SAF-44; spec R5 section 6; F514, F727): the lockout screens of the lazy safety tree - the open list (siteId always
 * sent, D2), the record detail (apply your own device, remove, removal by another person only when the procedure offers it, steps,
 * handover, Close with the 409 close_requirements_open items), the skipped steps and the procedure exchange (create, view, close). Every
 * lockout route carries data.noticeCode and shows ww-pack-notice. Synthetic fixtures; no procedure text.
 */

const S1 = { id: 's1', name: 'Houma Plant', shortCode: 'HP', city: 'Houma', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const S2 = { id: 's2', name: 'North Plant', shortCode: 'NP', city: 'Thibodaux', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const ME = 'u-me';
const OTHER = 'u-2';

const path = (r: { url: string }) => r.url.split('?')[0];
const tick = () => new Promise((r) => setTimeout(r, 0));
const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();

@Component({ template: '' })
class Blank {}

const NOTICE = {
  packId: 'p1', packCode: 'safety_energy_control', packName: 'Energy control', code: 'energy_control_applicability', version: 1, effectiveFrom: '2026-01-01',
  citation: 'none stated', textStatus: 'placeholder', body: 'Placeholder notice.', statements: [], confirmed: true,
};

const LAYOUT = {
  code: 'lockout_record', name: 'Lockout record (per job)', regulated: true, statuses: [], fields: [],
  layout: {
    layoutVersion: 1,
    entryKinds: [
      { code: 'device', fields: [
        { code: 'code', label: 'Device identifier', kind: 'text', required: true, maxLength: 40 },
        { code: 'device_kind', label: 'Device kind', kind: 'choice', choices: ['lock', 'tag'] },
        { code: 'point_label', label: 'Isolation point', kind: 'text', maxLength: 200 },
        { code: 'energy_type', label: 'Energy type', kind: 'choice', choices: ['electrical', 'pneumatic'] },
      ] },
      { code: 'step', fields: [{ code: 'code', kind: 'choice', choices: ['shutdown', 'isolation', 'verification_of_isolation', 'verification_continues', 'area_inspected'] },
        { code: 'method', kind: 'choice', choices: ['try_start', 'test_instrument', 'other'] }] },
    ],
  },
};

const EX_LAYOUT = {
  code: 'procedure_exchange', name: 'Procedure exchange', regulated: true, statuses: [], fields: [],
  layout: {
    layoutVersion: 1,
    fields: [
      { code: 'exchange_kind', label: 'Exchange kind', kind: 'choice', required: true, choices: ['lockout', 'confined_space'] },
      { code: 'contractor_company', label: 'Contractor company', kind: 'text', required: true, maxLength: 200 },
      { code: 'employer_informed_contractor', label: 'The on-site employer informed the contractor of its procedures', kind: 'bool' },
      { code: 'exchange_date', label: 'Date of the exchange', kind: 'date', required: true },
    ],
  },
};

function device(over: Record<string, unknown> = {}) {
  return {
    id: 'd1', deviceId: 'L-17', deviceKind: 'lock', pointLabel: 'Main disconnect', energyType: 'electrical', status: 'applied', appliedBy: OTHER, appliedByName: 'Sam Ortiz',
    appliedAt: '2026-11-18T14:00:00Z', removedBy: null, removedByName: null, removedAt: null, removalByOtherAvailable: false, warnings: [], ...over,
  };
}

function record(over: Record<string, unknown> = {}) {
  return {
    id: 'r1', status: 'open', siteId: 's1', workOrderId: 'w1', workOrderNumber: 'WO-1042', workOrderStatus: 'in_progress', assetId: 'a1', procedureRevisionId: 'rev1',
    procedureDocumentId: 'doc1', procedureRevisionNo: 3, procedureIdentifier: 'ECP-07', groupMode: true, workDescription: 'Replace the conveyor motor', noProcedureReason: null,
    openedAt: '2026-11-18T13:30:00Z', closedAt: null, sealedRegulated: false, rowVersion: 1, removalByOtherAvailable: false, shiftEndAt: null,
    devices: [], steps: [], notifications: [], participants: [], responsible: [], pendingHandover: null, warnings: [], ...over,
  };
}

const PEOPLE = { items: [{ id: ME, fullName: 'Dana Whitfield' }, { id: OTHER, fullName: 'Sam Ortiz' }, { id: 'u-3', fullName: 'Lee Park' }] };
// Run 12 R5b (disclosed amendment, F869: people from the record-scoped read): the lockout detail reads GET /lockout-records/{id}/people
const RECORD_PEOPLE = { '/api/v1/lockout-records/r1/people': { items: [{ id: ME, name: 'Dana Whitfield' }, { id: OTHER, name: 'Sam Ortiz' }, { id: 'u-3', name: 'Lee Park' }] } };

const BASE: Record<string, unknown> = {
  '/api/v1/packs/notices': [NOTICE],
  '/api/v1/users': PEOPLE,
  '/api/v1/pack-records/types': { items: [LAYOUT, EX_LAYOUT] },
};

const EDITOR = ['pack_records.view', 'pack_records.create', 'pack_records.edit', 'pack_records.sign'];

async function open(url: string, permissions: string[], answers: Record<string, unknown>, switcher = 's1') {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'safety', children: safetyRoutes }, { path: '**', component: Blank }])],
  });
  const http = TestBed.inject(HttpTestingController);
  const session = TestBed.inject(Session);
  session.me.set({
    user: { id: ME, name: 'Dana Whitfield', email: 'dana@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions, sites: [S1, S2],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  } as never);
  session.siteId.set(switcher);
  const table: Record<string, unknown> = { ...BASE, ...answers };
  const gets: TestRequest[] = [];
  const h = await RouterTestingHarness.create();
  const round = async () => {
    for (const r of http.match((x) => x.method === 'GET' && path(x) in table)) {
      gets.push(r);
      r.flush(table[path(r.request)] as object);
    }
    await tick();
    h.detectChanges();
  };
  const settle = async (n = 10) => {
    for (let i = 0; i < n; i++) await round();
  };
  const nav = h.navigateByUrl(url);
  await settle(8);
  await nav;
  await settle(12);
  const el = () => h.routeNativeElement as HTMLElement;
  const post = async (p: string) => {
    await settle(2);
    const [r] = http.match((x) => x.method === 'POST' && path(x) === p);
    return r ?? null;
  };
  const input = (sel: string, v: string) => {
    const x = el().querySelector(sel) as HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement;
    x.value = v;
    x.dispatchEvent(new Event(x instanceof HTMLSelectElement ? 'change' : 'input', { bubbles: true }));
  };
  const submit = async (sel: string) => {
    const f = el().querySelector(sel) as HTMLFormElement;
    f.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    await settle(2);
  };
  return { h, http, el, gets, settle, post, input, submit, table };
}

const lockoutPaths = () => safetyRoutes.filter((r) => r.path?.startsWith('lockout')).map((r) => r.path);

describe('Run 12 R5 lockout routes', () => {
  it('R5_Y8_GivenSafetyRoutes_WhenRead_ThenTheLockoutScreensAreLazyAndCarryTheNoticeCode', () => {
    expect(lockoutPaths()).toEqual(['lockout', 'lockout/skipped', 'lockout/exchange', 'lockout/exchange/:id', 'lockout/:id']);
    for (const r of safetyRoutes.filter((x) => x.path?.startsWith('lockout'))) {
      expect(r.data?.['noticeCode'], r.path).toBe('energy_control_applicability');
      expect(typeof r.loadComponent, `${r.path} is lazy`).toBe('function');
      expect(r.canDeactivate?.length, `${r.path} asks before unsaved changes are lost`).toBeGreaterThan(0);
    }
  });

  const screens: [string, Record<string, unknown>][] = [
    ['/safety/lockout', { '/api/v1/lockout-records/open': { items: [] } }],
    ['/safety/lockout/skipped', { '/api/v1/lockout-records/skipped-steps': { items: [] } }],
    ['/safety/lockout/exchange', { '/api/v1/pack-records': { items: [] } }],
    ['/safety/lockout/exchange/x1', { '/api/v1/procedure-exchanges/x1': { id: 'x1', status: 'open', siteId: 's1', workOrderId: 'w1', workOrderNumber: 'WO-1042', fields: {}, signatures: [], createdAt: '2026-11-18T13:00:00Z', closedAt: null, sealedRegulated: false, rowVersion: 1 } }],
    ['/safety/lockout/r1', { '/api/v1/lockout-records/r1': record() }],
  ];
  for (const [url, answers] of screens) {
    it(`SAF12_AC3_R5_GivenLockoutScreen_${url}_WhenOpened_ThenTheApplicabilityNoticeIsShown`, async () => {
      const o = await open(url, EDITOR, answers);
      expect(o.el().querySelector('ww-pack-notice'), 'the notice component is on the screen').not.toBeNull();
      expect(o.el().querySelector('[data-testid="pack-notice"]'), 'the notice in force is shown').not.toBeNull();
      expect(o.el().querySelector('ww-lockout-tabs')).not.toBeNull();
    });
  }
});

describe('Run 12 R5 lockout list (SAF-44, D2)', () => {
  it('R5_LIST_GivenSwitcherSite_WhenOpened_ThenTheOpenListRequestCarriesSiteIdAndRowsShow', async () => {
    const o = await open('/safety/lockout', EDITOR, {
      '/api/v1/lockout-records/open': { items: [{ id: 'r1', siteId: 's2', workOrderId: 'w1', workOrderNumber: 'WO-1042', workOrderStatus: 'completed', devicesApplied: 2, responsibleUserId: ME, responsibleName: 'Dana Whitfield', openedAt: '2026-11-18T13:30:00Z' }] },
    }, 's2');
    const asked = o.gets.filter((r) => path(r.request) === '/api/v1/lockout-records/open');
    expect(asked.length).toBeGreaterThan(0);
    for (const r of asked) expect(r.request.params.get('siteId')).toBe('s2');
    const row = text(o.el().querySelector('tbody tr'));
    expect(row).toContain('WO-1042');
    expect(row).toContain('Completed');
    expect(row).toContain('North Plant');
    expect(row).toContain('Dana Whitfield');
    expect(row, 'the opening time is on the site clock with the zone named').toContain('2026-11-18 07:30 (America/Chicago)');
    expect(o.el().querySelector('a[href="/safety/lockout/r1"]')).not.toBeNull();
  });

  it('R5_LIST_GivenAllSitesSwitcher_WhenOpened_ThenThePersonsFirstSiteIsAsked', async () => {
    const o = await open('/safety/lockout', EDITOR, { '/api/v1/lockout-records/open': { items: [] } }, '');
    const asked = o.gets.filter((r) => path(r.request) === '/api/v1/lockout-records/open');
    for (const r of asked) expect(r.request.params.get('siteId')).toBe('s1');
  });

  it('R5_LIST_NEW_GivenWorkOrderFromTheSafetyPanel_WhenCreated_ThenThePostCarriesTheOrderAndTheDetailOpens', async () => {
    const o = await open('/safety/lockout?workOrderId=w1', EDITOR, {
      '/api/v1/lockout-records/open': { items: [] }, '/api/v1/work-orders/w1': { id: 'w1', number: 'WO-1042', title: 'Conveyor motor' },
      '/api/v1/lockout-records/r9': record({ id: 'r9' }),
    });
    expect((o.el().querySelector('#ln-wo') as HTMLInputElement)?.value).toContain('WO-1042');
    (o.el().querySelector('#ln-group') as HTMLInputElement).click();
    o.input('#ln-desc', 'Replace the motor');
    await o.submit('form[data-ww-form="lockout-new"]');
    const p = await o.post('/api/v1/lockout-records');
    expect(p).not.toBeNull();
    expect(p!.request.body).toEqual({ workOrderId: 'w1', procedureRevisionId: null, groupMode: true, workDescription: 'Replace the motor', noProcedureReason: null });
    expect(p!.request.headers.get('X-Client-Operation-Id')).toBeTruthy();
    p!.flush(record({ id: 'r9' }), { status: 201, statusText: 'Created' });
    await o.settle(10);
    expect(o.gets.some((r) => path(r.request) === '/api/v1/lockout-records/r9'), 'the new record opens').toBe(true);
  });

  it('R5_LIST_NEW_GivenProcedureRequired_WhenRefused_ThenTheMessageIsUnderTheReasonAndInputIsKept', async () => {
    const o = await open('/safety/lockout?workOrderId=w1', EDITOR, {
      '/api/v1/lockout-records/open': { items: [] }, '/api/v1/work-orders/w1': { id: 'w1', number: 'WO-1042', title: 'Conveyor motor' },
    });
    o.input('#ln-desc', 'Replace the motor');
    await o.submit('form[data-ww-form="lockout-new"]');
    const p = await o.post('/api/v1/lockout-records');
    p!.flush({ type: 'urn:wrenchwell:problem:procedure-required', title: 'Request refused', status: 422, code: 'procedure_required', detail: 'Say why no procedure applies.' },
      { status: 422, statusText: 'Unprocessable' });
    await o.settle(4);
    expect(text(o.el().querySelector('#ln-np-e'))).toContain('Say why no procedure applies.');
    expect((o.el().querySelector('#ln-desc') as HTMLTextAreaElement).value, 'no lost input').toBe('Replace the motor');
  });

  it('R5_LIST_GivenViewOnly_WhenOpened_ThenNoNewRecordButton', async () => {
    const o = await open('/safety/lockout', ['pack_records.view'], { '/api/v1/lockout-records/open': { items: [] } });
    expect(Array.from(o.el().querySelectorAll('button')).some((b) => text(b) === saf.lockout.newRecord)).toBe(false);
  });
});

describe('Run 12 R5 skipped steps (SAF-38)', () => {
  it('R5_SKIPPED_GivenRange_WhenShown_ThenTheRequestCarriesSiteFromAndTo', async () => {
    const o = await open('/safety/lockout/skipped', EDITOR, {
      '/api/v1/lockout-records/skipped-steps': { items: [{ entryId: 'e1', recordId: 'r1', siteId: 's1', workOrderId: 'w1', workOrderNumber: 'WO-1042', code: 'isolation', status: 'skipped', reason: 'Valve already closed', outOfOrder: true, actorUserId: ME, actorName: 'Dana Whitfield', occurredAt: '2026-11-18T15:00:00Z' }] },
    });
    o.input('#ks-from', '2026-11-01');
    o.input('#ks-to', '2026-11-30');
    await o.submit('form[role="search"]');
    const last = o.gets.filter((r) => path(r.request) === '/api/v1/lockout-records/skipped-steps').pop()!;
    expect(last.request.params.get('siteId')).toBe('s1');
    expect(last.request.params.get('from')).toBe('2026-11-01');
    expect(last.request.params.get('to')).toBe('2026-11-30');
    const row = text(o.el().querySelector('tbody tr'));
    expect(row).toContain('Isolation');
    expect(row).toContain('Valve already closed');
    expect(row).toContain(saf.lockout.outOfOrder);
  });
});

describe('Run 12 R5 lockout record detail (SAF-37 to SAF-42)', () => {
  it('R5_DETAIL_GivenRecord_WhenOpened_ThenLinksNoticeConnectionLineAndWarningsShow', async () => {
    const o = await open('/safety/lockout/r1', EDITOR, { '/api/v1/lockout-records/r1': record({ warnings: ['No overall coordinator named'] }) });
    const notice = o.gets.find((r) => path(r.request) === '/api/v1/packs/notices');
    expect(notice?.request.params.get('siteId'), 'the notice of the record site').toBe('s1');
    expect(text(o.el())).toContain('ECP-07 revision 3');
    expect(o.el().querySelector('a[href="/work-orders/w1"]')).not.toBeNull();
    expect(text(o.el().querySelector('[data-testid="lk-connection"]'))).toContain('paper lockout record');
    expect(text(o.el().querySelector('[data-testid="lk-warnings"]'))).toContain('No overall coordinator named');
    expect(text(o.el()), 'no shift end: the screen says no alert is sent').toContain(saf.lockout.shiftEndNone);
  });

  it('R5_DEVICE_APPLY_GivenTheShortForm_WhenSubmitted_ThenTheBodyIsPostedWithAnOperationId', async () => {
    const o = await open('/safety/lockout/r1', EDITOR, { '/api/v1/lockout-records/r1': record() });
    o.input('#ld-id', 'L-17');
    o.input('#ld-kind', 'lock');
    o.input('#ld-point', 'Main disconnect');
    o.input('#ld-energy', 'electrical');
    await o.submit('[data-testid="lk-apply"]');
    const p = await o.post('/api/v1/lockout-records/r1/devices');
    expect(p).not.toBeNull();
    expect(p!.request.body).toEqual({ deviceId: 'L-17', deviceKind: 'lock', pointLabel: 'Main disconnect', energyType: 'electrical' });
    expect(p!.request.body).not.toHaveProperty('appliedBy');
    expect(p!.request.headers.get('X-Client-Operation-Id')).toBeTruthy();
    p!.flush({ id: 'd1', entryKind: 'device', seq: 1, status: 'applied', fields: {}, warnings: [], actorUserId: ME, occurredAt: '2026-11-18T14:00:00Z' }, { status: 201, statusText: 'Created' });
    await o.settle(6);
    expect((o.el().querySelector('#ld-id') as HTMLInputElement).value, 'cleared after the save').toBe('');
  });

  it('R5_DEVICE_APPLY_GivenNoIdentifier_WhenSubmitted_ThenNothingIsSentAndTheFieldSaysWhy', async () => {
    const o = await open('/safety/lockout/r1', EDITOR, { '/api/v1/lockout-records/r1': record() });
    await o.submit('[data-testid="lk-apply"]');
    expect(await o.post('/api/v1/lockout-records/r1/devices')).toBeNull();
    expect(text(o.el().querySelector('#ld-id-e'))).toBe(saf.lockout.deviceIdRequired);
  });

  it('R5_DEVICE_APPLY_GivenDuplicateRefused_WhenAnswered_ThenTheMessageIsUnderTheDeviceAndInputIsKept', async () => {
    const o = await open('/safety/lockout/r1', EDITOR, { '/api/v1/lockout-records/r1': record() });
    o.input('#ld-id', 'L-17');
    o.input('#ld-point', 'Main disconnect');
    await o.submit('[data-testid="lk-apply"]');
    const p = await o.post('/api/v1/lockout-records/r1/devices');
    p!.flush({ type: 'urn:wrenchwell:problem:entry-duplicate', title: 'Request refused', status: 422, code: 'entry_duplicate', detail: 'Device L-17 is already applied on this record.' },
      { status: 422, statusText: 'Unprocessable' });
    await o.settle(4);
    expect(text(o.el().querySelector('#ld-id-e'))).toContain('Device L-17 is already applied');
    expect((o.el().querySelector('#ld-point') as HTMLInputElement).value).toBe('Main disconnect');
  });

  it('R5_DEVICE_REMOVE_GivenOwnDevice_WhenRemoved_ThenTheRemoveRoutePostsAndNoRemovalByOtherIsOffered', async () => {
    const o = await open('/safety/lockout/r1', [...EDITOR, 'pack_records.approve'], { '/api/v1/lockout-records/r1': record({ devices: [device({ appliedBy: ME, appliedByName: 'Dana Whitfield', removalByOtherAvailable: true })] }) });
    expect(o.el().querySelector('[data-testid="lk-remove-other"]'), 'never offered on your own device').toBeNull();
    const btn = Array.from(o.el().querySelectorAll('button')).find((b) => b.getAttribute('aria-label') === 'Remove device L-17') as HTMLButtonElement;
    btn.click();
    await o.settle(2);
    await o.submit('form[data-ww-form="lockout-remove"]');
    const p = await o.post('/api/v1/lockout-records/r1/devices/d1/remove');
    expect(p!.request.body).toEqual({ removedAt: null });
  });

  it('R5_DEVICE_OTHER_GivenNotAvailable_WhenShown_ThenRemoveByAnotherIsNotOffered', async () => {
    const o = await open('/safety/lockout/r1', [...EDITOR, 'pack_records.approve'], { '/api/v1/lockout-records/r1': record({ devices: [device({ removalByOtherAvailable: false })] }) });
    expect(o.el().querySelector('[data-testid="lk-remove-other"]')).toBeNull();
    expect(Array.from(o.el().querySelectorAll('button')).some((b) => text(b) === saf.lockout.remove), 'and not the applier removal either').toBe(false);
  });

  it('R5_DEVICE_OTHER_GivenAvailable_WhenTheThreeFactsAreGiven_ThenTheyArePosted', async () => {
    const o = await open('/safety/lockout/r1', [...EDITOR, 'pack_records.approve'], { '/api/v1/lockout-records/r1': record({ removalByOtherAvailable: true, devices: [device({ removalByOtherAvailable: true })] }) });
    const btn = o.el().querySelector('[data-testid="lk-remove-other"]') as HTMLButtonElement;
    expect(btn, 'offered when the procedure defines the exception').not.toBeNull();
    btn.click();
    await o.settle(2);
    await o.submit('[data-testid="lk-other-form"]');
    expect(await o.post('/api/v1/lockout-records/r1/devices/d1/remove-by-other'), 'the three facts are checked first').toBeNull();
    expect(text(o.el().querySelector('#lo-by-e'))).toBe(saf.lockout.verifiedByRequired);
    o.input('#lo-by', 'Lee Park, shift lead');
    o.input('#lo-at', '2026-11-18T10:00');
    o.input('#lo-contact', 'Called his phone twice and the home number at 09:40.');
    (o.el().querySelector('#lo-inf-before_resuming') as HTMLInputElement).click();
    await o.settle(1);
    await o.submit('[data-testid="lk-other-form"]');
    const p = await o.post('/api/v1/lockout-records/r1/devices/d1/remove-by-other');
    expect(p!.request.body).toEqual({
      applierNotAtFacility: { verifiedBy: 'Lee Park, shift lead', verifiedAt: '2026-11-18T16:00:00.000Z' },
      contactEfforts: 'Called his phone twice and the home number at 09:40.', applierInformed: 'before_resuming', informedAt: null,
    });
  });

  it('R5_DEVICE_OTHER_GivenAvailableButNoApprove_WhenShown_ThenNotOffered', async () => {
    const o = await open('/safety/lockout/r1', EDITOR, { '/api/v1/lockout-records/r1': record({ devices: [device({ removalByOtherAvailable: true })] }) });
    expect(o.el().querySelector('[data-testid="lk-remove-other"]')).toBeNull();
  });

  it('R5_STEP_GivenSkipWithoutReason_WhenSubmitted_ThenNothingIsSent_AndWithAReasonItPosts', async () => {
    const o = await open('/safety/lockout/r1', EDITOR, { '/api/v1/lockout-records/r1': record() });
    o.input('#ls-code', 'isolation');
    await o.settle(1);
    o.input('#ls-status', 'skipped');
    await o.settle(1);
    await o.submit('[data-testid="lk-step-form"]');
    expect(await o.post('/api/v1/lockout-records/r1/steps')).toBeNull();
    expect(o.el().querySelector('#ls-reason-e')).not.toBeNull();
    o.input('#ls-reason', 'Valve already closed by the operator');
    await o.submit('[data-testid="lk-step-form"]');
    const p = await o.post('/api/v1/lockout-records/r1/steps');
    expect(p!.request.body).toEqual({ code: 'isolation', status: 'skipped', method: null, methodNote: null, verifiedAt: null, reason: 'Valve already closed by the operator', continuesReason: null });
  });

  it('R5_STEP_GivenOutOfOrderAndOpenContinues_WhenShown_ThenFlaggedAndTheEndFormPostsTheReason', async () => {
    const o = await open('/safety/lockout/r1', EDITOR, { '/api/v1/lockout-records/r1': record({ steps: [
      { id: 's1', seq: 1, code: 'isolation', status: 'done', actorUserId: ME, actorName: 'Dana Whitfield', occurredAt: '2026-11-18T14:00:00Z', method: null, methodNote: null, verifiedAt: null, outOfOrder: true, reason: null, statusReason: null },
      { id: 's2', seq: 2, code: 'verification_continues', status: 'open', actorUserId: ME, actorName: 'Dana Whitfield', occurredAt: '2026-11-18T14:10:00Z', method: null, methodNote: null, verifiedAt: null, outOfOrder: false, reason: null, statusReason: null },
    ] }) });
    expect(text(o.el())).toContain(saf.lockout.outOfOrder);
    o.input('#lc-reason', 'work_ended');
    await o.submit('form[data-ww-form="lockout-continues"]');
    const p = await o.post('/api/v1/lockout-records/r1/steps');
    expect(p!.request.body).toEqual({ code: 'verification_continues', status: 'done', continuesReason: 'work_ended' });
  });

  it('R5_HANDOVER_GivenCurrentResponsible_WhenHandingOver_ThenSideAndToUserIdArePosted', async () => {
    // Run 12 R5b (disclosed amendment, F869: people from the record-scoped read)
    const o = await open('/safety/lockout/r1', EDITOR, { ...RECORD_PEOPLE, '/api/v1/lockout-records/r1': record({ responsible: [{ entryId: 'e5', role: 'responsible', userId: ME, name: 'Dana Whitfield', status: 'current', basis: 'named', namedBy: ME }] }) });
    o.input('#lh-to', OTHER);
    await o.submit('form[data-ww-form="lockout-handover"]');
    const p = await o.post('/api/v1/lockout-records/r1/handover');
    expect(p!.request.body).toEqual({ side: 'offgoing', toUserId: OTHER });
  });

  it('R5_HANDOVER_GivenPendingToMe_WhenAccepted_ThenTheOncomingSideIsPosted', async () => {
    const o = await open('/safety/lockout/r1', EDITOR, { '/api/v1/lockout-records/r1': record({
      responsible: [{ entryId: 'e5', role: 'responsible', userId: OTHER, name: 'Sam Ortiz', status: 'current', basis: 'named', namedBy: OTHER }],
      pendingHandover: { fromUserId: OTHER, fromName: 'Sam Ortiz', toUserId: ME, toName: 'Dana Whitfield', acknowledgedAt: '2026-11-18T20:00:00Z' },
    }) });
    expect(text(o.el().querySelector('[data-testid="lk-pending"]'))).toContain('Sam Ortiz');
    expect(o.el().querySelector('form[data-ww-form="lockout-handover"]'), 'only the current responsible hands over').toBeNull();
    const btn = Array.from(o.el().querySelectorAll('button')).find((b) => text(b) === saf.lockout.accept) as HTMLButtonElement;
    btn.click();
    const p = await o.post('/api/v1/lockout-records/r1/handover');
    expect(p!.request.body).toEqual({ side: 'oncoming', toUserId: null });
  });

  it('R5_NOTICE_GivenPeopleAndNames_WhenRecorded_ThenThePostCarriesPhaseIdsNamesAndHow', async () => {
    // Run 12 R5b (disclosed amendment, F869: people from the record-scoped read)
    const o = await open('/safety/lockout/r1', EDITOR, { ...RECORD_PEOPLE, '/api/v1/lockout-records/r1': record() });
    o.input('#ln-phase', 'before');
    (o.el().querySelector(`#ln-p-${OTHER}`) as HTMLInputElement).click();
    o.input('#ln-names', 'Contractor crew; Night operator');
    o.input('#ln-how', 'In person at the line');
    await o.submit('form[data-ww-form="lockout-notice"]');
    const p = await o.post('/api/v1/lockout-records/r1/notifications');
    expect(p!.request.body).toEqual({ phase: 'before', notifiedUserIds: [OTHER], notifiedNames: ['Contractor crew', 'Night operator'], how: 'In person at the line' });
  });

  it('R5_CLOSE_GivenOpenRequirements_When409_ThenEachItemIsListed', async () => {
    const o = await open('/safety/lockout/r1', EDITOR, { '/api/v1/lockout-records/r1': record() });
    const btn = Array.from(o.el().querySelectorAll('button')).find((b) => text(b) === saf.lockout.close) as HTMLButtonElement;
    btn.click();
    const p = await o.post('/api/v1/pack-records/r1/status');
    expect(p!.request.body).toEqual({ toStatus: 'closed', reason: null });
    p!.flush({ type: 'urn:wrenchwell:problem:close-requirements-open', title: 'Request refused', status: 409, code: 'close_requirements_open', detail: 'This record cannot close yet.',
      items: ['Device L-17 is still applied.', 'area_inspected'] }, { status: 409, statusText: 'Conflict' });
    await o.settle(4);
    const items = Array.from(o.el().querySelectorAll('[data-testid="lk-close-items"] li')).map((x) => text(x));
    expect(items).toEqual(['Device L-17 is still applied.', 'area_inspected']);
  });

  it('R5_DETAIL_GivenClosedRecord_WhenShown_ThenNoWriteFormsAndTheSealLine', async () => {
    const o = await open('/safety/lockout/r1', EDITOR, { '/api/v1/lockout-records/r1': record({ status: 'closed', sealedRegulated: true, closedAt: '2026-11-18T22:00:00Z' }) });
    expect(o.el().querySelector('[data-testid="lk-apply"]')).toBeNull();
    expect(o.el().querySelector('[data-testid="lk-step-form"]')).toBeNull();
    expect(text(o.el())).toContain(saf.lockout.sealed);
  });

  it('R5_DETAIL_GivenGroupRecord_WhenJoining_ThenTheCallerJoinsWithTheCrew', async () => {
    const o = await open('/safety/lockout/r1', EDITOR, { '/api/v1/lockout-records/r1': record({ participants: [{ entryId: 'p1', userId: OTHER, name: 'Sam Ortiz', crew: 'B', status: 'active', exposed: true }] }) });
    expect(text(o.el())).toContain(saf.lockout.exposedYes);
    o.input('#lj-crew', 'A');
    await o.submit('form[data-ww-form="lockout-join"]');
    const p = await o.post('/api/v1/lockout-records/r1/participants');
    expect(p!.request.body).toEqual({ crew: 'A' });
  });
});

describe('Run 12 R5 procedure exchange (SAF-43)', () => {
  it('R5_EXCHANGE_NEW_GivenTheLayoutForm_WhenCreated_ThenKindAndFieldsArePosted', async () => {
    const o = await open('/safety/lockout/exchange', EDITOR, { '/api/v1/pack-records': { items: [] }, '/api/v1/work-orders': { items: [{ id: 'w1', number: 'WO-1042', title: 'Conveyor motor' }] } });
    const btn = Array.from(o.el().querySelectorAll('button')).find((b) => text(b) === saf.exchange.newExchange) as HTMLButtonElement;
    btn.click();
    await o.settle(6);
    o.input('#xn-wo', 'WO-10');
    await o.settle(4);
    (o.el().querySelector('.wp-list button') as HTMLButtonElement).click();
    await o.settle(1);
    o.input('#xn-exchange_kind', 'lockout');
    o.input('#xn-contractor_company', 'Bayou Electric');
    (o.el().querySelector('#xn-employer_informed_contractor') as HTMLInputElement).click();
    o.input('#xn-exchange_date', '2026-11-18');
    await o.submit('form[data-ww-form="exchange-new"]');
    const p = await o.post('/api/v1/procedure-exchanges');
    expect(p!.request.body).toEqual({ workOrderId: 'w1', exchangeKind: 'lockout', fields: { contractor_company: 'Bayou Electric', employer_informed_contractor: 'true', exchange_date: '2026-11-18' } });
    expect(p!.request.headers.get('X-Client-Operation-Id')).toBeTruthy();
  });

  it('R5_EXCHANGE_DETAIL_GivenSlots_WhenShown_ThenSignaturesSignLinkAndCloseItems', async () => {
    const o = await open('/safety/lockout/exchange/x1', EDITOR, {
      '/api/v1/procedure-exchanges/x1': { id: 'x1', status: 'open', siteId: 's1', workOrderId: 'w1', workOrderNumber: 'WO-1042',
        fields: { exchange_kind: 'lockout', contractor_company: 'Bayou Electric', employer_informed_contractor: 'true', exchange_date: '2026-11-18' },
        signatures: [{ slotNo: 1, slotLabel: 'on-site employer informed', signerUserId: ME, signerName: 'Dana Whitfield', signedAt: '2026-11-18T15:00:00Z', meaning: 'informed' }],
        createdAt: '2026-11-18T14:00:00Z', closedAt: null, sealedRegulated: false, rowVersion: 2 },
    });
    const sig = text(o.el().querySelector('[data-testid="xd-signatures"]'));
    expect(sig).toContain('Slot 1: on-site employer informed');
    expect(sig).toContain('Dana Whitfield');
    expect(sig).toContain(saf.exchange.notSigned);
    expect(text(o.el())).toContain('Bayou Electric');
    expect((o.el().querySelector('[data-testid="xd-sign"]') as HTMLAnchorElement).getAttribute('href')).toBe('/records/pack/procedure_exchange/x1');
    const btn = Array.from(o.el().querySelectorAll('button')).find((b) => text(b) === saf.exchange.close) as HTMLButtonElement;
    btn.click();
    const p = await o.post('/api/v1/pack-records/x1/status');
    expect(p!.request.body).toEqual({ toStatus: 'acknowledged', reason: null });
    p!.flush({ type: 'urn:wrenchwell:problem:close-requirements-open', title: 'Request refused', status: 409, code: 'close_requirements_open', detail: 'x', items: ['Slot 2 (contractor acknowledged) is not signed.'] },
      { status: 409, statusText: 'Conflict' });
    await o.settle(4);
    expect(text(o.el().querySelector('[data-testid="lk-close-items"]'))).toContain('Slot 2 (contractor acknowledged) is not signed.');
  });
});
