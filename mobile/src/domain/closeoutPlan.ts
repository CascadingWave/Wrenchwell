// Run 8 R3a MOB-24-R8 (R8-32): the three-tap routine closeout plan - Closeout, Use usual result, Send - with heavy
// detail injected ONLY where the server's rules require it (a required failure code or a self-certification reason
// appears BEFORE Send, with the why stated). The 3-tap count is the Orchestrator's working default, counted from
// the work order screen to the queued state.
export function threeTapPlan(
  template: { defaultFinding: string; defaultWork: string },
  rules: { failureCodeRequired: boolean; selfCertReason: boolean },
): { steps: string[]; why?: string } {
  void template; // the defaults prefill 'use_usual'; the plan shape depends only on the rules
  const steps = ['closeout', 'use_usual'];
  const reasons: string[] = [];
  if (rules.failureCodeRequired) {
    steps.push('failure_code');
    reasons.push('This work order type requires a failure code before it closes.');
  }

  if (rules.selfCertReason) {
    steps.push('self_cert_reason');
    reasons.push('Closing your own work here needs a stated reason (self-certification rule).');
  }

  steps.push('send');
  return reasons.length > 0 ? { steps, why: reasons.join(' ') } : { steps };
}

/** A downloaded checklist step (SyncStep: K8-71 Result is the server's recorded result, "pending" while open). */
export type PlanStep = { id: string; title: string; required: boolean; safety: boolean; result?: string | null };
type PlanOp = { kind: string; path: string; recordKey: string; state: string };

/**
 * W4b (scr-mob-checklist s4 "Required step open", scr-mob-closeout s2 "Blocked"): the REQUIRED steps still open on this
 * device, in checklist order with their 1-based position - a step is entered when the server holds its result or this
 * device holds a step result for it (a safety step: an acknowledgement for the order) that was not withdrawn or refused.
 */
export function openRequiredSteps(steps: PlanStep[], ops: PlanOp[], workOrderId: string): Array<PlanStep & { position: number }> {
  const live = ops.filter(o => o.recordKey === workOrderId && o.state !== 'withdrawn' && o.state !== 'rejected');
  const acknowledged = live.some(o => o.kind === 'safety_ack');
  return steps
    .map((s, i) => ({ ...s, position: i + 1 }))
    .filter(s => s.required)
    .filter(s => {
      if (typeof s.result === 'string' && s.result.length > 0 && s.result !== 'pending') return false; // StepResults.Pending = open
      if (s.safety) return !acknowledged;
      return !live.some(o => o.kind === 'step_result' && o.path.endsWith(`/steps/${s.id}`));
    });
}

/** "1 required step is open" / "<n> required steps are open" (scr-mob-checklist s4). */
export function openStepsWords(n: number): string {
  return n === 1 ? '1 required step is open' : `${n} required steps are open`;
}
