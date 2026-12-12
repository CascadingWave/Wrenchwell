import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input, signal } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { ref, refR3 } from '../../core/strings/refrigerant';
import { StateBanner } from '../../shell/ui';
import { uuidv7 } from '../assets/models';
import { RefrigerantNav, keepsOp } from './refrigerant-pages';
import { itemsOf } from './refrigerant-models';

// ------------------------------------------------------------------------------------------------ models (Run 14 R3, spec 5)

export interface ShadowResult { calculation: string | null; available: boolean; state: string | null; stateReason: string | null; ratePercent: string | null;
  ratePercentExact: string | null; runId: string | null; label: string; reason: string | null }
export interface RestatedItem { oldRunId: string; newRunId: string; oldState: string; newState: string; oldRatePercent: string | null; newRatePercent: string | null;
  actorKind: string; reason: string | null; recordedAt: string }
export interface ProvisionalResult { state: string; presumedRuleSet: string; ratePercent: string | null; ratePercentExact: string | null; label: string }
/** GET /refrigerant/transactions/{id}/calculation (R3): the interpreted result; runId null for a derived state. */
export interface LeakRateResult {
  transactionId: string; applianceId: string; calculation: string | null; state: string; stateReason: string | null; ratePercent: string | null; ratePercentExact: string | null;
  thresholdExact: string | null; ruleSet: string | null; category: string | null; parameterSetCode: string | null; parameterSetVersion: number | null; runId: string | null;
  isCurrent: boolean; steps: Record<string, string>; restated: RestatedItem[]; shadow: ShadowResult | null; provisional: ProvisionalResult | null; siteTzId: string;
}
export interface ApplianceResultItem { transactionId: string; runId: string; occurredOn: string; calculation: string; state: string; stateReason: string | null;
  ratePercent: string | null; ratePercentExact: string | null; superseded: boolean; supersededByRunId: string | null; actorKind: string; reason: string | null; recordedAt: string }
export interface ClockPause { pausedAt: string; resumedAt: string | null; daysShifted: number | null; dueBefore: string | null; dueAfter: string | null }
export interface ApplianceClock { clockId: string; templateCode: string; templateName: string; templateVersion: number | null; versionEffectiveFrom: string | null;
  startLocalDate: string | null; dueLocalDate: string | null; siteTzId: string | null; status: string; daysLeft: number | null; pauseAllowed: boolean; pauses: ClockPause[] }
export interface ClocksPanel { applianceId: string; items: ApplianceClock[]; notPaused: string[] }
export interface RestatementRow { id: string; applianceId: string; applianceTag: string; applianceName: string; oldState: string; newState: string; oldRateExact: string | null;
  newRateExact: string | null; triggerKind: string; recordedAt: string }
export interface SelfTestRun { id: string; outcome: string; reason: string | null; casesTotal: number; casesPassed: number; casesFailed: number; vectorSetVersion: string;
  vectorStatus: string; ranAt: string; cases?: { calculation: string; version: number; caseId: string; passed: boolean }[] }

/** The words of a result state (spec 7 labels: Exceeds, Does not exceed, Unknown, Needs review, Not required). */
export const resultText = (state: string | null | undefined): string => (state ? (refR3.states[state] ?? state.replace(/_/g, ' ')) : refR3.states['unknown']);
/** "10.00 (exact 10.004)", the display rate only when the exact one says nothing more, '' when the result has no number (never a zero). */
export function rateLine(display: string | null | undefined, exact: string | null | undefined): string {
  if (!display) return '';
  if (!exact || exact.replace(/0+$/, '').replace(/\.$/, '') === display.replace(/0+$/, '').replace(/\.$/, '')) return `${display} %`;
  return fmt(refR3.result.exactLine, { display, exact: exact.replace(/0+$/, '') });
}

// ------------------------------------------------------------------------------------------------ screen 1: the result panel

