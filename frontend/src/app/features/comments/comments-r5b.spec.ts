import { WRQ_COMMENT_FORM } from '../requests/form-keys';
import {
  CMT_THREAD_FORM, MENTION_REFUSED, SEALED_NOTE, canEdit, commentBody, confirmSteps, editMinutesLeft, failureKind, hiddenLine, mentionQuery, visibilityLabel,
} from './models-r5b';

/**
 * Run 3 R5b frontend helpers of the shared scr-cmt-thread component (QA, red first; contract F76-F81, "Frontend"). Expected exports of
 * features/comments/models-r5b.ts (QA proposal, pure functions, lazily loaded with the thread; the Developer rules at Gate 3):
 *   CMT_THREAD_FORM = 'cmt-thread' (the same value as requests/form-keys WRQ_COMMENT_FORM; one key for the thread composer)
 *   SEALED_NOTE = 'Comments do not change the record. To correct it, add an addendum.'   (F80; no link until R6)
 *   MENTION_REFUSED = 'One or more people you mentioned cannot be notified about this record' (F77, shown as returned)
 *   visibilityLabel(v: 'internal' | 'requester'): 'Internal' | 'Visible to requester'     (words, never a colour alone)
 *   mentionQuery(text: string, caret: number): string | null - the text typed after the last '@' before the caret (the typeahead
 *       query) when it has at least 2 non-blank characters and no line break; otherwise null (no request is sent)
 *   editMinutesLeft(postedAt: string, now: Date, windowMinutes: number): number - whole minutes left, rounded up; 0 when closed
 *   canEdit(c: { mine: boolean; status: 'posted' | 'hidden'; afterSeal: boolean; postedAt: string }, now: Date, windowMinutes: number): boolean
 *   hiddenLine(c: { hiddenByName: string; hiddenAt: string; hideReason: string }): string - starts 'Comment hidden by <name>' and
 *       carries the reason (spec 4: "Comment hidden by <name>, <time>, <reason>")
 *   confirmSteps(visibility: 'internal' | 'requester', safetyFlagged: boolean): 0 | 1 | 2 - internal none; visible one confirm;
 *       visible on a safety-flagged subject a second confirm (WOM-60-AC2)
 *   commentBody(f: { id: string; text: string; visibility: 'internal' | 'requester'; mentions: { kind: 'user' | 'role'; id: string; label: string }[];
 *       attachmentIds: string[]; confirmedSafety: boolean }) -> { id, body (trimmed), visibility, mentions: [{ kind, id }] (ids only,
 *       never the display label), attachmentIds, confirmSafety (true only for a confirmed visible comment) }
 *   failureKind(status: number | 'offline'): 'retry' | 'rate_limited' | 'refused' - offline, 0 and 5xx keep the text with
 *       "Not saved" and Retry (WOM-57-AC2); 429 says when to retry; 4xx refusals show the server's message
 */
describe('R5b comment thread keys and copy (F76, F77, F80)', () => {
  it('uses one form key for the thread composer', () => {
    expect(CMT_THREAD_FORM).toBe('cmt-thread');
    expect(CMT_THREAD_FORM).toBe(WRQ_COMMENT_FORM);
  });

  it('carries the sealed-record sentence and the generic mention refusal', () => {
    expect(SEALED_NOTE).toBe('Comments do not change the record. To correct it, add an addendum.');
    expect(MENTION_REFUSED).toBe('One or more people you mentioned cannot be notified about this record');
  });

  it('labels visibility in words', () => {
    expect(visibilityLabel('internal')).toBe('Internal');
    expect(visibilityLabel('requester')).toBe('Visible to requester');
  });
});

