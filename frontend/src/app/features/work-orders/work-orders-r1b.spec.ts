import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { CLIENT_OPERATION_HEADER, REPLAYED_HEADER, isRetryableFailure, isUuidV7 } from './client-id';
import { WOM_FORM_KEYS, WOM_PRIORITY_FORM } from './form-keys';
import { WorkOrderClock, clockText, remainingText, targetText } from './models';
import { WorkOrderAddPage } from './wo-add';
import { assetForCode } from './wo-asset-picker';
import { validatePriority } from './wo-priorities';

/**
 * Run 3 R1b frontend (R1b contract sections 1, 2, 4, 9): the response clock text of the detail header (WOM-06), the
 * priority dialog checks and form key, typed asset code matching (MOB-02-AC4), and MOB-08 Retry on scr-wom-add: a create
 * whose answer was lost is resent with the SAME body id and X-Client-Operation-Id, the entries kept, and a replayed answer
 * opens the order that was already saved.
 */

const clock = (c: Partial<WorkOrderClock>): WorkOrderClock => ({
  state: 'running', startedAt: '2026-11-02T09:00:00Z', targetMinutes: 60, remainingMinutes: 60, breachedAt: null, basis: 'wall', ...c,
});

describe('response clock text (WOM-06 detail header)', () => {
  it('WOMCLOCK_GivenRemainingMinutes_WhenFormatted_ThenHoursAndMinutesLeft', () => {
    expect(remainingText(72)).toBe('1 h 12 min left');
    expect(remainingText(120)).toBe('2 h left');
    expect(remainingText(45)).toBe('45 min left');
    expect(remainingText(45.9)).toBe('45 min left'); // whole minutes, rounded down
    expect(remainingText(-3)).toBe('0 min left'); // never below 0
  });

  it('WOMCLOCK_GivenEachState_WhenShown_ThenRunningPausedStoppedBreachedOrNothing', () => {
    expect(clockText(clock({ remainingMinutes: 72 }))).toBe('Response: 1 h 12 min left');
    expect(clockText(clock({ state: 'paused' }))).toBe('Response: Paused');
    expect(clockText(clock({ state: 'stopped' }))).toBe('Response: Stopped');
    expect(clockText(clock({ state: 'breached', remainingMinutes: 0 }))).toBe('Response: Breached');
    expect(clockText(clock({ state: 'none', remainingMinutes: null, targetMinutes: null }))).toBeNull();
    expect(clockText(clock({ state: 'not_started' }))).toBeNull();
    expect(clockText(null)).toBeNull();
    expect(clockText(undefined)).toBeNull();
  });

  it('WOMCLOCK_GivenARunningClock_WhenTimePassesOnAnOpenPage_ThenWallCountsDownAndBusinessKeepsTheServerFigure', () => {
    expect(clockText(clock({ remainingMinutes: 72 }), 10.5)).toBe('Response: 1 h 1 min left');
    expect(clockText(clock({ remainingMinutes: 72, basis: 'business' }), 10.5)).toBe('Response: 1 h 12 min left');
    // the client never declares a breach: past the target it shows 0 until the server says Breached
    expect(clockText(clock({ remainingMinutes: 5 }), 30)).toBe('Response: 0 min left');
  });

  it('WOMCLOCK_GivenATarget_WhenListed_ThenMinutesOrNoTarget', () => {
    expect(targetText(300)).toBe('300 min');
    expect(targetText(null)).toBe('No target');
  });
});

describe('priority dialog (scr-wom-priority-list)', () => {
  const ok = { label: 'Urgent', rank: '2', target: '240', clockBasis: 'wall', breachAction: 'notify_supervisor', emergency: false, active: true };

  it('WOMPRIORITY_GivenTheFormKey_WhenListed_ThenWomPriorityIsAmongTheUniqueKeys', () => {
    expect(WOM_PRIORITY_FORM).toBe('wom-priority');
    expect(WOM_FORM_KEYS).toContain('wom-priority');
    expect(new Set(WOM_FORM_KEYS).size).toBe(WOM_FORM_KEYS.length);
  });

  it('WOMPRIORITY_GivenEntries_WhenChecked_ThenZeroOrNonWholeTargetsAreRefusedAndEmptyMeansNoTarget', () => {
    expect(validatePriority(ok)).toEqual({});
    expect(validatePriority({ ...ok, target: '' })).toEqual({});
    expect(validatePriority({ ...ok, target: '0' })['target']).toMatch(/Enter 1 or more/);
    expect(validatePriority({ ...ok, target: '1.5' })['target']).toBeTruthy();
    expect(validatePriority({ ...ok, target: '-5' })['target']).toBeTruthy();
    expect(validatePriority({ ...ok, rank: '0' })['rank']).toBeTruthy();
    expect(validatePriority({ ...ok, label: '  ' })['label']).toBeTruthy();
  });
});

