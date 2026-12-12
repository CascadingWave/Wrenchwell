import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { Me, Session } from '../core/session';
import { AppDialog, LeaveChoice } from './app-dialog';
import { DirtyTracker } from './dirty';
import { RestoreForm } from './restore-form';

/**
 * Run 3 R7b, MOB-25 (contract F134; QA, red first): drafts of opted-in forms are captured on input (debounced) and on pagehide,
 * not only at the idle timeout, through the existing Drafts store (sessionStorage key ww.draft.v1.<org>.<user>.<route>). A reload
 * then restores them with a "Draft restored" notice and a Discard button. Secret (data-ww-secret, password) and data-ww-nodirty
 * controls are never captured; without a signed-in person nothing is captured; another person never gets the draft; dirty.ts is
 * not touched (structural test). A radio group restores the chosen option (MOB-25-AC6 / CO-B).
 * Assumptions (QA): capture is wired through the RestoreForm directive (form[wwRestore]) or something it starts, so a form that
 * opts in is captured without other set-up; the debounce is under 3 seconds; the reload notice contains "Draft restored" (the
 * idle-timeout notice "We restored what you typed before you were signed out." is asserted by the existing restore specs and is
 * not changed by this file). Existing coverage cited, not repeated: sign-out purge (core/session-drafts.spec.ts), TTL and 64 KB
 * (core/drafts.spec.ts), context per record (shell/restore-form-context.spec.ts), radio change once (restore-form-radio-change.spec.ts).
 */
@Component({
  imports: [RestoreForm],
  template: `
    <form wwRestore data-ww-form="r7b-f" data-ww-restore-context="new">
      <input name="title" value="">
      <textarea name="notes"></textarea>
      <input type="radio" name="plan" id="plan-1" value="planned"><input type="radio" name="plan" id="plan-2" value="unplanned">
      <input name="code" data-ww-secret value="">
      <input type="password" name="pw" value="">
      <div data-ww-nodirty><input name="search" value=""></div>
    </form>
  `,
})
class Host {}

const KEY = 'ww.draft.v1.o1.u1./';
const DRAFT_RESTORED = /Draft restored/i;

const me = (user = 'u1'): Me => ({
  user: { id: user, name: 'Toni Tech', email: 'ops@x.test' },
  organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
  permissions: [], sites: [],
  session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
});

async function settle(h: { detectChanges(): void }): Promise<void> {
  for (let i = 0; i < 6; i++) {
    await new Promise((r) => setTimeout(r, 0));
    h.detectChanges();
  }
}

function storedText(): string {
  const all: string[] = [];
  for (let i = 0; i < sessionStorage.length; i++) all.push(sessionStorage.getItem(sessionStorage.key(i)!) ?? '');
  for (let i = 0; i < localStorage.length; i++) all.push(localStorage.getItem(localStorage.key(i)!) ?? '');
  return all.join('\n');
}

function draftKeys(): string[] {
  const out: string[] = [];
  for (let i = 0; i < sessionStorage.length; i++) if (sessionStorage.key(i)!.startsWith('ww.draft.')) out.push(sessionStorage.key(i)!);
  return out;
}

