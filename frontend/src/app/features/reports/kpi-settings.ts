import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { OpApi } from '../work-orders/op-api';
import { ParamFields } from './param-fields';
import { ReportsAccess } from './reports-access';
import {
  KpiListItem, KpiSetting, KpiVersion, OpAttempt, ParamField, REPORTS_FORMS, codeOf, detailOf, fieldErrors, formatWhen, humanize, paramFields, paramLabel, paramsFrom,
  textsOf,
} from './reports-models';
import { rpt } from './reports-strings';

/** Cost parameters by setting, for an older server that sends no parameterSchema (the server omits them without the cost right). */
const COST_PARAMS: Record<string, string[]> = { downtime_cost_source: ['flat_usd_per_hour'] };

/**
 * scr-kpi-settings (/reports/kpi/settings; RPT-13-AC1/AC2/AC3, R1.4, R1.7): one card per setting with the version in force and its server
 * text, and a change awaiting approval with a link to the draft. Settings are live definitions (no as-of). A change is a DRAFT of the
 * setting's KPI version (POST /reports/kpis/{kpiCode}/versions, A4: the same approval path for all four settings), reports.administer only.
 * A cost parameter the server left out shows "Not available for your role". Form kpi-settings-form; Cancel clears its key.
 */
@Component({
  selector: 'ww-kpi-settings',
  imports: [RouterLink, StateBanner, ParamFields],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.rpt-form{max-width:720px;min-width:0}.rpt-form .ww-input,.rpt-form .ww-textarea,.rpt-form .ww-select{width:100%;max-width:100%;box-sizing:border-box}
    .rpt-text{white-space:pre-line;overflow-wrap:anywhere}.rpt-why{color:var(--ww-mid);font-size:14px;margin:var(--ww-s1) 0 0}
    .rpt-pending{border-inline-start:3px solid var(--ww-warning);padding-inline-start:var(--ww-s3);margin-top:var(--ww-s3)}`],
  template: `
    <nav class="ww-crumbs" [attr.aria-label]="c.breadcrumb"><ol><li>{{ c.reports }}</li><li><a routerLink="/reports/kpi">{{ c.library }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    @if (error(); as e) { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    @else if (rows(); as list) {
      @for (st of list; track st.key) {
        <section class="ww-card" [attr.aria-labelledby]="'set-' + st.key + '-h'">
          <h2 [id]="'set-' + st.key + '-h'">{{ title(st.key) }}</h2>
          @if (st.inForce; as inf) {
            <p><strong>{{ s.inForce }}:</strong> {{ versionLine(inf.versionNo, inf.effectiveFrom) }}</p>
            <p class="rpt-text">{{ inf.text }}</p>
            @for (h of hiddenCost(st); track h) { <p>{{ h }}: {{ c.notAvailable }}</p> }
          } @else { <p>{{ s.noInForce }}</p> }
          @if (st.pending; as p) {
            <div class="rpt-pending">
              <p><span class="ww-status ww-status--warning">{{ s.pending }}</span></p>
              <p>{{ pendingBy(p.createdByName ?? p.createdBy ?? '', p.createdAt ?? null, p.effectiveFrom) }}</p>
              <p class="rpt-text">{{ p.text }}</p>
              <p><a [routerLink]="['/reports/kpi', st.kpiCode, 'versions']">{{ s.openDraft }}</a></p>
            </div>
          }
          @if (open() === st.key) {
            <form class="ww-form rpt-form" [attr.data-ww-form]="f.settings" novalidate
              (submit)="$event.preventDefault(); save(st)" [attr.aria-label]="formTitle(st.key)">
              @if (failure(); as fl) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ fl }}</p></div></div> }
              <ww-rpt-param-fields prefix="set-p" [fields]="fields()" [texts]="texts()" [errors]="errs()" (changed)="setParam($event.name, $event.text)" />
              @let e = errs();
              <div class="ww-field" [class.is-invalid]="!!e['effectiveFrom']"><label for="set-eff">{{ v.effectiveField }} <span class="ww-req">{{ c.req }}</span></label>
                <input class="ww-input" id="set-eff" type="date" name="effectiveFrom" [value]="effective()" (input)="effective.set($any($event.target).value); drop('effectiveFrom')"
                  (change)="effective.set($any($event.target).value); drop('effectiveFrom')"
                  [attr.aria-invalid]="e['effectiveFrom'] ? 'true' : null" [attr.aria-describedby]="e['effectiveFrom'] ? 'set-eff-e' : null">
                @if (e['effectiveFrom']) { <span class="ww-error" id="set-eff-e">{{ e['effectiveFrom'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="!!e['changeReason']"><label for="set-why">{{ v.reasonField }} <span class="ww-req">{{ c.req }}</span></label>
                <textarea class="ww-textarea" id="set-why" name="changeReason" rows="3" maxlength="1000" [value]="changeReason()" (input)="changeReason.set($any($event.target).value); drop('changeReason')"
                  [attr.aria-invalid]="e['changeReason'] ? 'true' : null" [attr.aria-describedby]="e['changeReason'] ? 'set-why-e' : null"></textarea>
                @if (e['changeReason']) { <span class="ww-error" id="set-why-e">{{ e['changeReason'] }}</span> }</div>
              <div class="ww-formfoot">
                <button type="button" class="ww-btn" (click)="cancel()">{{ c.cancel }}</button>
                <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.save }}</button>
              </div>
            </form>
          } @else {
            <div class="ww-actions">
              @let why = block(st);
              <button type="button" class="ww-btn" [disabled]="!!why" [attr.aria-describedby]="why ? 'set-' + st.key + '-why' : null" (click)="start(st)">{{ s.draft }}</button>
              @if (why) { <span class="rpt-why" [id]="'set-' + st.key + '-why'">{{ why }}</span> }
            </div>
          }
        </section>
      }
    } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class KpiSettingsPage implements OnInit {
  readonly s = rpt.settings;
  readonly v = rpt.version;
  readonly c = rpt.common;
  readonly f = REPORTS_FORMS;
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly toast = inject(Toast);
  private readonly session = inject(Session);
  private readonly access = inject(ReportsAccess);
  readonly dirty = inject(DirtyTracker);
  private readonly attempt = new OpAttempt();

  readonly rows = signal<KpiSetting[] | null>(null);
  /** The KPI list, for the parameter schema of each setting's KPI (optional: without it the fields follow the values in force). */
  private readonly kpis = signal<KpiListItem[]>([]);
  readonly error = signal<ApiError | null>(null);
  readonly open = signal<string | null>(null);
  readonly fields = signal<ParamField[]>([]);
  readonly texts = signal<Record<string, string>>({});
  readonly effective = signal('');
  readonly changeReason = signal('');
  readonly errs = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);

  private readonly zone = computed(() => this.session.me()?.organization.defaultTimeZone ?? 'UTC');

  ngOnInit(): void {
    void this.load();
    this.api.get<KpiListItem[]>('/reports/kpis').then((k) => this.kpis.set(Array.isArray(k) ? k : []), () => undefined);
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      this.rows.set(await this.api.get<KpiSetting[]>('/reports/settings'));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.error.set(x);
    }
  }

  title = (key: string) => this.s.cards[key] ?? humanize(key);
  formTitle = (key: string) => fmt(this.s.formTitle, { name: this.title(key) });
  versionLine = (n: number, date: string) => fmt(this.s.versionLine, { n, date });
  pendingBy = (name: string, at: string | null, date: string) => fmt(this.s.pendingBy, { name, when: at ? formatWhen(at, this.zone()) : this.c.none, date });

  private schemaOf(st: KpiSetting) {
    return this.kpis().find((k) => k.code === st.kpiCode)?.parameterSchema ?? null;
  }

  /** Cost parameters the server left out of this setting (no cost right): named with "Not available for your role", never a 0. */
  hiddenCost(st: KpiSetting): string[] {
    const params = st.inForce?.parameters ?? {};
    const schema = this.schemaOf(st);
    const names = schema?.length ? schema.filter((p) => p.needsCost).map((p) => p.name) : (this.access.view()?.viewCosts === 'all' ? [] : (COST_PARAMS[st.key] ?? []));
    return names.filter((n) => !(n in params)).map((n) => paramLabel(n));
  }

  block(st: KpiSetting): string | null {
    if (!this.access.view()?.draftKpi) return this.c.readOnlyAdminister;
    if (st.pending) return this.s.pendingExists;
    return null;
  }

  start(st: KpiSetting): void {
    if (this.block(st)) return;
    if (this.open()) this.dirty.clear(this.f.settings);
    const values = st.inForce?.parameters ?? {};
    const schema = this.schemaOf(st);
    const fields = paramFields(schema, values);
    this.fields.set(fields);
    this.texts.set(textsOf(fields, values, schema));
    this.effective.set('');
    this.changeReason.set('');
    this.errs.set({});
    this.failure.set(null);
    this.open.set(st.key);
  }

  cancel(): void {
    this.dirty.clear(this.f.settings);
    this.open.set(null);
  }

  drop(key: string): void {
    if (!(key in this.errs())) return;
    const next = { ...this.errs() };
    delete next[key];
    this.errs.set(next);
  }

  setParam(name: string, text: string): void {
    this.texts.set({ ...this.texts(), [name]: text });
    this.drop(`p.${name}`);
  }

  async save(st: KpiSetting): Promise<void> {
    if (this.busy()) return;
    const errs: Record<string, string> = {};
    if (!this.effective()) errs['effectiveFrom'] = this.c.dateRequired;
    if (!this.changeReason().trim()) errs['changeReason'] = this.c.reasonForChangeRequired;
    if (Object.keys(errs).length) {
      this.errs.set({ ...this.errs(), ...errs });
      return;
    }
    const body = { parameters: paramsFrom(this.fields(), this.texts()), effectiveFrom: this.effective(), changeReason: this.changeReason().trim() };
    this.busy.set(true);
    this.failure.set(null);
    try {
      await this.op.post<KpiVersion>(`/reports/kpis/${encodeURIComponent(st.kpiCode)}/versions`, body, this.attempt.op(body));
      this.attempt.done();
      this.dirty.clear(this.f.settings);
      this.open.set(null);
      this.toast.show(this.s.saved);
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      const fe = fieldErrors(x);
      const known = new Set(['effectiveFrom', 'changeReason', ...this.fields().map((p) => `p.${p.name}`)]);
      this.errs.set(Object.fromEntries(Object.entries(fe).filter(([k]) => known.has(k))));
      const unmatched = Object.keys(fe).filter((k) => !known.has(k));
      if (!Object.keys(fe).length || unmatched.length) {
        const code = codeOf(x);
        const d = x.status === 412 ? this.c.conflict : detailOf(x, this.c.failed);
        this.failure.set(code ? `${d} (${code})` : d);
      }
    } finally {
      this.busy.set(false);
    }
  }
}