describe('typed asset code (MOB-02-AC4)', () => {
  const a = (shortCode: string, tag: string, name = 'Pump') => ({ id: shortCode, name, tag, shortCode, safetyCritical: false });

  it('WOMASSETCODE_GivenSearchResults_WhenACodeIsTyped_ThenTheExactCodeOrTagOrTheOnlyResultIsPicked', () => {
    expect(assetForCode('ast-0001', [a('AST-0001', 'P-1'), a('AST-00010', 'P-10')])?.id).toBe('AST-0001');
    expect(assetForCode('P-10', [a('AST-0001', 'P-1'), a('AST-00010', 'P-10')])?.id).toBe('AST-00010');
    expect(assetForCode('pump', [a('AST-0001', 'P-1')])?.id).toBe('AST-0001');
    expect(assetForCode('pump', [a('AST-0001', 'P-1'), a('AST-0002', 'P-2')])).toBeNull(); // several: the person chooses
    expect(assetForCode('x', [])).toBeNull();
    expect(assetForCode('  ', [a('AST-0001', 'P-1')])).toBeNull();
  });
});

describe('retryable create failures (MOB-08)', () => {
  it('WOMRETRY_GivenAFailure_WhenClassified_ThenNoAnswerAnd5xxAreRetryableAnd4xxAreNot', () => {
    for (const status of [0, 500, 502, 503, 504]) expect(isRetryableFailure({ status })).toBe(true);
    for (const status of [400, 403, 404, 409, 412, 422, 429]) expect(isRetryableFailure({ status })).toBe(false);
    expect(isRetryableFailure(null)).toBe(false);
  });
});

// ---------------------------------------------------------------------------------------------- scr-wom-add Retry

@Component({ template: '<p>landed</p>' })
class Landed {}

const LOOKUPS = {
  types: [{ valueId: 't1', code: 'corrective', label: 'Corrective', closeoutLevel: 'routine' }],
  priorities: [{ valueId: 'p2', code: 'routine', label: 'Routine', rank: 3, emergency: false }, { valueId: 'p1', code: 'emergency', label: 'Emergency', rank: 1, emergency: true }],
  holdReasons: [], cancelReasons: [], declineReasons: [],
  sites: [{ id: 's1', name: 'North Plant' }],
  locations: [{ id: 'l1', siteId: 's1', name: 'Pump room', path: 'North Plant / Pump room' }],
};

const VIEW = { id: 'wo-1', number: 'WO-000001', title: 'Replace seal', allowedTransitions: [], rowVersion: 1 };

function signIn(): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Pat Planner', email: 'pat@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions: ['work_orders.view', 'work_orders.create'], sites: [],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  } as never);
}

async function request(http: HttpTestingController, url: string, method = 'GET'): Promise<TestRequest> {
  for (let i = 0; i < 100; i++) {
    const found = http.match((r) => r.url === url && r.method === method);
    if (found.length) return found[0];
    await new Promise((r) => setTimeout(r, 0));
  }
  throw new Error(`no ${method} request to ${url}`);
}

async function settle(h: { detectChanges(): void }, rounds = 6): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    await new Promise((r) => setTimeout(r, 0));
    h.detectChanges();
  }
}

function enter(root: HTMLElement, selector: string, value: string, event: 'input' | 'change'): void {
  const el = root.querySelector(selector) as HTMLInputElement | HTMLSelectElement;
  el.value = value;
  el.dispatchEvent(new Event(event, { bubbles: true }));
}

function button(root: HTMLElement, text: RegExp): HTMLButtonElement | null {
  return (Array.from(root.querySelectorAll('button')).find((b) => text.test((b.textContent ?? '').trim())) as HTMLButtonElement | undefined) ?? null;
}

