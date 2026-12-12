import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Component } from '@angular/core';
import { Session } from '../../core/session';
import { PmForm } from './pm-form';

/**
 * Run 4 R5c frontend, the PM form's regulatory attributes (QA, red first; brief qa_r5c addition 5; fork K89).
 * K89: PmScheduleInput/View gain Regulatory, Authority, RequirementText (protected attributes like the hard maximum: on an active PM a change
 * becomes a proposal; regulatory implies regulated); CertificateRequired (R5) is in the same regulated section.
 * Contract: PmContracts.cs (camelCase): PUT /scheduling/pm/{id} { schedule: PmScheduleInput, rowVersion }; POST /scheduling/pm/{id}/proposals
 * { schedule, reason, rowVersion }; the 409 pm_proposal_required problem carries "attributes" at the top level (R2b precedent).
 * QA assumptions (one line each):
 * - the four fields sit in the regulated section of pm-form (shown once Regulated is ticked, or always for a regulated PM); labels
 *   "Regulatory", "Authority", "Requirement text", "Certificate required" (brief wording).
 * - "Regulatory implies Regulated": a save with Regulatory ticked carries regulated = true (asserted on the body; how the form shows it is free).
 * - the protected path is the existing R2b one: either the form offers "Propose change" before saving or the server's 409 makes it offer it.
 */

