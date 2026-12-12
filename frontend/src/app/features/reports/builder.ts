import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { OpApi } from '../work-orders/op-api';
import { canAuthor } from './dashboards';
import { ReportResult } from './report-table';
import { ReportsAccess } from './reports-access';
import { OpAttempt, REPORTS_FORMS, ReportRun, codeOf, detailOf, fieldErrors } from './reports-models';
import { DatasetColumn, DatasetView, FilterSpec, ReportSpecBody, SavedReport, cellText } from './reports-r3';
import { rpt } from './reports-strings';

const NUMERIC = new Set(['int', 'num', 'number', 'usd', 'money', 'percent', 'hours', 'days']);

/**
 * scr-rpt-builder "Report builder" (/reports/builder; RPT-02-AC1..AC6, AC9; orchestrator R3 ruling: an allow-listed composer, no SQL text).
 * Every choice comes from the SERVER allow-list GET /reports/datasets: the dataset select, the column checkboxes, the filter column and its
 * operators, enum values, the group-by column and the measure. A cost column the caller may not see is absent and the server's hidden count
 * is stated. Run report posts the spec { dataset, columns, filters, sort, groupBy, aggregates } (codes only) to /reports/builder/run; a
 * refusal is shown at its field. Save report (a dialog) posts { name, description, dataset, spec } to /reports/saved with
 * X-Client-Operation-Id; sharing is done on Saved reports.
 */
