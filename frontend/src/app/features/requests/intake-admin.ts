import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { DomSanitizer, SafeUrl } from '@angular/platform-browser';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { rq } from '../../core/strings/requests';
import { DirtyTracker } from '../../shell/dirty';
import { Saved } from '../../shell/feedback';
import { StateBanner } from '../../shell/ui';
import { esc, printHtml, svgDataUri } from '../labels/models';
import { WRQ_INTAKE_ADMIN_FORM, WRQ_INTAKE_CREATE_FORM, WRQ_INTAKE_EXTEND_FORM, WRQ_INTAKE_ROTATE_FORM } from './form-keys';
import { IntakeLinkIssued, IntakeLinkView, IssuedLink, RequestLookups, messageOf, missingOf, orNull, shortDateTime } from './models';

const BASE = '/admin/requests/intake-links';

interface Person {
  id: string;
  name: string;
}

interface SettingsDraft {
  notice: string;
  showSiteName: boolean;
  hold: boolean;
  designated: string[];
  fallback: string;
}

/** The print page of a link's QR code: the code and the link text, nothing else (no organization name). */
export function qrPrintHtml(label: string, url: string, svg: string): string {
  return `<!doctype html><html lang="en"><head><meta charset="utf-8"><title>${esc(label)}</title><style>`
    + `body{font-family:sans-serif;text-align:center;margin:24px}img{width:70mm;height:70mm}p{font-size:14px;word-break:break-all}</style></head>`
    + `<body><h1>Report a problem</h1><img alt="QR code" src="${svgDataUri(svg)}"><p>${esc(url)}</p></body></html>`;
}

/**
 * scr-wrq-intake-admin (/settings/requests/intake; WRQ-02, WRQ-12, MOB-03 AC1/AC3; intake link L1-L5): the organization's
 * public links. Create (off until enabled; the full link and its QR exist only in the create answer and the one QR read
 * right after, so they stay on this page until it is left), Enable (refused with the list of what is missing:
 * reviewers, emergency notice, mail test), Switch off, Rotate (confirm, optional grace days and reason; the old link stops
 * at once), Change expiry, and the settings: emergency notice, show site name, hold unknown contacts, designated reviewers
 * and the fallback reviewer. Needs requests.administer (the API asks for it on every call, reads included).
 */
