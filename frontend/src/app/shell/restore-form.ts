import { AfterViewInit, Directive, ElementRef, OnDestroy, effect, inject } from '@angular/core';
import { Router } from '@angular/router';
import { Drafts, controlName, isSecretControl } from '../core/drafts';
import { en } from '../core/i18n';
import { drf } from '../core/strings/drafts-r7b';
import { Session } from '../core/session';
import { DirtyTracker } from './dirty';

type Control = HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement;

/** MOB-25 (F134): the pause after typing before the draft is written (under 3 seconds; pagehide writes at once). */
const DRAFT_DEBOUNCE_MS = 800;

/**
 * C-04 (D5): opts one form into restore after an idle timeout (form[wwRestore]; the form also needs its stable
 * data-ww-form key). It marks the form data-ww-restore so the timeout captures it, and when the form is rendered for the
 * same organization, person and route it applies the stored draft once: plain controls are filled and input and change
 * are dispatched (the form is unsaved again through the existing tracker), and a polite notice with Discard appears in
 * the form. Discard puts back the values the form had and forgets its unsaved state.
 * MOB-25 (Run 3 R7b, contract F134): the page's dirty opted-in forms are also captured while typing (debounced, so the
 * restore's own input events are not written back at once) and at once when the page goes away (pagehide, or hidden on a
 * phone), through the same Drafts store (sessionStorage, per organization, person and route; purged at sign-out). A draft
 * captured this way is restored with "Draft restored". When the form becomes clean again (saved, cancelled, discarded) its
 * draft on this route goes. Only forms of the signed-in app (.ww-app) are captured: the public request form keeps what is
 * typed in memory only (R-5). dirty.ts is unchanged (OF1).
 */
@Directive({
  selector: 'form[wwRestore]',
  host: { 'data-ww-restore': '', '[attr.data-ww-kept]': 'kept', '(input)': 'later()', '(change)': 'later()', '(window:pagehide)': 'now()', '(document:visibilitychange)': 'hidden()' },
})
export class RestoreForm implements AfterViewInit, OnDestroy {
  private readonly host = inject<ElementRef<HTMLFormElement>>(ElementRef);
  private readonly drafts = inject(Drafts);
  private readonly session = inject(Session);
  private readonly router = inject(Router);
  private readonly dirty = inject(DirtyTracker);
  /** F135: what the shell's connection banner says while this form is on the page (it keeps the draft). */
  readonly kept = drf.kept;
  private notice: HTMLElement | null = null;
  private timer: ReturnType<typeof setTimeout> | null = null;
  /** MOB-25: the pending debounced capture. */
  private typing: ReturnType<typeof setTimeout> | null = null;
  /** MOB-25: the route the form was opened on (a draft dropped when the form is clean again is this route's only). */
  private url = this.router.url;
  /** MOB-25: whether the form was dirty when last seen, so its draft goes on the step back to clean. */
  private was = false;

  constructor() {
    effect(() => {
      const key = this.host.nativeElement.getAttribute('data-ww-form') ?? '';
      const now = this.dirty.isDirty(key); // read for every key, so the effect follows the tracker from the first run
      if (this.was && !now) this.forget(key);
      this.was = now;
    });
  }

  ngAfterViewInit(): void {
    this.url = this.router.url;
    // after ngModel has written the form's own values, so a draft is applied over them (and Discard can put them back)
    this.timer = setTimeout(() => this.apply());
  }

  ngOnDestroy(): void {
    if (this.timer) clearTimeout(this.timer);
    if (this.typing) clearTimeout(this.typing);
    const key = this.host.nativeElement.getAttribute('data-ww-form');
    if (key && this.was && !this.dirty.isDirty(key)) this.forget(key);
  }

  /** MOB-25: typing or choosing; the draft is written once the person pauses. */
  later(): void {
    if (this.typing) clearTimeout(this.typing);
    this.typing = setTimeout(() => this.now(), DRAFT_DEBOUNCE_MS);
  }

