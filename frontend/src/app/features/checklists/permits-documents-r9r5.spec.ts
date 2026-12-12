import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { Route, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { routes as appRoutes } from '../../app.routes';

/**
 * Run 9 R5 frontend (QA, red first): permit template versions (PEN-34), document revisions (PEN-35) and the controlled register (PEN-36);
 * D15, D16. Contract: backend/tests/Wrenchwell.Tests.Integration/Run9/R5Support.cs T2, T6, T7. QA readings (screens on existing patterns, no
 * novel design; the Developer's markup must match or Gate 4 names the difference):
 * - permit template detail '/checklists/permit-templates/:id' (lazy checklist routes): GET /api/v1/checklists/permit-templates/{id} gains
 *   versions [{ id, versionNo, state, maxDurationMinutes, minWaitMinutes, earlyClose, reminderLeadMinutes, signerSlots, rowVersion }]; a tab
 *   "Versions" lists one row per version ("Version N", the state label, the maximum minutes). "New version" (checklists.administer) opens form
 *   data-ww-form="permit-template-version" (Maximum duration (minutes), Reminder lead times (minutes) as a comma list, Minimum wait (minutes),
 *   Early close select block|reason, signer slots) POSTing /api/v1/checklists/permit-templates/{id}/versions; a draft row offers "Edit" (PUT
 *   /api/v1/checklists/permit-template-versions/{id}) and "Publish" (POST .../{id}/publish); a published row offers no Edit. Refusals show the
 *   server detail.
 * - controlled register '/documents/controlled' (lazy documents route, documents.view): GET /api/v1/controlled-documents answers { items:
 *   [{ id, title, documentTypeLabel, ownerName, reviewDueOn, status, overdue }] }; an "Overdue review" checkbox reads ?overdue=true. The
 *   register form '/documents/controlled/new' (documents.create) is data-ww-form="controlled-document" (Title, Type, Owner, Review interval
 *   (months), First review due, File); without an owner it posts nothing and names the owner.
 * - document detail '/documents/:id' (documents.view): GET /api/v1/documents/{id} (T6); one row per revision with the state label ("Approved",
 *   "Superseded", "Draft"), the approver or "approver not recorded"; a draft row offers "Approve" (documents.approve) POSTing
 *   /api/v1/documents/{id}/revisions/{n}/approve.
 */

const SITE = { id: 's1', name: 'Houma Plant', shortCode: 'HP', city: 'Houma', country: 'US', timeZone: 'America/Chicago', status: 'active' };

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Priya Okafor', email: 'priya@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions,
    sites: [SITE],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  } as never);
}

const path = (r: { url: string }) => r.url.split('?')[0];
const tick = () => new Promise((r) => setTimeout(r, 0));
const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();

async function request(http: HttpTestingController, url: string, method = 'GET', h?: { detectChanges(): void }): Promise<TestRequest> {
  for (let i = 0; i < 80; i++) {
    const found = http.match((r) => path(r) === url && r.method === method);
    if (found.length) return found[found.length - 1];
    await tick();
    h?.detectChanges();
  }
  throw new Error(`no ${method} request to ${url}`);
}

const seen: string[] = [];

