import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { Session } from '../../core/session';
import { WO_PART_FORM_KEYS, WO_PART_ISSUE_FORM, WO_PART_RETURN_FORM, WO_PART_SUBSTITUTE_FORM } from './form-keys';
import { PARTS_NOTICE, PartLine, lineActions, overridePossible } from './models-r5a';
import { WorkOrderView } from './models';
import { WoParts } from './wo-parts';

/**
 * Run 5 R2b, the work order parts panel (r2_design.md sections 3 and 9; WOM-21, INV-15, INV-04). Covered: the line buttons are exactly the
 * server's allowedActions (labels Reserve, Unreserve, Issue, Return, Substitute, Not used); the Override reason of the Issue dialog is hidden
 * by default and shows only after a 409 insufficient_stock for a holder of inventory.override where negative stock is allowed; the hazard
 * banner "Hazardous part" with "Open safety data sheet" (or "No safety data sheet on file") shows before anything is posted; the notice is
 * the server's; the three dialog keys. Fixtures are synthetic.
 */

const SITE = { id: 's1', name: 'Northgate Plant', shortCode: 'NG1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const BASE = ['work_orders.view', 'work_orders.execute', 'inventory.view'];

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Tess Tech', email: 'tech@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions, sites: [SITE],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

const VIEW = {
  id: 'wo1', number: 'WO-2318', title: 'Replace guard bearing', status: 'in_progress', siteId: 's1', siteTimeZone: 'America/Chicago', rowVersion: 4,
  assets: [{ lineId: 'al1', assetId: 'a1', name: 'Press P-4', tag: 'P-4', shortCode: 'A-000004', safetyCritical: true }],
} as unknown as WorkOrderView;

const LINE = (o: Partial<PartLine> = {}): PartLine => ({
  id: 'l1', description: 'Hydraulic oil AW46', quantity: 2, unit: 'L', state: 'planned', reviewFlag: false, nonCatalogue: false, rowVersion: 1, partId: 'p2',
  partNumber: 'HYD-46', hazardous: false, sdsFileId: null, reservedQuantity: 0, backorderQuantity: 0, issuedQuantity: 0, returnedQuantity: 0,
  stock: { state: 'available', available: 6, short: 0, text: 'Available 6' }, allowedActions: ['reserve', 'issue', 'substitute', 'not_used'], reviewState: 'none', ...o,
});

const STOCK = [{ storeroomId: 'r1', storeroomCode: 'MAIN-ST', storeroomName: 'Main', binId: 'b1', binCode: 'A-03-2', siteId: 's1', onHand: 6, reserved: 0, available: 6, binStatus: 'active' }];
const PART = { id: 'p2', partNumber: 'HYD-46', baseUnitId: 'u-l', baseUnitCode: 'L', conversions: [] };

const tick = (ms = 0) => new Promise((r) => setTimeout(r, ms));
const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();
const path = (u: string) => u.split('?')[0];

type Mounted = { el: HTMLElement; http: HttpTestingController; detect: () => void };

async function mount(lines: PartLine[], permissions = BASE, table: Record<string, unknown> = {}, notice = PARTS_NOTICE): Promise<Mounted> {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])] });
  signInAs(permissions);
  const http = TestBed.inject(HttpTestingController);
  const f = TestBed.createComponent(WoParts);
  f.componentRef.setInput('view', VIEW);
  f.componentRef.setInput('mode', 'execute');
  const all: Record<string, unknown> = {
    '/api/v1/work-orders/wo1/part-lines': { items: lines, notice, availability: 'Not tracked' },
    '/api/v1/work-orders/wo1/part-lines/bom-suggestions': { items: [] },
    '/api/v1/parts/p2/stock': STOCK,
    '/api/v1/parts/p2': PART,
    '/api/v1/inventory/settings': { allowNegativeStock: false, pendingDraft: null },
    ...table,
  };
  const m: Mounted = { el: f.nativeElement as HTMLElement, http, detect: () => f.detectChanges() };
  await pump(m, all);
  (m as Mounted & { table: Record<string, unknown> }).table = all;
  return m;
}