const SITE = { id: 's1', name: 'Northgate Plant', shortCode: 'NG1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const ALL = ['scheduling.view', 'scheduling.create', 'scheduling.edit', 'scheduling.approve', 'scheduling.suspend', 'scheduling.administer'];

function signInAs(permissions: string[], userId = 'u-me'): void {
  TestBed.inject(Session).me.set({
    user: { id: userId, name: 'Avery Admin', email: 'admin@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions, sites: [SITE],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

const path = (r: { url: string }) => r.url.split('?')[0];
const tick = (ms = 0) => new Promise((r) => setTimeout(r, ms));

async function request(http: HttpTestingController, url: string, method = 'GET', h?: { detectChanges(): void }): Promise<TestRequest> {
  for (let i = 0; i < 100; i++) {
    const found = http.match((r) => path(r) === url && r.method === method);
    if (found.length) return found[0];
    await tick(i < 20 ? 0 : 25);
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

const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();
const buttons = (root: ParentNode, name: RegExp) => [...root.querySelectorAll('button')].filter((b) => name.test(text(b))) as HTMLButtonElement[];
const button = (root: ParentNode, name: RegExp) => buttons(root, name)[0];

type Control = HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement;

function field(root: ParentNode, label: RegExp): Control | null {
  for (const l of [...root.querySelectorAll('label')]) {
    if (!label.test(text(l))) continue;
    const id = l.getAttribute('for');
    const c = id ? (root.querySelector(`[id="${id}"]`) ?? l.ownerDocument.getElementById(id)) : l.querySelector('input, select, textarea');
    if (c) return c as Control;
  }
  return null;
}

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

function tickBox(root: ParentNode, label: RegExp, on = true): void {
  const c = field(root, label) as HTMLInputElement | null;
  if (!c) throw new Error(`no checkbox labelled ${label}`);
  if (c.checked !== on) c.click();
}

function form(root: ParentNode, key: string): HTMLFormElement {
  const f = root.querySelector(`form[data-ww-form="${key}"]`) ?? document.querySelector(`form[data-ww-form="${key}"]`);
  if (!f) throw new Error(`no form ${key}`);
  return f as HTMLFormElement;
}

const refused = (status: number, code: string, detail: string, ext: Record<string, unknown> = {}) =>
  ({ type: `urn:wrenchwell:problem:${code.replace(/_/g, '-')}`, title: 'Request refused', status, detail, code, ...ext });
const conflict = { status: 409, statusText: 'Conflict' };

const REGULATED = /This schedule is regulated|^Regulated/i;
const REGULATORY = /^Regulatory/;
const AUTHORITY = /^Authority/;
const REQUIREMENT = /^Requirement text/;
const CERT_REQUIRED = /^Certificate required/;
const saveButton = (el: ParentNode) => buttons(el, /^(Save as [Dd]raft|Save changes|Save)$/).pop();

// ------------------------------------------------------------------------------------------------ fixtures (synthetic)

const PM_URL = '/api/v1/scheduling/pm';
const CAL = { intervalN: 12, intervalUnit: 'months', mode: 'fixed', anchorDate: '2026-03-01', anchorDayOfMonth: 1, weekdays: null, nthWeekday: null, nthWeekdayDay: null,
  windowMinDays: null, windowMaxDays: null };

/** A regulated annual inspection PM (state per test); not regulatory unless the test says so. */
function REG(o: Record<string, unknown> = {}) {
  return {
    id: 'pm2', number: 'PM-000019', name: 'Annual pressure vessel inspection', description: 'Annual internal and external inspection.', state: 'draft',
    kind: 'inspection_periodic', workOrderTypeId: 't-insp', priorityId: 'p-routine', checklistTemplateId: 'ck1', checklistTemplateVersion: 3, workOrderTemplateId: null,
    procedureRevision: 'Rev A', estimatedHours: 2, assigneeTeamId: null, leadTimeDays: 14, autoApprove: 'follow_type', openOrderPolicy: 'create_new', seasonMonths: null,
    activeFrom: null, activeTo: null, regulated: true, hardMaxValue: 12, hardMaxUnit: 'months', earliestAllowedValue: null, earliestAllowedUnit: null,
    sourceCitation: 'QA synthetic rule 4.2.1 (not a real authority)', intervalEffectiveDate: '2026-03-01', hardMaxAction: 'block', earlyCompletionRule: 'from_previous_due',
    modeFloating: false, suspendCause: null, suspendReasonText: null, suspendUntil: null, version: 2, createdBy: 'u-pat', rowVersion: 9,
    targets: [{ id: 'tg9', targetType: 'asset', assetId: 'a9', assetLabel: 'AST-000310 Boiler B-1', assetClassId: null, assetClassName: null, locationId: null,
      locationName: null, siteId: 's1', siteName: 'Northgate Plant' }],
    triggers: [{ id: 't9', kind: 'calendar', sequence: 1, calendar: CAL, params: null, active: true }],
    instances: [], versions: [], proposals: [], allowedTransitions: ['edit', 'activate', 'retire'], parentPmScheduleId: null, parentPmNumber: null,
    exclusionRoll: 'forward', partLines: [], importBatchId: null, stops: [], certificateRequired: false, regulatory: false, authority: null, requirementText: null, ...o,
  };
}

const LOOKUPS = {
  '/api/v1/work-orders/lookups': {
    types: [{ valueId: 't-pm', code: 'routine_pm', label: 'Routine PM', closeoutLevel: 'routine' }, { valueId: 't-insp', code: 'inspection', label: 'Inspection', closeoutLevel: 'inspection' }],
    priorities: [{ valueId: 'p-routine', code: 'routine', label: 'Routine', rank: 3, emergency: false }],
    holdReasons: [], cancelReasons: [], declineReasons: [], sites: [{ id: 's1', name: 'Northgate Plant' }], locations: [],
  },
  '/api/v1/checklists/templates': { items: [{ id: 'ck1', name: 'JP-021 Pressure vessel inspection', kind: 'inspection', status: 'active', currentVersion: 3 }], total: 1 },
  '/api/v1/sites': [{ ...SITE }],
  '/api/v1/teams': { items: [], total: 0 },
};

@Component({ template: '' })
class Blank {}

function bed(): HttpTestingController {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
      { path: 'scheduling/pm/new', component: PmForm },
      { path: 'scheduling/pm/:id/edit', component: PmForm },
      { path: '**', component: Blank },
    ])],
  });
  return TestBed.inject(HttpTestingController);
}

async function open(http: HttpTestingController, url: string, table: Record<string, unknown>): Promise<{ el: HTMLElement; h: RouterTestingHarness }> {
  const all = { ...LOOKUPS, ...table };
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl(url);
  await pump(http, all);
  await nav;
  await settle(h);
  await pump(http, all, 3);
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, h };
}

type Schedule = { regulated: boolean; regulatory: boolean; authority: string | null; requirementText: string | null; certificateRequired: boolean };

// ================================================================================================ scr-pm-form regulated section (K89)

describe('scr-pm-form regulatory attributes (PmForm, K89, WOM-50)', () => {
  it('K89_FORM_GivenARegulatedDraft_WhenRegulatoryAuthorityRequirementAndCertificateRequiredAreEntered_ThenThePutCarriesThem', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/pm/pm2/edit', { [`${PM_URL}/pm2`]: REG() });
    form(el, 'pm-form');
    tickBox(el, REGULATED);
    await settle(h);
    for (const [label, what] of [[REGULATORY, 'Regulatory'], [AUTHORITY, 'Authority'], [REQUIREMENT, 'Requirement text'], [CERT_REQUIRED, 'Certificate required']] as const) {
      expect(field(el, label), `${what} in the regulated section`).toBeTruthy();
    }
    expect((field(el, REGULATORY) as HTMLInputElement).type, 'Regulatory is a checkbox').toBe('checkbox');
    expect((field(el, CERT_REQUIRED) as HTMLInputElement).type, 'Certificate required is a checkbox').toBe('checkbox');
    tickBox(el, REGULATORY);
    await settle(h);
    fill(el, AUTHORITY, 'State boiler board (synthetic)');
    fill(el, REQUIREMENT, 'Annual thorough examination of the pressure vessel (synthetic requirement)');
    tickBox(el, CERT_REQUIRED);
    await settle(h);
    saveButton(el)!.click();
    await settle(h);
    const put = await request(http, `${PM_URL}/pm2`, 'PUT', h);
    const body = put.request.body as { schedule: Schedule; rowVersion: number };
    expect(body.schedule.regulatory).toBe(true);
    expect(body.schedule.regulated, 'regulatory implies regulated').toBe(true);
    expect(body.schedule.authority).toBe('State boiler board (synthetic)');
    expect(body.schedule.requirementText).toBe('Annual thorough examination of the pressure vessel (synthetic requirement)');
    expect(body.schedule.certificateRequired).toBe(true);
    expect(body.rowVersion).toBe(9);
  });

  it('K89_FORM_GivenARegulatoryPm_WhenOpened_ThenTheFieldsShowTheStoredValues', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await open(http, '/scheduling/pm/pm2/edit', {
      [`${PM_URL}/pm2`]: REG({ regulatory: true, authority: 'State boiler board (synthetic)', requirementText: 'Annual examination (synthetic)', certificateRequired: true }),
    });
    expect((field(el, REGULATED) as HTMLInputElement).checked, 'Regulated is ticked').toBe(true);
    expect((field(el, REGULATORY) as HTMLInputElement).checked, 'Regulatory is ticked').toBe(true);
    expect(field(el, AUTHORITY)!.value).toBe('State boiler board (synthetic)');
    expect(field(el, REQUIREMENT)!.value).toBe('Annual examination (synthetic)');
    expect((field(el, CERT_REQUIRED) as HTMLInputElement).checked, 'Certificate required is ticked').toBe(true);
  });

  it('K89_FORM_GivenAnActiveRegulatoryPm_WhenTheAuthorityChanges_ThenNothingIsAppliedDirectlyAndAProposalCarriesTheNewAuthority', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/pm/pm2/edit', {
      [`${PM_URL}/pm2`]: REG({ state: 'active', regulatory: true, authority: 'State boiler board (synthetic)', requirementText: 'Annual examination (synthetic)',
        allowedTransitions: ['edit', 'propose', 'suspend', 'retire'] }),
    });
    fill(el, AUTHORITY, 'Regional pressure equipment office (synthetic)');
    await settle(h);
    // the form may offer "Propose change" (with its Reason) before saving; otherwise the server refuses the normal save with 409
    const early = button(el, /^Propose change$/);
    if (!field(el, /^Reason/) && early && !early.disabled) {
      early.click();
      await settle(h);
    }
    if (!field(el, /^Reason/)) {
      saveButton(el)!.click();
      await settle(h);
      (await request(http, `${PM_URL}/pm2`, 'PUT', h)).flush(refused(409, 'pm_proposal_required',
        'These attributes of a regulated PM change only through an approved proposal: authority.', { attributes: ['authority'] }), conflict);
      await settle(h);
    }
    expect(text(el), 'the protected attribute is named').toMatch(/authority/i);
    http.expectNone((r) => r.method === 'POST' && path(r) === `${PM_URL}/pm2/proposals`);
    fill(el, /^Reason/, 'The authority was reassigned by the state (synthetic)');
    await settle(h);
    button(el, /^Propose change$/)!.click();
    await settle(h);
    const post = await request(http, `${PM_URL}/pm2/proposals`, 'POST', h);
    const body = post.request.body as { schedule: Schedule; reason: string; rowVersion: number };
    expect(body.schedule.authority).toBe('Regional pressure equipment office (synthetic)');
    expect(body.schedule.regulatory).toBe(true);
    expect(body.reason).toBe('The authority was reassigned by the state (synthetic)');
    expect(body.rowVersion).toBe(9);
    http.expectNone((r) => r.method === 'PUT' && path(r) === `${PM_URL}/pm2`);
  });
});
