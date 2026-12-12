import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { OpApi } from '../work-orders/op-api';
import { RagStatus } from './rag-status';
import { ReportsAccess } from './reports-access';
import { KpiListItem, KpiTarget, OpAttempt, REPORTS_FORMS, codeOf, detailOf, directionWord, fieldErrors, formatValue } from './reports-models';
import { rpt } from './reports-strings';

/**
 * scr-kpi-targets (/reports/kpi/targets; RPT-14-AC1/AC3/AC5, R1.5, R1.7): targets by KPI and scope (All sites or one site) with value, the
 * direction fixed by the KPI (never sent), dates and who set them; Show history asks history=true. Set a target (the server's editTargets
 * decision, reports.edit) opens kpi-target-form: POST /reports/targets { kpiCode, siteId, value, effectiveFrom, note } with
 * X-Client-Operation-Id; refusals show at their field. A KPI with no direction takes no target and is not offered.
 */
@Component({
  selector: 'ww-kpi-targets',
  imports: [RouterLink, StateBanner, RagStatus],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.rpt-form{max-width:640px;min-width:0}.rpt-form .ww-input,.rpt-form .ww-textarea,.rpt-form .ww-select{width:100%;max-width:100%;box-sizing:border-box}
    .rpt-why{color:var(--ww-mid);font-size:14px}`],
  template: `
    <nav class="ww-crumbs" [attr.aria-label]="c.breadcrumb"><ol><li>{{ c.reports }}</li><li><a routerLink="/reports/kpi">{{ c.library }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      <div class="ww-actions">
        <button type="button" class="ww-btn" [attr.aria-pressed]="history()" (click)="toggleHistory()">{{ s.history }}</button>
        @if (!formOpen()) {
          <button type="button" class="ww-btn ww-btn--primary" [disabled]="!canEdit()" [attr.aria-describedby]="canEdit() ? null : 'tgt-why'" (click)="openForm()">{{ s.set }}</button>
          @if (!canEdit()) { <span class="rpt-why" id="tgt-why">{{ c.readOnlyEdit }}</span> }
        }
      </div>
    </div>
    @if (formOpen()) {
      <section class="ww-card" aria-labelledby="tgt-form-h">
        <h2 id="tgt-form-h">{{ s.formTitle }}</h2>
        <form class="ww-form rpt-form" [attr.data-ww-form]="f.target" novalidate (submit)="$event.preventDefault(); save()">
          @if (failure(); as fl) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ fl }}</p></div></div> }
          @let e = errs();
          <div class="ww-field" [class.is-invalid]="!!e['kpiCode']"><label for="tgt-kpi">{{ s.kpi }} <span class="ww-req">{{ c.req }}</span></label>
            <select class="ww-select" id="tgt-kpi" name="kpiCode" [value]="kpi()" (change)="kpi.set($any($event.target).value); drop('kpiCode')"
              [attr.aria-invalid]="e['kpiCode'] ? 'true' : null" [attr.aria-describedby]="e['kpiCode'] ? 'tgt-kpi-e' : null">
              <option value="">{{ s.chooseKpi }}</option>
              @for (k of choices(); track k.code) { <option [value]="k.code" [selected]="k.code === kpi()">{{ k.name }}</option> }
            </select>
            @if (e['kpiCode']) { <span class="ww-error" id="tgt-kpi-e">{{ e['kpiCode'] }}</span> }
            @if (chosen(); as k) { <span class="ww-hint">{{ directionText(k.direction) }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="!!e['siteId']"><label for="tgt-scope">{{ s.scope }} <span class="ww-req">{{ c.req }}</span></label>
            <select class="ww-select" id="tgt-scope" name="siteId" [value]="scope()" (change)="scope.set($any($event.target).value); drop('siteId')"
              [attr.aria-invalid]="e['siteId'] ? 'true' : null" [attr.aria-describedby]="e['siteId'] ? 'tgt-scope-e' : null">
              <option value="">{{ s.allSites }}</option>
              @for (st of sites(); track st.id) { <option [value]="st.id" [selected]="st.id === scope()">{{ st.name }}</option> }
            </select>
            @if (e['siteId']) { <span class="ww-error" id="tgt-scope-e">{{ e['siteId'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="!!e['value']"><label for="tgt-value">{{ s.target }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="tgt-value" type="number" step="any" name="value" [value]="value()" (input)="value.set($any($event.target).value); drop('value')"
              [attr.aria-invalid]="e['value'] ? 'true' : null" [attr.aria-describedby]="e['value'] ? 'tgt-value-e' : null">
            @if (e['value']) { <span class="ww-error" id="tgt-value-e">{{ e['value'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="!!e['effectiveFrom']"><label for="tgt-eff">{{ s.effectiveField }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="tgt-eff" type="date" name="effectiveFrom" [value]="effective()" (input)="effective.set($any($event.target).value); drop('effectiveFrom')"
              (change)="effective.set($any($event.target).value); drop('effectiveFrom')"
              [attr.aria-invalid]="e['effectiveFrom'] ? 'true' : null" [attr.aria-describedby]="e['effectiveFrom'] ? 'tgt-eff-e' : null">
            @if (e['effectiveFrom']) { <span class="ww-error" id="tgt-eff-e">{{ e['effectiveFrom'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="!!e['note']"><label for="tgt-note">{{ s.note }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" id="tgt-note" name="note" maxlength="400" [value]="note()" (input)="note.set($any($event.target).value); drop('note')"
              [attr.aria-invalid]="e['note'] ? 'true' : null" [attr.aria-describedby]="e['note'] ? 'tgt-note-e' : null">
            @if (e['note']) { <span class="ww-error" id="tgt-note-e">{{ e['note'] }}</span> }</div>
          <div class="ww-formfoot">
            <button type="button" class="ww-btn" (click)="cancel()">{{ c.cancel }}</button>
            <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.save }}</button>
          </div>
        </form>
      </section>
    }
    @if (error(); as e) { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    @else if (rows(); as list) {
      @if (list.length === 0) {
        <div class="ww-empty"><h2>{{ s.empty }}</h2><p>{{ s.emptyBody }}</p></div>
      } @else {
        <div class="ww-tablewrap">
          <table class="ww-table">
            <caption>{{ s.caption }}</caption>
            <thead><tr><th scope="col">{{ s.kpi }}</th><th scope="col">{{ s.scope }}</th><th scope="col" class="ww-r">{{ s.target }}</th><th scope="col">{{ s.direction }}</th>
              <th scope="col">{{ s.from }}</th><th scope="col">{{ s.to }}</th><th scope="col">{{ s.setBy }}</th><th scope="col">{{ s.status }}</th></tr></thead>
            <tbody>
              @for (t of list; track t.id) {
                <tr>
                  <td class="ww-rec">{{ t.kpiName }}&ngsp;</td>
                  <td>{{ t.siteId ? (t.siteName ?? t.siteId) : s.allSites }}&ngsp;</td>
                  <td class="ww-r">{{ valueText(t) }}&ngsp;</td>
                  <td>{{ dir(t.direction) }}&ngsp;</td>
                  <td>{{ t.effectiveFrom }}&ngsp;</td>
                  <td>{{ t.effectiveTo ?? c.none }}&ngsp;</td>
                  <td>{{ t.setByName ?? c.none }}&ngsp;</td>
                  <td>@if (t.ragText) { <ww-rpt-rag [rag]="t.rag" [text]="t.ragText" /> } @else { {{ c.none }} }&ngsp;</td>
                </tr>
              }
            </tbody>
          </table>
        </div>
        <p class="ww-hint">{{ countText(list.length) }}</p>
      }
    } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class KpiTargetsPage implements OnInit {
  readonly s = rpt.targets;
  readonly c = rpt.common;
  readonly f = REPORTS_FORMS;
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly toast = inject(Toast);
  private readonly session = inject(Session);
  private readonly access = inject(ReportsAccess);
  readonly dirty = inject(DirtyTracker);
  private readonly attempt = new OpAttempt();
  private seq = 0;

  readonly rows = signal<KpiTarget[] | null>(null);
  readonly kpis = signal<KpiListItem[]>([]);
  readonly error = signal<ApiError | null>(null);
  readonly history = signal(false);
  readonly formOpen = signal(false);
  readonly kpi = signal('');
  readonly scope = signal('');
  readonly value = signal('');
  readonly effective = signal('');
  readonly note = signal('');
  readonly errs = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);

  readonly canEdit = computed(() => this.access.view()?.editTargets === true);
  readonly sites = computed(() => this.session.me()?.sites ?? []);
  /** A KPI with no direction takes no target (kpi_no_direction): not offered. */
  readonly choices = computed(() => this.kpis().filter((k) => k.direction !== 'none'));
  readonly chosen = computed(() => this.kpis().find((k) => k.code === this.kpi()) ?? null);

  ngOnInit(): void {
    void this.load();
    this.api.get<KpiListItem[]>('/reports/kpis').then((k) => this.kpis.set(Array.isArray(k) ? k : []), () => undefined);
  }

  async load(): Promise<void> {
    const seq = ++this.seq;
    this.error.set(null);
    try {
      const list = await this.api.get<KpiTarget[]>('/reports/targets', { history: this.history() ? true : null });
      if (seq === this.seq) this.rows.set(list);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (seq === this.seq) this.error.set(x);
    }
  }

  toggleHistory(): void {
    this.history.set(!this.history());
    void this.load();
  }

  dir = (d: string) => directionWord(d);
  directionText = (d: string) => fmt(this.s.directionFixed, { direction: directionWord(d) });
  countText = (n: number) => fmt(this.s.count, { count: n });
  valueText = (t: KpiTarget) => formatValue(t.value, this.kpis().find((k) => k.code === t.kpiCode)?.unit ?? 'count');

  openForm(): void {
    if (!this.canEdit()) return;
    this.kpi.set('');
    this.scope.set('');
    this.value.set('');
    this.effective.set('');
    this.note.set('');
    this.errs.set({});
    this.failure.set(null);
    this.formOpen.set(true);
    setTimeout(() => document.getElementById('tgt-kpi')?.focus());
  }

  cancel(): void {
    this.dirty.clear(this.f.target);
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
    if (!this.kpi()) errs['kpiCode'] = this.s.kpiRequired;
    const raw = this.value().trim();
    const n = Number(raw);
    if (raw === '' || !Number.isFinite(n)) errs['value'] = this.c.numberRequired;
    if (!this.effective()) errs['effectiveFrom'] = this.c.dateRequired;
    if (Object.keys(errs).length) {
      this.errs.set(errs);
      return;
    }
    const body = { kpiCode: this.kpi(), siteId: this.scope() || null, value: n, effectiveFrom: this.effective(), note: this.note().trim() || null };
    this.busy.set(true);
    this.failure.set(null);
    try {
      await this.op.post<KpiTarget>('/reports/targets', body, this.attempt.op(body));
      this.attempt.done();
      this.dirty.clear(this.f.target);
      this.formOpen.set(false);
      this.toast.show(this.s.saved);
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      const fe = fieldErrors(x);
      const known = new Set(['kpiCode', 'siteId', 'value', 'effectiveFrom', 'note']);
      this.errs.set(Object.fromEntries(Object.entries(fe).filter(([k]) => known.has(k))));
      if (!Object.keys(fe).length || Object.keys(fe).some((k) => !known.has(k))) {
        const code = codeOf(x);
        const d = x.status === 412 ? this.c.conflict : detailOf(x, this.c.failed);
        this.failure.set(code ? `${d} (${code})` : d);
      }
    } finally {
      this.busy.set(false);
    }
  }
}
