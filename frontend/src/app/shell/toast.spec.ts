import { TestBed } from '@angular/core/testing';
import { Toast, ToastHost } from './toast';

/**
 * UX1 Round A: the toast (UI Standard v2 rule 9.10; contract "shell/toast.ts"): announced (role="status"), about 4 s,
 * 9 s with Undo; Undo calls the action once and dismisses.
 */
describe('Toast and ToastHost (Standard 9.10)', () => {
  beforeEach(() => vi.useFakeTimers());
  afterEach(() => vi.useRealTimers());

  function host() {
    const f = TestBed.createComponent(ToastHost);
    const toast = TestBed.inject(Toast);
    f.detectChanges();
    const el: HTMLElement = f.nativeElement;
    const status = () => el.querySelector('[role="status"]') as HTMLElement | null;
    const undo = () => [...el.querySelectorAll('button')].find((b) => b.textContent?.trim() === 'Undo') as HTMLButtonElement | undefined;
    return { f, toast, el, status, undo };
  }

  it('shows the message in a role="status" element', () => {
    const { f, toast, status } = host();
    toast.show('Asset CWP-01 saved.');
    f.detectChanges();
    expect(status()).not.toBeNull();
    expect(status()!.textContent).toContain('Asset CWP-01 saved.');
  });

  it('without undo: no Undo button, dismissed after 4000 ms (still there at 3999 ms)', () => {
    const { f, toast, el, undo } = host();
    toast.show('Saved.');
    f.detectChanges();
    expect(undo()).toBeUndefined();
    vi.advanceTimersByTime(3999);
    f.detectChanges();
    expect(el.textContent).toContain('Saved.');
    vi.advanceTimersByTime(1);
    f.detectChanges();
    expect(el.textContent).not.toContain('Saved.');
  });

  it('with undo: an Undo button, kept for 9000 ms (still there at 8999 ms, gone at 9000 ms)', () => {
    const { f, toast, el, undo } = host();
    toast.show('Removed Assets from favorites.', () => undefined);
    f.detectChanges();
    expect(undo()).toBeDefined();
    vi.advanceTimersByTime(4000);
    f.detectChanges();
    expect(el.textContent).toContain('Removed Assets from favorites.');
    vi.advanceTimersByTime(4999);
    f.detectChanges();
    expect(el.textContent).toContain('Removed Assets from favorites.');
    vi.advanceTimersByTime(1);
    f.detectChanges();
    expect(el.textContent).not.toContain('Removed Assets from favorites.');
  });

  it('clicking Undo calls the action exactly once and dismisses the toast', async () => {
    const { f, toast, el, undo } = host();
    const action = vi.fn();
    toast.show('Marked 3 notifications as read.', action);
    f.detectChanges();
    undo()!.click();
    await vi.advanceTimersByTimeAsync(0);
    f.detectChanges();
    expect(action).toHaveBeenCalledTimes(1);
    expect(el.textContent).not.toContain('Marked 3 notifications as read.');
    expect(undo()).toBeUndefined();
    vi.advanceTimersByTime(10000);
    f.detectChanges();
    expect(action).toHaveBeenCalledTimes(1);
  });

  it('accepts an async undo action', async () => {
    const { f, toast, undo } = host();
    let done = false;
    toast.show('Removed filter.', async () => {
      done = true;
    });
    f.detectChanges();
    undo()!.click();
    await vi.advanceTimersByTimeAsync(0);
    expect(done).toBe(true);
  });

  it('a new toast replaces the message and restarts its timer', () => {
    const { f, toast, el } = host();
    toast.show('First.');
    f.detectChanges();
    vi.advanceTimersByTime(3000);
    toast.show('Second.');
    f.detectChanges();
    // contract assumption: a later toast gets its own full 4000 ms (whether the older one is replaced or stacked is left open)
    expect(el.textContent).toContain('Second.');
    vi.advanceTimersByTime(3000);
    f.detectChanges();
    expect(el.textContent).toContain('Second.');
    vi.advanceTimersByTime(1000);
    f.detectChanges();
    expect(el.textContent).not.toContain('Second.');
  });
});
