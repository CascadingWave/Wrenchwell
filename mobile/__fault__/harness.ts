// Run 8 MR8-03 (RED FIRST, before src/queue exists): the fault-injection harness. Named fault points, a fake server
// with the REAL idempotency semantics of ClientOperations.cs, a seeded reproducible generator (AC4) and the
// invariant checker for I1 and the written loss predicate (OfflineSync section 11). Deterministic by construction:
// no wall clock, no real network, no unseeded randomness (QA determinism rule, fork F-G3-1).
import type { LocalStore, OpState, QueueOp } from '../src/store/types';

// ---------------------------------------------------------------- fault points (Addendum 4.7)
export const FaultPointNames = [
  'before_commit', 'after_commit', 'after_request_sent', 'after_response_before_persist',
  'during_media_upload', 'during_local_migration', 'during_refresh',
] as const;

export type FaultPointName = typeof FaultPointNames[number];

/** Thrown by an armed fault point: the simulated process death (F1, F11). */
export class SimulatedKill extends Error {
  constructor(public readonly point: FaultPointName) { super(`simulated kill at ${point}`); }
}

export class FaultPoints {
  private armed = new Map<FaultPointName, number>();
  private counts = new Map<FaultPointName, number>();

  /** Kill at the nth pass through the point (1-based). */
  arm(point: FaultPointName, nth = 1): void { this.armed.set(point, nth); }

  reset(): void { this.armed.clear(); this.counts.clear(); }

  /** The queue and sync code call this at every named point. */
  pass(point: FaultPointName): void {
    const n = (this.counts.get(point) ?? 0) + 1;
    this.counts.set(point, n);
    const at = this.armed.get(point);
    if (at !== undefined && n === at) {
      this.armed.delete(point);
      throw new SimulatedKill(point);
    }
  }
}

// ---------------------------------------------------------------- seeded randomness (AC4: same seed = same sequence)
export class SeededRandom {
  private state: number;
  constructor(seed: number) { this.state = seed >>> 0; }

  /** mulberry32: pure, fast, reproducible. */
  next(): number {
    this.state = (this.state + 0x6D2B79F5) >>> 0;
    let t = this.state;
    t = Math.imul(t ^ (t >>> 15), t | 1);
    t ^= t + Math.imul(t ^ (t >>> 7), t | 61);
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  }

  int(maxExclusive: number): number { return Math.floor(this.next() * maxExclusive); }
  pick<T>(items: readonly T[]): T { return items[this.int(items.length)]; }
}

// ---------------------------------------------------------------- the fake server (ClientOperations.cs semantics)
export type FakeResponse = {
  status: number;
  body?: unknown;
  replayed?: boolean;
  retryAfterSeconds?: number;
  /** F6: a captive portal answers HTML; the client must treat it as a network failure */
  html?: boolean;
};

export type FakeBehaviour =
  | { kind: 'drop_response_after_apply' } // F1/F10: the server applied, the client never saw the answer
  | { kind: 'serverError'; times: number } // 5xx burst
  | { kind: 'throttle'; retryAfterSeconds: number }
  | { kind: 'timeout' }
  | { kind: 'captive_portal' };

type StoredKey = { hash: string; status: number; body: unknown; inFlight: boolean; storedAtTick: number };

/**
 * Mirrors backend ClientOperations.cs: unique (principal, key); same key + same hash replays the stored answer with
 * Idempotent-Replayed; same key + different hash 422; in flight 409; a failed (>=400) attempt KEEPS NOTHING; keys
 * expire after the retention window. Create routes honour a client id (MR8-10): same id + same payload replays,
 * different payload 422. Time is a logical tick the scenario advances (no wall clock).
 */
export class FakeServer {
  private keys = new Map<string, StoredKey>();
  private records = new Map<string, { body: string; response: unknown }>();
  private behaviours: FakeBehaviour[] = [];
  tick = 0;
  retentionTicks: number;
  applied = 0;

  constructor(options?: { retentionTicks?: number }) {
    // W6-I (K8-116 (1), DISCLOSED harness edit): the default window is the IN-FORCE idempotency.key_retention_hours of a
    // mobile organization - 720 (MR8-09 raises the platform's 72 for an organization's first mobile device) - so the
    // contract subset's retention_window matches the real server
    this.retentionTicks = options?.retentionTicks ?? 720;
  }

  inject(b: FakeBehaviour): void { this.behaviours.push(b); }

  advance(ticks: number): void { this.tick += ticks; }

  /**
   * The server's copy for the loss predicate: does an applied record carry this opId or client id? Review fix
   * R1b-9: a create stores under its CLIENT id when the body carries one, so the lookup follows the same rule,
   * and a 2xx recorded against the op's idempotency key also counts (the record exists under whichever key).
   */
  hasRecord(id: string, body?: unknown): boolean {
    if (this.records.has(id)) return true;
    const clientId = clientIdOf(body);
    if (clientId !== undefined && this.records.has(clientId)) return true;
    const key = this.keys.get(id);
    return key !== undefined && !key.inFlight && key.status >= 200 && key.status < 400;
  }

