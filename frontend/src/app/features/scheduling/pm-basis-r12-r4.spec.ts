import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { PmForm } from './pm-form';
import { pm } from './strings';

/**
 * Run 12 R4 (SAF-05; spec 5 and 6: the existing PM form, no new screen; Builder B19): the inspection basis (basisKind: manufacturer
 * recommendation, recognized good practice, operating experience) and, for operating experience, its note (basisNote). The server answers
 * 422 basis_required and basis_invalid at basisKind and 422 basis_note_required at basisNote; each message is shown at its field.
 * Fixtures follow pm-keep-running-r9.spec.ts (the same route and lookups).
 */
@Component({ template: '' })
class Blank {}

const SITE = { id: 's1', name: 'Northgate Plant', shortCode: 'NG1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const ALL = ['scheduling.view', 'scheduling.create', 'scheduling.edit', 'scheduling.approve', 'scheduling.administer', 'meters.view', 'inventory.view'];
const PM_URL = '/api/v1/scheduling/pm';
const PREVIEW = `${PM_URL}/preview`;
const CAL = { intervalN: 1, intervalUnit: 'months', mode: 'fixed', anchorDate: '2027-05-16', anchorDayOfMonth: 16, weekdays: null, nthWeekday: null, nthWeekdayDay: null, windowMinDays: null, windowMaxDays: null };

const PM = (o: Record<string, unknown> = {}) => ({
  id: 'pm1', number: 'PM-000031', name: 'Inspect relief valve RV-7', description: null, state: 'active', kind: 'inspection', workOrderTypeId: 't-pm',
  priorityId: 'p-routine', checklistTemplateId: 'ck1', checklistTemplateVersion: 3, workOrderTemplateId: null, procedureRevision: 'Rev A', estimatedHours: 1.5,
  assigneeTeamId: null, leadTimeDays: 14, autoApprove: 'follow_type', openOrderPolicy: 'create_new', seasonMonths: null, activeFrom: null, activeTo: null, regulated: false,
  hardMaxValue: null, hardMaxUnit: null, earliestAllowedValue: null, earliestAllowedUnit: null, sourceCitation: null, intervalEffectiveDate: null, hardMaxAction: 'block',
  earlyCompletionRule: 'from_previous_due', modeFloating: false, suspendCause: null, suspendReasonText: null, suspendUntil: null, version: 1, createdBy: 'u-pat',
  rowVersion: 4, targets: [{ id: 'tg1', targetType: 'asset', assetId: 'a1', assetLabel: 'RV-7 Relief valve', assetClassId: null, assetClassName: null, locationId: null,
    locationName: null, siteId: 's1', siteName: 'Northgate Plant' }],
  triggers: [{ id: 't1', kind: 'calendar', sequence: 1, calendar: CAL, params: null, active: true }],
  instances: [], versions: [], proposals: [], allowedTransitions: ['edit', 'retire'],
  parentPmScheduleId: null, parentPmNumber: null, exclusionRoll: 'forward', partLines: [], importBatchId: null, keepRunningWhenOutOfService: false, ...o,
});

function lookups(view: unknown): Record<string, unknown> {
  return {
    '/api/v1/work-orders/lookups': {
      types: [{ valueId: 't-pm', code: 'routine_pm', label: 'Routine PM', closeoutLevel: 'routine' }],
      priorities: [{ valueId: 'p-routine', code: 'routine', label: 'Routine', rank: 3, emergency: false }],
      holdReasons: [], cancelReasons: [], declineReasons: [], sites: [{ id: 's1', name: 'Northgate Plant' }], locations: [],
    },
    '/api/v1/checklists/templates': { items: [{ id: 'ck1', name: 'JP-014 Valve inspection', kind: 'checklist', status: 'active', currentVersion: 3 }], total: 1 },
    '/api/v1/sites': [{ ...SITE }],
    '/api/v1/teams': { items: [], total: 0 },
    '/api/v1/asset-classes/selectable': [],
    '/api/v1/assets/a1': { id: 'a1', siteId: 's1', siteName: 'Northgate Plant', siteTimeZone: 'America/Chicago' },
    '/api/v1/assets/a1/meters': { assetId: 'a1', assetLabel: 'RV-7', timeZone: 'America/Chicago', permissions: { canCreate: true, canRecord: true }, meters: [] },
    [`${PM_URL}/worker-status`]: { lastSweepAt: '2027-05-05T09:15:00Z', stale: false, staleAfterMinutes: 30 },
    [PM_URL]: { items: [] },
    [`${PM_URL}/pm1`]: view,
  };
}

const path = (r: { url: string }) => r.url.split('?')[0];
const tick = (ms = 0) => new Promise((r) => setTimeout(r, ms));
const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();

async function pump(http: HttpTestingController, table: Record<string, unknown>, rounds = 8): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    for (const r of http.match((x) => x.method === 'GET' && path(x) in table)) r.flush(table[path(r.request)] as object);
    for (const r of http.match((x) => x.method === 'POST' && path(x) === PREVIEW)) r.flush({ siteTimeZone: 'America/Chicago', dues: [] });
    await tick();
  }
}

async function settle(h: { detectChanges(): void }): Promise<void> {
  for (let i = 0; i < 6; i++) { await tick(); h.detectChanges(); }
}

