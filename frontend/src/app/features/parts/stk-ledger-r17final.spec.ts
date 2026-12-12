import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { Session } from '../../core/session';
import { INVENTORY_FORMS } from './parts-models';
import { StkLedger } from './stk-ledger';

/**
 * Run 17 final review fix round, FR-2 (QA, red first; grounded at 3dc21ce2): the stock settings card of scr-stk-ledger (stk-ledger.ts draftSetting,
 * ~:338). Today `changed = method !== live || !!st.pendingDraft?.costingMethod` is true whenever the page's (possibly stale) settings showed a
 * pending method draft, so a save re-sends that method even when (a) the draft is gone on the server, or (b) the person deliberately set the
 * radio to the live method.
 * CONTRACT: the pending draft's method is sent only when a fresh server read (GET /inventory/settings at save time) confirms that draft is still
 * pending and the radio was not deliberately set to the live method; otherwise the PUT /inventory/settings body carries no costingMethod.
 * (c) is the control: a genuinely pending FIFO draft and an untouched radio keep today's behaviour (costingMethod 'fifo', OR60).
 * Harness: as stk-ledger-r17.spec.ts (TestBed, HttpTestingController answering every GET from a table, an administrator on all sites); the save
 * helper keeps answering GETs until the PUT appears, so a fresh read at save time is served from the table as it is then. Synthetic data only.
 */

const SITE = { id: 's1', name: 'Northgate Plant', shortCode: 'NG1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const PERMS = ['inventory.view', 'inventory.adjust', 'inventory.administer', 'work_orders.view_costs'];
const SETTINGS = '/api/v1/inventory/settings';
const CUTOVERS = '/api/v1/inventory/costing/cutovers';

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Avery Admin', email: 'admin@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions, allSitesPermissions: permissions, sites: [SITE],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

const path = (r: { url: string }) => r.url.split('?')[0];
const tick = () => new Promise((r) => setTimeout(r, 0));

type World = { table: Record<string, unknown>; reads: Record<string, number> };

function world(settings: unknown): World {
  return {
    table: { '/api/v1/inventory/transactions': { items: [] }, '/api/v1/inventory/locations': { items: [] }, [SETTINGS]: settings, [CUTOVERS]: [] },
    reads: {},
  };
}

function answerGets(http: HttpTestingController, w: World): void {
  for (const r of http.match((x) => x.method === 'GET' && path(x) in w.table)) {
    const p = path(r.request);
    w.reads[p] = (w.reads[p] ?? 0) + 1;
    r.flush(w.table[p] as object);
  }
}

async function settle(h: { detectChanges(): void }, http: HttpTestingController, w: World): Promise<void> {
  for (let i = 0; i < 10; i++) {
    await tick();
    h.detectChanges();
    answerGets(http, w);
  }
}

async function openLedger(w: World) {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])] });
  const http = TestBed.inject(HttpTestingController);
  signInAs(PERMS);
  const fixture = TestBed.createComponent(StkLedger);
  fixture.detectChanges();
  await settle(fixture, http, w);
  const el = fixture.nativeElement as HTMLElement;
  return { fixture, http, el, w };
}

type Opened = Awaited<ReturnType<typeof openLedger>>;

const form = (el: HTMLElement) => el.querySelector(`form[data-ww-form="${INVENTORY_FORMS.settings}"]`) as HTMLFormElement;

function check(el: HTMLInputElement, checked: boolean): void {
  el.checked = checked;
  el.dispatchEvent(new Event('change', { bubbles: true }));
}

