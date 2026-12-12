import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { saf } from '../../core/strings/safety';
import { localInZone } from '../assets/models';
import { LayoutEntryKind, LayoutField, PackLayout, PackType, itemsOf, refusal } from '../pack-records/pack-models';

// Run 12 R5 (SAF-37 to SAF-44; spec R5 section 5; F504, F514): the API shapes of the lockout screens (camelCase JSON of SafetyR5Endpoints,
// Retention.Contracts/LockoutR12Contracts.cs; docs/api/openapi.v1.json). Imported only by the lazy safety chunks.

export const LOCKOUT_TYPE = 'lockout_record';
export const EXCHANGE_TYPE = 'procedure_exchange';

export interface LockoutDevice {
  id: string;
  deviceId: string;
  deviceKind: string | null;
  pointLabel: string | null;
  energyType: string | null;
  status: string;
  appliedBy: string;
  appliedByName: string | null;
  appliedAt: string;
  removedBy: string | null;
  removedByName: string | null;
  removedAt: string | null;
  removalByOtherAvailable: boolean;
  warnings: string[];
}

export interface LockoutStep {
  id: string;
  seq: number;
  code: string;
  status: string;
  actorUserId: string;
  actorName: string | null;
  occurredAt: string;
  method: string | null;
  methodNote: string | null;
  verifiedAt: string | null;
  outOfOrder: boolean;
  reason: string | null;
  statusReason: string | null;
}

export interface LockoutNotice {
  id: string;
  phase: string;
  notifiedUserIds: string[];
  notifiedNames: string[];
  how: string | null;
  actorUserId: string;
  occurredAt: string;
}

export interface LockoutParticipant {
  entryId: string;
  userId: string;
  name: string | null;
  crew: string | null;
  status: string;
  exposed: boolean;
}

export interface LockoutResponsible {
  entryId: string;
  role: string;
  userId: string;
  name: string | null;
  status: string;
  basis: string | null;
  namedBy: string;
}

export interface LockoutPendingHandover {
  fromUserId: string;
  fromName: string | null;
  toUserId: string;
  toName: string | null;
  acknowledgedAt: string;
}

/** GET /lockout-records/{id}. */
export interface LockoutRecord {
  id: string;
  status: string;
  siteId: string;
  workOrderId: string | null;
  workOrderNumber: string | null;
  workOrderStatus: string | null;
  assetId: string | null;
  procedureRevisionId: string | null;
  procedureDocumentId: string | null;
  procedureRevisionNo: number | null;
  procedureIdentifier: string | null;
  groupMode: boolean;
  workDescription: string | null;
  noProcedureReason: string | null;
  openedAt: string;
  closedAt: string | null;
  sealedRegulated: boolean;
  rowVersion: number;
  removalByOtherAvailable: boolean;
  shiftEndAt: string | null;
  devices: LockoutDevice[];
  steps: LockoutStep[];
  notifications: LockoutNotice[];
  participants: LockoutParticipant[];
  responsible: LockoutResponsible[];
  pendingHandover: LockoutPendingHandover | null;
  warnings: string[];
}

/** GET /lockout-records/open: one row. */
export interface LockoutOpenItem {
  id: string;
  siteId: string;
  workOrderId: string | null;
  workOrderNumber: string | null;
  workOrderStatus: string | null;
  devicesApplied: number;
  responsibleUserId: string | null;
  responsibleName: string | null;
  openedAt: string;
}

/** GET /lockout-records/skipped-steps: one row. */
export interface LockoutSkippedItem {
  entryId: string;
  recordId: string;
  siteId: string;
  workOrderId: string | null;
  workOrderNumber: string | null;
  code: string;
  status: string;
  reason: string | null;
  outOfOrder: boolean;
  actorUserId: string;
  actorName: string | null;
  occurredAt: string;
}

export interface ExchangeSignature {
  slotNo: number;
  slotLabel: string | null;
  signerUserId: string;
  signerName: string;
  signedAt: string;
  meaning: string;
}

/** GET /procedure-exchanges/{id}. */
export interface ProcedureExchange {
  id: string;
  status: string;
  siteId: string;
  workOrderId: string | null;
  workOrderNumber: string | null;
  fields: Record<string, string | null>;
  signatures: ExchangeSignature[];
  createdAt: string;
  closedAt: string | null;
  sealedRegulated: boolean;
  rowVersion: number;
}

