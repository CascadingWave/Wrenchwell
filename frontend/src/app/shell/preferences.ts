import { Injectable, effect, inject, signal, untracked } from '@angular/core';
import { Api, ApiError } from '../core/api';
import { Session } from '../core/session';

interface Stored {
  value: unknown;
  version: number | null;
}

interface PrefItem {
  key: string;
  value: unknown;
  version: number;
}

/**
 * The signed-in person's preferences (UX1; UI Standard v2 rule 9.12): menu groups, the narrow menu, favorites, view
 * options and saved filters. The server (GET/PUT /me/preferences, person-level isolation) is the record; a copy in
 * this browser, keyed by organization and person, avoids a flash on first paint. set() applies at once and saves after
 * 300 ms per key with the version last seen; a 412 (changed in another tab) reloads and retries once.
 */
@Injectable({ providedIn: 'root' })
export class Preferences {
  static readonly Debounce = 300;
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly state = signal<Record<string, Stored>>({});
  private readonly timers = new Map<string, ReturnType<typeof setTimeout>>();
  private readonly retried = new Set<string>();
  private readonly dirty = new Set<string>();
  private copyKey = '';

  /** The current value of a key, or the fallback; reads a signal, so it can be used in computed() and templates. */
  get<T>(key: string, fallback: T): T {
    const s = this.state()[key];
    return s === undefined || s.value === undefined || s.value === null ? fallback : (s.value as T);
  }

  private owner: string | null = null;

  constructor() {
    // a change still inside its 300 ms wait is sent when the page is left (reload, tab close, sign-in elsewhere)
    if (typeof window !== 'undefined') window.addEventListener('pagehide', () => this.flush());
    // CSE-UX1-04: when the signed-in person changes or the session ends (sign-out, idle timeout), nothing of the previous
    // person's preferences stays in memory and no pending change is written for the next person
    effect(() => {
      const me = this.session.me();
      const id = me ? `${me.organization.id}.${me.user.id}` : null;
      untracked(() => {
        if (id !== this.owner) {
          if (this.owner !== null) this.clear();
          this.owner = id;
        }
      });
    });
  }

  /** Sends every change still waiting, with fetch keepalive so it survives the page being unloaded. */
  flush(): void {
    for (const [key, t] of [...this.timers.entries()]) {
      clearTimeout(t);
      this.timers.delete(key);
      const s = this.state()[key];
      if (!s || typeof fetch !== 'function') continue;
      const xsrf = /(?:^|;\s*)XSRF-TOKEN=([^;]*)/.exec(typeof document === 'undefined' ? '' : document.cookie)?.[1];
      void fetch(`/api/v1/me/preferences/${encodeURIComponent(key)}`, {
        method: 'PUT', keepalive: true, credentials: 'same-origin',
        headers: { 'Content-Type': 'application/json', ...(xsrf ? { 'X-XSRF-TOKEN': decodeURIComponent(xsrf) } : {}) },
        body: JSON.stringify({ value: s.value, version: s.version }),
      }).catch(() => undefined);
    }
  }

  /** Reads the browser copy at once, then the server (the record). */
  async load(): Promise<void> {
    const me = this.session.me();
    this.copyKey = me ? `ww.prefs.${me.organization.id}.${me.user.id}` : '';
    this.state.set({}); // CSE-UX1-04: start from nothing; only this person's copy, then the server
    if (this.copyKey) {
      try {
        const raw = localStorage.getItem(this.copyKey);
        if (raw) this.state.set(JSON.parse(raw) as Record<string, Stored>);
      } catch {
        // no usable copy: the server answer follows
      }
    }
    await this.reload();
  }

  set(key: string, value: unknown): void {
    this.state.update((s) => ({ ...s, [key]: { value, version: s[key]?.version ?? null } }));
    this.dirty.add(key);
    this.writeCopy();
    this.schedule(key);
  }

  /** Clears the in-memory state (sign-out); the browser copy stays for the same person's next visit. */
  clear(): void {
    for (const t of this.timers.values()) clearTimeout(t);
    this.timers.clear();
    this.dirty.clear();
    this.retried.clear();
    this.state.set({});
  }

  private schedule(key: string): void {
    const t = this.timers.get(key);
    if (t) clearTimeout(t);
    this.timers.set(key, setTimeout(() => void this.save(key), Preferences.Debounce));
  }

  private async save(key: string): Promise<void> {
    this.timers.delete(key);
    const s = this.state()[key];
    if (!s) return;
    try {
      const r = await this.api.put<PrefItem>(`/me/preferences/${encodeURIComponent(key)}`, { value: s.value, version: s.version });
      this.state.update((all) => ({ ...all, [key]: { value: all[key]?.value ?? r.value, version: r.version } }));
      if (!this.timers.has(key)) this.dirty.delete(key);
      this.retried.delete(key);
      this.writeCopy();
    } catch (e) {
      if (e instanceof ApiError && e.status === 412 && !this.retried.has(key)) {
        this.retried.add(key);
        await this.reload();
        this.schedule(key);
      } else {
        // the value stays applied for this page; it is saved again with the next change
        this.dirty.delete(key);
      }
    }
  }

  private async reload(): Promise<void> {
    try {
      const r = await this.api.get<{ items: PrefItem[] }>('/me/preferences');
      const pending = this.state();
      const next: Record<string, Stored> = {};
      for (const i of r.items) next[i.key] = { value: i.value, version: i.version };
      // a change still waiting to be saved keeps its value; it takes the server's version
      for (const k of this.dirty) next[k] = { value: pending[k]?.value, version: next[k]?.version ?? null };
      this.state.set(next);
      this.writeCopy();
    } catch {
      // unreachable: the copy (if any) stays in use
    }
  }

  private writeCopy(): void {
    if (!this.copyKey) return;
    try {
      localStorage.setItem(this.copyKey, JSON.stringify(this.state()));
    } catch {
      // storage unavailable (private mode): the server copy is enough
    }
  }
}

/**
 * Operator console preferences (UX1 fork F6): operators have no tenant and no server store; their view options and the
 * narrow-menu choice are kept in this browser only, keyed by the operator account. Provided by the operator shell in
 * place of Preferences; same reading and writing surface.
 */
@Injectable()
export class LocalPreferences {
  private readonly state = signal<Record<string, unknown>>({});
  private key = '';

  get<T>(key: string, fallback: T): T {
    const v = this.state()[key];
    return v === undefined || v === null ? fallback : (v as T);
  }

  /** Reads the copy of one operator account (call again after sign-in with its id). */
  async load(owner = 'operator'): Promise<void> {
    this.key = `ww.oprefs.${owner}`;
    try {
      this.state.set(JSON.parse(localStorage.getItem(this.key) ?? '{}') as Record<string, unknown>);
    } catch {
      this.state.set({});
    }
  }

  set(key: string, value: unknown): void {
    this.state.update((s) => ({ ...s, [key]: value }));
    try {
      if (this.key) localStorage.setItem(this.key, JSON.stringify(this.state()));
    } catch {
      // storage unavailable: the choice lasts for this page
    }
  }

  clear(): void {
    this.state.set({});
  }
}
