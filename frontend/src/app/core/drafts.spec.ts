import { TestBed } from '@angular/core/testing';
import { AppDialog, LeaveChoice } from '../shell/app-dialog';
import { DirtyTracker } from '../shell/dirty';
import { DRAFT_TTL_MINUTES, Drafts } from './drafts';

/** DirtyTracker.isDirty(key) is new in C-04; reached through a loose type so a missing member fails at run time, not compile time. */
const isDirty = (t: DirtyTracker, key: string): boolean => (t as unknown as { isDirty(k: string): boolean }).isDirty(key);


/**
 * Run 2 Round B, C-04: unsaved values of opted-in forms are written to sessionStorage at an idle timeout and restored after
 * the same person signs in again. Drafts.capture writes ONLY forms that are form[data-ww-form][data-ww-restore] AND dirty in
 * DirtyTracker; secrets (password, file, hidden, one-time-code, [data-ww-nodirty], data-ww-secret) are never written; a draft
 * over 64 KB is not written at all; take/peek honour a 30-minute TTL; purgeAll removes every ww.draft. key and nothing else.
 * Key: ww.draft.v1.<orgId>.<userId>.<route path without query or fragment>.
 * RED BY COMPILE until core/drafts.ts exists (Developer creates the stub first).
 */
const URL = '/admin/users/u2?tab=quals#t-qual';
const KEY = 'ww.draft.v1.o1.u1./admin/users/u2';

function draftKeys(): string[] {
  const out: string[] = [];
  for (let i = 0; i < sessionStorage.length; i++) {
    const k = sessionStorage.key(i)!;
    if (k.startsWith('ww.draft.')) out.push(k);
  }
  return out.sort();
}

