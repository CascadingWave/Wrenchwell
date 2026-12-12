import { Icon, IconName } from '../../shell/icons';
import { DirtyTracker } from '../../shell/dirty';
import { LocalPreferences, Preferences } from '../../shell/preferences';
import { ToastHost } from '../../shell/toast';
import { SessionSource, SessionWarning } from '../../shell/session-warning';
import { SkipLink, focusPageHeading } from '../../shell/skip-link';
import { ViewOptions, ViewOptionsMenu } from '../../shell/view-options';
import { shl } from '../../core/strings/shell';
import { StatusBadge, Tone } from '../../shell/table/status-badge';
import { ChangeDetectionStrategy, Component, Injectable, computed, inject, input, signal } from '@angular/core';
import { NavigationEnd, Router, RouterLink, RouterLinkActive, RouterOutlet, CanActivateFn, UrlTree } from '@angular/router';
import { filter } from 'rxjs';
import { Api, ApiError } from '../../core/api';
import { en, fmt } from '../../core/i18n';
import { op } from '../../core/strings/operator';

/** The signed-in operator (operator realm; never a tenant principal). */
export interface OperatorMe {
  id: string;
  name: string;
  email: string | null;
  role: string;
  session: { idleExpiresAt: string | null; absoluteExpiresAt: string | null };
}

/**
 * Operator console session (PLT-43): its own cookie and endpoints under /api/v1/operator. Separate from the staff
 * Session service, so a staff principal never leaks into the console or the reverse.
 */
@Injectable({ providedIn: 'root' })
export class OperatorSession {
  private readonly api = inject(Api);
  private readonly dirty = inject(DirtyTracker);
  private readonly router = inject(Router);
  private timer: ReturnType<typeof setInterval> | null = null;
  readonly me = signal<OperatorMe | null>(null);
  readonly warning = signal(false);
  /** UX1 rule 9.5: the idle expiry the session band counts down to. */
  readonly expiresAt = signal<Date | null>(null);
  readonly isAdmin = computed(() => this.me()?.role === 'console_administrator');

  async load(): Promise<OperatorMe | null> {
    try {
      const me = await this.api.get<OperatorMe>('/operator/auth/me');
      this.me.set(me);
      this.track(me.session.idleExpiresAt);
      return me;
    } catch (e) {
      if (e instanceof ApiError && e.status === 401) {
        this.clear();
        return null;
      }
      throw e;
    }
  }

  async keepAlive(): Promise<void> {
    await this.api.post('/operator/auth/keep-alive');
    await this.load();
    this.warning.set(false);
  }

  async signOut(reason?: 'timeout'): Promise<void> {
    try {
      await this.api.post('/operator/auth/sign-out');
    } catch {
      // the session may already be gone; local state is cleared either way
    }
    this.clear();
    await this.router.navigate(['/operator/sign-in'], { queryParams: { reason } });
  }

  clear(): void {
    this.me.set(null);
    this.warning.set(false);
    this.expiresAt.set(null);
    if (this.timer) clearInterval(this.timer);
    this.timer = null;
  }

  private track(idleExpiresAt: string | null): void {
    if (this.timer) clearInterval(this.timer);
    this.expiresAt.set(idleExpiresAt ? new Date(idleExpiresAt) : null);
    if (!idleExpiresAt) return;
    const expires = new Date(idleExpiresAt).getTime();
    // UX1: the countdown and the timeout itself belong to the session band; this keeps the warning flag for callers
    this.timer = setInterval(() => this.warning.set((expires - Date.now()) / 1000 <= 120), 1000);
  }

  /** At zero (called by the session band): the operator sign-in with the reason and the page to return to. */
  timedOut(): void {
    const target = this.router.url;
    this.dirty.clear(); // the timeout is not held by the leave guard (UX1)
    this.clear();
    void this.router.navigate(['/operator/sign-in'], { queryParams: { reason: 'timeout', return: target } });
  }
}

/** Route guard: an operator session is required; otherwise the operator sign-in with the target kept. */
export const operatorSignedIn: CanActivateFn = async (_route, state) => {
  const session = inject(OperatorSession);
  const router = inject(Router);
  const me = session.me() ?? (await session.load());
  return me ? true : (router.createUrlTree(['/operator/sign-in'], { queryParams: { return: state.url } }) as UrlTree);
};

