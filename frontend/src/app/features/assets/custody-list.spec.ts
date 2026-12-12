import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { CustodyListPage } from './custody-list';

/**
 * Run 2 Round E, scr-ast-custody-list (SCR-AST-019, "Custody: who has what"; AST-30 / INV-29). Mockup
 * design/ui-spec/scr-ast-custody-list.html: filter form data-ww-form="ast-custody-filter" with a "Show" select (All out now, Due
 * soon, Overdue, Mine) and Clear filter; table caption "Who has what" with columns Asset, Holder, Checked out, Due back, State;
 * states empty "Nothing is checked out", no results "Nothing matches this filter", error "The list could not be loaded".
 * Contract: GET /api/v1/custody?status=out|overdue|returned&mine=true&... answers { items, total, pageNumber, pageSize }; Out now is
 * status=out (overdue first, server order kept); Overdue is status=overdue; Mine is mine=true.
 * The spec's tab names (Out now, Overdue, Mine, History) differ from the mockup's "Show" select; the mockup is the UI source here.
 * Red until custody-list.ts exports CustodyListPage (red by compile).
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

const OVERDUE = record({ id: 'r2', assetId: 'a2', assetShortCode: 'AST-000187', assetTag: 'AST-000187', assetName: 'Thermal camera', holderUserId: 'u-sam', holderName: 'Sam Supervisor',
  checkedOutAt: '2026-10-20T14:00:00Z', dueBackAt: '2026-10-27T22:00:00Z', overdue: true, overdueFlaggedAt: '2026-10-28T06:00:00Z', daysOverdue: 5, mine: false });
const ON_TIME = record({ id: 'r1' });

function page(items: Record<string, unknown>[]): Record<string, unknown> {
  return { items, total: items.length, pageNumber: 1, pageSize: 25 };
}

describe('scr-ast-custody-list: who has what (AST-30, INV-29)', () => {
  async function open(permissions = SUPERVISOR): Promise<{ h: RouterTestingHarness; http: HttpTestingController; first: TestRequest; nav: Promise<unknown> }> {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'assets/custody', component: CustodyListPage }])] });
    const http = TestBed.inject(HttpTestingController);
    signInAs(permissions, { id: 'u-me', name: 'Sam Supervisor', email: 'sam@acme.test' });
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/assets/custody');
    const first = await request(http, '/api/v1/custody');
    return { h, http, first, nav };
  }

  it('Custody_List_GivenOpenRecords_WhenOutNow_ThenRowsInServerOrderWithOverdueMarkedInText', async () => {
    const { h, http, first, nav } = await open();
    expect(first.request.params.get('status')).toBe('out');
    first.flush(page([OVERDUE, ON_TIME]));
    await nav;
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    expect(el.querySelector('h1')?.textContent).toContain('Custody: who has what');
    expect(el.querySelector('form[data-ww-form="ast-custody-filter"]')).not.toBeNull();
    const table = Array.from(el.querySelectorAll('table')).find((t) => text(t.querySelector('caption') as HTMLElement).includes('Who has what'))!;
    expect(table).toBeTruthy();
    const heads = Array.from(table.querySelectorAll('thead th')).map((t) => (t.textContent ?? '').trim());
    expect(heads).toEqual(['Asset', 'Holder', 'Checked out', 'Due back', 'State']);
    const rows = Array.from(table.querySelectorAll('tbody tr')).map((r) => text(r as HTMLElement));
    expect(rows.length).toBe(2);
    expect(rows[0]).toContain('AST-000187 Thermal camera');
    expect(rows[0]).toContain('Sam Supervisor');
    expect(rows[0]).toContain('Overdue by 5 days'); // text, not colour alone
    expect(rows[1]).toContain('AST-000231 Torque wrench 3/4 in');
    expect(rows[1]).toContain('Tess Technician');
    expect(rows[1]).toContain('2026-10-30');
    expect(rows[1]).toContain('2026-11-06');
    expect(rows[1]).not.toContain('Overdue');
    const checkOut = link(el, /^Check out an asset$/);
    expect(checkOut?.getAttribute('href')).toBe('/assets/custody/check-out');
    expect(pending(http, '/api/v1/custody').length).toBe(0);
  });

  it('Custody_List_GivenShowFilter_WhenOverdueThenMine_ThenStatusOverdueThenMineSent', async () => {
    const { h, http, first, nav } = await open();
    first.flush(page([OVERDUE, ON_TIME]));
    await nav;
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    chooseOption(field<HTMLSelectElement>(el, /^Show/), /^Overdue/);
    await settle(h);
    const overdue = await request(http, '/api/v1/custody');
    expect(overdue.request.params.get('status')).toBe('overdue');
    overdue.flush(page([OVERDUE]));
    await settle(h);
    expect(Array.from(el.querySelectorAll('tbody tr')).length).toBe(1);

    chooseOption(field<HTMLSelectElement>(el, /^Show/), /^Mine/);
    await settle(h);
    const mine = await request(http, '/api/v1/custody');
    expect(mine.request.params.get('mine')).toBe('true');
    mine.flush(page([]));
    await settle(h);
    expect(text(el)).toContain('Nothing matches this filter'); // no results with the filter visible and clearable
    button(el, /^Clear filter$/)!.click();
    await settle(h);
    const cleared = await request(http, '/api/v1/custody');
    expect(cleared.request.params.get('status')).toBe('out');
    expect(cleared.request.params.get('mine')).toBeNull();
  });

  it('Custody_List_GivenNothingOut_WhenOpened_ThenEmptyStateWithCheckOutAction', async () => {
    const { h, first, nav } = await open();
    first.flush(page([]));
    await nav;
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    expect(text(el)).toContain('Nothing is checked out');
    expect(link(el, /^Check out an asset$/)).not.toBeNull();
  });

  it('Custody_List_GivenServerError_WhenOpened_ThenListCouldNotBeLoaded', async () => {
    const { h, first, nav } = await open();
    first.flush({ title: 'Server error', status: 500 }, { status: 500, statusText: 'Server Error' });
    await nav;
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    expect(text(el)).toContain('The list could not be loaded');
    expect(button(el, /^Try again$/)).not.toBeNull();
  });

  it('Custody_List_GivenAuditor_WhenOpened_ThenNoCheckOutAction', async () => {
    const { h, first, nav } = await open(['assets.view', 'custody.view']);
    first.flush(page([ON_TIME]));
    await nav;
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    expect(text(el)).toContain('AST-000231');
    expect(link(el, /^Check out an asset$/)).toBeNull(); // AUD: view only
  });
});