describe('Drafts (C-04)', () => {
  let root: HTMLElement;
  let drafts: Drafts;
  let tracker: DirtyTracker;

  beforeEach(() => {
    sessionStorage.clear();
    TestBed.configureTestingModule({ providers: [{ provide: AppDialog, useValue: { confirmLeave: vi.fn(async (): Promise<LeaveChoice> => 'keep') } }] });
    root = document.createElement('div');
    root.className = 'ww-app';
    root.innerHTML = `<main>
      <form data-ww-form="f1" data-ww-restore data-ww-restore-context="new">
        <input name="a" value="">
        <input id="idonly" value="">
        <textarea name="notes"></textarea>
        <select name="s"><option value="">-</option><option value="x">X</option></select>
        <input type="checkbox" name="c">
        <input type="radio" name="r" value="one"><input type="radio" name="r2" value="two">
        <input type="password" name="pw" value="">
        <input type="file" name="up">
        <input type="hidden" name="h" value="HIDDEN-VALUE-7731">
        <input name="otp" autocomplete="one-time-code" value="">
        <input name="sec" data-ww-secret value="">
        <div data-ww-nodirty><input name="nd" value=""></div>
      </form>
      <form data-ww-form="f2" data-ww-restore><input name="clean" value="untouched-f2"></form>
      <form data-ww-form="f3"><input name="plain" value=""></form>
    </main>`;
    document.body.appendChild(root);
    tracker = TestBed.inject(DirtyTracker);
    drafts = TestBed.inject(Drafts);
  });

  afterEach(() => {
    root.remove();
    sessionStorage.clear();
  });

  const el = <T extends HTMLElement>(sel: string) => root.querySelector(sel) as T;
  const typeInto = (sel: string, value: string) => {
    const e = el<HTMLInputElement>(sel);
    e.value = value;
    e.dispatchEvent(new Event('input', { bubbles: true }));
  };

  function fillF1(): void {
    typeInto('[name="a"]', 'typed-a');
    typeInto('#idonly', 'typed-id');
    typeInto('[name="notes"]', 'some notes');
    el<HTMLSelectElement>('[name="s"]').value = 'x';
    el<HTMLSelectElement>('[name="s"]').dispatchEvent(new Event('change', { bubbles: true }));
    el<HTMLInputElement>('[name="c"]').checked = true;
    el<HTMLInputElement>('[name="c"]').dispatchEvent(new Event('change', { bubbles: true }));
    el<HTMLInputElement>('[name="r"]').checked = true;
    typeInto('[name="pw"]', 'PASSWORD-VALUE-9911');
    typeInto('[name="otp"]', '482913');
    typeInto('[name="sec"]', 'SECRET-VALUE-5521');
    typeInto('[name="nd"]', 'NODIRTY-VALUE-3317');
  }

  it('C04_AC1_GivenDirtyOptedInForm_WhenCaptured_ThenKeyHoldsItsNamedFieldsAndContext', () => {
    fillF1();
    expect(isDirty(tracker, 'f1')).toBe(true); // control: the new read-only method
    drafts.capture('o1', 'u1', URL);
    const raw = sessionStorage.getItem(KEY);
    expect(raw).not.toBeNull();
    const v = JSON.parse(raw!);
    expect(typeof v.savedAt).toBe('string');
    expect(Number.isNaN(Date.parse(v.savedAt))).toBe(false);
    expect(v.url).toContain('/admin/users/u2');
    const f1 = v.forms['f1'];
    expect(f1.context).toBe('new');
    expect(f1.fields['a']).toBe('typed-a');
    expect(f1.fields['idonly']).toBe('typed-id'); // no name: the id
    expect(f1.fields['notes']).toBe('some notes');
    expect(f1.fields['s']).toBe('x');
    expect(f1.fields['c']).toBe(true); // checkbox stores checked
    expect(f1.fields['r']).toBe('one'); // CR-07: a radio group stores the value of its checked radio
  });

  it('C04_AC3_GivenSecretControls_WhenCaptured_ThenPasswordFileHiddenOneTimeCodeSecretAndNoDirtyNeverWritten', () => {
    fillF1();
    drafts.capture('o1', 'u1', URL);
    const raw = sessionStorage.getItem(KEY)!;
    expect(raw).not.toBeNull();
    for (const secret of ['PASSWORD-VALUE-9911', 'HIDDEN-VALUE-7731', '482913', 'SECRET-VALUE-5521', 'NODIRTY-VALUE-3317']) expect(raw).not.toContain(secret);
    const fields = JSON.parse(raw).forms['f1'].fields;
    for (const name of ['pw', 'up', 'h', 'otp', 'sec', 'nd']) expect(Object.keys(fields)).not.toContain(name);
  });

  it('C04_AC5_GivenCleanOptedInFormAndDirtyNotOptedInForm_WhenCaptured_ThenNeitherIsWritten', () => {
    typeInto('[name="plain"]', 'PLAIN-NOT-OPTED-IN');
    expect(isDirty(tracker, 'f3')).toBe(true);
    expect(isDirty(tracker, 'f2')).toBe(false);
    drafts.capture('o1', 'u1', URL);
    const raw = sessionStorage.getItem(KEY);
    if (raw !== null) {
      const forms = JSON.parse(raw).forms ?? {};
      expect(Object.keys(forms)).not.toContain('f2');
      expect(Object.keys(forms)).not.toContain('f3');
      expect(raw).not.toContain('PLAIN-NOT-OPTED-IN');
    }
    // with f1 dirty too, only f1 is written
    fillF1();
    drafts.capture('o1', 'u1', URL);
    expect(Object.keys(JSON.parse(sessionStorage.getItem(KEY)!).forms)).toEqual(['f1']);
  });

  it('C04_AC3_GivenDraftOver64KB_WhenCaptured_ThenNothingIsWritten', () => {
    fillF1();
    typeInto('[name="notes"]', 'x'.repeat(70 * 1024));
    drafts.capture('o1', 'u1', URL);
    expect(draftKeys()).toEqual([]);
  });

  it('C04_AC1_GivenCapturedDraft_WhenTaken_ThenEntryReturnedAndRemoved_AndPeekDoesNotRemove', () => {
    fillF1();
    drafts.capture('o1', 'u1', URL);
    const peeked = drafts.peek('o1', 'u1', URL, 'f1');
    expect(peeked?.fields['a']).toBe('typed-a');
    expect(peeked?.context).toBe('new');
    expect(sessionStorage.getItem(KEY)).not.toBeNull(); // peek keeps it
    expect(drafts.peek('o1', 'u1', '/admin/users/u2', 'f1')?.fields['a']).toBe('typed-a'); // same route without query
    const taken = drafts.take('o1', 'u1', URL, 'f1');
    expect(taken?.fields['a']).toBe('typed-a');
    expect(sessionStorage.getItem(KEY)).toBeNull(); // no form left: the whole key goes
    expect(drafts.take('o1', 'u1', URL, 'f1')).toBeNull();
  });

  it('C04_AC2_GivenDraft31MinutesOld_WhenPeekedOrTaken_ThenNullAndRemoved', () => {
    expect(DRAFT_TTL_MINUTES).toBe(30);
    const old = new Date(Date.now() - 31 * 60_000).toISOString();
    sessionStorage.setItem(KEY, JSON.stringify({ savedAt: old, url: URL, forms: { f1: { context: 'new', fields: { a: 'stale' } } } }));
    expect(drafts.peek('o1', 'u1', URL, 'f1')).toBeNull();
    sessionStorage.setItem(KEY, JSON.stringify({ savedAt: old, url: URL, forms: { f1: { context: 'new', fields: { a: 'stale' } } } }));
    expect(drafts.take('o1', 'u1', URL, 'f1')).toBeNull();
    expect(sessionStorage.getItem(KEY)).toBeNull();
    // control: 29 minutes old is still returned
    sessionStorage.setItem(KEY, JSON.stringify({ savedAt: new Date(Date.now() - 29 * 60_000).toISOString(), url: URL, forms: { f1: { context: 'new', fields: { a: 'fresh' } } } }));
    expect(drafts.take('o1', 'u1', URL, 'f1')?.fields['a']).toBe('fresh');
  });

  it('C04_AC2_GivenUserADraft_WhenUserBOrAnotherOrgAsks_ThenNeverReturned', () => {
    fillF1();
    drafts.capture('o1', 'u1', URL);
    expect(drafts.peek('o1', 'uB', URL, 'f1')).toBeNull();
    expect(drafts.take('o1', 'uB', URL, 'f1')).toBeNull();
    expect(drafts.take('o2', 'u1', URL, 'f1')).toBeNull();
    expect(drafts.take('o1', 'u1', '/admin/users/u3', 'f1')).toBeNull(); // another route
    expect(drafts.peek('o1', 'u1', URL, 'f1')?.fields['a']).toBe('typed-a'); // A's draft is untouched by B's reads
  });

  it('C04_AC4_GivenDraftsOnTwoRoutes_WhenDropped_ThenThatFormGoesEverywhereAndOtherFormsStay', () => {
    const now = new Date().toISOString();
    sessionStorage.setItem('ww.draft.v1.o1.u1./a', JSON.stringify({ savedAt: now, url: '/a', forms: { f1: { context: null, fields: { x: '1' } }, f2: { context: null, fields: { y: '2' } } } }));
    sessionStorage.setItem('ww.draft.v1.o1.u1./b', JSON.stringify({ savedAt: now, url: '/b', forms: { f1: { context: null, fields: { x: '3' } } } }));
    drafts.drop('f1');
    expect(draftKeys()).toEqual(['ww.draft.v1.o1.u1./a']);
    expect(Object.keys(JSON.parse(sessionStorage.getItem('ww.draft.v1.o1.u1./a')!).forms)).toEqual(['f2']);
  });

  it('C04_AC4_GivenDraftKeysAndOtherKeys_WhenPurgedAll_ThenOnlyDraftKeysGo', () => {
    sessionStorage.setItem('ww.draft.v1.o1.u1./a', '{}');
    sessionStorage.setItem('ww.draft.v1.o9.u9./b', '{}');
    sessionStorage.setItem('ww.draft.other', '{}');
    sessionStorage.setItem('ww.setup.codesShown', '1');
    sessionStorage.setItem('ww.something.else', 'keep');
    drafts.purgeAll();
    expect(draftKeys()).toEqual([]);
    expect(sessionStorage.getItem('ww.setup.codesShown')).toBe('1');
    expect(sessionStorage.getItem('ww.something.else')).toBe('keep');
  });
});
