import {
  ADDENDA_HEADING, ADDENDUM_LABEL, COMMENTS_AFTER_CLOSING, COMMENT_LABEL, NOT_CREATED, NOT_SENT, REGULATED_ADDENDA_ONLY, RETENTION_HELD, RETENTION_KEPT, TARGET_KINDS,
  addendumBody, addendumLine, askFixRoute, correctionBody, followUpBody, laborRateBody, rateInForce, reopenBody, reopenState, retentionLabel,
} from './models-r6b';

/**
 * Run 3 R6b frontend helpers (QA, red first; contract F105-F112). Expected exports of features/work-orders/models-r6b.ts (QA proposal, pure
 * functions; the Developer rules at Gate 3). API shapes: backend tests Run3/R6bQa.cs H1-H10.
 *   ADDENDUM_LABEL = 'Addendum'; COMMENT_LABEL = 'Comment (not an addendum)'; COMMENTS_AFTER_CLOSING = 'Comments after closing - not a correction';
 *   ADDENDA_HEADING = 'Addenda'; REGULATED_ADDENDA_ONLY = 'Regulated records take addenda only'; RETENTION_HELD = 'Retention: held';
 *   RETENTION_KEPT = 'Retention: kept'; NOT_SENT = 'Not sent'; NOT_CREATED = 'Not created'
 *   TARGET_KINDS = ['field', 'time_entry', 'step', 'attachment', 'cost', 'other'] (spec 4)
 *   addendumBody(form: { reason, targetKind, targetId, fieldName, newValue, body, costImpactNote }, correctionRequestId?: string | null)
 *       -> { reason, targetKind, targetId, fieldName, newValue, body, costImpactNote, correctionRequestId, signature: null } - blank text -> null,
 *          text trimmed; NEVER an oldValue (the server reads it from the record, H1)
 *   addendumLine(a: { seq, createdByName, recordedAt or occurredAt, reason, fieldName?, oldValue?, newValue?, body? }) -> string:
 *       'Addendum 2 by Sam Supervisor on 2026-10-23. Reason: wrong part. Correction: belt B-88 (was B-80).' (date = first 10 chars of the time;
 *       the "Correction:" part uses newValue and "(was oldValue)" when both exist, else the body; nothing for absent parts)
 *   correctionBody(targetKind, targetId: string | null, reason: string, requestedValue: string | null) -> { targetKind, targetId, reason, requestedValue } (trimmed; blank -> null)
 *   askFixRoute(orderStatus: string): 'correction_request' | 'time_correction' - F107: closed -> correction_request; any other status -> time_correction
 *   reopenState(v: { status: string; sealedRegulated?: boolean | null; lastClosedAt?: string | null; reopenWindowDays: number; mayReopen?: boolean | null }, now: Date)
 *       -> { mode: 'not_closed' | 'regulated' | 'expired' | 'denied' | 'allowed'; daysLeft: number; lastAllowed: string | null; reason: string | null }
 *          order: not_closed (status not closed), regulated (reason REGULATED_ADDENDA_ONLY, no reopen), denied (mayReopen false), expired (now past
 *          lastClosedAt + window; lastAllowed yyyy-MM-dd), allowed (daysLeft = whole days left, floor, never below 0; lastAllowed set)
 *   reopenBody(reason: string, rowVersion: number) -> { reason (trimmed), rowVersion }
 *   followUpBody(clientId: string, title: string, description: string, priorityId: string | null) -> { clientId, title, description, priorityId } (blank -> null)
 *   retentionLabel(r: { status?: string | null; legalHold?: boolean | null } | null) -> RETENTION_HELD when held or legalHold, RETENTION_KEPT otherwise; '' when not loaded
 *   laborRateBody(roleId: string, rate: string, effectiveFrom: string) -> { roleId, ratePerHourUsd: number, effectiveFrom } ; ratePerHourUsd NaN-safe: blank -> null
 *   rateInForce(versions: { roleId: string; ratePerHourUsd: number; effectiveFrom: string }[], roleId: string, on: string) -> number | null
 *       - the newest version of the role whose effectiveFrom <= on (yyyy-MM-dd), null when none (never 0)
 */
