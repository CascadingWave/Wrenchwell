/**
 * Run 4 R1c strings of the work order screens (scr-wom-bulk "Change due date", CO-5; the closeout's "set at start", CO-2-AC3). Lazy:
 * imported only by the work order feature chunks, never by core or the shell (the initial bundle is at its budget).
 */
export const w4 = {
  bulk: {
    changeDueDate: 'Change due date', due: 'New due date', dueHint: 'A local date at each work order\'s site.', reason: 'Reason',
    reasonHint: 'Recorded on each work order\'s history.', whyNothing: 'Enter the new due date and a reason first.', whyDate: 'Enter a real new due date first.',
    whyReason: 'Enter a reason first.', result: '{changed} changed, {refused} not changed', resultBody: 'Each order not changed is listed with its reason.',
    resultAll: 'Every selected work order was changed.',
  },
  closeout: { setAtStart: '{mode} (set at start)' },
  /** Run 4 R3b PMS-16 (PM spec 7.9): the finding of an order from a PM cycle, asked on the closeout (no default; "Nothing found" is a value). */
  pmFinding: {
    legend: 'PM finding', hint: 'What the PM check found on this cycle. Choose one; nothing is pre-selected.', nothing: 'Nothing found', minor: 'Minor', major: 'Major',
    required: 'Choose the PM finding: Nothing found, Minor or Major.', note: 'Finding note', noteHint: 'What was found, for the next cycle and the history.',
    followUp: 'A follow-up corrective order will be created when you complete this order.',
  },
  /** Run 4 R5b PMS-24 (Inspections spec 6.3, 10.1; K82, K88): skipping a stop of a route order, with a reason; the order may close with skipped stops. */
  stops: {
    skip: 'Skip stop', skipName: 'Skip stop {name}', title: 'Skip stop', intro: '{name}. The stop is recorded as not applicable with your reason; the order can still be closed.',
    reason: 'Reason', reasonHint: 'Recorded on the line and in the order history.', reasonRequired: 'Give the reason the stop is skipped.', submit: 'Skip stop',
    skipped: 'Skipped: {reason}', countOne: '1 stop skipped', count: '{count} stops skipped', done: 'Stop {name} skipped.',
  },
};
