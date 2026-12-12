/**
 * Form keys of the scheduling screens (UX1 OF1): the mockups' keys (scr-pln-site-timezone, scr-pln-calendar-exclusions) and the remove
 * dialog of Developer ruling R1c-3. Every Cancel clears its key in the unsaved-changes tracker.
 */
export const PLN_SITE_TIMEZONE_FORM = 'pln-site-timezone';
export const PLN_CALENDAR_EXCEPTION_FORM = 'pln-calendar-exception';
export const PLN_CALENDAR_EXCEPTION_REMOVE_FORM = 'pln-calendar-exception-remove';

/** Run 4 R2b PM screens: the mockups' keys (scr-pm-form pm-form; the trigger editor pm-trigger; scr-pm-suspend pm-suspend, pm-resume,
 *  pm-retire; scr-pm-change-review pm-change-review). */
export const PM_FORM = 'pm-form';
export const PM_TRIGGER_FORM = 'pm-trigger';
export const PM_SUSPEND_FORM = 'pm-suspend';
export const PM_RESUME_FORM = 'pm-resume';
export const PM_RETIRE_FORM = 'pm-retire';
export const PM_CHANGE_REVIEW_FORM = 'pm-change-review';
/** Run 4 R3b: the skip dialog of scr-pm-detail (pm-skip, spec 7.5), the reject of a skip request and the KPI definition dialog of scr-pm-compliance. */
export const PM_SKIP_FORM = 'pm-skip';
export const PM_SKIP_REJECT_FORM = 'pm-skip-reject';
export const PM_KPI_DEFINITION_FORM = 'pm-kpi-definition';

/** Run 4 R4b: the skipped task group dialog of the Cycles tab (pm-skip-group, K53) and the scr-pm-import wizard (pm-import, K61). */
export const PM_SKIP_GROUP_FORM = 'pm-skip-group';
export const PM_IMPORT_FORM = 'pm-import';

/** Run 4 R5b (K87): the inspection screens' forms (ins-result, ins-existing, ins-addendum, ins-preuse) and the route form (pm-route). */
export const INS_RESULT_FORM = 'ins-result';
export const INS_EXISTING_FORM = 'ins-existing';
export const INS_ADDENDUM_FORM = 'ins-addendum';
export const INS_PREUSE_FORM = 'ins-preuse';
export const PM_ROUTE_FORM = 'pm-route';
/** Run 4 R5c: the schedule dialog of scr-ins-tracker-detail (allowed action schedule). */
export const INS_SCHEDULE_FORM = 'ins-schedule';

/** Run 4 R6a (K107): the schedule dialog (pln-schedule), the availability forms (pln-hours, pln-leave and the remove dialog) and the thaw dialog. */
export const PLN_SCHEDULE_FORM = 'pln-schedule';
export const PLN_HOURS_FORM = 'pln-hours';
export const PLN_LEAVE_FORM = 'pln-leave';
export const PLN_AVAILABILITY_REMOVE_FORM = 'pln-availability-remove';
export const PLN_THAW_FORM = 'pln-thaw';
/** Run 4 R6b (brief fe_r6b): the backlog's save-view dialog (pln-backlog-view) and the readiness panel's force ready dialog (pln-force-ready). */
export const PLN_BACKLOG_VIEW_FORM = 'pln-backlog-view';
export const PLN_FORCE_READY_FORM = 'pln-force-ready';

export const PLN_FORM_KEYS: readonly string[] = [
  PLN_SITE_TIMEZONE_FORM, PLN_CALENDAR_EXCEPTION_FORM, PLN_CALENDAR_EXCEPTION_REMOVE_FORM, PM_FORM, PM_TRIGGER_FORM, PM_SUSPEND_FORM, PM_RESUME_FORM, PM_RETIRE_FORM,
  PM_CHANGE_REVIEW_FORM, PM_SKIP_FORM, PM_SKIP_REJECT_FORM, PM_KPI_DEFINITION_FORM, PM_SKIP_GROUP_FORM, PM_IMPORT_FORM,
  INS_RESULT_FORM, INS_EXISTING_FORM, INS_ADDENDUM_FORM, INS_PREUSE_FORM, PM_ROUTE_FORM, INS_SCHEDULE_FORM,
  PLN_SCHEDULE_FORM, PLN_HOURS_FORM, PLN_LEAVE_FORM, PLN_AVAILABILITY_REMOVE_FORM, PLN_THAW_FORM,
  PLN_BACKLOG_VIEW_FORM, PLN_FORCE_READY_FORM,
];