describe('R6b labels (F112, WOM-64-AC4, spec 9.2 rules 3-4)', () => {
  it('uses the words of the contract on screen and print', () => {
    expect(ADDENDUM_LABEL).toBe('Addendum');
    expect(COMMENT_LABEL).toBe('Comment (not an addendum)');
    expect(COMMENTS_AFTER_CLOSING).toBe('Comments after closing - not a correction');
    expect(ADDENDA_HEADING).toBe('Addenda');
    expect(REGULATED_ADDENDA_ONLY).toBe('Regulated records take addenda only');
  });

  it('describes an addendum line with seq, who, when, why and what changed', () => {
    const line = addendumLine({ seq: 2, createdByName: 'Sam Supervisor', recordedAt: '2026-10-23T10:12:00Z', reason: 'wrong part number recorded', fieldName: 'part',
      oldValue: 'B-80', newValue: 'B-88' });
    expect(line).toContain('Addendum 2');
    expect(line).toContain('Sam Supervisor');
    expect(line).toContain('2026-10-23');
    expect(line).toContain('Reason: wrong part number recorded');
    expect(line).toContain('B-88 (was B-80)');
  });

  it('falls back to the body when no value changed and never prints "undefined" or "null"', () => {
    const line = addendumLine({ seq: 1, createdByName: 'Pat Planner', occurredAt: '2026-10-24T08:00:00Z', reason: 'Photo missing', body: 'After photo added' });
    expect(line).toContain('After photo added');
    expect(line).not.toMatch(/undefined|null|\(was/);
  });
});

describe('R6b addendum form (F105, WOM-30-AC1)', () => {
  it('lists the six target kinds of spec 4', () => {
    expect([...TARGET_KINDS]).toEqual(['field', 'time_entry', 'step', 'attachment', 'cost', 'other']);
  });

  it('sends blank text as null, trims, links a filed request and never sends an old value', () => {
    const body = addendumBody({ reason: '  Wrong part number  ', targetKind: 'field', targetId: 'W1', fieldName: 'title', newValue: ' Pump 3 ', body: '  ', costImpactNote: '' }, 'CR1');
    expect(body).toEqual({
      reason: 'Wrong part number', targetKind: 'field', targetId: 'W1', fieldName: 'title', newValue: 'Pump 3', body: null, costImpactNote: null, correctionRequestId: 'CR1',
      signature: null,
    });
    expect(Object.keys(body)).not.toContain('oldValue');
    expect(addendumBody({ reason: 'x', targetKind: 'other', targetId: null, fieldName: '', newValue: '', body: 'b', costImpactNote: '' }).correctionRequestId).toBeNull();
  });
});

describe('R6b correction requests (F107, WOM-30-AC5)', () => {
  it('routes Ask for a fix by status: Closed makes a correction request, an open order the R5a time correction', () => {
    expect(askFixRoute('closed')).toBe('correction_request');
    expect(askFixRoute('in_progress')).toBe('time_correction');
    expect(askFixRoute('completed')).toBe('time_correction');
  });

  it('keeps the requested value next to the reason and trims', () => {
    expect(correctionBody('time_entry', 'T1', ' I entered 2 h ', ' 1.5 ')).toEqual({ targetKind: 'time_entry', targetId: 'T1', reason: 'I entered 2 h', requestedValue: '1.5' });
    expect(correctionBody('other', null, 'Finding wrong', '  ').requestedValue).toBeNull();
    expect(NOT_SENT).toBe('Not sent');
  });
});

describe('R6b reopen (F108, WOM-31)', () => {
  const closedAt = '2026-10-21T15:40:00Z';

  it('offers reopen inside the window with whole days left and the last allowed date', () => {
    const s = reopenState({ status: 'closed', sealedRegulated: false, lastClosedAt: closedAt, reopenWindowDays: 7, mayReopen: true }, new Date('2026-10-23T15:40:00Z'));
    expect(s.mode).toBe('allowed');
    expect(s.daysLeft).toBe(5);
    expect(s.lastAllowed).toBe('2026-10-28');
  });

  it('refuses a regulated record with the words, whatever the window', () => {
    const s = reopenState({ status: 'closed', sealedRegulated: true, lastClosedAt: closedAt, reopenWindowDays: 7, mayReopen: true }, new Date('2026-10-22T00:00:00Z'));
    expect(s.mode).toBe('regulated');
    expect(s.reason).toBe(REGULATED_ADDENDA_ONLY);
  });

  it('shows the window expired with the date, never negative days', () => {
    const s = reopenState({ status: 'closed', sealedRegulated: false, lastClosedAt: closedAt, reopenWindowDays: 7, mayReopen: true }, new Date('2026-11-03T09:00:00Z'));
    expect(s.mode).toBe('expired');
    expect(s.daysLeft).toBe(0);
    expect(s.lastAllowed).toBe('2026-10-28');
  });

  it('reads the window from the setting, not a fixed 7', () => {
    const s = reopenState({ status: 'closed', sealedRegulated: false, lastClosedAt: closedAt, reopenWindowDays: 14, mayReopen: true }, new Date('2026-11-03T09:00:00Z'));
    expect(s.mode).toBe('allowed');
    expect(s.lastAllowed).toBe('2026-11-04');
  });

  it('hides reopen without the permission and on an order that is not Closed', () => {
    expect(reopenState({ status: 'closed', sealedRegulated: false, lastClosedAt: closedAt, reopenWindowDays: 7, mayReopen: false }, new Date('2026-10-22T00:00:00Z')).mode).toBe('denied');
    expect(reopenState({ status: 'in_progress', lastClosedAt: null, reopenWindowDays: 7, mayReopen: true }, new Date('2026-10-22T00:00:00Z')).mode).toBe('not_closed');
  });

  it('sends a trimmed reason with the row version', () => {
    expect(reopenBody('  Leak returned  ', 4)).toEqual({ reason: 'Leak returned', rowVersion: 4 });
  });
});

describe('R6b follow-up (F109, WOM-32)', () => {
  it('sends the client id once and blanks as null (the server fills title and description)', () => {
    expect(followUpBody('c-1', '  ', '', null)).toEqual({ clientId: 'c-1', title: null, description: null, priorityId: null });
    expect(followUpBody('c-1', ' Order a belt ', ' B-88 ', 'P1')).toEqual({ clientId: 'c-1', title: 'Order a belt', description: 'B-88', priorityId: 'P1' });
    expect(NOT_CREATED).toBe('Not created');
  });
});

describe('R6b retention banner (F110, WOM-49-AC5)', () => {
  it('says held or kept and nothing before it loads', () => {
    expect(retentionLabel({ status: 'held', legalHold: true })).toBe(RETENTION_HELD);
    expect(retentionLabel({ status: 'kept', legalHold: true })).toBe('Retention: held');
    expect(retentionLabel({ status: 'kept', legalHold: false })).toBe(RETENTION_KEPT);
    expect(RETENTION_KEPT).toBe('Retention: kept');
    expect(retentionLabel(null)).toBe('');
  });
});

describe('R6b labour rates (F111, WOM-18-AC2)', () => {
  const versions = [
    { roleId: 'TEC', ratePerHourUsd: 40, effectiveFrom: '2025-11-03' },
    { roleId: 'TEC', ratePerHourUsd: 50, effectiveFrom: '2026-11-03' },
    { roleId: 'SUP', ratePerHourUsd: 60, effectiveFrom: '2026-01-01' },
  ];

  it('takes the version in force on the date (a later version never rewrites an earlier date)', () => {
    expect(rateInForce(versions, 'TEC', '2026-11-02')).toBe(40);
    expect(rateInForce(versions, 'TEC', '2026-11-03')).toBe(50);
    expect(rateInForce(versions, 'SUP', '2025-12-31')).toBeNull();
    expect(rateInForce(versions, 'PLN', '2026-11-03')).toBeNull();
  });

  it('builds a new version body; a blank rate is null, never 0', () => {
    expect(laborRateBody('TEC', '42.50', '2026-11-03')).toEqual({ roleId: 'TEC', ratePerHourUsd: 42.5, effectiveFrom: '2026-11-03' });
    expect(laborRateBody('TEC', '  ', '2026-11-03').ratePerHourUsd).toBeNull();
  });
});
