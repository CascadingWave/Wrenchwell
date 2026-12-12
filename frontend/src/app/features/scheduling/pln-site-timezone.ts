import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { whenIn } from '../records/common';
import { WoDialog } from '../work-orders/dialog';
import { PLN_SITE_TIMEZONE_FORM } from './form-keys';
import { SiteOption, SiteTimeZoneHistoryItem, SiteTimeZonePreview, SiteTimeZoneView, errorsOf, sitesOf } from './models';
import { pln } from './strings';

const FIELDS: Record<string, string> = { timeZone: 'tz-new', effectiveDate: 'tz-eff', effectiveFrom: 'tz-eff', reason: 'tz-reason' };

/**
 * scr-pln-site-timezone (/sites/:siteId/time-zone and /scheduling/time-zone; PLN-09, Developer ruling R1c-4, fork K30): the site's
 * current zone with an "Unconfirmed" chip, the "Time zone history" table (Changed / From / To / Reason / By) and the form "Change time
 * zone" (Site, New time zone, Effective from - the site's today from the server - and Reason). Change time zone first asks the server
 * for a preview and confirms with the open-clock count (PLN-09-AC4); only then one PUT { timeZone, reason, effectiveDate, rowVersion }.
 * A 422 shows at its field (AC5, K30). Without scheduling.administer the change is disabled with the reason (AC6).
 */
