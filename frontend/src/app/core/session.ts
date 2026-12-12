import { Injectable, computed, inject, signal } from '@angular/core';
import { CanActivateFn, Router, UrlTree } from '@angular/router';
import { Api, ApiError } from './api';
import { setDisplayZone } from '../features/records/common';
import { DirtyTracker } from '../shell/dirty';
import { Drafts } from './drafts';

export interface SiteSummary {
  id: string;
  name: string;
  shortCode: string | null;
  city: string;
  country: string;
  timeZone: string;
  status: string;
}

export interface Me {
  user: { id: string; name: string; email: string };
  organization: { id: string; code: string; name: string; defaultTimeZone: string };
  permissions: string[];
  /** The caller's own grant keys whose scope is all sites (the server's OnAllSites rule); absent from an older server = none. */
  allSitesPermissions?: string[];
  sites: SiteSummary[];
  /** sharedDevice (Run 13 R3): a badge or declared shared-device session (absent from an older server = not shared). */
  session: { idleExpiresAt: string; absoluteExpiresAt: string; warningSeconds: number; sharedDevice?: boolean };
  /** Run 6 R4b (PLT-32): the organization kind (production | sandbox); absent from an older server = production. */
  environment?: string;
}

/**
 * The signed-in principal and session timing (C7: configured timeout, warned with one-click extend, never silent).
 * The organization and permissions always come from the server; the UI hides what the user cannot do but the API
 * enforces it.
 */
@Injectable({ providedIn: 'root' })
export class Session {
  private readonly api = inject(Api);
  private readonly router = inject(Router);
  private readonly dirty = inject(DirtyTracker);
  private readonly drafts = inject(Drafts);

  private timer: ReturnType<typeof setInterval> | null = null;
  readonly me = signal<Me | null>(null);
  readonly warning = signal(false);
  readonly expiresAt = signal<Date | null>(null);
  readonly permissions = computed(() => new Set(this.me()?.permissions ?? []));
  readonly allSitesPermissions = computed(() => new Set(this.me()?.allSitesPermissions ?? []));
  /**
   * R6d PLT-11 AC4: the site the top-bar switcher narrows the user's views to ('' = all of their sites). Only one of the
   * user's own sites (me.sites, from the server) can be chosen, so it never widens access; the API enforces the scope.
   * Remembered per organization and user in this browser.
   */
  readonly siteId = signal('');
  /** Where sign-out and an idle timeout lead: the password sign-in, or badge sign-in after a badge session (R5b, PLT-53 AC3). */
  signInRoute: '/sign-in' | '/badge' = '/sign-in';

  can(key: string): boolean {
    return this.permissions().has(key);
  }

  /** The permission held on ALL sites (organization-wide writes: the part catalogue, vendors, settings; the server's OnAllSites). */
  canOnAllSites(key: string): boolean {
    return this.can(key) && this.allSitesPermissions().has(key);
  }

  async load(): Promise<Me | null> {
    try {
      const me = await this.api.get<Me>('/auth/me');
      this.me.set(me);
      this.drafts.purgeOthers(me.organization.id, me.user.id); // C-04: another person's drafts never stay in this tab
      this.restoreSite(me);
      setDisplayZone(me.organization.defaultTimeZone);
      this.track(me.session.idleExpiresAt, me.session.warningSeconds);
      return me;
    } catch (e) {
      if (e instanceof ApiError && e.status === 401) {
        this.me.set(null);
        return null;
      }
      throw e;
    }
  }

  /** PLT-11 AC4: choose a site of the user's own scope, or '' for all of them (a multi-site user only); remembered. */
  setSite(id: string): void {
    const me = this.me();
    if (!me) return;
    const sites = me.sites ?? [];
    const next = sites.some((s) => s.id === id) ? id : sites.length === 1 ? sites[0].id : '';
    this.siteId.set(next);
    try {
      localStorage.setItem(siteKey(me), next);
    } catch {
      // storage may be unavailable (private mode); the choice then lasts for this page only
    }
  }

  private restoreSite(me: Me): void {
    let saved = '';
    try {
      saved = localStorage.getItem(siteKey(me)) ?? '';
    } catch {
      saved = '';
    }
    const sites = me.sites ?? [];
    this.siteId.set(sites.some((s) => s.id === saved) ? saved : sites.length === 1 ? sites[0].id : '');
  }

