// Run 8 GATE 4 FIX ROUND W6-F (QA Engineer, tests first, RED): K8-108 "NEW from #2's check" (verify_882af6a #2, adjacent finding).
// buildPreuseSubmitOp (ops/builders.ts ~:139-146) sends lateReason only when the SCREEN judged the check late at save time; every
// other occurredAt builder rides the OfflineLate default (builders.ts:47-51: "every offline op ... is LATE at sync by
// construction"). A pre-use check saved offline inside the margin and sent after it is refused 422 (late_reason_required,
// InspectionService.cs ~:990) on its FIRST send - "Not accepted", Edit and resend (K8-97).
// REAL: ops/builders. FAKED: expo-secure-store / expo-device (the session module loads them; no network is touched).
// CONTRACT (for the implementer): buildPreuseSubmitOp sends `lateReason: o.lateReason ?? OfflineLate` like buildStepResultOp /
// buildSafetyAckOp / buildCloseoutOp; the operator's own reason, when given, is sent as typed. The server ignores the reason when
// the check turns out not to be late (M209: late ? reason : null).
jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async () => null),
  setItemAsync: jest.fn(async () => undefined),
  deleteItemAsync: jest.fn(async () => undefined),
}));
jest.mock('expo-device', () => ({ __esModule: true, modelName: 'Pixel 9', osVersion: '16' }), { virtual: true });

// eslint-disable-next-line import/first
import { buildPreuseSubmitOp, buildSafetyAckOp, OfflineLate } from '../ops/builders';

const Cycle = '01a1d6fa-0000-7000-8000-0000000000c1';
const results = [{ stepId: 's1', label: 'Horn works', result: 'pass' }, { stepId: 's2', label: 'Forks free of cracks', result: 'pass' }];

describe('W6f: a pre-use check saved offline carries the default late reason like every other op', () => {
  test('saved on time (no reason from the screen) -> the op body carries OfflineLate', () => {
    const occurredAt = new Date().toISOString();
    const op = buildPreuseSubmitOp(Cycle, { results, occurredAt });
    expect((op.body as { lateReason?: string }).lateReason).toBe(OfflineLate); // RED today: absent -> 422 when sent after the margin
    expect((buildSafetyAckOp('wo-1', { occurredAt }).body as { lateReason?: string }).lateReason).toBe(OfflineLate); // control: the other builders do
  });

  test('control: the operator\'s own late reason is sent as typed', () => {
    const op = buildPreuseSubmitOp(Cycle, { results, occurredAt: new Date(Date.now() - 3_600_000).toISOString(), lateReason: 'No signal in the yard' });
    expect((op.body as { lateReason?: string }).lateReason).toBe('No signal in the yard');
  });
});
