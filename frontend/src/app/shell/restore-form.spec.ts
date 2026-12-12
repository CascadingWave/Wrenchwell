import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { Me, Session } from '../core/session';
import { AppDialog, LeaveChoice } from './app-dialog';
import { DirtyTracker } from './dirty';
import { RestoreForm } from './restore-form';

/** DirtyTracker.isDirty(key) is new in C-04; reached through a loose type so a missing member fails at run time, not compile time. */
const isDirty = (t: DirtyTracker, key: string): boolean => (t as unknown as { isDirty(k: string): boolean }).isDirty(key);


/**
 * Run 2 Round B, C-04: the RestoreForm directive (form[wwRestore]) marks its form data-ww-restore and, once the view is
 * ready, applies a stored draft for the same organization, user, route and form key: fills plain controls and dispatches
 * input and change (the form is dirty again through the existing tracker), then shows inside the form a role="status"
 * notice "We restored what you typed before you were signed out." with a Discard button. Discard puts back the values the
 * form had before, clears the form's dirty key and removes the notice. The draft entry is taken (removed) when applied.
 * RED BY COMPILE until shell/restore-form.ts exists (Developer creates the stub first).
 */
@Component({
  imports: [RestoreForm],
  template: `
    <form wwRestore data-ww-form="f9" data-ww-restore-context="new">
      <input name="a" value="server-a">
      <textarea name="b"></textarea>
      <input type="checkbox" name="c">
      <input type="password" name="pw" value="">
    </form>
  `,
})
class Host {}

const NOTICE = 'We restored what you typed before you were signed out.';
const KEY = 'ww.draft.v1.o1.u1./';

const me = (user = 'u1'): Me => ({
  user: { id: user, name: 'Ada Admin', email: 'admin@acme.test' },
  organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
  permissions: [], sites: [],
  session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
});

function seed(savedAt = new Date().toISOString(), key = KEY): void {
  sessionStorage.setItem(key, JSON.stringify({
    savedAt, url: '/', forms: { f9: { context: 'new', fields: { a: 'typed-a', b: 'typed-b', c: true } }, other: { context: null, fields: { z: '1' } } },
  }));
}

async function settle(h: { detectChanges(): void }): Promise<void> {
  for (let i = 0; i < 6; i++) {
    await new Promise((r) => setTimeout(r, 0));
    h.detectChanges();
  }
}

describe('RestoreForm (C-04)', () => {
  let app: HTMLElement;
  let main: HTMLElement;

  beforeEach(() => {
    sessionStorage.clear();
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([]), { provide: AppDialog, useValue: { confirmLeave: vi.fn(async (): Promise<LeaveChoice> => 'keep') } }],
    });
    app = document.createElement('div');
    app.className = 'ww-app';
    main = document.createElement('main');
    app.appendChild(main);
    document.body.appendChild(app);
  });

  afterEach(() => {
    app.remove();
    sessionStorage.clear();
  });

  async function render(user = 'u1') {
    TestBed.inject(Session).me.set(me(user));
    const f = TestBed.createComponent(Host);
    main.appendChild(f.nativeElement);
    f.detectChanges();
    await settle(f);
    const form = (f.nativeElement as HTMLElement).querySelector('form')!;
    return { f, form, q: <T extends Element>(s: string) => form.querySelector(s) as unknown as T };
  }

  it('C04_AC1_GivenStoredDraft_WhenFormRendered_ThenValuesRestoredNoticeShownAndFormDirty', async () => {
    seed();
    const { form, q } = await render();
    expect(form.hasAttribute('data-ww-restore')).toBe(true);
    expect(q<HTMLInputElement>('[name="a"]').value).toBe('typed-a');
    expect(q<HTMLTextAreaElement>('[name="b"]').value).toBe('typed-b');
    expect(q<HTMLInputElement>('[name="c"]').checked).toBe(true);
    expect(q<HTMLInputElement>('[name="pw"]').value).toBe('');
    const notice = form.querySelector('[role="status"]') as HTMLElement;
    expect(notice).toBeTruthy();
    expect(notice.textContent).toContain(NOTICE);
    expect([...form.querySelectorAll('button')].some((b) => b.textContent?.trim() === 'Discard')).toBe(true);
    expect(isDirty(TestBed.inject(DirtyTracker), 'f9')).toBe(true);
    // the entry was taken; the other form's entry stays
    const left = sessionStorage.getItem(KEY);
    expect(left).not.toBeNull();
    expect(Object.keys(JSON.parse(left!).forms)).toEqual(['other']);
  });

  it('C04_AC1_GivenRestoredForm_WhenDiscardPressed_ThenPreviousValuesBackDirtyClearedNoticeGone', async () => {
    seed();
    const { f, form, q } = await render();
    const discard = [...form.querySelectorAll('button')].find((b) => b.textContent?.trim() === 'Discard') as HTMLButtonElement;
    expect(discard).toBeTruthy();
    discard.click();
    await settle(f);
    expect(q<HTMLInputElement>('[name="a"]').value).toBe('server-a');
    expect(q<HTMLTextAreaElement>('[name="b"]').value).toBe('');
    expect(q<HTMLInputElement>('[name="c"]').checked).toBe(false);
    expect(isDirty(TestBed.inject(DirtyTracker), 'f9')).toBe(false);
    expect(form.textContent).not.toContain(NOTICE);
  });

  it('C04_AC5_GivenNoDraft_WhenFormRendered_ThenNothingChangesAndNoNotice', async () => {
    const { form, q } = await render();
    expect(q<HTMLInputElement>('[name="a"]').value).toBe('server-a');
    expect(form.textContent).not.toContain(NOTICE);
    expect(isDirty(TestBed.inject(DirtyTracker), 'f9')).toBe(false);
  });

  it('C04_AC2_GivenDraftOfAnotherUser_WhenFormRendered_ThenNotApplied', async () => {
    seed(new Date().toISOString(), 'ww.draft.v1.o1.uA./');
    const { form, q } = await render('uB');
    expect(q<HTMLInputElement>('[name="a"]').value).toBe('server-a');
    expect(form.textContent).not.toContain(NOTICE);
  });

  it('C04_AC2_GivenDraft31MinutesOld_WhenFormRendered_ThenNotAppliedAndRemoved', async () => {
    seed(new Date(Date.now() - 31 * 60_000).toISOString());
    const { form, q } = await render();
    expect(q<HTMLInputElement>('[name="a"]').value).toBe('server-a');
    expect(form.textContent).not.toContain(NOTICE);
    const left = sessionStorage.getItem(KEY);
    if (left !== null) expect(Object.keys(JSON.parse(left).forms)).not.toContain('f9');
  });
});