/** Types the reason, submits, answers GETs (a fresh settings read included) until the PUT appears; the PUT body. */
async function save(o: Opened, reason: string): Promise<Record<string, unknown>> {
  const f = form(o.el);
  const area = f.querySelector('#stk-set-reason') as HTMLTextAreaElement;
  area.value = reason;
  area.dispatchEvent(new Event('input', { bubbles: true }));
  o.fixture.detectChanges();
  f.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
  for (let i = 0; i < 10; i++) {
    await tick();
    const put = o.http.match((r) => r.method === 'PUT' && path(r) === SETTINGS);
    if (put.length) {
      expect(put.length, 'one settings draft PUT').toBe(1);
      const body = put[0].request.body as Record<string, unknown>;
      o.http.match(() => true);
      return body;
    }
    o.fixture.detectChanges();
    answerGets(o.http, o.w);
  }
  throw new Error(`no settings PUT was sent (settingsError: ${(o.fixture.componentInstance as StkLedger).settingsError()})`);
}

const noMethod = (body: Record<string, unknown>) => !('costingMethod' in body) || body['costingMethod'] === null || body['costingMethod'] === undefined;

const LIVE_AVERAGE_NO_DRAFT = { allowNegativeStock: false, costingMethod: 'average', costingSince: null, pendingDraft: null };
const PENDING_FIFO = {
  allowNegativeStock: false, costingMethod: 'average', costingSince: null,
  pendingDraft: { draftId: 'd-fifo', allowNegativeStock: false, draftedBy: 'u-other', draftedByName: 'Blake Other', draftedAt: '2026-12-01T15:00:00Z', status: 'draft', costingMethod: 'fifo' },
};

describe('Run 17 final review FR-2: saving settings re-sends a pending costing method only when it is really still pending', () => {
  // Expected red (3dc21ce2): no fresh read; changed = !!stale pendingDraft.costingMethod = true, so the body carries costingMethod 'fifo' and drafts a
  // FIFO cut-over that nobody asked for (the FIFO draft was withdrawn or replaced on the server after the page loaded).
  it('FR2a_GivenPendingFifoDraftGoneOnServer_WhenNegativeStockSaved_ThenNoCostingMethodSent', async () => {
    const o = await openLedger(world(PENDING_FIFO));
    expect(o.el.querySelector('#stk-costing-pending'), 'precondition: the page shows the (soon stale) pending FIFO draft').toBeTruthy();
    o.w.table[SETTINGS] = LIVE_AVERAGE_NO_DRAFT; // another administrator's action: the draft is gone
    check(form(o.el).querySelector('#stk-allow') as HTMLInputElement, true);
    const body = await save(o, 'Breakdown cover for the night shift (QA)');
    expect(body['allowNegativeStock']).toBe(true);
    expect(noMethod(body), `a draft that a fresh read shows is gone is not re-sent; body ${JSON.stringify(body)}`).toBe(true);
  });

  // Expected red (3dc21ce2): changed = ('average' !== 'average') || !!pendingDraft.costingMethod = true, so the body carries costingMethod 'average'.
  it('FR2b_GivenPendingFifoDraft_WhenPersonSetsRadioToLiveMethod_ThenNoCostingMethodSent', async () => {
    const o = await openLedger(world(PENDING_FIFO));
    check(form(o.el).querySelector('#stk-costing-average') as HTMLInputElement, true); // deliberately the method in force
    o.fixture.detectChanges();
    check(form(o.el).querySelector('#stk-allow') as HTMLInputElement, true);
    const body = await save(o, 'Keep average costing; negative stock on (QA)');
    expect(body['allowNegativeStock']).toBe(true);
    expect(noMethod(body), `the live method chosen deliberately is not sent; body ${JSON.stringify(body)}`).toBe(true);
  });

  // Control (green at 3dc21ce2 and after): the FIFO draft is still pending on a fresh read and the radio is untouched: the pending method is carried (OR60).
  it('FR2c_Control_GivenPendingFifoDraftStillPending_WhenNegativeStockSaved_ThenCostingMethodFifo', async () => {
    const o = await openLedger(world(PENDING_FIFO));
    check(form(o.el).querySelector('#stk-allow') as HTMLInputElement, true);
    const body = await save(o, 'Negative stock with the FIFO draft kept (QA)');
    expect(body['allowNegativeStock']).toBe(true);
    expect(body['costingMethod'], `body ${JSON.stringify(body)}`).toBe('fifo');
  });
});
