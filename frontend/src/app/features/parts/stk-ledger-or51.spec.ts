import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { Session } from '../../core/session';
import { INVENTORY_FORMS } from './parts-models';
import { StkLedger } from './stk-ledger';

/**
 * Run 16 Gate 4 final review OR51 (QA, red first; Important): stk-ledger.ts draftSetting (line ~319 at cc82047a) builds the settings draft as
 * { allowNegativeStock, costingMethod: this.method(), reason } on EVERY draft, so a page loaded while the organization was on average and left
 * open after another administrator moved it to FIFO drafts a FIFO-to-average cut-over when the person only meant to change negative stock.
 * CONTRACT: the PUT /inventory/settings body carries costingMethod only when the person changed the method on this page (the radio differs from
 * the method the page loaded); an unchanged method is omitted (QA accepts the key absent OR null: the server reads null as "keep", R16 G1).
 * Harness: TestBed.createComponent(StkLedger) as in stk-pack-r9fix.spec.ts; the administrator holds inventory.administer on all sites
 * (allSitesPermissions, K248) as in parts-r16.spec.ts. Synthetic data only.
 */

const SITE = { id: 's1', name: 'Northgate Plant', shortCode: 'NG1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const PERMS = ['inventory.view', 'inventory.adjust', 'inventory.administer', 'work_orders.view_costs'];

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

/** The page as loaded: the organization was on average when this page was opened (it may have moved to FIFO since; the page is stale). */
const TABLE: Record<string, unknown> = {
  '/api/v1/inventory/transactions': { items: [] },
  '/api/v1/inventory/locations': { items: [] },
  '/api/v1/inventory/settings': { allowNegativeStock: false, costingMethod: 'average', costingSince: null, pendingDraft: null },
  '/api/v1/inventory/costing/cutovers': [],
};

async function settle(h: { detectChanges(): void }, http: HttpTestingController): Promise<void> {
  for (let i = 0; i < 10; i++) {
    await tick();
    h.detectChanges();
    for (const r of http.match((x) => x.method === 'GET' && path(x) in TABLE)) r.flush(TABLE[path(r.request)] as object);
  }
}

async function openLedger() {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])] });
  const http = TestBed.inject(HttpTestingController);
  signInAs(PERMS);
  const fixture = TestBed.createComponent(StkLedger);
  fixture.detectChanges();
  await settle(fixture, http);
  const form = (fixture.nativeElement as HTMLElement).querySelector(`form[data-ww-form="${INVENTORY_FORMS.settings}"]`) as HTMLFormElement | null;
  expect(form, 'the stock settings form renders for an administrator on all sites').toBeTruthy();
  return { fixture, http, form: form! };
}

function check(el: HTMLInputElement, checked: boolean): void {
  el.checked = checked;
  el.dispatchEvent(new Event('change', { bubbles: true }));
}

async function draft(o: Awaited<ReturnType<typeof openLedger>>, reason: string): Promise<Record<string, unknown>> {
  const area = o.form.querySelector('#stk-set-reason') as HTMLTextAreaElement;
  area.value = reason;
  area.dispatchEvent(new Event('input', { bubbles: true }));
  o.fixture.detectChanges();
  o.form.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
  // Run 17 final review (FR-2, disclosed harness edit): the save first re-reads the settings (a fresh read), so the GETs are answered before the PUT is checked
  await settle(o.fixture, o.http);
  const put = o.http.match((r) => r.method === 'PUT' && path(r) === '/api/v1/inventory/settings');
  expect(put.length, 'one settings draft PUT').toBe(1);
  const body = put[0].request.body as Record<string, unknown>;
  o.http.match(() => true);
  return body;
}

const omitted = (body: Record<string, unknown>) => !('costingMethod' in body) || body['costingMethod'] === null || body['costingMethod'] === undefined;

describe('Run 16 OR51: the settings draft sends the costing method only when the person changed it', () => {
  // Expected red (cc82047a): the body carries costingMethod 'average' (this.method() on every draft).
  it('OR51_GivenOnlyNegativeStockChanged_WhenDrafted_ThenCostingMethodIsOmitted', async () => {
    const o = await openLedger();
    check(o.form.querySelector('#stk-allow') as HTMLInputElement, true);
    const body = await draft(o, 'Breakdown cover for the night shift (QA)');
    expect(body['allowNegativeStock']).toBe(true);
    expect(body['reason']).toBe('Breakdown cover for the night shift (QA)');
    expect(omitted(body), `an unchanged method is not sent (a stale page must not draft a cut-over); body ${JSON.stringify(body)}`).toBe(true);
  });

  // Expected red (cc82047a): the method was moved to FIFO and back to average (the loaded method), yet 'average' is sent.
  it('OR51_GivenMethodChangedAndChangedBack_WhenDrafted_ThenCostingMethodIsOmitted', async () => {
    const o = await openLedger();
    check(o.form.querySelector('#stk-costing-fifo') as HTMLInputElement, true);
    check(o.form.querySelector('#stk-costing-average') as HTMLInputElement, true);
    check(o.form.querySelector('#stk-allow') as HTMLInputElement, true);
    const body = await draft(o, 'Negative stock only (QA)');
    expect(body['allowNegativeStock']).toBe(true);
    expect(omitted(body), `the method equals the loaded method, so it is not sent; body ${JSON.stringify(body)}`).toBe(true);
  });

  // Control (green at cc82047a): a method the person changed is sent.
  it('OR51_Control_GivenFifoChosen_WhenDrafted_ThenCostingMethodFifoIsSent', async () => {
    const o = await openLedger();
    check(o.form.querySelector('#stk-costing-fifo') as HTMLInputElement, true);
    const body = await draft(o, 'Finance asked for FIFO (QA)');
    expect(body).toEqual(expect.objectContaining({ allowNegativeStock: false, costingMethod: 'fifo', reason: 'Finance asked for FIFO (QA)' }));
  });
});