/**
 * Run 14 R3 (REF-23, REF-24, REF-25; spec 8 screen 1): the result panel of a transaction: the state chip, the display and exact rate, the threshold,
 * the arithmetic steps, the parameter set and version, the "restated by" chain, the provisional result (never the record) and the gray shadow
 * section "not the record". It shows the API's interpretation only; it never decides a state.
 */
@Component({
  selector: 'ww-ref-result-panel',
  imports: [RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.rr-shadow{background:var(--ww-surface-2);border:1px dashed var(--ww-border);border-radius:var(--ww-radius);padding:var(--ww-s3);color:var(--ww-text-2)}`],
  template: `
    @if (result(); as r) {
      <section class="ww-card" aria-labelledby="rr-h" data-testid="ref-result-panel"><h2 id="rr-h">{{ s.title }}</h2>
        <p><span class="ww-chip" [class.ww-chip--warning]="r.state === 'exceeds'" data-testid="ref-result-state">{{ stateText() }}</span>
          @if (r.stateReason) { <span class="ww-muted"> {{ reasonText() }}</span> }</p>
        <dl class="ww-kv">
          @if (rate()) { <dt>{{ s.rate }}</dt><dd data-testid="ref-result-rate">{{ rate() }}</dd> }
          @if (r.thresholdExact) { <dt>{{ s.threshold }}</dt><dd>{{ r.thresholdExact }} %</dd> }
          @if (r.parameterSetCode) { <dt>{{ s.parameterSet }}</dt><dd>{{ paramLine() }}</dd> }
          @if (r.ruleSet) { <dt>{{ s.ruleSet }}</dt><dd>{{ r.ruleSet }}</dd> }
        </dl>
        @if (stepRows().length) {
          <details><summary>{{ s.steps }}</summary>
            <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.steps }}</caption>
              <thead><tr><th scope="col">{{ s.step }}</th><th scope="col">{{ s.value }}</th></tr></thead>
              <tbody>@for (e of stepRows(); track e[0]) { <tr><td>{{ e[0] }}</td><td>{{ e[1] }}</td></tr> }</tbody></table></div>
          </details>
        }
        @if (r.restated.length) {
          <h3>{{ s.restated }}</h3>
          <ul data-testid="ref-result-restated">@for (x of r.restated; track x.newRunId) {
            <li>{{ restatedLine(x) }}</li>
          }</ul>
        }
        @if (r.provisional; as p) {
          <div class="rr-shadow" data-testid="ref-result-provisional"><h3>{{ s.provisionalTitle }}</h3><p>{{ provisionalLine(p) }}</p></div>
        }
        @if (r.shadow; as sh) {
          <div class="rr-shadow" data-testid="ref-result-shadow" role="note"><h3>{{ s.shadowTitle }}</h3>
            @if (sh.available) { <p>{{ shadowLine(sh) }}</p> } @else { <p>{{ s.shadowNotAvailable }}</p> }</div>
        }
        <p><a [routerLink]="['/refrigerant/appliances', r.applianceId, 'results']">{{ s.history }}</a> &middot;
          <a [routerLink]="['/refrigerant/appliances', r.applianceId, 'clocks']">{{ s.clocks }}</a></p>
      </section>
    }
  `,
})
export class ResultPanel {
  readonly result = input<LeakRateResult | null>(null);
  readonly s = refR3.result;
  readonly stateText = computed(() => resultText(this.result()?.state));
  readonly reasonText = computed(() => { const r = this.result()?.stateReason; return r ? (refR3.reasons[r] ?? r.replace(/_/g, ' ')) : ''; });
  readonly rate = computed(() => rateLine(this.result()?.ratePercent, this.result()?.ratePercentExact));
  readonly stepRows = computed(() => Object.entries(this.result()?.steps ?? {}));
  readonly paramLine = computed(() => { const r = this.result(); return r ? fmt(refR3.result.parameterLine, { code: r.parameterSetCode ?? '', version: String(r.parameterSetVersion ?? '') }) : ''; });
  restatedLine = (x: RestatedItem) => fmt(refR3.result.restatedLine, { from: resultText(x.oldState), to: resultText(x.newState), who: x.actorKind.replace(/_/g, ' '), when: x.recordedAt,
    why: x.reason ?? ref.common.dash });
  shadowLine = (sh: ShadowResult) => fmt(refR3.result.shadowLine, { state: resultText(sh.state), rate: rateLine(sh.ratePercent, sh.ratePercentExact) || ref.common.dash });
  provisionalLine = (p: ProvisionalResult) => fmt(refR3.result.provisionalLine, { set: p.presumedRuleSet, state: resultText(p.state), rate: rateLine(p.ratePercent, p.ratePercentExact) || ref.common.dash });
}

// ------------------------------------------------------------------------------------------------ screen 2: the appliance results history

/** Run 14 R3 (REF-24; spec 8 screen 2): /refrigerant/appliances/:id/results: the series by occurred date, "as calculated" and "restated" side by side. */
@Component({
  selector: 'ww-ref-results',
  imports: [RouterLink, StateBanner, RefrigerantNav],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li><a routerLink="/refrigerant/appliances">{{ n.appliances }}</a></li>
      <li><a [routerLink]="['/refrigerant/appliances', id]">{{ s.appliance }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    <ww-ref-nav />
    <label class="ww-check"><input type="checkbox" [checked]="superseded()" (change)="toggle($any($event.target).checked)" /> {{ s.showRestated }}</label>
    <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
    @if (rows(); as list) {
      @if (list.length) {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table" data-testid="ref-results"><caption class="ww-sr">{{ s.title }}</caption>
          <thead><tr><th scope="col">{{ s.occurred }}</th><th scope="col">{{ s.asCalculated }}</th><th scope="col">{{ s.restatedCol }}</th><th scope="col">{{ s.by }}</th></tr></thead>
          <tbody>@for (x of list; track x.runId) {
            <tr [class.ww-muted]="x.superseded"><td><a [routerLink]="['/refrigerant/transactions', x.transactionId]">{{ x.occurredOn }}</a></td>
              <td>{{ line(x) }}</td><td>@if (x.superseded) { {{ s.restatedBy }} {{ successorLine(x) }} } @else { {{ s.current }} }</td>
              <td>{{ x.actorKind.replace('_', ' ') }}@if (x.reason) { ({{ x.reason }}) }</td></tr>
          }</tbody></table></div>
      } @else { <p class="ww-muted">{{ s.empty }}</p> }
    } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class ApplianceResultsPage implements OnInit {
  readonly s = refR3.history;
  readonly c = ref.common;
  readonly n = ref.nav;
  private readonly api = inject(Api);
  readonly id = inject(ActivatedRoute).snapshot.paramMap.get('id') ?? '';
  readonly superseded = signal(true);
  readonly rows = signal<ApplianceResultItem[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  line = (x: ApplianceResultItem) => `${resultText(x.state)}${rateLine(x.ratePercent, x.ratePercentExact) ? ', ' + rateLine(x.ratePercent, x.ratePercentExact) : ''}`;
  successorLine = (x: ApplianceResultItem) => { const n = this.rows()?.find((r) => r.runId === x.supersededByRunId); return n ? this.line(n) : ref.common.dash; };

  ngOnInit(): void { void this.load(); }

  toggle(v: boolean): void { this.superseded.set(v); void this.load(); }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      this.rows.set(itemsOf<ApplianceResultItem>(await this.api.get(`/refrigerant/appliances/${this.id}/results?includeSuperseded=${this.superseded()}`)));
    } catch (x) { this.error.set(x as ApiError); }
  }
}

// ------------------------------------------------------------------------------------------------ screen 3: the appliance clocks panel

/**
 * Run 14 R3 (REF-30 to REF-35; spec 8 screen 3): /refrigerant/appliances/:id/clocks: each clock with its due date in the zone stored at its start
 * (named), days left, template version and effective date, the pause history with both dates, and what did not pause.
 */
@Component({
  selector: 'ww-ref-clocks',
  imports: [RouterLink, StateBanner, RefrigerantNav],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li><a routerLink="/refrigerant/appliances">{{ n.appliances }}</a></li>
      <li><a [routerLink]="['/refrigerant/appliances', id]">{{ s.appliance }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}
      <span class="ww-chip ww-chip--neutral">{{ s.unverified }}</span></p></div></div>
    <ww-ref-nav />
    <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
    @if (panel(); as p) {
      @if (p.items.length) {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table" data-testid="ref-clocks"><caption class="ww-sr">{{ s.title }}</caption>
          <thead><tr><th scope="col">{{ s.clock }}</th><th scope="col">{{ s.version }}</th><th scope="col">{{ s.start }}</th><th scope="col">{{ s.due }}</th>
            <th scope="col">{{ s.daysLeft }}</th><th scope="col">{{ s.status }}</th><th scope="col">{{ s.pauses }}</th></tr></thead>
          <tbody>@for (k of p.items; track k.clockId) {
            <tr><td>{{ k.templateName }} <span class="ww-muted">({{ k.templateCode }})</span></td>
              <td>{{ versionLine(k) }}</td><td>{{ k.startLocalDate ?? c.dash }}</td><td>{{ k.dueLocalDate ?? c.dash }} ({{ k.siteTzId ?? c.dash }})</td>
              <td>{{ k.daysLeft ?? c.dash }}</td><td>{{ statusText(k.status) }}</td>
              <td>@if (k.pauses.length) { @for (x of k.pauses; track x.pausedAt) { <div>{{ pauseLine(x) }}</div> } } @else if (!k.pauseAllowed) { {{ s.noPause }} } @else { {{ c.dash }} }</td></tr>
          }</tbody></table></div>
      } @else { <p class="ww-muted">{{ s.empty }}</p> }
      <h2>{{ s.notPausedTitle }}</h2>
      <ul data-testid="ref-clocks-not-paused">@for (t of p.notPaused; track t) { <li>{{ t }}</li> }</ul>
    } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class ApplianceClocksPage implements OnInit {
  readonly s = refR3.clocks;
  readonly c = ref.common;
  readonly n = ref.nav;
  private readonly api = inject(Api);
  readonly id = inject(ActivatedRoute).snapshot.paramMap.get('id') ?? '';
  readonly panel = signal<ClocksPanel | null>(null);
  readonly error = signal<ApiError | null>(null);
  statusText = (st: string) => refR3.clockStatuses[st] ?? st.replace(/_/g, ' ');
  versionLine = (k: ApplianceClock) => (k.templateVersion ? fmt(refR3.clocks.versionLine, { v: String(k.templateVersion), from: k.versionEffectiveFrom ?? ref.common.dash }) : ref.common.dash);
  pauseLine = (x: ClockPause) => fmt(refR3.clocks.pauseLine, { from: x.pausedAt, to: x.resumedAt ?? refR3.clocks.stillPaused, days: String(x.daysShifted ?? 0) });

  ngOnInit(): void { void this.load(); }

  async load(): Promise<void> {
    this.error.set(null);
    try { this.panel.set(await this.api.get<ClocksPanel>(`/refrigerant/appliances/${this.id}/clocks`)); } catch (x) { this.error.set(x as ApiError); }
  }
}

// ------------------------------------------------------------------------------------------------ screen 5: calculations self-test

/** Run 14 R3 (REF-26; spec 8 screen 5): /refrigerant/self-test (calculations.administer): "Run self-test", the last results, the draft label. */
@Component({
  selector: 'ww-ref-selftest',
  imports: [StateBanner, RefrigerantNav],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      <div class="ww-actions"><button type="button" class="ww-btn ww-btn--primary" [disabled]="busy()" (click)="run()">{{ busy() ? s.running : s.run }}</button></div></div>
    <ww-ref-nav />
    @if (failure()) { <p class="ww-error" role="alert">{{ failure() }}</p> }
    <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
    @if (runs(); as list) {
      @if (list.length) {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table" data-testid="ref-selftest"><caption class="ww-sr">{{ s.title }}</caption>
          <thead><tr><th scope="col">{{ s.ranAt }}</th><th scope="col">{{ s.outcome }}</th><th scope="col">{{ s.cases }}</th><th scope="col">{{ s.vectors }}</th></tr></thead>
          <tbody>@for (x of list; track x.id) {
            <tr><td>{{ x.ranAt }}</td><td>{{ x.outcome === 'passed' ? s.passed : s.failed }}@if (x.reason) { ({{ x.reason }}) }</td>
              <td>{{ casesLine(x) }}</td><td>{{ x.vectorSetVersion }} @if (x.vectorStatus === 'draft') { <span class="ww-chip ww-chip--neutral">{{ s.draft }}</span> }</td></tr>
          }</tbody></table></div>
      } @else { <p class="ww-muted">{{ s.empty }}</p> }
    } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class SelfTestPage implements OnInit {
  readonly s = refR3.selfTest;
  readonly c = ref.common;
  private readonly api = inject(Api);
  readonly runs = signal<SelfTestRun[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  private op: string | null = null;
  casesLine = (x: SelfTestRun) => fmt(refR3.selfTest.casesLine, { passed: String(x.casesPassed), total: String(x.casesTotal) });

  ngOnInit(): void { void this.load(); }

  async load(): Promise<void> {
    this.error.set(null);
    try { this.runs.set(itemsOf<SelfTestRun>(await this.api.get('/calculations/self-test/runs'))); } catch (x) { this.error.set(x as ApiError); }
  }

  async run(): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.failure.set(null);
    this.op ??= uuidv7();
    try {
      await this.api.post('/calculations/self-test', {}, { 'X-Client-Operation-Id': this.op });
      this.op = null;
      await this.load();
    } catch (x) {
      if (!keepsOp(x)) this.op = null;
      this.failure.set((x as ApiError)?.problem?.detail ?? refR3.selfTest.notRun);
    } finally {
      this.busy.set(false);
    }
  }
}

// ------------------------------------------------------------------------------------------------ screen 7: restated appliances

/** Run 14 R3 (REF-24; spec 8 screen 7): /refrigerant/restated: the appliances whose result a recalculation restated (state changed), newest first. */
@Component({
  selector: 'ww-ref-restated',
  imports: [RouterLink, StateBanner, RefrigerantNav],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    <ww-ref-nav />
    <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
    @if (rows(); as list) {
      @if (list.length) {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table" data-testid="ref-restated"><caption class="ww-sr">{{ s.title }}</caption>
          <thead><tr><th scope="col">{{ s.appliance }}</th><th scope="col">{{ s.change }}</th><th scope="col">{{ s.trigger }}</th><th scope="col">{{ s.when }}</th></tr></thead>
          <tbody>@for (x of list; track x.id) {
            <tr><td><a [routerLink]="['/refrigerant/appliances', x.applianceId, 'results']">{{ x.applianceTag }} {{ x.applianceName }}</a></td>
              <td>{{ change(x) }}</td><td>{{ trigger(x.triggerKind) }}</td><td>{{ x.recordedAt }}</td></tr>
          }</tbody></table></div>
      } @else { <p class="ww-muted">{{ s.empty }}</p> }
    } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class RestatedPage implements OnInit {
  readonly s = refR3.restatedList;
  readonly c = ref.common;
  private readonly api = inject(Api);
  readonly session = inject(Session);
  readonly rows = signal<RestatementRow[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  change = (x: RestatementRow) => fmt(refR3.restatedList.changeLine, { from: resultText(x.oldState), to: resultText(x.newState) });
  trigger = (k: string) => refR3.triggers[k] ?? k.replace(/_/g, ' ');

  ngOnInit(): void { void this.load(); }

  async load(): Promise<void> {
    this.error.set(null);
    try { this.rows.set(itemsOf<RestatementRow>(await this.api.get('/refrigerant/restatements'))); } catch (x) { this.error.set(x as ApiError); }
  }
}
