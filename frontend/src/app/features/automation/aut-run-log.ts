import { HttpClient } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { StateBanner } from '../../shell/ui';
import { downloadCsv } from '../scheduling/pm-csv';
import { AutOutcome, AutPaused } from './aut-common';
import { AUT_RUN_FILTER_FORM, AutRuleRow, AutRun, AutRunDetail, at, itemsOf, outcomeWord, reasonWord } from './aut-models';
import { aut } from './aut-strings';

interface RunFilters { ruleId: string; outcome: string; from: string; to: string; siteId: string }

const BLANK: RunFilters = { ruleId: '', outcome: '', from: '', to: '', siteId: '' };
const OUTCOMES = ['executed', 'failed', 'skipped', 'throttled', 'loop_blocked', 'dry_run'];

/**
 * scr-aut-run-log (/admin/automation/runs; PLT-57; K141): every run of the caller's sites with rule (name, code, version), event, record,
 * site, outcome word with icon, the reason in words (never a raw code), attempts and the time in the site zone. Filters rule, outcome, from,
 * to and site (aut-run-filter, a search form) go to GET /automation/runs and to the server-written CSV (GET /automation/runs/export.csv).
 * A run opens in place with its actions (GET /automation/runs/{id}). The log has no delete control (runs are kept, purged only by retention).
 */
