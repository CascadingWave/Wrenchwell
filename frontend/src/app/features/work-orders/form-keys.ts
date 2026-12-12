/**
 * Form keys of the work order screens (UX1 OF1: one constant per form, never repeated as a string elsewhere). Each is the
 * data-ww-form of its mockup (scr-wom-list, -add, -detail, -type-list, -status-reasons, -priority-list) or, for forms the mockups do not
 * draw, a name in the same pattern. Every Cancel of one of these forms clears its key in the unsaved-changes tracker.
 */
export const WOM_LIST_FILTER_FORM = 'wom-list-filter';
export const WOM_ADD_FORM = 'wom-add';
export const WOM_EDIT_FORM = 'wom-edit';
export const WOM_TRANSITION_FORM = 'wom-transition';
export const WOM_OCCURRED_FORM = 'wom-occurred';
export const WOM_SAFETY_FORM = 'wom-safety';
export const WOM_TYPE_FORM = 'wom-type';
export const WOM_STATUS_FORM = 'wom-status';
export const WOM_REASON_FORM = 'wom-reason';
/** R1b WOM-06: the priority edit dialog of scr-wom-priority-list. */
export const WOM_PRIORITY_FORM = 'wom-priority';
/** R2b WOM-40: the add-requirement form of the custom field requirements section on scr-wom-type-list. */
export const WOM_FIELD_REQ_FORM = 'wom-field-requirement';
/** R3b WOM-09/WOM-11: scr-wom-assign (contract F51). */
export const WOM_ASSIGN_FORM = 'wom-assign';
/** R3b WOM-34: the decision dialog of scr-wom-approval (contract F51; the mockup draws it as wom-approval). */
export const WOM_APPROVAL_DECISION_FORM = 'wom-approval-decision';
/** R3b WOM-09 AS2 / WOM-11: the pick dialog of scr-wom-detail when the picker's qualifications warn (the mockups do not draw it). */
export const WOM_PICK_FORM = 'wom-pick';
/** R4b WOM-16 / MOB-26: the search of scr-wom-my-work (a filter form: role="search", not tracked; key as the mockup draws it). */
export const WOM_MY_WORK_FILTER_FORM = 'wom-my-work-filter';
/** R4b WOM-27: the start gate of scr-wom-execute (the reason of a soft override; the mockup draws it as wom-start-gate). */
export const WOM_START_GATE_FORM = 'wom-start-gate';
/** R4b WOM-13/MOB-25: one form per step on scr-wom-execute, keyed wom-execute-step-<step id> (draft restore of the note). */
export const WOM_EXECUTE_STEP_FORM = 'wom-execute-step';
/** R4b: Put on hold from the More section of scr-wom-execute. */
export const WOM_EXECUTE_HOLD_FORM = 'wom-execute-hold';
/** R4b WOM-26: the planner's safety panel edit (scr-wom-detail, before start). */
export const WOM_SAFETY_ITEMS_FORM = 'wom-safety-items';
/** R4b WOM-27: Add permit (scr-wom-execute and scr-wom-detail). */
export const WOM_PERMIT_FORM = 'wom-permit';
/** R4b WOM-27: Cancel permit with a reason. */
export const WOM_PERMIT_CANCEL_FORM = 'wom-permit-cancel';
/** R4b WOM-25/51: the signature dialog (scr-sig-dialog draws it as sig-dialog; the contract fixes this key). */
export const SIG_DIALOG_FORM = 'sig-dialog';
/** R5a WOM-17 / MOB-09 (contract F68, F75): scr-wom-time-add as a dialog on scr-wom-execute and scr-wom-detail. */
export const WOM_TIME_ADD_FORM = 'wom-time-add';
/** R5a TE5: the supervisor's correction of a time entry (the original is kept). */
export const WOM_TIME_CORRECT_FORM = 'wom-time-correct';
/** R5a TE4: the technician's Ask for a fix on an own entry. */
export const WOM_TIME_ASK_FIX_FORM = 'wom-time-ask-fix';
/** R5a WOM-21/22 (F70): Add part (placeholder list, no stock). */
export const WOM_PART_LINE_FORM = 'wom-part-line';
/** R5a F70: Add other cost (scr-wom-detail). */
export const WOM_OTHER_COST_FORM = 'wom-other-cost';
/** R5a WOM-19 (F69): Asset is down / Back in service. */
export const WOM_DOWNTIME_FORM = 'wom-downtime';
/** R5a WOM-12 (F72): the per-asset outcome. */
export const WOM_ASSET_OUTCOME_FORM = 'wom-asset-outcome';
/** R5a WOM-08 AC3 (F72): remove an asset line with a reason. */
export const WOM_ASSET_REMOVE_FORM = 'wom-asset-remove';
/** R6a WOM-28/WOM-20/MOB-24 (contract F99, F100): scr-wom-closeout complete mode (page, and the phone bottom sheet). */
export const WOM_CLOSEOUT_FORM = 'wom-closeout';
/** R6a WOM-28/29 (F100): scr-wom-verify, Verify and close. */
export const WOM_VERIFY_FORM = 'wom-verify';
/** R6a V3 (F95): Verify remotely (method, time, reason). */
export const WOM_VERIFY_REMOTE_FORM = 'wom-verify-remote';
/** R6a V4: Return to technician with a reason. */
export const WOM_VERIFY_RETURN_FORM = 'wom-verify-return';
/** R6a WOM-47 (F101): Take asset out of service (execute and closeout screens). */
export const WOM_OUT_OF_SERVICE_FORM = 'wom-out-of-service';
/** R6a WOM-20 (F97): Add a failure list value (scr-wom-status-reasons, Failure lists). */
export const WOM_FAILURE_CODE_FORM = 'wom-failure-code';
/** R6a F97: Retire a failure list value with a reason. */
export const WOM_FAILURE_RETIRE_FORM = 'wom-failure-retire';
/** R6a WOM-03 (spec 7): the organization's closeout settings (scr-wom-type-list, Closeout settings). */
export const WOM_CLOSEOUT_SETTINGS_FORM = 'wom-closeout-settings';
/** Run 7 CO-R7-3: the reason form of a closeout settings draft (reject or withdraw). */
export const WOM_CLOSEOUT_DRAFT_FORM = 'wom-closeout-draft-reject';
/** R6b WOM-30 (F105): scr-wom-closeout addendum mode (also filing a correction request as an addendum). */
export const WOM_ADDENDUM_FORM = 'wom-addendum';
/** R6b WOM-31 (F108): scr-wom-closeout reopen mode (scr-wom-verify draws the reopen form as wom-reopen). */
export const WOM_REOPEN_FORM = 'wom-reopen';
/** R6b SL3 (F107): Ask for a fix on a Closed order's time row, a correction request. */
export const WOM_CORRECTION_REQUEST_FORM = 'wom-correction-request';
/** R6b SL4 (F107): Decline a correction request with a reason. */
export const WOM_CORRECTION_DECLINE_FORM = 'wom-correction-decline';
/** R6b WOM-32 (F109): Create follow-up on the detail of a Completed or Closed order. */
export const WOM_FOLLOW_UP_FORM = 'wom-follow-up';
/** R6b WOM-18 AC2 (F111): Add a labour rate version (scr-wom-type-list, Labour rates). */
export const WOM_LABOR_RATE_FORM = 'wom-labor-rate';
/** R7a WOM-37 AC3 (F123): scr-wom-bulk, the bulk action form (key as the mockup draws it). */
export const WOM_BULK_FORM = 'wom-bulk';
/** R7a WOM-07 AC4 (F128): the broke-into-schedule override dialog on scr-wom-detail (the mockups do not draw it). */
export const WOM_BROKE_IN_FORM = 'wom-broke-in';
/** Run 4 R1c CO-5: scr-wom-bulk with the action Change due date (date and reason; contract qa_r1c). */
export const WOM_BULK_DUE_FORM = 'wom-bulk-due';

