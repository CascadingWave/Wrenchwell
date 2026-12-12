import { TestBed } from '@angular/core/testing';
import { Type } from '@angular/core';
import { ApiError } from '../../core/api';
import * as dialogs from './dialogs';
import * as chips from './pack-flag-chips';
import { AssetDetail } from './models';

/**
 * Run 15 R5 frontend (FDA-05; spec 4.2), written red first. Synthetic data only.
 * CONTRACT (looked up by name so the spec compiles before they exist):
 * - flagProblemText(x): readable text for 422 flag_reason_required and 409 flag_family_conflict (code read from the problem or the body), else null.
 * - flagDialog(a).codedErrors: flag_reason_required lands on the note field; flag_family_conflict is a banner text (no field).
 * - clearFlagDialog(a, f): an action dialog POSTing /assets/{id}/flags/{code}/clear with body {note} (trimmed, null when blank), a note field
 *   (textarea, at most 500) and the same coded errors; a non-blank note under 3 characters is refused on the client.
 * - PackFlagChips (selector ww-pack-flag-chips, input flags [{code,label}]): one chip per flag with its label; nothing drawn when empty.
 */
type Fn = (...args: unknown[]) => unknown;
const d = dialogs as unknown as Record<string, Fn>;
const c = chips as unknown as Record<string, Type<unknown> | undefined>;

const asset = {
  id: 'a1', tag: 'FL-001', name: 'Filler 1', packFlags: [{ code: 'food.food_contact_surface', name: 'Food-contact surface', meaning: 'm', note: null, setAt: '2027-01-01T00:00:00Z', setByName: 'Dana' }],
  availablePackFlags: [{ code: 'food.food_contact_surface', name: 'Food-contact surface', meaning: 'm', packCode: 'food' }, { code: 'food.not_food_area', name: 'Not a food area', meaning: 'm', packCode: 'food' }],
} as unknown as AssetDetail;

const coded = (status: number, code: string) => new ApiError(status, { type: 't', title: 't', status, detail: 'server words', code } as never, { code });

describe('Run 15 R5 asset flags (FDA-05)', () => {
  it('FDA05_GivenCodedRefusals_ThenReadableTexts', () => {
    const reason = d['flagProblemText'](coded(422, 'flag_reason_required')) as string;
    const family = d['flagProblemText'](coded(409, 'flag_family_conflict')) as string;
    expect(typeof reason).toBe('string');
    expect(typeof family).toBe('string');
    expect(reason).not.toBe(family);
    expect(reason).not.toBe('server words');
    expect(d['flagProblemText'](coded(422, 'something_else'))).toBeNull();
    expect(d['flagProblemText'](new Error('x'))).toBeNull();
  });

  it('FDA05_GivenTheSetDialog_ThenReasonRequiredLandsOnTheNote', () => {
    const data = d['flagDialog'](asset) as dialogs.ActionDialogData & { codedErrors?: Record<string, { field?: string; text: string }> };
    expect(data.codedErrors?.['flag_reason_required']?.field).toBe('note');
    expect(data.codedErrors?.['flag_family_conflict']?.field).toBeUndefined();
    expect(data.codedErrors?.['flag_family_conflict']?.text).toBeTruthy();
  });

  it('FDA05_GivenTheClearDialog_ThenPostsTheNoteToTheClearRoute', () => {
    const data = d['clearFlagDialog'](asset, asset.packFlags[0]) as dialogs.ActionDialogData & { codedErrors?: Record<string, { field?: string }> };
    expect(data.fields.map((f) => f.key)).toEqual(['note']);
    expect(data.request({ note: '  Line rebuilt ' })).toEqual({ path: '/assets/a1/flags/food.food_contact_surface/clear', body: { note: 'Line rebuilt' } });
    expect(data.request({ note: '' })).toEqual({ path: '/assets/a1/flags/food.food_contact_surface/clear', body: { note: null } });
    expect(Object.keys(data.validate({ note: 'ab' }))).toEqual(['note']);
    expect(data.validate({ note: '' })).toEqual({});
    expect(data.validate({ note: 'abc' })).toEqual({});
    expect(data.codedErrors?.['flag_reason_required']?.field).toBe('note');
  });
});

describe('Run 15 R5 pack flag chips (FDA-05 display)', () => {
  it('FDA05_GivenFlags_ThenOneChipEach_AndNoneWhenEmpty', () => {
    const cmp = c['PackFlagChips'];
    expect(cmp).toBeDefined();
    const f = TestBed.createComponent(cmp!);
    f.componentRef.setInput('flags', [{ code: 'food.food_contact_surface', label: 'Food-contact surface' }]);
    f.detectChanges();
    const el = f.nativeElement as HTMLElement;
    expect([...el.querySelectorAll('.ww-chip')].map((x) => x.textContent?.trim())).toEqual(['Food-contact surface']);
    f.componentRef.setInput('flags', []);
    f.detectChanges();
    expect(el.querySelectorAll('.ww-chip').length).toBe(0);
  });
});