  /** MOB-25: the page goes away (reload, tab closed, phone asleep): the draft is written now. */
  now(): void {
    if (this.typing) clearTimeout(this.typing);
    this.typing = null;
    const me = this.session.me();
    // R-5: no person, or a form outside the signed-in app (the public request form): nothing is written to the browser
    if (!me || !this.host.nativeElement.closest('.ww-app')) return;
    this.drafts.capture(me.organization.id, me.user.id, this.router.url, 'draft');
  }

  /** MOB-25: a phone switching app often hides the page without a pagehide. */
  hidden(): void {
    if (document.visibilityState === 'hidden') this.now();
  }

  /** The form is clean again (saved, cancelled, discarded) while a person is signed in: its draft on this route goes. */
  private forget(key: string): void {
    const me = this.session.me();
    if (me && key) this.drafts.take(me.organization.id, me.user.id, this.url, key);
  }

  private apply(): void {
    const form = this.host.nativeElement;
    const key = form.getAttribute('data-ww-form');
    const me = this.session.me();
    if (!key || !me) return;
    // CSE-R2-03: a draft is applied only to the same record it was captured for (data-ww-restore-context); one for
    // another record is left in place for that record's form and never written into this one
    const peeked = this.drafts.peek(me.organization.id, me.user.id, this.router.url, key);
    if (!peeked || (peeked.context ?? null) !== form.getAttribute('data-ww-restore-context')) return;
    const draft = this.drafts.take(me.organization.id, me.user.id, this.router.url, key);
    if (!draft) return;
    const before = new Map<Control, string | boolean>();
    for (const el of this.controls(form)) {
      const name = controlName(el);
      if (!name || !(name in draft.fields)) continue;
      before.set(el, checkable(el) ? el.checked : el.value);
      set(el, draft.fields[name]);
    }
    if (before.size === 0) return;
    this.showNotice(form, key, before, draft.kind === 'draft' ? drf.restored : en.common.draftRestored);
  }

  private controls(form: HTMLFormElement): Control[] {
    return [...form.querySelectorAll<Control>('input, select, textarea')].filter((el) => !isSecretControl(el));
  }

  private showNotice(form: HTMLFormElement, key: string, before: Map<Control, string | boolean>, words: string): void {
    const box = document.createElement('div');
    box.className = 'ww-banner ww-banner--info';
    box.setAttribute('role', 'status');
    box.setAttribute('aria-live', 'polite');
    box.setAttribute('data-ww-nodirty', '');
    const text = document.createElement('p');
    text.textContent = words;
    const discard = document.createElement('button');
    discard.type = 'button';
    discard.className = 'ww-btn ww-btn-sm';
    discard.textContent = en.common.draftDiscard;
    discard.addEventListener('click', () => {
      for (const [el, value] of before) set(el, value);
      this.dirty.clear(key);
      box.remove();
      this.notice = null;
    });
    box.append(text, discard);
    form.insertBefore(box, form.firstChild);
    this.notice = box;
  }
}

function checkable(el: Control): el is HTMLInputElement {
  return el instanceof HTMLInputElement && (el.type === 'checkbox' || el.type === 'radio');
}

/**
 * Sets a control and tells Angular forms and the unsaved-changes tracker, as typing would. CO-B (Run 3 R2a): a radio
 * fires change only when it ends checked, as a click would; a listener (Angular's radio control, a page's own handler)
 * therefore never sees an unchecked radio of the group change last and take its value.
 */
function set(el: Control, value: string | boolean): void {
  const radio = el instanceof HTMLInputElement && el.type === 'radio';
  // CR-07: a radio is checked when the stored value is its own (a boolean is its own previous state, for Discard)
  if (radio) el.checked = typeof value === 'boolean' ? value : value === el.value;
  else if (checkable(el)) el.checked = value === true;
  else el.value = String(value);
  el.dispatchEvent(new Event('input', { bubbles: true }));
  if (radio && !el.checked) return;
  el.dispatchEvent(new Event('change', { bubbles: true }));
}
