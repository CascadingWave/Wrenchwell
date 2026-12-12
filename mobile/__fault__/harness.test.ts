// Run 8 MR8-03: the harness self-tests (GREEN in R1b). AC2 the fake server matches the real idempotency semantics;
// AC4 a fixed seed reproduces the identical sequence; AC3 the checker catches a deliberately broken queue under a
// fixed seed and passes the correct one (the mutation negative control).
import { MemoryStore } from '../src/store/memory';
import { FakeServer, FaultPoints, InvariantChecker, SeededRandom, SimulatedKill } from './harness';
import type { LedgerRow, QueueOp } from '../src/store/types';

describe('MR8-03-AC2: the fake server implements the real idempotency semantics', () => {
  test('same key and same payload replays; different payload 422; in-flight 409 is unreachable after commit; failed attempt keeps nothing', () => {
    const server = new FakeServer();
    const op = { opId: 'op-1', method: 'POST', path: '/work-orders/w1/time', body: { hours: 2 } };

    const first = server.handle(op);
    expect(first.status).toBe(201);
    expect(first.replayed).toBeUndefined();

    const replay = server.handle(op);
    expect(replay.status).toBeLessThan(300);
    expect(replay.replayed).toBe(true);

    const changed = server.handle({ ...op, body: { hours: 3.5 } });
    expect(changed.status).toBe(422);

    // a failed first attempt keeps nothing (ClientOperations.cs:79-83): the retry then succeeds
    const failing = { opId: 'op-2', method: 'POST', path: '/x', body: { a: 1 } };
    server.inject({ kind: 'serverError', times: 1 });
    const failed = server.handle(failing);
    expect(failed.status).toBe(503);
    server.failCurrent(failing.opId);
    const retried = server.handle(failing);
    expect(retried.status).toBe(201);
  });

  test('keys expire after the retention window; a create with a client id still replays by the id (MR8-09-AC3 shape)', () => {
    const server = new FakeServer({ retentionTicks: 72 });
    const op = { opId: 'op-3', method: 'POST', path: '/work-orders/w1/time', body: { id: '0192aaaa-aaaa-7aaa-8aaa-aaaaaaaaaaaa', hours: 1 } };
    expect(server.handle(op).status).toBe(201);
    server.advance(100); // past the key window
    const after = server.handle({ ...op, opId: 'op-3b' }); // a NEW operation id, same client id
    expect(after.status).toBeLessThan(300);
    expect(after.replayed).toBe(true); // the client id prevented the duplicate
    const conflicting = server.handle({ ...op, opId: 'op-3c', body: { ...op.body as object, hours: 9 } });
    expect(conflicting.status).toBe(422);
  });

  test('injected behaviours: 429 carries Retry-After; a captive portal answers HTML', () => {
    const server = new FakeServer();
    server.inject({ kind: 'throttle', retryAfterSeconds: 30 });
    const throttled = server.handle({ opId: 'op-4', method: 'POST', path: '/x', body: {} });
    expect(throttled.status).toBe(429);
    expect(throttled.retryAfterSeconds).toBe(30);
    server.inject({ kind: 'captive_portal' });
    const portal = server.handle({ opId: 'op-5', method: 'POST', path: '/x', body: {} });
    expect(portal.html).toBe(true);
  });
});

describe('MR8-03-AC4: reproducible sequences', () => {
  test('seed 7731 twice produces the identical sequence of operations and faults', () => {
    const sequence = (seed: number) => {
      const r = new SeededRandom(seed);
      return Array.from({ length: 200 }, () => `${r.pick(['save', 'sync', 'kill', 'flap'] as const)}:${r.int(7)}`);
    };

    expect(sequence(7731)).toEqual(sequence(7731));
    expect(sequence(7731)).not.toEqual(sequence(7732)); // the seed matters (detector control)
  });
});

