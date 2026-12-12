import { HttpClient } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { ActivatedRoute } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { uuidv7 } from '../work-orders/client-id';
import { WoDialog } from '../work-orders/dialog';
import { PLN_THAW_FORM } from './form-keys';
import { SiteOption, sitesOf } from './models';
import { downloadCsv } from './pm-csv';
import { instantInZone } from './pm-models';
import { FreezeBreakIn, FreezeViewResponse, FreezeWeek, fieldErrorsOf, problemBody } from './pln-models';
import { pl6 } from './pln-strings';

/**
 * scr-pln-freeze (/scheduling/freeze; PLN-04, spec 4.2, 6.1, 7.7; K105, K108): the site's freeze rule (weekday and local time), the next freeze
 * moment in the site zone, each week with its state (Open, Frozen, Elapsed; the lock icon always carries the word "Frozen"), who froze it,
 * the snapshot count and the break-ins, Freeze now on an open week, Thaw with a reason (pln-thaw), the break-in list with reason and who added
 * it, and the server-written break-ins CSV. No rule for the site: the screen says so and shows no flags. Without scheduling.freeze, Freeze now
 * and Thaw are disabled with the reason.
 */
@Component({
  selector: 'ww-pln-freeze',
  imports: [StateBanner, WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    .fz-word{display:inline-flex;align-items:center;gap:4px}
    .pln-tz{font-size:12px;color:var(--ww-mid);border:1px solid var(--ww-border);border-radius:4px;padding:0 4px;margin-left:2px}
    .fz-why{display:flex;gap:4px;align-items:center;font-size:13px;color:var(--ww-mid);margin:4px 0 0}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li aria-current="page">{{ s.crumb }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      <div class="ww-mainaction">
        @if (!canFreeze) {
          <button type="button" class="ww-btn ww-btn--primary" disabled aria-describedby="fz-why">{{ s.freezeNow }}</button>
          <p class="fz-why" id="fz-why"><svg class="ww-ico" aria-hidden="true" focusable="false"><use href="#i-lock"></use></svg>{{ s.why }}</p>
        } @else if (nextOpen(); as w) {
          <button type="button" class="ww-btn ww-btn--primary" [disabled]="busy()" (click)="askFreeze(w)">{{ s.freezeNow }}</button>
        } @else {
          <button type="button" class="ww-btn ww-btn--primary" disabled aria-describedby="fz-none">{{ s.freezeNow }}</button>
          <p class="fz-why" id="fz-none">{{ s.noOpen }}</p>
        }
      </div>
    </div>
    <div class="ww-field"><label for="fz-site">{{ c.site }} <span class="ww-req">{{ c.req }}</span></label>
      <select class="ww-select" id="fz-site" (change)="pickSite($any($event.target).value)">
        @for (x of sites(); track x.id) { <option [value]="x.id" [selected]="x.id === siteId()">{{ x.name }} ({{ x.timeZone }})</option> }
      </select></div>
    @if (loadError(); as e) {
      @if (e.kind === 'denied') {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ s.deniedTitle }}</h2><p>{{ s.deniedBody }}</p></div></div>
      } @else { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    } @else if (noSites()) {
      <div class="ww-empty"><h2>{{ c.noSites }}</h2></div>
    } @else if (view(); as v) {
      @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ s.failed }}</h2><p>{{ f }}</p></div></div> }
      @if (hasRule(v)) {
        <div class="ww-card">
          <h2>{{ s.rule }}</h2><p>{{ ruleText(v) }}</p>
          <h3>{{ s.next }}</h3><p>{{ v.nextFreezeAt ? at(v.nextFreezeAt) : s.noNext }}</p>
        </div>
      } @else {
        <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span>
          <div><h2>{{ s.noRule }}</h2><p>{{ s.noRuleBody }}</p></div></div>
      }
      @if (v.weeks.length) {
        <h2>{{ s.weeks }}</h2>
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.weeksCaption }}</caption>
          <thead><tr><th scope="col">{{ s.week }}</th><th scope="col">{{ s.state }}</th><th scope="col">{{ s.frozenBy }}</th><th scope="col">{{ s.snapshot }}</th>
            <th scope="col">{{ s.breakIns }}</th><th scope="col">{{ s.actions }}</th></tr></thead>
          <tbody>@for (w of v.weeks; track w.weekStart) {
            <tr><td> {{ weekText(w) }} <span class="pln-tz">{{ v.siteTzId }}</span></td>
              <td> @switch (w.state) {
                @case ('frozen') { <span class="ww-status ww-status--info fz-word"><svg class="ww-ico" aria-hidden="true" focusable="false"><use href="#i-lock"></use></svg> {{ c.frozen }}</span> }
                @case ('elapsed') { <span class="ww-status ww-status--neutral fz-word"><svg class="ww-ico" aria-hidden="true" focusable="false"><use href="#i-check"></use></svg> {{ c.elapsed }}</span> }
                @default { <span class="ww-status ww-status--neutral fz-word"><svg class="ww-ico" aria-hidden="true" focusable="false"><use href="#i-cal"></use></svg> {{ c.open }}</span> }
              }</td>
              <td> {{ frozenByText(w) }}</td><td> {{ w.state === 'open' ? c.dash : snapshotText(w) }}</td><td> {{ w.breakInCount }}</td>
              <td> @if (canFreeze && w.state === 'open') { <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" (click)="askFreeze(w)">{{ s.freezeNow }}</button> }
                @else if (canFreeze && w.state === 'frozen') { <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" (click)="openThaw(w)">{{ s.thaw }}</button> }
                @else { {{ c.dash }} }</td></tr>
          }</tbody></table>
          <div class="ww-listfoot"><span role="status">{{ v.weeks.length === 1 ? s.weeksOne : weeksCount(v) }}</span><span>{{ zoneFoot(v) }}</span></div></div>
      } @else if (hasRule(v)) {
        <div class="ww-empty"><h3>{{ s.noWeeks }}</h3></div>
      }
      <h2>{{ s.breakInList }}</h2>
      <div class="ww-actions">
        <button type="button" class="ww-btn" [disabled]="!canExport || csvBusy()" [attr.aria-describedby]="canExport ? null : 'fz-csv-why'" (click)="csv()">{{ s.csv }}</button>
        @if (!canExport) { <span class="ww-hint" id="fz-csv-why">{{ s.csvWhy }}</span> }
      </div>
      @if (v.breakIns.length) {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.breakInCaption }}</caption>
          <thead><tr><th scope="col">{{ s.date }}</th><th scope="col">{{ s.order }}</th><th scope="col">{{ s.orderTitle }}</th><th scope="col">{{ s.reason }}</th><th scope="col">{{ s.addedBy }}</th></tr></thead>
          <tbody>@for (x of v.breakIns; track $index) {
            <tr><td> {{ at(x.at) }}</td><td> {{ x.workOrderNumber }}</td><td> {{ x.title }}</td><td> {{ x.reasonText ?? c.dash }}</td><td> {{ actorText(x) }}</td></tr>
          }</tbody></table>
          <div class="ww-listfoot"><span>{{ v.breakIns.length === 1 ? s.breakInOne : breakInCount(v) }}</span><span>{{ zoneFoot(v) }}</span></div></div>
      } @else { <p class="ww-muted">{{ s.noBreakIns }}</p> }
      @if (freezing(); as w) {
        <ww-wo-dialog [heading]="freezeTitle(w, v)" [intro]="s.freezeIntro" (dismissed)="freezing.set(null)">
          <div class="ww-formfoot">
            <button class="ww-btn" type="button" (click)="freezing.set(null)">{{ s.keepOpen }}</button>
            <button class="ww-btn ww-btn--primary" type="button" [disabled]="busy()" (click)="freeze(w)">{{ s.freezeNow }}</button>
          </div>
        </ww-wo-dialog>
      }
      @if (thawing(); as w) {
        <ww-wo-dialog [heading]="thawTitle(w, v)" [intro]="s.thawIntro" (dismissed)="closeThaw()">
          <form class="ww-form" [attr.data-ww-form]="thawKey" (submit)="$event.preventDefault(); thaw()" novalidate>
            <div class="ww-field" [class.is-invalid]="!!thawError()"><label for="fz-why-text">{{ c.reason }} <span class="ww-req">{{ c.req }}</span></label>
              <textarea class="ww-textarea" id="fz-why-text" rows="3" maxlength="500" [value]="thawReason()" (input)="thawReason.set($any($event.target).value)"
                [attr.aria-invalid]="thawError() ? 'true' : null" aria-describedby="fz-why-e"></textarea>
              @if (thawError(); as te) { <span class="ww-error" id="fz-why-e">{{ te }}</span> }</div>
            <div class="ww-formfoot">
              <button class="ww-btn" type="button" (click)="closeThaw()">{{ s.keepFrozen }}</button>
              <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ s.thaw }}</button>
            </div>
          </form>
        </ww-wo-dialog>
      }
    } @else {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ s.loading }}</div></div>
    }
  `,
})
export class PlnFreeze implements OnInit {
  readonly s = pl6.fz;
  readonly c = pl6.common;
  readonly thawKey = PLN_THAW_FORM;
  private readonly api = inject(Api);
  private readonly http = inject(HttpClient);
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  private readonly title = inject(Title);
  private readonly route = inject(ActivatedRoute);
  readonly canFreeze = this.session.can('scheduling.freeze');
  readonly canExport = this.session.can('scheduling.export');

  readonly sites = signal<SiteOption[]>([]);
  readonly siteId = signal('');
  readonly noSites = signal(false);
  readonly view = signal<FreezeViewResponse | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  readonly csvBusy = signal(false);
  readonly thawing = signal<FreezeWeek | null>(null);
  readonly freezing = signal<FreezeWeek | null>(null);
  readonly thawReason = signal('');
  readonly thawError = signal<string | null>(null);
  private seq = 0;

  readonly nextOpen = computed(() => (this.view() && this.hasRule(this.view()!) ? (this.view()?.weeks ?? []).find((w) => w.state === 'open') ?? null : null));

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    void this.init(this.route.snapshot.queryParamMap.get('siteId'));
  }

  private async init(wanted: string | null): Promise<void> {
    const list = sitesOf(await this.api.get<unknown>('/sites').catch(() => []), this.session.me()?.sites ?? []);
    this.sites.set(list);
    const pick = wanted && list.some((x) => x.id === wanted) ? wanted : list.some((x) => x.id === this.session.siteId()) ? this.session.siteId() : (list[0]?.id ?? '');
    this.siteId.set(pick);
    if (!pick) {
      this.noSites.set(true);
      return;
    }
    await this.load();
  }

  async load(): Promise<void> {
    const n = ++this.seq;
    this.loadError.set(null);
    try {
      const v = await this.api.get<FreezeViewResponse>('/scheduling/freeze', { siteId: this.siteId() });
      if (n !== this.seq) return;
      this.view.set({ ...v, weeks: v.weeks ?? [], breakIns: v.breakIns ?? [] });
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (n === this.seq) this.loadError.set(x);
    }
  }

  pickSite(id: string): void {
    if (id === this.siteId()) return;
    this.siteId.set(id);
    this.view.set(null);
    this.failure.set(null);
    void this.load();
  }

  askFreeze(w: FreezeWeek): void {
    if (this.canFreeze) this.freezing.set(w);
  }

  async freeze(w: FreezeWeek): Promise<void> {
    if (!this.canFreeze || this.busy()) return;
    this.busy.set(true);
    this.failure.set(null);
    try {
      await this.api.post<unknown>(`/scheduling/freeze/${this.siteId()}/${w.weekStart}/freeze`, { clientOperationId: uuidv7() });
      this.freezing.set(null);
      this.toast.show(fmt(this.s.frozenDone, { date: w.weekStart }));
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.freezing.set(null);
      this.failure.set(this.detail(x));
    } finally {
      this.busy.set(false);
    }
  }

  openThaw(w: FreezeWeek): void {
    if (!this.canFreeze) return;
    this.thawReason.set('');
    this.thawError.set(null);
    this.thawing.set(w);
  }

  closeThaw(): void {
    this.dirty.clear(this.thawKey);
    this.thawing.set(null);
  }

  async thaw(): Promise<void> {
    const w = this.thawing();
    if (!w || this.busy()) return;
    const reason = this.thawReason().trim();
    if (!reason) {
      this.thawError.set(this.s.thawReasonRequired);
      setTimeout(() => document.getElementById('fz-why-text')?.focus());
      return;
    }
    this.busy.set(true);
    try {
      await this.api.post<unknown>(`/scheduling/freeze/${this.siteId()}/${w.weekStart}/thaw`, { reason, clientOperationId: uuidv7(), rowVersion: w.rowVersion });
      this.closeThaw();
      this.toast.show(fmt(this.s.thawed, { date: w.weekStart }));
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const fe = fieldErrorsOf(x);
      this.thawError.set(fe['reason'] ?? this.detail(x));
    } finally {
      this.busy.set(false);
    }
  }

  async csv(): Promise<void> {
    if (!this.canExport || this.csvBusy()) return;
    this.csvBusy.set(true);
    this.failure.set(null);
    try {
      await downloadCsv(this.http, '/scheduling/freeze/breakins.csv', { siteId: this.siteId() }, this.s.csvFile);
    } catch {
      this.failure.set(this.s.csvFailed);
    } finally {
      this.csvBusy.set(false);
    }
  }

  private detail(x: ApiError): string {
    const b = problemBody(x);
    return x.problem?.detail || (typeof b['detail'] === 'string' ? (b['detail'] as string) : '') || this.s.failed;
  }

  hasRule = (v: FreezeViewResponse) => !!v.rule && v.rule.enabled !== false;
  at = (iso: string) => instantInZone(iso, this.view()?.siteTzId ?? 'UTC');
  ruleText = (v: FreezeViewResponse) => {
    const r = v.rule!;
    return fmt(this.s.ruleLine, {
      weekday: this.s.weekdays[r.freezeWeekday?.toLowerCase()] ?? r.freezeWeekday, time: (r.freezeLocalTime ?? '').slice(0, 5), zone: v.siteTzId,
      lead: r.leadWeeks === 1 ? this.s.leadOne : fmt(this.s.lead, { n: r.leadWeeks }),
    });
  };
  weekText = (w: FreezeWeek) => fmt(this.s.weekOf, { date: w.weekStart });
  frozenByText = (w: FreezeWeek) => (w.frozenByName ? (w.frozenAt ? `${w.frozenByName}, ${this.at(w.frozenAt)}` : w.frozenByName) : this.c.dash);
  snapshotText = (w: FreezeWeek) => (w.snapshotCount === 1 ? this.s.snapshotOne : fmt(this.s.snapshotCount, { n: w.snapshotCount }));
  weeksCount = (v: FreezeViewResponse) => fmt(this.s.weeksCount, { n: v.weeks.length });
  breakInCount = (v: FreezeViewResponse) => fmt(this.s.breakInCount, { n: v.breakIns.length });
  zoneFoot = (v: FreezeViewResponse) => fmt(this.c.zoneFoot, { zone: v.siteTzId });
  actorText = (x: FreezeBreakIn) => x.actorName ?? this.c.dash;
  freezeTitle = (w: FreezeWeek, v: FreezeViewResponse) => fmt(this.s.freezeTitle, { date: w.weekStart, zone: v.siteTzId });
  thawTitle = (w: FreezeWeek, v: FreezeViewResponse) => fmt(this.s.thawTitle, { date: w.weekStart, zone: v.siteTzId });
}
