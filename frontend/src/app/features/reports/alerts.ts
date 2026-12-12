import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { OpApi } from '../work-orders/op-api';
import { PeopleSearch } from './people-search';
import { ReportsAccess } from './reports-access';
import { KpiListItem, OpAttempt, REPORTS_FORMS, codeOf, detailOf, fieldErrors, formatWhen } from './reports-models';
import { AlertRule, cellText } from './reports-r3';
import { rpt } from './reports-strings';

const COMPARISONS = ['below', 'above', 'below_target', 'above_target'];
const FIXED = new Set(['below', 'above']);
type Action = 'pause' | 'resume' | 'retire';

/**
 * scr-kpi-alerts "KPI alerts" (/reports/alerts; RPT-04-AC6/AC9; orchestrator R3 ruling: recipients are people of the organization only).
 * GET /reports/alerts lists the rules (KPI, scope, condition, who is told, state). New and Edit open kpi-alert-form: the KPI from the server's
 * KPI library, the people from the server's picker GET /reports/people (id and name only; never an address field); POST /reports/alerts or
 * PUT /reports/alerts/{id} with X-Client-Operation-Id; refusals at their field. Pause, Resume and Retire ask for a reason and post the row
 * version (never a DELETE). Editing needs the server's alerts decision (reports.edit).
 */