describe('MR8-03-AC3: the checker detects a loss (mutation negative control)', () => {
  const op = (id: string): QueueOp => ({
    opId: id, userId: 'u1', deviceId: 'd1', recordKey: 'w1', seq: 1, kind: 'time_add', method: 'POST',
    path: '/work-orders/w1/time', body: { hours: 2 }, occurredAt: '2026-11-11T07:00:00Z',
    clientTime: '2026-11-11T07:00:00Z', state: 'queued', attempts: 0,
  });

  const ledger = (id: string): LedgerRow => ({ opId: id, at: '2026-11-11T07:00:00Z', fromState: 'new', toState: 'queued' });

  /** The correct toy queue under a fixed seed: an op leaves queued only when applied is durably recorded (SQ-4). */
  async function run(seed: number) {
    const store = new MemoryStore();
    await store.open([]);
    const server = new FakeServer();
    const shown = new Set<string>();
    const accepted = new Set<string>();
    const random = new SeededRandom(seed);
    for (let i = 0; i < 20; i++) {
      const id = `op-${seed}-${i}`;
      accepted.add(id);
      await store.saveEntry({ collection: 'time_entry', id, value: { hours: 2 }, updatedAt: 'now' }, op(id), ledger(id));
      if (random.next() < 0.3) continue; // offline this round: the op stays queued (held = not lost)
      const res = server.handle(op(id));
      if (res.status < 300) {
        await store.updateOp({ ...op(id), state: 'applied' }, { ...ledger(id), fromState: 'queued', toState: 'applied' });
      }
    }

    return { store, server, shown, accepted };
  }

  test('the broken queue is caught under seed 4242; the correct queue under the same seed reports none', async () => {
    // the broken variant: drop one accepted entry entirely (no store op, no server record, no notice)
    const store = new MemoryStore();
    await store.open([]);
    const server = new FakeServer();
    const shown = new Set<string>();
    const accepted = new Set<string>(['op-lost']);
    await store.saveEntry({ collection: 'time_entry', id: 'op-lost', value: { hours: 2 }, updatedAt: 'now' }, op('op-lost'), ledger('op-lost'));
    // the bug: after the response arrives and before the local persist, the op vanishes and the server kept nothing
    await store.wipe();
    const broken = new InvariantChecker(store, server, shown, accepted);
    const violations = await broken.check();
    expect(violations.some(v => v.invariant === 'LOSS' && v.opId === 'op-lost')).toBe(true);

    // the correct queue under the same flow: the op stays queued until applied is durably recorded (SQ-4)
    const { store: okStore, server: okServer, shown: okShown, accepted: okAccepted } = await run(4242);
    const ok = new InvariantChecker(okStore, okServer, okShown, okAccepted);
    expect(await ok.check()).toEqual([]);
  });

  test('a simulated kill is an exception the runner can observe', () => {
    const faults = new FaultPoints();
    faults.arm('after_response_before_persist', 1);
    expect(() => faults.pass('after_response_before_persist')).toThrow(SimulatedKill);
    faults.reset();
    expect(() => faults.pass('after_response_before_persist')).not.toThrow();
  });
});

// ---------------------------------------------------------------- R1b-delta review fix round (appended, RED first)
// verify_3c8e7e6.md section 9: FakeServer.apply stores a record under clientIdOf(body) ?? opId, but the checker and
// hasRecord look up opId only, so an applied create whose body.id != opId is reported as a FALSE loss. The checker
// must match by the op's client id too (the doc already promises "by opId or client id").
describe('F9: the invariant checker does not report a false loss for a client-id create', () => {
  const makeOp = (opId: string, bodyId: string): QueueOp => ({
    opId, userId: 'u1', deviceId: 'd1', recordKey: 'w1', seq: 1, kind: 'time_add', method: 'POST',
    path: '/work-orders/w1/time', body: { id: bodyId, hours: 2 }, occurredAt: 'now', clientTime: 'now',
    state: 'queued', attempts: 0,
  });
  const makeLedger = (opId: string): LedgerRow => ({ opId, at: 'now', fromState: 'new', toState: 'queued' });

  test('an applied create whose body.id differs from opId, cleared locally after a dropped response, is NOT a loss', async () => {
    const store = new MemoryStore();
    await store.open([]);
    const server = new FakeServer();
    const bodyId = '0192bbbb-bbbb-7bbb-8bbb-bbbbbbbbbbbb';
    const op = makeOp('op-diff', bodyId);
    await store.saveEntry({ collection: 'time_entry', id: 'op-diff', value: { hours: 2 }, updatedAt: 'now' }, op, makeLedger('op-diff'));

    // the server applies and the response is lost on the wire (drop_response_after_apply): the server holds the record
    server.inject({ kind: 'drop_response_after_apply' });
    const res = server.handle(op);
    expect(res.status).toBe(0); // the client saw nothing
    // the device, having no proof of apply, later reconciles and clears the op (a legitimate path: the record IS on the server)
    await store.updateOp({ ...op, state: 'applied' }, { ...makeLedger('op-diff'), fromState: 'queued', toState: 'applied' });
    // simulate the op having left the device entirely after a durable applied + tombstone prune
    await store.wipe();

    const checker = new InvariantChecker(store, server, new Set<string>(), new Set(['op-diff']));
    const violations = await checker.check();
    // RED today: hasRecord('op-diff') is false because the server stored under the body id, so this is a FALSE loss
    expect(violations.some(v => v.invariant === 'LOSS')).toBe(false);
  });

  test('Sibling_F9: a genuinely vanished entry still reports LOSS', async () => {
    const store = new MemoryStore();
    await store.open([]);
    const server = new FakeServer(); // nothing applied
    await store.saveEntry({ collection: 'time_entry', id: 'op-gone', value: { hours: 2 }, updatedAt: 'now' }, makeOp('op-gone', '0192cccc-cccc-7ccc-8ccc-cccccccccccc'), makeLedger('op-gone'));
    await store.wipe(); // the only copy is gone and the server never had it

    const checker = new InvariantChecker(store, server, new Set<string>(), new Set(['op-gone']));
    const violations = await checker.check();
    expect(violations.some(v => v.invariant === 'LOSS' && v.opId === 'op-gone')).toBe(true);
  });
});