async function pump(http: HttpTestingController, table: Record<string, unknown>, rounds = 8): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    for (const r of http.match((x) => x.method === 'GET' && path(x) in table)) {
      seen.push(r.request.urlWithParams);
      r.flush(table[path(r.request)] as object);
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

const buttons = (root: ParentNode, name: RegExp) =>
  [...root.querySelectorAll('button, [role="tab"], a.ww-btn')].filter((b) => name.test(b.getAttribute('aria-label') || text(b))) as HTMLButtonElement[];
const button = (root: ParentNode, name: RegExp) => buttons(root, name)[0];

function field(root: ParentNode, label: RegExp): HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement | null {
  for (const l of [...root.querySelectorAll('label')]) {
    if (!label.test(text(l))) continue;
    const id = l.getAttribute('for');
    const c = id ? (root.querySelector(`[id="${id}"]`) ?? l.ownerDocument.getElementById(id)) : l.querySelector('input, select, textarea');
    if (c) return c as HTMLInputElement;
  }
  return null;
}

function fill(root: ParentNode, label: RegExp, value: string): void {
  const c = field(root, label);
  if (!c) throw new Error(`no field labelled ${label}`);
  c.value = value;
  c.dispatchEvent(new Event('input', { bubbles: true }));
  c.dispatchEvent(new Event('change', { bubbles: true }));
}

function choose(root: ParentNode, label: RegExp, value: string): void {
  const s = field(root, label) as HTMLSelectElement | null;
  if (!s || s.tagName !== 'SELECT') throw new Error(`no select labelled ${label}`);
  const o = [...s.options].find((x) => x.value === value);
  if (!o) throw new Error(`no option ${value} in ${label}`);
  s.value = o.value;
  s.dispatchEvent(new Event('change', { bubbles: true }));
}

function form(root: ParentNode, key: string): HTMLFormElement {
  const f = root.querySelector(`form[data-ww-form="${key}"]`) ?? document.querySelector(`form[data-ww-form="${key}"]`);
  if (!f) throw new Error(`no form ${key}`);
  return f as HTMLFormElement;
}

function card(root: ParentNode, heading: RegExp): HTMLElement | undefined {
  return [...root.querySelectorAll('section, .ww-card')].find((c) => [...c.querySelectorAll('h2, h3')].some((x) => heading.test(text(x)))) as HTMLElement | undefined;
}

const rowWith = (root: ParentNode, ...parts: string[]) =>
  [...root.querySelectorAll('tbody tr, li, dl > div, [role="row"]')].find((r) => parts.every((p) => text(r).includes(p))) as HTMLElement | undefined;

async function fail(http: HttpTestingController, url: string, method: string, h: { detectChanges(): void }, status: number, code: string, detail: string) {
  (await request(http, url, method, h)).flush({ type: `urn:wrenchwell:problem:${code}`, status, code, detail }, { status, statusText: 'Refused' });
  await settle(h);
}

async function click(root: ParentNode, name: RegExp, h: { detectChanges(): void }): Promise<void> {
  const b = button(root, name);
  if (!b) throw new Error(`no button ${name}`);
  b.click();
  await settle(h);
}

@Component({ template: '' })
class Blank {}

function routeFor(url: string, list: Routes = appRoutes, prefix: string[] = []): { full: string; route: Route } | undefined {
  const segs = url.split('?')[0].split('/').filter((s) => s !== '');
  for (const r of list) {
    const own = (r.path ?? '').split('/').filter((s) => s !== '');
    const full = [...prefix, ...own];
    const fits = full.length <= segs.length && full.every((p, i) => p.startsWith(':') || p === segs[i]);
    if (!fits) continue;
    if (r.loadChildren && full.length > 0) return { full: full.join('/'), route: r };
    if (r.loadComponent && full.length === segs.length) return { full: full.join('/'), route: r };
    const inner = r.children ? routeFor(url, r.children, full) : undefined;
    if (inner) return inner;
  }
  return undefined;
}

async function open(url: string, permissions: string[], table: Record<string, unknown>, direct?: Route) {
  const hit = direct ? undefined : routeFor(url);
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
      ...(direct ? [direct] : []),
      ...(hit ? [{ path: hit.full, loadChildren: hit.route.loadChildren, loadComponent: hit.route.loadComponent, canActivate: hit.route.canActivate } as Route] : []),
      { path: '**', component: Blank },
    ])],
  });
  const http = TestBed.inject(HttpTestingController);
  signInAs(permissions);
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl(url);
  await pump(http, table);
  await nav;
  await settle(h);
  await pump(http, table, 4);
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, h, http };
}

// ------------------------------------------------------------------------------------------------ fixtures (synthetic)

const V1P = { id: 'v1', versionNo: 1, state: 'published', maxDurationMinutes: 480, minWaitMinutes: null, earlyClose: null, reminderLeadMinutes: [240, 60], hardStop: true,
  signerSlots: [{ slotNo: 1, meaning: 'issued', signerRole: 'issuer', required: true }], fieldsSchema: [], publishedAt: '2026-12-01T15:00:00Z', rowVersion: 2 };
const V2D = { ...V1P, id: 'v2', versionNo: 2, state: 'draft', maxDurationMinutes: 240, publishedAt: null, rowVersion: 1 };
const TEMPLATE = { id: 'pt1', name: 'Hot work permit', legallyRequired: true, validityHours: 8, requiresNumber: true, active: true, packId: null, retiredAt: null, rowVersion: 4,
  versions: [V1P, V2D] };