@Component({
  selector: 'ww-kpi-alerts',
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.rpt-form{max-width:640px;min-width:0}.rpt-form .ww-input,.rpt-form .ww-textarea,.rpt-form .ww-select{width:100%;max-width:100%;box-sizing:border-box}
    fieldset{border:0;padding:0;margin:0 0 var(--ww-s3);min-width:0}.rpt-checks{list-style:none;margin:0;padding:0;display:grid;gap:var(--ww-s1)}
    td{overflow-wrap:anywhere}.rpt-acts{display:flex;flex-wrap:wrap;gap:var(--ww-s2)}`],
  template: `
    <nav class="ww-crumbs" [attr.aria-label]="c.breadcrumb"><ol><li>{{ c.reports }}&ngsp;</li><li><a routerLink="/reports/kpi/targets">{{ rpt.targets.title }}</a>&ngsp;</li>
      <li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      @if (canEdit() && !formOpen()) { <div class="ww-actions"><button type="button" class="ww-btn ww-btn--primary" (click)="openForm(null)">{{ s.add }}</button></div> }
    </div>
    @if (!canEdit()) { <p class="ww-hint">{{ s.readOnly }}</p> }
    @if (formOpen()) {
      <section class="ww-card" aria-labelledby="al-form-h">
        <h2 id="al-form-h">{{ editing() ? s.formEdit : s.formNew }}</h2>
        <form class="ww-form rpt-form" [attr.data-ww-form]="f.alert" novalidate (submit)="$event.preventDefault(); save()">
          @if (failure(); as fl) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ fl }}</p></div></div> }
          @let e = errs();
          <fieldset [attr.aria-describedby]="e['recipients'] ? 'al-who-e' : 'al-who-h'">
            <legend>{{ s.who }} <span class="ww-req">{{ c.req }}</span></legend>
            <span class="ww-hint" id="al-who-h">{{ s.whoHint }}</span>
            <div class="ww-field"><label for="al-who-q">{{ c.findPerson }}</label>
              <input #alwhoq id="al-who-q" class="ww-input" type="search" autocomplete="off" [value]="pick.term()" (input)="pick.typed(alwhoq.value)"
                (keydown.enter)="$event.preventDefault()" aria-describedby="al-who-qh" />
              <span class="ww-hint" id="al-who-qh">{{ c.findPersonHint }}</span></div>
            @if (!pick.shown().length) { <p class="ww-hint">{{ s.noPeople }}</p> }
            <ul class="rpt-checks">
              @for (p of pick.shown(); track p.id) {
                <li><label><input type="checkbox" name="recipients" [value]="p.id" [checked]="who().has(p.id)" (change)="flip(p.id)"> {{ p.name }}</label></li>
              }
            </ul>
            @if (e['recipients']) { <span class="ww-error" id="al-who-e">{{ e['recipients'] }}</span> }
          </fieldset>
          <div class="ww-field" [class.is-invalid]="!!e['name']"><label for="al-name">{{ s.name }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="al-name" name="name" maxlength="80" [value]="name()" (input)="name.set($any($event.target).value); drop('name')"
              [attr.aria-invalid]="e['name'] ? 'true' : null" [attr.aria-describedby]="e['name'] ? 'al-name-e' : null">
            @if (e['name']) { <span class="ww-error" id="al-name-e">{{ e['name'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="!!e['kpiCode']"><label for="al-kpi">{{ s.kpi }} <span class="ww-req">{{ c.req }}</span></label>
            <select class="ww-select" id="al-kpi" name="kpiCode" [value]="kpi()" (change)="kpi.set($any($event.target).value); drop('kpiCode')"
              [attr.aria-invalid]="e['kpiCode'] ? 'true' : null" [attr.aria-describedby]="e['kpiCode'] ? 'al-kpi-e' : null">
              <option value="">{{ s.chooseKpi }}</option>
              @for (k of kpis(); track k.code) { <option [value]="k.code" [selected]="k.code === kpi()">{{ k.name }}</option> }
            </select>
            @if (e['kpiCode']) { <span class="ww-error" id="al-kpi-e">{{ e['kpiCode'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="!!e['siteId']"><label for="al-site">{{ s.site }} <span class="ww-req">{{ c.opt }}</span></label>
            <select class="ww-select" id="al-site" name="siteId" [value]="site()" (change)="site.set($any($event.target).value); drop('siteId')"
              [attr.aria-describedby]="e['siteId'] ? 'al-site-e' : null">
              <option value="">{{ s.allSites }}</option>
              @for (st of sites(); track st.id) { <option [value]="st.id" [selected]="st.id === site()">{{ st.name }}</option> }
            </select>
            @if (e['siteId']) { <span class="ww-error" id="al-site-e">{{ e['siteId'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="!!e['comparison']"><label for="al-cmp">{{ s.condition }} <span class="ww-req">{{ c.req }}</span></label>
            <select class="ww-select" id="al-cmp" name="comparison" [value]="comparison()" (change)="comparison.set($any($event.target).value); drop('comparison')"
              [attr.aria-invalid]="e['comparison'] ? 'true' : null" [attr.aria-describedby]="e['comparison'] ? 'al-cmp-e' : null">
              <option value="">{{ c.choiceRequired }}</option>
              @for (k of comparisons; track k) { <option [value]="k" [selected]="k === comparison()">{{ s.comparisons[k] }}</option> }
            </select>
            @if (e['comparison']) { <span class="ww-error" id="al-cmp-e">{{ e['comparison'] }}</span> }</div>
          @if (fixed()) {
            <div class="ww-field" [class.is-invalid]="!!e['threshold']"><label for="al-thr">{{ s.threshold }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input" id="al-thr" type="number" step="any" name="threshold" [value]="threshold()" (input)="threshold.set($any($event.target).value); drop('threshold')"
                [attr.aria-invalid]="e['threshold'] ? 'true' : null" [attr.aria-describedby]="e['threshold'] ? 'al-thr-e' : null">
              @if (e['threshold']) { <span class="ww-error" id="al-thr-e">{{ e['threshold'] }}</span> }</div>
          }
          <div class="ww-field" [class.is-invalid]="!!e['cooldownHours']"><label for="al-cd">{{ s.cooldown }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" id="al-cd" type="number" min="0" step="1" name="cooldownHours" [value]="cooldown()" (input)="cooldown.set($any($event.target).value); drop('cooldownHours')"
              [attr.aria-invalid]="e['cooldownHours'] ? 'true' : null" [attr.aria-describedby]="e['cooldownHours'] ? 'al-cd-e' : 'al-cd-h'">
            <span class="ww-hint" id="al-cd-h">{{ s.cooldownHint }}</span>
            @if (e['cooldownHours']) { <span class="ww-error" id="al-cd-e">{{ e['cooldownHours'] }}</span> }</div>
          <div class="ww-formfoot">
            <button type="button" class="ww-btn" (click)="cancel()">{{ c.cancel }}</button>
            <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.save }}</button>
          </div>
        </form>
      </section>
    }
    @if (acting(); as a) {
      <section class="ww-card" role="dialog" aria-modal="false" aria-labelledby="al-act-h">
        <h2 id="al-act-h">{{ actionTitle(a.kind, a.rule) }}</h2>
        <div class="rpt-form">
          @if (actFailure(); as fl) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ fl }}</p></div></div> }
          <div class="ww-field" [class.is-invalid]="!!actErr()"><label for="al-act-reason">{{ s.reason }} <span class="ww-req">{{ c.opt }}</span></label>
            <textarea class="ww-textarea" id="al-act-reason" name="reason" rows="2" maxlength="500" [value]="actReason()" (input)="actReason.set($any($event.target).value); actErr.set(null)"
              [attr.aria-invalid]="actErr() ? 'true' : null" [attr.aria-describedby]="actErr() ? 'al-act-e' : null"></textarea>
            @if (actErr(); as re) { <span class="ww-error" id="al-act-e">{{ re }}</span> }</div>
          <div class="ww-formfoot">
            <button type="button" class="ww-btn" (click)="acting.set(null)">{{ s.keep }}</button>
            <button type="button" class="ww-btn ww-btn--primary" [disabled]="busy()" (click)="act(a.kind, a.rule)">{{ s.actionSubmit[a.kind] }}</button>
          </div>
        </div>
      </section>
    }
    @if (error(); as e) { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    @else if (rules(); as list) {
      @if (!list.length) { <div class="ww-empty"><h2>{{ s.empty }}</h2></div> }
      @else {
        <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.name }}</th><th scope="col">{{ s.kpi }}</th><th scope="col">{{ s.site }}</th><th scope="col">{{ s.condition }}</th>
            <th scope="col">{{ s.who }}</th><th scope="col">{{ s.lastFired }}</th><th scope="col">{{ s.state }}</th><th scope="col">{{ s.actions }}</th></tr></thead>
          <tbody>
            @for (r of list; track r.id) {
              <tr>
                <td class="ww-rec">{{ r.name }}&ngsp;</td>
                <td>{{ r.kpiName }}&ngsp;</td>
                <td>{{ r.siteId ? (r.siteName ?? r.siteId) : s.allSites }}&ngsp;</td>
                <td>{{ conditionText(r) }}&ngsp;</td>
                <td>{{ whoText(r) }}&ngsp;</td>
                <td>{{ r.lastFiredAt ? when(r.lastFiredAt) : s.never }}&ngsp;</td>
                <td>{{ stateText(r) }}&ngsp;</td>
                <td><span class="rpt-acts">
                  @if (canEdit() && r.state !== 'retired') {
                    <button type="button" class="ww-btn ww-btn-sm" (click)="openForm(r)">{{ s.edit }}</button>
                    @if (r.state === 'paused') { <button type="button" class="ww-btn ww-btn-sm" (click)="ask('resume', r)">{{ s.resume }}</button> }
                    @else { <button type="button" class="ww-btn ww-btn-sm" (click)="ask('pause', r)">{{ s.pause }}</button> }
                    <button type="button" class="ww-btn ww-btn-sm" (click)="ask('retire', r)">{{ s.retire }}</button>
                  }
                </span></td>
              </tr>
            }
          </tbody></table></div>
      }
    } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class KpiAlertsPage implements OnInit {
  readonly rpt = rpt;
  readonly s = rpt.alerts;
  readonly c = rpt.common;
  readonly f = REPORTS_FORMS;
  readonly comparisons = COMPARISONS;
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly toast = inject(Toast);
  private readonly session = inject(Session);
  private readonly access = inject(ReportsAccess);
  readonly dirty = inject(DirtyTracker);
  private readonly attempt = new OpAttempt();
  private readonly actAttempt = new OpAttempt();

  readonly rules = signal<AlertRule[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly kpis = signal<KpiListItem[]>([]);
  readonly formOpen = signal(false);
  readonly editing = signal<AlertRule | null>(null);
  readonly name = signal('');
  readonly kpi = signal('');
  readonly site = signal('');
  readonly comparison = signal('');
  readonly threshold = signal('');
  readonly cooldown = signal('');
  readonly who = signal(new Set<string>());
  /** Run 17 R4 (F1934): "Who is told" searches every person (GET /reports/people?q=); chosen people stay chosen. */
  readonly pick = new PeopleSearch(this.api, this.who);
  // orchestrator R3-R5 gate item 4: no search fires after the page is gone
  private readonly stopPick = inject(DestroyRef).onDestroy(() => this.pick.cancel());
  readonly errs = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  readonly acting = signal<{ kind: Action; rule: AlertRule } | null>(null);
  readonly actReason = signal('');
  readonly actErr = signal<string | null>(null);
  readonly actFailure = signal<string | null>(null);

  readonly sites = computed(() => this.session.me()?.sites ?? []);
  readonly fixed = computed(() => FIXED.has(this.comparison()));
  readonly canEdit = computed(() => {
    const v = this.access.view();
    return typeof v?.alerts === 'boolean' ? v.alerts : this.session.can('reports.edit');
  });

  ngOnInit(): void {
    void this.load();
    this.api.get<KpiListItem[]>('/reports/kpis').then((k) => this.kpis.set(Array.isArray(k) ? k : []), () => this.kpis.set([]));
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      const l = await this.api.get<AlertRule[]>('/reports/alerts');
      this.rules.set(Array.isArray(l) ? l : []);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.error.set(x);
    }
  }


  conditionText = (r: AlertRule) => fmt(this.s.conditionText[r.comparison] ?? r.comparison, { n: typeof r.threshold === 'number' ? cellText(r.threshold) : '' });
  whoText = (r: AlertRule) => (r.recipients ?? []).map((x) => x.name ?? x.userId).join(', ') || this.c.none;
  stateText = (r: AlertRule) => (r.state === 'paused' && r.pausedReason ? `${this.s.states['paused']}: ${r.pausedReason}` : (this.s.states[r.state] ?? r.state));
  when = (iso: string) => formatWhen(iso, this.session.me()?.organization?.defaultTimeZone ?? 'UTC');
  actionTitle = (k: Action, r: AlertRule) => fmt(this.s.actionTitle[k], { name: r.name });

  flip(id: string): void {
    const next = new Set(this.who());
    if (next.has(id)) next.delete(id);
    else next.add(id);
    this.who.set(next);
    this.drop('recipients');
  }

  drop(key: string): void {
    if (!(key in this.errs())) return;
    const next = { ...this.errs() };
    delete next[key];
    this.errs.set(next);
  }

  openForm(r: AlertRule | null): void {
    if (!this.canEdit()) return;
    this.acting.set(null);
    this.editing.set(r);
    this.name.set(r?.name ?? '');
    this.kpi.set(r?.kpiCode ?? '');
    this.site.set(r?.siteId ?? '');
    this.comparison.set(r?.comparison ?? '');
    this.threshold.set(typeof r?.threshold === 'number' ? String(r.threshold) : '');
    this.cooldown.set(r ? String(r.cooldownHours) : '');
    this.who.set(new Set((r?.recipients ?? []).map((x) => x.userId)));
    this.pick.remember((r?.recipients ?? []).map((x) => ({ id: x.userId, name: x.name })));
    this.errs.set({});
    this.failure.set(null);
    this.formOpen.set(true);
    this.pick.cancel(); // item 4: the form opens afresh - a search typed before does not fire into it
    if (!this.pick.loaded() || this.pick.term()) {
      this.pick.reset();
      void this.pick.load();
    }
    setTimeout(() => document.getElementById('al-name')?.focus());
  }

  cancel(): void {
    this.pick.cancel(); // item 4: a typed search does not fire after the form closed
    this.dirty.clear(this.f.alert);
    this.formOpen.set(false);
    this.editing.set(null);
  }

  async save(): Promise<void> {
    if (this.busy()) return;
    const errs: Record<string, string> = {};
    const name = this.name().trim();
    if (!name) errs['name'] = this.s.nameRequired;
    if (!this.kpi()) errs['kpiCode'] = this.s.kpiRequired;
    if (!this.comparison()) errs['comparison'] = this.s.conditionRequired;
    const t = this.threshold().trim();
    const tn = Number(t);
    if (this.fixed() && (t === '' || !Number.isFinite(tn))) errs['threshold'] = this.s.thresholdRequired;
    if (!this.who().size) errs['recipients'] = this.s.whoRequired;
    const cd = this.cooldown().trim();
    if (cd !== '' && !Number.isInteger(Number(cd))) errs['cooldownHours'] = this.c.numberRequired;
    if (Object.keys(errs).length) {
      this.errs.set(errs);
      return;
    }
    const r = this.editing();
    const body = {
      name, kpiCode: this.kpi(), siteId: this.site() || null, comparison: this.comparison(), threshold: this.fixed() ? tn : null,
      thresholdSource: this.fixed() ? 'fixed' : 'target', cooldownHours: cd === '' ? null : Number(cd), recipients: [...this.who()],
      ...(r ? { rowVersion: r.rowVersion } : {}),
    };
    this.busy.set(true);
    this.failure.set(null);
    try {
      if (r) await this.op.put<AlertRule>(`/reports/alerts/${encodeURIComponent(r.id)}`, body, this.attempt.op(body));
      else await this.op.post<AlertRule>('/reports/alerts', body, this.attempt.op(body));
      this.attempt.done();
      this.dirty.clear(this.f.alert);
      this.formOpen.set(false);
      this.editing.set(null);
      this.toast.show(this.s.saved);
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      const fe = fieldErrors(x);
      const known = new Set(['name', 'kpiCode', 'siteId', 'comparison', 'threshold', 'cooldownHours', 'recipients']);
      this.errs.set(Object.fromEntries(Object.entries(fe).filter(([k]) => known.has(k))));
      if (!Object.keys(fe).length || Object.keys(fe).some((k) => !known.has(k))) {
        const code = codeOf(x);
        const msg = x.status === 412 ? this.c.conflict : detailOf(x, this.c.failed);
        this.failure.set(code ? `${msg} (${code})` : msg);
      }
    } finally {
      this.busy.set(false);
    }
  }

  ask(kind: Action, rule: AlertRule): void {
    this.actReason.set('');
    this.actErr.set(null);
    this.actFailure.set(null);
    this.acting.set({ kind, rule });
    setTimeout(() => document.getElementById('al-act-reason')?.focus());
  }

  async act(kind: Action, rule: AlertRule): Promise<void> {
    if (this.busy()) return;
    const body = { reason: this.actReason().trim() || null, rowVersion: rule.rowVersion };
    this.busy.set(true);
    this.actFailure.set(null);
    try {
      await this.op.post<AlertRule>(`/reports/alerts/${encodeURIComponent(rule.id)}/${kind}`, body, this.actAttempt.op({ id: rule.id, kind, ...body }));
      this.actAttempt.done();
      this.acting.set(null);
      this.toast.show(this.s.done[kind]);
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.actAttempt.done(x);
      const fe = fieldErrors(x);
      if (fe['reason']) this.actErr.set(fe['reason']);
      else this.actFailure.set(detailOf(x, x.status === 412 ? this.c.conflict : this.c.failed));
    } finally {
      this.busy.set(false);
    }
  }
}
