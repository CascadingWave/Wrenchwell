import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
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
  KpiDefinition, KpiPreview, KpiVersion, OpAttempt, REPORTS_FORMS, codeOf, detailOf, directionWord, familyWord, fieldErrors, formatWhen, paramFields, paramText, paramsFrom,
  textsOf, unitWord,
} from './reports-models';
import { rpt } from './reports-strings';

type ReasonMode = 'reject' | 'withdraw';

/**
 * scr-kpi-version (/reports/kpi/:code/versions; RPT-08-AC2/AC3, RPT-13-AC3, R1.7, P-RPT-1): the definition, the version in force, the draft
 * awaiting approval with its parameter changes and the stored formula text, and the version history. Approve, reject and withdraw are offered
 * only as the SERVER lists them (actions, disabledReason beside a disabled Approve). Draft a new version (reports.administer, one draft per
 * KPI) opens kpi-version-form: the formula preview comes from the server (POST .../preview), never built on the client. Every write carries
 * X-Client-Operation-Id.
 */
@Component({
  selector: 'ww-kpi-version',
  imports: [RouterLink, StateBanner, ParamFields],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.rpt-form{max-width:720px;min-width:0}.rpt-form .ww-input,.rpt-form .ww-textarea,.rpt-form .ww-select{width:100%;max-width:100%;box-sizing:border-box}
    .rpt-text{white-space:pre-line;overflow-wrap:anywhere}.rpt-dl{display:grid;grid-template-columns:minmax(120px,max-content) 1fr;gap:var(--ww-s1) var(--ww-s3);margin:0}
    .rpt-dl dt{color:var(--ww-mid)}.rpt-dl dd{margin:0;overflow-wrap:anywhere}.rpt-why{color:var(--ww-mid);font-size:14px;margin:var(--ww-s1) 0 0}`],
  template: `
    <nav class="ww-crumbs" [attr.aria-label]="c.breadcrumb"><ol><li>{{ c.reports }}</li><li><a routerLink="/reports/kpi">{{ c.library }}</a></li><li aria-current="page">{{ v.history }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1 id="page-h" tabindex="-1">{{ heading() }}</h1><p class="ww-sub">{{ v.intro }}</p></div>
      @if (def(); as d) { <div class="ww-actions"><a class="ww-btn" [routerLink]="['/reports/kpi', d.code, 'trend']">{{ v.trend }}</a></div> }
    </div>
    @if (error(); as e) { <ww-state [error]="e" [what]="v.what" (retry)="load()" /> }
    @else if (def(); as d) {
      @if (actionError(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ f }}</p></div></div> }
      <div class="ww-card">
        <h2>{{ v.summary }}</h2>
        <dl class="rpt-dl">
          <dt>{{ v.family }}</dt><dd>{{ fam(d.family) }} ({{ d.code }})</dd>
          <dt>{{ v.unit }}</dt><dd>{{ unit(d.unit) }}, {{ dir(d.direction) }}</dd>
          @if (d.sourceNote) { <dt>{{ v.source }}</dt><dd>{{ d.sourceNote }}</dd> }
          @if (d.current; as cur) {
            <dt>{{ v.inForce }}</dt><dd>{{ inForceLine(cur.versionNo, cur.effectiveFrom) }}</dd>
            <dt>{{ v.formula }}</dt><dd class="rpt-text">{{ cur.formulaText }}</dd>
            <dt>{{ v.inclusion }}</dt><dd class="rpt-text">{{ cur.inclusionRules }}</dd>
            <dt>{{ v.timeBasis }}</dt><dd class="rpt-text">{{ cur.timeBasis }}</dd>
            @if (cur.citation) { <dt>{{ v.citation }}</dt><dd>{{ cur.citation }}</dd> }
          }
        </dl>
      </div>

      @if (draft(); as dr) {
        <div class="ww-card">
          <h2>{{ fmtN(v.draftHeading, dr.versionNo) }} <span class="ww-status ww-status--warning">{{ v.awaiting }}</span></h2>
          <p>{{ draftedBy(dr) }}</p>
          <p>{{ effectiveLine(dr.effectiveFrom) }}</p>
          @if (dr.changeReason) { <p>{{ reasonLine(dr.changeReason) }}</p> }
          <dl class="rpt-dl">
            <dt>{{ v.formula }}</dt><dd class="rpt-text">{{ dr.formulaText }}</dd>
            <dt>{{ v.inclusion }}</dt><dd class="rpt-text">{{ dr.inclusionRules }}</dd>
            <dt>{{ v.timeBasis }}</dt><dd class="rpt-text">{{ dr.timeBasis }}</dd>
            @if (dr.citation) { <dt>{{ v.citation }}</dt><dd>{{ dr.citation }}</dd> }
          </dl>
          <div class="ww-tablewrap">
            <table class="ww-table">
              <caption>{{ v.paramChanges }}</caption>
              <thead><tr><th scope="col">{{ v.param }}</th><th scope="col">{{ v.current }}</th><th scope="col">{{ v.proposed }}</th></tr></thead>
              <tbody>
                @for (p of changes(); track p.name) {
                  <tr><td>{{ p.label }}&ngsp;</td><td>{{ p.from }}&ngsp;</td><td>{{ p.to }} @if (p.changed) { <span class="ww-sr">({{ v.changed }})</span> }&ngsp;</td></tr>
                }
              </tbody>
            </table>
          </div>
          <div class="ww-actions">
            @if (showApprove()) {
              <span>
                <button type="button" class="ww-btn ww-btn--primary" [disabled]="!canApprove() || busy()" [attr.aria-describedby]="dr.disabledReason ? 'ver-approve-why' : null"
                  (click)="approve(dr)">{{ fmtN(v.approve, dr.versionNo) }}</button>
                @if (dr.disabledReason) { <span class="rpt-why" id="ver-approve-why">{{ dr.disabledReason }}</span> }
              </span>
            }
            @if (dr.actions.includes('reject')) { <button type="button" class="ww-btn" [disabled]="busy()" (click)="ask('reject')">{{ v.reject }}</button> }
            @if (dr.actions.includes('withdraw')) { <button type="button" class="ww-btn" [disabled]="busy()" (click)="ask('withdraw')">{{ v.withdraw }}</button> }
          </div>
          @if (asking(); as mode) {
            <section class="ww-card" [attr.aria-labelledby]="'ver-reason-h'">
              <h3 id="ver-reason-h">{{ fmtN(mode === 'reject' ? v.reasonTitleReject : v.reasonTitleWithdraw, dr.versionNo) }}</h3>
              <form class="ww-form rpt-form" [attr.data-ww-form]="f.versionReason" novalidate (submit)="$event.preventDefault(); decide(dr, mode)">
                <div class="ww-field" [class.is-invalid]="!!reasonErr()"><label for="ver-reason">{{ v.reason }} <span class="ww-req">{{ c.req }}</span></label>
                  <textarea class="ww-textarea" id="ver-reason" name="reason" rows="3" maxlength="1000" [value]="reason()" (input)="reason.set($any($event.target).value); reasonErr.set(null)"
                    [attr.aria-invalid]="reasonErr() ? 'true' : null" [attr.aria-describedby]="reasonErr() ? 'ver-reason-e' : null"></textarea>
                  @if (reasonErr(); as re) { <span class="ww-error" id="ver-reason-e">{{ re }}</span> }</div>
                <div class="ww-formfoot">
                  <button type="button" class="ww-btn" (click)="closeAsk()">{{ c.cancel }}</button>
                  <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ mode === 'reject' ? v.rejectConfirm : v.withdrawConfirm }}</button>
                </div>
              </form>
            </section>
          }
        </div>
      } @else if (!formOpen()) {
        <p>{{ v.noDraft }}</p>
      }

      @if (!formOpen()) {
        <div class="ww-actions">
          <button type="button" class="ww-btn ww-btn--primary" [disabled]="!!draftBlock()" [attr.aria-describedby]="draftBlock() ? 'ver-draft-why' : null"
            (click)="openForm()">{{ v.draftNew }}</button>
          @if (draftBlock(); as why) { <span class="rpt-why" id="ver-draft-why">{{ why }}</span> }
        </div>
      } @else {
        <section class="ww-card" aria-labelledby="ver-form-h">
          <h2 id="ver-form-h">{{ v.formTitle }}</h2>
          <p class="ww-hint">{{ v.formHint }}</p>
          <form class="ww-form rpt-form" [attr.data-ww-form]="f.version" novalidate
            (submit)="$event.preventDefault(); save(d)">
            @if (failure(); as fl) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ fl }}</p></div></div> }
            <ww-rpt-param-fields prefix="ver-p" [fields]="fields()" [texts]="texts()" [errors]="errs()" (changed)="setParam($event.name, $event.text)" />
            @let e = errs();
            <div class="ww-field" [class.is-invalid]="!!e['effectiveFrom']"><label for="ver-eff">{{ v.effectiveField }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input" id="ver-eff" type="date" name="effectiveFrom" [value]="effective()" (input)="effective.set($any($event.target).value); drop('effectiveFrom')"
                (change)="effective.set($any($event.target).value); drop('effectiveFrom')"
                [attr.aria-invalid]="e['effectiveFrom'] ? 'true' : null" [attr.aria-describedby]="e['effectiveFrom'] ? 'ver-eff-e' : null">
              @if (e['effectiveFrom']) { <span class="ww-error" id="ver-eff-e">{{ e['effectiveFrom'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="!!e['changeReason']"><label for="ver-why">{{ v.reasonField }} <span class="ww-req">{{ c.req }}</span></label>
              <textarea class="ww-textarea" id="ver-why" name="changeReason" rows="3" maxlength="1000" [value]="changeReason()" (input)="changeReason.set($any($event.target).value); drop('changeReason')"
                [attr.aria-invalid]="e['changeReason'] ? 'true' : null" [attr.aria-describedby]="e['changeReason'] ? 'ver-why-e' : null"></textarea>
              @if (e['changeReason']) { <span class="ww-error" id="ver-why-e">{{ e['changeReason'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="!!e['citation']"><label for="ver-cite">{{ v.citationField }} <span class="ww-req">{{ c.opt }}</span></label>
              <input class="ww-input" id="ver-cite" name="citation" maxlength="400" [value]="citation()" (input)="citation.set($any($event.target).value); drop('citation')"
                [attr.aria-invalid]="e['citation'] ? 'true' : null" [attr.aria-describedby]="e['citation'] ? 'ver-cite-e' : null">
              @if (e['citation']) { <span class="ww-error" id="ver-cite-e">{{ e['citation'] }}</span> }</div>
            <div class="ww-card" aria-live="polite">
              <h3>{{ v.preview }}</h3>
              @if (preview(); as pv) {
                <dl class="rpt-dl"><dt>{{ v.formula }}</dt><dd class="rpt-text">{{ pv.formulaText }}</dd><dt>{{ v.inclusion }}</dt><dd class="rpt-text">{{ pv.inclusionRules }}</dd>
                  <dt>{{ v.timeBasis }}</dt><dd class="rpt-text">{{ pv.timeBasis }}</dd></dl>
              } @else if (previewBusy()) { <p class="ww-hint">{{ v.previewLoading }}</p> } @else { <p class="ww-hint">{{ v.previewWaiting }}</p> }
            </div>
            <div class="ww-formfoot">
              <button type="button" class="ww-btn" (click)="cancelForm()">{{ c.cancel }}</button>
              <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ v.save }}</button>
            </div>
          </form>
        </section>
      }

      <div class="ww-tablewrap">
        <table class="ww-table">
          <caption>{{ v.history }}</caption>
          <thead><tr><th scope="col">{{ v.version }}</th><th scope="col">{{ v.status }}</th><th scope="col">{{ v.effective }}</th><th scope="col">{{ v.approvedBy }}</th><th scope="col">{{ v.reasonCol }}</th></tr></thead>
          <tbody>
            @for (x of d.versions; track x.versionNo) {
              <tr><td>v{{ x.versionNo }}&ngsp;</td><td>{{ status(x.status) }}&ngsp;</td><td>{{ x.effectiveFrom }}@if (x.effectiveTo) { - {{ x.effectiveTo }} }&ngsp;</td>
                <td>{{ x.approvedByName ?? c.none }}&ngsp;</td><td>{{ x.changeReason ?? x.supersededReason ?? c.none }}&ngsp;</td></tr>
            }
          </tbody>
        </table>
      </div>
    } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class KpiVersionPage implements OnInit {
  readonly v = rpt.version;
  readonly c = rpt.common;
  readonly f = REPORTS_FORMS;
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly toast = inject(Toast);
  private readonly session = inject(Session);
  private readonly access = inject(ReportsAccess);
  private readonly route = inject(ActivatedRoute);
  private readonly destroyRef = inject(DestroyRef);
  readonly dirty = inject(DirtyTracker);
  private readonly attempt = new OpAttempt();
  private code = '';

  readonly def = signal<KpiDefinition | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly actionError = signal<string | null>(null);
  readonly busy = signal(false);
  readonly formOpen = signal(false);
  readonly texts = signal<Record<string, string>>({});
  readonly effective = signal('');
  readonly changeReason = signal('');
  readonly citation = signal('');
  readonly errs = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly preview = signal<KpiPreview | null>(null);
  readonly previewBusy = signal(false);
  readonly asking = signal<ReasonMode | null>(null);
  readonly reason = signal('');
  readonly reasonErr = signal<string | null>(null);
  private previewSeq = 0;
  private lastPreview = '';

  private readonly zone = computed(() => this.session.me()?.organization.defaultTimeZone ?? 'UTC');
  readonly heading = computed(() => (this.def() ? fmt(this.v.title, { name: this.def()!.name }) : this.v.fallbackTitle));
  readonly draft = computed(() => this.def()?.versions.find((x) => x.status === 'draft') ?? null);
  readonly inForce = computed(() => {
    const d = this.def();
    if (!d) return null;
    return d.versions.find((x) => x.versionNo === d.current?.versionNo) ?? d.versions.find((x) => x.status === 'approved') ?? null;
  });
  readonly fields = computed(() => paramFields(this.def()?.parameterSchema, this.inForce()?.parameters ?? this.draft()?.parameters ?? {}));
  readonly changes = computed(() => {
    const dr = this.draft();
    if (!dr) return [];
    const from = this.inForce()?.parameters ?? {};
    const names = [...new Set([...this.fields().map((x) => x.name), ...Object.keys(dr.parameters)])];
    return names.map((name) => {
      const a = this.word(from[name]);
      const b = this.word(dr.parameters[name]);
      return { name, label: this.fields().find((x) => x.name === name)?.label ?? rpt.params[name] ?? name, from: a, to: b, changed: a !== b };
    });
  });
  readonly showApprove = computed(() => {
    const dr = this.draft();
    return !!dr && (dr.actions.includes('approve') || !!dr.disabledReason);
  });
  readonly canApprove = computed(() => !!this.draft()?.actions.includes('approve'));
  /** Why Draft a new version is off: no reports.administer (server decision draftKpi), or a draft already exists. */
  readonly draftBlock = computed(() => (!this.access.view()?.draftKpi ? this.c.readOnlyAdminister : this.draft() ? this.v.draftExists : null));

  ngOnInit(): void {
    const sub = this.route.paramMap.subscribe((p) => {
      const code = p.get('code') ?? '';
      if (code === this.code) return;
      this.code = code;
      this.formOpen.set(false);
      this.asking.set(null);
      this.def.set(null);
      void this.load();
    });
    this.destroyRef.onDestroy(() => sub.unsubscribe());
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      this.def.set(await this.api.get<KpiDefinition>(`/reports/kpis/${encodeURIComponent(this.code)}`));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.error.set(x);
    }
  }

  fmtN = (t: string, n: number) => fmt(t, { n });
  fam = (f: string) => familyWord(f);
  unit = (u: string) => unitWord(u);
  dir = (d: string) => directionWord(d);
  status = (s: string) => this.v.statuses[s] ?? s;
  inForceLine = (n: number, date: string) => fmt(this.v.inForceLine, { n, date });
  draftedBy = (dr: KpiVersion) => fmt(this.v.draftedBy, { name: dr.createdByName ?? dr.createdBy, when: formatWhen(dr.createdAt, this.zone()) });
  effectiveLine = (date: string) => fmt(this.v.effectiveFrom, { date });
  reasonLine = (reason: string) => fmt(this.v.changeReason, { reason });

  private word(x: unknown): string {
    if (x === true) return rpt.yes;
    if (x === false) return rpt.no;
    const t = paramText(x);
    return t === '' ? this.c.none : t;
  }

  // ------------------------------------------------------------------------------------------------ approve, reject, withdraw

  async approve(dr: KpiVersion): Promise<void> {
    await this.act(`/reports/kpis/${encodeURIComponent(this.code)}/versions/${dr.versionNo}/approve`, { rowVersion: dr.rowVersion }, fmt(this.v.approved, { n: dr.versionNo }));
  }

  ask(mode: ReasonMode): void {
    this.asking.set(mode);
    this.reason.set('');
    this.reasonErr.set(null);
    setTimeout(() => document.getElementById('ver-reason')?.focus());
  }

  closeAsk(): void {
    this.dirty.clear(this.f.versionReason);
    this.asking.set(null);
  }

  async decide(dr: KpiVersion, mode: ReasonMode): Promise<void> {
    const reason = this.reason().trim();
    if (!reason) {
      this.reasonErr.set(this.c.reasonRequired);
      return;
    }
    const ok = await this.act(`/reports/kpis/${encodeURIComponent(this.code)}/versions/${dr.versionNo}/${mode}`, { reason },
      fmt(mode === 'reject' ? this.v.rejected : this.v.withdrawn, { n: dr.versionNo }));
    if (ok) this.closeAsk();
  }

  private async act(path: string, body: unknown, done: string): Promise<boolean> {
    if (this.busy()) return false;
    this.busy.set(true);
    this.actionError.set(null);
    try {
      await this.op.post<KpiVersion>(path, body, this.attempt.op({ path, body }));
      this.attempt.done();
      this.toast.show(done);
      await this.load();
      return true;
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      this.actionError.set(this.message(x));
      if (x.status === 409 || x.status === 412) await this.load();
      return false;
    } finally {
      this.busy.set(false);
    }
  }

  // ------------------------------------------------------------------------------------------------ draft a new version

  openForm(): void {
    if (this.draftBlock()) return;
    this.texts.set(textsOf(this.fields(), this.inForce()?.parameters ?? {}, this.def()?.parameterSchema));
    this.effective.set('');
    this.changeReason.set('');
    this.citation.set('');
    this.errs.set({});
    this.failure.set(null);
    this.preview.set(null);
    this.lastPreview = JSON.stringify(paramsFrom(this.fields(), this.texts()));
    this.formOpen.set(true);
    setTimeout(() => document.getElementById('ver-form-h')?.scrollIntoView?.({ block: 'nearest' }));
  }

  cancelForm(): void {
    this.dirty.clear(this.f.version);
    this.formOpen.set(false);
    this.previewSeq++;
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
    this.askPreview();
  }

  /** The server builds the formula text from the parameters (never the client); a stale answer is ignored. */
  private askPreview(): void {
    const parameters = paramsFrom(this.fields(), this.texts());
    const key = JSON.stringify(parameters);
    if (key === this.lastPreview) return;
    this.lastPreview = key;
    const seq = ++this.previewSeq;
    this.previewBusy.set(true);
    this.preview.set(null);
    this.api.post<KpiPreview>(`/reports/kpis/${encodeURIComponent(this.code)}/preview`, { parameters }).then(
      (p) => {
        if (seq !== this.previewSeq) return;
        this.preview.set(p);
        this.previewBusy.set(false);
        this.errs.set(Object.fromEntries(Object.entries(this.errs()).filter(([k]) => !k.startsWith('p.'))));
      },
      (x) => {
        if (seq !== this.previewSeq) return;
        this.previewBusy.set(false);
        if (!(x instanceof ApiError)) return;
        const fe = Object.fromEntries(Object.entries(fieldErrors(x)).filter(([k]) => k.startsWith('p.')));
        this.errs.set({ ...Object.fromEntries(Object.entries(this.errs()).filter(([k]) => !k.startsWith('p.'))), ...fe });
      },
    );
  }

  async save(d: KpiDefinition): Promise<void> {
    if (this.busy()) return;
    const errs: Record<string, string> = {};
    if (!this.effective()) errs['effectiveFrom'] = this.c.dateRequired;
    if (!this.changeReason().trim()) errs['changeReason'] = this.c.reasonForChangeRequired;
    if (Object.keys(errs).length) {
      this.errs.set({ ...this.errs(), ...errs });
      return;
    }
    const body: Record<string, unknown> = { parameters: paramsFrom(this.fields(), this.texts()), effectiveFrom: this.effective(), changeReason: this.changeReason().trim() };
    if (this.citation().trim()) body['citation'] = this.citation().trim();
    this.busy.set(true);
    this.failure.set(null);
    try {
      const saved = await this.op.post<KpiVersion>(`/reports/kpis/${encodeURIComponent(d.code)}/versions`, body, this.attempt.op(body));
      this.attempt.done();
      this.dirty.clear(this.f.version);
      this.formOpen.set(false);
      this.previewSeq++;
      this.toast.show(fmt(this.v.saved, { n: saved?.versionNo ?? '' }));
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      const fe = fieldErrors(x);
      const known = new Set(['effectiveFrom', 'changeReason', 'citation', ...this.fields().map((p) => `p.${p.name}`)]);
      this.errs.set(Object.fromEntries(Object.entries(fe).filter(([k]) => known.has(k))));
      const unmatched = Object.keys(fe).filter((k) => !known.has(k));
      this.failure.set(!Object.keys(fe).length || unmatched.length ? this.message(x) : null);
    } finally {
      this.busy.set(false);
    }
  }

  private message(x: ApiError): string {
    if (x.status === 412) return this.c.conflict;
    const code = codeOf(x);
    const d = detailOf(x, this.c.failed);
    return code ? `${d} (${code})` : d;
  }
}
