/**
 * Run 4 Gate 4 G4-C1 (K22): the Run 3 "Schedule" step of the work order detail. An order with a PM origin is scheduled only through the
 * planning command (its hard maximum, history and frozen week), so its Schedule button (keyed on pmCycleId, CR-6) opens the "Schedule to..." screen instead of
 * posting the Run 3 transition. Any other order keeps the Run 3 dialog; when the server refuses it (409 schedule_use_planning, a site
 * with a frozen week) the server's own message is shown.
 */
export const USE_PLANNING_CODE = 'schedule_use_planning';
export const USE_PLANNING_FALLBACK = 'Schedule this work order through planning (Schedule to...).';

/** The planning route for the transition, or null when the Run 3 transition applies. */
export function planningScheduleRoute(v: { id: string; pmScheduleId?: string | null; pmCycleId?: string | null } | null | undefined, code: string): string[] | null {
  // Gate 4 self-review CR-6: keyed on the PM cycle, the field the server refuses the Run 3 schedule on (a PM follow-up order has no cycle)
  if (!v || code !== 'schedule' || !v.pmCycleId) return null;
  return ['/scheduling/schedule', v.id];
}

/** The refusal body for a 409 schedule_use_planning: the server's message as given, else the fallback (never empty). */
export function usePlanningText(detail: string | null | undefined): string {
  return detail?.trim() ? detail.trim() : USE_PLANNING_FALLBACK;
}
