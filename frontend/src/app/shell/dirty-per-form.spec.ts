import { TestBed } from '@angular/core/testing';
import { AppDialog, LeaveChoice } from './app-dialog';
import { DirtyTracker } from './dirty';
import { Saved } from './feedback';

/**
 * UX1 review fix round 1, M2 (Orchestrator 2026-11-01): unsaved changes are tracked per form, not as one page flag. Saving
 * one form forgets only that form; the page stays dirty while any other form is dirty. Forms re-created by a section
 * switch keep their key (data-ww-form, else the form id), so a section's edits are not forgotten when it is shown again.
 */
describe('DirtyTracker per form (review M2)', () => {
  let tracker: DirtyTracker;
  let root: HTMLElement;

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [{ provide: AppDialog, useValue: { confirmLeave: vi.fn(async (): Promise<LeaveChoice> => 'keep') } }] });
    root = document.createElement('div');
    root.className = 'ww-app';
    root.innerHTML = `<main>
      <form data-ww-form="section-a"><input id="a"><button id="a-save" type="submit">Save</button></form>
      <form data-ww-form="section-b"><input id="b"><button id="b-save" type="submit">Save</button></form>
    </main>`;
    document.body.appendChild(root);
    root.querySelectorAll('form').forEach((f) => f.addEventListener('submit', (e) => e.preventDefault()));
    tracker = TestBed.inject(DirtyTracker);
  });

  afterEach(() => root.remove());

  const type = (id: string) => document.getElementById(id)!.dispatchEvent(new Event('input', { bubbles: true }));
  const submit = (id: string) => (document.getElementById(id)!.closest('form') as HTMLFormElement).dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));

  it('saving one form keeps the page dirty while another form has unsaved edits; saving the other makes it clean', () => {
    type('a');
    type('b');
    submit('b');
    TestBed.inject(Saved).saved('Section B saved.');
    expect(tracker.dirty()).toBe(true);
    submit('a');
    TestBed.inject(Saved).saved('Section A saved.');
    expect(tracker.dirty()).toBe(false);
  });

  it('a section form re-created with the same key keeps its unsaved state, and its save clears it', () => {
    type('a');
    const old = root.querySelector('[data-ww-form="section-a"]')!;
    old.remove(); // the section is switched away (its draft stays in the component)
    expect(tracker.dirty()).toBe(true);
    const again = document.createElement('form');
    again.setAttribute('data-ww-form', 'section-a');
    again.innerHTML = '<input id="a2">';
    again.addEventListener('submit', (e) => e.preventDefault());
    root.querySelector('main')!.appendChild(again);
    again.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    TestBed.inject(Saved).saved('Section A saved.');
    expect(tracker.dirty()).toBe(false);
  });

  it('a save with no form submitted clears the page only when exactly one form is dirty', () => {
    type('a');
    TestBed.inject(Saved).saved('Saved.');
    expect(tracker.dirty()).toBe(false);
    type('a');
    type('b');
    TestBed.inject(Saved).saved('Saved.');
    expect(tracker.dirty()).toBe(true);
  });

  it('review M4: a form with a stable key keeps its unsaved state when removed (a section switch keeps its draft)', async () => {
    type('a');
    root.querySelector('[data-ww-form="section-a"]')!.remove();
    await new Promise((r) => setTimeout(r, 0));
    expect(tracker.dirty()).toBe(true);
  });

  it('clear(key) forgets one form; clear() forgets all', () => {
    type('a');
    type('b');
    (tracker.clear as (key?: string) => void).call(tracker, 'section-a');
    expect(tracker.dirty()).toBe(true);
    tracker.clear();
    expect(tracker.dirty()).toBe(false);
  });
});
