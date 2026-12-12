import {
  A_DIFFERENT_PERSON, NOT_AVAILABLE, NOT_SAVED_OFFLINE, OTHER_TEXT_MAX, PARTS_NOT_INCLUDED, SIGNATURE_NEEDED, VERIFICATION_NEEDED, closeoutBody, costRows, emptyCloseoutForm,
  failureBody, missingWords, otherTextValid, refusalText, remoteBody, saveState, usd,
} from './models-r6a';

/**
 * Run 3 R6a frontend helpers (QA, red first; contract F92-F101). Expected exports of features/work-orders/models-r6a.ts (QA proposal,
 * pure functions; the Developer rules at Gate 3). API shapes: backend tests Run3/R6aQa.cs H1-H13.
 *   NOT_AVAILABLE = 'Not available'; PARTS_NOT_INCLUDED = 'Parts not included'; SIGNATURE_NEEDED = 'Signature needed';
 *   VERIFICATION_NEEDED = 'Verification by a different person'; A_DIFFERENT_PERSON = 'A different person must verify';
 *   NOT_SAVED_OFFLINE = 'Not saved, no connection'; OTHER_TEXT_MAX = 200
 *   usd(v: number | null | undefined): string                     - '$80.00' (2 decimals, USD sign); NOT_AVAILABLE for null/undefined, never '$0.00'
 *   costRows(cost: { laborCost?, partsCost?, otherCost?, totalCost?, entriesWithoutRate?, incompleteCost? } | null)
 *       -> { label: string; amount: string; note?: string }[]   - Labour, Parts (always NOT_AVAILABLE), Other, Total (note PARTS_NOT_INCLUDED);
 *                                                                 null (a failed load) -> [] (never a zero total)
 *   emptyCloseoutForm(): { finding: null; whatWasDone: ''; completionNote: ''; selfCertReason: '' } - nothing pre-selected (PD15)
 *   failureBody(lineId, picks: Record<kind, string | null>, other: Record<kind, string>, unknownTime: boolean, occurredAt: string | null)
 *       -> { lineId, observedFailureId, causeId, mechanismId, failedComponentId, howDetectedId, remedyId, observedFailureOtherText, ...,
 *            failureOccurredAt, failureTimeUnknown }   - blank other text -> null; unknown -> failureOccurredAt null
 *   closeoutBody(form, failures: object[], signature: { meaning: string } | null)
 *       -> { finding, whatWasDone, completionNote, assetFailures, selfCertReason, signature, occurredAt: null, lateReason: null } (blank -> null)
 *   otherTextValid(text: string | null): boolean                   - null/'' fine; up to OTHER_TEXT_MAX characters
 *   missingWords(missing: { code?: string; field?: string; message?: string }[]): string[] - the server message when given, else the words
 *       for the code (signature -> SIGNATURE_NEEDED, verification -> VERIFICATION_NEEDED); never empty strings
 *   refusalText(problem: { code?: string; reason?: string; detail?: string } | null): string - the separation reason in one sentence,
 *       A_DIFFERENT_PERSON when the server gave none; never another person's name (the server's words only)
 *   remoteBody(method: string, at: string, reason: string, rowVersion: number) -> { method, at, reason, signature: { meaning: 'Verified' }, rowVersion }
 *   saveState(status: number | 'offline'): 'saved' | 'not_saved' | 'refused' - offline/0/5xx -> not_saved (Retry, never "Completed");
 *       2xx -> saved; 4xx -> refused
 */
describe('R6a cost panel (F96, WOM-18)', () => {
  it('formats USD and never shows a missing amount as 0', () => {
    expect(usd(80)).toBe('$80.00');
    expect(usd(15.5)).toBe('$15.50');
    expect(usd(0)).toBe('$0.00');
    expect(usd(null)).toBe(NOT_AVAILABLE);
    expect(usd(undefined)).toBe('Not available');
    expect(usd(null)).not.toBe('$0.00');
  });

  it('shows parts as Not available and says the total excludes them', () => {
    const rows = costRows({ laborCost: 40, partsCost: null, otherCost: 15.5, totalCost: 55.5, entriesWithoutRate: 0, incompleteCost: false });
    const byLabel = Object.fromEntries(rows.map((r) => [r.label, r]));
    expect(byLabel['Parts'].amount).toBe(NOT_AVAILABLE);
    expect(byLabel['Total'].amount).toBe('$55.50');
    expect(byLabel['Total'].note).toBe(PARTS_NOT_INCLUDED);
    expect(PARTS_NOT_INCLUDED).toBe('Parts not included');
    expect(rows.map((r) => r.amount)).not.toContain('$0.00');
  });

  it('shows no rows (and so no zero total) when the load failed', () => {
    expect(costRows(null)).toEqual([]);
  });
});

