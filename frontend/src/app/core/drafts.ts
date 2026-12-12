import { Injectable, inject } from '@angular/core';
import { DirtyTracker } from '../shell/dirty';

/** C-04 (D5): a stored draft is restored for 30 minutes after it was written, then deleted when read. */
export const DRAFT_TTL_MINUTES = 30;
/** A draft larger than this (serialized) is not written at all rather than cut. */
export const DRAFT_MAX_BYTES = 64 * 1024;
const PREFIX = 'ww.draft.';
const VERSION_PREFIX = 'ww.draft.v1.';

/** One form's stored values: its context (for example the record being edited) and its named fields. */
export interface FormDraft {
  context: string | null;
  fields: Record<string, string | boolean>;
  /** MOB-25 (Run 3 R7b, F134): 'draft' when captured on input or pagehide (restored as "Draft restored"); absent at an idle timeout. */
  kind?: 'draft';
}

interface StoredDraft {
  savedAt: string;
  url: string;
  forms: Record<string, FormDraft>;
}

/** The route part of a URL (no query, no fragment): drafts belong to a route. */
export function routePath(url: string): string {
  return url.split(/[?#]/)[0] || '/';
}

/**
 * C-04 (D5, Identity addendum section 6): values typed in opted-in forms survive an idle timeout. They are written to
 * sessionStorage (tab only, never sent anywhere, never localStorage) only at the moment of the timeout, read straight
 * from the DOM of forms that carry data-ww-form and data-ww-restore and are dirty; there is no listener of its own.
 * Never written: password, file, hidden and one-time-code inputs, data-ww-secret controls and anything inside
 * data-ww-nodirty. Keyed by organization, person and route, so another person in the same tab never sees them.
 */
@Injectable({ providedIn: 'root' })
export class Drafts {
  private readonly dirty = inject(DirtyTracker);

  /** At an idle timeout (and, MOB-25 F134, on input and pagehide with kind 'draft'): the dirty opted-in forms of the page, for this person and route. */
  capture(orgId: string, userId: string, url: string, kind?: 'draft'): void {
    const store = storage();
    if (!store || typeof document === 'undefined') return;
    const forms: Record<string, FormDraft> = {};
    document.querySelectorAll<HTMLFormElement>('form[data-ww-form][data-ww-restore]').forEach((form) => {
      const key = form.getAttribute('data-ww-form')!;
      if (!this.dirty.isDirty(key)) return;
      forms[key] = { context: form.getAttribute('data-ww-restore-context'), fields: fieldsOf(form), kind };
    });
    if (Object.keys(forms).length === 0) return;
    const value = JSON.stringify({ savedAt: new Date().toISOString(), url, forms } satisfies StoredDraft);
    if (value.length > DRAFT_MAX_BYTES) return;
    try {
      store.setItem(keyOf(orgId, userId, url), value);
    } catch {
      // storage full or blocked: nothing is restored, which is the behaviour without drafts
    }
  }

  /** The stored draft of one form without removing it (null when absent or expired; an expired one is deleted). */
  peek(orgId: string, userId: string, url: string, formKey: string): FormDraft | null {
    return this.read(keyOf(orgId, userId, url))?.forms[formKey] ?? null;
  }

  /** The stored draft of one form, removed from storage (the whole key when no form is left). */
  take(orgId: string, userId: string, url: string, formKey: string): FormDraft | null {
    const key = keyOf(orgId, userId, url);
    const d = this.read(key);
    const form = d?.forms[formKey] ?? null;
    if (d && form) this.write(key, d, formKey);
    return form;
  }

  /** A save or Cancel of a form: its stored values go from every route of this tab. */
  drop(formKey: string): void {
    for (const key of draftKeys()) {
      const d = parse(storage()?.getItem(key) ?? null);
      if (d?.forms[formKey]) this.write(key, d, formKey);
    }
  }

  /** Manual sign-out, revocation: every draft of the tab goes (nothing else in storage is touched). */
  purgeAll(): void {
    for (const key of draftKeys()) storage()?.removeItem(key);
  }

  /** After a person is signed in: drafts of any other person or organization in this tab are deleted. */
  purgeOthers(orgId: string, userId: string): void {
    const own = `${VERSION_PREFIX}${orgId}.${userId}.`;
    for (const key of draftKeys()) if (!key.startsWith(own)) storage()?.removeItem(key);
  }

  private read(key: string): StoredDraft | null {
    const d = parse(storage()?.getItem(key) ?? null);
    if (!d) return null;
    const saved = Date.parse(d.savedAt);
    if (Number.isNaN(saved) || Date.now() - saved > DRAFT_TTL_MINUTES * 60_000) {
      storage()?.removeItem(key);
      return null;
    }
    return d;
  }

  /** Stores the draft without one form; removes the key when no form is left. */
  private write(key: string, d: StoredDraft, without: string): void {
    const forms = { ...d.forms };
    delete forms[without];
    if (Object.keys(forms).length === 0) storage()?.removeItem(key);
    else storage()?.setItem(key, JSON.stringify({ ...d, forms }));
  }
}

function keyOf(orgId: string, userId: string, url: string): string {
  return `${VERSION_PREFIX}${orgId}.${userId}.${routePath(url)}`;
}

function storage(): Storage | null {
  try {
    return typeof sessionStorage === 'undefined' ? null : sessionStorage;
  } catch {
    return null;
  }
}

function draftKeys(): string[] {
  const store = storage();
  if (!store) return [];
  const keys: string[] = [];
  for (let i = 0; i < store.length; i++) {
    const k = store.key(i);
    if (k && k.startsWith(PREFIX)) keys.push(k);
  }
  return keys;
}

function parse(raw: string | null): StoredDraft | null {
  if (!raw) return null;
  try {
    const d = JSON.parse(raw) as StoredDraft;
    return d && typeof d === 'object' && d.forms && typeof d.forms === 'object' ? d : null;
  } catch {
    return null;
  }
}

/** True for a control whose value is never stored. */
export function isSecretControl(el: Element): boolean {
  if (el.closest('[data-ww-nodirty]') || el.hasAttribute('data-ww-secret')) return true;
  if (el instanceof HTMLInputElement) {
    const t = el.type.toLowerCase();
    if (t === 'password' || t === 'file' || t === 'hidden') return true;
    if ((el.getAttribute('autocomplete') ?? '').toLowerCase() === 'one-time-code') return true;
  }
  return false;
}

/** The name of a control (its name, else its id), or null when it has neither. */
export function controlName(el: Element): string | null {
  return el.getAttribute('name') || el.id || null;
}

function fieldsOf(form: HTMLFormElement): Record<string, string | boolean> {
  const fields: Record<string, string | boolean> = {};
  form.querySelectorAll<HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement>('input, select, textarea').forEach((el) => {
    if (isSecretControl(el)) return;
    const name = controlName(el);
    if (!name) return;
    if (el instanceof HTMLInputElement && el.type === 'radio') {
      // CR-07: a radio group is stored as the value of its checked radio ('' when none is checked)
      if (el.checked) fields[name] = el.value;
      else if (!(name in fields)) fields[name] = '';
      return;
    }
    if (el instanceof HTMLInputElement && el.type === 'checkbox') {
      fields[name] = el.checked;
      return;
    }
    fields[name] = el.value;
  });
  return fields;
}
