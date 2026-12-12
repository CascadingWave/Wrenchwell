import { ApiError } from '../../core/api';
import * as fg from './food-grade';

/**
 * Run 15 R5 frontend (FDA-09; spec 4.5), written red first. Synthetic data only.
 * CONTRACT (food-grade.ts, looked up by name so the spec compiles before they exist):
 * - foodGradeBody(value '' | 'true' | 'false', reason, rowVersion): {value: null | true | false, reason (trimmed), rowVersion}.
 * - foodGradeErrors(reason): {reason} when the trimmed reason is under 3 or over 500 characters, else {}.
 * - foodGradeProblemText(x): readable text for 422 food_grade_protected, else null.
 * - partEditBody(body, editing): the part save body; on an edit the foodGrade key is left out (the part edit never changes it); on a create it stays.
 * - FoodGradeDialog: the "Change food grade" dialog component.
 */
type Fn = (...args: unknown[]) => unknown;
const h = fg as unknown as Record<string, Fn | undefined>;

describe('Run 15 R5 part food grade (FDA-09)', () => {
  it('FDA09_GivenTheDialogValues_ThenTheDedicatedRouteBody', () => {
    expect(h['foodGradeBody']!('true', '  Supplier sheet 2027 ', 4)).toEqual({ value: true, reason: 'Supplier sheet 2027', rowVersion: 4 });
    expect(h['foodGradeBody']!('false', 'abc', 1)).toEqual({ value: false, reason: 'abc', rowVersion: 1 });
    expect(h['foodGradeBody']!('', 'abc', 2)).toEqual({ value: null, reason: 'abc', rowVersion: 2 });
  });

  it('FDA09_GivenAReason_ThenThreeTo500Characters', () => {
    expect(Object.keys(h['foodGradeErrors']!('ab') as object)).toEqual(['reason']);
    expect(Object.keys(h['foodGradeErrors']!('   ') as object)).toEqual(['reason']);
    expect(Object.keys(h['foodGradeErrors']!('x'.repeat(501)) as object)).toEqual(['reason']);
    expect(h['foodGradeErrors']!(' abc ')).toEqual({});
    expect(h['foodGradeErrors']!('x'.repeat(500))).toEqual({});
  });

  it('FDA09_GivenTheProtectedRefusal_ThenReadableText', () => {
    const x = new ApiError(422, { type: 't', title: 't', status: 422, detail: 'server words', code: 'food_grade_protected' } as never, { code: 'food_grade_protected' });
    const t = h['foodGradeProblemText']!(x);
    expect(typeof t).toBe('string');
    expect(t).not.toBe('server words');
    expect(h['foodGradeProblemText']!(new ApiError(422, null, { code: 'other' }))).toBeNull();
  });

  it('FDA09_GivenAPartEdit_ThenFoodGradeIsLeftOut_AndACreateKeepsIt', () => {
    const body = { partNumber: 'P-1', foodGrade: true, rowVersion: 3 };
    expect('foodGrade' in (h['partEditBody']!(body, true) as object)).toBe(false);
    expect(h['partEditBody']!(body, true)).toEqual({ partNumber: 'P-1', rowVersion: 3 });
    expect(h['partEditBody']!(body, false)).toEqual(body);
  });

  it('FDA09_GivenTheDialog_ThenItExists', () => {
    expect(typeof h['FoodGradeDialog']).toBe('function');
  });
});