  /** UX1 rule 9.5: Stay signed in posts the keep-alive (the race-safe slide, D92/D93), then reads the new idle expiry. */
  async keepAlive(): Promise<void> {
    await this.api.post('/auth/keep-alive');
    await this.load();
    this.warning.set(false);
  }

  /** Where an idle timeout leads (the band calls it at zero): sign-in with the reason and the page to return to. */
  timedOut(): void {
    const target = this.router.url;
    // C-04: values of opted-in forms are written from the DOM now, before the unsaved state is forgotten
    const me = this.me();
    if (me) this.drafts.capture(me.organization.id, me.user.id, target);
    // the idle timeout is not a choice: the leave guard must not hold the person on a page without a session (UX1)
    this.dirty.clear();
    this.clear();
    void this.router.navigate([this.signInRoute], { queryParams: { reason: 'timeout', return: target } });
  }

  async signOut(reason?: 'timeout'): Promise<void> {
    try {
      await this.api.post('/auth/sign-out');
    } catch {
      // the session may already be gone; the local state is cleared either way
    }
    this.drafts.purgeAll(); // C-04: a manual sign-out leaves no draft behind
    this.clear();
    const org = this.me()?.organization.code;
    await this.router.navigate([this.signInRoute], { queryParams: { org, reason } });
  }

  clear(): void {
    forgetRememberedLocation();
    this.me.set(null);
    this.warning.set(false);
    this.expiresAt.set(null);
    if (this.timer) clearInterval(this.timer);
    this.timer = null;
  }

  /** UX1: the countdown, its announcements and the timeout itself belong to the session band (shell/session-warning.ts). */
  private track(idleExpiresAt: string, warningSeconds: number): void {
    this.expiresAt.set(new Date(idleExpiresAt));
    if (this.timer) clearInterval(this.timer);
    this.timer = setInterval(() => {
      const e = this.expiresAt();
      this.warning.set(!!e && (e.getTime() - Date.now()) / 1000 <= warningSeconds);
    }, 1000);
  }
}

/**
 * CO-R7-18 row 33 (UX1): the asset list remembers the last location ('ww.assets.lastLocation', features/assets/asset-list.ts)
 * without a user in the key, so ending the session forgets it (and any per-user form of the key): the next person on the
 * same browser starts with no remembered location.
 */
function forgetRememberedLocation(): void {
  const key = 'ww.assets.lastLocation';
  try {
    const stale: string[] = [];
    for (let i = 0; i < localStorage.length; i++) {
      const k = localStorage.key(i);
      if (k === key || k?.startsWith(key + '.')) stale.push(k);
    }
    stale.forEach((k) => localStorage.removeItem(k));
  } catch {
    // storage may be unavailable (private mode); nothing is remembered then
  }
}

/** Where the site switcher's choice is remembered (per organization and user). */
export function siteKey(me: Me): string {
  return `ww.site.${me.organization.id}.${me.user.id}`;
}

/** Route guard: loads the principal; unauthenticated users go to sign-in with the target route kept. */
export const signedIn: CanActivateFn = (_route, state) => {
  const session = inject(Session);
  const router = inject(Router);
  return ensureSignedIn(session, router, state.url);
};

/** Route guard factory: requires a permission key such as "users.view". */
export function needs(permission: string): CanActivateFn {
  return async (_route, state) => {
    // injections happen before the first await (injection context)
    const session = inject(Session);
    const router = inject(Router);
    const ok = await ensureSignedIn(session, router, state.url);
    if (ok !== true) return ok;
    return session.can(permission) ? true : router.createUrlTree(['/denied']);
  };
}

/** Route guard factory: the permission must be held on all sites (an organization-wide screen such as New part). */
export function needsOnAllSites(permission: string): CanActivateFn {
  return async (_route, state) => {
    const session = inject(Session);
    const router = inject(Router);
    const ok = await ensureSignedIn(session, router, state.url);
    if (ok !== true) return ok;
    return session.canOnAllSites(permission) ? true : router.createUrlTree(['/denied']);
  };
}

async function ensureSignedIn(session: Session, router: Router, url: string): Promise<true | UrlTree> {
  const me = session.me() ?? (await session.load());
  return me ? true : router.createUrlTree(['/sign-in'], { queryParams: { return: url } });
}
