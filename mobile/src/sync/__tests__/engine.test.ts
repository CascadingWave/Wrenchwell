// Run 8 MR8-16 sync engine + MOB-06/MR8-13 app-side pull (QA Engineer, tests first, RED until src/sync exists).
// Contract assumptions M3/M4 live in src/testing/r2Contract.ts. Fake timers drive the clock; correctness never waits on
// a background task (MR8-16-AC4). Red reason today: "not implemented: ../sync/engine arrives in R2 (MR8-16)" (and
// "../queue ... (MOB-07)" where the queue is needed).
import { MemoryStore } from '../../store/memory';
import { entry, load, newOp, type EngineModule, type Network, type PullModule, type QueueModule, type SendResult } from '../../testing/r2Contract';

const E = () => load<EngineModule>('../sync/engine', 'MR8-16');
const P = () => load<PullModule>('../sync/pull', 'MR8-13');
const Q = () => load<QueueModule>('../queue', 'MOB-07');

function fakeNetwork(online: boolean): Network & { set(v: boolean): void } {
  const subs = new Set<(o: boolean) => void>();
  return {
    online,
    subscribe(cb) { subs.add(cb); return () => subs.delete(cb); },
    set(v: boolean) { this.online = v; subs.forEach(cb => cb(v)); },
  };
}

async function storeAsync() {
  const s = new MemoryStore();
  await s.open([]);
  return s;
}

const noReconcile = async () => ({});

beforeEach(() => jest.useFakeTimers({ now: Date.parse('2026-11-12T08:00:00Z') }));
afterEach(() => jest.useRealTimers());

test('the ruled resume window is 30 s (R8-21)', () => {
  expect(E().ResumeWithinMs).toBe(30_000);
});

test('MR8-16-AC1: 10 ops queued offline start sending within 30 s of connectivity and end at "All sent" with no tap', async () => {
  const store = await storeAsync();
  const sent: string[] = [];
  const queue = Q().createQueue({ store, send: async op => { sent.push(op.opId); return { kind: 'ok', status: 201 }; } });
  for (let i = 0; i < 10; i++) await queue.enqueue(entry('e' + i), newOp('op-' + i, 'wo-' + i));
  const net = fakeNetwork(false);
  const engine = E().createSyncEngine({ queue, network: net, pull: async () => undefined, reconcile: noReconcile });
  engine.start();
  await jest.advanceTimersByTimeAsync(60_000);
  expect(sent).toHaveLength(0); // offline: nothing is sent, nothing is lost
  expect((await engine.state()).kind).toBe('waiting');

  net.set(true);
  await jest.advanceTimersByTimeAsync(30_000);
  expect(sent).toHaveLength(10);
  expect(await engine.state()).toEqual(expect.objectContaining({ kind: 'synced' }));
  engine.stop();
});

test('MR8-16-AC2: a 429 with Retry-After 45 is not retried before 45 s; a captive portal answer leaves the op queued', async () => {
  const store = await storeAsync();
  const answers: SendResult[] = [
    { kind: 'problem', status: 429, problem: {}, retryAfterSeconds: 45 },
    { kind: 'network', error: 'captive_portal' },
    { kind: 'ok', status: 201 },
  ];
  const at: number[] = [];
  const queue = Q().createQueue({ store, send: async () => { at.push(Date.now()); return answers.shift()!; }, random: () => 0 });
  await queue.enqueue(entry('t1'), newOp('op-t1'));
  const engine = E().createSyncEngine({ queue, network: fakeNetwork(true), pull: async () => undefined, reconcile: noReconcile });
  engine.start();
  await jest.advanceTimersByTimeAsync(44_000);
  expect(at).toHaveLength(1);
  await jest.advanceTimersByTimeAsync(2_000);
  expect(at.length).toBeGreaterThanOrEqual(2);
  expect(at[1] - at[0]).toBeGreaterThanOrEqual(45_000);
  expect((await store.getOp('op-t1'))?.state).not.toBe('applied'); // the portal answer applied nothing
  await jest.advanceTimersByTimeAsync(16 * 60_000);
  expect((await store.getOp('op-t1'))?.state).toBe('applied');
  engine.stop();
});

