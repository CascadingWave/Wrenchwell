// Run 8 MOB-07 / OfflineSync section 6 SQ-1..SQ-8 (QA Engineer, tests first, RED until src/queue exists).
// The queue replays the EXISTING routes one op at a time (D9). Contract assumptions M1/M2 live in src/testing/r2Contract.ts.
// Red reason today: "not implemented: ../queue arrives in R2 (MOB-07)".
import { MemoryStore } from '../../store/memory';
import { FakeServer } from '../../../__fault__/harness';
import { entry, load, newOp, type QueueModule, type SendResult } from '../../testing/r2Contract';
import type { QueueOp } from '../../store/types';

const Q = () => load<QueueModule>('../queue', 'MOB-07');

async function storeAsync() {
  const store = new MemoryStore();
  await store.open([]);
  return store;
}

const ok = (): SendResult => ({ kind: 'ok', status: 201, body: {} });
const problem = (status: number, code?: string, retryAfterSeconds?: number): SendResult => ({ kind: 'problem', status, problem: { code }, retryAfterSeconds });

describe('SQ-1 saved only after one commit (MOB-07-AC1, MR8-11-AC3)', () => {
  test('a successful enqueue leaves exactly one entry, one op in state queued and one ledger row', async () => {
    const store = await storeAsync();
    const q = Q().createQueue({ store, send: async () => ok() });
    await q.enqueue(entry('e1'), newOp('op-1'));
    expect(await store.get('time_entry', 'e1')).toBeDefined();
    expect((await store.getOp('op-1'))?.state).toBe('queued');
    expect(await store.listLedger('op-1')).toHaveLength(1);
  });

  test('a write failing inside the transaction persists nothing and the enqueue rejects (the UI must say NOT saved)', async () => {
    const store = await storeAsync();
    const q = Q().createQueue({ store, send: async () => ok() });
    store.failNextWrite = 2; // fail on the op write, after the entry write
    await expect(q.enqueue(entry('e2'), newOp('op-2'))).rejects.toThrow();
    expect(await store.get('time_entry', 'e2')).toBeUndefined();
    expect(await store.getOp('op-2')).toBeUndefined();
    expect(await store.listLedger('op-2')).toHaveLength(0);
  });
});

describe('SQ-2 ordering and concurrency', () => {
  test('ops of one record are sent FIFO by seq, never by wall clock (MOB-10-AC2: FIFO follows seq)', async () => {
    const store = await storeAsync();
    const sent: string[] = [];
    const q = Q().createQueue({ store, send: async op => { sent.push(op.opId); return ok(); } });
    const late = newOp('op-a'); late.clientTime = '2026-11-15T07:00:00.000Z'; // device clock jumped forward
    const early = newOp('op-b'); early.clientTime = '2026-11-01T07:00:00.000Z'; // clock set back for the second save
    await q.enqueue(entry('a'), late);
    await q.enqueue(entry('b'), early);
    await q.drainOnce();
    await q.drainOnce();
    expect(sent).toEqual(['op-a', 'op-b']);
  });

  test('global send concurrency is 1: a drain pass never has two sends in flight', async () => {
    const store = await storeAsync();
    let inFlight = 0;
    let maxInFlight = 0;
    const q = Q().createQueue({
      store,
      send: async () => {
        inFlight++; maxInFlight = Math.max(maxInFlight, inFlight);
        await Promise.resolve();
        inFlight--;
        return ok();
      },
    });
    for (let i = 0; i < 5; i++) await q.enqueue(entry('c' + i), newOp('op-c' + i, 'wo-' + i));
    await Promise.all([q.drainOnce(), q.drainOnce()]);
    expect(maxInFlight).toBe(1);
  });

  test('a failing op of one record does not block the ops of another record', async () => {
    const store = await storeAsync();
    const q = Q().createQueue({ store, send: async op => (op.recordKey === 'wo-bad' ? problem(503) : ok()) });
    await q.enqueue(entry('d1'), newOp('op-d1', 'wo-bad'));
    await q.enqueue(entry('d2'), newOp('op-d2', 'wo-good'));
    await q.drainOnce();
    await q.drainOnce();
    expect((await store.getOp('op-d2'))?.state).toBe('applied');
    expect((await store.getOp('op-d1'))?.state).toBe('queued');
  });
});

