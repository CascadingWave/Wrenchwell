import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { PmForm } from './pm-form';

/**
 * Run 7 R2b (QA, red first), CO-R7-17 AC1: on the PM form a part line picked from the catalogue (partId set) shows NO required marker on Unit
 * (the server derives the unit from the part: PmScheduleR4 x.BaseUnitId, Run 6 CO-R6-3 C10); a free-text line keeps "(required)"; a blank unit on
 * the catalogue line is not blocked by the screen (the save is sent) and the server's field error for the free-text line shows at that line.
 * QA assumption: the marker is the <span class="ww-req"> inside the Unit label; "no required marker" = the span is absent or reads "(optional)".
 * Fixtures and helpers follow pm-r4b.spec.ts (scr-pm-form).
 */
@Component({ template: '' })
class Blank {}

const SITE = { id: 's1', name: 'Northgate Plant', shortCode: 'NG1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const ALL = ['scheduling.view', 'scheduling.create', 'scheduling.edit', 'scheduling.approve', 'scheduling.administer', 'meters.view', 'inventory.view'];
const PM_URL = '/api/v1/scheduling/pm';
const PREVIEW = `${PM_URL}/preview`;

const CAL = { intervalN: 1, intervalUnit: 'months', mode: 'fixed', anchorDate: '2026-11-16', anchorDayOfMonth: 16, weekdays: null, nthWeekday: null, nthWeekdayDay: null, windowMinDays: null, windowMaxDays: null };
const CATALOGUE = { id: 'pl1', lineNo: 1, itemCode: 'GR-200', description: 'Grease cartridge', quantity: 1, unit: 'each', partId: 'part-gr200' };
const FREE = { id: 'pl2', lineNo: 2, itemCode: null, description: 'Shop rags, bundle', quantity: 1, unit: 'bundle', partId: null };

const PM = {
  id: 'pm1', number: 'PM-000012', name: 'Quarterly lube, cooling water pumps', description: null, state: 'draft', kind: 'maintenance', workOrderTypeId: 't-pm',
  priorityId: 'p-routine', checklistTemplateId: 'ck1', checklistTemplateVersion: 3, workOrderTemplateId: null, procedureRevision: 'Rev A', estimatedHours: 1.5,
  assigneeTeamId: null, leadTimeDays: 14, autoApprove: 'follow_type', openOrderPolicy: 'create_new', seasonMonths: null, activeFrom: null, activeTo: null, regulated: false,
  hardMaxValue: null, hardMaxUnit: null, earliestAllowedValue: null, earliestAllowedUnit: null, sourceCitation: null, intervalEffectiveDate: null, hardMaxAction: 'block',
  earlyCompletionRule: 'from_previous_due', modeFloating: false, suspendCause: null, suspendReasonText: null, suspendUntil: null, version: 1, createdBy: 'u-pat',
  rowVersion: 4, targets: [{ id: 'tg1', targetType: 'asset', assetId: 'a1', assetLabel: 'CWP-01 Cooling water pump 1', assetClassId: null, assetClassName: null, locationId: null,
    locationName: null, siteId: 's1', siteName: 'Northgate Plant' }],
  triggers: [{ id: 't1', kind: 'calendar', sequence: 1, calendar: CAL, params: null, active: true }],
  instances: [], versions: [], proposals: [], allowedTransitions: ['edit', 'activate', 'retire'],
  parentPmScheduleId: null, parentPmNumber: null, exclusionRoll: 'forward', partLines: [CATALOGUE, FREE], importBatchId: null,
};

const LOOKUPS: Record<string, unknown> = {
  '/api/v1/work-orders/lookups': {
    types: [{ valueId: 't-pm', code: 'routine_pm', label: 'Routine PM', closeoutLevel: 'routine' }],
    priorities: [{ valueId: 'p-routine', code: 'routine', label: 'Routine', rank: 3, emergency: false }],
    holdReasons: [], cancelReasons: [], declineReasons: [], sites: [{ id: 's1', name: 'Northgate Plant' }], locations: [],
  },
  '/api/v1/checklists/templates': { items: [{ id: 'ck1', name: 'JP-014 Pump bearing lubrication', kind: 'checklist', status: 'active', currentVersion: 3 }], total: 1 },
  '/api/v1/sites': [{ ...SITE }],
  '/api/v1/teams': { items: [], total: 0 },
  '/api/v1/asset-classes/selectable': [],
  '/api/v1/assets/a1': { id: 'a1', siteId: 's1', siteName: 'Northgate Plant', siteTimeZone: 'America/Chicago' },
  '/api/v1/assets/a1/meters': { assetId: 'a1', assetLabel: 'CWP-01', timeZone: 'America/Chicago', permissions: { canCreate: true, canRecord: true }, meters: [] },
  [`${PM_URL}/worker-status`]: { lastSweepAt: '2026-11-05T09:15:00Z', stale: false, staleAfterMinutes: 30 },
  [PM_URL]: { items: [] },
  [`${PM_URL}/pm1`]: PM,
};

const path = (r: { url: string }) => r.url.split('?')[0];
const tick = (ms = 0) => new Promise((r) => setTimeout(r, ms));
const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();

async function pump(http: HttpTestingController, rounds = 8): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    for (const r of http.match((x) => x.method === 'GET' && path(x) in LOOKUPS)) r.flush(LOOKUPS[path(r.request)] as object);
    for (const r of http.match((x) => x.method === 'POST' && path(x) === PREVIEW)) r.flush({ siteTimeZone: 'America/Chicago', dues: [] });
    await tick();
  }
}