async function open(view: unknown = PM()): Promise<{ el: HTMLElement; h: RouterTestingHarness; http: HttpTestingController }> {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'scheduling/pm/:id/edit', component: PmForm }, { path: '**', component: Blank }])],
  });
  const http = TestBed.inject(HttpTestingController);
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Avery Admin', email: 'admin@acme.test' }, organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions: ALL, sites: [SITE],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl('/scheduling/pm/pm1/edit');
  await pump(http, lookups(view));
  await nav;
  await settle(h);
  await pump(http, lookups(view), 3);
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, h, http };
}

async function put(http: HttpTestingController, h: { detectChanges(): void }): Promise<TestRequest> {
  for (let i = 0; i < 80; i++) {
    const found = http.match((r) => r.method === 'PUT' && path(r) === `${PM_URL}/pm1`);
    if (found.length) return found[found.length - 1];
    await tick(i < 20 ? 0 : 25);
    h.detectChanges();
  }
  throw new Error('no PUT');
}

const saveButton = (el: HTMLElement) => [...el.querySelectorAll('button')].filter((b) => /^(Save as [Dd]raft|Save changes|Save)$/.test(text(b))).pop() as HTMLButtonElement;

function choose(el: HTMLElement, value: string): void {
  const sel = el.querySelector('#pf-basis') as HTMLSelectElement;
  sel.value = value;
  sel.dispatchEvent(new Event('change'));
}

describe('Run 12 R4: PM inspection basis (SAF-05)', () => {
  it('the basis select offers the three kinds (not stated by default) and its labelled field; the note shows for operating experience only', async () => {
    const { el, h } = await open();
    const sel = el.querySelector('#pf-basis') as HTMLSelectElement;
    expect(el.querySelector('label[for="pf-basis"]')?.textContent).toContain(pm.form.basisKind);
    expect([...sel.options].map((o) => text(o))).toEqual(['Not stated', 'Manufacturer recommendation', 'Recognized good practice', 'Operating experience']);
    expect(sel.value).toBe('');
    expect(el.querySelector('#pf-basis-note')).toBeNull();
    choose(el, 'operating_experience');
    await settle(h);
    expect(el.querySelector('label[for="pf-basis-note"]')?.textContent).toContain(pm.form.basisNote);
    choose(el, 'recognized_good_practice');
    await settle(h);
    expect(el.querySelector('#pf-basis-note')).toBeNull();
  });

  it('the save carries basisKind and, for operating experience, basisNote; a stored basis is shown when the view carries it', async () => {
    const { el, h, http } = await open(PM({ basisKind: 'operating_experience', basisNote: 'Ten years without a lift failure' }));
    expect((el.querySelector('#pf-basis') as HTMLSelectElement).value).toBe('operating_experience');
    expect((el.querySelector('#pf-basis-note') as HTMLTextAreaElement).value).toBe('Ten years without a lift failure');
    saveButton(el).click();
    await settle(h);
    const req = await put(http, h);
    const schedule = (req.request.body as { schedule: Record<string, unknown> }).schedule;
    // Run 12 R4b (disclosed amendment, F808: untouched basis keys are not sent): the stored basis is left out of the body (absent keeps it on the
    // server); was: basisKind 'operating_experience' and basisNote 'Ten years without a lift failure' sent unchanged
    expect(schedule).not.toHaveProperty('basisKind');
    expect(schedule).not.toHaveProperty('basisNote');
  });

  it('a kind other than operating experience sends no note; not stated sends null', async () => {
    const { el, h, http } = await open();
    choose(el, 'manufacturer_recommendation');
    await settle(h);
    saveButton(el).click();
    await settle(h);
    const schedule = ((await put(http, h)).request.body as { schedule: Record<string, unknown> }).schedule;
    expect(schedule['basisKind']).toBe('manufacturer_recommendation');
    expect(schedule['basisNote']).toBeNull();
  });

  it('422 basis_required is shown at the basis; 422 basis_note_required at the note', async () => {
    const { el, h, http } = await open();
    saveButton(el).click();
    await settle(h);
    const msg = 'Choose the inspection basis: a target asset is flagged and this inspection needs its basis recorded.';
    (await put(http, h)).flush({ type: 'x', title: 'Validation', status: 422, detail: msg, code: 'basis_required', errors: { basisKind: [msg] } },
      { status: 422, statusText: 'Unprocessable Entity' });
    await settle(h);
    expect(text(el.querySelector('#pf-basis-e'))).toBe(msg);
    expect(el.querySelector('#pf-basis')?.getAttribute('aria-invalid')).toBe('true');

    choose(el, 'operating_experience');
    await settle(h);
    saveButton(el).click();
    await settle(h);
    const note = 'Describe the operating experience (3 to 1000 characters).';
    (await put(http, h)).flush({ type: 'x', title: 'Validation', status: 422, detail: note, code: 'basis_note_required', errors: { basisNote: [note] } },
      { status: 422, statusText: 'Unprocessable Entity' });
    await settle(h);
    expect(text(el.querySelector('#pf-basis-note-e'))).toBe(note);
    expect(el.querySelector('#pf-basis-note')?.getAttribute('aria-invalid')).toBe('true');
  });
});
