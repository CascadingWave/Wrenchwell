import { ApiError } from '../../core/api';

/**
 * Run 8 R4b (MR8-21, MR8-20, MOB-20, MOB-22, MOB-23, PLT-19-R8; K8-49, K8-50, K8-56, K8-57, K8-61, K8-62): the shapes of the BUILT
 * device routes (DeviceEndpoints.cs, MobileSyncEndpoints.cs, PushEndpoints.cs) and the words the device screens show. Never a secret,
 * token or credential value: the push credential is only ever "Set" (PushSettingsView.Credential).
 */

export interface DeviceRow {
  id: string;
  kind: 'native' | 'browser' | string;
  userId: string;
  userName: string;
  deviceName: string | null;
  platform: string | null;
  appVersion: string | null;
  mode: string | null;
  status: string;
  lastSignInAt: string | null;
  lastSyncAt: string | null;
  unsyncedCount: number | null;
  stale: boolean;
}

export interface DeviceDetail {
  row: DeviceRow;
  revokedAt: string | null;
  revokedReason: string | null;
  wipeRequestedAt: string | null;
  rowVersion: number;
}

export interface QuarantineItem {
  id: string;
  /** K8-66 S4: false when the named author never held a session on the device - the entry was recorded as the device owner. */
  authorVerified?: boolean;
  kind: string;
  method: string;
  path: string;
  reasonCode: string;
  status: string;
  deviceId: string;
  userId: string;
  userName: string | null;
  occurredAt: string | null;
  createdAt: string;
  decidedBy: string | null;
  decidedAt: string | null;
  decisionReason: string | null;
  /** K8-62(7), additive. */
  deviceName?: string | null;
  recordLabel?: string | null;
}

export interface SyncConflict {
  id: string;
  recordType: string;
  recordId: string;
  field: string;
  deviceValue: unknown;
  serverValue: unknown;
  status: string;
  raisedBy: string;
  raisedByName: string | null;
  raisedAt: string;
  resolvedBy: string | null;
  resolvedAt: string | null;
  resolutionReason: string | null;
  /** K8-62(7), additive. */
  workOrderNumber?: string | null;
}

export interface Bound {
  min: number;
  max: number;
  unit: string;
}

export interface DeviceSettings {
  horizonDays: number;
  storageLimitMb: number;
  offlineSignInHours: number;
  autoLockSeconds: number;
  pinFailures: number;
  workstationIdleMinutes: number;
  finalSyncWindowSeconds: number;
  uploadQuotaMbPerDay: number;
  refreshIdleDays: number;
  refreshAbsoluteDays: number;
  accessMinutes: number;
  /** K8-62 bounds ruling: the server's bounds keyed by field (MobileSettingBounds), the same table the save-time refusal uses. */
  bounds?: Record<string, Bound>;
}

export interface PushProposal {
  proposalId: string;
  version: number;
  provider: string;
  payloadMode: string;
  enabled: boolean;
  credentialSet: boolean;
  proposedBy: string;
  proposedByName: string | null;
  proposedAt: string;
}

export interface PushSettings {
  provider: string;
  payloadMode: string;
  enabled: boolean;
  credential: string | null;
  hostedExceptionAcknowledgedAt: string | null;
  hostedExceptionAcknowledgedBy: string | null;
  quietHoursRespected: boolean;
  badgeCountEnabled: boolean;
  version: number;
  pending: PushProposal | null;
}

/** The eight keyed forms of the devices group (form-keys.spec MEASURED_FORMS; the list filter is role="search"). */
export const DEV_FORMS = {
  revoke: 'dev-revoke', wipe: 'dev-wipe', cancelWipe: 'dev-cancel-wipe', mode: 'dev-mode', decision: 'dev-quarantine-decision',
  resolve: 'dev-conflict-resolve', settings: 'dev-settings', push: 'dev-push-settings',
} as const;

export const REASON_MESSAGE = 'Give a reason (3 to 500 characters).';

/** The server's reason rule (3 to 500 characters), checked first so nothing is sent without one. */
export function reasonError(reason: string): string | null {
  const t = reason.trim();
  return t.length >= 3 && t.length <= 500 ? null : REASON_MESSAGE;
}

export function platformWord(p: string | null | undefined): string {
  if (!p) return '-';
  return ({ ios: 'iOS', android: 'Android', web: 'Web' } as Record<string, string>)[p] ?? p;
}

const STATUS: Record<string, [string, string]> = {
  active: ['Active', 'success'],
  revoked: ['Revoked', 'danger'],
  wipe_requested: ['Wipe pending', 'warning'],
  wipe_acknowledged: ['Wipe in progress', 'warning'],
  wiped: ['Wiped', 'neutral'],
};

export const statusWord = (s: string) => STATUS[s]?.[0] ?? s;
export const statusTone = (s: string) => STATUS[s]?.[1] ?? 'neutral';
export const modeWord = (m: string | null | undefined) => (m === 'workstation' ? 'Workstation (shared)' : m === 'personal' ? 'Personal' : '-');

/** The device's name, or a stand-in when the app has not reported one yet. */
export const deviceNameOf = (r: DeviceRow) => r.deviceName || (r.kind === 'browser' ? 'Browser session' : 'Unnamed device');

/** "7 entries", "1 entry". */
export function entries(n: number): string {
  return n === 1 ? '1 entry' : `${n} entries`;
}

const KIND: Record<string, string> = {
  time_entry: 'Time entry', step_result: 'Step result', reading: 'Reading', note: 'Note', photo: 'Photo', safety_ack: 'Safety acknowledgement',
  signature: 'Signature', closeout: 'Closeout', transition: 'Status change', stock_issue: 'Stock issue',
};

/** Op kinds the server replays as the original user on accept (MobileQuarantineService.FactKinds); others are reviewed only. */
const FACT_KINDS = ['time_entry', 'step_result', 'reading', 'note', 'photo', 'safety_ack'];

export const kindWord = (k: string) => KIND[k] ?? (k.charAt(0).toUpperCase() + k.slice(1)).replace(/_/g, ' ');
export const isFact = (k: string) => FACT_KINDS.includes(k);

/** A held entry in words: "Time entry on WO-001284" (never the raw API path). */
export function entryLabel(q: QuarantineItem): string {
  return q.recordLabel ? `${kindWord(q.kind)} on ${q.recordLabel}` : kindWord(q.kind);
}

export const heldStatusWord = (s: string) => ({ held: 'Held', accepted: 'Accepted', rejected: 'Rejected' } as Record<string, string>)[s] ?? s;
export const heldReasonWord = (s: string) =>
  ({ device_revoked: 'device revoked', user_deactivated: 'user deactivated', auth_lost: 'sign-in lost' } as Record<string, string>)[s] ?? s.replace(/_/g, ' ');

/** "scheduledDate" -> "Scheduled date", "priority" -> "Priority". */
export function fieldWord(f: string): string {
  const words = f.replace(/_/g, ' ').replace(/([a-z])([A-Z])/g, '$1 $2').toLowerCase();
  return words.charAt(0).toUpperCase() + words.slice(1);
}

/** A conflict value in words: text as is, anything else as compact JSON. */
export function valueText(v: unknown): string {
  if (v === null || v === undefined) return '-';
  return typeof v === 'string' ? v : JSON.stringify(v);
}

/** The server's sentence for a refused call (problem detail), else a generic one. */
export function refusal(e: unknown): string {
  const err = e as ApiError;
  return err?.problem?.detail || 'The change could not be made. Nothing was changed.';
}