/** Run 4 R5b (K87): the stop skip dialog of a route order on scr-wom-detail. Its key is the brief's (not a wom-* key, so not in WOM_FORM_KEYS). */
export const WO_STOP_SKIP_FORM = 'wo-stop-skip';

/** Run 5 R2b (WOM-21, INV-15, INV-02): the parts panel's Issue, Return and Substitute dialogs (keys as r2_design.md section 9 names them; not wom-*). */
export const WO_PART_ISSUE_FORM = 'wo-part-issue';
export const WO_PART_RETURN_FORM = 'wo-part-return';
export const WO_PART_SUBSTITUTE_FORM = 'wo-part-substitute';
export const WO_PART_FORM_KEYS: readonly string[] = [WO_PART_ISSUE_FORM, WO_PART_RETURN_FORM, WO_PART_SUBSTITUTE_FORM];

/** Every work order form key (the unit test proves they are unique). */
export const WOM_FORM_KEYS: readonly string[] = [
  WOM_LIST_FILTER_FORM, WOM_ADD_FORM, WOM_EDIT_FORM, WOM_TRANSITION_FORM, WOM_OCCURRED_FORM, WOM_SAFETY_FORM, WOM_TYPE_FORM, WOM_STATUS_FORM, WOM_REASON_FORM, WOM_PRIORITY_FORM, WOM_FIELD_REQ_FORM,
  WOM_ASSIGN_FORM, WOM_APPROVAL_DECISION_FORM, WOM_PICK_FORM,
  WOM_MY_WORK_FILTER_FORM, WOM_START_GATE_FORM, WOM_EXECUTE_STEP_FORM, WOM_EXECUTE_HOLD_FORM, WOM_SAFETY_ITEMS_FORM, WOM_PERMIT_FORM, WOM_PERMIT_CANCEL_FORM,
  WOM_TIME_ADD_FORM, WOM_TIME_CORRECT_FORM, WOM_TIME_ASK_FIX_FORM, WOM_PART_LINE_FORM, WOM_OTHER_COST_FORM, WOM_DOWNTIME_FORM, WOM_ASSET_OUTCOME_FORM, WOM_ASSET_REMOVE_FORM,
  WOM_CLOSEOUT_FORM, WOM_VERIFY_FORM, WOM_VERIFY_REMOTE_FORM, WOM_VERIFY_RETURN_FORM, WOM_OUT_OF_SERVICE_FORM, WOM_FAILURE_CODE_FORM, WOM_FAILURE_RETIRE_FORM,
  WOM_CLOSEOUT_SETTINGS_FORM, WOM_CLOSEOUT_DRAFT_FORM, WOM_ADDENDUM_FORM, WOM_REOPEN_FORM, WOM_CORRECTION_REQUEST_FORM, WOM_CORRECTION_DECLINE_FORM, WOM_FOLLOW_UP_FORM, WOM_LABOR_RATE_FORM,
  WOM_BULK_FORM, WOM_BROKE_IN_FORM, WOM_BULK_DUE_FORM,
];

/** The shared signature dialog's key (not a wom-* key: the dialog serves checklists, closeout and approvals too). */
export const SIG_FORM_KEYS: readonly string[] = [SIG_DIALOG_FORM];
