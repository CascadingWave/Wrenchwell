// Run 8 R2 review fix round 3 (QA Engineer, tests-first, RED): verify_48f3a92.md findings 6 and 7 - the queue and
// keep-mine contracts the Developer fixed for this round (names FIXED):
//   #6: keepMine over the limit answers state 'needs_attention' AND lastErrorCode 'resubmit_limit'; drainOnce never
//       picks a needs_attention op whose lastErrorCode is 'resubmit_limit' (a 5xx-flagged needs_attention op is
//       still retried, SQ-5) - the park is real, not advisory (OS6: never a loop).
//   #7: on a 412/409 problem whose problem.current exists, the queue writes the conflict LEDGER row with
//       detail = JSON containing "current" (parseable, current.rowVersion inside) - the server's value survives to
//       the conflict screen (C3: both values shown).
import { MemoryStore } from '../../store/memory';
import { createQueue, type SendResult } from '../index';
import { keepMine, MaxKeepMine } from '../../conflict/ownership';
import { entry, newOp } from '../../testing/r2Contract';
import type { QueueOp } from '../../store/types';

async function storeAsync() {
  const store = new MemoryStore();
  await store.open([]);
  return store;
}

function opRow(opId: string, state: QueueOp['state'], lastErrorCode?: string): QueueOp {
  return { ...newOp(opId, 'wo-' + opId), seq: 1, state, attempts: 4, lastErrorCode };
}

describe('F48-6: the keep-mine limit parks the op OUT of the drain set', () => {
  test('keepMine past MaxKeepMine answers needs_attention WITH lastErrorCode resubmit_limit', () => {
    const op = { ...opRow('op-k1', 'conflict'), resubmits: MaxKeepMine };
    const parked = keepMine(op, 9, 'The belt really was retightened.');
    expect(parked.state).toBe('needs_attention');
    // RED today: keepMine leaves lastErrorCode untouched, so the park is indistinguishable from a 5xx flag
    expect(parked.lastErrorCode).toBe('resubmit_limit');
  });

  test('drainOnce skips a needs_attention op parked with resubmit_limit (no 412 loop)', async () => {
    const store = await storeAsync();
    const sent: string[] = [];
    const q = createQueue({ store, send: async op => { sent.push(op.opId); return { kind: 'ok', status: 200 }; } });
    await store.saveEntry(entry('e-parked'), opRow('op-parked', 'needs_attention', 'resubmit_limit'),
      { opId: 'op-parked', at: '2026-11-12T08:00:00Z', fromState: 'conflict', toState: 'needs_attention' });

    await q.drainOnce();
    // RED today: Sendable includes every needs_attention op, so the parked op is resent and loops through 412
    expect(sent).not.toContain('op-parked');
    expect((await store.getOp('op-parked'))?.state).toBe('needs_attention'); // still visible, never dropped
  });

  test('a 5xx-flagged needs_attention op is still retried (SQ-5 stands)', async () => {
    const store = await storeAsync();
    const sent: string[] = [];
    const q = createQueue({ store, send: async op => { sent.push(op.opId); return { kind: 'ok', status: 200 }; } });
    await store.saveEntry(entry('e-5xx'), opRow('op-5xx', 'needs_attention', '503'),
      { opId: 'op-5xx', at: '2026-11-12T08:00:00Z', fromState: 'queued', toState: 'needs_attention' });

    await q.drainOnce();
    expect(sent).toContain('op-5xx');
  });
});

describe('F48-7: a 412/409 with problem.current persists the server value in the conflict ledger row', () => {
  const current = { rowVersion: 7, result: 'failed', changedBy: 'Pat Planner', changedAt: '2026-11-12T07:55:00Z' };

  async function conflictDetailAsync(sendResult: SendResult): Promise<string | undefined> {
    const store = await storeAsync();
    const q = createQueue({ store, send: async () => sendResult });
    await q.enqueue(entry('e-c'), newOp('op-c'));
    await q.drainOnce();
    expect((await store.getOp('op-c'))?.state).toBe('conflict');
    const row = (await store.listLedger('op-c')).find(l => l.toState === 'conflict');
    expect(row).toBeDefined();
    return row?.detail;
  }

  test('412 stale_row_version: the ledger detail is JSON carrying current (rowVersion inside)', async () => {
    const detail = await conflictDetailAsync({
      kind: 'problem', status: 412, problem: { code: 'stale_row_version', current },
    });
    // RED today: the queue drops problem.current and the ledger row has no detail at all
    expect(detail).toBeDefined();
    expect(detail).toContain('current');
    const parsed = JSON.parse(detail!) as { current?: { rowVersion?: number } };
    expect(parsed.current?.rowVersion).toBe(7);
  });

  test('409 use_addendum with current: the server value is kept the same way', async () => {
    const detail = await conflictDetailAsync({
      kind: 'problem', status: 409, problem: { code: 'use_addendum', current },
    });
    expect(detail).toBeDefined();
    const parsed = JSON.parse(detail!) as { current?: { rowVersion?: number } };
    expect(parsed.current?.rowVersion).toBe(7);
  });
});
