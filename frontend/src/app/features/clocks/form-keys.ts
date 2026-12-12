/**
 * Form keys of the clock screens (UX1 OF1: one constant per form). clk-template-form and clk-template-try are the mockup's keys
 * (scr-clk-template-form); the panel's verb dialogs use the keys of Developer ruling R1c-2; the version and retire dialogs are not drawn
 * by the mockups and follow the same pattern. Every Cancel clears its key in the unsaved-changes tracker.
 */
export const CLK_TEMPLATE_FORM = 'clk-template-form';
export const CLK_TEMPLATE_TRY_FORM = 'clk-template-try';
export const CLK_TEMPLATE_VERSION_FORM = 'clk-template-version';
export const CLK_TEMPLATE_RETIRE_FORM = 'clk-template-retire';
export const CLK_START_FORM = 'clk-start';
export const CLK_EXTENSION_FORM = 'clk-extension';
export const CLK_DECIDE_FORM = 'clk-decide';
export const CLK_CORRECTION_FORM = 'clk-correction';
export const CLK_CLOSE_FORM = 'clk-close';
/** Run 9 R1 (PEN-04): the pause dialog of a clock (Reason; Pause). */
export const CLK_PAUSE_FORM = 'clk-pause';
/** Run 9 R1 (PEN-05): the approve or reject dialog of a clock version change (Note). */
export const CLK_VERSION_DECIDE_FORM = 'clk-version-decide';

export const CLK_FORM_KEYS: readonly string[] = [
  CLK_TEMPLATE_FORM, CLK_TEMPLATE_TRY_FORM, CLK_TEMPLATE_VERSION_FORM, CLK_TEMPLATE_RETIRE_FORM, CLK_START_FORM, CLK_EXTENSION_FORM, CLK_DECIDE_FORM,
  CLK_CORRECTION_FORM, CLK_CLOSE_FORM, CLK_PAUSE_FORM, CLK_VERSION_DECIDE_FORM,
];
