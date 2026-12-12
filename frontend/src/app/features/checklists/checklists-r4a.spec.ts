import { CHK_FORM_KEYS, CHK_TEMPLATE_FORM } from './form-keys';
import { inspectionResultLabel, outsideRange, progressText, stepTypeLabel } from './models';
import { WOM_FORM_KEYS } from '../work-orders/form-keys';

/**
 * Run 3 R4a frontend (QA, red first; contract "Frontend"): the pure helpers the checklist screens share. Expected exports
 * (QA proposal; the Developer rules at Gate 3 if the names differ):
 *   features/checklists/form-keys.ts: CHK_TEMPLATE_FORM = 'chk-template'; CHK_FORM_KEYS (every checklist form key, chk-*)
 *   features/checklists/models.ts:
 *     progressText(done: number, total: number): string            - the step panel's "7 of 12 done" (spec 5.2)
 *     outsideRange(typed: string, min: number | null, max: number | null): boolean - the "Outside range" hint (spec 5.2, 7.2):
 *        inclusive bounds, open bounds never flag, a value that is not a number is not "outside"
 *     stepTypeLabel(type: string): string                           - the editor's type words (scr-chk-template-editor)
 *     inspectionResultLabel(result: string): string                 - Pass / Fail / Flagged (spec 9; never "compliant")
 */

describe('checklist form keys (contract: data-ww-form "chk-template")', () => {
  it('WOM13_GivenChecklistFormKeys_WhenListed_ThenChkTemplatePresentUniqueAndApartFromWorkOrderKeys', () => {
    expect(CHK_TEMPLATE_FORM).toBe('chk-template');
    expect(CHK_FORM_KEYS).toContain('chk-template');
    expect(new Set(CHK_FORM_KEYS).size).toBe(CHK_FORM_KEYS.length);
    for (const k of CHK_FORM_KEYS) expect(k).toMatch(/^chk-[a-z-]+$/);
    const all = [...CHK_FORM_KEYS, ...WOM_FORM_KEYS];
    expect(new Set(all).size).toBe(all.length);
  });
});

describe('step panel progress (spec 5.2)', () => {
  it('WOM13_GivenDoneAndTotal_WhenFormatted_ThenNOfMDone', () => {
    expect(progressText(0, 3)).toBe('0 of 3 done');
    expect(progressText(7, 12)).toBe('7 of 12 done');
    expect(progressText(3, 3)).toBe('3 of 3 done');
  });
});

describe('number step range hint (spec 5.2, 7.2; WOM-13-AC4)', () => {
  it('WOM13_AC4_GivenValuesAroundTheRange_WhenChecked_ThenInclusiveBounds', () => {
    expect(outsideRange('7.125', 0, 10)).toBe(false);
    expect(outsideRange('0', 0, 10)).toBe(false);
    expect(outsideRange('10', 0, 10)).toBe(false);
    expect(outsideRange('12', 0, 10)).toBe(true);
    expect(outsideRange('-0.001', 0, 10)).toBe(true);
    expect(outsideRange('10.0001', 0, 10)).toBe(true);
  });

  it('WOM13_GivenOpenBoundsOrNoNumber_WhenChecked_ThenNotOutside', () => {
    expect(outsideRange('1000000', null, null)).toBe(false);
    expect(outsideRange('-5', null, 10)).toBe(false);
    expect(outsideRange('11', null, 10)).toBe(true);
    expect(outsideRange('', 0, 10)).toBe(false);
    expect(outsideRange('abc', 0, 10)).toBe(false);
  });
});

describe('words on the checklist screens', () => {
  it('WOM13_GivenStepTypes_WhenLabelled_ThenEditorWords', () => {
    expect(stepTypeLabel('check')).toBe('Pass / fail');
    expect(stepTypeLabel('number')).toBe('Number');
    expect(stepTypeLabel('text')).toBe('Text');
    expect(stepTypeLabel('photo')).toBe('Photo');
    expect(stepTypeLabel('signature')).toBe('Signature');
    expect(stepTypeLabel('pick_list')).toBe('Pick list');
  });

  it('WOM48_GivenInspectionResults_WhenLabelled_ThenPassFailFlaggedAndNoComplianceClaim', () => {
    expect(inspectionResultLabel('pass')).toBe('Pass');
    expect(inspectionResultLabel('fail')).toBe('Fail');
    expect(inspectionResultLabel('flagged')).toBe('Flagged');
    for (const r of ['pass', 'fail', 'flagged']) expect(inspectionResultLabel(r)).not.toMatch(/compliant|certified/i);
  });
});