describe('R5b mentions (F77, WOM-58)', () => {
  it('queries the typeahead only from two characters after @', () => {
    expect(mentionQuery('Can you check, @Sa', 18)).toBe('Sa');
    expect(mentionQuery('Can you check, @S', 17)).toBeNull();
    expect(mentionQuery('No mention here', 15)).toBeNull();
    expect(mentionQuery('@Sam Supervisor', 15)).toBe('Sam Supervisor');
    expect(mentionQuery('@Sam\nnext line', 14)).toBeNull();
    expect(mentionQuery('first @Pat then @Sa', 19)).toBe('Sa');
  });

  it('sends mention ids, never display names', () => {
    const body = commentBody({
      id: '0190a000-0000-7000-8000-000000000001', text: '  @Sam Supervisor check the panel  ', visibility: 'internal',
      mentions: [{ kind: 'user', id: 'u1', label: 'Sam Supervisor' }, { kind: 'role', id: 'r1', label: 'Electrical team' }], attachmentIds: ['f1'], confirmedSafety: false,
    });
    expect(body).toEqual({
      id: '0190a000-0000-7000-8000-000000000001', body: '@Sam Supervisor check the panel', visibility: 'internal',
      mentions: [{ kind: 'user', id: 'u1' }, { kind: 'role', id: 'r1' }], attachmentIds: ['f1'], confirmSafety: false,
    });
    expect(JSON.stringify(body.mentions)).not.toContain('Electrical team');
  });
});

describe('R5b visibility (F78, WOM-60)', () => {
  it('asks once for visible, twice on a safety-flagged subject, never for internal', () => {
    expect(confirmSteps('internal', false)).toBe(0);
    expect(confirmSteps('internal', true)).toBe(0);
    expect(confirmSteps('requester', false)).toBe(1);
    expect(confirmSteps('requester', true)).toBe(2);
  });

  it('sends confirmSafety only for a confirmed visible comment', () => {
    const base = { id: 'c1', text: 'On our way', mentions: [], attachmentIds: [] };
    expect(commentBody({ ...base, visibility: 'requester', confirmedSafety: true }).confirmSafety).toBe(true);
    expect(commentBody({ ...base, visibility: 'internal', confirmedSafety: true }).confirmSafety).toBe(false);
  });
});

describe('R5b edit window and hidden comments (F76, WOM-59, WOM-64)', () => {
  const posted = '2026-11-03T09:00:00Z';

  it('shows the minutes left and closes after the window', () => {
    expect(editMinutesLeft(posted, new Date('2026-11-03T09:00:00Z'), 15)).toBe(15);
    expect(editMinutesLeft(posted, new Date('2026-11-03T09:14:30Z'), 15)).toBe(1);
    expect(editMinutesLeft(posted, new Date('2026-11-03T09:15:01Z'), 15)).toBe(0);
    expect(editMinutesLeft(posted, new Date('2026-11-03T10:00:00Z'), 60)).toBe(0);
  });

  it('offers Edit only to the author, inside the window, not hidden, not after close', () => {
    const now = new Date('2026-11-03T09:05:00Z');
    const mine = { mine: true, status: 'posted' as const, afterSeal: false, postedAt: posted };
    expect(canEdit(mine, now, 15)).toBe(true);
    expect(canEdit({ ...mine, mine: false }, now, 15)).toBe(false);
    expect(canEdit({ ...mine, status: 'hidden' }, now, 15)).toBe(false);
    expect(canEdit({ ...mine, afterSeal: true }, now, 15)).toBe(false);
    expect(canEdit(mine, new Date('2026-11-03T09:16:00Z'), 15)).toBe(false);
  });

  it('words a hidden comment with who and why, without its text', () => {
    const line = hiddenLine({ hiddenByName: 'Avery Admin', hiddenAt: '2026-11-03T12:10:00Z', hideReason: 'Contained personal contact details' });
    expect(line.startsWith('Comment hidden by Avery Admin')).toBe(true);
    expect(line).toContain('Contained personal contact details');
  });
});

describe('R5b post failures (WOM-57-AC2, WOM-59-AC5)', () => {
  it('keeps the text with Retry on a lost connection or server failure', () => {
    expect(failureKind('offline')).toBe('retry');
    expect(failureKind(0)).toBe('retry');
    expect(failureKind(503)).toBe('retry');
    expect(failureKind(429)).toBe('rate_limited');
    expect(failureKind(422)).toBe('refused');
    expect(failureKind(409)).toBe('refused');
    expect(failureKind(412)).toBe('refused');
  });
});