@Component({
  selector: 'ww-rpt-builder',
  imports: [RouterLink, StateBanner, ReportResult],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.rpt-form{min-width:0}.rpt-form .ww-input,.rpt-form .ww-select{width:100%;max-width:420px;box-sizing:border-box}
    fieldset{border:0;padding:0;margin:0 0 var(--ww-s3);min-width:0}
    .rpt-checks{list-style:none;margin:0;padding:0;display:grid;grid-template-columns:repeat(auto-fill,minmax(min(100%,220px),1fr));gap:var(--ww-s1)}
    .rpt-row{display:flex;flex-wrap:wrap;gap:var(--ww-s3);align-items:flex-end}.rpt-row>.ww-field{min-width:0;flex:1 1 180px}
    .rpt-flist{list-style:none;margin:0 0 var(--ww-s2);padding:0;display:grid;gap:var(--ww-s1)}`],
  template: `
    <nav class="ww-crumbs" [attr.aria-label]="c.breadcrumb"><ol><li>{{ c.reports }}&ngsp;</li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    @if (!canCreate()) {
      <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span><div><p>{{ s.readOnly }}</p></div></div>
    } @else if (loadError(); as e) { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    @else if (datasets()) {
      <form class="ww-form rpt-form" [attr.data-ww-form]="f.builder" novalidate (submit)="$event.preventDefault(); runReport()">
        @if (failure(); as fl) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ fl }}</p></div></div> }
        @let e = errs();
        <div class="ww-field" [class.is-invalid]="!!e['dataset']"><label for="rb-ds">{{ s.dataset }} <span class="ww-req">{{ c.req }}</span></label>
          <select class="ww-select" id="rb-ds" name="dataset" [value]="ds()" (change)="chooseDataset($any($event.target).value)"
            [attr.aria-invalid]="e['dataset'] ? 'true' : null" [attr.aria-describedby]="e['dataset'] ? 'rb-ds-e' : 'rb-ds-h'">
            <option value="">{{ s.chooseDataset }}</option>
            @for (d of datasets(); track d.code) { <option [value]="d.code" [selected]="d.code === ds()">{{ d.title }}</option> }
          </select>
          <span class="ww-hint" id="rb-ds-h">{{ s.datasetHint }}</span>
          @if (e['dataset']) { <span class="ww-error" id="rb-ds-e">{{ e['dataset'] }}</span> }</div>
        @if (dataset(); as d) {
          @if (d.hiddenColumns > 0) { <p class="ww-hint">{{ hiddenText(d.hiddenColumns) }}</p> }
          <fieldset [attr.aria-describedby]="e['columns'] ? 'rb-cols-e' : null">
            <legend>{{ s.columns }}</legend>
            <ul class="rpt-checks">
              @for (col of d.columns; track col.code) {
                <li><label><input type="checkbox" name="columns" [value]="col.code" [checked]="cols().has(col.code)" (change)="flipColumn(col.code)"> {{ col.label }}</label></li>
              }
            </ul>
            @if (e['columns']) { <span class="ww-error" id="rb-cols-e" role="alert">{{ e['columns'] }}</span> }
          </fieldset>
          <fieldset [attr.aria-describedby]="e['filters'] ? 'rb-f-e' : null">
            <legend>{{ s.filters }}</legend>
            @if (filters().length) {
              <ul class="rpt-flist">
                @for (x of filters(); track $index; let i = $index) {
                  <li>{{ filterText(x) }} <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="removeName(x)" (click)="removeFilter(i)">{{ s.remove }}</button></li>
                }
              </ul>
            } @else { <p class="ww-hint">{{ s.noFilters }}</p> }
            <div class="rpt-row">
              <div class="ww-field"><label for="rb-fc">{{ s.column }}</label>
                <select class="ww-select" id="rb-fc" name="filterColumn" [value]="fCol()" (change)="chooseFilterColumn($any($event.target).value)">
                  <option value="">{{ s.chooseColumn }}</option>
                  @for (col of d.columns; track col.code) { <option [value]="col.code" [selected]="col.code === fCol()">{{ col.label }}</option> }
                </select></div>
              <div class="ww-field"><label for="rb-fo">{{ s.operator }}</label>
                <select class="ww-select" id="rb-fo" name="filterOperator" [value]="fOp()" (change)="fOp.set($any($event.target).value); fVal.set(''); fVal2.set('')">
                  <option value="">{{ s.chooseOperator }}</option>
                  @for (op of operators(); track op) { <option [value]="op" [selected]="op === fOp()">{{ opWord(op) }}</option> }
                </select></div>
              <div class="ww-field"><label for="rb-fv">{{ s.value }}</label>
                @if (filterColumn()?.values?.length && fOp() !== 'in') {
                  <select class="ww-select" id="rb-fv" name="filterValue" [value]="fVal()" (change)="fVal.set($any($event.target).value)">
                    <option value="">{{ s.chooseValue }}</option>
                    @for (v of filterColumn()!.values!; track v) { <option [value]="v" [selected]="v === fVal()">{{ v }}</option> }
                  </select>
                } @else {
                  <input class="ww-input" id="rb-fv" name="filterValue" [type]="inputType()" [value]="fVal()" (input)="fVal.set($any($event.target).value)"
                    [attr.aria-describedby]="fOp() === 'in' ? 'rb-fv-h' : null">
                  @if (fOp() === 'in') { <span class="ww-hint" id="rb-fv-h">{{ s.inHint }}</span> }
                }</div>
              @if (fOp() === 'between') {
                <div class="ww-field"><label for="rb-fv2">{{ s.valueTo }}</label>
                  <input class="ww-input" id="rb-fv2" name="filterValueTo" [type]="inputType()" [value]="fVal2()" (input)="fVal2.set($any($event.target).value)"></div>
              }
              <div class="ww-field"><button type="button" class="ww-btn" (click)="addFilter()">{{ s.addFilter }}</button></div>
            </div>
            @if (filterErr(); as fe) { <span class="ww-error" role="alert">{{ fe }}</span> }
            @if (e['filters']) { <span class="ww-error" id="rb-f-e">{{ e['filters'] }}</span> }
          </fieldset>
          <div class="rpt-row">
            <div class="ww-field" [class.is-invalid]="!!e['groupBy']"><label for="rb-gb">{{ s.groupBy }} <span class="ww-req">{{ c.opt }}</span></label>
              <select class="ww-select" id="rb-gb" name="groupBy" [value]="groupBy()" (change)="groupBy.set($any($event.target).value)"
                [attr.aria-describedby]="e['groupBy'] ? 'rb-gb-e' : null">
                <option value="">{{ s.none }}</option>
                @for (col of d.columns; track col.code) { <option [value]="col.code" [selected]="col.code === groupBy()">{{ col.label }}</option> }
              </select>
              @if (e['groupBy']) { <span class="ww-error" id="rb-gb-e">{{ e['groupBy'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="!!e['aggregates']"><label for="rb-m">{{ s.measure }} <span class="ww-req">{{ c.opt }}</span></label>
              <select class="ww-select" id="rb-m" name="measure" [value]="measure()" (change)="measure.set($any($event.target).value)"
                [attr.aria-describedby]="e['aggregates'] ? 'rb-m-e' : null">
                <option value="">{{ s.measureNone }}</option>
                <option value="count" [selected]="measure() === 'count'">{{ s.count }}</option>
                @for (col of numericColumns(); track col.code) {
                  <option [value]="'sum:' + col.code" [selected]="measure() === 'sum:' + col.code">{{ sumWord(col) }}</option>
                  <option [value]="'avg:' + col.code" [selected]="measure() === 'avg:' + col.code">{{ avgWord(col) }}</option>
                }
              </select>
              @if (e['aggregates']) { <span class="ww-error" id="rb-m-e">{{ e['aggregates'] }}</span> }</div>
          </div>
        }
        <div class="ww-formfoot">
          <button type="button" class="ww-btn" (click)="cancel()">{{ c.cancel }}</button>
          <button type="button" class="ww-btn" [disabled]="busy()" (click)="openSave()">{{ s.save }}</button>
          <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.run }}</button>
        </div>
      </form>
      @if (saveOpen()) {
        <section class="ww-card" role="dialog" aria-modal="false" aria-labelledby="rb-save-h">
          <h2 id="rb-save-h">{{ s.saveTitle }}</h2>
          @if (saveFailure(); as fl) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ fl }}</p></div></div> }
          @let se = saveErrs();
          <div class="ww-field" [class.is-invalid]="!!se['name']"><label for="rb-sn">{{ s.name }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="rb-sn" name="name" maxlength="120" [value]="saveName()" (input)="saveName.set($any($event.target).value)"
              [attr.aria-invalid]="se['name'] ? 'true' : null" [attr.aria-describedby]="se['name'] ? 'rb-sn-e' : null">
            @if (se['name']) { <span class="ww-error" id="rb-sn-e">{{ se['name'] }}</span> }</div>
          <div class="ww-field"><label for="rb-sd">{{ s.description }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" id="rb-sd" name="description" maxlength="500" [value]="saveDesc()" (input)="saveDesc.set($any($event.target).value)"></div>
          <div class="ww-formfoot">
            <button type="button" class="ww-btn" (click)="saveOpen.set(false)">{{ c.cancel }}</button>
            <button type="button" class="ww-btn ww-btn--primary" [disabled]="busy()" (click)="save()">{{ s.save }}</button>
          </div>
        </section>
      }
      @if (savedNotice()) { <p class="ww-hint" role="status">{{ s.savedNotice }} <a routerLink="/reports/saved">{{ s.openSaved }}</a></p> }
      @if (result(); as r) {
        <section aria-labelledby="rb-res-h">
          <h2 id="rb-res-h">{{ s.result }}</h2>
          <p class="ww-asof">&ngsp;{{ r.live ? v.live : v.snapshot }}&ngsp;</p>
          <ww-rpt-result [run]="r" />
        </section>
      }
    } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class ReportBuilderPage implements OnInit {
  readonly s = rpt.builder;
  readonly v = rpt.viewer;
  readonly c = rpt.common;
  readonly f = REPORTS_FORMS;
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly toast = inject(Toast);
  private readonly session = inject(Session);
  private readonly access = inject(ReportsAccess);
  readonly dirty = inject(DirtyTracker);
  private readonly saveAttempt = new OpAttempt();

  readonly datasets = signal<DatasetView[] | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly ds = signal('');
  readonly cols = signal(new Set<string>());
  readonly filters = signal<FilterSpec[]>([]);
  readonly fCol = signal('');
  readonly fOp = signal('');
  readonly fVal = signal('');
  readonly fVal2 = signal('');
  readonly filterErr = signal<string | null>(null);
  readonly groupBy = signal('');
  readonly measure = signal('');
  readonly result = signal<ReportRun | null>(null);
  readonly errs = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  readonly saveOpen = signal(false);
  readonly saveName = signal('');
  readonly saveDesc = signal('');
  readonly saveErrs = signal<Record<string, string>>({});
  readonly saveFailure = signal<string | null>(null);
  readonly savedNotice = signal(false);

  readonly canCreate = computed(() => canAuthor(this.access, this.session));
  readonly dataset = computed(() => this.datasets()?.find((d) => d.code === this.ds()) ?? null);
  readonly filterColumn = computed<DatasetColumn | null>(() => this.dataset()?.columns.find((c) => c.code === this.fCol()) ?? null);
  readonly operators = computed(() => this.filterColumn()?.operators ?? []);
  readonly numericColumns = computed(() => (this.dataset()?.columns ?? []).filter((c) => NUMERIC.has(c.type)));
  readonly inputType = computed(() => {
    const col = this.filterColumn();
    if (this.fOp() === 'in') return 'text';
    if (this.fOp() === 'last_n_days') return 'number';
    if (col?.type === 'date') return 'date';
    return col && NUMERIC.has(col.type) ? 'number' : 'text';
  });

  ngOnInit(): void {
    if (this.canCreate()) void this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    try {
      const l = await this.api.get<DatasetView[]>('/reports/datasets');
      this.datasets.set(Array.isArray(l) ? l : []);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.loadError.set(x);
    }
  }

  hiddenText = (n: number) => fmt(this.s.hidden, { n });
  opWord = (op: string) => this.s.ops[op] ?? op;
  sumWord = (col: DatasetColumn) => fmt(this.s.sum, { label: col.label });
  avgWord = (col: DatasetColumn) => fmt(this.s.avg, { label: col.label });
  private label = (code: string) => this.dataset()?.columns.find((c) => c.code === code)?.label ?? code;
  filterText = (x: FilterSpec) => `${this.label(x.column)} ${this.opWord(x.op)} ${Array.isArray(x.value) ? x.value.map((v) => cellText(v)).join(', ') : cellText(x.value)}`;
  removeName = (x: FilterSpec) => fmt(this.s.removeFilter, { text: this.filterText(x) });

  chooseDataset(code: string): void {
    this.ds.set(code);
    this.cols.set(new Set());
    this.filters.set([]);
    this.fCol.set('');
    this.fOp.set('');
    this.fVal.set('');
    this.fVal2.set('');
    this.groupBy.set('');
    this.measure.set('');
    this.result.set(null);
    this.errs.set({});
    this.failure.set(null);
  }

  chooseFilterColumn(code: string): void {
    this.fCol.set(code);
    this.fOp.set('');
    this.fVal.set('');
    this.fVal2.set('');
    this.filterErr.set(null);
  }

  flipColumn(code: string): void {
    const next = new Set(this.cols());
    if (next.has(code)) next.delete(code);
    else next.add(code);
    this.cols.set(next);
    this.drop('columns');
  }

  private drop(key: string): void {
    if (!(key in this.errs())) return;
    const next = { ...this.errs() };
    delete next[key];
    this.errs.set(next);
  }

  private typed(raw: string, col: DatasetColumn | null): unknown {
    const t = raw.trim();
    if (this.fOp() === 'last_n_days' || (col && NUMERIC.has(col.type))) {
      const n = Number(t);
      return t !== '' && Number.isFinite(n) ? n : t;
    }
    return t;
  }

  addFilter(): void {
    const col = this.filterColumn();
    const op = this.fOp();
    const raw = this.fVal().trim();
    if (!col || !op || raw === '' || (op === 'between' && this.fVal2().trim() === '')) {
      this.filterErr.set(this.s.filterIncomplete);
      return;
    }
    const value = op === 'in' ? raw.split(',').map((x) => this.typed(x, col)).filter((x) => x !== '')
      : op === 'between' ? [this.typed(raw, col), this.typed(this.fVal2(), col)] : this.typed(raw, col);
    this.filters.set([...this.filters(), { column: col.code, op, value }]);
    this.filterErr.set(null);
    this.drop('filters');
    this.fCol.set('');
    this.fOp.set('');
    this.fVal.set('');
    this.fVal2.set('');
  }

  removeFilter(i: number): void {
    this.filters.set(this.filters().filter((_, k) => k !== i));
  }

  /** The spec of the form: codes of the server allow-list only. With a group by the columns are the group column (the server's rule). */
  private spec(): ReportSpecBody | null {
    const d = this.dataset();
    if (!d) {
      this.errs.set({ dataset: this.s.datasetRequired });
      return null;
    }
    const group = this.groupBy() || null;
    const columns = group ? [group] : d.columns.map((c) => c.code).filter((c) => this.cols().has(c));
    if (!columns.length) {
      this.errs.set({ columns: this.s.columnsRequired });
      return null;
    }
    const m = this.measure();
    const aggregates = !m ? [] : m === 'count' ? [{ column: '', fn: 'count' }] : [{ column: m.slice(4), fn: m.slice(0, 3) }];
    return { dataset: d.code, columns, filters: this.filters(), sort: [], groupBy: group, aggregates };
  }

  async runReport(): Promise<void> {
    if (this.busy()) return;
    this.errs.set({});
    this.failure.set(null);
    const body = this.spec();
    if (!body) return;
    this.busy.set(true);
    try {
      const r = await this.api.post<ReportRun>('/reports/builder/run', body);
      this.result.set(r);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.result.set(null);
      const fe = fieldErrors(x);
      const known = new Set(['dataset', 'columns', 'filters', 'groupBy', 'aggregates']);
      this.errs.set(Object.fromEntries(Object.entries(fe).filter(([k]) => known.has(k))));
      if (!Object.keys(fe).length || Object.keys(fe).some((k) => !known.has(k))) {
        const code = codeOf(x);
        const msg = detailOf(x, this.c.failed);
        this.failure.set(code ? `${msg} (${code})` : msg);
      }
    } finally {
      this.busy.set(false);
    }
  }

  cancel(): void {
    this.dirty.clear(this.f.builder);
    this.chooseDataset('');
    this.saveOpen.set(false);
  }

  openSave(): void {
    this.errs.set({});
    if (!this.spec()) return;
    this.saveErrs.set({});
    this.saveFailure.set(null);
    this.savedNotice.set(false);
    this.saveOpen.set(true);
    setTimeout(() => document.getElementById('rb-sn')?.focus());
  }

  async save(): Promise<void> {
    if (this.busy()) return;
    const name = this.saveName().trim();
    if (!name) {
      this.saveErrs.set({ name: this.s.nameRequired });
      return;
    }
    const spec = this.spec();
    if (!spec) return;
    const body = { name, description: this.saveDesc().trim() || null, dataset: spec.dataset, spec };
    this.busy.set(true);
    this.saveFailure.set(null);
    try {
      await this.op.post<SavedReport>('/reports/saved', body, this.saveAttempt.op(body));
      this.saveAttempt.done();
      this.dirty.clear(this.f.builder);
      this.saveOpen.set(false);
      this.savedNotice.set(true);
      this.toast.show(this.s.savedNotice);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.saveAttempt.done(x);
      const fe = fieldErrors(x);
      this.saveErrs.set(fe);
      if (!fe['name']) this.saveFailure.set(detailOf(x, this.c.failed));
    } finally {
      this.busy.set(false);
    }
  }
}
