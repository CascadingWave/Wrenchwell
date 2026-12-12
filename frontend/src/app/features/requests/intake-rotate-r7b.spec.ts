import { rq } from '../../core/strings/requests';

/**
 * Run 3 R7b (contract F137; QA, red first): the intake-link Rotate dialog called the reason "Optional", though the server requires
 * it when grace days are above 0 (IntakeLinkService L4, "Give the reason the old link keeps working."). The dialog now says
 * "Reason (required when keeping the old link for a grace period)". Asserted on the strings the dialog renders (rq.intake.reason,
 * rq.intake.reasonHint); the template no longer puts the "Optional" marker on the reason label (structural Run3RoundR7bTests).
 * Also guarded: the grace hint no longer states a fixed maximum (the maximum is rule data intake.rotation_grace_days_max).
 */
type Intake = { reason: string; reasonHint: string; grace: string; graceHint: string };
const s = (rq as unknown as { intake: Intake }).intake;

describe('intake link Rotate dialog reason (Run 3 R7b, F137)', () => {
  it('F137_GivenRotateDialogStrings_WhenRead_ThenReasonSaysRequiredForGracePeriod', () => {
    expect(`${s.reason} ${s.reasonHint}`).toMatch(/required when keeping the old link for a grace period/);
  });

  it('F137_GivenRotateDialogStrings_WhenRead_ThenReasonNotCalledOptional', () => {
    expect(s.reasonHint).not.toMatch(/^Optional\b/);
    expect(s.reason).not.toMatch(/optional/i);
  });

  it('F137_GivenGraceHint_WhenRead_ThenNoFixedMaximumOf30Stated', () => {
    expect(s.graceHint).not.toMatch(/\b30\b/);
  });
});
