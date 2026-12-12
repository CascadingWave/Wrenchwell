import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { PmForm } from './pm-form';

/**
 * Run 9 R1 frontend (QA, red first), PEN-12: one checkbox on the existing PM schedule form (scr-pm-form), off by default, labelled "Keep running
 * while the asset is out of service" with the help text "The PM keeps generating work while the asset is out of service." (entry Design, thin
 * screen). The PM body field is keepRunningWhenOutOfService (brief, PmScheduleView and PmScheduleInput). On a regulated PM the option is refused by
 * the server (422 "Regulated PMs already keep running; this option is for non-regulated PMs"): the screen shows that message at the checkbox.
 * Fixtures and helpers follow pm-form-r7-r2b.spec.ts (the same route and lookups); QA assumption: the help text is the checkbox's
 * aria-describedby text or sits inside its .ww-field.
 */
@Component({ template: '' })
class Blank {}

const SITE = { id: 's1', name: 'Northgate Plant', shortCode: 'NG1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const ALL = ['scheduling.view', 'scheduling.create', 'scheduling.edit', 'scheduling.approve', 'scheduling.administer', 'meters.view', 'inventory.view'];
const PM_URL = '/api/v1/scheduling/pm';
const PREVIEW = `${PM_URL}/preview`;
const LABEL = 'Keep running while the asset is out of service';
const HELP = 'The PM keeps generating work while the asset is out of service.';

const CAL = { intervalN: 1, intervalUnit: 'months', mode: 'fixed', anchorDate: '2027-05-16', anchorDayOfMonth: 16, weekdays: null, nthWeekday: null, nthWeekdayDay: null, windowMinDays: null, windowMaxDays: null };

const PM = (o: Record<string, unknown> = {}) => ({
  id: 'pm1', number: 'PM-000031', name: 'Lubricate conveyor C-3', description: null, state: 'active', kind: 'maintenance', workOrderTypeId: 't-pm',
  priorityId: 'p-routine', checklistTemplateId: 'ck1', checklistTemplateVersion: 3, workOrderTemplateId: null, procedureRevision: 'Rev A', estimatedHours: 1.5,
  assigneeTeamId: null, leadTimeDays: 14, autoApprove: 'follow_type', openOrderPolicy: 'create_new', seasonMonths: null, activeFrom: null, activeTo: null, regulated: false,
  hardMaxValue: null, hardMaxUnit: null, earliestAllowedValue: null, earliestAllowedUnit: null, sourceCitation: null, intervalEffectiveDate: null, hardMaxAction: 'block',
  earlyCompletionRule: 'from_previous_due', modeFloating: false, suspendCause: null, suspendReasonText: null, suspendUntil: null, version: 1, createdBy: 'u-pat',
  rowVersion: 4, targets: [{ id: 'tg1', targetType: 'asset', assetId: 'a1', assetLabel: 'C-3 Conveyor', assetClassId: null, assetClassName: null, locationId: null,
    locationName: null, siteId: 's1', siteName: 'Northgate Plant' }],
  triggers: [{ id: 't1', kind: 'calendar', sequence: 1, calendar: CAL, params: null, active: true }],
  instances: [], versions: [], proposals: [], allowedTransitions: ['edit', 'retire'],
  parentPmScheduleId: null, parentPmNumber: null, exclusionRoll: 'forward', partLines: [], importBatchId: null, keepRunningWhenOutOfService: false, ...o,
});

function lookups(pm: unknown): Record<string, unknown> {
  return {
    '/api/v1/work-orders/lookups': {
      types: [{ valueId: 't-pm', code: 'routine_pm', label: 'Routine PM', closeoutLevel: 'routine' }],
      priorities: [{ valueId: 'p-routine', code: 'routine', label: 'Routine', rank: 3, emergency: false }],
      holdReasons: [], cancelReasons: [], declineReasons: [], sites: [{ id: 's1', name: 'Northgate Plant' }], locations: [],
    },
    '/api/v1/checklists/templates': { items: [{ id: 'ck1', name: 'JP-014 Conveyor lubrication', kind: 'checklist', status: 'active', currentVersion: 3 }], total: 1 },
    '/api/v1/sites': [{ ...SITE }],
    '/api/v1/teams': { items: [], total: 0 },
    '/api/v1/asset-classes/selectable': [],
    '/api/v1/assets/a1': { id: 'a1', siteId: 's1', siteName: 'Northgate Plant', siteTimeZone: 'America/Chicago' },
    '/api/v1/assets/a1/meters': { assetId: 'a1', assetLabel: 'C-3', timeZone: 'America/Chicago', permissions: { canCreate: true, canRecord: true }, meters: [] },
    [`${PM_URL}/worker-status`]: { lastSweepAt: '2027-05-05T09:15:00Z', stale: false, staleAfterMinutes: 30 },
    [PM_URL]: { items: [] },
    [`${PM_URL}/pm1`]: pm,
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

async function open(pm: unknown = PM()): Promise<{ el: HTMLElement; h: RouterTestingHarness; http: HttpTestingController }> {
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
  await pump(http, lookups(pm));
  await nav;
  await settle(h);
  await pump(http, lookups(pm), 3);
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, h, http };
}

function checkbox(el: HTMLElement): HTMLInputElement | null {
  for (const l of [...el.querySelectorAll('label')]) {
    if (!text(l).startsWith(LABEL)) continue;
    const id = l.getAttribute('for');
    const c = (id ? el.querySelector(`[id="${id}"]`) : l.querySelector('input')) as HTMLInputElement | null;
    if (c?.type === 'checkbox') return c;
  }
  return null;
}

function helpOf(el: HTMLElement, c: HTMLInputElement): string {
  const ids = (c.getAttribute('aria-describedby') ?? '').split(/\s+/).filter(Boolean);
  return `${ids.map((id) => text(el.querySelector(`[id="${id}"]`))).join(' ')} ${text(c.closest('.ww-field'))}`;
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

const saveButton = (el: HTMLElement) => [...el.querySelectorAll('button')].filter((b) => /^(Save as [Dd]raft|Save changes|Save)$/.test(text(b))).pop() as HTMLButtonElement;

describe('scr-pm-form keep running (PmForm, PEN-12)', () => {
  it('PEN12_FORM_GivenNonRegulatedPm_WhenOpened_ThenCheckboxOffByDefaultWithTheHelpText', async () => {
    const { el } = await open();
    const c = checkbox(el);
    expect(c, `a checkbox labelled "${LABEL}"`).toBeTruthy();
    expect(c!.checked).toBe(false);
    expect(helpOf(el, c!)).toContain(HELP);
  });

  it('PEN12_FORM_AC2_GivenTicked_WhenSaved_ThenPutCarriesKeepRunningTrue', async () => {
    const { el, h, http } = await open();
    const c = checkbox(el)!;
    c.click();
    await settle(h);
    saveButton(el).click();
    await settle(h);
    const req = await put(http, h);
    expect(req, 'the save is sent').toBeTruthy();
    expect((req!.request.body as { schedule: { keepRunningWhenOutOfService?: boolean } }).schedule.keepRunningWhenOutOfService).toBe(true);
  });

  it('PEN12_FORM_GivenPmWithTheFlag_WhenOpened_ThenChecked', async () => {
    const { el } = await open(PM({ keepRunningWhenOutOfService: true }));
    expect(checkbox(el)?.checked).toBe(true);
  });

  it('PEN12_FORM_AC3_GivenServerRefusesOnRegulated_WhenSaved_ThenMessageAtTheCheckbox', async () => {
    const { el, h, http } = await open(PM({ regulated: true, hardMaxValue: 12, hardMaxUnit: 'months', sourceCitation: 'QA synthetic rule', intervalEffectiveDate: '2027-01-01' }));
    const c = checkbox(el);
    if (c && !c.disabled) {
      c.click();
      await settle(h);
      saveButton(el).click();
      await settle(h);
      const req = await put(http, h);
      req?.flush({ type: 'about:blank', title: 'One or more validation errors occurred.', status: 422, errors: { keepRunningWhenOutOfService: ['Regulated PMs already keep running; this option is for non-regulated PMs'] } },
        { status: 422, statusText: 'Unprocessable Entity' });
      await settle(h);
      expect(text(el)).toContain('Regulated PMs already keep running; this option is for non-regulated PMs');
    } else {
      expect(c, `the checkbox is shown on a regulated PM (disabled with the reason)`).toBeTruthy();
      expect(helpOf(el, c!)).toMatch(/Regulated PMs already keep running/);
    }
  });
});
