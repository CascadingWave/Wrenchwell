import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { AssetDetailPage } from './asset-detail';
import { AssetDetail } from './models';

/**
 * Run 2 Round E, the custody panel of scr-ast-asset-detail (SCR-AST-008 changed; mockup design/ui-spec/scr-ast-asset-detail-custody.html).
 * A "Custody" tab for assets of a portable class only (requests GET /api/v1/assets/{id}/custody: { portable, current, history });
 * an Out banner while checked out, "Checked out to <name> since <date>, due back <date>" (spec 8), visible to anyone who can view
 * the asset, with the holder's name only with custody.view (the API sends holderName null otherwise); retire is disabled with the
 * stated reason while out (mockup "Unavailable: checked out to <holder>.").
 * Contract: the asset detail answer gains isPortable and custody: null | { checkedOut, overdue, checkedOutAt, dueBackAt, holderName }.
 * Red at run time until the page renders the tab and banner (AssetDetailPage exists; the new fields are cast in).
 */

// ---------------------------------------------------------------------------------------------- helpers (shared text)
const ORG = { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' };

/** Baseline Technician plus the custody grants of spec 4.7 (view, create for self). */
const TECHNICIAN = ['locations.view', 'assets.view', 'assets.create', 'documents.view', 'meters.view', 'meters.create', 'labels.view', 'transfers.view', 'sites.view',
  'custody.view', 'custody.create'];
/** Baseline Supervisor with custody (spec 4.7: view, create, edit, administer) and assets.edit. */
const SUPERVISOR = ['locations.view', 'assets.view', 'assets.edit', 'transfers.view', 'sites.view', 'custody.view', 'custody.create', 'custody.edit', 'custody.administer'];

function signInAs(permissions: string[], user = { id: 'u-me', name: 'Tess Technician', email: 'tess.technician@acme.test' }): void {
  TestBed.inject(Session).me.set({
    user, organization: ORG, permissions, sites: [],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

async function request(http: HttpTestingController, url: string, method = 'GET'): Promise<TestRequest> {
  for (let i = 0; i < 100; i++) {
    const found = http.match((r) => r.url === url && r.method === method);
    if (found.length) return found[0];
    await new Promise((r) => setTimeout(r, 0));
  }
  throw new Error(`no ${method} request to ${url}`);
}

/** Pending requests to a URL (any method) without waiting. */
function pending(http: HttpTestingController, url: string, method?: string): TestRequest[] {
  return http.match((r) => r.url === url && (!method || r.method === method));
}

async function settle(h: { detectChanges(): void }, rounds = 6): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    await new Promise((r) => setTimeout(r, 0));
    h.detectChanges();
  }
}

/** The control a visible label names (label[for] or a control inside the label), matched on the label's text. */
function field<T extends HTMLElement = HTMLInputElement>(root: HTMLElement, label: RegExp): T | null {
  for (const l of Array.from(root.querySelectorAll('label'))) {
    if (!label.test((l.textContent ?? '').replace(/\s+/g, ' ').trim())) continue;
    const id = l.getAttribute('for');
    const control = id ? root.querySelector(`[id="${id}"]`) : l.querySelector('input, select, textarea');
    if (control) return control as T;
  }
  return null;
}

/** The visible value of a control: an input's value or a select's chosen option text. */
function shown(control: HTMLElement | null): string {
  if (!control) return '';
  if (control instanceof HTMLSelectElement) return (control.selectedOptions[0]?.textContent ?? '').trim();
  return ((control as HTMLInputElement).value ?? '').trim();
}

function typeInto(control: HTMLElement | null, value: string): void {
  if (!control) throw new Error('no control to type into');
  (control as HTMLInputElement).value = value;
  control.dispatchEvent(new Event('input', { bubbles: true }));
  control.dispatchEvent(new Event('change', { bubbles: true }));
}

/** Chooses the option whose text matches (a select), dispatching change. */
function chooseOption(control: HTMLElement | null, text: RegExp): void {
  if (!(control instanceof HTMLSelectElement)) throw new Error('not a select');
  const option = Array.from(control.options).find((o) => text.test((o.textContent ?? '').trim()));
  if (!option) throw new Error(`no option ${text} in ${Array.from(control.options).map((o) => o.textContent).join(' | ')}`);
  control.value = option.value;
  control.dispatchEvent(new Event('change', { bubbles: true }));
}

function button(root: HTMLElement, name: RegExp): HTMLButtonElement | null {
  return (Array.from(root.querySelectorAll('button')).find((b) => name.test((b.textContent ?? '').replace(/\s+/g, ' ').trim())) as HTMLButtonElement | undefined) ?? null;
}

function link(root: HTMLElement, name: RegExp): HTMLAnchorElement | null {
  return (Array.from(root.querySelectorAll('a')).find((a) => name.test((a.textContent ?? '').replace(/\s+/g, ' ').trim())) as HTMLAnchorElement | undefined) ?? null;
}

function text(root: HTMLElement | null): string {
  return (root?.textContent ?? '').replace(/\s+/g, ' ');
}

/** The asset detail's / check-in form's "take out of service" control: a checkbox (spec "Also take this item out of service") or the mockup's select. */
function outOfServiceControl(root: HTMLElement): HTMLInputElement | HTMLSelectElement | null {
  return field<HTMLInputElement | HTMLSelectElement>(root, /take (this item|the asset) out of service/i);
}

/** Turns the out-of-service option on, whichever control the screen uses. */
function turnOnOutOfService(control: HTMLInputElement | HTMLSelectElement): void {
  if (control instanceof HTMLSelectElement) chooseOption(control, /^Yes/);
  else if (!control.checked) control.click();
}

/** A record view (contract of GET /custody/{id}); open, held by Tess, checked out by Sam. */
function record(over: Record<string, unknown> = {}): Record<string, unknown> {
  return {
    id: 'r1', assetId: 'a1', assetShortCode: 'AST-000231', assetTag: 'AST-000231', assetName: 'Torque wrench 3/4 in', className: 'Hand tools', siteId: 's1', siteName: 'North Plant',
    siteTimeZone: 'America/Chicago', holderUserId: 'u-me', holderName: 'Tess Technician', checkedOutBy: 'u-sam', checkedOutByName: 'Sam Supervisor',
    checkedOutAt: '2026-10-30T14:00:00Z', dueBackAt: '2026-11-06T22:00:00Z', conditionOut: 'good', conditionOutNote: null, status: 'out', overdue: false, overdueFlaggedAt: null,
    daysOverdue: null, checkedInAt: null, checkedInBy: null, checkedInByName: null, conditionIn: null, conditionInNote: null, returnReason: null, outOfServiceSet: null,
    mine: true, canCheckIn: true, canChangeDue: true, rowVersion: 3, ...over,
  };
}

/** GET /custody/conditions (active values of custody_condition). */
const CONDITIONS = [
  { id: 'v-good', code: 'good', label: 'Good' }, { id: 'v-fair', code: 'fair', label: 'Fair' },
  { id: 'v-worn', code: 'worn', label: 'Worn' }, { id: 'v-damaged', code: 'damaged', label: 'Damaged' },
];

/** The tracker follows forms of the signed-in shells only (.ww-app main): mounts the harness root there. Returns the wrapper to remove. */
function mountInApp(host: HTMLElement): HTMLElement {
  const app = document.createElement('div');
  app.className = 'ww-app';
  const main = document.createElement('main');
  app.appendChild(main);
  document.body.appendChild(app);
  main.appendChild(host);
  return app;
}

const BASE = {
  id: 'a1', shortCode: 'AST-000231', tag: 'AST-000231', name: 'Torque wrench 3/4 in', description: null, classId: 'c-tools', className: 'Hand tools', namingConvention: null,
  locationId: 'l1', locationPath: 'North Plant / Tool crib', siteId: 's1', siteName: 'North Plant', siteTimeZone: 'America/Chicago', parent: null, children: [],
  manufacturer: null, model: null, serialNumber: null, criticalityLevelId: null, criticalityLabel: null, criticalityConsequence: null,
  safetyCritical: false, status: 'in_service', outOfServiceReason: null, outOfServiceSince: null, retiredAt: null, retiredByName: null, retirementReason: null,
  disposalDate: null, disposalMethod: null, disposalValue: null, installDate: null, purchaseDate: null, purchaseCost: null, replacementValue: null, supplierName: null,
  isCatchAll: false, needsCompletion: false, createdAt: '2026-10-01T14:00:00Z', createdByName: 'Pat Planner', updatedAt: '2026-10-01T14:00:00Z', updatedByName: 'Pat Planner',
  rowVersion: 2, tagHistory: [], statusHistory: [], downtime: [], totalDowntimeHours: 0, packFlags: [], availablePackFlags: [],
  downtimeRate: { assetRate: null, assetRateFrom: null, classRate: null, effectiveRate: null, effectiveSource: null, history: [] },
  restriction: { restricted: false, roleNames: [], userHoldsRole: false, reason: null }, transfers: [], dataQuality: [],
  permissions: { canEdit: true, canChangeStatus: true, canRetire: true, canDispose: true, canRequestTransfer: true, canSetRate: false, canSetFlags: false, canReactivate: false, readOnlyReason: null },
};

function asset(over: Record<string, unknown>): AssetDetail {
  return { ...BASE, ...over } as unknown as AssetDetail;
}

const OUT_MARKER = { checkedOut: true, overdue: false, checkedOutAt: '2026-10-30T14:00:00Z', dueBackAt: '2026-11-06T22:00:00Z', holderName: 'Tess Technician', recordId: 'r1' };
const RETURNED = record({ id: 'r0', holderUserId: 'u-sam', holderName: 'Sam Supervisor', checkedOutAt: '2026-10-02T14:00:00Z', dueBackAt: '2026-10-09T22:00:00Z', status: 'returned',
  checkedInAt: '2026-10-09T15:00:00Z', checkedInByName: 'Sam Supervisor', conditionIn: 'good' });
const CUSTODY = { portable: true, current: record(), history: [record(), RETURNED] };

/** Opens /assets/a1; answers the asset and (when asked) its custody; returns every URL requested. */
async function openAs(permissions: string[], detail: AssetDetail): Promise<{ el: HTMLElement; urls: string[] }> {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'assets/:id', component: AssetDetailPage }])] });
  const http = TestBed.inject(HttpTestingController);
  signInAs(permissions, { id: 'u-sam', name: 'Sam Supervisor', email: 'sam@acme.test' });
  const h = await RouterTestingHarness.create();
  await h.navigateByUrl('/assets/a1');
  const urls: string[] = [];
  for (let i = 0; i < 10; i++) {
    await new Promise((r) => setTimeout(r, 0));
    h.detectChanges();
    for (const req of http.match(() => true) as TestRequest[]) {
      urls.push(req.request.urlWithParams);
      if (req.request.url === '/api/v1/assets/a1') req.flush(detail);
      if (req.request.url === '/api/v1/assets/a1/custody') req.flush(CUSTODY);
    }
  }
  await settle(h, 8);
  return { el: h.routeNativeElement as HTMLElement, urls };
}

