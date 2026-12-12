import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { OpApi } from '../work-orders/op-api';
import { ReportsAccess } from './reports-access';
import {
  BudgetVsActual, BudgetVsActualRow, OpAttempt, REPORTS_FORMS, ReportBudget, budgetsAllowed, codeOf, detailOf, fieldErrors, formatMoney, formatPct, formatWhen,
} from './reports-models';
import { rpt } from './reports-strings';

const CATEGORIES = ['labor', 'parts', 'other'];

/**
 * scr-rpt-budgets (/reports/budgets; RPT-27-AC1..AC6, K304, K309): budget against actual for one site and one month (or the server's year
 * roll-up). Every figure, the variance (actual minus budget), the percent and its words ("Not set up", "No budget", the zero-budget text, the
 * partial and coverage notes) are the SERVER's; nothing is computed here and a missing budget is never 0. The page needs the server's
 * decision (access.budgets: reports.administer AND cost access); without it no budget request is made. rpt-budget-form posts
 * POST /reports/budgets with X-Client-Operation-Id; a line is retired with a reason (rpt-budget-retire), never deleted.
 */
@Component({
  selector: 'ww-rpt-budgets',
  preserveWhitespaces: true,
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.rpt-form{max-width:640px;min-width:0}.rpt-form .ww-input,.rpt-form .ww-textarea,.rpt-form .ww-select{width:100%;max-width:100%;box-sizing:border-box}
    .rpt-meta{display:flex;flex-wrap:wrap;gap:var(--ww-s3);margin:0 0 var(--ww-s2)}td{overflow-wrap:anywhere}`],
  template: `
    <nav class="ww-crumbs" [attr.aria-label]="c.breadcrumb"><ol><li>{{ c.reports }}&ngsp;</li><li><a routerLink="/reports/kpi/targets">{{ rpt.library.targets }}</a>&ngsp;</li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      @if (allowed() && !formOpen()) {
        <div class="ww-actions"><button type="button" class="ww-btn ww-btn--primary" (click)="openForm()">{{ s.add }}</button></div>
      }
    </div>
    @if (allowed() === null) { <div class="ww-loading" role="status">{{ c.loading }}</div> }
    @else if (!allowed()) {
      <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
        <div><h2>{{ s.deniedTitle }}</h2><p>{{ s.deniedBody }}</p></div></div>
    } @else {
      @if (formOpen()) {
        <section class="ww-card" aria-labelledby="bud-form-h">
          <h2 id="bud-form-h">{{ s.formTitle }}</h2>
          <p class="ww-hint">{{ s.formHint }}</p>
          <form class="ww-form rpt-form" [attr.data-ww-form]="f.budget" novalidate (submit)="$event.preventDefault(); save()">
            @if (failure(); as fl) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ fl }}</p></div></div> }
            @let e = errs();
            <div class="ww-field" [class.is-invalid]="!!e['siteId']"><label for="bud-site">{{ s.site }} <span class="ww-req">{{ c.req }}</span></label>
              <select class="ww-select" id="bud-site" name="siteId" [value]="fSite()" (change)="fSite.set($any($event.target).value); drop('siteId')"
                [attr.aria-invalid]="e['siteId'] ? 'true' : null" [attr.aria-describedby]="e['siteId'] ? 'bud-site-e' : null">
                <option value="">{{ s.chooseSite }}</option>
                @for (st of sites(); track st.id) { <option [value]="st.id" [selected]="st.id === fSite()">{{ st.name }}</option> }
              </select>
              @if (e['siteId']) { <span class="ww-error" id="bud-site-e">{{ e['siteId'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="!!e['category']"><label for="bud-cat">{{ s.category }} <span class="ww-req">{{ c.req }}</span></label>
              <select class="ww-select" id="bud-cat" name="category" [value]="fCategory()" (change)="fCategory.set($any($event.target).value); drop('category')"
                [attr.aria-invalid]="e['category'] ? 'true' : null" [attr.aria-describedby]="e['category'] ? 'bud-cat-e' : null">
                <option value="">{{ s.chooseCategory }}</option>
                @for (k of categories; track k) { <option [value]="k" [selected]="k === fCategory()">{{ categoryWord(k) }}</option> }
              </select>
              @if (e['category']) { <span class="ww-error" id="bud-cat-e">{{ e['category'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="!!e['periodStart']"><label for="bud-period">{{ s.periodStart }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input" id="bud-period" type="month" name="periodStart" [value]="fMonth()" (input)="fMonth.set($any($event.target).value); drop('periodStart')"
                (change)="fMonth.set($any($event.target).value); drop('periodStart')"
                [attr.aria-invalid]="e['periodStart'] ? 'true' : null" [attr.aria-describedby]="e['periodStart'] ? 'bud-period-e' : null">
              @if (e['periodStart']) { <span class="ww-error" id="bud-period-e">{{ e['periodStart'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="!!e['amountUsd']"><label for="bud-amount">{{ s.amountField }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input" id="bud-amount" name="amountUsd" inputmode="decimal" autocomplete="off" [value]="fAmount()" (input)="fAmount.set($any($event.target).value); drop('amountUsd')"
                [attr.aria-invalid]="e['amountUsd'] ? 'true' : null" [attr.aria-describedby]="e['amountUsd'] ? 'bud-amount-e' : null">
              @if (e['amountUsd']) { <span class="ww-error" id="bud-amount-e">{{ e['amountUsd'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="!!e['note']"><label for="bud-note">{{ s.noteField }} <span class="ww-req">{{ c.opt }}</span></label>
              <textarea class="ww-textarea" id="bud-note" name="note" rows="2" maxlength="400" [value]="fNote()" (input)="fNote.set($any($event.target).value); drop('note')"
                [attr.aria-invalid]="e['note'] ? 'true' : null" [attr.aria-describedby]="e['note'] ? 'bud-note-e' : null"></textarea>
              @if (e['note']) { <span class="ww-error" id="bud-note-e">{{ e['note'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="!!e['reason']"><label for="bud-reason">{{ s.reasonField }} <span class="ww-req">{{ c.opt }}</span></label>
              <textarea class="ww-textarea" id="bud-reason" name="reason" rows="2" maxlength="300" [value]="fReason()" (input)="fReason.set($any($event.target).value); drop('reason')"
                [attr.aria-invalid]="e['reason'] ? 'true' : null" [attr.aria-describedby]="e['reason'] ? 'bud-reason-e bud-reason-h' : 'bud-reason-h'"></textarea>
              <span class="ww-hint" id="bud-reason-h">{{ s.reasonHint }}</span>
              @if (e['reason']) { <span class="ww-error" id="bud-reason-e">{{ e['reason'] }}</span> }</div>
            <div class="ww-formfoot">
              <button type="button" class="ww-btn" (click)="cancel()">{{ c.cancel }}</button>
              <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.save }}</button>
            </div>
          </form>
        </section>
      }
      @if (retiring(); as b) {
        <section class="ww-card" aria-labelledby="bud-retire-h">
          <h2 id="bud-retire-h">{{ retireTitle(b) }}</h2>
          <p class="ww-hint">{{ s.retireHint }}</p>
          <form class="ww-form rpt-form" [attr.data-ww-form]="f.budgetRetire" novalidate (submit)="$event.preventDefault(); retire()">
            @if (retireFailure(); as fl) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ fl }}</p></div></div> }
            <div class="ww-field" [class.is-invalid]="!!retireErr()"><label for="bud-retire-reason">{{ s.reason }} <span class="ww-req">{{ c.req }}</span></label>
              <textarea class="ww-textarea" id="bud-retire-reason" name="reason" rows="2" maxlength="300" [value]="retireReason()"
                (input)="retireReason.set($any($event.target).value); retireErr.set(null)"
                [attr.aria-invalid]="retireErr() ? 'true' : null" [attr.aria-describedby]="retireErr() ? 'bud-retire-e' : null"></textarea>
              @if (retireErr(); as re) { <span class="ww-error" id="bud-retire-e">{{ re }}</span> }</div>
            <div class="ww-formfoot">
              <button type="button" class="ww-btn" (click)="cancelRetire()">{{ c.cancel }}</button>
              <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.retireSubmit }}</button>
            </div>
          </form>
        </section>
      }
      <form class="ww-filters" role="search" [attr.aria-label]="s.filters" (submit)="$event.preventDefault()">
        <div class="ww-field"><label for="bud-f-site">{{ s.site }} <span class="ww-req">{{ c.req }}</span></label>
          <select class="ww-select" id="bud-f-site" name="siteId" [value]="allSites() ? '' : site()" (change)="pickSite($any($event.target).value)">
            <option value="" [selected]="allSites()">{{ s.allSites }}</option>
            @for (st of sites(); track st.id) { <option [value]="st.id" [selected]="!allSites() && st.id === site()">{{ st.name }}</option> }
          </select></div>
        <div class="ww-field"><label for="bud-f-view">{{ s.view }} <span class="ww-req">{{ c.opt }}</span></label>
          <select class="ww-select" id="bud-f-view" name="grain" [value]="grain()" (change)="grain.set($any($event.target).value); load()">
            @for (g of grains; track g) { <option [value]="g" [selected]="g === grain()">{{ s.views[g] }}</option> }
          </select></div>
        @if (grain() === 'month') {
          <div class="ww-field"><label for="bud-f-month">{{ s.month }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="bud-f-month" type="month" name="month" [value]="month()" (change)="setMonth($any($event.target).value)"></div>
        } @else {
          <div class="ww-field"><label for="bud-f-year">{{ s.year }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="bud-f-year" type="number" name="year" min="2000" step="1" [value]="year()" (change)="setYear($any($event.target).value)"></div>
        }
      </form>
      @if (!site() && !allSites()) { <div class="ww-empty"><h2>{{ s.noSite }}</h2></div> }
      @else if (error(); as e) { <ww-state [error]="e" [what]="s.what" [whatData]="s.what" (retry)="load()" /> }
      @else if (vs(); as v) {
        <div class="rpt-meta">
          <p class="ww-asof">{{ v.live ? s.live : asOf(v.computedAt) }}</p>
          @if (v.versionNo !== null && v.versionNo !== undefined) { <p class="ww-hint">{{ definitionText(v) }}</p> }
        </div>
        @if (v.notSetUp) {
          <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span>
            <div><h2>{{ s.notSetUpBanner }}</h2><p>{{ s.notSetUpBody }}</p></div></div>
        }
        @if (v.coverage) { <p class="ww-hint"><strong>{{ v.coverage }}</strong></p> }
        <div class="ww-tablewrap ww-tablewrap--scroll">
          <table class="ww-table">
            <caption>{{ caption(v) }}</caption>
            <thead><tr><th scope="col">{{ s.category }}</th><th scope="col" class="ww-r">{{ s.budget }}</th><th scope="col" class="ww-r">{{ s.actual }}</th>
              <th scope="col" class="ww-r">{{ s.variance }}</th><th scope="col" class="ww-r">{{ s.percent }}</th><th scope="col">{{ s.note }}</th></tr></thead>
            <tbody>
              @for (r of v.rows; track r.category) {
                <tr>
                  <td>{{ r.label }}</td>
                  <td class="ww-r">{{ budgetText(r) }}&ngsp;</td>
                  <td class="ww-r">{{ r.actualUsd !== null ? money(r.actualUsd) : s.notAvailable }}&ngsp;</td>
                  <td class="ww-r">{{ r.varianceUsd !== null ? money(r.varianceUsd) : c.none }}&ngsp;</td>
                  <td class="ww-r">{{ percentText(r) }}&ngsp;</td>
                  <td>{{ r.note ?? '' }}&ngsp;</td>
                </tr>
              }
            </tbody>
          </table>
        </div>
        @if (v.excludedOrders > 0) { <p class="ww-hint">{{ excludedText(v.excludedOrders) }}</p> }
        <p class="ww-hint">{{ s.varianceHint }}</p>
      } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }

      @if (site() || allSites()) {
        <section aria-labelledby="bud-lines-h">
          <h2 id="bud-lines-h">{{ s.lines }}</h2>
          @if (lines(); as list) {
            @if (!list.length) { <p class="ww-hint">{{ s.noLines }}</p> }
            @else {
              <div class="ww-tablewrap ww-tablewrap--scroll">
                <table class="ww-table">
                  <caption class="ww-sr">{{ s.linesCaption }}</caption>
                  <thead><tr><th scope="col">{{ s.category }}</th><th scope="col">{{ s.period }}</th><th scope="col" class="ww-r">{{ s.amount }}</th>
                    <th scope="col">{{ s.note }}</th><th scope="col">{{ s.setBy }}</th><th scope="col">{{ s.actions }}</th></tr></thead>
                  <tbody>
                    @for (b of list; track b.id) {
                      <tr>
                        <td>{{ categoryWord(b.category) }}&ngsp;</td>
                        <td>{{ b.periodStart.slice(0, 7) }}&ngsp;</td>
                        <td class="ww-r">{{ b.amountUsd !== null ? money(b.amountUsd) : s.notAvailable }}&ngsp;</td>
                        <td>{{ b.note ?? c.none }}&ngsp;</td>
                        <td>{{ b.setByName ?? c.none }}&ngsp;</td>
                        <td>@if (!allSites()) { <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="retireName(b)" (click)="openRetire(b)">{{ s.retire }}</button> }
                          @else { {{ b.siteName ?? c.none }} }&ngsp;</td>
                      </tr>
                    }
                  </tbody>
                </table>
              </div>
            }
          } @else if (linesError(); as le) { <ww-state [error]="le" [what]="s.what" (retry)="load()" /> }
          @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
        </section>
      }
    }
  `,
})
export class BudgetsPage implements OnInit {
  readonly rpt = rpt;
  readonly s = rpt.budgets;
  readonly c = rpt.common;
  readonly f = REPORTS_FORMS;
  readonly categories = CATEGORIES;
  readonly grains = ['month', 'year'];
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly toast = inject(Toast);
  private readonly session = inject(Session);
  private readonly access = inject(ReportsAccess);
  readonly dirty = inject(DirtyTracker);
  private readonly attempt = new OpAttempt();
  private readonly retireAttempt = new OpAttempt();
  private seq = 0;

  readonly allowed = signal<boolean | null>(null);
  readonly site = signal('');
  /** CO-R7-17 (K309/K310): the server's roll-up over the caller's sites (both reads without siteId); set-up and retire stay per site. */
  readonly allSites = signal(false);
  readonly grain = signal('month');
  readonly month = signal(new Date().toISOString().slice(0, 7));
  readonly year = signal(new Date().toISOString().slice(0, 4));
  readonly vs = signal<BudgetVsActual | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly lines = signal<ReportBudget[] | null>(null);
  readonly linesError = signal<ApiError | null>(null);

  readonly formOpen = signal(false);
  readonly fSite = signal('');
  readonly fCategory = signal('');
  readonly fMonth = signal('');
  readonly fAmount = signal('');
  readonly fNote = signal('');
  readonly fReason = signal('');
  readonly errs = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);

  readonly retiring = signal<ReportBudget | null>(null);
  readonly retireReason = signal('');
  readonly retireErr = signal<string | null>(null);
  readonly retireFailure = signal<string | null>(null);

  private readonly zone = computed(() => this.session.me()?.organization.defaultTimeZone ?? 'UTC');
  readonly sites = computed(() => this.session.me()?.sites ?? []);

  async ngOnInit(): Promise<void> {
    const ok = budgetsAllowed(await this.access.load());
    this.allowed.set(ok);
    if (!ok) return;
    const today = formatWhen(new Date().toISOString(), this.zone()).slice(0, 10); // the organization's date, not the browser's
    if (/^\d{4}-\d{2}-\d{2}$/.test(today)) {
      this.month.set(today.slice(0, 7));
      this.year.set(today.slice(0, 4));
    }
    this.site.set(this.sites()[0]?.id ?? '');
    await this.load();
  }

  /** The period of the filter: first and last day of the month, or the year. */
  private period(): { from: string; to: string; query: Record<string, string> } {
    if (this.grain() === 'year') {
      const y = this.year();
      return { from: `${y}-01-01`, to: `${y}-12-31`, query: { year: y } };
    }
    const [y, m] = this.month().split('-').map(Number);
    const last = new Date(Date.UTC(y, m, 0)).getUTCDate();
    return { from: `${this.month()}-01`, to: `${this.month()}-${String(last).padStart(2, '0')}`, query: { month: `${this.month()}-01` } };
  }

  async load(): Promise<void> {
    if (!this.allowed() || (!this.site() && !this.allSites())) return;
    const where: Record<string, string> = this.allSites() ? {} : { siteId: this.site() };
    const seq = ++this.seq;
    const p = this.period();
    this.error.set(null);
    this.linesError.set(null);
    this.vs.set(null);
    this.lines.set(null);
    const lines = this.api.get<ReportBudget[]>('/reports/budgets', { ...where, from: p.from, to: p.to }).then(
      (l) => { if (seq === this.seq) this.lines.set(Array.isArray(l) ? l.filter((b) => !b.retiredAt) : []); },
      (x) => {
        if (!(x instanceof ApiError)) throw x;
        if (seq === this.seq) this.linesError.set(x);
      },
    );
    try {
      const v = await this.api.get<BudgetVsActual>('/reports/budgets/vs-actual', { ...where, ...p.query });
      if (seq === this.seq) this.vs.set(v);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (seq === this.seq) this.error.set(x);
    }
    await lines;
  }

  /** The filter's site: '' is All sites (the server's roll-up label becomes the caption). */
  pickSite(v: string): void {
    this.allSites.set(!v);
    if (v) this.site.set(v);
    this.retiring.set(null);
    void this.load();
  }

  setMonth(v: string): void {
    if (!/^\d{4}-\d{2}$/.test(v)) return;
    this.month.set(v);
    void this.load();
  }

  setYear(v: string): void {
    if (!/^\d{4}$/.test(v)) return;
    this.year.set(v);
    void this.load();
  }

  money = (v: number) => formatMoney(v);
  categoryWord = (k: string) => this.s.categories[k] ?? k;
  asOf = (iso: string | null) => fmt(this.s.asOf, { when: formatWhen(iso, this.zone()) });
  definitionText = (v: BudgetVsActual) => fmt(this.s.definition, { n: v.versionNo ?? '', code: v.kpiCode ?? '' });
  caption = (v: BudgetVsActual) => fmt(this.s.caption, { site: v.siteName ?? '', from: v.periodStart, to: v.periodEnd });
  excludedText = (n: number) => fmt(this.s.excludedOrders, { n });
  retireName = (b: ReportBudget) => fmt(this.s.retireName, { category: this.categoryWord(b.category), period: b.periodStart.slice(0, 7) });
  retireTitle = (b: ReportBudget) => fmt(this.s.retireTitle, { category: this.categoryWord(b.category), period: b.periodStart.slice(0, 7) });

  /** The server's words for a missing budget; a figure only when the server gave one (zero budget is a value). */
  budgetText(r: BudgetVsActualRow): string {
    if (r.notSetUp) return this.s.notSetUp;
    if (r.noBudget) return this.s.noBudget;
    return r.budgetUsd !== null ? formatMoney(r.budgetUsd) : this.s.notAvailable;
  }

  percentText(r: BudgetVsActualRow): string {
    if (r.percentText) return r.percentText;
    return r.variancePct !== null && r.variancePct !== undefined ? formatPct(r.variancePct) : this.c.none;
  }

  // ------------------------------------------------------------------------------------------------ the budget form

  openForm(): void {
    if (!this.allowed()) return;
    this.retiring.set(null);
    this.fSite.set(this.allSites() ? '' : this.site());
    this.fCategory.set('');
    this.fMonth.set(this.grain() === 'month' ? this.month() : '');
    this.fAmount.set('');
    this.fNote.set('');
    this.fReason.set('');
    this.errs.set({});
    this.failure.set(null);
    this.formOpen.set(true);
    setTimeout(() => document.getElementById('bud-site')?.focus());
  }

  cancel(): void {
    this.dirty.clear(this.f.budget);
    this.formOpen.set(false);
  }

  drop(key: string): void {
    if (!(key in this.errs())) return;
    const next = { ...this.errs() };
    delete next[key];
    this.errs.set(next);
  }

  async save(): Promise<void> {
    if (this.busy()) return;
    const errs: Record<string, string> = {};
    if (!this.fSite()) errs['siteId'] = this.s.siteRequired;
    if (!this.fCategory()) errs['category'] = this.s.categoryRequired;
    if (!/^\d{4}-\d{2}/.test(this.fMonth())) errs['periodStart'] = this.s.periodRequired;
    const raw = this.fAmount().trim();
    const amount = Number(raw);
    if (raw === '' || !Number.isFinite(amount) || amount < 0) errs['amountUsd'] = this.s.amountInvalid;
    if (Object.keys(errs).length) {
      this.errs.set(errs);
      setTimeout(() => (document.querySelector(`form[data-ww-form="${this.f.budget}"] [aria-invalid="true"]`) as HTMLElement | null)?.focus());
      return;
    }
    const periodStart = `${this.fMonth().slice(0, 7)}-01`;
    const existing = (this.lines() ?? []).find((b) => b.siteId === this.fSite() && b.category === this.fCategory() && b.periodStart === periodStart);
    const body = {
      siteId: this.fSite(), periodStart, category: this.fCategory(), amountUsd: amount, note: this.fNote().trim() || null, reason: this.fReason().trim() || null,
      rowVersion: existing?.rowVersion ?? null,
    };
    this.busy.set(true);
    this.failure.set(null);
    try {
      await this.op.post<ReportBudget>('/reports/budgets', body, this.attempt.op(body));
      this.attempt.done();
      this.dirty.clear(this.f.budget);
      this.formOpen.set(false);
      this.toast.show(this.s.saved);
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      const fe = fieldErrors(x);
      const known = new Set(['siteId', 'periodStart', 'category', 'amountUsd', 'note', 'reason']);
      this.errs.set(Object.fromEntries(Object.entries(fe).filter(([k]) => known.has(k))));
      if (!Object.keys(fe).length || Object.keys(fe).some((k) => !known.has(k)) || x.status === 412) {
        const code = codeOf(x);
        const d = x.status === 412 ? this.c.conflict : detailOf(x, this.c.failed);
        this.failure.set(code ? `${d} (${code})` : d);
      }
    } finally {
      this.busy.set(false);
    }
  }

  // ------------------------------------------------------------------------------------------------ retire (never a delete)

  openRetire(b: ReportBudget): void {
    this.formOpen.set(false);
    this.retireReason.set('');
    this.retireErr.set(null);
    this.retireFailure.set(null);
    this.retiring.set(b);
    setTimeout(() => document.getElementById('bud-retire-reason')?.focus());
  }

  cancelRetire(): void {
    this.dirty.clear(this.f.budgetRetire);
    this.retiring.set(null);
  }

  async retire(): Promise<void> {
    const b = this.retiring();
    if (!b || this.busy()) return;
    const reason = this.retireReason().trim();
    if (!reason) {
      this.retireErr.set(this.c.reasonRequired);
      setTimeout(() => document.getElementById('bud-retire-reason')?.focus());
      return;
    }
    const body = { reason, rowVersion: b.rowVersion };
    this.busy.set(true);
    this.retireFailure.set(null);
    try {
      await this.op.post<ReportBudget>(`/reports/budgets/${encodeURIComponent(b.id)}/retire`, body, this.retireAttempt.op({ id: b.id, ...body }));
      this.retireAttempt.done();
      this.dirty.clear(this.f.budgetRetire);
      this.retiring.set(null);
      this.toast.show(this.s.retired);
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.retireAttempt.done(x);
      const fe = fieldErrors(x);
      if (fe['reason']) this.retireErr.set(fe['reason']);
      else {
        const code = codeOf(x);
        const d = x.status === 412 ? this.c.conflict : detailOf(x, this.c.failed);
        this.retireFailure.set(code ? `${d} (${code})` : d);
      }
    } finally {
      this.busy.set(false);
    }
  }
}
