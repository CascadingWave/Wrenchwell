// Run 8 R3a MOB-24-R8 fast routine closeout (QA Engineer, tests first, RED until src/domain/closeoutPlan exists).
// Contract P8 in src/testing/r3Contract.ts. R8-32: 3 taps from the work order screen to the queued state is the
// Orchestrator working default. Red reason today: "not implemented: ../closeoutPlan arrives in R3 (MOB-24-R8)".
import { load, type CloseoutPlanModule } from '../../testing/r3Contract';

const C = () => load<CloseoutPlanModule>('../domain/closeoutPlan', 'MOB-24-R8');

const template = { defaultFinding: 'No defect found', defaultWork: 'Routine PM completed' };

describe('MOB-24-R8-AC1 three taps for a routine closeout', () => {
  test('nothing extra required: the plan is EXACTLY Closeout, Use usual result, Send - 3 taps', () => {
    const plan = C().threeTapPlan(template, { failureCodeRequired: false, selfCertReason: false });
    expect(plan.steps).toEqual(['closeout', 'use_usual', 'send']);
    expect(plan.steps).toHaveLength(3); // the R8-32 working default, counted to the queued state
  });
});

describe('MOB-24-R8-AC2 heavy detail only where the server rules require it', () => {
  test('a required failure code injects a failure_code step BEFORE send, with a why-text', () => {
    const plan = C().threeTapPlan(template, { failureCodeRequired: true, selfCertReason: false });
    expect(plan.steps.indexOf('failure_code')).toBeGreaterThan(-1);
    expect(plan.steps.indexOf('failure_code')).toBeLessThan(plan.steps.indexOf('send'));
    expect(plan.steps[0]).toBe('closeout');
    expect(plan.why).toBeTruthy(); // the screen says why the extra step appeared
  });

  test('a self-certification reason injects its own step before send', () => {
    const plan = C().threeTapPlan(template, { failureCodeRequired: false, selfCertReason: true });
    expect(plan.steps.indexOf('self_cert_reason')).toBeGreaterThan(-1);
    expect(plan.steps.indexOf('self_cert_reason')).toBeLessThan(plan.steps.indexOf('send'));
  });

  test('both rules: both steps appear, each before send, and the routine trio is still the spine', () => {
    const plan = C().threeTapPlan(template, { failureCodeRequired: true, selfCertReason: true });
    for (const s of ['closeout', 'use_usual', 'failure_code', 'self_cert_reason', 'send']) {
      expect(plan.steps).toContain(s);
    }
    expect(plan.steps[plan.steps.length - 1]).toBe('send');
  });
});
