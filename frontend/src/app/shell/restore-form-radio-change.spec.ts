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
 * Run 3 R2a carry-over CO-B (QA, red first; R2a contract section 4): when RestoreForm restores a radio group it must fire
 * "change" only on the radio that ends checked. Today set() dispatches input and change on every radio of the group, so a
 * listener (Angular's radio control, the public form's urgency choice) sees the unchecked radios change last and can take
 * the wrong value. The public request form opts into data-ww-restore only after this fix.
 * Contract: after restore of a group with "b" chosen, the change events seen on the group's radios come from "b" only, and
 * "b" is checked with "a" and "c" unchecked (the CR-07 result is kept).
 */
@Component({
  imports: [RestoreForm],
  template: `
    <form wwRestore data-ww-form="cob-urgency">
      <input type="radio" name="urgency" value="low" id="u-a"><label for="u-a">Can wait</label>
      <input type="radio" name="urgency" value="normal" id="u-b"><label for="u-b">Soon</label>
      <input type="radio" name="urgency" value="urgent" id="u-c"><label for="u-c">Urgent</label>
      <input name="what" value="">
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

describe('RestoreForm fires change only on the radio that ends checked (CO-B)', () => {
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

  it('CO_B_GivenRadioGroupWithMiddleChosen_WhenRestored_ThenChangeOnlyOnTheCheckedRadio', async () => {
    TestBed.inject(Session).me.set(me());
    TestBed.inject(DirtyTracker);

    const first = TestBed.createComponent(Host);
    main.appendChild(first.nativeElement);
    first.detectChanges();
    await settle(first);
    const before = (first.nativeElement as HTMLElement).querySelector('form')!;
    (before.querySelector('#u-b') as HTMLInputElement).click();
    const what = before.querySelector('[name="what"]') as HTMLInputElement;
    what.value = 'Dryer grinding';
    what.dispatchEvent(new Event('input', { bubbles: true }));
    await settle(first);
    TestBed.inject(Drafts).capture('o1', 'u1', '/');
    expect(sessionStorage.length).toBe(1); // control: captured
    first.destroy();

    // record every change event that bubbles out of a radio of the group during the restore
    const changed: string[] = [];
    const listener = (e: Event) => {
      const t = e.target as HTMLInputElement;
      if (t instanceof HTMLInputElement && t.type === 'radio') changed.push(t.id);
    };
    main.addEventListener('change', listener, true);

    const second = TestBed.createComponent(Host);
    main.appendChild(second.nativeElement);
    second.detectChanges();
    await settle(second);
    main.removeEventListener('change', listener, true);

    const form = (second.nativeElement as HTMLElement).querySelector('form')!;
    expect((form.querySelector('[name="what"]') as HTMLInputElement).value).toBe('Dryer grinding'); // the draft was applied
    expect((form.querySelector('#u-b') as HTMLInputElement).checked).toBe(true);
    expect((form.querySelector('#u-a') as HTMLInputElement).checked).toBe(false);
    expect((form.querySelector('#u-c') as HTMLInputElement).checked).toBe(false);
    expect(changed.length).toBeGreaterThan(0); // control: the restore told listeners
    expect(changed.every((id) => id === 'u-b')).toBe(true);
  });
});