@Component({
  selector: 'ww-pln-site-timezone',
  imports: [RouterLink, StateBanner, WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ s.crumbAdmin }}</li><li><a routerLink="/admin/sites">{{ s.crumbSites }}</a></li>
      @if (view(); as v) { <li><a [routerLink]="['/admin/sites', v.siteId]">{{ v.siteName }}</a></li> }<li aria-current="page">{{ s.crumb }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    @if (loadError(); as e) {
      @if (e.kind === 'denied') {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ s.deniedTitle }}</h2><p>{{ s.deniedBody }}</p></div></div>
      } @else { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    } @else if (view(); as v) {
      <div class="ww-card"><h2>{{ v.siteName }}</h2>
        <dl class="ww-kv"><dt>{{ s.current }}</dt><dd>{{ v.timeZone }}@if (!v.confirmed) { <span class="ww-chip ww-chip--warning">{{ s.unconfirmed }}</span> }</dd>
          @if (v.siteToday) { <dt>{{ s.today }}</dt><dd>{{ v.siteToday }} {{ v.timeZone }}</dd> }</dl></div>
      <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span>
        <div><h2>{{ s.infoTitle }}</h2><p>{{ s.infoBody }}</p></div></div>
      <h2>{{ s.history }}</h2>
      <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.historyCaption }}</caption>
        <thead><tr><th scope="col">{{ s.changed }}</th><th scope="col">{{ s.from }}</th><th scope="col">{{ s.to }}</th><th scope="col">{{ s.reason }}</th><th scope="col">{{ s.by }}</th></tr></thead>
        <tbody>@for (h of v.history; track h.id) {
          <tr><td> {{ changed(h) }}</td><td> {{ h.previousTzId ?? c.dash }}</td><td> {{ h.tzId }}</td><td> {{ h.reason }}</td><td> {{ h.changedByName ?? c.dash }}</td></tr>
        }</tbody></table>
        <div class="ww-listfoot"><span>{{ historyCount(v.history.length) }}</span><span>{{ s.historyZone }}</span></div></div>

      <h2>{{ s.change }}</h2>
      @let e = errors();
      @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ s.failed }}</h2><p>{{ f }}</p></div></div> }
      <form class="ww-form" [attr.data-ww-form]="formKey" [attr.aria-label]="s.formLabel" (submit)="$event.preventDefault(); start()" novalidate>
        <div class="ww-field"><label for="tz-site">{{ c.site }} <span class="ww-req">{{ c.req }}</span></label>
          <select class="ww-select" id="tz-site" (change)="pickSite($any($event.target).value)">
            @for (x of sites(); track x.id) { <option [value]="x.id" [selected]="x.id === siteId()">{{ x.name }}</option> }
          </select></div>
        <div class="ww-field" [class.is-invalid]="e['timeZone']"><label for="tz-new">{{ s.newZone }} <span class="ww-req">{{ c.req }}</span></label>
          <select class="ww-select" id="tz-new" [disabled]="!canAdminister" (change)="zone.set($any($event.target).value)" [attr.aria-invalid]="e['timeZone'] ? 'true' : null" aria-describedby="tz-new-e">
            <option value="" [selected]="!zone()">{{ s.chooseZone }}</option>
            @for (z of zones(); track z) { <option [value]="z" [selected]="z === zone()">{{ z }}</option> }
          </select>
          @if (e['timeZone']) { <span class="ww-error" id="tz-new-e">{{ e['timeZone'] }}</span> }</div>
        <div class="ww-field" [class.is-invalid]="e['effectiveDate']"><label for="tz-eff">{{ s.effective }} <span class="ww-req">{{ c.req }}</span></label>
          <input class="ww-input" id="tz-eff" type="date" [disabled]="!canAdminister" [value]="effective()" (input)="effective.set($any($event.target).value)"
            [attr.aria-invalid]="e['effectiveDate'] ? 'true' : null" aria-describedby="tz-eff-h tz-eff-e" />
          <span class="ww-hint" id="tz-eff-h">{{ s.effectiveHint }}</span>
          @if (e['effectiveDate']) { <span class="ww-error" id="tz-eff-e">{{ e['effectiveDate'] }}</span> }</div>
        <div class="ww-field" [class.is-invalid]="e['reason']"><label for="tz-reason">{{ c.reason }} <span class="ww-req">{{ c.req }}</span></label>
          <textarea class="ww-textarea" id="tz-reason" rows="3" maxlength="500" [disabled]="!canAdminister" [value]="reason()" (input)="reason.set($any($event.target).value)"
            [attr.aria-invalid]="e['reason'] ? 'true' : null" aria-describedby="tz-reason-e"></textarea>
          @if (e['reason']) { <span class="ww-error" id="tz-reason-e">{{ e['reason'] }}</span> }</div>
        @if (busy()) { <div role="status" class="ww-loading">{{ c.saving }}</div> }
        <div class="ww-formfoot">
          <button class="ww-btn" type="button" (click)="cancel()">{{ c.cancel }}</button>
          <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy() || !canAdminister" [attr.aria-describedby]="canAdminister ? null : 'tz-why'">{{ s.change }}</button>
          @if (!canAdminister) { <span class="ww-btn-why" id="tz-why">{{ s.why }}</span> }
        </div>
      </form>

      @if (confirm(); as p) {
        <ww-wo-dialog [heading]="confirmTitle(v)" [intro]="confirmBody(p)" (dismissed)="confirm.set(null)">
          <div class="ww-formfoot">
            <button class="ww-btn" type="button" (click)="confirm.set(null)">{{ c.cancel }}</button>
            <button class="ww-btn ww-btn--primary" type="button" [disabled]="busy()" (click)="save()">{{ s.change }}</button>
          </div>
        </ww-wo-dialog>
      }
    } @else if (noSites()) {
      <div class="ww-empty"><h2>{{ c.noSites }}</h2></div>
    } @else {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ s.loading }}</div></div>
    }
  `,
})
export class PlnSiteTimezone implements OnInit {
  readonly s = pln.tz;
  readonly c = pln.common;
  readonly formKey = PLN_SITE_TIMEZONE_FORM;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  private readonly title = inject(Title);
  readonly canAdminister = this.session.can('scheduling.administer');

  readonly sites = signal<SiteOption[]>([]);
  readonly zones = signal<string[]>([]);
  readonly siteId = signal('');
  readonly noSites = signal(false);
  readonly view = signal<SiteTimeZoneView | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly zone = signal('');
  readonly effective = signal('');
  readonly reason = signal('');
  readonly errors = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  readonly confirm = signal<SiteTimeZonePreview | null>(null);

  readonly siteName = computed(() => this.view()?.siteName ?? '');
  changed = (h: SiteTimeZoneHistoryItem) => whenIn(h.effectiveFrom, h.tzId);
  historyCount = (n: number) => (n === 1 ? this.s.historyOne : fmt(this.s.historyCount, { count: n }));
  confirmTitle = (v: SiteTimeZoneView) => fmt(this.s.confirmTitle, { site: v.siteName, zone: this.zone() });
  confirmBody = (p: SiteTimeZonePreview) =>
    `${p.openDeadlineClocks === 1 ? fmt(this.s.confirmOne, { date: this.effective() }) : fmt(this.s.confirmBody, { date: this.effective(), count: p.openDeadlineClocks })} ${p.note ?? ''}`.trim();

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    void this.init();
  }

  private async init(): Promise<void> {
    const [sites, zones] = await Promise.all([
      this.api.get<unknown>('/sites').catch(() => []),
      this.api.get<string[]>('/time-zones').catch(() => [] as string[]),
    ]);
    const list = sitesOf(sites, this.session.me()?.sites ?? []);
    this.sites.set(list);
    this.zones.set(zones ?? []);
    const asked = this.route.snapshot.paramMap.get('siteId') ?? '';
    const pick = asked || (list.some((x) => x.id === this.session.siteId()) ? this.session.siteId() : list[0]?.id ?? '');
    if (asked && !list.some((x) => x.id === asked)) this.sites.set([...list, { id: asked, name: asked, timeZone: '' }]);
    this.siteId.set(pick);
    if (!pick) {
      this.noSites.set(true);
      return;
    }
    await this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    try {
      const v = await this.api.get<SiteTimeZoneView>(`/scheduling/sites/${this.siteId()}/time-zone`);
      this.show(v);
      if (!this.sites().some((x) => x.id === v.siteId)) this.sites.set([...this.sites(), { id: v.siteId, name: v.siteName, timeZone: v.timeZone }]);
      else this.sites.set(this.sites().map((x) => (x.id === v.siteId && x.name === x.id ? { ...x, name: v.siteName } : x)));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.loadError.set(x);
    }
  }

  private show(v: SiteTimeZoneView): void {
    this.view.set(v);
    this.effective.set(v.siteToday ?? '');
  }

  pickSite(id: string): void {
    this.siteId.set(id);
    this.dirty.clear(this.formKey);
    this.errors.set({});
    this.failure.set(null);
    this.zone.set('');
    this.reason.set('');
    void this.load();
  }

  /** Change time zone: the form's checks, then the server's preview, then the confirm naming the open-clock count. */
  async start(): Promise<void> {
    const v = this.view();
    if (!v || !this.canAdminister || this.busy()) return;
    const e: Record<string, string> = {};
    if (!this.zone()) e['timeZone'] = this.s.zoneRequired;
    else if (this.zone() === v.timeZone) e['timeZone'] = this.s.sameZone;
    if (!this.effective()) e['effectiveDate'] = this.s.dateRequired;
    if (!this.reason().trim()) e['reason'] = this.c.reasonRequired;
    this.errors.set(e);
    this.failure.set(null);
    if (Object.keys(e).length) {
      this.focusFirst(e);
      return;
    }
    this.busy.set(true);
    try {
      const p = await this.api.post<SiteTimeZonePreview>(`/scheduling/sites/${v.siteId}/time-zone/preview`, { timeZone: this.zone() });
      if (p.valid === false) {
        this.errors.set({ timeZone: p.note || this.s.zoneRequired });
        return;
      }
      this.confirm.set(p);
    } catch (x) {
      this.refused(x);
    } finally {
      this.busy.set(false);
    }
  }

  async save(): Promise<void> {
    const v = this.view();
    if (!v || this.busy()) return;
    this.busy.set(true);
    try {
      const res = await this.api.put<SiteTimeZoneView>(`/scheduling/sites/${v.siteId}/time-zone`, {
        timeZone: this.zone(), reason: this.reason().trim(), effectiveDate: this.effective(), rowVersion: v.rowVersion,
      });
      this.confirm.set(null);
      this.dirty.clear(this.formKey);
      this.toast.show(fmt(this.s.done, { site: res.siteName, zone: res.timeZone }));
      this.zone.set('');
      this.reason.set('');
      this.errors.set({});
      this.show(res);
    } catch (x) {
      this.confirm.set(null);
      this.refused(x);
    } finally {
      this.busy.set(false);
    }
  }

  private refused(x: unknown): void {
    if (!(x instanceof ApiError)) throw x;
    const fe = errorsOf(x);
    const e: Record<string, string> = {};
    for (const [k, m] of Object.entries(fe)) if (FIELDS[k]) e[k === 'effectiveFrom' ? 'effectiveDate' : k] = m;
    this.errors.set(e);
    if (Object.keys(e).length) this.focusFirst(e);
    else this.failure.set(x.problem?.detail ?? Object.values(fe)[0] ?? x.message);
  }

  private focusFirst(e: Record<string, string>): void {
    const k = ['timeZone', 'effectiveDate', 'reason'].find((x) => e[x]);
    if (k) setTimeout(() => document.getElementById(FIELDS[k])?.focus());
  }

  cancel(): void {
    this.dirty.clear(this.formKey);
    this.zone.set('');
    this.reason.set('');
    this.errors.set({});
    this.effective.set(this.view()?.siteToday ?? '');
  }
}