/** Operator console shell (ui-spec section 3): the ww-operator variant with the area tag; its own navigation only. */
@Component({
  selector: 'ww-operator-shell',
  imports: [RouterOutlet, RouterLink, RouterLinkActive, Icon, ViewOptionsMenu, ToastHost, SessionWarning, SkipLink],
  // UX1 F6: operators keep view options and the icon-menu choice in this browser only (no server store)
  providers: [{ provide: Preferences, useClass: LocalPreferences }, ViewOptions],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <ww-skip-link [label]="e.app.skip" />
    <div class="ww-app ww-std ww-operator" [class.is-rail]="rail()" [class.ww-menu-open]="menuOpen()">
      <header class="ww-top">
        <button type="button" class="ww-iconbtn ww-menubtn" [attr.aria-label]="e.app.menu" [attr.aria-expanded]="small() ? menuOpen() : !rail()" aria-controls="ww-side"
          (click)="toggleMenu()"><ww-icon name="menu" /></button>
        <a class="ww-brandname" routerLink="/operator/tenants">{{ e.app.name }}</a>
        <span class="ww-area-tag">{{ s.area }}</span>
        <span class="ww-spacer"></span>
        <ww-view-options />
        <span class="ww-user"><span class="ww-uname">{{ who() }}</span></span>
        <button type="button" class="ww-iconbtn" [attr.aria-label]="s.signOut" (click)="signOut()"><ww-icon name="logout" /><span class="ww-signout-txt">{{ e.app.signOut }}</span></button>
      </header>
      <aside class="ww-side" id="ww-side" [class.is-rail]="rail()">
        <nav class="ww-menunav" [attr.aria-label]="s.nav.main">
          <ul class="ww-menu">
            <li>
              <span class="ww-mi ww-mi--group ww-mi--static"><span class="ww-tile ww-tile--t6"><ww-icon name="shield" /></span><span class="ww-mi-lbl" [attr.role]="rail() ? 'tooltip' : null">{{ u.menu.groups['console'] }}</span></span>
              <ul class="ww-menu-sub">
                @for (item of items; track item.link) {
                  <li class="ww-menu-row"><a class="ww-mi ww-mi--sub" [routerLink]="item.link" routerLinkActive="is-active" #rla="routerLinkActive" [attr.aria-current]="rla.isActive ? 'page' : null"
                    [attr.aria-label]="rail() ? item.label : null" (click)="menuOpen.set(false)"><ww-icon [name]="item.icon" /><span class="ww-mi-lbl" [attr.role]="rail() ? 'tooltip' : null">{{ item.label }}</span></a></li>
                }
              </ul>
            </li>
          </ul>
          <p class="ww-nav-label ww-menu-note">{{ s.navNote }}</p>
        </nav>
      </aside>
      <main class="ww-main" id="main" tabindex="-1">
        <ww-session-warning [source]="bandSource" />
        <router-outlet />
      </main>
      <ww-toast-host />
    </div>
  `,
})
export class OperatorShell {
  readonly e = en;
  readonly s = op;
  readonly u = shl;
  private readonly dirty = inject(DirtyTracker);
  readonly session = inject(OperatorSession);
  private readonly prefs = inject(Preferences) as unknown as LocalPreferences;
  private readonly view = inject(ViewOptions);
  readonly menuOpen = signal(false);
  readonly small = signal(false);
  readonly rail = computed(() => !this.small() && this.prefs.get<boolean>('menu.narrow', false));
  /** The operator session for the shared session band (rule 9.5; operator idle warning 120 s as in Run 1). */
  readonly bandSource: SessionSource = {
    expiresAt: this.session.expiresAt, warningSeconds: () => 120,
    keepAlive: () => this.session.keepAlive(), timedOut: () => this.session.timedOut(),
  };
  readonly items: { label: string; link: string; icon: IconName }[] = [
    { label: op.nav.tenants, link: '/operator/tenants', icon: 'building' },
    { label: op.nav.accounts, link: '/operator/accounts', icon: 'key' },
    { label: op.nav.templates, link: '/operator/templates', icon: 'doc' },
    { label: op.nav.operations, link: '/operator/operations', icon: 'pulse' },
    { label: op.nav.sandboxes, link: '/operator/sandboxes', icon: 'box' }, // Run 6 R4b (PLT-32)
  ];

  readonly who = computed(() => {
    const me = this.session.me();
    return me ? `${me.name} (${op.roles[me.role] ?? me.role})` : '';
  });

  constructor() {
    // A2: first load leaves focus at the top; later route changes focus the page h1
    let first = true;
    inject(Router).events.pipe(filter((ev) => ev instanceof NavigationEnd)).subscribe(() => {
      if (first) {
        first = false;
        return;
      }
      const start = document.activeElement; // focus at the route change: a later move by the person or the page wins
      setTimeout(() => focusPageHeading(0, start), 50); // after the page's own focus moves (wizard steps, page headings)
    });
    if (typeof window !== 'undefined' && typeof window.matchMedia === 'function') {
      const mq = window.matchMedia('(max-width: 760px)');
      this.small.set(mq.matches);
      mq.addEventListener?.('change', (ev) => this.small.set(ev.matches));
    }
    void this.prefs.load(this.session.me()?.id ?? 'operator').then(() => this.view.apply());
  }

  toggleMenu(): void {
    if (this.small()) this.menuOpen.set(!this.menuOpen());
    else this.prefs.set('menu.narrow', !this.rail());
  }

  /** Sign-out asks first when the page has unsaved changes (rule 9.10; review M1). */
  async signOut(): Promise<void> {
    if (!(await this.dirty.confirmLeave())) return;
    void this.session.signOut();
  }
}

/** Bare single-column shell of the operator sign-in, with the area tag (ww-operator variant). */
@Component({
  selector: 'ww-operator-bare-shell',
  imports: [RouterOutlet, SkipLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <ww-skip-link [label]="e.app.skip" />
    <div class="ww-bare ww-operator">
      <header class="ww-top"><span class="ww-brandname">{{ e.app.name }}</span> <span class="ww-area-tag">{{ s.area }}</span></header>
      <main class="ww-main" id="main" tabindex="-1"><router-outlet /></main>
    </div>
  `,
})
export class OperatorBareShell {
  readonly e = en;
  readonly s = op;
}

