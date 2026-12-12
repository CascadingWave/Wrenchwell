import { ChangeDetectionStrategy, ChangeDetectorRef, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { ReportsAccess } from '../../core/reports-access';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { WoDialog } from '../work-orders/dialog';
import { PM_KPI_DEFINITION_FORM } from './form-keys';
import {
  PmCycleFact, PmKpiDefinition, PmScheduleSummary, findingText, lateText, numOrNull, oneZone, outcomeText, problemErrors, refusalOf, skipText,
} from './pm-models';
import { pm } from './strings';

const OUTCOMES = ['open', 'completed', 'missed', 'skipped', 'cancelled', 'consolidated', 'suppressed'];
const COUNTS = ['excluded', 'not_completed', 'completed_if_survivor_on_time'];
/** KpiLiveView of pm.compliance (GET /reports/kpis/pm.compliance/live; Run 6 R2). */
interface PmLive { value?: number | null; numerator?: number | null; denominator?: number | null; reasonCode: string | null; versionNo: number; excludedText?: string | null }
type CountKey = 'countCancelled' | 'countSkipped' | 'countSuspended' | 'countConsolidated';

/**
 * scr-pm-compliance (/scheduling/pm/compliance; PLN-14 AC1-AC4, PMS-11 AC1, AC4): a read-only table over the cycle facts (one row per
 * cycle: due with the site zone, PM, asset, completed local date, result, on time or days late, work order, finding, the KPI definition
 * version the row was recorded under); missed, skipped and cancelled cycles are shown, never hidden. Filters ask the server (from, to,
 * outcome, pmScheduleId); "Regulated only" narrows the answer. The KPI definition panel shows the formula text and every version with its
 * effective date; "New definition version" (scheduling.administer, disabled with the reason otherwise) posts a new version, never an
 * edit. No percentage is computed here (Run 6) and the screen never calls a cycle "compliant" (spec 2 rule 9).
 */
@Component({
  selector: 'ww-pm-compliance',
  imports: [RouterLink, StateBanner, WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    .pc-sub{display:block;font-size:.875rem;color:var(--ww-mid)}
    .pc-formula{white-space:pre-line}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li><a routerLink="/scheduling/pm">{{ c.list }}</a></li><li aria-current="page">{{ s.crumb }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    <p class="ww-hint">{{ s.hint }}</p>
    @if (showLive()) {
      <section class="ww-card" aria-labelledby="pc-live-h">
        <h2 id="pc-live-h">{{ s.liveTitle }}</h2>
        @if (liveText(); as lt) { <p><strong>{{ lt }}</strong></p> }
        @if (live()?.excludedText; as ex) { <p class="ww-hint">{{ ex }}</p> }
        <p class="ww-hint">{{ s.liveNote }}</p>
        <p><a routerLink="/reports/compliance/cmp_pm">{{ s.reportLink }}</a></p>
      </section>
    }
    <form class="ww-filters" role="search" [attr.aria-label]="s.filtersLabel" (submit)="$event.preventDefault(); load()">
      <div class="ww-field"><label for="pc-from">{{ s.from }} <span class="ww-req">{{ c.opt }}</span></label>
        <input class="ww-input" id="pc-from" type="date" [value]="from()" (change)="from.set($any($event.target).value); load()" /></div>
      <div class="ww-field"><label for="pc-to">{{ s.to }} <span class="ww-req">{{ c.opt }}</span></label>
        <input class="ww-input" id="pc-to" type="date" [value]="to()" (change)="to.set($any($event.target).value); load()" /></div>
      <div class="ww-field"><label for="pc-res">{{ s.result }} <span class="ww-req">{{ c.opt }}</span></label>
        <select class="ww-select" id="pc-res" (change)="outcome.set($any($event.target).value); load()">
          <option value="" [selected]="!outcome()">{{ s.any }}</option>
          @for (o of outcomes; track o) { <option [value]="o" [selected]="outcome() === o">{{ outcomeText(o) }}</option> }
        </select></div>
      <div class="ww-field"><label for="pc-pm">{{ s.pm }} <span class="ww-req">{{ c.opt }}</span></label>
        <select class="ww-select" id="pc-pm" (change)="pmId.set($any($event.target).value); load()">
          <option value="" [selected]="!pmId()">{{ s.allPm }}</option>
          @for (p of pms(); track p.id) { <option [value]="p.id" [selected]="pmId() === p.id">{{ p.number }} {{ p.name }}</option> }
        </select></div>
      <div class="ww-check"><input type="checkbox" id="pc-reg" [checked]="regulatedOnly()" (change)="regulatedOnly.set($any($event.target).checked)" />
        <label for="pc-reg">{{ s.regulatedOnly }}</label></div>
    </form>
    @if (error(); as e) {
      @if (e.kind === 'denied') {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ s.deniedTitle }}</h2><p>{{ s.deniedBody }}</p></div></div>
      } @else { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    } @else if (rows(); as list) {
      @if (!list.length) {
        <div class="ww-empty"><h2>{{ s.empty }}</h2><p>{{ s.emptyBody }}</p></div>
      } @else {
        @let zone = zone$();
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ zone ? fmtZone(s.dueZone, zone) : s.due }}</th><th scope="col">{{ s.pm }}</th><th scope="col">{{ s.asset }}</th>
            <th scope="col">{{ s.completed }}</th><th scope="col">{{ s.result }}</th><th scope="col">{{ s.lateness }}</th><th scope="col">{{ s.order }}</th>
            <th scope="col">{{ s.finding }}</th><th scope="col">{{ s.kpi }}</th></tr></thead>
          <tbody>@for (f of list; track f.id) {
            <tr><td>{{ dated(f.dueLocalDate, f, zone) }}</td>
              <td><a class="ww-rec" [routerLink]="['/scheduling/pm', f.pmScheduleId]">{{ f.pmNumber }}</a> {{ f.pmName }}
                @if (f.regulated) { <span class="ww-chip ww-chip--warning">{{ s.regulated }}</span> }</td>
              <td>{{ f.assetLabel ?? c.dash }}</td>
              <td>{{ f.completedLocalDate ? dated(f.completedLocalDate, f, zone) : c.dash }}</td>
              <td>{{ outcomeText(f.outcome) }}@if (f.skipState && f.outcome !== 'skipped') { <span class="pc-sub">{{ skipText(f.skipState) }}</span> }</td>
              <td>{{ late(f) }}</td>
              <td>@if (f.workOrderId) { <a class="ww-rec" [routerLink]="['/work-orders', f.workOrderId]">{{ f.workOrderNumber }}</a> } @else { {{ c.dash }} }</td>
              <td>{{ finding(f.findingLevel) }}</td>
              <td>{{ f.kpiDefinitionVersion !== null && f.kpiDefinitionVersion !== undefined ? versionText(f.kpiDefinitionVersion) : c.dash }}</td></tr>
          }</tbody></table>
          <div class="ww-listfoot"><span role="status">{{ countText(list.length) }}</span>@if (zone) { <span>{{ fmtZone(s.zoneFoot, zone) }}</span> }</div></div>
      }
    } @else {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading">{{ s.loading }}</div></div>
    }

    <section class="ww-card" aria-labelledby="pc-kpi-h">
      <h2 id="pc-kpi-h">{{ s.kpiTitle }}</h2>
      <p class="ww-hint">{{ s.kpiIntro }}</p>
      @if (current(); as k) {
        <p><strong>{{ currentText(k) }}</strong></p>
        <p class="pc-formula">{{ k.formulaText }}</p>
      }
      @if (kpis().length) {
        <!-- a list, not a table: the facts table above is the one table of the page -->
        <h3>{{ s.historyCaption }}</h3>
        <ul class="pc-history">@for (k of kpisDesc(); track k.version) {
          <li><strong>{{ versionText(k.version) }}</strong>, {{ s.effective.toLowerCase() }} {{ k.effectiveFrom }}; {{ s.grace.toLowerCase() }} {{ graceText(k) }}
            <span class="pc-sub">{{ k.formulaText }}</span></li>
        }</ul>
      }
      <div class="ww-actions">
        @if (canAdminister) {
          <button type="button" class="ww-btn" (click)="openNew()">{{ s.newVersion }}</button>
        } @else {
          <button type="button" class="ww-btn" disabled aria-describedby="pc-new-why">{{ s.newVersion }}</button>
          <span class="ww-btn-why" id="pc-new-why">{{ s.newWhy }}</span>
        }
      </div>
    </section>

    @if (dialogOpen()) {
      <ww-wo-dialog [heading]="k.title" [intro]="k.note" (dismissed)="closeNew()">
        @if (kpiFailure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ k.failed }}</h2><p>{{ f }}</p></div></div> }
        <form class="ww-form" [attr.data-ww-form]="formKey" [attr.aria-label]="k.label" (submit)="$event.preventDefault(); saveNew()" novalidate>
          <div class="ww-field" [class.is-invalid]="!!kErr()['graceDaysRegulated']"><label for="pk-gr">{{ k.graceReg }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="pk-gr" type="number" min="0" step="1" [value]="draft()['graceDaysRegulated']" (input)="patch('graceDaysRegulated', $any($event.target).value)"
              [attr.aria-invalid]="kErr()['graceDaysRegulated'] ? 'true' : null" aria-describedby="pk-gr-e" />
            @if (kErr()['graceDaysRegulated']) { <span class="ww-error" id="pk-gr-e">{{ kErr()['graceDaysRegulated'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="!!kErr()['graceDaysNonRegulated']"><label for="pk-go">{{ k.graceOther }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="pk-go" type="number" min="0" step="1" [value]="draft()['graceDaysNonRegulated']" (input)="patch('graceDaysNonRegulated', $any($event.target).value)"
              [attr.aria-invalid]="kErr()['graceDaysNonRegulated'] ? 'true' : null" aria-describedby="pk-go-e" />
            @if (kErr()['graceDaysNonRegulated']) { <span class="ww-error" id="pk-go-e">{{ kErr()['graceDaysNonRegulated'] }}</span> }</div>
          @for (ck of countKeys; track ck) {
            <div class="ww-field" [class.is-invalid]="!!kErr()[ck]"><label [for]="'pk-' + ck">{{ countLabel(ck) }} <span class="ww-req">{{ c.req }}</span></label>
              <select class="ww-select" [id]="'pk-' + ck" (change)="patch(ck, $any($event.target).value)" [attr.aria-invalid]="kErr()[ck] ? 'true' : null" [attr.aria-describedby]="'pk-' + ck + '-e'">
                @for (o of counts; track o) { <option [value]="o" [selected]="draft()[ck] === o">{{ countText2(o) }}</option> }
              </select>
              @if (kErr()[ck]) { <span class="ww-error" [id]="'pk-' + ck + '-e'">{{ kErr()[ck] }}</span> }</div>
          }
          <div class="ww-field" [class.is-invalid]="!!kErr()['effectiveFrom']"><label for="pk-eff">{{ k.effective }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="pk-eff" type="date" [value]="draft()['effectiveFrom']" (input)="patch('effectiveFrom', $any($event.target).value)" (change)="patch('effectiveFrom', $any($event.target).value)"
              [attr.aria-invalid]="kErr()['effectiveFrom'] ? 'true' : null" aria-describedby="pk-eff-e" />
            @if (kErr()['effectiveFrom']) { <span class="ww-error" id="pk-eff-e">{{ kErr()['effectiveFrom'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="!!kErr()['reason']"><label for="pk-why">{{ k.reason }} <span class="ww-req">{{ c.opt }}</span></label>
            <textarea class="ww-textarea" id="pk-why" rows="2" maxlength="1000" [value]="draft()['reason']" (input)="patch('reason', $any($event.target).value)"
              [attr.aria-invalid]="kErr()['reason'] ? 'true' : null" aria-describedby="pk-why-e"></textarea>
            @if (kErr()['reason']) { <span class="ww-error" id="pk-why-e">{{ kErr()['reason'] }}</span> }</div>
          <div class="ww-formfoot">
            <button class="ww-btn ww-btn--primary" type="submit" [disabled]="saving()">{{ k.save }}</button>
            <button class="ww-btn" type="button" (click)="closeNew()">{{ c.cancel }}</button>
          </div>
        </form>
      </ww-wo-dialog>
    }
  `,
})
export class PmCompliance implements OnInit {
  readonly s = pm.comp;
  readonly k = pm.kpi;
  readonly c = pm.common;
  readonly outcomes = OUTCOMES;
  readonly counts = COUNTS;
  readonly countKeys: CountKey[] = ['countCancelled', 'countSkipped', 'countSuspended', 'countConsolidated'];
  readonly formKey = PM_KPI_DEFINITION_FORM;
  private readonly api = inject(Api);
  private readonly title = inject(Title);
  private readonly toast = inject(Toast);
  private readonly dirty = inject(DirtyTracker);
  private readonly cdr = inject(ChangeDetectorRef);
  private readonly reportsAccess = inject(ReportsAccess);
  readonly canAdminister = inject(Session).can('scheduling.administer');

  readonly from = signal('');
  readonly to = signal('');
  readonly outcome = signal('');
  readonly pmId = signal('');
  readonly regulatedOnly = signal(false);
  readonly items = signal<PmCycleFact[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly pms = signal<PmScheduleSummary[]>([]);
  readonly kpis = signal<PmKpiDefinition[]>([]);
  readonly kpisDesc = computed(() => [...this.kpis()].sort((a, b) => b.version - a.version));
  readonly current = computed(() => this.kpisDesc()[0] ?? null);
  readonly rows = computed(() => {
    const list = this.items();
    return list ? list.filter((f) => !this.regulatedOnly() || f.regulated) : null;
  });
  readonly zone$ = computed(() => oneZone((this.items() ?? []).map((f) => f.siteTzId)));

  /** Run 6 R2b: the reports module's live pm.compliance (only on the server's catalog decision; no request without reports.view). */
  readonly showLive = signal(false);
  readonly live = signal<PmLive | null>(null);
  /** The server's percentage with one decimal, its numerator and denominator and version; a missing value is a word, never 0. */
  readonly liveText = computed(() => {
    const l = this.live();
    if (!l) return null;
    if (typeof l.value === 'number') {
      const percent = `${new Intl.NumberFormat('en-US', { minimumFractionDigits: 1, maximumFractionDigits: 1 }).format(l.value)}%`;
      return fmt(this.s.livePercent, { percent, num: l.numerator ?? '-', den: l.denominator ?? '-', version: l.versionNo });
    }
    return fmt(this.s.liveNoValue, { reason: this.s.liveReasons[l.reasonCode ?? 'no_data'] ?? this.s.liveReasons['no_data'] });
  });

  readonly dialogOpen = signal(false);
  readonly draft = signal<Record<string, string>>({});
  readonly kErr = signal<Record<string, string>>({});
  readonly kpiFailure = signal<string | null>(null);
  readonly saving = signal(false);
  private seq = 0;

  outcomeText = outcomeText;
  skipText = skipText;
  late = lateText;
  finding = findingText;
  fmtZone = (t: string, zone: string) => fmt(t, { zone });
  versionText = (n: number) => fmt(this.s.version, { version: n });
  countText = (n: number) => (n === 1 ? this.s.countOne : fmt(this.s.count, { count: n }));
  currentText = (k: PmKpiDefinition) => fmt(this.s.current, { version: k.version, date: k.effectiveFrom });
  graceText = (k: PmKpiDefinition) => fmt(this.s.graceText, { reg: k.graceDaysRegulated, other: k.graceDaysNonRegulated });
  countLabel = (ck: CountKey) => this.k[ck];
  countText2 = (o: string) => this.k.counts[o] ?? o;
  /** A site-local date with its zone label (in the cell when the rows carry several zones). */
  dated = (d: string, f: PmCycleFact, zone: string | null) => (zone ? d : `${d} ${f.siteTzId}`);

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    void this.load();
    void this.loadKpis();
    void this.loadLive();
    this.api.get<{ items: PmScheduleSummary[] }>('/scheduling/pm').then((r) => this.pms.set(r.items ?? []), () => this.pms.set([]));
  }

  async load(): Promise<void> {
    const mine = ++this.seq;
    this.error.set(null);
    try {
      const r = await this.api.get<{ items: PmCycleFact[] }>('/scheduling/pm/cycles', {
        pmScheduleId: this.pmId() || null, from: this.from() || null, to: this.to() || null, outcome: this.outcome() || null,
      });
      if (mine === this.seq) this.items.set(r.items ?? []);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (mine === this.seq) this.error.set(x);
    }
  }

  async loadKpis(): Promise<void> {
    try {
      this.kpis.set((await this.api.get<{ items: PmKpiDefinition[] }>('/scheduling/pm/kpi-definitions')).items ?? []);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.kpis.set([]);
    }
  }

  async loadLive(): Promise<void> {
    const access = await this.reportsAccess.load();
    if (!access?.catalog) return;
    this.showLive.set(true);
    try {
      this.live.set(await this.api.get<PmLive>('/reports/kpis/pm.compliance/live'));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.live.set(null); // a refusal shows no figure (never 0); the link to the report stays
    }
  }

  openNew(): void {
    if (!this.canAdminister) return;
    const k = this.current();
    this.draft.set({
      graceDaysRegulated: String(k?.graceDaysRegulated ?? ''), graceDaysNonRegulated: String(k?.graceDaysNonRegulated ?? ''),
      countCancelled: k?.countCancelled ?? COUNTS[1], countSkipped: k?.countSkipped ?? COUNTS[0], countSuspended: k?.countSuspended ?? COUNTS[0],
      countConsolidated: k?.countConsolidated ?? COUNTS[2], effectiveFrom: '', reason: '',
    });
    this.kErr.set({});
    this.kpiFailure.set(null);
    this.dialogOpen.set(true);
    this.cdr.detectChanges();
  }

  patch(key: string, value: string): void {
    this.draft.update((d) => ({ ...d, [key]: value }));
  }

  closeNew(): void {
    this.dirty.clear(this.formKey);
    this.dialogOpen.set(false);
  }

  async saveNew(): Promise<void> {
    if (this.saving()) return;
    const d = this.draft();
    const e: Record<string, string> = {};
    for (const key of ['graceDaysRegulated', 'graceDaysNonRegulated']) if (numOrNull(d[key]) === null) e[key] = this.k.required;
    if (!d['effectiveFrom']) e['effectiveFrom'] = this.k.required;
    this.kErr.set(e);
    if (Object.keys(e).length) return;
    this.saving.set(true);
    this.kpiFailure.set(null);
    try {
      const saved = await this.api.post<PmKpiDefinition>('/scheduling/pm/kpi-definitions', {
        graceDaysRegulated: numOrNull(d['graceDaysRegulated']), graceDaysNonRegulated: numOrNull(d['graceDaysNonRegulated']),
        countCancelled: d['countCancelled'], countSkipped: d['countSkipped'], countSuspended: d['countSuspended'], countConsolidated: d['countConsolidated'],
        effectiveFrom: d['effectiveFrom'], reason: d['reason']?.trim() || null,
      });
      this.closeNew();
      this.toast.show(fmt(this.k.saved, { version: saved.version }));
      await this.loadKpis();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const fe = problemErrors(x);
      if (Object.keys(fe).length) this.kErr.set(fe);
      else this.kpiFailure.set(refusalOf(x).detail || x.message || this.k.failed);
    } finally {
      this.saving.set(false);
    }
  }
}
