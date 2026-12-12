import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { PmForm } from './pm-form';

/**
 * Run 12 R4b (QA18, red first; B19 finding 1, Tier 1 candidate): the PM form prefills the stored inspection basis from the view and sends
 * the basis keys ONLY when the person changed the basis (kind or note). A save that leaves the basis untouched carries neither basisKind nor
 * basisNote (absent, never null), so the server keeps the stored basis. Fixtures copied from pm-basis-r12-r4.spec.ts (same route and lookups).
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


const nameInput = (el: HTMLElement) => el.querySelector('#pf-name') as HTMLInputElement;

function typeName(el: HTMLElement, value: string): void {
  const i = nameInput(el);
  i.value = value;
  i.dispatchEvent(new Event('input'));
}

async function savedSchedule(el: HTMLElement, h: { detectChanges(): void }, http: HttpTestingController): Promise<Record<string, unknown>> {
  saveButton(el).click();
  await settle(h);
  return ((await put(http, h)).request.body as { schedule: Record<string, unknown> }).schedule;
}

describe('Run 12 R4b: PM basis kept on an unrelated edit (SAF-05, B19 finding 1)', () => {
  it('prefills the stored basis and, when only the name changes, sends no basis keys', async () => {
    const { el, h, http } = await open(PM({ basisKind: 'operating_experience', basisNote: 'Seal wear found at 8 months in 2026 audit' }));
    expect((el.querySelector('#pf-basis') as HTMLSelectElement).value).toBe('operating_experience');
    expect((el.querySelector('#pf-basis-note') as HTMLTextAreaElement).value).toBe('Seal wear found at 8 months in 2026 audit');
    typeName(el, 'Inspect relief valve RV-7 (east bay)');
    await settle(h);
    const schedule = await savedSchedule(el, h, http);
    expect(schedule['name']).toBe('Inspect relief valve RV-7 (east bay)');
    expect(schedule).not.toHaveProperty('basisKind');
    expect(schedule).not.toHaveProperty('basisNote');
  });

  it('a view without basis fields (nothing stored) and an untouched basis: the save carries no basis keys (never an explicit null)', async () => {
    const { el, h, http } = await open(PM());
    typeName(el, 'Inspect relief valve RV-7 renamed');
    await settle(h);
    const schedule = await savedSchedule(el, h, http);
    expect(schedule).not.toHaveProperty('basisKind');
    expect(schedule).not.toHaveProperty('basisNote');
  });

  it('a changed basis kind is sent (with a null note for a kind other than operating experience)', async () => {
    const { el, h, http } = await open(PM({ basisKind: 'manufacturer_recommendation', basisNote: null }));
    const sel = el.querySelector('#pf-basis') as HTMLSelectElement;
    expect(sel.value).toBe('manufacturer_recommendation');
    sel.value = 'recognized_good_practice';
    sel.dispatchEvent(new Event('change'));
    await settle(h);
    const schedule = await savedSchedule(el, h, http);
    expect(schedule['basisKind']).toBe('recognized_good_practice');
    expect(schedule['basisNote']).toBeNull();
  });

  it('a changed note alone sends the kind with it (the server validates the note against the kind)', async () => {
    const { el, h, http } = await open(PM({ basisKind: 'operating_experience', basisNote: 'Seal wear found at 8 months in 2026 audit' }));
    const note = el.querySelector('#pf-basis-note') as HTMLTextAreaElement;
    note.value = 'Seal wear found at 7 months in the 2026 audit';
    note.dispatchEvent(new Event('input'));
    await settle(h);
    const schedule = await savedSchedule(el, h, http);
    expect(schedule['basisKind']).toBe('operating_experience');
    expect(schedule['basisNote']).toBe('Seal wear found at 7 months in the 2026 audit');
  });

  it('clearing a stored basis to Not stated sends an explicit null (the server then refuses it on a flagged asset)', async () => {
    const { el, h, http } = await open(PM({ basisKind: 'manufacturer_recommendation', basisNote: null }));
    const sel = el.querySelector('#pf-basis') as HTMLSelectElement;
    sel.value = '';
    sel.dispatchEvent(new Event('change'));
    await settle(h);
    const schedule = await savedSchedule(el, h, http);
    expect(schedule).toHaveProperty('basisKind', null);
  });
});