async function settle(h: { detectChanges(): void }): Promise<void> {
  for (let i = 0; i < 6; i++) { await tick(); h.detectChanges(); }
}

async function open(): Promise<{ el: HTMLElement; h: RouterTestingHarness; http: HttpTestingController }> {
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
  await pump(http);
  await nav;
  await settle(h);
  await pump(http, 3);
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, h, http };
}

/** The Unit labels of the part lines in screen order (labels whose for= starts with pf-pl-unit-). */
const unitLabels = (el: HTMLElement) => [...el.querySelectorAll('label[for^="pf-pl-unit-"]')] as HTMLLabelElement[];
const required = (l: HTMLLabelElement) => /\(required\)/.test(text(l.querySelector('.ww-req')));
const unitInput = (el: HTMLElement, l: HTMLLabelElement) => el.querySelector(`[id="${l.getAttribute('for')}"]`) as HTMLInputElement;

function set(c: HTMLInputElement, value: string): void {
  c.value = value;
  c.dispatchEvent(new Event('input', { bubbles: true }));
  c.dispatchEvent(new Event('change', { bubbles: true }));
}

async function put(http: HttpTestingController, h: { detectChanges(): void }): Promise<TestRequest | undefined> {
  for (let i = 0; i < 80; i++) {
    const found = http.match((r) => r.method === 'PUT' && path(r) === `${PM_URL}/pm1`);
    if (found.length) return found[found.length - 1];
    await tick(i < 20 ? 0 : 25);
    h.detectChanges();
  }
  return undefined;
}

describe('scr-pm-form part-line unit marker (PmForm, CO-R7-17 AC1)', () => {
  it('CO_R7_17_AC1_GivenACatalogueAndAFreeTextLine_WhenRendered_ThenOnlyTheFreeTextUnitIsMarkedRequired', async () => {
    const { el } = await open();
    const labels = unitLabels(el);
    expect(labels.length, 'two part lines with a Unit field').toBe(2);
    expect(required(labels[0]), 'the catalogue line (partId set): no required marker on Unit (RED today: "(required)")').toBe(false);
    expect(required(labels[1]), 'the free-text line keeps the required marker').toBe(true);
    expect(unitInput(el, labels[0]).disabled, 'the catalogue unit stays editable').toBe(false);
  });

  it('CO_R7_17_AC1_GivenBothUnitsBlank_WhenSaved_ThenTheSaveIsSentAndTheServerErrorShowsAtTheFreeTextLine', async () => {
    const { el, h, http } = await open();
    const labels = unitLabels(el);
    for (const l of labels) set(unitInput(el, l), '');
    await settle(h);
    const save = [...el.querySelectorAll('button')].filter((b) => /^(Save as [Dd]raft|Save changes|Save)$/.test(text(b))).pop() as HTMLButtonElement;
    save.click();
    await settle(h);
    const req = await put(http, h);
    expect(req, 'the screen sends the save with blank units (the server derives the catalogue unit)').toBeTruthy();
    const lines = (req!.request.body as { schedule: { partLines: { id: string | null; unit: string | null }[] } }).schedule.partLines;
    expect(lines.find((l) => l.id === 'pl1')?.unit ?? '', 'the catalogue line goes blank').toBe('');
    req!.flush({ type: 'about:blank', title: 'One or more validation errors occurred.', status: 422, errors: { 'partLines[1].unit': ['Enter the unit.'], partLines: ['Enter the unit.'] } },
      { status: 422, statusText: 'Unprocessable Entity' });
    await settle(h);
    const freeField = labels[1].closest('.ww-field')!;
    expect(text(freeField), 'the field error at the free-text line').toMatch(/Enter the unit/);
    expect(text(labels[0].closest('.ww-field')), 'no error at the catalogue line').not.toMatch(/Enter the unit/);
  });
});