@Component({
  selector: 'ww-intake-admin',
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: `
    .ww-intake-url { overflow-wrap: anywhere; }
    .ww-intake-qr img { width: 200px; height: 200px; }
  `,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ s.crumbSettings }}</li><li><a routerLink="/requests/mine">{{ s.crumbRequests }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      @if (canAdmin && !createOpen()) { <div class="ww-actions"><button type="button" class="ww-btn ww-btn--primary" (click)="openCreate()">{{ s.create }}</button></div> }</div>
    @if (!canAdmin) { <p class="ww-hint">{{ s.deniedAction }}</p> }
    @if (error(); as e) {
      <ww-state [error]="e" [what]="s.what" (retry)="load()" />
    } @else if (loading()) {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ c.loading }}</div></div>
    } @else {
      @if (failure(); as f) {
        <div class="ww-banner ww-banner--error" role="alert" id="fail-h" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ f.title }}</h2><p>{{ f.body }}</p></div></div>
      }

      @if (createOpen()) {
        @let ce = createErrors();
        <form class="ww-form ww-card" [attr.data-ww-form]="createKey" [attr.aria-label]="s.createTitle" novalidate (submit)="$event.preventDefault(); create()">
          <h2 id="create-h" tabindex="-1">{{ s.createTitle }}</h2>
          <div class="ww-field" [class.is-invalid]="ce['label']"><label for="il-label">{{ s.label }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="il-label" name="label" type="text" maxlength="100" [value]="newLabel()" (input)="newLabel.set($any($event.target).value)"
              [attr.aria-invalid]="ce['label'] ? 'true' : null" [attr.aria-describedby]="ce['label'] ? 'il-label-h il-label-e' : 'il-label-h'" />
            <span class="ww-hint" id="il-label-h">{{ s.labelHint }}</span>
            @if (ce['label']) { <span class="ww-error" id="il-label-e">{{ ce['label'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="ce['site']"><label for="il-site">{{ s.site }} <span class="ww-req">{{ c.req }}</span></label>
            <select class="ww-select" id="il-site" name="siteId" (change)="newSite.set($any($event.target).value); newScope.set('')"
              [attr.aria-invalid]="ce['site'] ? 'true' : null" [attr.aria-describedby]="ce['site'] ? 'il-site-h il-site-e' : 'il-site-h'">
              <option value="" [selected]="!newSite()">{{ s.chooseSite }}</option>
              @for (st of sites(); track st.id) { <option [value]="st.id" [selected]="st.id === newSite()">{{ st.name }}</option> }
            </select>
            @if (ce['site']) { <span class="ww-error" id="il-site-e">{{ ce['site'] }}</span> }</div>
          <div class="ww-field"><label for="il-scope">{{ s.scope }} <span class="ww-req">{{ c.opt }}</span></label>
            <select class="ww-select" id="il-scope" name="scopeLocationId" (change)="newScope.set($any($event.target).value)" aria-describedby="il-scope-h">
              <option value="" [selected]="!newScope()">{{ s.chooseScope }}</option>
              @for (l of scopeOptions(); track l.id) { <option [value]="l.id" [selected]="l.id === newScope()">{{ l.label }}</option> }
            </select>
            <span class="ww-hint" id="il-scope-h">{{ s.scopeHint }}</span></div>
          <div class="ww-field"><label for="il-exp">{{ s.expires }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" id="il-exp" name="expiresAt" type="date" [value]="newExpires()" (input)="newExpires.set($any($event.target).value)" (change)="newExpires.set($any($event.target).value)" aria-describedby="il-exp-h" />
            <span class="ww-hint" id="il-exp-h">{{ s.expiresHint }}</span></div>
          <div class="ww-formfoot">
            <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.createSubmit }}</button>
            <button type="button" class="ww-btn" (click)="closeCreate()">{{ c.cancel }}</button>
          </div>
        </form>
      }

      @if (!links().length) {
        <div class="ww-empty"><p>{{ s.none }}</p></div>
      } @else {
        <div class="ww-tablewrap ww-tablewrap--scroll">
          <table class="ww-table">
            <caption class="ww-sr">{{ s.caption }}</caption>
            <thead><tr><th scope="col">{{ s.colLabel }}</th><th scope="col">{{ s.colSite }}</th><th scope="col">{{ s.colStatus }}</th><th scope="col">{{ s.colExpires }}</th></tr></thead>
            <tbody>
              @for (l of links(); track l.id) {
                <tr [attr.aria-current]="l.id === selected()?.id ? 'true' : null">
                  <td><button type="button" class="ww-btn ww-btn--text" (click)="select(l)">{{ l.label }}</button></td>
                  <td>{{ l.siteName }}</td>
                  <td><span class="ww-chip" [class.ww-chip--success]="l.status === 'enabled'">{{ statusText(l.status) }}</span></td>
                  <td>{{ l.expiresAt ? when(l.expiresAt) : c.dash }}</td>
                </tr>
              }
            </tbody>
          </table>
        </div>
      }

      @if (!createOpen() && selected(); as l) {
        @let se = settingsErrors();
        <section class="ww-card" aria-labelledby="link-h">
          <h2 id="link-h" tabindex="-1">{{ title(l) }}</h2>
          <p><span class="ww-chip" [class.ww-chip--success]="l.status === 'enabled'">{{ statusText(l.status) }}</span></p>
          <p class="ww-hint">{{ l.status === 'enabled' ? s.enabled : l.status === 'retired' ? s.retiredNote : s.disabled }}
            @if (l.graceUntil) { {{ graceText(l) }} }</p>
          @if (notReady().length) {
            <div class="ww-banner ww-banner--hold" role="alert" id="notready-h" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#9650;</span>
              <div><h3>{{ s.notReadyTitle }}</h3><p>{{ s.notReadyBody }}</p>
                <ul>@for (m of notReady(); track m) { <li>{{ missingText(m) }}</li> }</ul></div></div>
          }
          @if (l.status === 'disabled' || l.status === 'enabled') {
            <div class="ww-actions">
              @if (l.status === 'enabled') {
                <button type="button" class="ww-btn" [disabled]="!canAdmin || busy()" (click)="act('disable')">{{ s.disable }}</button>
              } @else {
                <button type="button" class="ww-btn ww-btn--primary" [disabled]="!canAdmin || busy()" aria-describedby="il-enable-h" (click)="act('enable')">{{ s.enable }}</button>
              }
              <button type="button" class="ww-btn" [disabled]="!canAdmin || busy()" (click)="openRotate()">{{ s.rotate }}</button>
            </div>
            @if (l.status !== 'enabled') { <p class="ww-hint" id="il-enable-h">{{ s.enableHint }}</p> }
          }

          <h3>{{ s.linkText }}</h3>
          @if (issued()[l.id]; as i) {
            <p class="ww-intake-url"><code>{{ i.url }}</code></p>
            <p class="ww-hint">{{ s.linkOnce }}</p>
            <div class="ww-actions"><button type="button" class="ww-btn" (click)="copy(i.url)">{{ s.copy }}</button>
              @if (i.qrSvg) { <button type="button" class="ww-btn" (click)="print(l, i)">{{ s.print }}</button> }</div>
            @if (copied()) { <p class="ww-hint" role="status">{{ s.copied }}</p> }
            @if (qrImage(); as img) {
              <div class="ww-field ww-intake-qr"><span class="ww-label">{{ s.qr }}</span><img [src]="img" [alt]="s.qrAlt" /><span class="ww-hint">{{ s.qrNote }}</span></div>
            }
          } @else {
            <p class="ww-hint">{{ s.linkHidden }}</p>
          }

          @if (rotateOpen()) {
            <form class="ww-form ww-card" role="dialog" aria-modal="false" aria-labelledby="rot-h" [attr.data-ww-form]="rotateKey" novalidate (submit)="$event.preventDefault(); rotate()">
              <h3 id="rot-h" tabindex="-1">{{ s.rotateTitle }}</h3>
              <p>{{ s.rotateBody }}</p>
              <div class="ww-field"><label for="il-grace">{{ s.grace }} <span class="ww-req">{{ c.opt }}</span></label>
                <input class="ww-input" id="il-grace" name="graceDays" type="number" min="0" inputmode="numeric" [value]="graceDays()" (input)="graceDays.set($any($event.target).value)" aria-describedby="il-grace-h" />
                <span class="ww-hint" id="il-grace-h">{{ s.graceHint }}</span></div>
              <div class="ww-field"><label for="il-reason">{{ s.reason }}</label>
                <input class="ww-input" id="il-reason" name="reason" type="text" maxlength="500" [value]="rotateReason()" (input)="rotateReason.set($any($event.target).value)" aria-describedby="il-reason-h" />
                <span class="ww-hint" id="il-reason-h">{{ s.reasonHint }}</span></div>
              <div class="ww-formfoot">
                <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.rotateConfirm }}</button>
                <button type="button" class="ww-btn" (click)="closeRotate()">{{ c.cancel }}</button>
              </div>
            </form>
          }

          <form class="ww-form" [attr.data-ww-form]="settingsKey" [attr.aria-label]="s.formLabel" novalidate (submit)="$event.preventDefault(); saveSettings()">
            <div class="ww-field" [class.is-invalid]="se['notice']"><label for="il-notice">{{ s.notice }} <span class="ww-req">{{ c.req }}</span></label>
              <textarea class="ww-textarea" id="il-notice" name="emergencyNotice" rows="3" maxlength="1000" [value]="draft().notice" [disabled]="!canAdmin"
                (input)="setDraft('notice', $any($event.target).value)" [attr.aria-invalid]="se['notice'] ? 'true' : null"
                [attr.aria-describedby]="se['notice'] ? 'il-notice-h il-notice-e' : 'il-notice-h'"></textarea>
              <span class="ww-hint" id="il-notice-h">{{ s.noticeHint }}</span>
              @if (se['notice']) { <span class="ww-error" id="il-notice-e">{{ se['notice'] }}</span> }</div>
            <div class="ww-field"><div class="ww-check"><input type="checkbox" id="il-showsite" name="showSiteName" aria-describedby="il-showsite-h" [checked]="draft().showSiteName" [disabled]="!canAdmin"
              (change)="setDraft('showSiteName', $any($event.target).checked)" /><label for="il-showsite">{{ s.showSite }}</label></div>
              <span class="ww-hint" id="il-showsite-h">{{ s.showSiteHint }}</span></div>
            <div class="ww-field"><div class="ww-check"><input type="checkbox" id="il-hold" name="holdUnknownContacts" aria-describedby="il-hold-h" [checked]="draft().hold" [disabled]="!canAdmin"
              (change)="setDraft('hold', $any($event.target).checked)" /><label for="il-hold">{{ s.hold }}</label></div>
              <span class="ww-hint" id="il-hold-h">{{ s.holdHint }}</span></div>
            <h3>{{ s.reviewersTitle }}</h3>
            <fieldset class="ww-field" [class.is-invalid]="se['designated']" aria-describedby="il-des-h"><legend>{{ s.designated }} <span class="ww-req">{{ c.req }}</span></legend>
              <span class="ww-hint" id="il-des-h">{{ s.designatedHint }}</span>
              @for (u of people(); track u.id) {
                <div class="ww-check"><input type="checkbox" [id]="'il-des-' + u.id" [name]="'designated-' + u.id" [checked]="draft().designated.includes(u.id)" [disabled]="!canAdmin"
                  (change)="toggleDesignated(u.id, $any($event.target).checked)" /><label [for]="'il-des-' + u.id">{{ u.name }}</label></div>
              } @empty { <p class="ww-hint">{{ s.noPeople }}</p> }
              @if (se['designated']) { <span class="ww-error">{{ se['designated'] }}</span> }</fieldset>
            <div class="ww-field" [class.is-invalid]="se['fallback']"><label for="il-fb">{{ s.fallback }} <span class="ww-req">{{ c.req }}</span></label>
              <select class="ww-select" id="il-fb" name="fallback" [disabled]="!canAdmin" (change)="setDraft('fallback', $any($event.target).value)"
                [attr.aria-describedby]="se['fallback'] ? 'il-fb-h il-fb-e' : 'il-fb-h'" [attr.aria-invalid]="se['fallback'] ? 'true' : null">
                <option value="" [selected]="!draft().fallback">{{ s.chooseFallback }}</option>
                @for (u of people(); track u.id) { <option [value]="u.id" [selected]="u.id === draft().fallback">{{ u.name }}</option> }
              </select>
              <span class="ww-hint" id="il-fb-h">{{ s.fallbackHint }}</span>
              @if (se['fallback']) { <span class="ww-error" id="il-fb-e">{{ se['fallback'] }}</span> }</div>
            <div class="ww-formfoot">
              <button type="submit" class="ww-btn ww-btn--primary" [disabled]="!canAdmin || busy()">{{ s.saveSettings }}</button>
              <button type="button" class="ww-btn" [disabled]="busy()" (click)="resetSettings()">{{ c.cancel }}</button>
            </div>
          </form>

          @if (l.status === 'disabled' || l.status === 'enabled') {
            <form class="ww-form ww-inline-form" [attr.data-ww-form]="extendKey" [attr.aria-label]="s.extend" novalidate (submit)="$event.preventDefault(); extend()">
              <div class="ww-field"><label for="il-extend">{{ s.expires }} <span class="ww-req">{{ c.opt }}</span></label>
                <input class="ww-input" id="il-extend" name="expiresAt" type="date" [value]="extendDate()" [disabled]="!canAdmin"
                  (input)="extendDate.set($any($event.target).value)" (change)="extendDate.set($any($event.target).value)" aria-describedby="il-extend-h" />
                <span class="ww-hint" id="il-extend-h">{{ s.expiresHint }}</span></div>
              <button type="submit" class="ww-btn" [disabled]="!canAdmin || busy() || !extendDate()">{{ s.extendSubmit }}</button>
            </form>
          }
        </section>
      }
    }
  `,
})
export class IntakeAdminPage implements OnInit {
  readonly s = rq.intake;
  readonly c = rq.common;
  readonly settingsKey = WRQ_INTAKE_ADMIN_FORM;
  readonly createKey = WRQ_INTAKE_CREATE_FORM;
  readonly rotateKey = WRQ_INTAKE_ROTATE_FORM;
  readonly extendKey = WRQ_INTAKE_EXTEND_FORM;
  private readonly api = inject(Api);
  private readonly http = inject(HttpClient);
  private readonly sanitizer = inject(DomSanitizer);
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  private readonly saved = inject(Saved);
  readonly canAdmin = this.session.can('requests.administer');

  readonly loading = signal(true);
  readonly error = signal<ApiError | null>(null);
  readonly failure = signal<{ title: string; body: string } | null>(null);
  readonly busy = signal(false);
  readonly links = signal<IntakeLinkView[]>([]);
  readonly users = signal<Person[]>([]);
  readonly selected = signal<IntakeLinkView | null>(null);
  /** Plain links (and their QR) of this page visit only: never stored, gone when the page is left. */
  readonly issued = signal<Record<string, IssuedLink>>({});
  readonly notReady = signal<string[]>([]);
  readonly copied = signal(false);
  readonly sites = computed(() => (this.session.me()?.sites ?? []).map((st) => ({ id: st.id, name: st.name })));

  readonly createOpen = signal(false);
  readonly newLabel = signal('');
  readonly newSite = signal('');
  readonly newExpires = signal('');
  /** The place the form offers (with the places inside it); '' = the whole site. */
  readonly newScope = signal('');
  /** Locations of the caller's sites (GET /requests/lookups) for the scope picker. */
  readonly locations = signal<{ id: string; siteId: string; label: string }[]>([]);
  readonly scopeOptions = computed(() => this.locations().filter((l) => l.siteId === this.newSite() && l.id !== this.newSite()));
  readonly createErrors = signal<Record<string, string>>({});

  readonly draft = signal<SettingsDraft>({ notice: '', showSiteName: false, hold: true, designated: [], fallback: '' });
  readonly settingsErrors = signal<Record<string, string>>({});
  readonly rotateOpen = signal(false);
  readonly graceDays = signal('0');
  readonly rotateReason = signal('');
  readonly extendDate = signal('');

  /** The people offered as reviewers: the organization's active users plus anyone already named on the link. */
  readonly people = computed<Person[]>(() => {
    const out = new Map<string, Person>();
    for (const u of this.users()) out.set(u.id, u);
    for (const r of this.selected()?.reviewers ?? []) if (!out.has(r.userId)) out.set(r.userId, { id: r.userId, name: r.name });
    return [...out.values()].sort((a, b) => a.name.localeCompare(b.name));
  });
  readonly qrImage = computed<SafeUrl | null>(() => {
    const l = this.selected();
    const svg = l ? this.issued()[l.id]?.qrSvg : null;
    return svg ? this.sanitizer.bypassSecurityTrustUrl(svgDataUri(svg)) : null;
  });

  statusText = (status: string) => this.s.status[status] ?? status;
  title = (l: IntakeLinkView) => fmt(this.s.detailTitle, { label: l.label });
  when = (iso: string) => shortDateTime(iso).slice(0, 10);
  graceText = (l: IntakeLinkView) => fmt(this.s.graceUntil, { date: shortDateTime(l.graceUntil) });
  missingText = (m: string) => this.s.missing[m] ?? m;

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.loading.set(true);
    this.error.set(null);
    try {
      const [links, users, lookups] = await Promise.all([
        this.api.get<IntakeLinkView[] | { items: IntakeLinkView[] }>(BASE),
        this.session.can('users.view')
          ? this.api.get<{ items: { id: string; fullName: string; status?: string }[] }>('/users', { pageSize: 100 }).catch(() => ({ items: [] }))
          : Promise.resolve({ items: [] }),
        // the scope picker's places; without requests.create the link covers the whole site
        this.session.can('requests.create')
          ? this.api.get<RequestLookups>('/requests/lookups').catch(() => ({ sites: [], locations: [] }) as RequestLookups)
          : Promise.resolve({ sites: [], locations: [] } as RequestLookups),
      ]);
      this.locations.set(lookups.locations);
      this.links.set(Array.isArray(links) ? links : (links.items ?? []));
      this.users.set(users.items.filter((u) => !u.status || u.status === 'active').map((u) => ({ id: u.id, name: u.fullName })));
      const sel = this.selected();
      if (sel) this.show(this.links().find((l) => l.id === sel.id) ?? null);
    } catch (x) {
      this.error.set(x as ApiError);
    } finally {
      this.loading.set(false);
    }
  }

  // ---------------------------------------------------------------- selection

  async select(l: IntakeLinkView): Promise<void> {
    if (this.selected()?.id === l.id) return;
    if (!(await this.dirty.confirmLeave())) return;
    this.show(l);
    setTimeout(() => document.getElementById('link-h')?.focus());
  }

  /** Shows one link: its settings become the form's values; the not-ready list and dialogs of another link go. */
  private show(l: IntakeLinkView | null): void {
    const changedLink = this.selected()?.id !== l?.id;
    this.selected.set(l);
    if (changedLink) {
      this.notReady.set([]);
      this.rotateOpen.set(false);
      this.copied.set(false);
    }
    this.settingsErrors.set({});
    this.extendDate.set(l?.expiresAt ? l.expiresAt.slice(0, 10) : '');
    this.draft.set({
      notice: l?.emergencyNotice ?? '',
      showSiteName: l?.showSiteName ?? false,
      hold: l?.holdUnknownContacts ?? true,
      designated: (l?.reviewers ?? []).filter((r) => r.kind === 'designated').map((r) => r.userId),
      fallback: (l?.reviewers ?? []).find((r) => r.kind === 'fallback')?.userId ?? '',
    });
  }

  /** The fresh view of one link, put into the list and shown. */
  private async refresh(id: string): Promise<IntakeLinkView> {
    const raw = await this.api.get<IntakeLinkView | { link: IntakeLinkView }>(`${BASE}/${id}`);
    const v = 'link' in raw && raw.link ? raw.link : (raw as IntakeLinkView);
    this.links.update((list) => (list.some((x) => x.id === v.id) ? list.map((x) => (x.id === v.id ? v : x)) : [v, ...list]));
    this.show(v);
    return v;
  }

  // ---------------------------------------------------------------- create

  openCreate(): void {
    this.createOpen.set(true);
    this.createErrors.set({});
    this.newLabel.set('');
    this.newExpires.set('');
    this.newScope.set('');
    if (!this.newSite() && this.sites().length) this.newSite.set(this.sites()[0].id);
    setTimeout(() => document.getElementById('il-label')?.focus());
  }

  closeCreate(): void {
    this.dirty.clear(this.createKey);
    this.createOpen.set(false);
  }

  async create(): Promise<void> {
    if (this.busy()) return;
    const e: Record<string, string> = {};
    if (!this.newLabel().trim()) e['label'] = this.s.labelRequired;
    if (!this.newSite()) e['site'] = this.s.siteRequired;
    this.createErrors.set(e);
    if (Object.keys(e).length) return;
    this.busy.set(true);
    this.failure.set(null);
    try {
      const site = this.newSite();
      const issued = await this.api.post<IntakeLinkIssued>(BASE, {
        siteId: site, label: this.newLabel().trim(), scopeLocationId: this.newScope() || site, emergencyNotice: null, showSiteName: false, holdUnknownContacts: true,
        expiresAt: this.newExpires() ? new Date(this.newExpires() + 'T23:59:59').toISOString() : null,
      });
      await this.keepIssued(issued);
      this.dirty.clear(this.createKey);
      this.createOpen.set(false);
      this.saved.saved(fmt(this.s.createDone, { label: issued.link.label }));
      setTimeout(() => document.getElementById('link-h')?.focus());
    } catch (x) {
      this.fail(x);
    } finally {
      this.busy.set(false);
    }
  }

  /** Keeps the plain link of a create or rotate answer for this visit and reads its QR once (the server serves it once). */
  private async keepIssued(issued: IntakeLinkIssued): Promise<void> {
    let svg: string | null = null;
    try {
      svg = await firstValueFrom(this.http.get(`/api/v1${BASE}/${issued.link.id}/qr`, { responseType: 'text' }));
    } catch {
      svg = null; // the link still works; the QR can be printed after a rotation
    }
    this.issued.update((m) => ({ ...m, [issued.link.id]: { url: issued.url, qrSvg: svg } }));
    this.links.update((list) => [issued.link, ...list.filter((x) => x.id !== issued.link.id)]);
    this.show(issued.link);
  }

  // ---------------------------------------------------------------- settings

  setDraft<K extends keyof SettingsDraft>(key: K, value: SettingsDraft[K]): void {
    this.draft.update((d) => ({ ...d, [key]: value }));
  }

  toggleDesignated(id: string, on: boolean): void {
    this.draft.update((d) => ({ ...d, designated: on ? [...new Set([...d.designated, id])] : d.designated.filter((x) => x !== id) }));
  }

  resetSettings(): void {
    this.dirty.clear(this.settingsKey);
    this.show(this.selected());
  }

  /** Saves the link's settings, then its reviewers (each with the row version the previous answer gave). */
  async saveSettings(): Promise<void> {
    const l = this.selected();
    if (!l || this.busy() || !this.canAdmin) return;
    const d = this.draft();
    this.busy.set(true);
    this.failure.set(null);
    this.settingsErrors.set({});
    try {
      await this.api.put(`${BASE}/${l.id}`, {
        siteId: l.siteId, label: l.label, scopeLocationId: l.scopeLocationId, emergencyNotice: orNull(d.notice), showSiteName: d.showSiteName,
        holdUnknownContacts: d.hold, expiresAt: l.expiresAt, rowVersion: l.rowVersion,
        // keep the link's own limits (PUT carries the whole body; empty = the organization setting)
        ratePerIpHour: l.ratePerIpHour ?? null, ratePerLinkHour: l.ratePerLinkHour ?? null, ratePerContactDay: l.ratePerContactDay ?? null,
        safetyBypassPerLinkHour: l.safetyBypassPerLinkHour ?? null, safetyBypassPerContactDay: l.safetyBypassPerContactDay ?? null,
      });
      const mid = await this.refreshQuiet(l.id);
      const was = { designated: mid.reviewers.filter((r) => r.kind === 'designated').map((r) => r.userId).sort(), fallback: mid.reviewers.find((r) => r.kind === 'fallback')?.userId ?? '' };
      if (was.fallback !== d.fallback || was.designated.join() !== [...d.designated].sort().join()) {
        await this.api.put(`${BASE}/${l.id}/reviewers`, { designated: d.designated, fallback: d.fallback ? [d.fallback] : [], rowVersion: mid.rowVersion });
      }
      await this.refresh(l.id);
      this.notReady.set([]);
      this.dirty.clear(this.settingsKey);
      this.saved.saved(fmt(this.s.settingsSaved, { label: l.label }));
    } catch (x) {
      this.fail(x, true);
      await this.refreshQuiet(l.id).catch(() => undefined);
    } finally {
      this.busy.set(false);
    }
  }

  /** The current view without replacing the form's values (used between the two saves). */
  private async refreshQuiet(id: string): Promise<IntakeLinkView> {
    const raw = await this.api.get<IntakeLinkView | { link: IntakeLinkView }>(`${BASE}/${id}`);
    const v = 'link' in raw && raw.link ? raw.link : (raw as IntakeLinkView);
    this.links.update((list) => list.map((x) => (x.id === v.id ? v : x)));
    this.selected.set(v);
    return v;
  }

  // ---------------------------------------------------------------- enable, disable, rotate, extend

  async act(action: 'enable' | 'disable'): Promise<void> {
    const l = this.selected();
    if (!l || this.busy() || !this.canAdmin) return;
    this.busy.set(true);
    this.failure.set(null);
    try {
      await this.api.post(`${BASE}/${l.id}/${action}`, { rowVersion: l.rowVersion });
      this.notReady.set([]);
      const v = await this.refreshKeepingDraft(l.id);
      this.saved.saved(fmt(action === 'enable' ? this.s.nowEnabled : this.s.nowDisabled, { label: v.label }));
    } catch (x) {
      const missing = missingOf(x);
      if (missing.length) {
        this.notReady.set(missing);
        setTimeout(() => document.getElementById('notready-h')?.focus());
      } else {
        this.fail(x);
      }
    } finally {
      this.busy.set(false);
    }
  }

  /** A fresh view after an action; unsaved settings typed meanwhile stay in the form. */
  private async refreshKeepingDraft(id: string): Promise<IntakeLinkView> {
    const keep = this.dirty.isDirty(this.settingsKey) ? this.draft() : null;
    const v = await this.refresh(id);
    if (keep) this.draft.set(keep);
    return v;
  }

  openRotate(): void {
    this.rotateOpen.set(true);
    this.graceDays.set('0');
    this.rotateReason.set('');
    setTimeout(() => document.getElementById('rot-h')?.focus());
  }

  closeRotate(): void {
    this.dirty.clear(this.rotateKey);
    this.rotateOpen.set(false);
  }

  async rotate(): Promise<void> {
    const l = this.selected();
    if (!l || this.busy() || !this.canAdmin) return;
    const grace = Math.max(0, Math.floor(Number(this.graceDays()) || 0));
    this.busy.set(true);
    this.failure.set(null);
    try {
      const issued = await this.api.post<IntakeLinkIssued>(`${BASE}/${l.id}/rotate`, { rowVersion: l.rowVersion, graceDays: grace || null, reason: orNull(this.rotateReason()) });
      this.dirty.clear(this.rotateKey);
      this.rotateOpen.set(false);
      await this.keepIssued(issued);
      // the old link's new state (retired, or in its grace period)
      const old = await this.api.get<IntakeLinkView>(`${BASE}/${l.id}`).catch(() => null);
      if (old) this.links.update((list) => list.map((x) => (x.id === old.id ? old : x)));
      this.saved.saved(fmt(this.s.rotated, { label: issued.link.label }));
      setTimeout(() => document.getElementById('link-h')?.focus());
    } catch (x) {
      this.fail(x);
    } finally {
      this.busy.set(false);
    }
  }

  async extend(): Promise<void> {
    const l = this.selected();
    if (!l || this.busy() || !this.canAdmin || !this.extendDate()) return;
    this.busy.set(true);
    this.failure.set(null);
    try {
      await this.api.post(`${BASE}/${l.id}/extend`, { rowVersion: l.rowVersion, expiresAt: new Date(this.extendDate() + 'T23:59:59').toISOString() });
      this.dirty.clear(this.extendKey);
      const v = await this.refreshKeepingDraft(l.id);
      this.saved.saved(fmt(this.s.extended, { label: v.label }));
    } catch (x) {
      this.fail(x);
    } finally {
      this.busy.set(false);
    }
  }

  // ---------------------------------------------------------------- link copy and print

  async copy(url: string): Promise<void> {
    try {
      await navigator.clipboard.writeText(url);
      this.copied.set(true);
    } catch {
      this.copied.set(false); // the link stays on screen to copy by hand
    }
  }

  print(l: IntakeLinkView, i: IssuedLink): void {
    if (i.qrSvg) printHtml(qrPrintHtml(l.label, i.url, i.qrSvg));
  }

  // ---------------------------------------------------------------- failures

  private fail(x: unknown, settings = false): void {
    if (!(x instanceof ApiError)) throw x;
    const fields = x.fieldErrors();
    if (settings && Object.keys(fields).length) {
      const e: Record<string, string> = {};
      for (const [k, msg] of Object.entries(fields)) {
        const key = k.toLowerCase();
        if (key.includes('notice')) e['notice'] = msg;
        else if (key.includes('designated')) e['designated'] = msg;
        else if (key.includes('fallback')) e['fallback'] = msg;
      }
      if (Object.keys(e).length) {
        this.settingsErrors.set(e);
        return;
      }
    }
    this.failure.set({ title: this.s.title, body: messageOf(x) || rq.pub.notSentBody });
    setTimeout(() => document.getElementById('fail-h')?.focus());
  }
}