const PT: Record<string, unknown> = {
  '/api/v1/checklists/permit-templates/pt1': TEMPLATE, '/api/v1/checklists/permit-templates': { items: [TEMPLATE] },
  '/api/v1/checklists/permit-template-versions/v1': V1P, '/api/v1/checklists/permit-template-versions/v2': V2D,
};
const ADMIN = ['checklists.view', 'checklists.administer', 'work_orders.view'];

describe('permit template Versions tab (PEN-34-AC3)', () => {
  it('PERM_PEN34_AC3_GivenVersions_WhenTabOpened_ThenEachVersionWithState', async () => {
    const { el, h } = await open('/checklists/permit-templates/pt1', ADMIN, PT);
    await click(el, /^Versions$/, h);
    expect(text(rowWith(el, 'Version 1'))).toContain('Published');
    expect(text(rowWith(el, 'Version 2'))).toContain('Draft');
    expect(text(rowWith(el, 'Version 1'))).toContain('480');
  });

  it('PERM_PEN34_GivenAdministrator_WhenNewVersionSaved_ThenPostsDurationsAndLeads', async () => {
    const { el, h, http } = await open('/checklists/permit-templates/pt1', ADMIN, PT);
    await click(el, /^Versions$/, h);
    await click(el, /^New version$/, h);
    const f = form(el, 'permit-template-version');
    fill(f, /^Maximum duration/, '480');
    fill(f, /^Reminder lead times/, '240, 60');
    fill(f, /^Minimum wait/, '60');
    choose(f, /^Early close/, 'block');
    await settle(h);
    await click(f, /^(Save|Save version|Save draft)$/, h);
    const req = await request(http, '/api/v1/checklists/permit-templates/pt1/versions', 'POST', h);
    expect(req.request.body).toEqual(expect.objectContaining({ maxDurationMinutes: 480, reminderLeadMinutes: [240, 60], minWaitMinutes: 60, earlyClose: 'block' }));
  });

  it('PERM_PEN34_GivenDraft_WhenPublishClicked_ThenPostsPublish', async () => {
    const { el, h, http } = await open('/checklists/permit-templates/pt1', ADMIN, PT);
    await click(el, /^Versions$/, h);
    await click(rowWith(el, 'Version 2')!, /^Publish/, h);
    const confirm = buttons(document, /^Publish$/).filter((b) => !b.disabled);
    if (confirm.length > 1) {
      confirm[confirm.length - 1].click();
      await settle(h);
    }
    await request(http, '/api/v1/checklists/permit-template-versions/v2/publish', 'POST', h);
  });

  it('PERM_PEN34_AC3_GivenPublishedVersion_WhenListed_ThenNoEditAndFrozenRefusalShown', async () => {
    const { el, h, http } = await open('/checklists/permit-templates/pt1', ADMIN, PT);
    await click(el, /^Versions$/, h);
    const published = rowWith(el, 'Version 1')!;
    const edit = button(published, /^Edit/);
    expect(!edit || edit.disabled).toBe(true);
    await click(rowWith(el, 'Version 2')!, /^Edit/, h);
    const f = form(el, 'permit-template-version');
    fill(f, /^Maximum duration/, '120');
    await settle(h);
    await click(f, /^(Save|Save version|Save draft)$/, h);
    await fail(http, '/api/v1/checklists/permit-template-versions/v2', 'PUT', h, 409, 'permit_template_version_frozen', 'This version is published and cannot be changed. Create a new version.');
    expect(text(el)).toContain('This version is published and cannot be changed.');
  });
});

const PLAN = { id: 'cd1', documentId: 'd1', title: 'Emergency evacuation plan', documentTypeLabel: 'Plan', siteId: 's1', siteName: 'Houma Plant', ownerUserId: 'u-luis', ownerName: 'Luis Ortega',
  reviewIntervalMonths: 12, reviewDueOn: '2027-06-30', lastReviewedOn: null, status: 'active', overdue: false, rowVersion: 1 };
const OLD = { ...PLAN, id: 'cd2', documentId: 'd2', title: 'Spill response plan', reviewDueOn: '2026-10-01', overdue: true };
const CD: Record<string, unknown> = {
  '/api/v1/controlled-documents': { items: [PLAN, OLD] }, '/api/v1/users': { items: [{ id: 'u-luis', name: 'Luis Ortega' }], total: 1 },
  '/api/v1/config/lists': [{ id: 'l-cdt', name: 'Controlled document type', values: [{ id: 't-plan', code: 'plan', label: 'Plan', active: true }] }],
};
const DOCS = ['documents.view', 'documents.create', 'documents.edit', 'users.view', 'configuration.view'];