async function pump(m: Mounted, table: Record<string, unknown>, rounds = 5): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    m.detect();
    for (const r of m.http.match((x) => x.method === 'GET' && path(x.urlWithParams) in table)) r.flush(table[path(r.request.urlWithParams)] as object);
    await tick();
  }
  m.detect();
}

const tableOf = (m: Mounted) => (m as Mounted & { table: Record<string, unknown> }).table;
const buttons = (root: ParentNode, name: RegExp) => [...root.querySelectorAll('button')].filter((b) => name.test(text(b))) as HTMLButtonElement[];
const issueForm = () => document.querySelector(`form[data-ww-form="${WO_PART_ISSUE_FORM}"]`) as HTMLFormElement | null;

function set(c: HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement, value: string): void {
  c.value = value;
  c.dispatchEvent(new Event('input', { bubbles: true }));
  c.dispatchEvent(new Event('change', { bubbles: true }));
}

describe('Run 5 R2b work order parts panel', () => {
  it('R5R2_WOP_GivenTheHelpers_WhenRead_ThenActionsFollowTheServerAndOverrideNeedsAllThree', () => {
    expect(lineActions(['not_used', 'issue', 'reserve', 'mark_used', 'bogus'])).toEqual(['reserve', 'issue', 'not_used']);
    expect(lineActions(null)).toEqual([]);
    expect(overridePossible('insufficient_stock', true, true)).toBe(true);
    expect(overridePossible('insufficient_stock', false, true)).toBe(false);
    expect(overridePossible('insufficient_stock', true, false)).toBe(false);
    expect(overridePossible('reserved_for_other_orders', true, true)).toBe(false);
    expect(WO_PART_FORM_KEYS).toEqual(['wo-part-issue', 'wo-part-return', 'wo-part-substitute']);
    expect([WO_PART_ISSUE_FORM, WO_PART_RETURN_FORM, WO_PART_SUBSTITUTE_FORM].every((k) => !k.startsWith('wom-'))).toBe(true);
  });

  it('R5R2_WOP_GivenLines_WhenRendered_ThenButtonsAreExactlyTheAllowedActionsAndThePillIsTheServerText', async () => {
    const m = await mount([
      LINE(),
      LINE({ id: 'l2', partNumber: 'SK-20', description: 'Bearing', state: 'issued', issuedQuantity: 2, allowedActions: ['return'], stock: { state: 'issued', text: 'Issued' } }),
      LINE({ id: 'l3', partNumber: 'FLT-118', description: 'Filter', allowedActions: [], stock: { state: 'short', short: 2, text: 'Short 2' } }),
    ], BASE, {}, 'Catalogue parts are reserved and issued from the storeroom; a part not in the catalogue is listed for the record.');
    const items = [...m.el.querySelectorAll('.ww-r5-item')];
    expect(items.length).toBe(3);
    const labels = (li: Element) => [...li.querySelectorAll('button')].map((b) => text(b));
    expect(labels(items[0])).toEqual(['Reserve', 'Issue', 'Substitute', 'Not used']);
    expect(labels(items[1])).toEqual(['Return']);
    expect(labels(items[2])).toEqual([]);
    expect(text(items[2])).toContain('Short 2');
    expect(text(items[0])).toContain('Available 6');
    expect(items[0].querySelector('button')!.getAttribute('aria-label')).toBe('Reserve: HYD-46 Hydraulic oil AW46');
    expect(text(m.el)).toContain('Catalogue parts are reserved and issued from the storeroom');
    expect(text(m.el)).not.toContain(PARTS_NOTICE);
    for (const never of ['Unreserve', 'Mark used']) expect(buttons(m.el, new RegExp(`^${never}$`)).length, never).toBe(0);
    m.http.match(() => true);
  });

  it('R5R2_WOP_GivenATextOnlyOrder_WhenRendered_ThenTheRun3NoticeAndMarkUsedStay', async () => {
    const m = await mount([LINE({ partId: null, partNumber: null, description: 'Hose 3/4 in', stock: null, allowedActions: ['mark_used', 'not_used'], reviewFlag: true })]);
    expect(text(m.el)).toContain(PARTS_NOTICE);
    expect(text(m.el)).toContain('Not tracked');
    const li = m.el.querySelector('.ww-r5-item')!;
    expect([...li.querySelectorAll('button')].map((b) => text(b))).toEqual(['Not used', 'Mark used']);
    m.http.match(() => true);
  });

  it('R5R2_WOP_GivenAHazardousLineWithAnSds_WhenIssueOpens_ThenTheBannerAndTheSdsLinkShowBeforeAnyPost', async () => {
    const m = await mount([LINE({ hazardous: true, sdsFileId: 'att-9' })]);
    buttons(m.el, /^Issue$/)[0].click();
    await pump(m, tableOf(m));
    const f = issueForm();
    expect(f, 'the wo-part-issue form').toBeTruthy();
    expect(text(f)).toContain('Hazardous part');
    const a = [...f!.querySelectorAll('a')].find((x) => text(x) === 'Open safety data sheet') as HTMLAnchorElement;
    expect(a, 'the SDS link').toBeTruthy();
    expect(a.getAttribute('href')).toBe('/api/v1/parts/p2/attachments/att-9/content');
    expect(m.http.match((r) => r.method === 'POST').length).toBe(0);
    m.http.match(() => true);
  });

  it('R5R2_WOP_GivenAHazardousLineWithoutAnSds_WhenIssueOpens_ThenNoSafetyDataSheetOnFile', async () => {
    const m = await mount([LINE({ hazardous: true, sdsFileId: null })]);
    buttons(m.el, /^Issue$/)[0].click();
    await pump(m, tableOf(m));
    expect(text(issueForm())).toContain('No safety data sheet on file');
    m.http.match(() => true);
  });

  it('R5R2_WOP_GivenAnOverrideHolderAndNegativeStockAllowed_WhenIssueIsRefusedShort_ThenTheOverrideReasonShowsOnlyAfterThe409', async () => {
    const m = await mount([LINE()], [...BASE, 'inventory.override'], { '/api/v1/inventory/settings': { allowNegativeStock: true, pendingDraft: null } });
    buttons(m.el, /^Issue$/)[0].click();
    await pump(m, tableOf(m));
    const f = issueForm()!;
    expect(f.querySelector('#pi-ov'), 'hidden by default').toBeNull();
    set(f.querySelector('#pi-bin') as HTMLSelectElement, 'b1');
    set(f.querySelector('#pi-qty') as HTMLInputElement, '9');
    m.detect();
    (f.querySelector('button[type="submit"]') as HTMLButtonElement).click();
    await tick();
    const post = m.http.expectOne((r) => r.method === 'POST' && r.url.endsWith('/part-lines/l1/issue'));
    expect(post.request.headers.has('X-Client-Operation-Id')).toBe(true);
    expect(post.request.body.override).toBeNull();
    post.flush({ status: 409, title: 'Conflict', detail: 'Not enough stock in A-03-2: 6.0000 on hand, 9.0000 asked.', code: 'insufficient_stock', binOnHand: 6 },
      { status: 409, statusText: 'Conflict' });
    await tick();
    m.detect();
    const after = issueForm()!;
    expect(text(after)).toContain('Not enough stock in A-03-2: 6.0000 on hand, 9.0000 asked. (insufficient_stock)');
    expect(text(after)).toContain('Bin on hand: 6.0000.');
    expect(after.querySelector('#pi-ov'), 'the Override reason after the 409').toBeTruthy();
    expect(buttons(after, /^Override and issue$/).length).toBe(1);
    m.http.match(() => true);
  });

  it('R5R2_WOP_GivenNoOverridePermission_WhenIssueIsRefusedShort_ThenTheOverrideReasonNeverShows', async () => {
    const m = await mount([LINE()], BASE, { '/api/v1/inventory/settings': { allowNegativeStock: true, pendingDraft: null } });
    buttons(m.el, /^Issue$/)[0].click();
    await pump(m, tableOf(m));
    const f = issueForm()!;
    set(f.querySelector('#pi-bin') as HTMLSelectElement, 'b1');
    set(f.querySelector('#pi-qty') as HTMLInputElement, '9');
    m.detect();
    (f.querySelector('button[type="submit"]') as HTMLButtonElement).click();
    await tick();
    m.http.expectOne((r) => r.method === 'POST' && r.url.endsWith('/issue'))
      .flush({ status: 409, title: 'Conflict', detail: 'Not enough stock.', code: 'insufficient_stock', binOnHand: 6 }, { status: 409, statusText: 'Conflict' });
    await tick();
    m.detect();
    expect(issueForm()!.querySelector('#pi-ov')).toBeNull();
    expect(buttons(issueForm()!, /^Override and issue$/).length).toBe(0);
    m.http.match(() => true);
  });

  it('R5R2_WOP_GivenAnIssuedLine_WhenReturnOpens_ThenReturnToStockAndScrapRadiosAndScrapNeedsAReason', async () => {
    const m = await mount([LINE({ state: 'issued', issuedQuantity: 2, allowedActions: ['return'] })]);
    buttons(m.el, /^Return$/)[0].click();
    await pump(m, tableOf(m));
    const f = document.querySelector(`form[data-ww-form="${WO_PART_RETURN_FORM}"]`) as HTMLFormElement;
    expect(f).toBeTruthy();
    const radios = [...f.querySelectorAll('label.ww-radio')].map((l) => text(l));
    expect(radios).toEqual(['Return to stock', 'Scrap']);
    const scrap = f.querySelector('#pr-scrap') as HTMLInputElement;
    scrap.checked = true;
    scrap.dispatchEvent(new Event('change', { bubbles: true }));
    m.detect();
    (f.querySelector('button[type="submit"]') as HTMLButtonElement).click();
    await tick();
    m.detect();
    expect(m.http.match((r) => r.method === 'POST').length).toBe(0);
    expect(text(f)).toContain('Give a reason for the scrap.');
    m.http.match(() => true);
  });

  it('R5R2_WOP_GivenAlternates_WhenSubstituteOpens_ThenTheUnapprovedOneSaysNeedsApproval', async () => {
    const ctx = { alternates: [
      { id: 'x1', partId: 'p7', partNumber: 'HYD-46B', direction: 'both', approved: true, approvedByName: 'G. Hebert', addedByName: null, note: null, retired: false, canApprove: false, approveBlockedReason: null },
      { id: 'x2', partId: 'p8', partNumber: 'HYD-32', direction: 'one_way', approved: false, approvedByName: null, addedByName: null, note: null, retired: false, canApprove: true, approveBlockedReason: null },
      { id: 'x3', partId: 'p9', partNumber: 'HYD-68', direction: 'one_way_reverse', approved: true, approvedByName: null, addedByName: null, note: null, retired: false, canApprove: false, approveBlockedReason: null },
    ], suitability: [], attachments: [], hazardous: false, currentSdsId: null };
    const m = await mount([LINE()], BASE, { '/api/v1/parts/p2/context': ctx });
    buttons(m.el, /^Substitute$/)[0].click();
    await pump(m, tableOf(m));
    const f = document.querySelector(`form[data-ww-form="${WO_PART_SUBSTITUTE_FORM}"]`) as HTMLFormElement;
    const opts = [...f.querySelectorAll('#ps-alt option')].map((o) => text(o));
    expect(opts).toEqual(['Choose the alternate', 'HYD-46B', 'HYD-32 - Needs approval']);
    set(f.querySelector('#ps-alt') as HTMLSelectElement, 'p8');
    m.detect();
    expect(text(f)).toContain('Needs approval');
    m.http.match(() => true);
  });
});