test('MR8-16-AC3: a 426 pauses sending, keeps all 6 ops as blocked_version and the state line says update required', async () => {
  const store = await storeAsync();
  let sends = 0;
  const queue = Q().createQueue({ store, send: async () => { sends++; return { kind: 'problem', status: 426, problem: { code: 'app_update_required' } }; } });
  for (let i = 0; i < 6; i++) await queue.enqueue(entry('v' + i), newOp('op-v' + i, 'wo-v' + i));
  let pulls = 0;
  const engine = E().createSyncEngine({ queue, network: fakeNetwork(true), pull: async () => { pulls++; }, reconcile: noReconcile });
  engine.start();
  await jest.advanceTimersByTimeAsync(120_000);
  expect(sends).toBe(1);
  expect((await queue.all()).every(o => o.state === 'blocked_version')).toBe(true);
  expect((await engine.state()).kind).toBe('update_required');
  expect(pulls).toBeGreaterThanOrEqual(1); // 426 pauses SENDING only; pulling continues (MR8-16 requirement text)
  engine.stop();
});

test('MR8-16-AC4: with no background time at all, a foreground start drains the queue', async () => {
  const store = await storeAsync();
  const queue = Q().createQueue({ store, send: async () => ({ kind: 'ok', status: 201 }) });
  for (let i = 0; i < 3; i++) await queue.enqueue(entry('b' + i), newOp('op-b' + i, 'wo-b' + i));
  const engine = E().createSyncEngine({ queue, network: fakeNetwork(true), pull: async () => undefined, reconcile: noReconcile });
  engine.start(); // the app opening is the only trigger: no background task ran
  await jest.advanceTimersByTimeAsync(30_000);
  expect((await queue.all()).every(o => o.state === 'applied')).toBe(true);
  engine.stop();
});

test('an op whose answer was lost is reconciled before any resend: applied on the server means no second send (F10)', async () => {
  const store = await storeAsync();
  let sends = 0;
  const queue = Q().createQueue({ store, send: async () => { sends++; return { kind: 'ok', status: 201 }; } });
  const op = await queue.enqueue(entry('u1'), newOp('op-u1'));
  await store.updateOp({ ...op, state: 'in_flight' }, { opId: op.opId, at: new Date().toISOString(), fromState: 'queued', toState: 'in_flight' });
  const asked: string[][] = [];
  const engine = E().createSyncEngine({
    queue, network: fakeNetwork(true), pull: async () => undefined,
    reconcile: async ids => { asked.push(ids); return Object.fromEntries(ids.map(i => [i, 'applied' as const])); },
  });
  await engine.syncNow();
  expect(asked.flat()).toContain('op-u1');
  expect(sends).toBe(0);
  expect((await store.getOp('op-u1'))?.state).toBe('applied');
});

describe('pull side (MOB-06, MR8-13-AC4)', () => {
  test('a record that left the manifest is removed from the cache, but an unsent op for it is kept', async () => {
    const store = await storeAsync();
    await store.put({ collection: 'work_order', id: 'wo-gone', value: { title: 'Reassigned away' }, updatedAt: '2026-11-11T08:00:00Z' });
    const queue = Q().createQueue({ store, send: async () => ({ kind: 'network', error: 'offline' }) });
    await queue.enqueue(entry('k1'), newOp('op-k1', 'wo-gone'));
    expect((await P().applyManifest(store, 'work_order', [])).removed).toBe(1);
    expect(await store.get('work_order', 'wo-gone')).toBeUndefined();
    expect((await store.getOp('op-k1'))?.state).toBe('queued'); // quarantine path on apply (D13), never the bin
  });

  test('applying an overlapping change page twice applies each row once by rowVersion; an older version is skipped', async () => {
    const store = await storeAsync();
    const { applyChanges } = P();
    const page = [{ id: 'w1', rowVersion: 4, title: 'A' }, { id: 'w2', rowVersion: 2, title: 'B' }];
    expect(await applyChanges(store, 'work_order', page)).toEqual({ applied: 2, skipped: 0 });
    expect(await applyChanges(store, 'work_order', [page[1], { id: 'w3', rowVersion: 1, title: 'C' }])).toEqual({ applied: 1, skipped: 1 });
    expect(await applyChanges(store, 'work_order', [{ id: 'w1', rowVersion: 3, title: 'stale' }])).toEqual({ applied: 0, skipped: 1 });
    expect((await store.get('work_order', 'w1'))?.value).toEqual(expect.objectContaining({ title: 'A' }));
  });
});
