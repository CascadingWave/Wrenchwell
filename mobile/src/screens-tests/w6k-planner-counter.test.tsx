// Run 8 K8-119 #1 companion (Developer, DISCLOSED new test, written red first): conflict/planner.ts readDecisionsAsync moved a
// decided conflict op to withdrawn with store.updateOp directly - the same bypass as the quarantine accept (#1): the queue's
// cached counters.active (read only by the enqueue hard stop, QueueHardStopAt 5000) stayed one too high per decision.
// REAL: conflict/planner, queue (createQueue + its counters), MemoryStore, auth/session client() + api/client. FAKED (device
// seams): the network (global fetch) and expo-secure-store.
// CONTRACT: readDecisionsAsync(store, queue) settles a decided op THROUGH the queue, so the hard stop refuses exactly at 5000.
import { MemoryStore } from '../store/memory';
import { createQueue, QueueFullError, QueueHardStopAt, type SendResult } from '../queue';
import { readDecisionsAsync, RaisedCollection, type Raised } from '../conflict/planner';
import { entry, newOp } from '../testing/r2Contract';
import type { QueueOp } from '../store/types';

jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async () => null),
  setItemAsync: jest.fn(async () => undefined),
  deleteItemAsync: jest.fn(async () => undefined),
}));

(globalThis as { fetch: unknown }).fetch = (async (url: RequestInfo | URL) => {
  const u = String(url);
  const items = u.endsWith('/api/v1/mobile/sync/conflicts')
    ? [{ id: 'c-1', recordId: 'rk-c-1', field: 'hours', status: 'resolved_server', decision: 'keep_theirs', resolvedAt: '2026-11-14T07:30:00.000Z', resolutionReason: 'Office value stands' }]
    : [];
  return new Response(JSON.stringify({ items }), { status: 200, headers: { 'Content-Type': 'application/json' } });
}) as typeof fetch;

const offlineSend = async (): Promise<SendResult> => ({ kind: 'network', error: 'offline' });

async function seedOpAsync(store: MemoryStore, opId: string, state: QueueOp['state']): Promise<void> {
  const op: QueueOp = { ...newOp(opId, `rk-${opId}`), seq: 1, state, attempts: state === 'conflict' ? 1 : 0 };
  await store.saveEntry(entry(`e-${opId}`), op, { opId, at: '2026-11-14T07:00:00.000Z', fromState: 'new', toState: state });
}

test('K8-119 #1 (planner): a decided conflict leaves the queue\'s active count true - refused exactly at 5000', async () => {
  const store = new MemoryStore();
  await store.open([]);
  const queue = createQueue({ store, send: offlineSend });
  for (let i = 0; i < QueueHardStopAt - 3; i++) await seedOpAsync(store, `f-${i}`, 'queued'); // 4997 queued
  await seedOpAsync(store, 'c-1', 'conflict'); // 4998 active
  const raised: Raised = { opId: 'c-1', conflictId: 'c-1', recordKey: 'rk-c-1', field: 'hours', raisedAt: '2026-11-14T07:10:00.000Z' };
  await store.put({ collection: RaisedCollection, id: 'c-1', value: raised, updatedAt: raised.raisedAt });
  await queue.enqueue(entry('n-0'), newOp('n-0', 'rk-n-0')); // seeds the counters: 4999 active

  expect(await (readDecisionsAsync as (...a: unknown[]) => Promise<number>)(store, queue)).toBe(1);
  expect((await store.getOp('c-1'))?.state).toBe('withdrawn'); // 4998 really active

  await queue.enqueue(entry('n-1'), newOp('n-1', 'rk-n-1')); // 4999
  await queue.enqueue(entry('n-2'), newOp('n-2', 'rk-n-2')); // 5000 - red before the fix: QueueFullError (the counter read 5000 one early)
  await expect(queue.enqueue(entry('n-3'), newOp('n-3', 'rk-n-3'))).rejects.toBeInstanceOf(QueueFullError);
}, 60_000);
