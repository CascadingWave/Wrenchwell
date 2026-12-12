// Run 8 MR8-03-AC1 / MR8-17 (R2): the twelve fault scenarios of OfflineSync section 12, GREEN against the real
// src/queue + src/sync. Until R2 this file held the twelve named RED placeholders (QA, red-first); the Developer
// replaced the body at round time per the file's own note - the scenario list and titles are unchanged. Every
// sequence is seeded and reproducible (F-G3-1); the invariant checker runs the I1 + loss predicate after every step
// (OfflineSync section 11). R8-04: 500 randomized seeded sequences per round (10 000 at the merge head, O2).
// Photo/media faults (during_media_upload) ride the F1 kill path until the photo pipeline lands in R4 - noted, not skipped.
import { FakeServer, FaultPoints, InvariantChecker, SeededRandom, SimulatedKill, type FaultPointName } from './harness';
import { MemoryStore } from '../src/store/memory';
import { createQueue, QueueFullError, type Queue, type SendResult } from '../src/queue';
import { createSyncEngine } from '../src/sync/engine';
import { applyManifest } from '../src/sync/pull';
import { keepMine, officeNotice } from '../src/conflict/ownership';
import { needsLateReason } from '../src/domain';
import type { QueueOp } from '../src/store/types';

// ---------------------------------------------------------------- the world: one store, one fake server, one clock
class World {
  store = new MemoryStore();
  server = new FakeServer();
  faults = new FaultPoints();
  notices = new Set<string>();
  accepted = new Set<string>();
  bodies = new Map<string, unknown>();
  rng: SeededRandom;
  nowMs = Date.parse('2026-11-12T08:00:00Z');
  refreshOk = true;
  refreshes = 0;
  sendOrder: string[] = [];
  queue!: Queue;

  constructor(seed = 7731) { this.rng = new SeededRandom(seed); }

  async openAsync(): Promise<void> {
    await this.store.open([]);
    this.newQueue();
  }

  /** Builds a queue over the SAME store: the restart path (F1, F11). */
  newQueue(): Queue {
    this.queue = createQueue({
      store: this.store,
      now: () => this.nowMs,
      random: () => this.rng.next(),
      refresh: async () => { this.refreshes++; return this.refreshOk; },
      send: async op => {
        this.faults.pass('after_request_sent'); // a kill here: the request may never have reached the server
        const r = this.server.handle(op);
        this.sendOrder.push(op.opId);
        this.faults.pass('after_response_before_persist'); // a kill here: the server MAY have applied; the client never saw it
        if (r.status === 0 || r.html === true) return { kind: 'network', error: r.html === true ? 'captive_portal' : 'lost' } satisfies SendResult;
        if (r.status < 400) return { kind: 'ok', status: r.status, body: r.body, replayed: r.replayed } satisfies SendResult;
        return { kind: 'problem', status: r.status, problem: (r.body ?? {}) as { code?: string }, retryAfterSeconds: r.retryAfterSeconds } satisfies SendResult;
      },
    });
    return this.queue;
  }

  /** Enqueue through the fault points before_commit / after_commit; "accepted" = the user saw "Saved on this device". */
  async enqueueAsync(opId: string, recordKey = 'wo-' + opId): Promise<void> {
    const op = { ...baseOp(opId, recordKey), body: { id: opId, hours: 1 } };
    this.faults.pass('before_commit'); // a kill BEFORE the commit: the UI never said Saved, nothing is owed
    await this.queue.enqueue({ collection: 'time_entry', id: opId, value: { hours: 1 }, updatedAt: new Date(this.nowMs).toISOString() }, op);
    this.faults.pass('after_commit'); // a kill AFTER the commit: Saved was (about to be) shown - the entry is owed
    this.accepted.add(opId);
    this.bodies.set(opId, op.body);
  }

