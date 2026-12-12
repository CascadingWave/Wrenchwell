import { Injectable, OnDestroy, computed, inject, signal } from '@angular/core';
import { CanDeactivateFn } from '@angular/router';
import { AppDialog } from './app-dialog';

/**
 * Unsaved changes (UX1; UI Standard v2 rule 9.10). One tracker for every form of the signed-in app (.ww-app main): typing
 * or choosing in a form marks THAT form dirty (filter forms, role="search", and forms marked data-ww-nodirty excepted);
 * the page is dirty while any form is (review M2: a save clears only the form that was saved). A form's key is its
 * data-ww-form attribute, else its id, else the element itself, so a section form re-created by a tab switch keeps its
 * key and its unsaved state. Leaving by route change or sign-out asks first in the app's own dialog ("Leave this
 * page?"), never the browser confirm; closing the tab uses the browser's standard unload prompt.
 */
@Injectable({ providedIn: 'root' })
export class DirtyTracker implements OnDestroy {
  private readonly dialog = inject(AppDialog);
  private readonly forms = signal<ReadonlySet<string>>(new Set());
  /** True while any form of the page has unsaved changes. */
  readonly dirty = computed(() => this.forms().size > 0);
  private asking: Promise<boolean> | null = null;
  /** The form whose submit (or button) was used last: the one a following save confirms. */
  private lastForm: string | null = null;
  private readonly autoKeys = new WeakMap<Element, string>();
  private seq = 0;

  private readonly off: (() => void)[] = [];

  constructor() {
    if (typeof document === 'undefined') return;
    const tracked = (t: Element | null): HTMLFormElement | null => {
      const form = (t?.closest?.('form') ?? null) as HTMLFormElement | null;
      // only forms of the signed-in app (staff and operator shells, .ww-app); sign-in pages use the bare shell
      if (!form || !form.closest('main') || !form.closest('.ww-app')) return null;
      if (form.getAttribute('role') === 'search' || form.hasAttribute('data-ww-nodirty') || t?.closest('[data-ww-nodirty]')) return null;
      return form;
    };
    const mark = (e: Event) => {
      const form = tracked(e.target as Element | null);
      if (form) this.add(this.keyOf(form));
    };
    const used = (e: Event) => {
      const t = e.target as Element | null;
      // a submit of the form, or a click on a button inside it (a save that is not a submit)
      const form = e.type === 'submit' ? tracked(t) : t?.closest?.('button') ? tracked(t) : null;
      if (form) this.lastForm = this.keyOf(form);
    };
    const unload = (e: Event) => {
      if (!this.dirty()) return;
      e.preventDefault();
      (e as BeforeUnloadEvent).returnValue = '';
    };
    document.addEventListener('input', mark, true);
    document.addEventListener('change', mark, true);
    document.addEventListener('submit', used, true);
    document.addEventListener('click', used, true);
    window.addEventListener('beforeunload', unload);
    this.off.push(
      () => document.removeEventListener('input', mark, true),
      () => document.removeEventListener('change', mark, true),
      () => document.removeEventListener('submit', used, true),
      () => document.removeEventListener('click', used, true),
      () => window.removeEventListener('beforeunload', unload),
    );
  }

  ngOnDestroy(): void {
    this.off.forEach((f) => f());
  }

  /** The key of a form: data-ww-form, else its id, else a key of the element itself. */
  keyOf(form: Element): string {
    const explicit = form.getAttribute('data-ww-form') || form.id;
    if (explicit) return explicit;
    let k = this.autoKeys.get(form);
    if (!k) this.autoKeys.set(form, (k = `form-${++this.seq}`));
    return k;
  }

  /** C-04: whether one form (by key) has unsaved changes. Read only; the listeners above are unchanged. */
  isDirty(key: string): boolean {
    return this.forms().has(key);
  }

  private add(key: string): void {
    if (this.forms().has(key)) return;
    this.forms.set(new Set([...this.forms(), key]));
  }

  /** Forgets one form (its key), or every form when no key is given (Leave and discard, a timeout). */
  clear(key?: string): void {
    if (key === undefined) {
      this.forms.set(new Set());
      this.lastForm = null;
      return;
    }
    if (!this.forms().has(key)) return;
    const next = new Set(this.forms());
    next.delete(key);
    this.forms.set(next);
  }

  /**
   * A save succeeded (Saved.saved): the form submitted last is no longer dirty. When no form was submitted (a save from a
   * dialog or a page-head button outside the form), the page is clean only if exactly one form was dirty.
   */
  saved(): void {
    const key = this.lastForm;
    this.lastForm = null;
    if (key !== null) this.clear(key); // only the form that was saved, even when it had no edits of its own
    else if (this.forms().size === 1) this.clear();
  }

  /** True when the page may be left: nothing unsaved, or the person chose Leave and discard. */
  confirmLeave(recordName?: string): Promise<boolean> {
    if (!this.dirty()) return Promise.resolve(true);
    if (this.asking) return this.asking;
    this.asking = this.dialog.confirmLeave(recordName).then((choice) => {
      this.asking = null;
      if (choice !== 'discard') return false;
      this.clear();
      return true;
    });
    return this.asking;
  }
}

/** Applied to every staff and operator console route: a route change asks first when the page has unsaved changes. */
export const leaveGuard: CanDeactivateFn<unknown> = () => inject(DirtyTracker).confirmLeave();
