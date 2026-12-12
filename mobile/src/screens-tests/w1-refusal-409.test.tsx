// Run 8 WIRING ROUND W1 (QA Engineer, tests first, RED): a 409 business refusal is TERMINAL, never "retried forever"
// (K8-85 item 4; audit rows MOB-24-R8-AC4, MOB-04-AC3). The live half is e2e-mobile/w1-refusal-routing.spec.ts (a real
// closeout on an order sealed meanwhile); this file pins the code-by-code mapping on the REAL queue (createQueue +
// MemoryStore), which the e2e cannot enumerate:
//   409 wo_sealed          -> 'conflict'  (MOB-24-R8-AC4: "409 becomes a conflict ... and the entry is kept")
//   409 insufficient_stock -> 'rejected'  (MOB-04-AC3: "a shortfall case returns rejected"; scr-mob-rejected)
//   409 <any other code>   -> terminal ('rejected' or 'conflict'), never 'queued' / 'needs_attention'
//   409 with NO code       -> stays 'queued' (control: the idempotency in-flight replay, ClientOperations.cs:116 - a
//                             ConflictException carries no code; it IS transient)
// Each terminal move keeps the server's own reason (problem.detail) on the device - in the op's ledger - so the screen
// can show it after a restart (scr-mob-sync Rejected state: "Only 1 was in stock when it was sent.").
import { MemoryStore } from '../store/memory';
import { createQueue } from '../queue';
import { entry, newOp } from '../testing/r2Contract';

async function queueAnswering(status: number, code: string | undefined, detail: string) {
  const store = new MemoryStore();
  await store.open([]);
  const send = jest.fn(async () => ({ kind: 'problem' as const, status, problem: { code, detail } }));
  const q = createQueue({ store, send, now: () => Date.parse('2026-11-13T08:00:00.000Z'), random: () => 0 });
  await q.enqueue(entry('e-1'), newOp('op-1', 'wo-1', 'closeout'));
  return { store, q, send };
}

const Terminal = ['rejected', 'conflict'];

describe('W1: 409 business refusals end in a terminal state with the server\'s reason', () => {
  test('409 wo_sealed (order closed while offline) -> conflict, kept, not retried', async () => {
    const detail = 'This work order is closed, cancelled or declined and cannot be completed again.';
    const { store, q, send } = await queueAnswering(409, 'wo_sealed', detail);
    await q.drainOnce();
    const op = await store.getOp('op-1');
    expect(op?.state).toBe('conflict'); // RED today: 'queued' (queue/index.ts stateForProblem maps only use_addendum)
    expect(op?.lastErrorCode).toBe('wo_sealed');
    await q.drainOnce();
    expect(send).toHaveBeenCalledTimes(1); // a terminal op is never sent again by itself
    expect(JSON.stringify(await store.listLedger('op-1'))).toContain(detail);
  });

  test('409 insufficient_stock (parts shortfall) -> rejected with "Not enough stock" kept', async () => {
    const detail = 'Not enough stock in bin A-3.';
    const { store, q, send } = await queueAnswering(409, 'insufficient_stock', detail);
    await q.drainOnce();
    const op = await store.getOp('op-1');
    expect(op?.state).toBe('rejected'); // RED today: 'queued'
    expect(op?.lastErrorCode).toBe('insufficient_stock');
    await q.drainOnce();
    expect(send).toHaveBeenCalledTimes(1);
    expect(JSON.stringify(await store.listLedger('op-1'))).toContain(detail);
  });

  test.each(['invalid_transition', 'inspection_incomplete', 'failure_required'])('409 %s (any other coded refusal) -> a terminal state, never queued', async (code) => {
    const { store, q } = await queueAnswering(409, code, `refused: ${code}`);
    await q.drainOnce();
    const op = await store.getOp('op-1');
    expect(Terminal).toContain(op?.state); // RED today: 'queued' (retried every backoff, needs_attention after 10)
    expect(JSON.stringify(await store.listLedger('op-1'))).toContain(`refused: ${code}`);
  });

  test('control: a 409 with NO code (idempotency in-flight replay) stays queued and is retried', async () => {
    const { store, q } = await queueAnswering(409, undefined, 'This operation is still being processed. Try again shortly.');
    await q.drainOnce();
    expect((await store.getOp('op-1'))?.state).toBe('queued');
  });
});