/** A work order as the picker offers it. */
export interface WoOption {
  id: string;
  number: string;
  title: string;
}

/** The release steps of the shipped structure (shown in the release panel; the step choices themselves come from the layout). */
export const RELEASE_STEPS = ['area_inspected', 'employees_positioned', 'affected_notified_after'];
export const CONTINUES = 'verification_continues';
export const VERIFICATION = 'verification_of_isolation';

/** An instant shown on the site's wall clock with the zone named ("2026-11-18 09:30 (America/Chicago)"). */
export function zoned(iso: string | null | undefined, zone: string): string {
  if (!iso) return saf.common.dash;
  const ms = Date.parse(iso);
  return Number.isNaN(ms) ? saf.common.dash : fmt(saf.lockout.at, { time: localInZone(ms, zone || 'UTC').replace('T', ' '), zone: zone || 'UTC' });
}

/** A code shown by its label, else as words. */
export function labelFrom(map: Record<string, string>, code: string | null | undefined): string {
  if (!code) return saf.common.dash;
  return map[code] ?? code.charAt(0).toUpperCase() + code.slice(1).replace(/_/g, ' ');
}

/** The layout in force of a pack record type (GET /pack-records/types); null when the type is not offered (pack off, or no read). */
export async function readLayout(api: Api, typeCode: string): Promise<{ type: PackType; layout: PackLayout | null } | null> {
  try {
    const t = itemsOf<PackType>(await api.get<unknown>('/pack-records/types')).find((x) => x.code === typeCode);
    return t ? { type: t, layout: t.layout ?? null } : null;
  } catch {
    return null;
  }
}

/**
 * Run 12 R5b (R5-D1, F868): the people a lockout record's person lists offer (responsible, handover, notices) from the record-scoped read
 * GET /lockout-records/{id}/people (active people at the record's site, id and display name only, to a caller who views the record); never
 * GET /users (users.view). An empty list when the read is refused.
 */
export async function readRecordPeople(api: Api, recordId: string): Promise<{ id: string; name: string }[]> {
  try {
    return itemsOf<{ id: string; name: string }>(await api.get<unknown>(`/lockout-records/${encodeURIComponent(recordId)}/people`)).map((p) => ({ id: p.id, name: p.name }));
  } catch {
    return [];
  }
}

/** An entry kind of a layout. */
export const entryKind = (layout: PackLayout | null | undefined, code: string): LayoutEntryKind | null => layout?.entryKinds?.find((k) => k.code === code) ?? null;

/** A field of an entry kind. */
export const kindField = (kind: LayoutEntryKind | null, code: string): LayoutField | null => kind?.fields?.find((f) => f.code === code) ?? null;

/** The items a 409 close_requirements_open names (body.items, strings), else []. */
export function closeItems(e: unknown): string[] {
  const body = (e as ApiError | null)?.body as { code?: unknown; items?: unknown } | null;
  return body?.code === 'close_requirements_open' && Array.isArray(body.items) ? body.items.filter((x): x is string => typeof x === 'string') : [];
}

/**
 * The per-field errors of a refused lockout write. A validation problem names its fields (errors map); a coded refusal is placed on the field
 * it belongs to (skip_reason_required on the reason; the three facts of a removal by another as the server lists them, "verifiedBy needs ...").
 */
export function lockoutFieldErrors(e: unknown, names: Record<string, string>): Record<string, string> {
  const out: Record<string, string> = {};
  if (e instanceof ApiError) {
    for (const [k, v] of Object.entries(e.fieldErrors())) {
      const key = names[k] ?? names[k.charAt(0).toLowerCase() + k.slice(1)];
      if (key && !out[key]) out[key] = v;
    }
  }
  const { code, detail } = refusal(e);
  const body = (e as ApiError | null)?.body as { problems?: unknown } | null;
  if (Array.isArray(body?.problems)) {
    for (const p of body.problems) {
      if (typeof p !== 'string') continue;
      const field = p.split(' ')[0];
      const key = names[field];
      if (key && !out[key]) out[key] = p.charAt(0).toUpperCase() + p.slice(1) + '.';
    }
  }
  if (code && names[code] && detail && !out[names[code]]) out[names[code]] = detail;
  return out;
}