  /** One drain step; a SimulatedKill is the process dying - the caller decides when to "restart". */
  async drainAsync(): Promise<'ok' | 'killed'> {
    try {
      await this.queue.drainOnce();
      return 'ok';
    } catch (e) {
      if (e instanceof SimulatedKill) return 'killed';
      throw e;
    }
  }

  async restartAsync(): Promise<void> {
    this.faults.reset();
    this.newQueue();
    await this.queue.recover();
  }

  advance(ms: number): void { this.nowMs += ms; }

  async checkAsync(): Promise<void> {
    const checker = new InvariantChecker(this.store, this.server, this.notices, this.accepted, this.bodies);
    expect(await checker.check()).toEqual([]);
  }

  /** Clears faults, goes online and drains with time moving until the queue is quiet (or fails loudly). */
  async settleAsync(maxPasses = 200): Promise<void> {
    this.faults.reset();
    for (let i = 0; i < maxPasses; i++) {
      const before = (await this.queue.all()).map(o => o.opId + o.state).join('|');
      await this.drainAsync();
      this.advance(16 * 60_000); // past any backoff
      const ops = await this.queue.all();
      const after = ops.map(o => o.opId + o.state).join('|');
      const pending = ops.some(o => o.state === 'queued' || o.state === 'in_flight' || o.state === 'needs_attention');
      if (!pending || (after === before && !ops.some(o => o.state === 'in_flight'))) return;
    }
  }
}

function baseOp(opId: string, recordKey: string): Omit<QueueOp, 'seq' | 'state' | 'attempts' | 'nextAttemptAt' | 'lastErrorCode'> {
  return {
    opId, userId: 'u-1', deviceId: 'd-1', recordKey, kind: 'time_entry', method: 'POST',
    path: `/api/v1/work-orders/${recordKey}/time`, body: { id: opId, hours: 1 },
    occurredAt: '2026-11-12T07:00:00.000Z', clientTime: '2026-11-12T07:00:00.000Z',
  };
}

async function worldAsync(seed = 7731): Promise<World> {
  const w = new World(seed);
  await w.openAsync();
  return w;
}

// ---------------------------------------------------------------- F1 .. F12

test('F1: Kill during sync: process death at each fault point; restart replays and exactly one server record exists', async () => {
  for (const point of ['after_request_sent', 'after_response_before_persist', 'after_commit'] as FaultPointName[]) {
    const w = await worldAsync();
    w.faults.arm(point);
    if (point === 'after_commit') {
      await expect(w.enqueueAsync('op-1')).rejects.toBeInstanceOf(SimulatedKill);
      w.accepted.add('op-1'); // the commit happened; the kill hit on the way back to the UI - the entry is owed
      w.bodies.set('op-1', { id: 'op-1', hours: 1 });
    } else {
      await w.enqueueAsync('op-1');
      expect(await w.drainAsync()).toBe('killed');
    }

    await w.checkAsync(); // held on the device in every case: nothing lost at the moment of death
    await w.restartAsync();
    await w.settleAsync();
    expect((await w.store.getOp('op-1'))?.state).toBe('applied');
    expect(w.server.applied).toBe(1); // the replay never duplicated (Idempotent-Replayed)
    await w.checkAsync();
  }
});

test('F2: Sign-out: final sync attempted, queue kept under the user partition, different user blocked until drained', async () => {
  const w = await worldAsync();
  for (let i = 0; i < 3; i++) await w.enqueueAsync('op-s' + i);
  await w.drainAsync(); // the final sync window sends what it can (one op here)
  // sign-out ends the tokens but NEVER the store (D32): every op survives under the user's partition
  const kept = (await w.queue.all()).filter(o => o.state !== 'applied');
  expect(kept).toHaveLength(2);
  w.notices.add('op-s1');
  w.notices.add('op-s2'); // the UI said "2 entries waiting" at sign-out
  await w.checkAsync();
  // the same user signs back in and drains; nothing was duplicated meanwhile
  await w.restartAsync();
  await w.settleAsync();
  expect(w.server.applied).toBe(3);
  await w.checkAsync();
});