describe('SQ-3 / SQ-4 restart and leaving the queue', () => {
  test('on restart every in_flight op returns to queued with the SAME opId (the server replays it)', async () => {
    const store = await storeAsync();
    const q = Q().createQueue({ store, send: async () => ok() });
    const op = await q.enqueue(entry('r1'), newOp('op-r1'));
    await store.updateOp({ ...op, state: 'in_flight' }, { opId: op.opId, at: new Date().toISOString(), fromState: 'queued', toState: 'in_flight' });
    expect(await Q().createQueue({ store, send: async () => ok() }).recover()).toBe(1);
    expect((await store.getOp('op-r1'))?.state).toBe('queued');
  });

  test('a replayed answer (lost response, F1) is recorded applied once; the fake server holds exactly one record', async () => {
    const store = await storeAsync();
    const server = new FakeServer();
    const q = Q().createQueue({
      store,
      send: async op => {
        const r = server.handle(op);
        if (r.status === 0 || r.html) return { kind: 'network', error: 'lost' }; // the answer never arrived
        return r.status < 400 ? { kind: 'ok', status: r.status, body: r.body, replayed: r.replayed } : problem(r.status);
      },
    });
    await q.enqueue(entry('f1'), newOp('op-f1'));
    server.inject({ kind: 'drop_response_after_apply' });
    await q.drainOnce(); // applied on the server, the answer never arrived
    await q.recover();
    await q.drainOnce(); // the retry replays
    expect((await store.getOp('op-f1'))?.state).toBe('applied');
    expect(server.applied).toBe(1);
  });

  test('applied ops stay as a tombstone for 30 days for reconcile, then purgeTombstones removes only them (OS2)', async () => {
    const store = await storeAsync();
    let now = Date.parse('2026-11-12T08:00:00Z');
    const q = Q().createQueue({ store, send: async () => ok(), now: () => now });
    await q.enqueue(entry('t1'), newOp('op-t1', 'wo-t1'));
    await q.enqueue(entry('t2'), newOp('op-t2', 'wo-t2'));
    await q.drainOnce();
    await q.drainOnce(); // two records, one op each: both applied after two passes at most
    expect((await store.getOp('op-t1'))?.state).toBe('applied');
    expect((await store.getOp('op-t2'))?.state).toBe('applied');
    expect(await q.purgeTombstones(now + 29 * 86_400_000)).toBe(0);
    now += 31 * 86_400_000;
    expect(await q.purgeTombstones(now)).toBe(2);
    expect(await store.getOp('op-t1')).toBeUndefined();
    expect(await store.listLedger('op-t1')).not.toHaveLength(0); // the ledger keeps the history
  });
});