@Component({
  selector: 'ww-aut-run-log',
  imports: [RouterLink, StateBanner, AutPaused, AutOutcome],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    .aut-detail ol{margin:0}
    .aut-filterbar{display:flex;flex-wrap:wrap;gap:var(--ww-s2);align-items:flex-end}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.admin }}</li><li><a routerLink="/admin/automation">{{ c.automation }}</a></li><li aria-current="page">{{ s.crumb }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      <div class="ww-mainaction"><button type="button" class="ww-btn" [disabled]="csvBusy()" (click)="csv()">{{ s.csv }}</button></div></div>
    <ww-aut-paused />
    @if (csvFailure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ f }}</h2></div></div> }
    <form class="ww-filters" role="search" [attr.data-ww-form]="filterKey" [attr.aria-label]="s.filterForm" (submit)="$event.preventDefault(); apply()">
      <div class="ww-field"><label for="rn-rule">{{ s.rule }} <span class="ww-req">{{ c.opt }}</span></label>
        <select class="ww-select" id="rn-rule" (change)="set('ruleId', $any($event.target).value)">
          <option value="" [selected]="!draft().ruleId">{{ s.allRules }}</option>
          @for (r of rules(); track r.id) { <option [value]="r.id" [selected]="r.id === draft().ruleId">{{ r.name }} ({{ r.code }})</option> }
        </select></div>
      <div class="ww-field"><label for="rn-out">{{ s.outcome }} <span class="ww-req">{{ c.opt }}</span></label>
        <select class="ww-select" id="rn-out" (change)="set('outcome', $any($event.target).value)">
          <option value="" [selected]="!draft().outcome">{{ s.any }}</option>
          @for (o of outcomes; track o) { <option [value]="o" [selected]="o === draft().outcome">{{ word(o) }}</option> }
        </select></div>
      <div class="ww-field"><label for="rn-from">{{ s.from }} <span class="ww-req">{{ c.opt }}</span></label>
        <input class="ww-input" id="rn-from" type="date" [value]="draft().from" (input)="set('from', $any($event.target).value)" (change)="set('from', $any($event.target).value)"></div>
      <div class="ww-field"><label for="rn-to">{{ s.to }} <span class="ww-req">{{ c.opt }}</span></label>
        <input class="ww-input" id="rn-to" type="date" [value]="draft().to" (input)="set('to', $any($event.target).value)" (change)="set('to', $any($event.target).value)"></div>
      <div class="ww-field"><label for="rn-site">{{ s.site }} <span class="ww-req">{{ c.opt }}</span></label>
        <select class="ww-select" id="rn-site" (change)="set('siteId', $any($event.target).value)">
          <option value="" [selected]="!draft().siteId">{{ s.allSites }}</option>
          @for (x of sites; track x.id) { <option [value]="x.id" [selected]="x.id === draft().siteId">{{ x.name }}</option> }
        </select></div>
      <div class="aut-filterbar"><button class="ww-btn" type="submit">{{ s.apply }}</button>
        <button class="ww-btn" type="button" (click)="clearFilters()">{{ s.clear }}</button></div>
    </form>
    @if (loadError(); as e) {
      @if (e.kind === 'denied') {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ s.deniedTitle }}</h2><p>{{ s.deniedBody }}</p></div></div>
      } @else { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    } @else if (runs(); as list) {
      @if (list.length) {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.when }}</th><th scope="col">{{ s.ruleCol }}</th><th scope="col">{{ s.version }}</th><th scope="col">{{ s.event }}</th>
            <th scope="col">{{ s.record }}</th><th scope="col">{{ s.siteCol }}</th><th scope="col">{{ s.outcomeCol }}</th><th scope="col">{{ s.detail }}</th><th scope="col"><span class="ww-sr">{{ s.open }}</span></th></tr></thead>
          <tbody>@for (r of list; track r.id) {
            <tr><td> {{ when(r) }}</td>
              <td> {{ r.ruleName || c.dash }} @if (r.ruleCode) { <span class="ww-hint">{{ r.ruleCode }}</span> }</td>
              <td> v{{ r.ruleVersion ?? '' }}</td>
              <td> {{ r.triggerEventLabel || c.dash }}</td>
              <td> {{ r.subjectLabel || r.subjectNumber || c.dash }}</td>
              <td> {{ r.siteName || c.dash }}</td>
              <td> <ww-aut-outcome [outcome]="r.outcome" /></td>
              <td> {{ detailText(r) }}</td>
              <td> <button type="button" class="ww-btn ww-btn-sm" [attr.aria-expanded]="openId() === r.id" (click)="openRun(r)">{{ s.open }}</button></td></tr>
          }</tbody></table>
          <div class="ww-listfoot"><span role="status">{{ countText() }}</span></div></div>
        <p class="ww-hint">{{ s.privacy }}</p>
      } @else if (filtered()) {
        <div class="ww-empty"><svg class="ww-ico ww-ico--lg" aria-hidden="true" focusable="false"><use href="#i-filter"></use></svg><h2>{{ s.noResults }}</h2><p>{{ s.noResultsBody }}</p>
          <div class="ww-actions" style="justify-content:center"><button type="button" class="ww-btn" (click)="clearFilters()">{{ s.clear }}</button></div></div>
      } @else {
        <div class="ww-empty"><svg class="ww-ico ww-ico--lg" aria-hidden="true" focusable="false"><use href="#i-pulse"></use></svg><h2>{{ s.empty }}</h2><p>{{ s.emptyBody }}</p></div>
      }
      @if (openId()) {
        <section class="ww-card aut-detail" aria-labelledby="aut-run-h" tabindex="-1" id="aut-run">
          @if (detail(); as d) {
            <h2 id="aut-run-h">{{ runTitle(d) }}</h2>
            <p><ww-aut-outcome [outcome]="d.outcome" /> {{ detailText(d) }}</p>
            <p class="ww-hint">{{ timesText(d) }}</p>
            <h3>{{ s.runActions }}</h3>
            @if (d.actions?.length) {
              <ol>@for (a of d.actions; track a.index) { <li>{{ a.label || a.description || a.kind }} - {{ actionState(a.state) }}</li> }</ol>
            } @else { <p class="ww-muted">{{ s.noRunActions }}</p> }
          } @else if (detailError(); as e) { <ww-state [error]="e" [what]="s.what" [retryable]="false" />
          } @else { <h2 id="aut-run-h" class="ww-loading">{{ s.loadingRun }}</h2> }
          <div class="ww-actions"><button type="button" class="ww-btn" (click)="closeRun()">{{ c.close }}</button></div>
        </section>
      }
    } @else {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ s.loadingRuns }}</div></div>
    }
  `,
})
export class AutRunLog implements OnInit {
  readonly s = aut.runs;
  readonly c = aut.common;
  readonly filterKey = AUT_RUN_FILTER_FORM;
  readonly outcomes = OUTCOMES;
  private readonly api = inject(Api);
  private readonly http = inject(HttpClient);
  private readonly session = inject(Session);
  private readonly title = inject(Title);
  private readonly route = inject(ActivatedRoute);
  readonly sites = (this.session.me()?.sites ?? []).filter((x) => !x.status || x.status === 'active');
  private readonly zone = this.session.me()?.organization.defaultTimeZone ?? 'UTC';

  readonly rules = signal<AutRuleRow[]>([]);
  readonly runs = signal<AutRun[] | null>(null);
  readonly total = signal(0);
  readonly loadError = signal<ApiError | null>(null);
  readonly draft = signal<RunFilters>({ ...BLANK });
  private readonly applied = signal<RunFilters>({ ...BLANK });
  readonly openId = signal<string | null>(null);
  readonly detail = signal<AutRunDetail | null>(null);
  readonly detailError = signal<ApiError | null>(null);
  readonly csvBusy = signal(false);
  readonly csvFailure = signal<string | null>(null);
  private seq = 0;

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    const q = this.route.snapshot.queryParamMap;
    const start: RunFilters = { ruleId: q.get('ruleId') ?? '', outcome: q.get('outcome') ?? '', from: q.get('from') ?? '', to: q.get('to') ?? '', siteId: q.get('siteId') ?? '' };
    this.draft.set(start);
    this.applied.set({ ...start });
    void this.api.get<unknown>('/automation/rules', { pageSize: 200 })
      .then((b) => this.rules.set(itemsOf<AutRuleRow>(b)))
      .catch(() => this.rules.set([]));
    void this.load();
  }

  private query(): Record<string, string> {
    const a = this.applied();
    const out: Record<string, string> = {};
    for (const [k, v] of Object.entries(a)) if (v) out[k] = v;
    return out;
  }

  async load(): Promise<void> {
    const n = ++this.seq;
    this.loadError.set(null);
    try {
      const body = await this.api.get<unknown>('/automation/runs', { ...this.query(), pageSize: 200 });
      if (n !== this.seq) return;
      const list = itemsOf<AutRun>(body);
      this.runs.set(list);
      this.total.set((body as { total?: number } | null)?.total ?? list.length);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (n === this.seq) this.loadError.set(x);
    }
  }

  set(key: keyof RunFilters, value: string): void {
    this.draft.update((d) => ({ ...d, [key]: value }));
  }

  apply(): void {
    this.applied.set({ ...this.draft() });
    this.closeRun();
    void this.load();
  }

  clearFilters(): void {
    this.draft.set({ ...BLANK });
    this.apply();
  }

  filtered = () => Object.values(this.applied()).some(Boolean);

  async openRun(r: AutRun): Promise<void> {
    this.openId.set(r.id);
    this.detail.set(null);
    this.detailError.set(null);
    try {
      const d = await this.api.get<AutRunDetail>(`/automation/runs/${r.id}`);
      if (this.openId() !== r.id) return;
      this.detail.set(d);
      setTimeout(() => document.getElementById('aut-run')?.focus());
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (this.openId() === r.id) this.detailError.set(x);
    }
  }

  closeRun(): void {
    this.openId.set(null);
    this.detail.set(null);
  }

  /** The server-written CSV with the applied filters (automation.runlog.exported is audited by the server). */
  async csv(): Promise<void> {
    if (this.csvBusy()) return;
    this.csvBusy.set(true);
    this.csvFailure.set(null);
    try {
      await downloadCsv(this.http, '/automation/runs/export.csv', this.query(), this.s.csvFile);
    } catch {
      this.csvFailure.set(this.s.csvFailed);
    } finally {
      this.csvBusy.set(false);
    }
  }

  word = (o: string) => outcomeWord(o);
  when = (r: AutRun) => at(r.startedAt ?? r.finishedAt, r.siteTzId || this.zone);
  detailText = (r: AutRun) => {
    const parts: string[] = [];
    const why = reasonWord(r.reasonCode);
    if (why) parts.push(why);
    if (r.attempts && r.attempts > 1) parts.push(fmt(this.s.attempts, { n: r.attempts }));
    return parts.join('; ') || this.c.dash;
  };
  actionState = (st: string) => aut.actionStates[st] ?? outcomeWord(st);
  runTitle = (d: AutRunDetail) => fmt(this.s.runTitle, { rule: `${d.ruleName ?? ''} ${d.ruleCode ? '(' + d.ruleCode + ')' : ''} v${d.ruleVersion ?? ''}`.trim(), record: d.subjectLabel || d.subjectNumber || this.c.dash });
  timesText = (d: AutRunDetail) => [d.startedAt ? fmt(this.s.started, { at: this.when(d) }) : '', d.finishedAt ? fmt(this.s.finished, { at: at(d.finishedAt, d.siteTzId || this.zone) }) : ''].filter(Boolean).join(', ');
  countText = () => ((this.runs()?.length ?? 0) === 1 ? this.s.showingOne : fmt(this.s.showing, { n: this.runs()?.length ?? 0, total: this.total() }));
}
