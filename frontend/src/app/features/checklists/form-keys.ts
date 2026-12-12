/**
 * Form keys of the checklist screens (UX1 OF1: one constant per form, never repeated as a string elsewhere). chk-template is
 * the editor's key fixed by the R4a contract (the mockup draws it as chk-template-editor); the others follow the same pattern
 * (chk-template-step and chk-template-filter are drawn by the mockups). Every Cancel of one of these forms clears its key in
 * the unsaved-changes tracker.
 */
export const CHK_TEMPLATE_FORM = 'chk-template';
export const CHK_TEMPLATE_FILTER_FORM = 'chk-template-filter';
export const CHK_STEP_FORM = 'chk-template-step';
export const CHK_SAFETY_FORM = 'chk-template-safety';
export const CHK_RULE_FORM = 'chk-template-rule';
/** The reason dialog of Discard draft (TV4) and Withdraw (TV5), keyed per action. */
export const CHK_REASON_FORM = 'chk-template-reason';
export const CHK_WO_TEMPLATE_FORM = 'chk-wo-template';
export const CHK_PERMIT_TEMPLATE_FORM = 'chk-permit-template';

/** Every checklist form key (the unit test proves they are unique and apart from the work order keys). */
export const CHK_FORM_KEYS: readonly string[] = [
  CHK_TEMPLATE_FORM, CHK_TEMPLATE_FILTER_FORM, CHK_STEP_FORM, CHK_SAFETY_FORM, CHK_RULE_FORM, CHK_REASON_FORM, CHK_WO_TEMPLATE_FORM, CHK_PERMIT_TEMPLATE_FORM,
];
