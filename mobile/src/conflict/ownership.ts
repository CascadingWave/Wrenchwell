// Run 8 R2 MOB-09-R8 / OfflineSync section 9 (D11, D12, OS6): the app side of the conflict rules. The ownership map
// is RULE DATA served in GET /mobile/config (fieldOwnership); the code only consumes it. "Keep mine" resubmits the
// SAME op with the current rowVersion and a reason (a recorded correction, C3) - at most 3 times, then the op parks
// as needs_attention instead of looping (OS6). Nothing here ever discards a value.
import type { QueueOp } from '../store/types';

export const MaxKeepMine = 3; // OS6

export type OwnershipMap = { technician: string[]; office: string[] };

/** The default map mirrors docs/work-orders/field-ownership.md; the served rule data replaces it when present. */
const DefaultMap: OwnershipMap = {
  technician: ['time', 'notes', 'photos', 'readings', 'step_results', 'signatures', 'safety_acks', 'parts_used', 'completion'],
  office: ['title', 'description', 'priority', 'assignment', 'schedule', 'due_date', 'location', 'asset', 'type', 'planned_work'],
};

export function ownerOf(field: string, map: OwnershipMap = DefaultMap): 'technician' | 'office' | 'unknown' {
  if (map.technician.includes(field)) return 'technician';
  if (map.office.includes(field)) return 'office';
  return 'unknown';
}

/** C1 (MOB-09-R8-AC1): an office-owned change is a NOTICE, never a lost write - who, when and the value. */
export function officeNotice(field: string, value: string, at: string): string {
  const label = field.length === 0 ? field : field[0].toUpperCase() + field.slice(1).replace(/_/g, ' ');
  return `${label} changed by the planner at ${at}: ${value}`;
}

/**
 * C3 "keep mine" (MR8-18-AC1): the SAME op re-queues with the server's CURRENT rowVersion and the reason recorded
 * in the body (the server stores it as a correction). After MaxKeepMine resubmits the op parks (OS6).
 */
export function keepMine(op: QueueOp & { resubmits?: number }, currentRowVersion: number, reason: string): QueueOp & { resubmits: number } {
  const cleaned = reason.trim();
  if (cleaned.length === 0) throw new Error('A correction needs a reason.');
  const resubmits = (op.resubmits ?? 0) + 1;
  if (resubmits > MaxKeepMine) {
    // fix 3 (verify_48f3a92 #6): the park is REAL - the marker takes the op out of the drain set (OS6: never a
    // loop); it stays visible under Needs attention until the office or a withdrawal decides it
    return { ...op, resubmits: op.resubmits ?? MaxKeepMine, state: 'needs_attention', lastErrorCode: 'resubmit_limit' };
  }

  const body = { ...(op.body as Record<string, unknown> | undefined ?? {}), rowVersion: currentRowVersion, correctionReason: cleaned };
  return { ...op, body, resubmits, state: 'queued', nextAttemptAt: undefined };
}
