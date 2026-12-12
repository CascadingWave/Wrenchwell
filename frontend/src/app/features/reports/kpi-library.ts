import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { StateBanner } from '../../shell/ui';
import { RagStatus } from './rag-status';
import { ReportsAccess } from './reports-access';
import { KpiListItem, budgetsAllowed, directionWord, familyWord, formatValue, formatWhen, unitWord } from './reports-models';
import { rpt } from './reports-strings';

/**
 * scr-kpi-library (/reports/kpi; RPT-08-AC1, RPT-14-AC2, RPT-05-AC3, R1.7): every KPI with its version in force, direction, any draft awaiting
 * approval, its target status (the server's ragText) and the latest value. A KPI without a calculator says "Definition only, not yet computed";
 * a cost KPI without cost access says "Not available for your role" (restricted wins); neither is ever shown as 0. Search, family and the
 * pending filter work on the one list the server returned (GET /reports/kpis).
 */
@Component({
  selector: 'ww-kpi-library',
  imports: [RouterLink, StateBanner, RagStatus],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.rpt-links{display:flex;gap:var(--ww-s2);flex-wrap:wrap}.rpt-pend{white-space:nowrap}.rpt-line{display:block}`],
  template: `
    <nav class="ww-crumbs" [attr.aria-label]="c.breadcrumb"><ol><li>{{ c.reports }}</li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      <div class="ww-actions"><a class="ww-btn" routerLink="/reports/kpi/settings">{{ s.settings }}</a><a class="ww-btn" routerLink="/reports/kpi/targets">{{ s.targets }}</a>
        @if (budgets()) { <a class="ww-btn" routerLink="/reports/budgets">{{ s.budgets }}</a> }</div>
    </div>
    @if (costHidden()) {
      <div class="ww-banner ww-banner--locked" role="note"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span><div><p><strong>{{ s.costHiddenTitle }}</strong></p><p>{{ s.costHiddenBody }}</p></div></div>
    }
    <form class="ww-filters" role="search" [attr.aria-label]="s.filters" (submit)="$event.preventDefault()">
      <div class="ww-field ww-search"><label for="kpi-q">{{ s.search }} <span class="ww-req">{{ c.opt }}</span></label>
        <input class="ww-input" id="kpi-q" type="search" name="q" autocomplete="off" [value]="q()" (input)="q.set($any($event.target).value)"></div>
      <div class="ww-field"><label for="kpi-fam">{{ s.family }} <span class="ww-req">{{ c.opt }}</span></label>
        <select class="ww-select" id="kpi-fam" name="family" [value]="family()" (change)="family.set($any($event.target).value)">
          <option value="">{{ s.allFamilies }}</option>
          @for (f of families(); track f) { <option [value]="f" [selected]="f === family()">{{ famWord(f) }}</option> }
        </select></div>
      <div class="ww-field"><button type="button" class="ww-btn" [attr.aria-pressed]="pendingOnly()" (click)="pendingOnly.set(!pendingOnly())">{{ pendingLabel() }}</button></div>
    </form>
    @if (error(); as e) { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    @else if (rows() === null) { <div class="ww-loading" role="status">{{ c.loading }}</div> }
    @else if (rows()!.length === 0) {
      <div class="ww-empty"><h2>{{ s.empty }}</h2><p>{{ s.emptyBody }}</p></div>
    } @else if (shown().length === 0) {
      <div class="ww-empty"><h2>{{ s.noMatch }}</h2><p>{{ s.noMatchBody }}</p><button type="button" class="ww-btn" (click)="clear()">{{ s.clear }}</button></div>
    } @else {
      <div class="ww-tablewrap">
        <table class="ww-table">
          <caption>{{ s.caption }}</caption>
          <thead><tr>
            <th scope="col">{{ s.code }}</th><th scope="col">{{ s.kpi }}</th><th scope="col">{{ s.family }}</th><th scope="col">{{ s.unit }}</th>
            <th scope="col">{{ s.direction }}</th><th scope="col">{{ s.inForce }}</th><th scope="col">{{ s.effective }}</th><th scope="col">{{ s.pendingCol }}</th>
            <th scope="col">{{ s.target }}</th><th scope="col">{{ s.value }}</th><th scope="col">{{ s.links }}</th>
          </tr></thead>
          <tbody>
            @for (k of shown(); track k.code) {
              <tr>
                <td>{{ k.code }}&ngsp;</td>
                <td class="ww-rec">{{ k.name }}&ngsp;</td>
                <td>{{ famWord(k.family) }}&ngsp;</td>
                <td>{{ unit(k.unit) }}&ngsp;</td>
                <td>{{ dir(k.direction) }}&ngsp;</td>
                <td>{{ k.current ? 'v' + k.current.versionNo : c.none }}&ngsp;</td>
                <td>{{ k.current?.effectiveFrom ?? c.none }}&ngsp;</td>
                <td class="rpt-pend">{{ k.pendingDraft ? pendingText(k.pendingDraft.versionNo) : c.none }}&ngsp;</td>
                <td>
                  @if (k.target; as t) {
                    @if (t.ragText) { <ww-rpt-rag [rag]="t.rag" [text]="t.ragText" /> } @else { {{ targetText(t.value, k.unit) }} }
                  } @else { {{ c.noTarget }} }
                &ngsp;</td>
                <td>&ngsp;{{ valueText(k) }}&ngsp;
                  @if (extras(k); as x) {
                    @if (x.mixed) { <span class="ww-hint rpt-line">{{ s.mixedRules }}</span>&ngsp; }
                    @if (x.excluded) { <span class="ww-hint rpt-line">{{ x.excluded }}</span>&ngsp; }
                    @if (x.marker) { <span class="ww-hint rpt-line">{{ x.marker }}</span>&ngsp; }
                  }</td>
                <td><span class="rpt-links">
                  <a [routerLink]="['/reports/kpi', k.code, 'versions']">{{ s.versions }}</a>
                  <a [routerLink]="['/reports/kpi', k.code, 'trend']">{{ s.trend }}</a>
                </span>&ngsp;</td>
              </tr>
            }
          </tbody>
        </table>
      </div>
      <p class="ww-hint">{{ countText() }} {{ zoneText() }}</p>
    }
  `,
})
export class KpiLibraryPage implements OnInit {
  readonly s = rpt.library;
  readonly c = rpt.common;
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly access = inject(ReportsAccess);

  readonly rows = signal<KpiListItem[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly q = signal('');
  readonly family = signal('');
  readonly pendingOnly = signal(false);

  private readonly zone = computed(() => this.session.me()?.organization.defaultTimeZone ?? 'UTC');
  readonly costHidden = computed(() => this.access.view()?.viewCosts === 'none');
  /** K304: the Budgets link only on the server's budgets decision (reports.administer AND cost access). */
  readonly budgets = computed(() => budgetsAllowed(this.access.view()));
  readonly families = computed(() => [...new Set([...Object.keys(rpt.families), ...(this.rows() ?? []).map((k) => k.family)])]);
  readonly pendingLabel = computed(() => fmt(this.s.pending, { count: (this.rows() ?? []).filter((k) => !!k.pendingDraft).length }));
  readonly shown = computed(() => {
    const q = this.q().trim().toLowerCase();
    return (this.rows() ?? []).filter((k) =>
      (!q || k.name.toLowerCase().includes(q) || k.code.toLowerCase().includes(q)) && (!this.family() || k.family === this.family()) && (!this.pendingOnly() || !!k.pendingDraft));
  });
  readonly countText = computed(() => fmt(this.s.count, { count: this.shown().length }));
  readonly zoneText = computed(() => fmt(this.c.zoneNote, { zone: this.zone() }));

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      this.rows.set(await this.api.get<KpiListItem[]>('/reports/kpis'));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.error.set(x);
    }
  }

  clear(): void {
    this.q.set('');
    this.family.set('');
    this.pendingOnly.set(false);
  }

  famWord = (f: string) => familyWord(f);
  unit = (u: string) => unitWord(u);
  dir = (d: string) => directionWord(d);
  pendingText = (n: number) => fmt(this.s.pendingDraft, { n });
  targetText = (v: number, unit: string) => fmt(this.s.targetValue, { value: formatValue(v, unit) });

  /**
   * Run 6 R2 (RPT-08-AC6, AC4): beside a shown value (or its no-data word) the server's excluded line verbatim, the mixed-rules words when the
   * roll-up spans definition versions, and the marker "Definition vN from <date>" of the version the value was computed with. Nothing for a
   * restricted or definition-only KPI.
   */
  extras(k: KpiListItem): { mixed: boolean; excluded: string | null; marker: string | null } | null {
    const l = k.latest;
    const text = this.valueText(k);
    if (!l || text === this.c.notAvailable || text === this.c.definitionOnly) return null;
    const date = k.current && k.current.versionNo === l.versionNo ? k.current.effectiveFrom : null;
    const marker = l.versionNo ? (date ? fmt(this.s.marker, { n: l.versionNo, date }) : fmt(this.s.markerNoDate, { n: l.versionNo })) : null;
    return { mixed: l.mixedRules === true, excluded: l.excludedText || null, marker };
  }

  /** Restricted wins over definition-only; a missing figure is a word, never 0. */
  valueText(k: KpiListItem): string {
    const l = k.latest;
    if ((k.needsCost && this.access.view()?.viewCosts !== 'all' && (!l || l.value === undefined)) || l?.reasonCode === 'restricted') return this.c.notAvailable;
    if (!k.computed) return this.c.definitionOnly;
    if (!l) return this.s.noValue;
    if (l.value === undefined || l.value === null) return rpt.trend.reasons[l.reasonCode ?? 'no_data'] ?? this.c.noData;
    return `${formatValue(l.value, k.unit)} (${fmt(this.s.asOf, { when: formatWhen(l.asOf, this.zone()) })})`;
  }
}
