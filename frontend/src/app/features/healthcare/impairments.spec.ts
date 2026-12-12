import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { Session } from '../../core/session';
import * as page from './impairments';
import { ImpEntry, ImpairmentDetailPage, ImpairmentNewPage } from './impairments';

/**
 * Run 13b FX5 review (QA, red first; HCF-22-AC4 after FX5-F2: a second response needs refEntryId of the current one and a reason). Pure helpers
 * of the impairment detail page, exported from impairments.ts.
 * CONTRACT:
 * - currentResponse(entries): the LAST entry of kind 'response' with status 'recorded', else null (superseded responses and other kinds ignored).
 * - responseBody(input, current): { choice, decidedBy: me, carriedOutBy: me, occurredAt (ISO or null), lateReason (or null),
 *   clientCapturedAt: null }; with a current response it also carries refEntryId (its id) and reason (trimmed); with none, neither key exists.
 * - correctionReasonError(reason, current): null when there is no current response; else an error string when the trimmed reason is under 3
 *   or over 500 characters, otherwise null.
 */
type Entry = { id: string; kind: string; status: string; occurredAt: string | null; fields: Record<string, unknown> };

// the helpers are looked up by name so the spec compiles before they exist (red: "is not a function")
const helpers = page as unknown as Record<string, (...args: unknown[]) => unknown>;
const currentResponse = (entries: Entry[]) => helpers['currentResponse'](entries) as Entry | null;
const responseBody = (input: Record<string, unknown>, current: Entry | null) => helpers['responseBody'](input, current) as Record<string, unknown>;
const correctionReasonError = (reason: string | null, current: Entry | null) => helpers['correctionReasonError'](reason, current) as string | null;

const entry = (id: string, kind: string, status: string, occurredAt = '2027-06-15T13:25:00Z'): Entry => ({ id, kind, status, occurredAt, fields: {} });

describe('FX5 review: the second response from the web form', () => {
  it('currentResponse picks the last recorded response and ignores superseded ones and other kinds', () => {
    const entries = [
      entry('r1', 'response', 'superseded'),
      entry('x1', 'restoration', 'recorded'),
      entry('r2', 'response', 'recorded'),
      entry('r3', 'response', 'superseded'),
      entry('x2', 'restoration', 'recorded'),
    ];
    expect(currentResponse(entries)?.id).toBe('r2');
    expect(currentResponse([entry('r1', 'response', 'recorded'), entry('r4', 'response', 'recorded')])?.id).toBe('r4');
  });

  it('currentResponse is null with no recorded response', () => {
    expect(currentResponse([])).toBeNull();
    expect(currentResponse([entry('r1', 'response', 'superseded'), entry('x1', 'restoration', 'recorded')])).toBeNull();
  });

  it('responseBody with no current response sends the first-response body and no refEntryId or reason key', () => {
    const body = responseBody({ choice: 'evacuated', me: 'u-1', responseAt: '2027-06-15T13:25:00.000Z', responseLate: '', reason: 'ignored' }, null);
    expect(body).toEqual({
      choice: 'evacuated', decidedBy: 'u-1', carriedOutBy: 'u-1', occurredAt: '2027-06-15T13:25:00.000Z', lateReason: null, clientCapturedAt: null,
    });
    expect('refEntryId' in body).toBe(false);
    expect('reason' in body).toBe(false);
  });

  it('responseBody with a current response also sends refEntryId and the trimmed reason', () => {
    const body = responseBody(
      { choice: 'fire_watch_established', me: 'u-1', responseAt: null, responseLate: 'Entered after the round', reason: '  Evacuation called off, watch set  ' },
      entry('r2', 'response', 'recorded'));
    expect(body).toEqual({
      choice: 'fire_watch_established', decidedBy: 'u-1', carriedOutBy: 'u-1', occurredAt: null, lateReason: 'Entered after the round', clientCapturedAt: null,
      refEntryId: 'r2', reason: 'Evacuation called off, watch set',
    });
  });

  it('correctionReasonError is null with no current response, whatever the reason', () => {
    expect(correctionReasonError('', null)).toBeNull();
    expect(correctionReasonError(null, null)).toBeNull();
  });

  it('correctionReasonError with a current response: 2 and 501 characters (and blank) are errors; 3 and 500 are fine', () => {
    const current = entry('r2', 'response', 'recorded');
    expect(typeof correctionReasonError('ab', current)).toBe('string');
    expect(typeof correctionReasonError('   ', current)).toBe('string');
    expect(typeof correctionReasonError(null, current)).toBe('string');
    expect(typeof correctionReasonError('a'.repeat(501), current)).toBe('string');
    expect(correctionReasonError('abc', current)).toBeNull();
    expect(correctionReasonError('  abc  ', current)).toBeNull();
    expect(correctionReasonError('a'.repeat(500), current)).toBeNull();
  });
});

