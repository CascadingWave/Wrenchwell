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
 * Run 2 Gate 4, CSE-R2-03: a draft is applied only to the form it was typed in. Drafts.capture stores each form's
 * data-ww-restore-context (for example the record being edited) next to its fields; RestoreForm must compare it. A draft stored
 * with context X is NOT applied to the same form key rendered with context Y (no field changes, no "restored" notice, the form is
 * not marked unsaved, and the entry is not consumed for X); with context X it still applies.
 * Today RestoreForm ignores the context (red).
 */
@Component({
  imports: [RestoreForm],
  template: `
    <form wwRestore data-ww-form="qual-edit" [attr.data-ww-restore-context]="context">
      <input name="number" value="server-number">
      <textarea name="note"></textarea>
    </form>
  `,
})
class Host {
  context = 'qual:q2';
}

const NOTICE = 'We restored what you typed before you were signed out.';
const KEY = 'ww.draft.v1.o1.u1./';

const me = (): Me => ({
  user: { id: 'u1', name: 'Ada Admin', email: 'admin@acme.test' },
  organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
  permissions: [], sites: [],
  session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
});

/** A draft typed in the qualification-edit form while it showed record q1 (context "qual:q1"). */
function seed(context = 'qual:q1'): void {
  sessionStorage.setItem(KEY, JSON.stringify({
    savedAt: new Date().toISOString(), url: '/', forms: { 'qual-edit': { context, fields: { number: 'typed-for-q1', note: 'note for q1' } } },
  }));
}

async function settle(h: { detectChanges(): void }): Promise<void> {
  for (let i = 0; i < 6; i++) {
    await new Promise((r) => setTimeout(r, 0));
    h.detectChanges();
  }
}

describe('RestoreForm applies a draft only to its own context (CSE-R2-03)', () => {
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

  async function render(context: string) {
    TestBed.inject(Session).me.set(me());
    const f = TestBed.createComponent(Host);
    f.componentInstance.context = context;
    main.appendChild(f.nativeElement);
    f.detectChanges();
    await settle(f);
    const form = (f.nativeElement as HTMLElement).querySelector('form')!;
    return { form, q: <T extends Element>(s: string) => form.querySelector(s) as unknown as T };
  }

  it('CSE_R2_03_GivenDraftOfContextX_WhenFormRenderedWithContextY_ThenNothingAppliedNoNoticeNotDirty', async () => {
    seed('qual:q1');
    const { form, q } = await render('qual:q2');
    expect(form.getAttribute('data-ww-restore-context')).toBe('qual:q2'); // control: the form carries its context
    expect(q<HTMLInputElement>('[name="number"]').value).toBe('server-number');
    expect(q<HTMLTextAreaElement>('[name="note"]').value).toBe('');
    expect(form.textContent).not.toContain(NOTICE);
    expect(form.querySelector('[role="status"]')).toBeNull();
    expect(TestBed.inject(DirtyTracker).dirty()).toBe(false);
  });

  it('CSE_R2_03_GivenDraftOfContextX_WhenFormRenderedWithContextX_ThenAppliedWithNotice', async () => {
    seed('qual:q1');
    const { form, q } = await render('qual:q1');
    expect(q<HTMLInputElement>('[name="number"]').value).toBe('typed-for-q1');
    expect(q<HTMLTextAreaElement>('[name="note"]').value).toBe('note for q1');
    expect(form.textContent).toContain(NOTICE);
  });
});