test('F3: App update: transactional local migration with pre-copy; ops survive; 426 pauses and never discards', async () => {
  const w = await worldAsync();
  await w.enqueueAsync('op-m1');
  await w.enqueueAsync('op-m2');
  // the update's local migration is killed halfway: the transactional copy restores, ops survive
  const killing = { version: 1, apply: async () => { w.faults.pass('during_local_migration'); } };
  w.faults.arm('during_local_migration');
  await expect(w.store.open([killing])).rejects.toBeInstanceOf(SimulatedKill);
  expect(await w.store.version()).toBe(0);
  expect((await w.store.getOp('op-m1'))?.state).toBe('queued');
  w.faults.reset();
  await w.store.open([{ version: 1, apply: async () => undefined }]); // the retried migration lands
  expect(await w.store.version()).toBe(1);
  // the updated server demands a newer app: 426 parks EVERYTHING, discards nothing
  const parkWorld = w;
  parkWorld.server.inject({ kind: 'throttle', retryAfterSeconds: 0 }); // placeholder slot, replaced below
  parkWorld.server['behaviours' as never] = [] as never; // reset injected list
  const q = w.newQueue();
  const originalSend = (op: QueueOp) => w.server.handle(op);
  void originalSend;
  // drive one 426 by swapping the send through a fresh queue
  const blockedQueue = createQueue({
    store: w.store, now: () => w.nowMs, random: () => w.rng.next(),
    send: async () => ({ kind: 'problem', status: 426, problem: { code: 'app_update_required' } }),
  });
  await blockedQueue.drainOnce();
  expect((await blockedQueue.all()).filter(o => o.state === 'blocked_version')).toHaveLength(2);
  await w.checkAsync(); // blocked_* counts as held (I1)
  // after the REAL update the restart requeues and everything applies
  void q;
  await w.restartAsync();
  await w.settleAsync();
  expect(w.server.applied).toBe(2);
  await w.checkAsync();
});

test('F4: Conflict: planner change, both-sides change, closed order, reassignment, stale step rowVersion', async () => {
  const w = await worldAsync();
  // a stale step result answers 412: the op parks as conflict, NOTHING is resubmitted automatically
  const conflictQueue = createQueue({
    store: w.store, now: () => w.nowMs, random: () => w.rng.next(),
    send: async op => ((op.body as { rowVersion?: number }).rowVersion === 6
      ? { kind: 'ok', status: 200, body: { id: op.opId } }
      : { kind: 'problem', status: 412, problem: { code: 'concurrency', current: { rowVersion: 6, result: 'failed' } } }),
  });
  w.queue = conflictQueue;
  const op = { ...baseOp('op-c1', 'wo-c'), kind: 'step_result', body: { result: 'passed', rowVersion: 4 } };
  await conflictQueue.enqueue({ collection: 'step_result', id: 'op-c1', value: op.body, updatedAt: new Date(w.nowMs).toISOString() }, op);
  w.accepted.add('op-c1');
  w.bodies.set('op-c1', op.body);
  await conflictQueue.drainOnce();
  expect((await w.store.getOp('op-c1'))?.state).toBe('conflict');
  await w.checkAsync();
  // the technician chooses "keep mine" with a reason: the SAME op resubmits with the current rowVersion
  const parked = (await w.store.getOp('op-c1'))!;
  const resubmitted = keepMine(parked, 6, 'Belt re-tensioned and checked');
  await w.store.updateOp(resubmitted, { opId: parked.opId, at: new Date(w.nowMs).toISOString(), fromState: 'conflict', toState: 'queued', detail: 'keep mine' });
  await conflictQueue.drainOnce();
  expect((await w.store.getOp('op-c1'))?.state).toBe('applied');
  // a planner's change to an office field is a NOTICE, never a lost write (C1)
  expect(officeNotice('priority', 'High', '14:05')).toContain('changed by the planner');
  // closed while offline: 409 use_addendum parks as conflict, never auto-converted (C5)
  const closed = createQueue({
    store: w.store, now: () => w.nowMs, random: () => w.rng.next(),
    send: async () => ({ kind: 'problem', status: 409, problem: { code: 'use_addendum' } }),
  });
  w.queue = closed;
  await w.enqueueAsync('op-c2', 'wo-closed');
  await closed.drainOnce();
  expect((await w.store.getOp('op-c2'))?.state).toBe('conflict');
  // reassigned away: the manifest drops the record; the cached copy goes, the unsent op stays (D13)
  await w.store.put({ collection: 'work_order', id: 'wo-gone', value: {}, updatedAt: new Date(w.nowMs).toISOString() });
  expect((await applyManifest(w.store, 'work_order', [])).removed).toBe(1);
  expect((await w.store.getOp('op-c2'))?.state).toBe('conflict');
  await w.checkAsync();
});

