// Run 8 R4b MOB-20 / R8-41 / K8-57(3) / K8-61(3) (r4Contract Q7): the device status poll and the wipe handler.
// A final-sync wipe acknowledges, sends what it can inside the ADMIN-SET window, hands whatever is still held to the
// quarantine intake (the server keeps it for review, K8-60), wipes the store, reports "wiped" with the count the
// server did NOT take, then erases the keystore. "Wipe now" never syncs. Revoked sends held work to the intake.
// K8-66 (3)(4)+S5+S6: on a workstation EVERY partition's held ops go to the intake (each under its own user, S4) BEFORE
// 'wiped' is reported - the server retires the device secret at 'wiped' - and the 'wiped' count is the TRUE total not
// taken across all partitions (a refusal and an unopenable partition count). Nothing is ever dropped quietly.
import type { Queue, IntakeOutcome } from '../queue';
import type { LocalStore, OpState, QueueOp } from '../store/types';
import { deviceRowIdAsync } from '../auth/session';
import { deviceSecretSendAsync } from './secretClient';
import { log } from '../diag/log';
import { wipeFilesAsync } from '../sync/files';

export type DeviceStatus = 'ok' | 'revoked' | 'wipe_requested' | 'wipe_acknowledged';
export type DeviceStatusView = { status: DeviceStatus; finalSync: boolean; finalSyncWindowSeconds: number };
export type WipeOutcome = 'none' | 'wiped' | 'revoked';

const Statuses: readonly DeviceStatus[] = ['ok', 'revoked', 'wipe_requested', 'wipe_acknowledged'];

/** Ops that are still HELD on the device (everything not applied or withdrawn). */
const Done: readonly OpState[] = ['applied', 'withdrawn'];

/** Every held state (all but applied and withdrawn). */
const Held: readonly OpState[] = ['queued', 'in_flight', 'conflict', 'rejected', 'quarantined', 'blocked_auth', 'blocked_version', 'needs_attention'];

/** Ops the revoke path hands over: held and not yet in a server-decided resting state. */
const RevokeHeld: readonly OpState[] = ['queued', 'in_flight', 'needs_attention', 'blocked_auth', 'blocked_version'];

/** Between final-sync passes: short enough to use the window, long enough not to spin. */
const PassGapMs = 5_000;

/** GET /api/v1/mobile/devices/{id}/status with the device secret (R8-40); null when it cannot be read. */
export async function pollDeviceStatusAsync(): Promise<DeviceStatusView | null> {
  const id = await deviceRowIdAsync();
  if (!id) return null;
  const res = await deviceSecretSendAsync<{ status?: string; finalSync?: boolean; finalSyncWindowSeconds?: number }>(
    'GET', `/api/v1/mobile/devices/${id}/status`);
  if (res.kind !== 'ok' || res.body === null || typeof res.body !== 'object') return null;
  const status = res.body.status as DeviceStatus;
  if (!Statuses.includes(status)) return null;
  return {
    status,
    finalSync: res.body.finalSync === true,
    finalSyncWindowSeconds: typeof res.body.finalSyncWindowSeconds === 'number' ? Math.max(0, res.body.finalSyncWindowSeconds) : 0,
  };
}

/** POST /api/v1/mobile/devices/{id}/status {state, unsyncedCount} with the device secret (DeviceStatusReport). */
export async function reportDeviceStatusAsync(state: 'wipe_acknowledged' | 'wiped', unsyncedCount: number): Promise<unknown> {
  const id = await deviceRowIdAsync();
  if (!id) return null;
  return deviceSecretSendAsync('POST', `/api/v1/mobile/devices/${id}/status`, { state, unsyncedCount });
}

/**
 * K8-66: another workstation profile's partition. An opened one hands its held ops to the intake under its own user
 * (S4); one that cannot be opened is COUNTED (its last known waiting count, at least 1) - never silently 0 (S6).
 */
export type OtherPartition =
  | { userId: string; store: LocalStore; queue?: Queue }
  | { userId: string; unopenable: true; knownUnsynced: number };

type OpenPartition = { userId: string; store: LocalStore; queue?: Queue };

const isOpen = (p: OtherPartition): p is OpenPartition => 'store' in p;

