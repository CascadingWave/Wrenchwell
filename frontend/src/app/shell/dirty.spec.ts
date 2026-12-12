import { TestBed } from '@angular/core/testing';
import { ActivatedRouteSnapshot, RouterStateSnapshot } from '@angular/router';
import { isObservable, firstValueFrom } from 'rxjs';
import { AppDialog, LeaveChoice } from './app-dialog';
import { DirtyTracker, leaveGuard } from './dirty';
import { Saved } from './feedback';
import { Toast } from './toast';

/**
 * UX1 Round B, contract D (UI Standard v2 rule 9.10): DirtyTracker marks dirty on input/change inside `main form` except
 * forms with role="search" or data-ww-nodirty; confirmLeave() is true when clean (no dialog) and otherwise asks the app's
 * own dialog (AppDialog.confirmLeave: Keep editing -> false and still dirty, Leave and discard -> true and clean), never
 * window.confirm; beforeunload sets returnValue only while dirty; leaveGuard (CanDeactivateFn) answers the same; Saved
 * shows the toast and clears dirty.
 *
 * contract assumptions: the tracker listens on the document from the moment it is created (it is a root service the
 * shell injects); the events bubble from the field; leaveGuard may return a boolean, a Promise or an Observable.
 */
describe('DirtyTracker, leaveGuard and Saved (Standard 9.10)', () => {
  let dialog: { confirmLeave: ReturnType<typeof vi.fn> };
  let tracker: DirtyTracker;
  let root: HTMLElement;

  beforeEach(() => {
    dialog = { confirmLeave: vi.fn(async (): Promise<LeaveChoice> => 'keep') };
    TestBed.configureTestingModule({ providers: [{ provide: AppDialog, useValue: dialog }] });
    root = document.createElement('div');
    root.className = 'ww-app'; // Developer (code review): the tracker counts only the signed-in app's forms (.ww-app main)
    root.innerHTML = `
      <header><form id="topbar"><input id="hdr"></form></header>
      <main>
        <form id="edit"><input id="name"><select id="cls"><option>A</option><option>B</option></select><textarea id="notes"></textarea></form>
        <form role="search" id="filters"><input id="q"></form>
        <form data-ww-nodirty id="opts"><input id="density"></form>
        <div id="outside-form"><input id="loose"></div>
      </main>`;
    document.body.appendChild(root);
    tracker = TestBed.inject(DirtyTracker);
  });

  afterEach(() => {
    root.remove();
    vi.restoreAllMocks();
  });

  const fire = (id: string, type: 'input' | 'change' = 'input') => document.getElementById(id)!.dispatchEvent(new Event(type, { bubbles: true }));

  async function guard(): Promise<boolean> {
    const r = TestBed.runInInjectionContext(() =>
      leaveGuard({} as never, {} as ActivatedRouteSnapshot, {} as RouterStateSnapshot, {} as RouterStateSnapshot));
    if (isObservable(r)) return (await firstValueFrom(r)) as boolean;
    return (await Promise.resolve(r)) as boolean;
  }

  function beforeUnload(): { defaultPrevented: boolean; returnValue: unknown } {
    const e = new Event('beforeunload', { cancelable: true });
    // an own plain property, so whatever the handler assigns is visible as written (jsdom's legacy returnValue is boolean)
    Object.defineProperty(e, 'returnValue', { value: undefined, writable: true, configurable: true });
    window.dispatchEvent(e);
    return { defaultPrevented: e.defaultPrevented, returnValue: (e as unknown as { returnValue: unknown }).returnValue };
  }

  it('starts clean', () => {
    expect(tracker.dirty()).toBe(false);
  });

  it('typing in a main form marks dirty (input on a text field, change on a select)', () => {
    fire('name');
    expect(tracker.dirty()).toBe(true);
    tracker.clear();
    expect(tracker.dirty()).toBe(false);
    fire('cls', 'change');
    expect(tracker.dirty()).toBe(true);
    tracker.clear();
    fire('notes');
    expect(tracker.dirty()).toBe(true);
  });

  it('a role="search" form, a data-ww-nodirty form, a field outside a form and a form outside main do not mark dirty', () => {
    fire('q');
    fire('q', 'change');
    fire('density');
    fire('loose');
    fire('hdr');
    expect(tracker.dirty()).toBe(false);
  });

  it('Developer (code review): a form of the bare sign-in shell (no .ww-app) never marks dirty', () => {
    const bare = document.createElement('div');
    bare.className = 'ww-bare';
    bare.innerHTML = '<main><form><input id="signin-email"></form></main>';
    document.body.appendChild(bare);
    fire('signin-email');
    expect(tracker.dirty()).toBe(false);
    bare.remove();
  });

  it('confirmLeave when clean resolves true without the dialog', async () => {
    await expect(tracker.confirmLeave()).resolves.toBe(true);
    expect(dialog.confirmLeave).not.toHaveBeenCalled();
  });

  it('confirmLeave when dirty asks the app dialog: Keep editing -> false and still dirty', async () => {
    const confirm = vi.spyOn(window, 'confirm').mockImplementation(() => true);
    fire('name');
    dialog.confirmLeave.mockResolvedValueOnce('keep');
    await expect(tracker.confirmLeave()).resolves.toBe(false);
    expect(dialog.confirmLeave).toHaveBeenCalledTimes(1);
    expect(tracker.dirty()).toBe(true);
    expect(confirm).not.toHaveBeenCalled();
  });

  it('confirmLeave when dirty: Leave and discard -> true and clean; window.confirm is never used', async () => {
    const confirm = vi.spyOn(window, 'confirm').mockImplementation(() => false);
    fire('name');
    dialog.confirmLeave.mockResolvedValueOnce('discard');
    await expect(tracker.confirmLeave()).resolves.toBe(true);
    expect(tracker.dirty()).toBe(false);
    expect(confirm).not.toHaveBeenCalled();
  });

  it('beforeunload sets returnValue only while dirty', () => {
    const clean = beforeUnload();
    expect(clean.defaultPrevented).toBe(false);
    expect(clean.returnValue).toBeUndefined();

    fire('name');
    const dirty = beforeUnload();
    expect(dirty.defaultPrevented || dirty.returnValue !== undefined).toBe(true);

    tracker.clear();
    const again = beforeUnload();
    expect(again.defaultPrevented).toBe(false);
    expect(again.returnValue).toBeUndefined();
  });

  it('leaveGuard: clean -> true without the dialog; dirty + Keep editing -> false (still dirty); dirty + Leave and discard -> true and clean', async () => {
    await expect(guard()).resolves.toBe(true);
    expect(dialog.confirmLeave).not.toHaveBeenCalled();

    fire('name');
    dialog.confirmLeave.mockResolvedValueOnce('keep');
    await expect(guard()).resolves.toBe(false);
    expect(tracker.dirty()).toBe(true);

    dialog.confirmLeave.mockResolvedValueOnce('discard');
    await expect(guard()).resolves.toBe(true);
    expect(tracker.dirty()).toBe(false);
    expect(dialog.confirmLeave).toHaveBeenCalledTimes(2);
  });

  it('Saved.saved(message) shows the toast (no Undo) and clears dirty', () => {
    const toast = TestBed.inject(Toast);
    const show = vi.spyOn(toast, 'show');
    fire('name');
    TestBed.inject(Saved).saved('Asset CWP-01 saved.');
    expect(show).toHaveBeenCalledTimes(1);
    expect(show.mock.calls[0][0]).toBe('Asset CWP-01 saved.');
    expect(show.mock.calls[0][1]).toBeUndefined();
    expect(toast.current()?.text).toBe('Asset CWP-01 saved.');
    expect(tracker.dirty()).toBe(false);
    toast.dismiss();
  });

  it('Saved.saved(message, undo) passes the Undo action to the toast', async () => {
    const toast = TestBed.inject(Toast);
    const undo = vi.fn();
    fire('name');
    TestBed.inject(Saved).saved('Removed Assets from favorites.', undo);
    expect(toast.current()?.text).toBe('Removed Assets from favorites.');
    expect(toast.current()?.undo).toBeDefined();
    expect(tracker.dirty()).toBe(false);
    await toast.undo();
    expect(undo).toHaveBeenCalledTimes(1);
  });
});