/**
 * Run 15 K (QA, red first): FX15-1 (the response form is emptied after a successful write), FX15-2 (currentResponse is the recorded response
 * with the greatest occurredAt, ties to the later array position) and FX15-3 (a field error never shows beside a banner; any edit clears the
 * banner; the create form uses the same rule).
 * CONTRACT added:
 * - impairmentErrorState(e, notSaved): { err, banner, renewOp }. Not an ApiError or 'unavailable': err {}, banner notSaved, renewOp false (a retry
 *   replays). Any other ApiError: err = fieldErrors(); banner null when there is at least one field error, else the message; renewOp true.
 */
const errorState = (e: unknown, notSaved: string) =>
  helpers['impairmentErrorState'](e, notSaved) as { err: Record<string, string>; banner: string | null; renewOp: boolean };

const problem = (status: number, detail: string, errors?: Record<string, string[]>) =>
  new ApiError(status, { type: 'about:blank', title: 't', status, detail, errors }, null);

describe('Run 15 K FX15-2: currentResponse by occurredAt', () => {
  it('FX15_2_AC1_GivenOutOfOrderEntries_WhenCurrentResponse_ThenTheLatestInTime', () => {
    const entries = [entry('r2', 'response', 'recorded', '2027-06-15T14:00:00Z'), entry('r1', 'response', 'recorded', '2027-06-15T13:00:00Z')];
    expect(currentResponse(entries)?.id).toBe('r2');
  });

  it('FX15_2_AC2_GivenEqualInstants_WhenCurrentResponse_ThenTheLaterArrayPosition', () => {
    const at = '2027-06-15T13:00:00Z';
    expect(currentResponse([entry('rA', 'response', 'recorded', at), entry('rB', 'response', 'recorded', at)])?.id).toBe('rB');
  });

  it('FX15_2_GivenOffsetBearingStrings_WhenCurrentResponse_ThenComparedAsInstantsNotText', () => {
    // 13:30+02:00 is 11:30Z: earlier than 12:00Z although it sorts later as text
    const entries = [entry('rLate', 'response', 'recorded', '2027-06-15T12:00:00Z'), entry('rText', 'response', 'recorded', '2027-06-15T13:30:00+02:00')];
    expect(currentResponse(entries)?.id).toBe('rLate');
  });

  it('FX15_2_AC3_GivenOnlySupersededAndOtherKinds_WhenCurrentResponse_ThenNull', () => {
    const entries = [entry('r1', 'response', 'superseded', '2027-06-15T15:00:00Z'), entry('x1', 'restoration', 'recorded', '2027-06-15T16:00:00Z')];
    expect(currentResponse(entries)).toBeNull();
  });
});

describe('Run 15 K FX15-3: field errors and the banner', () => {
  it('FX15_3_AC1_GivenA422WithAFieldError_WhenTheWriteFails_ThenFieldErrorOnlyAndBannerNull', () => {
    const st = errorState(problem(422, 'The reason is required.', { reason: ['The reason is required.'] }), 'Not saved');
    expect(st.err).toEqual({ reason: 'The reason is required.' });
    expect(st.banner).toBeNull();
    expect(st.renewOp).toBe(true);
  });

  it('FX15_3_AC2_GivenA409Or503WithNoFieldErrors_WhenTheWriteFails_ThenBannerAndNoFieldError', () => {
    const conflict = errorState(problem(409, 'The record changed.'), 'Not saved');
    expect(conflict.err).toEqual({});
    expect(conflict.banner).toBe('The record changed.');
    const down = errorState(problem(503, 'down'), 'Not saved');
    expect(down.err).toEqual({});
    expect(down.banner).toBe('Not saved');
    expect(down.renewOp, 'an unavailable answer keeps the operation id so a retry replays').toBe(false);
    expect(errorState(new Error('boom'), 'Not saved').banner).toBe('Not saved');
  });
});

type Post = (p: string, b: unknown, h?: Record<string, string>) => Promise<unknown>;

async function settle(h: { detectChanges(): void }, rounds = 6): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    h.detectChanges();
    await new Promise((r) => setTimeout(r, 0));
  }
}

const impView = (entries: ImpEntry[]) => ({
  id: 'imp-1', title: 'Impairment 1', status: 'open', siteId: 's1', locationNodeId: null, fields: {}, startAt: '2027-06-15T12:00:00Z', restoredAt: null,
  elapsedSeconds: 3600, elapsedMinutes: 60, overLimit: false, limitHours: 10, internalLimitHours: null, internalLimitPassed: false, responseValue: null,
  limitPassedNoResponse: false, late: false, lateReason: null, entries, warningsNotDeliveredOffline: [],
});

