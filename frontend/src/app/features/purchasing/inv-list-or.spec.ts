import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Route, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Component } from '@angular/core';
import { Session } from '../../core/session';
import { routes as appRoutes } from '../../app.routes';
import { pur } from './pur-strings';

/**
 * Run 16 review fix round, OR11 (orchestrator review R2 at 00ea88c7; inv-list.ts:93 at a8e11da8): InvList.load() sets the page from whichever
 * response arrives LAST, so an earlier filter's slow answer overwrites a later one (the table shows rows for filters no longer on screen).
 * Fix asked: a request counter (only the latest load may set the page or the error). Red first; synthetic fixtures.
 * CONTRACT: after two "Apply filters" in a row, the table (#inv-list-table) shows the rows of the LAST request whatever the arrival order; a
 * late failure of an earlier request shows no error over the later result.
 * OR12 (page committed only after a successful load) has no separate observable defect on today's screen: while a load fails the error state
 * replaces the table and its Previous/Next buttons, and the only other reader of the stored page is the error state's retry, which re-asks for
 * the page the person chose. The stale-page case it guards (a late page-2 answer after "Apply filters" went back to page 1) is the OR11 case
 * below (no test of its own).
 */

const SITE = { id: 's1', name: 'Northgate Plant', shortCode: 'NG1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const ALL = ['purchasing.view', 'purchasing.order', 'purchasing.approve', 'inventory.view'];

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Avery Admin', email: 'admin@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions, allSitesPermissions: permissions, sites: [SITE],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

const LIST = '/api/v1/purchasing/invoices';
const path = (r: { url: string }) => r.url.split('?')[0];
const tick = (ms = 0) => new Promise((r) => setTimeout(r, ms));
const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();

const row = (number: string, state: string) => ({
  id: 'i-' + number, purchaseOrderId: 'po1', purchaseOrderNumber: 'PO-1011', vendorId: 'v1', vendorName: 'Northside Bearings', siteId: 's1', invoiceNumber: number,
  invoiceDate: '2026-11-20', dueDate: null, taxTotalUsd: 0, totalUsd: 10, state, hasDocument: false, recordedAt: '2026-11-21T14:00:00Z',
});
const page = (...items: ReturnType<typeof row>[]) => ({ items, page: 1, pageSize: 50, total: items.length });

@Component({ template: '' })
class Blank {}

function purchasingParent(list: Routes = appRoutes): Route | undefined {
  for (const r of list) {
    if (r.path === 'purchasing' && r.loadChildren) return r;
    const inner = r.children ? purchasingParent(r.children) : undefined;
    if (inner) return inner;
  }
  return undefined;
}

type Opened = { el: HTMLElement; h: RouterTestingHarness; http: HttpTestingController };

async function render(o: Opened, rounds = 4): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    await tick();
    o.h.detectChanges();
  }
  o.el = o.h.routeNativeElement as HTMLElement;
}

/** Opens the list and answers the vendor lookup and the first list read (no filter) with <paramref name="first"/>. */
async function open(first: object): Promise<Opened> {
  const parent = purchasingParent();
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
      ...(parent ? [{ path: 'purchasing', loadChildren: parent.loadChildren } as Route] : []),
      { path: '**', component: Blank },
    ])],
  });
  const http = TestBed.inject(HttpTestingController);
  signInAs(ALL);
  const h = await RouterTestingHarness.create();
  const o: Opened = { el: document.body, h, http };
  const nav = h.navigateByUrl('/purchasing/invoices');
  let listed = false;
  for (let i = 0; i < 20 && !listed; i++) {
    for (const r of http.match((x) => x.method === 'GET' && path(x) === '/api/v1/purchasing/vendors')) r.flush([{ id: 'v1', name: 'Northside Bearings', status: 'active' }]);
    for (const r of http.match((x) => x.method === 'GET' && path(x) === LIST)) { r.flush(first); listed = true; }
    await tick();
  }
  await nav;
  await render(o);
  return o;
}

/** The pending list reads, in the order they were sent. */
async function pendingLists(o: Opened, n: number): Promise<TestRequest[]> {
  const got: TestRequest[] = [];
  for (let i = 0; i < 30 && got.length < n; i++) {
    got.push(...o.http.match((x) => x.method === 'GET' && path(x) === LIST));
    await tick();
    o.h.detectChanges();
  }
  return got;
}

function setState(o: Opened, value: string): void {
  const s = o.el.querySelector('#il-state') as HTMLSelectElement;
  s.value = value;
  s.dispatchEvent(new Event('change', { bubbles: true }));
}

function apply(o: Opened): void {
  const b = [...o.el.querySelectorAll('button')].find((x) => text(x) === pur.common.apply) as HTMLButtonElement | undefined;
  if (b) b.click();
  else (o.el.querySelector('form') as HTMLFormElement).dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
}

const shown = (o: Opened) => [...o.el.querySelectorAll('#inv-list-table tbody tr')].map((r) => text(r.querySelector('td')));

describe('Run 16 review fix OR11: the invoice list keeps the latest answer', () => {
  afterEach(() => { try { TestBed.inject(HttpTestingController).match(() => true); } catch { /* not configured */ } });

  // Expected red (a8e11da8): the earlier (voided) answer flushed last sets the page: the table shows NS-OLD-VOID, not NS-NEW-REC.
  it('OR11_GivenTwoAppliesAnsweredOutOfOrder_WhenTheEarlierAnswerArrivesLast_ThenTheTableKeepsTheLaterFilter', async () => {
    const o = await open(page(row('NS-START', 'recorded')));
    expect(shown(o)).toEqual(['NS-START']); // premise

    setState(o, 'voided');
    apply(o);
    const [first] = await pendingLists(o, 1);
    expect(first?.request.urlWithParams ?? '', 'the first apply asks for voided').toContain('state=voided');
    setState(o, 'recorded');
    apply(o);
    const [second] = await pendingLists(o, 1);
    expect(second?.request.urlWithParams ?? '', 'the second apply asks for recorded').toContain('state=recorded');

    second.flush(page(row('NS-NEW-REC', 'recorded')));
    await render(o);
    first.flush(page(row('NS-OLD-VOID', 'voided')));
    await render(o);

    expect(shown(o), 'the rows of the last applied filter (state recorded) stay').toEqual(['NS-NEW-REC']);
  });

  // Expected red (a8e11da8): the earlier request's late 500 sets loadError and the error state replaces the later, good result.
  it('OR11_GivenAnEarlierApplyFailsLate_WhenTheLaterAnswerIsShown_ThenNoErrorReplacesIt', async () => {
    const o = await open(page(row('NS-START', 'recorded')));
    setState(o, 'voided');
    apply(o);
    const [first] = await pendingLists(o, 1);
    setState(o, 'recorded');
    apply(o);
    const [second] = await pendingLists(o, 1);
    expect(first && second, 'two list reads were sent').toBeTruthy();

    second.flush(page(row('NS-NEW-REC', 'recorded')));
    await render(o);
    first.flush({ status: 503, title: 'Service unavailable', detail: 'Try again (synthetic).' }, { status: 503, statusText: 'Service Unavailable' });
    await render(o);

    expect(shown(o), 'the later result stays').toEqual(['NS-NEW-REC']);
    expect(o.el.querySelector('ww-state [role="alert"], ww-state .ww-banner'), 'no error over the later result').toBeNull();
  });
});