describe('scr-wom-add Retry after a lost answer (MOB-08-AC5)', () => {
  let http: HttpTestingController;
  let harness: RouterTestingHarness;
  let root: HTMLElement;

  beforeEach(async () => {
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(), provideHttpClientTesting(),
        provideRouter([{ path: 'work-orders/new', component: WorkOrderAddPage }, { path: 'work-orders/:id', component: Landed }]),
      ],
    });
    http = TestBed.inject(HttpTestingController);
    signIn();
    harness = await RouterTestingHarness.create();
    await harness.navigateByUrl('/work-orders/new');
    (await request(http, '/api/v1/work-orders/lookups')).flush(LOOKUPS);
    (await request(http, '/api/v1/work-orders/settings/types')).flush([]);
    await settle(harness);
    root = harness.routeNativeElement as HTMLElement;
    enter(root, '#wt', 'Replace seal', 'input');
    enter(root, '#wty', 't1', 'change');
    enter(root, '#wpr', 'p2', 'change');
    enter(root, '#wl', 'l1', 'change');
    harness.detectChanges();
  });

  afterEach(() => http.verify({ ignoreCancelled: true }));

  // R7a F128/F133 (disclosed QA edit): planned or unplanned is required on the add form with no default; the saving tests choose
  // "Unplanned work" (scr-wom-add a-plan2), found by its label text
  function chooseUnplanned(): void {
    const radio = Array.from(root.querySelectorAll<HTMLInputElement>('input[type="radio"]')).find((r) => (r.labels?.[0]?.textContent ?? '').trim() === 'Unplanned work');
    expect(radio, 'the "Unplanned work" radio').toBeTruthy();
    radio!.click();
    harness.detectChanges();
  }

  it('WOMRETRY_GivenTheLookups_WhenTheFormOpens_ThenItOffersTheirValuesWithoutConfigOrAssetLookups', () => {
    const priorities = Array.from((root.querySelector('#wpr') as HTMLSelectElement).options).map((o) => o.textContent?.trim());
    expect(priorities).toEqual(['Choose a priority', 'Emergency', 'Routine']); // by rank
    expect(http.match((r) => r.url.includes('/config/lists') || r.url.includes('/assets/lookups'))).toEqual([]);
  });

  it('WOMRETRY_GivenTheAnswerIsLost_WhenRetried_ThenTheSameBodyIdAndOperationIdAreSentAndTheReplayOpensTheOrder', async () => {
    chooseUnplanned();
    button(root, /^Save as Draft$/)!.click();
    const first = await request(http, '/api/v1/work-orders', 'POST');
    const id = (first.request.body as { id: string }).id;
    expect(isUuidV7(id)).toBe(true);
    expect(first.request.headers.get(CLIENT_OPERATION_HEADER)).toBe(id);
    first.error(new ProgressEvent('timeout')); // status 0: the server may have committed, the browser never saw the answer
    await settle(harness);

    expect(root.textContent).toContain('Not saved');
    expect((root.querySelector('#wt') as HTMLInputElement).value).toBe('Replace seal'); // the entries are kept
    const retry = button(root, /^Retry$/);
    expect(retry).not.toBeNull();
    retry!.click();

    const second = await request(http, '/api/v1/work-orders', 'POST');
    expect(second.request.body).toEqual(first.request.body); // the SAME body, id included
    expect(second.request.headers.get(CLIENT_OPERATION_HEADER)).toBe(id);
    second.flush(VIEW, { status: 200, statusText: 'OK', headers: { [REPLAYED_HEADER]: 'true' } });
    await settle(harness);
    expect(TestBed.inject(Router).url).toBe('/work-orders/wo-1');
  });

  it('WOMRETRY_GivenA503_WhenSaved_ThenRetryIsOfferedAndA422IsShownAsAnAnswerWithoutRetry', async () => {
    chooseUnplanned();
    button(root, /^Save as Draft$/)!.click();
    (await request(http, '/api/v1/work-orders', 'POST')).flush({ type: 'about:blank', title: 'Unavailable', status: 503, detail: 'Try later' }, { status: 503, statusText: 'Unavailable' });
    await settle(harness);
    expect(button(root, /^Retry$/)).not.toBeNull();

    // an edit of the entries starts a new attempt: Retry goes, Save sends a new id
    enter(root, '#wt', 'Replace seal now', 'input');
    harness.detectChanges();
    expect(button(root, /^Retry$/)).toBeNull();
    button(root, /^Save as Draft$/)!.click();
    const next = await request(http, '/api/v1/work-orders', 'POST');
    next.flush({ type: 'about:blank', title: 'Refused', status: 422, detail: 'The type is inactive.' }, { status: 422, statusText: 'Unprocessable' });
    await settle(harness);
    expect(button(root, /^Retry$/)).toBeNull();
    expect(root.textContent).toContain('The type is inactive.');
  });
});