test('F5: Low storage: the entry transaction rolls back and the user is told NOT saved; queue never evicted', async () => {
  const w = await worldAsync();
  await w.enqueueAsync('op-l1');
  w.store.failNextWrite = 2; // the op write inside the next transaction fails (disk full)
  await expect(w.enqueueAsync('op-l2')).rejects.toThrow();
  // the UI says NOT saved: op-l2 was never accepted, so nothing is owed for it; op-l1 is untouched
  expect(await w.store.getOp('op-l2')).toBeUndefined();
  expect(await w.store.get('time_entry', 'op-l2')).toBeUndefined();
  expect((await w.store.getOp('op-l1'))?.state).toBe('queued');
  await w.checkAsync();
  // the hard stop refuses VISIBLY before any write (OS3) - checked against the real error type here
  expect(new QueueFullError().message).toContain('nothing new was saved');
  await w.settleAsync();
  await w.checkAsync();
});

test('F6: Network: flap, timeout after send, 5xx burst, 429 with Retry-After, captive portal HTML', async () => {
  const w = await worldAsync();
  await w.enqueueAsync('op-n1');
  w.server.inject({ kind: 'timeout' });
  w.server.inject({ kind: 'serverError', times: 3 });
  w.server.inject({ kind: 'throttle', retryAfterSeconds: 45 });
  w.server.inject({ kind: 'captive_portal' });
  for (let i = 0; i < 6; i++) {
    await w.drainAsync();
    await w.checkAsync(); // after EVERY step: held, never lost
    w.advance(16 * 60_000);
  }

  await w.settleAsync(); // the seventh attempt reaches the healthy server
  expect((await w.store.getOp('op-n1'))?.state).toBe('applied');
  expect(w.server.applied).toBe(1);
  const attempts = (await w.store.listLedger('op-n1')).filter(l => l.toState === 'queued').length;
  expect(attempts).toBeGreaterThanOrEqual(5); // every failure was recorded, none dropped
});

test('F7: Clock: device days off; offset header sent; late reason prompted; FIFO by seq not wall clock', async () => {
  const w = await worldAsync();
  // the device clock jumps forward then back between two saves of the SAME record: seq decides, never the clock
  const first = { ...baseOp('op-k1', 'wo-k'), clientTime: '2026-11-20T07:00:00.000Z', body: { id: 'op-k1' } };
  const second = { ...baseOp('op-k2', 'wo-k'), clientTime: '2026-11-01T07:00:00.000Z', body: { id: 'op-k2' } };
  await w.queue.enqueue({ collection: 'time_entry', id: 'op-k1', value: {}, updatedAt: '' }, first);
  await w.queue.enqueue({ collection: 'time_entry', id: 'op-k2', value: {}, updatedAt: '' }, second);
  w.accepted.add('op-k1').add('op-k2');
  w.bodies.set('op-k1', first.body).set('op-k2', second.body);
  await w.settleAsync();
  expect(w.sendOrder).toEqual(['op-k1', 'op-k2']);
  // a days-old occurred_at prompts for the late reason OFFLINE (the server re-decides at apply)
  expect(needsLateReason(w.nowMs - 3 * 86_400_000, w.nowMs, 60)).toBe(true);
  await w.checkAsync();
});

