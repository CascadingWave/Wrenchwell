// Run 8 R4b MOB-23 / K8-54(a) / K8-57(1) (r4Contract Q3): the device report. The app reports its name, OS, app
// version, build and unsynced count through PUT /mobile/devices/{device row id} - EXACTLY the UpdateOwnDeviceRequest
// members, NEVER a mode (administrator-set) and never the device secret (R8-40) - and each sync run through
// POST /mobile/sync/runs in the server's own vocabulary (MobileSyncService.cs: completed | partial | failed).
import { client, deviceRowIdAsync, requestContext } from '../auth/session';
import type { OpState, QueueOp } from '../store/types';
import { log } from '../diag/log';

export type DeviceReportBody = { deviceName: string | null; osVersion: string | null; appVersion: string; build: string; unsyncedCount: number };

export type SyncRunBody = {
  applied: number; conflicts: number; rejected: number; quarantined: number; withdrawn: number;
  unsyncedAfter: number; appVersion: string; result: 'completed' | 'partial' | 'failed'; startedAt: string;
};

/** UpdateOwnDeviceRequest.DeviceName is bounded at 100 characters on the server. */
const MaxDeviceName = 100;

/** Every state but applied and withdrawn is still HELD on the device (I1). */
const NotHeld: readonly OpState[] = ['applied', 'withdrawn'];

export function deviceReportBody(o: {
  deviceName?: string | null; osVersion?: string | null; appVersion: string; build: string; unsyncedCount: number;
}): DeviceReportBody {
  const name = o.deviceName?.trim() ?? '';
  return {
    deviceName: name.length > 0 ? name.slice(0, MaxDeviceName) : null,
    osVersion: o.osVersion ?? null,
    appVersion: o.appVersion,
    build: o.build,
    unsyncedCount: o.unsyncedCount,
  };
}

export function unsyncedCount(ops: QueueOp[]): number {
  return ops.filter(op => !NotHeld.includes(op.state)).length;
}

/** Counts only the ops that ENTERED a state during the run (an op already in it before is not re-counted). */
export function syncRunReport(o: { startedAt: string; appVersion: string; before: QueueOp[]; after: QueueOp[] }): SyncRunBody {
  const was = new Map(o.before.map(op => [op.opId, op.state] as const));
  const entered = (state: OpState) => o.after.filter(op => op.state === state && was.get(op.opId) !== state).length;
  const unsyncedAfter = unsyncedCount(o.after);
  return {
    applied: entered('applied'),
    conflicts: entered('conflict'),
    rejected: entered('rejected'),
    quarantined: entered('quarantined'),
    withdrawn: entered('withdrawn'),
    unsyncedAfter,
    appVersion: o.appVersion,
    result: unsyncedAfter === 0 ? 'completed' : 'partial',
    startedAt: o.startedAt,
  };
}

/** The install's own facts: the name defaults to the model (expo-device), the build from the build configuration. */
export function deviceFacts(): { deviceName: string | null; osVersion: string | null; appVersion: string; build: string } {
  let deviceName: string | null = null;
  let osVersion: string | null = null;
  try {
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const Device = require('expo-device') as { modelName?: string | null; osVersion?: string | null };
    deviceName = Device.modelName ?? null;
    osVersion = Device.osVersion ?? null;
  } catch {
    // no device module (web test target): the server keeps what it has
  }

  return {
    deviceName,
    osVersion,
    appVersion: requestContext().appVersion,
    build: process.env.EXPO_PUBLIC_APP_BUILD ?? requestContext().appVersion,
  };
}

/** W5b (MR8-11-AC5, K8-101 (5)): a damaged local store was found and not yet reported (each report adds one on the server). */
let storeDamagedPending = false;

/** W5b: the damaged-store screen marks the damage; the NEXT device report carries storeDamaged: true (once). */
export function markStoreDamaged(): void {
  storeDamagedPending = true;
}

/** MOB-23-AC1: PUT /api/v1/mobile/devices/{device row id} with the five members (never a mode). */
export async function reportDeviceAsync(o: { unsyncedCount: number }): Promise<void> {
  const id = await deviceRowIdAsync();
  if (!id) return; // not registered yet: the next pass reports
  const damaged = storeDamagedPending;
  const body = { ...deviceReportBody({ ...deviceFacts(), unsyncedCount: o.unsyncedCount }), ...(damaged ? { storeDamaged: true } : {}) };
  const res = await client().put(`/api/v1/mobile/devices/${id}`, body);
  if (res.kind !== 'ok') log('device.report_failed', { status: res.kind === 'problem' ? res.status : 0 });
  else if (damaged) storeDamagedPending = false;
}

/**
 * W5b (MR8-11-AC5): a damaged store runs no engine, so no pass reports - the damaged-store screen sends the device report
 * itself with storeDamaged: true and the unsynced count UNKNOWN (null: the damaged file cannot be counted, never a made-up 0).
 */
export async function reportStoreDamagedAsync(): Promise<void> {
  markStoreDamaged();
  try {
    const id = await deviceRowIdAsync();
    if (!id) return; // not registered yet: the next report carries it
    const res = await client().put(`/api/v1/mobile/devices/${id}`, { ...deviceReportBody({ ...deviceFacts(), unsyncedCount: 0 }), unsyncedCount: null, storeDamaged: true });
    if (res.kind === 'ok') storeDamagedPending = false;
    else log('device.report_failed', { status: res.kind === 'problem' ? res.status : 0 });
  } catch {
    log('device.report_failed', { status: 0 });
  }
}

/** MOB-23-AC2: POST /api/v1/mobile/sync/runs with the run's report. */
export async function reportSyncRunAsync(body: SyncRunBody): Promise<void> {
  const res = await client().post('/api/v1/mobile/sync/runs', body);
  if (res.kind !== 'ok') log('sync.run_report_failed', { status: res.kind === 'problem' ? res.status : 0 });
}