describe('controlled documents register (PEN-36)', () => {
  it('CDOC_PEN36_AC1_GivenRegister_WhenOpened_ThenOwnerAndDueDateListed', async () => {
    const { el } = await open('/documents/controlled', DOCS, CD);
    expect(text(rowWith(el, 'Emergency evacuation plan'))).toContain('Luis Ortega');
    expect(text(rowWith(el, 'Emergency evacuation plan'))).toContain('2027-06-30');
  });

  it('CDOC_PEN36_GivenOverdueFilter_WhenChosen_ThenReadsOverdueOnly', async () => {
    const { el, h, http } = await open('/documents/controlled', DOCS, CD);
    const box = field(el, /^Overdue review/) as HTMLInputElement | null;
    expect(box, 'an Overdue review filter').toBeTruthy();
    box!.click();
    box!.dispatchEvent(new Event('change', { bubbles: true }));
    await settle(h);
    const req = await request(http, '/api/v1/controlled-documents', 'GET', h);
    expect(req.request.urlWithParams).toContain('overdue=true');
  });

  it('CDOC_PEN36_AC3_GivenNoOwner_WhenRegistered_ThenOwnerErrorAndNothingPosted', async () => {
    const { el, h, http } = await open('/documents/controlled/new', DOCS, CD);
    const f = form(el, 'controlled-document');
    fill(f, /^Title/, 'No owner plan');
    choose(f, /^Type/, 't-plan');
    fill(f, /^Review interval/, '12');
    fill(f, /^(First review due|Review due)/, '2027-12-31');
    await settle(h);
    await click(f, /^(Register|Save)$/, h);
    expect(http.match((r) => path(r) === '/api/v1/controlled-documents' && r.method === 'POST').length).toBe(0);
    expect(text(f)).toMatch(/owner/i);
  });
});

const DOC = { id: 'd31', title: 'D-31 compressor procedure', ownerKind: 'asset', approvalRequired: true, currentRevisionNo: 1, rowVersion: 3,
  revisions: [
    { revisionNo: 1, state: 'approved', approvedByUserId: null, approvedByName: null, approvedAt: '2026-11-01T15:00:00Z', effectiveDate: '2026-11-01', supersededAt: null },
    { revisionNo: 2, state: 'draft', approvedByUserId: null, approvedByName: null, approvedAt: null, effectiveDate: null, supersededAt: null },
  ] };
const DT: Record<string, unknown> = { '/api/v1/documents/d31': DOC, '/api/v1/documents/d31/links': { items: [] } };

async function approveDraft(el: HTMLElement, h: { detectChanges(): void }): Promise<void> {
  await click(rowWith(el, 'Draft')!, /^Approve/, h);
  const confirm = buttons(document, /^Approve$/).filter((b) => !b.disabled);
  if (confirm.length > 1) {
    confirm[confirm.length - 1].click();
    await settle(h);
  }
}

describe('document revisions (PEN-35)', () => {
  it('DREV_PEN35_AC8_GivenLegacyApprover_WhenOpened_ThenApproverNotRecordedShown', async () => {
    const { el } = await open('/documents/d31', ['documents.view'], DT);
    expect(text(rowWith(el, 'Approved'))).toContain('approver not recorded');
    expect(rowWith(el, 'Draft'), 'the draft revision row').toBeTruthy();
  });

  it('DREV_PEN35_AC3_GivenApprover_WhenDraftApproved_ThenPostsApprove', async () => {
    const { el, h, http } = await open('/documents/d31', ['documents.view', 'documents.approve'], DT);
    await approveDraft(el, h);
    await request(http, '/api/v1/documents/d31/revisions/2/approve', 'POST', h);
  });

  it('DREV_PEN35_AC3_GivenUploader_WhenRefused_ThenServerSentenceShown', async () => {
    const { el, h, http } = await open('/documents/d31', ['documents.view', 'documents.approve'], DT);
    await approveDraft(el, h);
    await fail(http, '/api/v1/documents/d31/revisions/2/approve', 'POST', h, 409, 'document_approver_must_differ', 'The person who uploaded a revision cannot approve it.');
    expect(text(el)).toContain('The person who uploaded a revision cannot approve it.');
  });
});