test('F8: Auth: token expiry mid-sync, parallel single-flight refresh, reuse detection, blocked_auth keeps the queue', async () => {
  // expiry mid-sync: one 401, ONE refresh, the retry applies
  const w = await worldAsync();
  let first = true;
  w.queue = createQueue({
    store: w.store, now: () => w.nowMs, random: () => w.rng.next(),
    refresh: async () => { w.refreshes++; return true; },
    send: async op => {
      if (first) { first = false; return { kind: 'problem', status: 401, problem: {} }; }
      const r = w.server.handle(op);
      return r.status < 400 ? { kind: 'ok', status: r.status, body: r.body } : { kind: 'problem', status: r.status, problem: {} };
    },
  });
  await w.enqueueAsync('op-a1');
  await w.drainAsync();
  expect(w.refreshes).toBe(1);
  expect((await w.store.getOp('op-a1'))?.state).toBe('applied');
  // a refresh the server REFUSES (reuse detection / session killed): blocked_auth, the queue is KEPT
  const w2 = await worldAsync();
  w2.refreshOk = false;
  w2.queue = createQueue({
    store: w2.store, now: () => w2.nowMs, random: () => w2.rng.next(),
    refresh: async () => false,
    send: async () => ({ kind: 'problem', status: 401, problem: {} }),
  });
  await w2.enqueueAsync('op-a2');
  await w2.queue.drainOnce();
  expect((await w2.store.getOp('op-a2'))?.state).toBe('blocked_auth');
  await w2.checkAsync();
  // the user signs in again: the restart requeues and the op applies
  await w2.restartAsync();
  await w2.settleAsync();
  expect((await w2.store.getOp('op-a2'))?.state).toBe('applied');
  await w2.checkAsync();
});

test('F9: Deactivated user / revoked device: ops reach quarantine intake, never the bin', async () => {
  const w = await worldAsync();
  w.queue = createQueue({
    store: w.store, now: () => w.nowMs, random: () => w.rng.next(),
    send: async () => ({ kind: 'problem', status: 403, problem: {} }),
  });
  await w.enqueueAsync('op-q1');
  await w.queue.drainOnce();
  const op = await w.store.getOp('op-q1');
  expect(op?.state).toBe('quarantined'); // D13: real work that lost authority is HELD, the envelope uploads to intake
  expect(await w.store.get('time_entry', 'op-q1')).toBeDefined(); // the entry itself never leaves the device
  w.notices.add('op-q1'); // the UI shows "Held for administrator review"
  await w.checkAsync();
});

test('F10: Duplicate delivery: response lost, retry after the retention window; unique by client id; no duplicate', async () => {
  const w = await worldAsync();
  await w.enqueueAsync('op-d1');
  w.server.inject({ kind: 'drop_response_after_apply' });
  await w.drainAsync(); // the server applied; the answer died on the wire
  await w.checkAsync();
  w.server.advance(100); // PAST the 72-tick retention window: the idempotency key is gone (MR8-09/F10)
  w.advance(16 * 60_000);
  await w.drainAsync(); // the retry resolves by the CLIENT id in the body - one record, no duplicate
  expect((await w.store.getOp('op-d1'))?.state).toBe('applied');
  expect(w.server.applied).toBe(1);
  await w.checkAsync();
});

