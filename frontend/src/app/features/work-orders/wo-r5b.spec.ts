import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { WorkOrderDetailPage } from './wo-detail';

/**
 * Run 4 R5b (QA, red first): route orders on scr-wom-detail (PMS-24; Functional Spec Inspections 6.3, 10.1; forks K82, K87; brief qa_r5b
 * file 2). On a route order each stop line (work_order_asset) offers "Skip stop" (dialog data-ww-form="wo-stop-skip", reason required,
 * POST /api/v1/work-orders/{id}/assets/{lineId}/skip { reason }, work_orders.execute); a skipped line (outcome not_applicable) shows its
 * reason; the header shows "n stops skipped". Existing accessible names stay; no new button starting with Start / Close / Approve /
 * Complete / Cancel (builder rule 4). The page is rendered whole; only the order and its history are answered (the r2b pattern).
 * Contract gaps (one line each):
 * - WorkOrderAssetLine has no SkipReason yet (K82 adds work_order_asset.skip_reason): the fixture carries skipReason (camelCase).
 * - WorkOrderView names no route marker: the fixture carries pmScheduleKind 'route' (QA proposal) besides pmScheduleId / generated; a builder
 *   may derive "route order" another way, but a manual single-asset order must not offer Skip stop.
 * - the "n stops skipped" count is derived on the client from the lines (outcome not_applicable with a skipReason) unless the view adds it.
 * Mockup-vs-contract: the scr-wom-detail mockup draws no stop skip; spec 10.1 puts "Skip stop (reason)" on scr-wom-execute; the brief puts it
 * on the WO detail: asserted on the detail (the execute page is not in this file).
 */

const SITE = { id: 's1', name: 'Northgate Plant', shortCode: 'NG1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const PERMS = ['work_orders.view', 'work_orders.execute', 'work_orders.edit', 'scheduling.view'];

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Avery Admin', email: 'admin@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions, sites: [SITE],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();
const nameOf = (b: Element) => b.getAttribute('aria-label') || text(b);
const tick = () => new Promise((r) => setTimeout(r, 0));

const LINE = (o: Record<string, unknown> = {}) => ({
  lineId: 'l1', assetId: 'a1', name: 'Pump skid 1', tag: 'AST-000100', shortCode: 'AST-000100', safetyCritical: false, outcome: null, failureOccurredAt: null,
  failureTimeUnknown: false, notes: null, rowVersion: 1, skipReason: null, ...o,
});

/** A synthetic route order (WorkOrderView, camelCase) with three stop lines. */
function VIEW(o: Record<string, unknown> = {}) {
  return {
    id: 'w1', number: 'WO-000480', title: 'Line 1 morning round', description: null, status: 'in_progress', statusLabel: 'In progress', priorStatus: null,
    typeId: 't-pm', typeLabel: 'Routine PM', closeoutLevel: 'routine', priorityId: 'p-routine', priorityLabel: 'Routine', siteId: 's1', siteName: 'Northgate Plant',
    siteTimeZone: 'America/Chicago', locationId: 'l1', locationName: 'Line 1', locationPath: 'Northgate Plant / Line 1',
    assets: [
      LINE(),
      LINE({ lineId: 'l2', assetId: 'a2', name: 'Transfer pump 2', tag: 'AST-000142', shortCode: 'AST-000142' }),
      LINE({ lineId: 'l3', assetId: 'a3', name: 'Compressor C-2', tag: 'AST-000220', shortCode: 'AST-000220' }),
    ],
    safetyFlag: false, safetyFlagOverridden: false, safetyFlagOverrideReason: null, plannedWork: true, source: 'pm', requestId: null, pmScheduleId: 'pm9',
    generated: true, imported: false, kpiExcluded: false, dueDate: '2026-11-06', scheduledStart: null, scheduledEnd: null, estimatedHours: 0.5, contactUserId: null,
    contactUserName: null, requesterUserId: null, qrCode: 'WO-000480', createdAt: '2026-11-05T12:00:00Z', createdBy: 'u-system', createdByName: 'PM generator',
    rowVersion: 3, allowedTransitions: [], clock: null, customFields: [], assignees: [], approval: null,
    pmScheduleNumber: 'PM-000050', pmScheduleName: 'Line 1 morning round', pmCycleDueDate: '2026-11-06', pmScheduleKind: 'route', ...o,
  };
}

const MANUAL = () => VIEW({
  title: 'Replace seal', source: 'manual', pmScheduleId: null, generated: false, pmScheduleNumber: null, pmScheduleName: null, pmCycleDueDate: null,
  pmScheduleKind: null, assets: [LINE()],
});

let http: HttpTestingController;
let harness: RouterTestingHarness;

async function openOrder(view: object, permissions = PERMS): Promise<HTMLElement> {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'work-orders/:id', component: WorkOrderDetailPage }])] });
  http = TestBed.inject(HttpTestingController);
  signInAs(permissions);
  harness = await RouterTestingHarness.create();
  await harness.navigateByUrl('/work-orders/w1');
  await answer(view);
  return harness.routeNativeElement as HTMLElement;
}

