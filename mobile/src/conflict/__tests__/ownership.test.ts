// Run 8 MOB-09-R8 / Addendum 4.5 conflict rules, app side (QA Engineer, tests first, RED until src/conflict exists).
// Contract assumption M5 in src/testing/r2Contract.ts. Red reason today: "not implemented: ../conflict/ownership arrives
// in R2 (MOB-09-R8)" (and "../queue ... (MOB-07)" for the problem mapping).
import { load, newOp, type OwnershipModule, type QueueModule } from '../../testing/r2Contract';
import type { QueueOp } from '../../store/types';

const O = () => load<OwnershipModule>('../conflict/ownership', 'MOB-09-R8');
const Q = () => load<QueueModule>('../queue', 'MOB-07');

/** The map as served in GET /mobile/config (A13 in R8Support.cs): rule data, not code (D11). */
const ServedMap = {
  technician: ['time', 'notes', 'photos', 'readings', 'step_results', 'completion', 'signatures', 'part_usage'],
  office: ['assignment', 'priority', 'schedule', 'due_date', 'site', 'asset', 'work_type'],
};

function op(over: Partial<QueueOp> = {}): QueueOp & { resubmits?: number } {
  return { ...newOp('op-k', 'wo-1', 'step_result'), seq: 1, state: 'conflict', attempts: 1, body: { result: 'passed', rowVersion: 4 }, ...over };
}

test('ownership comes from the served map: technician facts, office fields, anything else unknown', () => {
  const { ownerOf } = O();
  expect(ownerOf('time', ServedMap)).toBe('technician');
  expect(ownerOf('signatures', ServedMap)).toBe('technician');
  expect(ownerOf('priority', ServedMap)).toBe('office');
  expect(ownerOf('assignment', ServedMap)).toBe('office');
  expect(ownerOf('mystery_field', ServedMap)).toBe('unknown');
});

test('MOB-09-R8-AC1: an office-owned change produces the one-line notice with who, when and the value', () => {
  expect(O().officeNotice('priority', 'High', '14:05')).toBe('Priority changed by the planner at 14:05: High');
});

test('MR8-18-AC1: keep mine resubmits with the CURRENT rowVersion and the reason, recorded as a correction', () => {
  const next = O().keepMine(op(), 6, 'Belt re-tensioned and checked');
  expect(next.state).toBe('queued');
  expect((next.body as { rowVersion: number }).rowVersion).toBe(6);
  expect(JSON.stringify(next.body)).toContain('Belt re-tensioned and checked');
  expect(next.resubmits).toBe(1);
  expect(next.opId).toBe('op-k'); // the same entry, never a second record
});

test('OS6: after 3 keep-mine resubmits the next one parks the op as needs_attention instead of looping', () => {
  const { keepMine, MaxKeepMine } = O();
  expect(MaxKeepMine).toBe(3);
  let current = op();
  for (let i = 0; i < 3; i++) current = { ...keepMine(current, 6 + i, 'retry ' + i), state: 'conflict' };
  const parked = keepMine(current, 10, 'one more');
  expect(parked.state).toBe('needs_attention');
});

test('keep mine needs a reason (a correction without a reason is not allowed)', () => {
  expect(() => O().keepMine(op(), 6, '  ')).toThrow();
});

test('MOB-09-R8-AC4: a closed-while-offline answer (409 use_addendum) is a conflict, never an automatic addendum', () => {
  expect(Q().stateForProblem(409, 'use_addendum')).toBe('conflict');
  expect(Q().stateForProblem(412)).toBe('conflict'); // MOB-09-R8-AC3: stale rowVersion, not auto-resubmitted
});