function providers(post: Post, params: Record<string, string> = { id: 'imp-1' }) {
  const recorded: ImpEntry = { id: 'r1', kind: 'response', status: 'recorded', occurredAt: '2027-06-15T13:00:00Z', fields: { choice: 'evacuated' } };
  return [
    provideRouter([]),
    { provide: ActivatedRoute, useValue: { snapshot: { paramMap: convertToParamMap(params), queryParamMap: convertToParamMap({}), data: {} } } },
    { provide: Session, useValue: { me: signal({ user: { id: 'u-1' } }), can: () => true } },
    {
      provide: Api,
      useValue: {
        get: vi.fn(async (p: string) => (p === '/sites' ? [{ id: 's1', name: 'Main' }] : p === '/assets/lookups' ? { locations: [] } : impView([recorded]))),
        post: vi.fn(post),
      },
    },
  ];
}

describe('Run 15 K FX15-1 and FX15-3: the impairment forms', () => {
  it('FX15_1_AC1_AC3_GivenACorrection_WhenThePostSucceeds_ThenInputsEmptyBannerNullAndANewOperationIdNextTime', async () => {
    const ops: string[] = [];
    TestBed.configureTestingModule({
      imports: [ImpairmentDetailPage],
      providers: providers(async (_p, _b, hd) => {
        ops.push(hd?.['X-Client-Operation-Id'] ?? '');
        return impView([{ id: 'r2', kind: 'response', status: 'recorded', occurredAt: '2027-06-15T14:00:00Z', fields: { choice: 'fire_watch_established' } }]);
      }),
    });
    const h = TestBed.createComponent(ImpairmentDetailPage);
    await settle(h);
    const c = h.componentInstance;
    c.choice = 'fire_watch_established';
    c.responseAt = '2027-06-15T14:00';
    c.responseLate = 'Entered after the round';
    c.correction = 'Wrong choice picked';
    c.banner.set('stale');
    c.respond(c.view()!);
    await settle(h);
    expect(c.view()!.entries[0].id).toBe('r2');
    expect([c.choice, c.responseAt, c.responseLate, c.correction, c.restoredAt, c.testNote, c.restoreLate]).toEqual(['', '', '', '', '', '', '']);
    expect(c.banner()).toBeNull();
    expect(c.err()).toEqual({});
    c.choice = 'evacuated';
    c.correction = 'Second correction';
    c.respond(c.view()!);
    await settle(h);
    expect(ops.length).toBe(2);
    expect(ops[1], 'the second correction never replays the first operation id').not.toBe(ops[0]);
  });

  it('FX15_1_AC2_FX15_3_AC1_GivenA422OnReason_WhenSubmitted_ThenInputsKeptFieldErrorShownAndNoBanner', async () => {
    TestBed.configureTestingModule({
      imports: [ImpairmentDetailPage],
      providers: providers(async () => { throw problem(422, 'The reason is too short.', { reason: ['The reason is too short.'] }); }),
    });
    const h = TestBed.createComponent(ImpairmentDetailPage);
    await settle(h);
    const c = h.componentInstance;
    c.choice = 'evacuated';
    c.correction = 'Wrong choice picked';
    c.respond(c.view()!);
    await settle(h);
    expect(c.choice).toBe('evacuated');
    expect(c.correction).toBe('Wrong choice picked');
    expect(c.err()['reason']).toBe('The reason is too short.');
    expect(c.banner()).toBeNull();
    const el = h.nativeElement as HTMLElement;
    expect(el.querySelectorAll('[role="alert"]').length, 'one message for one mistake').toBe(1);
  });

  it('FX15_3_GivenABanner_WhenAnInputIsEdited_ThenTheBannerClears', async () => {
    TestBed.configureTestingModule({ imports: [ImpairmentDetailPage], providers: providers(async () => { throw problem(409, 'The record changed.'); }) });
    const h = TestBed.createComponent(ImpairmentDetailPage);
    await settle(h);
    const c = h.componentInstance;
    c.correction = 'Wrong choice picked';
    c.respond(c.view()!);
    await settle(h);
    expect(c.banner()).toBe('The record changed.');
    const input = (h.nativeElement as HTMLElement).querySelector('#imp-rcorr') as HTMLInputElement;
    input.value = 'Wrong choice picked again';
    input.dispatchEvent(new Event('input', { bubbles: true }));
    await settle(h);
    expect(c.banner()).toBeNull();
  });

  it('FX15_3_AC3_GivenA422OnStartAt_WhenTheCreateFormIsSent_ThenFieldErrorBannerNullAndOperationIdRenewed', async () => {
    const ops: string[] = [];
    TestBed.configureTestingModule({
      imports: [ImpairmentNewPage],
      providers: providers(async (_p, _b, hd) => {
        ops.push(hd?.['X-Client-Operation-Id'] ?? '');
        throw problem(422, 'The start is in the future.', { startAt: ['The start is in the future.'] });
      }, {}),
    });
    const h = TestBed.createComponent(ImpairmentNewPage);
    await settle(h);
    const c = h.componentInstance;
    c.save();
    await settle(h);
    expect(c.err()['startAt']).toBe('The start is in the future.');
    expect(c.banner()).toBeNull();
    c.save();
    await settle(h);
    expect(ops.length).toBe(2);
    expect(ops[1]).not.toBe(ops[0]);
  });
});