describe('MOB-25 draft capture on input and pagehide (Run 3 R7b, F134)', () => {
  let app: HTMLElement;
  let main: HTMLElement;

  beforeEach(() => {
    sessionStorage.clear();
    localStorage.clear();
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
    localStorage.clear();
  });

  async function render(user: string | null = 'u1') {
    TestBed.inject(Session).me.set(user ? me(user) : null);
    const f = TestBed.createComponent(Host);
    main.appendChild(f.nativeElement);
    f.detectChanges();
    await settle(f);
    const form = (f.nativeElement as HTMLElement).querySelector('form')!;
    return { f, form, q: <T extends Element>(s: string) => form.querySelector(s) as unknown as T };
  }

  function type(el: HTMLInputElement | HTMLTextAreaElement, value: string): void {
    el.value = value;
    el.dispatchEvent(new Event('input', { bubbles: true }));
  }

  function choose(radio: HTMLInputElement): void {
    radio.checked = true;
    radio.dispatchEvent(new Event('input', { bubbles: true }));
    radio.dispatchEvent(new Event('change', { bubbles: true }));
  }

  /** The page goes away (a reload, a tab switch on a phone): the browser fires pagehide on window. */
  function pagehide(): void {
    window.dispatchEvent(new Event('pagehide'));
  }

  /** A reload: the old view goes, the in-memory unsaved state is lost, a new view of the same route is made. */
  async function reload(old: { destroy(): void }, user: string | null = 'u1') {
    old.destroy();
    TestBed.inject(DirtyTracker).clear();
    return render(user);
  }

  it('MOB25_F134_GivenTypingInOptedInForm_WhenDebounceElapses_ThenDraftStoredWithoutSecrets', async () => {
    const { q } = await render();
    type(q<HTMLInputElement>('[name="title"]'), 'Pump seal leaking R7B');
    type(q<HTMLTextAreaElement>('[name="notes"]'), 'Drip tray half full');
    type(q<HTMLInputElement>('[name="code"]'), 'SECRET-CODE-7731');
    type(q<HTMLInputElement>('[name="pw"]'), 'Pa55word-7731');
    type(q<HTMLInputElement>('[name="search"]'), 'NODIRTY-7731');

    await vi.waitFor(() => expect(sessionStorage.getItem(KEY)).not.toBeNull(), { timeout: 4000, interval: 100 });
    const stored = JSON.parse(sessionStorage.getItem(KEY)!) as { forms: Record<string, { fields: Record<string, unknown> }> };
    expect(stored.forms['r7b-f'].fields['title']).toBe('Pump seal leaking R7B');
    expect(stored.forms['r7b-f'].fields['notes']).toBe('Drip tray half full');
    const all = storedText();
    expect(all).not.toContain('SECRET-CODE-7731');
    expect(all).not.toContain('Pa55word-7731');
    expect(all).not.toContain('NODIRTY-7731');
    expect(localStorage.length).toBe(0); // session-scoped only (MOB-25-AC4)
  }, 10_000);

  it('MOB25_F134_GivenTypedText_WhenPagehideFiresBeforeTheDebounce_ThenDraftStoredAtOnce', async () => {
    const { q } = await render();
    type(q<HTMLInputElement>('[name="title"]'), 'Typed just before the phone slept');
    pagehide();
    await Promise.resolve();
    const raw = sessionStorage.getItem(KEY);
    expect(raw).not.toBeNull();
    expect(raw!).toContain('Typed just before the phone slept');
  });

  it('MOB25_AC3_AC6_GivenCapturedDraft_WhenPageReloaded_ThenValuesAndRadioRestoredWithDraftRestoredAndDiscard', async () => {
    const first = await render();
    type(first.q<HTMLInputElement>('[name="title"]'), 'Restore me after reload');
    type(first.q<HTMLTextAreaElement>('[name="notes"]'), 'Second line kept');
    choose(first.q<HTMLInputElement>('#plan-2'));
    pagehide();

    const { f, form, q } = await reload(first.f);
    expect(q<HTMLInputElement>('[name="title"]').value).toBe('Restore me after reload');
    expect(q<HTMLTextAreaElement>('[name="notes"]').value).toBe('Second line kept');
    expect(q<HTMLInputElement>('#plan-2').checked).toBe(true); // MOB-25-AC6: the chosen option, not the last radio visited
    expect(q<HTMLInputElement>('#plan-1').checked).toBe(false);
    const notice = form.querySelector('[role="status"]');
    expect(notice?.textContent ?? '').toMatch(DRAFT_RESTORED);
    const discard = [...form.querySelectorAll('button')].find((b) => /^Discard$/.test(b.textContent?.trim() ?? ''));
    expect(discard).toBeTruthy();
    expect(TestBed.inject(DirtyTracker).isDirty('r7b-f')).toBe(true); // a restored form is unsaved again (Leave-this-page works)

    discard!.click();
    f.detectChanges();
    expect(q<HTMLInputElement>('[name="title"]').value).toBe('');
    expect(form.querySelector('[role="status"]')).toBeNull();
    expect(TestBed.inject(DirtyTracker).isDirty('r7b-f')).toBe(false);
  });

  it('MOB25_AC3_negative_GivenDraftOfAnotherPerson_WhenSameRouteOpened_ThenNothingRestored', async () => {
    const first = await render('u1');
    type(first.q<HTMLInputElement>('[name="title"]'), 'Only for u1');
    pagehide();
    expect(sessionStorage.getItem(KEY)).not.toBeNull(); // control: u1's draft exists

    const { form, q } = await reload(first.f, 'u2');
    expect(q<HTMLInputElement>('[name="title"]').value).toBe('');
    expect(form.querySelector('[role="status"]')).toBeNull();
  });

  it('MOB25_AC4_GivenNoSignedInPerson_WhenTypingAndPagehide_ThenNothingStored', async () => {
    const { q } = await render(null);
    type(q<HTMLInputElement>('[name="title"]'), 'Anonymous text R7B');
    pagehide();
    await new Promise((r) => setTimeout(r, 3000)); // past any debounce
    expect(draftKeys()).toEqual([]);
    expect(storedText()).not.toContain('Anonymous text R7B');
  }, 10_000);
});