const tabs = (el: HTMLElement) => Array.from(el.querySelectorAll('nav.ww-tabs a')).map((a) => (a.textContent ?? '').trim());

describe('asset detail: custody tab and Out banner (AST-30, INV-29)', () => {
  it('Custody_AssetDetail_GivenPortableOutAssetAndCustodyView_WhenOpened_ThenOutBannerWithHolderAndCustodyTab', async () => {
    const { el, urls } = await openAs(SUPERVISOR, asset({ isPortable: true, custody: OUT_MARKER }));
    expect(tabs(el)).toContain('Custody');
    expect(urls).toContain('/api/v1/assets/a1/custody');
    expect(text(el)).toMatch(/Checked out to Tess Technician since 2026-10-30, due back 2026-11-06/);
    expect(text(el)).toContain('Current holder');
    expect(text(el)).toContain('Custody history');
    expect(text(el)).toContain('Sam Supervisor'); // the earlier, returned record in the history
    expect(link(el, /^Check in$/) ?? button(el, /^Check in$/)).not.toBeNull();
  });

  it('Custody_AssetDetail_GivenViewerWithoutCustodyView_WhenOpened_ThenOutBannerWithoutHolderAndNoCustodyRequest', async () => {
    const { el, urls } = await openAs(['assets.view', 'locations.view'], asset({ isPortable: true, custody: { ...OUT_MARKER, holderName: null } }));
    expect(text(el)).toContain('Checked out');
    expect(text(el)).not.toContain('Tess Technician');
    expect(urls).not.toContain('/api/v1/assets/a1/custody');
    expect(tabs(el)).not.toContain('Custody');
  });

  it('Custody_AssetDetail_GivenNonPortableClass_WhenOpened_ThenNoCustodyTabNoRequestNoBanner', async () => {
    const { el, urls } = await openAs(SUPERVISOR, asset({ isPortable: false, custody: null, classId: 'c-pump', className: 'Centrifugal pump' }));
    expect(tabs(el)).not.toContain('Custody');
    expect(urls).not.toContain('/api/v1/assets/a1/custody');
    expect(text(el)).not.toMatch(/Checked out to/);
  });

  it('Custody_AssetDetail_GivenOverdueMarker_WhenOpened_ThenOverdueStatedInText', async () => {
    const { el } = await openAs(SUPERVISOR, asset({ isPortable: true, custody: { ...OUT_MARKER, overdue: true, dueBackAt: '2026-10-27T22:00:00Z' } }));
    expect(text(el)).toMatch(/Overdue/);
  });

  it('Custody_AssetDetail_GivenOutAsset_WhenRetireOffered_ThenDisabledWithCheckedOutReason', async () => {
    const { el } = await openAs(SUPERVISOR, asset({ isPortable: true, custody: OUT_MARKER }));
    const retire = button(el, /^Retire asset$/);
    expect(retire).not.toBeNull();
    expect(retire!.disabled).toBe(true);
    expect(text(el)).toMatch(/Unavailable: checked out to Tess Technician/);
  });
});
