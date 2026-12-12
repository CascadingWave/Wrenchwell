import { fmt } from '../../core/i18n';
import { food } from '../../core/strings/food';

/**
 * Run 15 R8 (FDA-47, FDA-54, FDA-55, FDA-57; spec Pack D R8 4.1, 4.6, 4.7, 4.9): the small pure helpers of the R8 screens. Imported only by lazy
 * chunks (food floor, pack records, reports, packs).
 */

/** One item of GET /food/floor (FoodFloorItem). */
export interface FoodFloorItem {
  kind: string; title: string; id: string; assetId?: string | null; assetTag?: string | null; dueAt?: string | null; state: string; overdue: boolean; link?: string | null;
}

/** GET /food/floor?siteId= (FoodFloorView). */
export interface FoodFloorView { siteId: string; asOf: string; items: FoodFloorItem[] }

/**
 * The screen an item opens (one tap): the work order, the review task, the calibration record. The server's link names the API resource
 * (/review-tasks/{id}, /inventory/calibration/{id}), so the known kinds map to their app routes by id; any other kind follows the server's
 * in-app link (a path, never another origin), else stays on the list.
 */
export function floorLink(i: Pick<FoodFloorItem, 'kind' | 'id' | 'link'>): string[] {
  if (i.kind === 'work_order') return ['/work-orders', i.id];
  if (i.kind === 'review_task') return ['/reviews', i.id];
  if (i.kind === 'calibration_draft') return ['/parts/calibration', i.id];
  const l = i.link ?? '';
  return l.startsWith('/') && !l.startsWith('//') ? [l] : ['/food/floor'];
}

/** The code and the named extensions of a refusal body. */
function bodyOf(x: unknown): Record<string, unknown> | null {
  const b = (x as { body?: unknown } | null)?.body;
  return b && typeof b === 'object' ? (b as Record<string, unknown>) : null;
}

/**
 * Run 15 R8 (FDA-47-AC2/AC3): the readable text of a pack record's occurrence refusal and the field it belongs under: 422
 * occurrence_late_reason_required (field = the layout's reason field, the margin in minutes) and 422 occurrence_future_time (field = the time
 * field). Null for any other answer.
 */
export function occurrenceRefusal(x: unknown): { field: string | null; text: string } | null {
  const b = bodyOf(x);
  const code = typeof b?.['code'] === 'string' ? (b['code'] as string) : null;
  const field = typeof b?.['field'] === 'string' && b['field'] ? (b['field'] as string) : null;
  if (code === 'occurrence_late_reason_required') {
    const m = b?.['lateMarginMinutes'];
    return { field: field ?? 'late_reason', text: fmt(food.r8.occurrence.late, { minutes: typeof m === 'number' ? m : '?' }) };
  }
  if (code === 'occurrence_future_time') return { field: field ?? 'occurred_at', text: food.r8.occurrence.future };
  return null;
}

/** Run 15 R8 (FDA-57): the readable kind of a pack switch-off blocker this round adds; null for the others (their label stands alone). */
export function blockerKindText(kind: string | null | undefined): string | null {
  return kind ? (food.r8.blockers[kind] ?? null) : null;
}

/** Run 15 R8 (FDA-54): a calibration result (pass, fail, adjusted) in words; any other stored value as stored; null when none. */
export function calibrationResultText(v: unknown): string | null {
  if (typeof v !== 'string' || !v) return null;
  return food.r8.results[v] ?? v;
}