async function answer(view: object, rounds = 10): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    await tick();
    harness.detectChanges();
    for (const req of http.match((r) => r.method === 'GET' && (r.url === '/api/v1/work-orders/w1' || r.url === '/api/v1/work-orders/w1/history'))) {
      req.flush(req.request.url.endsWith('/history') ? [] : view);
    }
  }
}

async function settle(): Promise<void> {
  for (let i = 0; i < 6; i++) {
    await tick();
    harness.detectChanges();
  }
}

const skipButtons = (el: ParentNode) => [...el.querySelectorAll('button')].filter((b) => /^Skip stop\b/.test(nameOf(b))) as HTMLButtonElement[];
const skipFor = (el: ParentNode, tag: string) =>
  skipButtons(el).find((b) => nameOf(b).includes(tag) || text(b.closest('tr, li, .ww-card')).includes(tag));
const skipForm = () => document.querySelector('form[data-ww-form="wo-stop-skip"]') as HTMLFormElement | null;
const skipPosts = (lineId: string) => http.match((r) => r.method === 'POST' && r.url === `/api/v1/work-orders/w1/assets/${lineId}/skip`);
const rowOf = (el: ParentNode, tag: string) =>
  ([...el.querySelectorAll('tbody tr, li')].filter((r) => text(r).includes(tag)).sort((a, b) => text(a).length - text(b).length)[0] as HTMLElement | undefined);

function submitSkip(f: HTMLFormElement): void {
  const scope = f.closest('[role="dialog"], dialog') ?? f;
  const b = [...scope.querySelectorAll('button')].filter((x) => /^(Skip stop|Skip|Save|Confirm)$/.test(text(x))).pop()
    ?? (f.querySelector('button[type="submit"]') as HTMLButtonElement);
  b.click();
}

function reasonField(f: HTMLFormElement): HTMLTextAreaElement | HTMLInputElement | HTMLSelectElement {
  for (const l of [...f.querySelectorAll('label')]) {
    if (!/^Reason/.test(text(l))) continue;
    const id = l.getAttribute('for');
    const c = id ? f.querySelector(`[id="${id}"]`) : l.querySelector('textarea, input, select');
    if (c) return c as HTMLTextAreaElement;
  }
  throw new Error('no Reason field in wo-stop-skip');
}

