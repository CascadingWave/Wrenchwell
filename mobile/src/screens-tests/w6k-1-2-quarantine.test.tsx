// Run 8 K8-119 #1 + #2 (QA Engineer, tests first, RED) on sync/quarantine.ts readQuarantineAsync.
// #1: an ACCEPTED held entry is moved to applied with store.updateOp directly, so the queue's cached counters.active (read only
//     by the enqueue hard stop, QueueHardStopAt 5000) stays one too high per accepted entry: enqueue is refused early.
// #2: an entry the administrator REJECTED stays quarantined on purpose, so every pass makes one more GET
//     /api/v1/mobile/sync/quarantine although its decision is final and already recorded on the device.
// REAL: sync/quarantine, queue (createQueue + its counters), MemoryStore, auth/session client() + api/client. FAKED (device
// seams): the network (global fetch) and expo-secure-store.
// CONTRACT (for the implementer):
//   #1 readQuarantineAsync(store, queue) - the running app passes its queue (runtime.ts has it in scope); an accepted op
//      settles THROUGH the queue (moveAsync or an equivalent), so the hard stop refuses exactly at 5000 real active ops.
//   #2 held ops whose decision is already recorded (quarantine_decision status accepted or rejected) are not asked about:
//      when every held op is decided there is NO request; one undecided op still makes exactly one request.
import { MemoryStore } from '../store/memory';
import { createQueue, QueueFullError, QueueHardStopAt, type SendResult } from '../queue';
import { readQuarantineAsync, QuarantineDecisionCollection } from '../sync/quarantine';
import { entry, newOp } from '../testing/r2Contract';
import type { QueueOp } from '../store/types';

jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async () => null),
  setItemAsync: jest.fn(async () => undefined),
  deleteItemAsync: jest.fn(async () => undefined),
}));

let answer: unknown = { items: [] };
const quarantineGets: string[] = [];
(globalThis as { fetch: unknown }).fetch = (async (url: RequestInfo | URL, init?: RequestInit) => {
  const u = String(url);
  if (u.endsWith('/api/v1/mobile/sync/quarantine') && (init?.method ?? 'GET') === 'GET') quarantineGets.push(u);
  return new Response(JSON.stringify(answer), { status: 200, headers: { 'Content-Type': 'application/json' } });
}) as typeof fetch;

beforeEach(() => {
  quarantineGets.length = 0;
  answer = { items: [] };
});

const offlineSend = async (): Promise<SendResult> => ({ kind: 'network', error: 'offline' });

async function seedOpAsync(store: MemoryStore, opId: string, state: QueueOp['state']): Promise<void> {
  const op: QueueOp = { ...newOp(opId, `rk-${opId}`), seq: 1, state, attempts: state === 'quarantined' ? 1 : 0 };
  await store.saveEntry(entry(`e-${opId}`), op, { opId, at: '2026-11-14T07:00:00.000Z', fromState: 'new', toState: state });
}

const decided = (opId: string, status: 'accepted' | 'rejected') => ({
  collection: QuarantineDecisionCollection, id: opId, updatedAt: '2026-11-14T07:30:00.000Z',
  value: { opId, status, reasonCode: 'forbidden', decisionReason: 'Hours were already booked', decidedAt: '2026-11-14T07:30:00.000Z' },
});

describe('K8-119 #1: an accepted held entry leaves the queue\'s active count true (the 5000 hard stop)', () => {
  test('2 accepted near the hard stop: enqueue is refused exactly at 5000 real active ops, not 2 early', async () => {
    const store = new MemoryStore();
    await store.open([]);
    const queue = createQueue({ store, send: offlineSend });
    const filler = QueueHardStopAt - 4; // 4996 queued
    for (let i = 0; i < filler; i++) await seedOpAsync(store, `f-${i}`, 'queued');
    await seedOpAsync(store, 'q-1', 'quarantined');
    await seedOpAsync(store, 'q-2', 'quarantined'); // 4998 active
    await queue.enqueue(entry('n-0'), newOp('n-0', 'rk-n-0')); // seeds the queue's counters: 4999 active

    // K8-136 F2 (DISCLOSED setup change, assertions unchanged): an accepted entry settles as applied only when the server
    // says it REPLAYED it (DeviceQuarantineRow.replayed); this test is about the queue's active count, so the two accepts
    // now carry replayed: true (the seeded ops are time entries, newOp's default kind - the replayable kind).
    // Was: { id: 'i1', opId: 'q-1', status: 'accepted', reasonCode: 'forbidden', decisionReason: 'Signed again at the desk', decidedAt: '2026-11-14T07:30:00.000Z' },
    // Was: { id: 'i2', opId: 'q-2', status: 'accepted', reasonCode: 'forbidden', decisionReason: null, decidedAt: '2026-11-14T07:30:00.000Z' },
    answer = { items: [
      { id: 'i1', opId: 'q-1', status: 'accepted', reasonCode: 'forbidden', decisionReason: 'Signed again at the desk', decidedAt: '2026-11-14T07:30:00.000Z', replayed: true },
      { id: 'i2', opId: 'q-2', status: 'accepted', reasonCode: 'forbidden', decisionReason: null, decidedAt: '2026-11-14T07:30:00.000Z', replayed: true },
    ] };
    expect(await (readQuarantineAsync as (...a: unknown[]) => Promise<number>)(store, queue)).toBe(2);
    expect((await store.opsByState('applied')).map(o => o.opId).sort()).toEqual(['q-1', 'q-2']); // 4997 really active

    await queue.enqueue(entry('n-1'), newOp('n-1', 'rk-n-1')); // 4998
    await queue.enqueue(entry('n-2'), newOp('n-2', 'rk-n-2')); // 4999 - RED today: QueueFullError (the counter reads 5001)
    await queue.enqueue(entry('n-3'), newOp('n-3', 'rk-n-3')); // 5000
    await expect(queue.enqueue(entry('n-4'), newOp('n-4', 'rk-n-4'))).rejects.toBeInstanceOf(QueueFullError); // the real limit
  }, 60_000);
});

describe('K8-119 #2: no quarantine read when every held entry\'s decision is already recorded', () => {
  test('one held entry already REJECTED on the device: the pass makes no GET /mobile/sync/quarantine', async () => {
    const store = new MemoryStore();
    await store.open([]);
    await seedOpAsync(store, 'q-r', 'quarantined');
    await store.put(decided('q-r', 'rejected'));

    expect(await readQuarantineAsync(store)).toBe(0);
    expect(quarantineGets).toHaveLength(0); // RED today: 1 (asked on every pass for as long as the entry stays)
  });

  test('control: an undecided held entry beside a decided one still makes exactly one GET', async () => {
    const store = new MemoryStore();
    await store.open([]);
    await seedOpAsync(store, 'q-r', 'quarantined');
    await store.put(decided('q-r', 'rejected'));
    await seedOpAsync(store, 'q-open', 'quarantined');

    await readQuarantineAsync(store);
    expect(quarantineGets).toHaveLength(1);
  });
});
