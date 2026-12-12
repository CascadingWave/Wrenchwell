/**
 * Run 13 Gate 4, Developer self-review round 1 (CR1-3; FLT-42 warn mode): the reason a verifier or a self-certifying completer gives when
 * the vehicle returns to service with overdue regulated items. Lazy: imported only by the verify and closeout screens. The field is shown
 * only after the server answers 409 overdue_regulated_reason_required; the server's sentence (the items and the length) is shown with it.
 */
export const OVERDUE_REASON_REQUIRED = 'overdue_regulated_reason_required';

export const wcr1 = {
  overdue: {
    legend: 'Overdue regulated items',
    label: 'Reason for returning with overdue regulated items',
    asked: 'Regulated items are overdue. Give the reason for the return.',
    required: 'Give the reason for the return.',
  },
};

/** The body field of the reason once asked: {} before the server asks, null when asked and still empty, else the trimmed reason. */
export function overdueReasonField(asked: boolean, reason: string): { overdueRegulatedReason?: string } | null {
  if (!asked) return {};
  const r = reason.trim();
  return r ? { overdueRegulatedReason: r } : null;
}