describe('R6a closeout form (F97, F99, MOB-24, WOM-20)', () => {
  it('pre-selects nothing', () => {
    expect(emptyCloseoutForm().finding).toBeNull();
  });

  it('sends blank text as null and the finding as chosen', () => {
    const body = closeoutBody({ finding: 'nothing_found', whatWasDone: '  ', completionNote: '', selfCertReason: '' }, [], { meaning: 'Completed' });
    expect(body).toEqual({
      finding: 'nothing_found', whatWasDone: null, completionNote: null, assetFailures: [], selfCertReason: null, signature: { meaning: 'Completed' }, occurredAt: null, lateReason: null,
    });
  });

  it('builds one asset line of failure data; unknown time sends no time; blank other text is null', () => {
    const f = failureBody('L1', { observed_failure: 'o1', cause: 'c1', mechanism: null, failed_component: 'f1', how_detected: 'h1', remedy: 'r1' },
      { cause: 'Gasket supplier changed', remedy: '  ' }, true, '2026-11-03T06:00:00Z');
    expect(f).toEqual(expect.objectContaining({
      lineId: 'L1', observedFailureId: 'o1', causeId: 'c1', mechanismId: null, failedComponentId: 'f1', howDetectedId: 'h1', remedyId: 'r1',
      causeOtherText: 'Gasket supplier changed', remedyOtherText: null, failureOccurredAt: null, failureTimeUnknown: true,
    }));
  });

  it('caps Other text at 200 characters', () => {
    expect(OTHER_TEXT_MAX).toBe(200);
    expect(otherTextValid(null)).toBe(true);
    expect(otherTextValid('')).toBe(true);
    expect(otherTextValid('x'.repeat(200))).toBe(true);
    expect(otherTextValid('x'.repeat(201))).toBe(false);
  });

  it('lists what is missing in words', () => {
    expect(missingWords([{ code: 'signature' }, { code: 'verification' }])).toEqual([SIGNATURE_NEEDED, VERIFICATION_NEEDED]);
    expect(SIGNATURE_NEEDED).toBe('Signature needed');
    expect(VERIFICATION_NEEDED).toBe('Verification by a different person');
    expect(missingWords([{ code: 'observed_failure', message: 'Choose the observed failure.' }])).toEqual(['Choose the observed failure.']);
    expect(missingWords([])).toEqual([]);
  });
});

describe('R6a verify (F92, F95, WOM-29)', () => {
  it('shows the server reason, or the rule in one sentence', () => {
    expect(refusalText({ code: 'wo_separation_of_duties', reason: 'You recorded time on this order.' })).toBe('You recorded time on this order.');
    expect(refusalText({ code: 'wo_separation_of_duties' })).toBe(A_DIFFERENT_PERSON);
    expect(refusalText(null)).toBe('A different person must verify');
  });

  it('sends a remote verification with method, time, reason and the Verified meaning', () => {
    expect(remoteBody('phone', '2026-11-03T02:10:00Z', 'One-person night shift', 7)).toEqual(
      { method: 'phone', at: '2026-11-03T02:10:00Z', reason: 'One-person night shift', signature: expect.objectContaining({ meaning: 'Verified' }), rowVersion: 7 });
  });
});

describe('R6a save states (MOB-24-AC5, WOM-28-AC5, WOM-47-AC5)', () => {
  it('never claims Completed when the save did not reach the server', () => {
    expect(saveState('offline')).toBe('not_saved');
    expect(saveState(0)).toBe('not_saved');
    expect(saveState(503)).toBe('not_saved');
    expect(saveState(200)).toBe('saved');
    expect(saveState(201)).toBe('saved');
    expect(saveState(403)).toBe('refused');
    expect(saveState(422)).toBe('refused');
    expect(NOT_SAVED_OFFLINE).toBe('Not saved, no connection');
  });
});