  handle(op: Pick<QueueOp, 'opId' | 'method' | 'path' | 'body'>): FakeResponse {
    const injected = this.behaviours.shift();
    if (injected) {
      switch (injected.kind) {
        case 'serverError':
          if (injected.times > 1) this.behaviours.unshift({ kind: 'serverError', times: injected.times - 1 });
          return { status: 503 };
        case 'throttle': return { status: 429, retryAfterSeconds: injected.retryAfterSeconds };
        case 'timeout': return { status: 0 };
        case 'captive_portal': return { status: 200, html: true };
        case 'drop_response_after_apply': {
          const applied = this.apply(op);
          if (applied.status < 400) return { status: 0 }; // applied server-side, answer lost on the wire
          return applied;
        }
      }
    }

    return this.apply(op);
  }

  private apply(op: Pick<QueueOp, 'opId' | 'method' | 'path' | 'body'>): FakeResponse {
    const hash = op.method + ' ' + op.path + ' ' + JSON.stringify(op.body ?? null);
    const prior = this.keys.get(op.opId);
    if (prior && this.tick - prior.storedAtTick <= this.retentionTicks) {
      if (prior.inFlight) return { status: 409, body: { code: 'operation_in_progress' } };
      if (prior.hash !== hash) return { status: 422, body: { code: 'operation_id_conflict' } };
      return { status: prior.status, body: prior.body, replayed: true };
    }

    // the client id path (MR8-10): after the key window, a create with the same record id replays by the id
    const clientId = clientIdOf(op.body);
    const recordKey = clientId ?? op.opId;
    const existing = this.records.get(recordKey);
    if (existing) {
      if (existing.body !== hash) return { status: 422, body: { code: 'client_id_conflict' } };
      return { status: 200, body: existing.response, replayed: true };
    }

    const entry: StoredKey = { hash, status: 0, body: undefined, inFlight: true, storedAtTick: this.tick };
    this.keys.set(op.opId, entry);
    const response = { id: clientId ?? op.opId, applied: true };
    this.records.set(recordKey, { body: hash, response });
    this.applied += 1;
    entry.status = 201;
    entry.body = response;
    entry.inFlight = false;
    return { status: 201, body: response };
  }

  /** A failed (>=400) FIRST attempt keeps nothing (ClientOperations.cs:79-83): the next retry starts clean. */
  failCurrent(opId: string): void {
    this.keys.delete(opId);
  }
}

function clientIdOf(body: unknown): string | undefined {
  if (body && typeof body === 'object' && 'id' in body && typeof (body as { id: unknown }).id === 'string') {
    return (body as { id: string }).id;
  }

  return undefined;
}

// ---------------------------------------------------------------- the invariant checker (OfflineSync 11)
export type Violation = { invariant: 'I1' | 'LOSS'; opId: string; detail: string };

const RestingStates: readonly OpState[] = ['queued', 'in_flight', 'applied', 'conflict', 'rejected', 'quarantined', 'withdrawn'];

/**
 * I1: every accepted entry is at ALL times in exactly one of the seven states (blocked_* and needs_attention count
 * as queued for I1: the op is still held and will be sent). LOSS: an entry the user saw as "Saved on this device"
 * with (a) no op on the device in any held state, (b) no applied server record by opId or client id, (c) no server
 * quarantine/conflict/rejection naming it and (d) no notice shown to the user.
 */
export class InvariantChecker {
  constructor(
    private readonly store: LocalStore,
    private readonly server: FakeServer,
    private readonly shownNotices: Set<string>,
    private readonly acceptedEntryOpIds: Set<string>,
    /** review fix R1b-9: an op cleared from the device can still be matched by its body's client id */
    private readonly acceptedBodies: Map<string, unknown> = new Map(),
  ) {}

  async check(): Promise<Violation[]> {
    const violations: Violation[] = [];
    for (const opId of this.acceptedEntryOpIds) {
      const op = await this.store.getOp(opId);
      const heldOnDevice = op !== undefined && (RestingStates.includes(op.state)
        || op.state === 'blocked_auth' || op.state === 'blocked_version' || op.state === 'needs_attention');
      if (op !== undefined && !heldOnDevice) {
        violations.push({ invariant: 'I1', opId, detail: `op is in no recognised state (${op.state})` });
      }

      const onServer = this.server.hasRecord(opId, op?.body ?? this.acceptedBodies.get(opId));
      const noticed = this.shownNotices.has(opId);
      if (!heldOnDevice && !onServer && !noticed) {
        violations.push({ invariant: 'LOSS', opId, detail: 'no device copy, no server record, no notice: the entry is lost' });
      }
    }

    return violations;
  }
}