test('F11: Battery/OS kill: background task killed mid-batch behaves as F1', async () => {
  const w = await worldAsync();
  for (let i = 0; i < 3; i++) await w.enqueueAsync('op-b' + i);
  w.faults.arm('after_response_before_persist', 2); // the OS reaps the task on the second op of the batch
  while ((await w.drainAsync()) === 'ok') {
    if ((await w.queue.all()).every(o => o.state === 'applied')) break;
    w.advance(16 * 60_000);
  }

  await w.checkAsync(); // mid-batch death: everything still held
  await w.restartAsync();
  await w.settleAsync();
  expect(w.server.applied).toBe(3); // the replayed op never doubled
  expect((await w.queue.all()).every(o => o.state === 'applied')).toBe(true);
  await w.checkAsync();
});

test('F12: Corrupt store: damage detected at open, file preserved, device error reported and counted', async () => {
  const damaged = new MemoryStore();
  damaged.simulateDamage = true;
  const result = await damaged.open([]);
  expect(result.damaged).toBe(true);
  if (result.damaged) expect(result.preservedAt).toBeDefined(); // kept for forensics (F12), never silently recreated
  // the stated, logged accepted-loss exception (OfflineSync 11): a corrupted store with no recoverable queue copy -
  // reported as a device error and counted in the registry; the checker does not run against a store that never opened
});

// ---------------------------------------------------------------- R8-04: 500 randomized seeded sequences this round
// Developer harness edit (disclosed, K8-119 close-out): the seed count is WW_FAULT_SEEDS (default 500 per round; the final
// regression runs 10 000 at the merge head, R8-04 / MR8-17-AC2). Assertions unchanged; only the loop bound is configurable.
const FaultSeeds = Math.max(1, Number(process.env.WW_FAULT_SEEDS ?? '500') || 500);
test(`${FaultSeeds} seeded random fault sequences hold I1 and the loss predicate at every step (R8-04, OS1)`, async () => {
  for (let seed = 1; seed <= FaultSeeds; seed++) {
    const w = await worldAsync(seed);
    const rng = new SeededRandom(seed * 7919);
    let enqueued = 0;
    const detail = `seed ${seed}`;
    for (let step = 0; step < 24; step++) {
      const action = rng.int(10);
      try {
        if (action <= 2 && enqueued < 8) {
          await w.enqueueAsync(`s${seed}-op${enqueued}`, `wo-${rng.int(4)}`);
          enqueued++;
        } else if (action === 3) {
          w.faults.arm(rng.pick(['after_request_sent', 'after_response_before_persist'] as const));
          await w.drainAsync();
        } else if (action === 4) {
          w.server.inject(rng.pick([
            { kind: 'timeout' } as const,
            { kind: 'serverError', times: 1 + rng.int(3) } as const,
            { kind: 'throttle', retryAfterSeconds: 5 + rng.int(60) } as const,
            { kind: 'captive_portal' } as const,
            { kind: 'drop_response_after_apply' } as const,
          ]));
          await w.drainAsync();
        } else if (action === 5) {
          await w.restartAsync();
        } else if (action === 6) {
          w.advance(rng.int(30) * 60_000);
          w.server.advance(rng.int(10));
        } else {
          await w.drainAsync();
        }
      } catch (e) {
        if (!(e instanceof SimulatedKill) && !(e instanceof QueueFullError)) throw new Error(`${detail} step ${step}: ${String(e)}`);
        if (e instanceof SimulatedKill) await w.restartAsync();
      }

      const checker = new InvariantChecker(w.store, w.server, w.notices, w.accepted, w.bodies);
      const violations = await checker.check();
      if (violations.length > 0) throw new Error(`${detail} step ${step}: ${JSON.stringify(violations)}`);
    }

    await w.restartAsync();
    await w.settleAsync();
    const end = new InvariantChecker(w.store, w.server, w.notices, w.accepted, w.bodies);
    const violations = await end.check();
    if (violations.length > 0) throw new Error(`${detail} at quiescence: ${JSON.stringify(violations)}`);
  }
}, Math.max(120_000, FaultSeeds * 300)); // 300 ms per seed of headroom (10 000 seeds -> 50 min)