const STATUS_TONE: Record<string, Tone> = {
  active: 'success', provisioning: 'info', suspended: 'warning', offboarding: 'neutral', offboarded: 'neutral', deactivated: 'neutral',
  succeeded: 'success', passed: 'success', failed: 'danger', refused: 'danger', running: 'info', rolled_back: 'warning',
};

export function statusTone(status: string): Tone {
  return STATUS_TONE[status] ?? 'neutral';
}

/** Status as icon plus word on its tone (never colour alone): the shared status badge (UX1; rule 9.3). */
@Component({
  selector: 'ww-op-status',
  imports: [StatusBadge],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<ww-status-badge [label]="text()" [tone]="tone()" />`,
})
export class OperatorStatus {
  readonly status = input.required<string>();
  readonly label = input<string | null>(null);
  readonly tone = computed(() => statusTone(this.status()));
  readonly text = computed(() => this.label() ?? op.status[this.status()] ?? this.status());
}

/** Bytes as text with a unit; null is "Not measured" (never zero). */
export function bytesText(value: number | null | undefined): string {
  if (value === null || value === undefined) return op.notMeasured;
  const units = ['B', 'KB', 'MB', 'GB', 'TB'];
  let v = value;
  let i = 0;
  while (v >= 1024 && i < units.length - 1) {
    v /= 1024;
    i++;
  }
  return `${i === 0 ? v : v.toFixed(1)} ${units[i]}`;
}

export function countText(value: number | null | undefined): string {
  return value === null || value === undefined ? op.notMeasured : String(value);
}

/** Operator console times are shown in UTC with the zone named (the console has no organization zone). */
export function utc(value: string | null | undefined): string {
  if (!value) return en.rec.dash;
  const d = new Date(value);
  const pad = (n: number) => String(n).padStart(2, '0');
  return fmt(op.time, { time: `${d.getUTCFullYear()}-${pad(d.getUTCMonth() + 1)}-${pad(d.getUTCDate())} ${pad(d.getUTCHours())}:${pad(d.getUTCMinutes())}` });
}

export function ref(prefix: string, id: string | null | undefined): string {
  return id ? `${prefix}-${id.replace(/-/g, '').slice(-6).toUpperCase()}` : en.rec.dash;
}

/** Server field errors (problem+json "errors") merged into a field map, with a summary count. */
export function fieldErrors(e: unknown): Record<string, string> {
  return e instanceof ApiError ? e.fieldErrors() : {};
}