describe('scr-wom-detail route stops (Run 4 R5b, PMS-24)', () => {
  it('PMS24_WO_GivenARouteOrder_WhenOpened_ThenEachStopLineOffersSkipStop', async () => {
    const el = await openOrder(VIEW());
    expect(text(el.querySelector('h1'))).toContain('WO-000480');
    for (const tag of ['AST-000100', 'AST-000142', 'AST-000220']) expect(skipFor(el, tag), `Skip stop on ${tag}`).toBeTruthy();
  });

  it('PMS24_WO_GivenSkipStop_WhenSubmittedWithoutAReason_ThenRefusedAndNothingPosted', async () => {
    const el = await openOrder(VIEW());
    skipFor(el, 'AST-000142')!.click();
    await settle();
    const f = skipForm();
    expect(f, 'the wo-stop-skip dialog').toBeTruthy();
    submitSkip(f!);
    await settle();
    expect(skipPosts('l2').length, 'no skip without a reason').toBe(0);
    const msg = [...document.querySelectorAll('.ww-error, [role="alert"]')].map((e) => text(e)).join(' ');
    expect(msg).toMatch(/reason/i);
  });

  it('PMS24_WO_GivenSkipStopWithAReason_WhenSubmitted_ThenItPostsToTheLineAndTheLineShowsTheReason', async () => {
    const el = await openOrder(VIEW());
    skipFor(el, 'AST-000142')!.click();
    await settle();
    const f = skipForm()!;
    const r = reasonField(f);
    r.value = 'Area closed for painting';
    r.dispatchEvent(new Event('input', { bubbles: true }));
    r.dispatchEvent(new Event('change', { bubbles: true }));
    await settle();
    submitSkip(f);
    await settle();
    const posts = skipPosts('l2');
    expect(posts.length, 'one skip post').toBe(1);
    expect((posts[0].request.body as { reason: string }).reason).toBe('Area closed for painting');
    const after = VIEW({ assets: [LINE(), LINE({ lineId: 'l2', assetId: 'a2', name: 'Transfer pump 2', tag: 'AST-000142', shortCode: 'AST-000142', outcome: 'not_applicable',
      skipReason: 'Area closed for painting', rowVersion: 2 }), LINE({ lineId: 'l3', assetId: 'a3', name: 'Compressor C-2', tag: 'AST-000220', shortCode: 'AST-000220' })] });
    posts[0].flush(after);
    await answer(after, 6);
    expect(text(rowOf(el, 'AST-000142')), 'the skipped line shows its reason').toContain('Area closed for painting');
  });

  it('PMS24_WO_GivenSkippedStops_WhenOpened_ThenTheReasonsShowAndTheHeaderSaysNStopsSkipped', async () => {
    const el = await openOrder(VIEW({ assets: [
      LINE({ outcome: 'done' }),
      LINE({ lineId: 'l2', assetId: 'a2', name: 'Transfer pump 2', tag: 'AST-000142', shortCode: 'AST-000142', outcome: 'not_applicable', skipReason: 'Area closed for painting' }),
      LINE({ lineId: 'l3', assetId: 'a3', name: 'Compressor C-2', tag: 'AST-000220', shortCode: 'AST-000220', outcome: 'not_applicable', skipReason: 'Asset retired: auto-skipped at generation' }),
    ] }));
    expect(text(rowOf(el, 'AST-000142'))).toContain('Area closed for painting');
    expect(text(rowOf(el, 'AST-000220'))).toContain('Asset retired: auto-skipped at generation');
    expect(text(el), 'the header flag').toMatch(/\b2 stops skipped\b/);
    expect(skipFor(el, 'AST-000142'), 'a skipped stop is not offered again').toBeFalsy();
  });

  it('PMS24_WO_GivenAManualSingleAssetOrder_WhenOpened_ThenNoSkipStopAndNoSkippedFlag', async () => {
    const el = await openOrder(MANUAL());
    expect(text(el.querySelector('h1'))).toContain('WO-000480');
    expect(skipButtons(el).length).toBe(0);
    expect(text(el)).not.toMatch(/stops? skipped/);
  });

  it('PMS24_WO_GivenSkipStop_WhenShown_ThenExistingNamesStayAndNoNewButtonStartsWithStartCloseApproveCompleteOrCancel', async () => {
    const route = await openOrder(VIEW());
    const names = [...route.querySelectorAll('button')].map((b) => nameOf(b));
    TestBed.resetTestingModule();
    const manual = await openOrder(VIEW({ pmScheduleKind: null, source: 'manual', pmScheduleId: null, generated: false, pmScheduleNumber: null, pmScheduleName: null,
      pmCycleDueDate: null }));
    const before = [...manual.querySelectorAll('button')].map((b) => nameOf(b));
    const added = names.filter((n) => !before.includes(n));
    for (const n of added) expect(n, 'a button added by the route stops').not.toMatch(/^(Start|Close|Approve|Complete|Cancel)/);
    expect(text(route), 'the Assets heading stays').toMatch(/Assets/);
  });
});
