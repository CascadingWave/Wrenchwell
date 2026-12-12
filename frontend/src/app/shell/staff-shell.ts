import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { NavigationEnd, Router, RouterLink, RouterOutlet } from '@angular/router';
import { filter } from 'rxjs';
import { Session } from '../core/session';
import { en } from '../core/i18n';
import { Api } from '../core/api';
import { applyBranding } from '../features/config/branding';
import { shl } from '../core/strings/shell';
import { BellPanel } from './bell-panel';
import { Icon } from './icons';
import { SideMenu } from './menu';
import { Preferences } from './preferences';
import { QuickFindLauncher } from './quick-find-launcher';
import { ToastHost } from './toast';
import { ViewOptions, ViewOptionsMenu } from './view-options';
import { SessionWarning } from './session-warning';
import { ConnectionBanner } from './connection-banner';
import { SkipLink, focusPageHeading } from './skip-link';
import { DirtyTracker } from './dirty';

/**
 * Staff app shell (ui-spec section 3; UX1: UI Standard v2 section 9, scr-shell-usability): top bar with the menu button
 * (full menu or 64px icon rail, a top panel below 760px), quick find (box and Ctrl K / Cmd K), the site switcher, view
 * options, the notification bell and the account; the side menu (tiles, line icons, collapsible groups, favorites and
 * recent items); the toast region. Per-person choices come from the preferences store (rule 9.12).
 */
@Component({
  selector: 'ww-staff-shell',
  imports: [RouterOutlet, RouterLink, BellPanel, Icon, SideMenu, ToastHost, ViewOptionsMenu, SessionWarning, SkipLink, ConnectionBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { '(document:keydown)': 'onKey($event)' },
  template: `
    <ww-skip-link [label]="s.app.skip" />
    <div class="ww-app ww-std" [class.is-rail]="rail()" [class.ww-menu-open]="menuOpen()">
      <header class="ww-top">
        <button type="button" class="ww-iconbtn ww-menubtn" [attr.aria-label]="s.app.menu" [attr.aria-expanded]="small() ? menuOpen() : !rail()"
          aria-controls="ww-side" [title]="rail() ? u.menu.full : u.menu.narrow" (click)="toggleMenu()"><ww-icon name="menu" /></button>
        <a class="ww-brandname" routerLink="/">{{ s.app.name }}</a>
        <button type="button" class="ww-find" aria-haspopup="dialog" [title]="u.find.boxHint" aria-keyshortcuts="Control+K Meta+K" (click)="void find.open()">
          <ww-icon name="search" /><span class="ww-find-txt">{{ u.find.box }}</span><kbd class="ww-kbd">{{ shortcut }}</kbd>
        </button>
        <span class="ww-spacer"></span>
        <!-- R6d site switcher start (PLT-11 AC4): the user's own sites only; "All my sites" only for a multi-site user -->
        <span class="ww-site-pick">
          @if (mySites().length) {
            <label for="ww-site">{{ s.app.site }}</label>
            <select id="ww-site" class="ww-select ww-site-select" (change)="pickSite($event)">
              @if (mySites().length > 1) { <option value="" [selected]="session.siteId() === ''">{{ s.app.allSites }}</option> }
              @for (st of mySites(); track st.id) { <option [value]="st.id" [selected]="st.id === session.siteId()">{{ st.name }}{{ st.shortCode ? ' (' + st.shortCode + ')' : '' }}</option> }
            </select>
          } @else { {{ me()?.organization?.name }} }
        </span>
        <!-- R6d site switcher end -->
        <ww-view-options />
        <ww-bell />
        <span class="ww-user">
          <span class="ww-uname">{{ me()?.user?.name }}</span>
          <a class="ww-iconbtn" routerLink="/account" [attr.aria-label]="s.app.account + ': ' + (me()?.user?.name ?? '')"><ww-icon name="user" /></a>
        </span>
        <button type="button" class="ww-iconbtn ww-signout" (click)="signOut()"><ww-icon name="logout" /><span class="ww-signout-txt">{{ s.app.signOut }}</span></button>
      </header>
      <aside class="ww-side" id="ww-side" [class.is-rail]="rail()">
        <ww-side-menu (navigated)="menuOpen.set(false)" />
      </aside>
      <main class="ww-main" id="main" tabindex="-1">
        @if (me()?.environment === 'sandbox') {
          <p class="ww-banner ww-banner--locked ww-env-banner" role="note"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span><span>{{ u.sandbox }}</span></p>
        }
        <ww-net />
        <ww-session-warning />
        <router-outlet />
      </main>
      <ww-toast-host />
    </div>
  `,
})
export class StaffShell implements OnInit {
  readonly s = en;
  readonly u = shl;
  readonly session = inject(Session);
  readonly find = inject(QuickFindLauncher);
  private readonly prefs = inject(Preferences);
  private readonly view = inject(ViewOptions);
  private readonly dirty = inject(DirtyTracker);
  readonly me = this.session.me;
  readonly menuOpen = signal(false);
  readonly small = signal(false);
  readonly rail = computed(() => !this.small() && this.prefs.get<boolean>('menu.narrow', false));
  readonly shortcut = typeof navigator !== 'undefined' && /Mac|iPhone|iPad/.test(navigator.platform ?? '') ? 'Cmd K' : 'Ctrl K';
  // R6d site switcher start
  readonly mySites = computed(() => this.me()?.sites ?? []);

  pickSite(e: Event): void {
    this.session.setSite((e.target as HTMLSelectElement).value);
  }
  // R6d site switcher end

  // ---- R3 config: the organization's top-bar colour (light mode; dark mode uses the 1b brand fill, UX1 F18) ----
  private readonly r3Branding = applyBranding(inject(Api));

  constructor() {
    // A2: the first load leaves focus at the top (the first Tab reaches the skip link); later route changes focus the page h1
    let first = true;
    inject(Router).events.pipe(filter((e) => e instanceof NavigationEnd)).subscribe(() => {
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
      mq.addEventListener?.('change', (e) => this.small.set(e.matches));
    }
  }

  ngOnInit(): void {
    void this.prefs.load().then(() => this.view.apply());
  }

  toggleMenu(): void {
    if (this.small()) this.menuOpen.set(!this.menuOpen());
    else this.prefs.set('menu.narrow', !this.rail());
  }

  /** Ctrl K / Cmd K opens quick find from anywhere in the staff app (rule 9.2). */
  onKey(e: KeyboardEvent): void {
    if ((e.ctrlKey || e.metaKey) && !e.altKey && (e.key === 'k' || e.key === 'K')) {
      e.preventDefault();
      void this.find.open();
    }
  }

  /** Sign-out asks first when the page has unsaved changes (rule 9.10). */
  async signOut(): Promise<void> {
    if (!(await this.dirty.confirmLeave())) return;
    this.prefs.clear();
    void this.session.signOut();
  }
}

/** Bare single-column shell for public flows (sign-in, invitation, MFA enrolment). */
@Component({
  selector: 'ww-bare-shell',
  imports: [RouterOutlet, SkipLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <ww-skip-link [label]="s.app.skip" />
    <div class="ww-bare">
      <header class="ww-top"><span class="ww-brandname">{{ s.app.name }}</span></header>
      <main class="ww-main" id="main" tabindex="-1"><router-outlet /></main>
    </div>
  `,
})
export class BareShell {
  readonly s = en;
}