export function createWipeHandler(o: {
  store: LocalStore;
  queue: Queue;
  syncNow: () => Promise<void>;
  intake: (ops: QueueOp[], author?: { userId?: string }) => Promise<IntakeOutcome>;
  report: (state: 'wipe_acknowledged' | 'wiped', unsyncedCount: number) => Promise<unknown>;
  eraseKeys: () => Promise<void>;
  onWiped?: () => void;
  /** K8-66: every OTHER partition on this device (workstation profiles); none on a personal device. */
  partitions?: () => Promise<OtherPartition[]>;
  /**
   * W5b (K8-88 owed): after the data is wiped and BEFORE the keys (and, on the web target, each partition's database) are
   * erased, every store connection is closed - an open connection blocks the database deletion, so the erase completes.
   */
  closeStores?: (stores: LocalStore[]) => Promise<void>;
  now?: () => number;
  sleep?: (ms: number) => Promise<void>;
}): { handle(view: DeviceStatusView): Promise<WipeOutcome> } {
  const now = o.now ?? (() => Date.now());
  const sleep = o.sleep ?? ((ms: number) => new Promise<void>(resolve => setTimeout(resolve, ms)));

  async function heldAsync(states?: readonly OpState[]): Promise<QueueOp[]> {
    const all = await o.queue.all();
    return all.filter(op => (states !== undefined ? states.includes(op.state) : !Done.includes(op.state)));
  }

  async function intakeAsync(ops: QueueOp[], author?: string): Promise<IntakeOutcome> {
    if (ops.length === 0) return { sent: [], failed: [] };
    try {
      return author !== undefined ? await o.intake(ops, { userId: author }) : await o.intake(ops);
    } catch {
      return { sent: [], failed: ops.map(op => op.opId) };
    }
  }

  async function reportAsync(state: 'wipe_acknowledged' | 'wiped', count: number): Promise<void> {
    try {
      await o.report(state, count);
    } catch {
      log('device.status_report_failed', { state });
    }
  }

  async function partitionsAsync(): Promise<OtherPartition[]> {
    if (o.partitions === undefined) return [];
    try {
      return await o.partitions();
    } catch {
      log('device.partitions_unreadable');
      return [];
    }
  }

  const unopenableCount = (parts: OtherPartition[]) =>
    parts.reduce((n, p) => n + (isOpen(p) ? 0 : Math.max(1, p.knownUnsynced)), 0);

  /** Hands every opened partition's still-held ops (minus those already taken) to the intake; answers what is left. */
  function otherHandOver(parts: OtherPartition[], states: readonly OpState[], markQuarantined: boolean): () => Promise<number> {
    const taken = new Map<string, Set<string>>();
    return async () => {
      let left = 0;
      for (const p of parts) {
        if (!isOpen(p)) continue;
        const mine = taken.get(p.userId) ?? new Set<string>();
        taken.set(p.userId, mine);
        try {
          const held = (await p.store.opsByState(...states)).filter(op => !mine.has(op.opId));
          if (held.length === 0) continue;
          const outcome = await intakeAsync(held, p.userId); // S4: the partition's user is the author
          for (const id of outcome.sent) mine.add(id);
          if (markQuarantined && p.queue !== undefined) {
            for (const id of outcome.sent) await p.queue.resolve(id, 'quarantined', 'device revoked: sent to the quarantine intake (K8-60)');
          }

          left += held.filter(op => !mine.has(op.opId)).length;
        } catch {
          log('device.partition_handover_failed');
          left += 1; // never silently 0
        }
      }

      return left;
    };
  }

  async function wipeAsync(view: DeviceStatusView): Promise<WipeOutcome> {
    const parts = await partitionsAsync();
    const unopenable = unopenableCount(parts);
    const handOver = otherHandOver(parts, Held, false);
    if (view.status === 'wipe_requested') {
      let othersHeld = 0;
      for (const p of parts) if (isOpen(p)) othersHeld += (await p.store.opsByState(...Held).catch(() => [] as QueueOp[])).length;
      await reportAsync('wipe_acknowledged', (await heldAsync()).length + othersHeld + unopenable);
    }

    if (view.finalSync) {
      // MOB-20-AC1: send what can be sent INSIDE the administrator's window - never long past it; the other
      // partitions' hand-over is retried inside the same window (K8-66 3)
      const start = now();
      const windowMs = view.finalSyncWindowSeconds * 1_000;
      while (now() - start < windowMs) {
        if ((await heldAsync(RevokeHeld)).length > 0) {
          try {
            await o.syncNow();
          } catch {
            log('device.final_sync_failed');
          }
        }

        const othersLeft = await handOver();
        if ((await heldAsync(RevokeHeld)).length === 0 && othersLeft === 0) break;
        const left = windowMs - (now() - start);
        if (left <= 0) break;
        await sleep(Math.min(PassGapMs, left));
      }
    }

    // whatever is still held goes to the quarantine intake (the server keeps it for review, K8-60) - ALL of it before
    // 'wiped' is reported, because the server retires the device secret at 'wiped' (K8-66 4)
    const held = await heldAsync();
    const outcome = await intakeAsync(held);
    const taken = new Set(outcome.sent);
    const activeNotTaken = held.filter(op => !taken.has(op.opId)).length;
    const othersNotTaken = await handOver(); // wipe now: the one attempt; final sync: whatever the window left
    const notTaken = activeNotTaken + othersNotTaken + unopenable; // the TRUE total across every partition

    await o.store.wipe(); // MOB-20-AC4: records, ops and ledger gone; the store stays usable (K8-21)
    for (const p of parts) {
      if (!isOpen(p)) continue;
      try {
        await p.store.wipe();
      } catch {
        log('device.partition_wipe_failed');
      }
    }

    await wipeFilesAsync(); // K8-83: every partition's downloaded files (the whole files root) go with the records

    await reportAsync('wiped', notTaken); // the administrator's choice is carried out; the loss is audited, never silent
    if (o.closeStores !== undefined) {
      try {
        await o.closeStores([o.store, ...parts.filter(isOpen).map(p => p.store)]);
      } catch {
        log('device.store_close_failed');
      }
    }
    try {
      await o.eraseKeys(); // R8-41: no keystore data either
    } catch {
      log('device.erase_failed');
    } finally {
      log('device.wiped', { count: notTaken });
      o.onWiped?.(); // the removed screen shows even when an erase step failed (logged, never silent)
    }
    return 'wiped';
  }

  return {
    async handle(view) {
      switch (view.status) {
        case 'ok':
          return 'none';

        case 'revoked': {
          // K8-60 / K8-66 S5: EVERY partition's held work goes to the intake and is quarantined locally
          const held = await heldAsync(RevokeHeld);
          const outcome = await intakeAsync(held);
          for (const opId of outcome.sent) await o.queue.resolve(opId, 'quarantined', 'device revoked: sent to the quarantine intake (K8-60)');
          await otherHandOver(await partitionsAsync(), RevokeHeld, true)();
          return 'revoked';
        }

        case 'wipe_requested':
        case 'wipe_acknowledged':
          return wipeAsync(view);
      }
    },
  };
}
