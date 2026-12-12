import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { Session } from '../../core/session';
import { INVENTORY_FORMS } from './parts-models';
import { StkLedger } from './stk-ledger';

/**
 * Run 17 R2, FX17-19 (QA, red first): the stock settings card of scr-stk-ledger (stk-ledger.ts, trunk 2fcf0ee9).
 * OR60 (draftSetting, ~:315-322): `changed` compares the radio with the method IN FORCE, so when a FIFO method draft is pending and the person
 * re-drafts only the negative-stock flag, the body omits costingMethod and the new draft replaces the pending FIFO draft (the method draft is
 * lost). CONTRACT: when the pending draft names a costing method and the person did not choose another one, the PUT /inventory/settings body
 * carries costingMethod = the pending draft's method. (Fork left to the Developer and not pinned here: whether the radio starts on the pending
 * method or on the method in force; both satisfy this contract.)
 * OR65 (loadSettings, ~:269-282): one try covers GET /inventory/settings and GET /inventory/costing/cutovers, so a failed history read sets
 * settingsLoadError (never shown, because settings() is already set) and the history shows "never been changed" (an untrue empty state).
 * CONTRACT: the settings card still shows the settings and the form; the history section shows an error state with a retry (role="alert"
 * with a button, e.g. ww-state for a 503) and NOT the empty text; settingsLoadError stays null; retry reads the history again and shows it.
 * Harness: as stk-ledger-or51.spec.ts (TestBed.createComponent, HttpTestingController, an administrator on all sites). Synthetic data only.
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

type World = { table: Record<string, unknown>; failing: Set<string>; reads: Record<string, number> };

function world(settings: unknown, cutovers: unknown = []): World {
  return {
    table: {
      '/api/v1/inventory/transactions': { items: [] },
      '/api/v1/inventory/locations': { items: [] },
      [SETTINGS]: settings,
      [CUTOVERS]: cutovers,
    },
    failing: new Set<string>(),
    reads: {},
  };
}

async function settle(h: { detectChanges(): void }, http: HttpTestingController, w: World): Promise<void> {
  for (let i = 0; i < 10; i++) {
    await tick();
    h.detectChanges();
    for (const r of http.match((x) => x.method === 'GET' && path(x) in w.table)) {
      const p = path(r.request);
      w.reads[p] = (w.reads[p] ?? 0) + 1;
      if (w.failing.has(p)) r.flush({ title: 'Service unavailable' }, { status: 503, statusText: 'Service Unavailable' });
      else r.flush(w.table[p] as object);
    }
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

function settingsForm(el: HTMLElement): HTMLFormElement | null {
  return el.querySelector(`form[data-ww-form="${INVENTORY_FORMS.settings}"]`) as HTMLFormElement | null;
}

function check(el: HTMLInputElement, checked: boolean): void {
  el.checked = checked;
  el.dispatchEvent(new Event('change', { bubbles: true }));
}

async function draft(o: Awaited<ReturnType<typeof openLedger>>, reason: string): Promise<Record<string, unknown>> {
  const form = settingsForm(o.el)!;
  const area = form.querySelector('#stk-set-reason') as HTMLTextAreaElement;
  area.value = reason;
  area.dispatchEvent(new Event('input', { bubbles: true }));
  o.fixture.detectChanges();
  form.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
  // Run 17 final review (FR-2, disclosed harness edit): the save first re-reads the settings (a fresh read), so the GETs are answered before the PUT is checked
  await settle(o.fixture, o.http, o.w);
  const put = o.http.match((r) => r.method === 'PUT' && path(r) === SETTINGS);
  expect(put.length, 'one settings draft PUT').toBe(1);
  const body = put[0].request.body as Record<string, unknown>;
  o.http.match(() => true);
  return body;
}

const PENDING_FIFO = {
  allowNegativeStock: false, costingMethod: 'average', costingSince: null,
  pendingDraft: { draftId: 'd-fifo', allowNegativeStock: false, draftedBy: 'u-other', draftedByName: 'Blake Other', draftedAt: '2026-12-01T15:00:00Z', status: 'draft', costingMethod: 'fifo' },
};

const historySection = (el: HTMLElement) => el.querySelector('section[aria-labelledby="stk-costing-history-h"]') as HTMLElement | null;

describe('Run 17 FX17-19 OR60: re-drafting the negative-stock flag keeps the pending method draft', () => {
  // Expected red (2fcf0ee9): changed = (radio 'average' !== method in force 'average') = false, so costingMethod is omitted and the FIFO draft is lost.
  it('OR60_GivenPendingFifoDraft_WhenOnlyNegativeStockRedrafted_ThenBodyKeepsCostingMethodFifo', async () => {
    const o = await openLedger(world(PENDING_FIFO));
    expect(o.el.querySelector('#stk-costing-pending'), 'precondition: the pending FIFO method draft is shown').toBeTruthy();
    check(settingsForm(o.el)!.querySelector('#stk-allow') as HTMLInputElement, true);
    const body = await draft(o, 'Breakdown cover for the night shift (QA)');
    expect(body['allowNegativeStock']).toBe(true);
    expect(body['reason']).toBe('Breakdown cover for the night shift (QA)');
    expect(body['costingMethod'], `the pending draft's method is carried into the new draft; body ${JSON.stringify(body)}`).toBe('fifo');
  });

  // Control (green at 2fcf0ee9 and after): a pending draft with no method change keeps the OR51 rule: an unchanged method is not sent.
  it('OR60_Control_GivenPendingDraftWithoutMethod_WhenNegativeStockRedrafted_ThenCostingMethodOmitted', async () => {
    const o = await openLedger(world({ ...PENDING_FIFO, pendingDraft: { ...PENDING_FIFO.pendingDraft, costingMethod: null } }));
    check(settingsForm(o.el)!.querySelector('#stk-allow') as HTMLInputElement, true);
    const body = await draft(o, 'Negative stock only (QA)');
    expect(body['allowNegativeStock']).toBe(true);
    expect(!('costingMethod' in body) || body['costingMethod'] === null || body['costingMethod'] === undefined, `body ${JSON.stringify(body)}`).toBe(true);
  });
});

describe('Run 17 FX17-19 OR65: a failed costing history read does not blank or mislabel the settings card', () => {
  // Expected red (2fcf0ee9): the history shows the "never been changed" empty text, no error state, and settingsLoadError is set.
  it('OR65_GivenCutoversReadFails_WhenPageLoads_ThenSettingsShownAndHistoryErrorWithRetry', async () => {
    const w = world({ allowNegativeStock: true, costingMethod: 'fifo', costingSince: '2026-11-01T06:00:00Z', pendingDraft: null });
    w.failing.add(CUTOVERS);
    const o = await openLedger(w);

    expect(settingsForm(o.el), 'the settings form still renders').toBeTruthy();
    expect(o.el.querySelector('#stk-costing-current'), 'the method in force is still shown').toBeTruthy();
    expect((o.fixture.componentInstance as StkLedger).settingsLoadError(), 'a history failure is not a settings failure').toBeNull();
    const section = historySection(o.el);
    expect(section, 'the costing history section renders').toBeTruthy();
    expect(section!.querySelector('#stk-costing-history-empty'), 'an unread history is not shown as "never changed"').toBeNull();
    const alert = section!.querySelector('[role="alert"]');
    expect(alert, 'the history section shows an error state').toBeTruthy();
    const retry = alert!.querySelector('button') as HTMLButtonElement | null;
    expect(retry, 'the error state offers a retry').toBeTruthy();

    // retry: the history is read again and shown
    w.failing.delete(CUTOVERS);
    w.table[CUTOVERS] = [{ id: 'c1', method: 'fifo', previousMethod: 'average', effectiveAt: '2026-11-01T06:00:00Z', approvedBy: 'u-b', approvedByName: 'Blake Other', draftId: 'd1', reason: 'Finance asked for FIFO (QA)' }];
    const before = w.reads[CUTOVERS] ?? 0;
    retry!.click();
    await settle(o.fixture, o.http, w);
    expect(w.reads[CUTOVERS] ?? 0, 'retry reads the history again').toBeGreaterThan(before);
    const table = o.el.querySelector('#stk-costing-history');
    expect(table, 'the history table renders after the retry').toBeTruthy();
    expect(table!.textContent).toContain('Finance asked for FIFO (QA)');
    expect(historySection(o.el)!.querySelector('[role="alert"]'), 'the error state is gone after a good read').toBeNull();
  });

  // Control (green at 2fcf0ee9): the settings read itself failing shows the card-level error state with a retry (unchanged behaviour).
  it('OR65_Control_GivenSettingsReadFails_WhenPageLoads_ThenCardErrorState', async () => {
    const w = world({ allowNegativeStock: false, costingMethod: 'average', costingSince: null, pendingDraft: null });
    w.failing.add(SETTINGS);
    const o = await openLedger(w);
    expect(settingsForm(o.el)).toBeNull();
    expect((o.fixture.componentInstance as StkLedger).settingsLoadError(), 'the settings failure is recorded').not.toBeNull();
    const card = o.el.querySelector('section.stk-settings') as HTMLElement;
    expect(card.querySelector('[role="alert"] button'), 'the card shows an error state with a retry').toBeTruthy();
  });
});
