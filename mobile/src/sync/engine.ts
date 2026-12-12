// Run 8 R2 MR8-16 / OfflineSync section 6 (SQ-7): the foreground sync loop. Starts within 30 s of connectivity or
// app resume, drains the queue one op at a time, reconciles RECOVERED ops before any resend (I2, F10), keeps pulling
// while a 426 pauses sending, and never depends on a background task for correctness (AC4).
import type { SyncState } from '../ui/StateLine';
import type { Queue } from '../queue';
import type { QueueOp } from '../store/types';
import { log } from '../diag/log';

export type Network = { online: boolean; subscribe(cb: (online: boolean) => void): () => void };

/** R8-21: sync resumes within 30 s of connectivity returning while the app is foreground. */
export const ResumeWithinMs = 30_000;

const TickMs = 5_000; // well inside ResumeWithinMs; each tick is cheap when nothing is ready

export interface SyncEngine {
  start(): void;
  stop(): void;
  /** K8-66 (1)+S1: stops the loop AND waits for a pass in flight to finish; the pass sends nothing more once stopped. */
  stopAsync(): Promise<void>;
  syncNow(): Promise<void>;
  /** K8-114 (1) (scr-mob-sync "retry is automatic, Send now is manual"): a person's "Sync now" - one pass that sends
   *  every queued op NOW, skipping the network backoff but never a server Retry-After; each op at most once per tap. */
  sendNow(): Promise<void>;
  state(): Promise<SyncState>;
  /** W1 flake (MOB-24-R8-AC4): called after EVERY pass ends - the tick, connectivity, any screen's "Sync now" - so a
   *  screen showing the queue re-reads it when a pass it did not start moves an op. Returns the unsubscribe. */
  onPass(listener: () => void): () => void;
}

export function createSyncEngine(o: {
  queue: Queue;
  network: Network;
  pull: () => Promise<void>;
  reconcile: (opIds: string[]) => Promise<Record<string, 'applied' | 'quarantined' | 'conflict' | 'unknown'>>;
  /** R4b (K8-54 a, MOB-20): runs after every pass with the pass's start time and the ops as they were before it
   *  (the run report, the device report and the device status poll). A failure is logged, never the pass's. */
  afterPass?: (pass: { startedAt: string; before: QueueOp[] }) => Promise<void>;
  now?: () => number;
}): SyncEngine {
  const now = o.now ?? (() => Date.now());
  let timer: ReturnType<typeof setInterval> | undefined;
  let unsubscribe: (() => void) | undefined;
  let running = false;
  let current: Promise<void> | null = null; // the pass in flight
  let generation = 0; // K8-66 S1: stop() bumps it - a pass of an older generation sends nothing more
  let lastSyncedAtMs: number | undefined;
  const passListeners = new Set<() => void>();

  function passAsync(manual = false): Promise<void> {
    if (!o.network.online) return current ?? Promise.resolve();
    // K8-114 (1): a tap during an automatic pass runs its own send-now pass right after it, never folds into it
    if (running) return manual ? (current ?? Promise.resolve()).catch(() => undefined).then(() => passAsync(true)) : current ?? Promise.resolve();
    running = true;
    const mine = generation;
    current = passCoreAsync(mine, manual).finally(() => {
      running = false;
      current = null;
      for (const listener of [...passListeners]) {
        try {
          listener();
        } catch (e) {
          log('sync.pass_listener_failed', { reason: e instanceof Error ? e.name : 'listener' });
        }
      }
    });
    return current;
  }

  async function passCoreAsync(mine: number, manual: boolean): Promise<void> {
    {
      const startedAt = new Date(now()).toISOString();
      const before = o.afterPass !== undefined ? await o.queue.all() : [];
      // I2/F10: an op that was IN FLIGHT when the app died may already be applied - ask before any resend
      const inFlight = (await o.queue.all()).filter(op => op.state === 'in_flight');
      if (inFlight.length > 0) {
        const states = await o.reconcile(inFlight.map(op => op.opId)).catch(() => ({} as Record<string, never>));
        for (const op of inFlight) {
          const answer = states[op.opId];
          if (answer === 'applied' || answer === 'quarantined' || answer === 'conflict') {
            await o.queue.resolve(op.opId, answer);
          }
        }

        await o.queue.recover(); // the unknown rest returns to queued; the server replays idempotently
      }

      // MR8-16 text: a 426 pauses SENDING only - the pull keeps the device's picture of the day fresh
      await o.pull().catch(e => log('sync.pull_failed', { error: e instanceof Error ? e.name : 'pull' }));

      let sent = 0;
      // K8-114 (1): a manual pass skips the backoff once per op - the ops it already sent are not picked again
      const tried = new Set<string>();
      // K8-66 S1: the drain ends the moment the engine is stopped (a user switch): the next op is never sent
      // K8-127 (MR8-19-AC1): and the moment the network signal says offline - a pass that STARTED online (the tick, a
      // reconnect) never sends an op saved after the phone knew it was offline; the reconnect starts the next pass
      while (generation === mine && o.network.online) {
        const r = await o.queue.drainOnce(manual ? { skipBackoff: true, exclude: tried } : undefined);
        if (r.sent === 0) break;
        sent++;
        if (r.opId !== undefined) tried.add(r.opId);
      }
      if (generation !== mine) return; // stopped mid-pass: no reports on behalf of a session that has ended
      if (sent > 0 || (await o.queue.all()).every(op => op.state === 'applied' || op.state === 'withdrawn')) {
        lastSyncedAtMs = now();
      }

      if (o.afterPass !== undefined) {
        await o.afterPass({ startedAt, before }).catch(e => log('sync.after_pass_failed', { reason: e instanceof Error ? e.name : 'after_pass' }));
      }
    }
  }

  function stop(): void {
    generation++;
    if (timer !== undefined) clearInterval(timer);
    timer = undefined;
    unsubscribe?.();
    unsubscribe = undefined;
  }

  return {
    start() {
      unsubscribe ??= o.network.subscribe(online => { if (online) void passAsync(); });
      timer ??= setInterval(() => void passAsync(), TickMs);
      void passAsync(); // the app opening IS the trigger (AC4): no background time is ever required
    },

    stop,

    async stopAsync() {
      stop();
      await (current ?? Promise.resolve()).catch(() => undefined);
    },

    syncNow() {
      return passAsync();
    },

    sendNow() {
      return passAsync(true);
    },

    onPass(listener) {
      passListeners.add(listener);
      return () => { passListeners.delete(listener); };
    },

    async state(): Promise<SyncState> {
      const ops = await o.queue.all();
      const active = ops.filter(op => op.state !== 'applied' && op.state !== 'withdrawn');
      if (active.some(op => op.state === 'blocked_version')) return { kind: 'update_required' };
      if (active.length === 0) {
        return { kind: 'synced', at: lastSyncedAtMs !== undefined ? new Date(lastSyncedAtMs).toISOString() : undefined };
      }

      // W1 (scr-mob-sync Conflict / Rejected states: "1 needs your attention"): an entry waiting for a DECISION is never
      // reported as waiting to send - it will not be sent by itself
      const attention = active.filter(op => op.state === 'needs_attention' || op.state === 'blocked_auth'
        || op.state === 'conflict' || op.state === 'rejected').length;
      if (attention > 0) return { kind: 'attention', count: attention };
      const sendable = active.filter(op => op.state !== 'quarantined');
      // scr-mob-sync Quarantine notice: held entries wait for an administrator, not for the network
      if (sendable.length === 0) return { kind: 'held', count: active.length };
      return { kind: 'waiting', count: sendable.length, offline: !o.network.online };
    },
  };
}
