import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { Drafts } from '../core/drafts';
import { Me, Session } from '../core/session';
import { AppDialog, LeaveChoice } from './app-dialog';
import { DirtyTracker } from './dirty';
import { RestoreForm } from './restore-form';

/**
 * Run 2 Gate 4 /code-review CR-07: radio groups survive capture and restore. Drafts.capture stored a radio group as a boolean
 * under the group name and RestoreForm set checked=true on every radio of that name, so the last radio ("c") always won.
 * Contract: a form with radios name="kind" (a, b, c) and "a" chosen is captured and restored with "a" checked and b, c unchecked.
 */
@Component({
  imports: [RestoreForm],
  template: `
    <form wwRestore data-ww-form="cr07-kind">
      <input type="radio" name="kind" value="a" id="k-a"><label for="k-a">A</label>
      <input type="radio" name="kind" value="b" id="k-b"><label for="k-b">B</label>
      <input type="radio" name="kind" value="c" id="k-c"><label for="k-c">C</label>
      <input name="note" value="">
    </form>
  `,
})
class Host {}

const me = (): Me => ({
  user: { id: 'u1', name: 'Ada Admin', email: 'admin@acme.test' },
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

describe('Drafts and RestoreForm keep the chosen radio of a group (CR-07)', () => {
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

  it('CR_07_GivenRadioGroupWithFirstChosen_WhenCapturedAndRestored_ThenFirstCheckedOthersUnchecked', async () => {
    TestBed.inject(Session).me.set(me());
    TestBed.inject(DirtyTracker); // the tracker listens before anyone types

    // the page before the idle timeout: "a" chosen, a note typed
    const first = TestBed.createComponent(Host);
    main.appendChild(first.nativeElement);
    first.detectChanges();
    await settle(first);
    const before = (first.nativeElement as HTMLElement).querySelector('form')!;
    (before.querySelector('#k-a') as HTMLInputElement).click();
    const note = before.querySelector('[name="note"]') as HTMLInputElement;
    note.value = 'chosen a';
    note.dispatchEvent(new Event('input', { bubbles: true }));
    await settle(first);
    expect((before.querySelector('#k-a') as HTMLInputElement).checked).toBe(true); // control
    TestBed.inject(Drafts).capture('o1', 'u1', '/');
    expect(sessionStorage.length).toBe(1); // control: the dirty form was captured
    first.destroy();

    // after signing in again: the same form rendered fresh, nothing chosen
    const second = TestBed.createComponent(Host);
    main.appendChild(second.nativeElement);
    second.detectChanges();
    await settle(second);
    const form = (second.nativeElement as HTMLElement).querySelector('form')!;
    expect((form.querySelector('[name="note"]') as HTMLInputElement).value).toBe('chosen a'); // the draft was applied
    expect((form.querySelector('#k-a') as HTMLInputElement).checked).toBe(true);
    expect((form.querySelector('#k-b') as HTMLInputElement).checked).toBe(false);
    expect((form.querySelector('#k-c') as HTMLInputElement).checked).toBe(false);
  });
});
