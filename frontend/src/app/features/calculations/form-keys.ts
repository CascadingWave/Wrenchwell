/**
 * Form keys of the Run 9 R1 calculation screens (UX1 OF1: one constant per form): the parameter set form (calc-set), the run form on the
 * calculation list (calc-run) and the correction dialog of the run detail (calc-correct). Every Cancel clears its key in the unsaved-changes tracker.
 */
export const CALC_SET_FORM = 'calc-set';
export const CALC_RUN_FORM = 'calc-run';
export const CALC_CORRECT_FORM = 'calc-correct';

export const CALC_FORM_KEYS: readonly string[] = [CALC_SET_FORM, CALC_RUN_FORM, CALC_CORRECT_FORM];
