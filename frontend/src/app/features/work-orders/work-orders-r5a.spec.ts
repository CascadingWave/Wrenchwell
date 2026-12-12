import {
  WOM_ASSET_OUTCOME_FORM, WOM_ASSET_REMOVE_FORM, WOM_DOWNTIME_FORM, WOM_FORM_KEYS, WOM_OTHER_COST_FORM, WOM_PART_LINE_FORM, WOM_TIME_ADD_FORM,
  WOM_TIME_ASK_FIX_FORM, WOM_TIME_CORRECT_FORM,
} from './form-keys';
import {
  NOT_AVAILABLE, NOT_TRACKED, PARTS_NOTICE, RATE_MISSING, costText, elapsedText, lateNeeded, mergedHours, outcomeBody, rateText, timeBody, uploadState, varianceText,
} from './models-r5a';

/**
 * Run 3 R5a frontend helpers (QA, red first; contract F68-F75). Expected exports of features/work-orders/models-r5a.ts (QA proposal,
 * pure functions; the Developer rules at Gate 3):
 *   PARTS_NOTICE = 'Parts are listed here for the record. Stock is not tracked yet.'; NOT_TRACKED = 'Not tracked';
 *   NOT_AVAILABLE = 'Not available'; RATE_MISSING = 'Rate missing'
 *   elapsedText(startedAt: string, now: Date): string            - h:mm:ss from the SERVER start (WOM-17-AC1)
 *   costText(v: number | null | undefined): string               - NOT_AVAILABLE for null/undefined, else 2 decimals; never '0.00' for missing
 *   rateText(v: number | null | undefined): string               - RATE_MISSING for null/undefined
 *   varianceText(estimate: number | null, actual: number): string - '+2.0 h' / '-1.5 h' / '0.0 h'; '' without an estimate
 *   lateNeeded(occurredAt: Date, now: Date, marginMinutes: number): boolean - the late reason field shows only beyond the margin
 *   timeBody(form: { person: string | null; date: string; hours: string; note: string; lateReason: string }, occurredAt: string)
 *       -> { userId, occurredAt, hours: number, note: string | null, lateReason: string | null } (blank text -> null; hours as a number)
 *   outcomeBody(outcome, failureAt: string | null, unknown: boolean, notes: string, rowVersion: number)
 *       -> { outcome, failureOccurredAt, failureTimeUnknown, notes, rowVersion } (unknown -> failureOccurredAt null)
 *   mergedHours(intervals: { startedAt: string; endedAt: string | null }[], now: Date): number - the order's downtime view; an hour once
 *   uploadState(status: number | 'offline'): 'attached' | 'not_attached' | 'refused' - 'Not attached' with Retry for offline/5xx,
 *       refused (no retry) for 413/415/422
 */
describe('R5a time (F68, WOM-17, MOB-09)', () => {
  it('shows elapsed time from the server start, not the page open', () => {
    expect(elapsedText('2026-11-03T08:14:00Z', new Date('2026-11-03T09:26:45Z'))).toBe('1:12:45');
    expect(elapsedText('2026-11-03T08:14:00Z', new Date('2026-11-03T08:14:00Z'))).toBe('0:00:00');
    expect(elapsedText('2026-11-03T00:00:00Z', new Date('2026-11-03T13:05:09Z'))).toBe('13:05:09');
  });

  it('says Rate missing and Not available instead of 0', () => {
    expect(rateText(null)).toBe(RATE_MISSING);
    expect(rateText(undefined)).toBe('Rate missing');
    expect(costText(null)).toBe(NOT_AVAILABLE);
    expect(costText(undefined)).toBe('Not available');
    expect(costText(0)).toBe('0.00');
    expect(costText(291)).toBe('291.00');
    expect(costText(null)).not.toBe('0.00');
  });

  it('signs the variance against the estimate', () => {
    expect(varianceText(4, 6)).toBe('+2.0 h');
    expect(varianceText(4, 2.5)).toBe('-1.5 h');
    expect(varianceText(4, 4)).toBe('0.0 h');
    expect(varianceText(null, 6)).toBe('');
  });

  it('asks for a late reason only beyond the margin', () => {
    const now = new Date('2026-11-03T14:00:00Z');
    expect(lateNeeded(new Date('2026-11-03T13:45:00Z'), now, 15)).toBe(false);
    expect(lateNeeded(new Date('2026-11-03T13:44:59Z'), now, 15)).toBe(true);
    expect(lateNeeded(new Date('2026-11-01T14:00:00Z'), now, 15)).toBe(true);
  });

  it('sends hours as a number and blank text as null', () => {
    const body = timeBody({ person: null, date: '2026-11-01', hours: '6', note: '  ', lateReason: 'Entered after the night shift' }, '2026-11-01T14:00:00Z');
    expect(body).toEqual({ userId: null, occurredAt: '2026-11-01T14:00:00Z', hours: 6, note: null, lateReason: 'Entered after the night shift' });
    expect(timeBody({ person: 'u1', date: '2026-11-03', hours: '1.5', note: 'Seal', lateReason: '' }, '2026-11-03T10:00:00Z').lateReason).toBeNull();
  });
});

describe('R5a outcomes and downtime (F69, F72)', () => {
  it('never sends a failure time with unknown', () => {
    expect(outcomeBody('failed', '2026-11-03T06:00:00Z', true, 'Found next morning', 3)).toEqual(
      { outcome: 'failed', failureOccurredAt: null, failureTimeUnknown: true, notes: 'Found next morning', rowVersion: 3 });
    expect(outcomeBody('done', null, false, '', 1).notes).toBeNull();
  });

  it('counts merged downtime once, an open interval up to now', () => {
    const now = new Date('2026-11-03T12:00:00Z');
    expect(mergedHours([{ startedAt: '2026-11-03T06:00:00Z', endedAt: '2026-11-03T09:00:00Z' }], now)).toBe(3);
    expect(mergedHours([{ startedAt: '2026-11-03T10:00:00Z', endedAt: null }], now)).toBe(2);
    expect(mergedHours([], now)).toBe(0);
  });
});

describe('R5a parts and files (F70, F71)', () => {
  it('states the placeholder honestly', () => {
    expect(PARTS_NOTICE).toBe('Parts are listed here for the record. Stock is not tracked yet.');
    expect(NOT_TRACKED).toBe('Not tracked');
  });

  it('marks a failed upload Not attached (retry) and a refused file as refused', () => {
    expect(uploadState(201)).toBe('attached');
    expect(uploadState(200)).toBe('attached');
    expect(uploadState('offline')).toBe('not_attached');
    expect(uploadState(503)).toBe('not_attached');
    expect(uploadState(415)).toBe('refused');
    expect(uploadState(422)).toBe('refused');
    expect(uploadState(413)).toBe('refused');
  });

  it('declares the round form keys once', () => {
    const keys = [WOM_TIME_ADD_FORM, WOM_TIME_CORRECT_FORM, WOM_TIME_ASK_FIX_FORM, WOM_PART_LINE_FORM, WOM_OTHER_COST_FORM, WOM_DOWNTIME_FORM, WOM_ASSET_OUTCOME_FORM, WOM_ASSET_REMOVE_FORM];
    expect(keys).toEqual(['wom-time-add', 'wom-time-correct', 'wom-time-ask-fix', 'wom-part-line', 'wom-other-cost', 'wom-downtime', 'wom-asset-outcome', 'wom-asset-remove']);
    for (const k of keys) expect(WOM_FORM_KEYS).toContain(k);
    expect(new Set(WOM_FORM_KEYS).size).toBe(WOM_FORM_KEYS.length);
  });
});