describe('SQ-5 retries and answer mapping', () => {
  test('backoff starts at 5 s and is capped at 15 min with jitter; Retry-After is honoured (MR8-16-AC2)', () => {
    const { nextDelayMs } = Q();
    for (const r of [0, 0.5, 0.999]) {
      expect(nextDelayMs(1, () => r)).toBeGreaterThanOrEqual(5_000);
      expect(nextDelayMs(40, () => r)).toBeLessThanOrEqual(15 * 60_000);
    }
    expect(nextDelayMs(1, () => 0.5, 45)).toBeGreaterThanOrEqual(45_000);
    expect(nextDelayMs(8, () => 0)).toBeGreaterThanOrEqual(nextDelayMs(2, () => 0)); // grows, never shrinks
  });

  test('after 10 consecutive failures the op shows needs_attention but is never dropped', async () => {
    const store = await storeAsync();
    let now = 0;
    const q = Q().createQueue({ store, send: async () => problem(503), now: () => now, random: () => 0 });
    await q.enqueue(entry('n1'), newOp('op-n1'));
    for (let i = 0; i < 10; i++) {
      await q.drainOnce();
      now += 16 * 60_000; // past any backoff
    }

    const op = await store.getOp('op-n1');
    expect(op?.state).toBe('needs_attention');
    expect(op?.attempts).toBeGreaterThanOrEqual(10);
    now += 16 * 60_000;
    await q.drainOnce(); // still retried
    expect((await store.getOp('op-n1'))?.attempts).toBeGreaterThan(op!.attempts);
  });

  test('a network failure or captive portal answer leaves the op queued, nothing marked applied (F6)', async () => {
    const store = await storeAsync();
    const q = Q().createQueue({ store, send: async () => ({ kind: 'network', error: 'captive_portal' }) });
    await q.enqueue(entry('p1'), newOp('op-p1'));
    await q.drainOnce();
    expect((await store.getOp('op-p1'))?.state).toBe('queued');
  });

  test('401 triggers ONE refresh then a retry; a second 401 parks the op as blocked_auth, kept (F8)', async () => {
    const store = await storeAsync();
    let refreshes = 0;
    let sends = 0;
    const q = Q().createQueue({ store, send: async () => { sends++; return problem(401); }, refresh: async () => { refreshes++; return true; } });
    await q.enqueue(entry('a1'), newOp('op-a1'));
    await q.drainOnce();
    expect(refreshes).toBe(1);
    expect(sends).toBe(2);
    expect((await store.getOp('op-a1'))?.state).toBe('blocked_auth');
  });

  test.each([
    [403, undefined, 'quarantined'],
    [404, undefined, 'quarantined'],
    [409, 'use_addendum', 'conflict'],
    [412, undefined, 'conflict'],
    [422, 'late_reason_required', 'rejected'],
    [426, 'app_update_required', 'blocked_version'],
  ])('a %i answer maps to %s -> %s and the op is kept', async (status, code, expected) => {
    const { stateForProblem, createQueue } = Q();
    expect(stateForProblem(status, code)).toBe(expected);
    const store = await storeAsync();
    const q = createQueue({ store, send: async () => problem(status, code) });
    await q.enqueue(entry('m' + status), newOp('op-m' + status));
    await q.drainOnce();
    const op = await store.getOp('op-m' + status) as QueueOp;
    expect(op.state).toBe(expected);
    expect(await store.get('time_entry', 'm' + status)).toBeDefined(); // the entry stays on the device
  });

  test('a 426 during a batch keeps every op blocked_version; the rest are not sent (MR8-16-AC3, MOB-28-AC2)', async () => {
    const store = await storeAsync();
    let sends = 0;
    const q = Q().createQueue({ store, send: async () => { sends++; return problem(426, 'app_update_required'); } });
    for (let i = 0; i < 6; i++) await q.enqueue(entry('v' + i), newOp('op-v' + i, 'wo-v' + i));
    for (let i = 0; i < 6; i++) await q.drainOnce();
    expect(sends).toBe(1);
    const all = await q.all();
    expect(all.filter(o => o.state === 'blocked_version')).toHaveLength(6);
  });
});

describe('SQ-8 queue size (OS3)', () => {
  test('the thresholds are the ruled defaults', () => {
    expect(Q().QueueWarningAt).toBe(1000);
    expect(Q().QueueHardStopAt).toBe(5000);
  });

  test('at the hard stop a new entry is refused visibly (QueueFullError) and nothing is written', async () => {
    const { createQueue, QueueFullError, QueueHardStopAt, QueueWarningAt } = Q();
    const store = await storeAsync();
    const q = createQueue({ store, send: async () => ok() });
    for (let i = 0; i < QueueWarningAt; i++) await q.enqueue(entry('s' + i), newOp('op-s' + i, 'wo-s'));
    expect(await q.pressure()).toBe('warning');
    for (let i = QueueWarningAt; i < QueueHardStopAt; i++) await q.enqueue(entry('s' + i), newOp('op-s' + i, 'wo-s'));
    expect(await q.pressure()).toBe('full');
    await expect(q.enqueue(entry('over'), newOp('op-over'))).rejects.toBeInstanceOf(QueueFullError);
    expect(await store.get('time_entry', 'over')).toBeUndefined();
  });
});
