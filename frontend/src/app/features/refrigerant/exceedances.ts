import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { DirtyTracker } from '../../shell/dirty';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { ref, refR4 } from '../../core/strings/refrigerant';
import { StateBanner } from '../../shell/ui';
import { uuidv7 } from '../assets/models';
import { WoDialog } from '../work-orders/dialog';
import { RefrigerantNav, keepsOp } from './refrigerant-pages';
import { itemsOf } from './refrigerant-models';

// ------------------------------------------------------------------------------------------------ models (Run 14 R4, spec R4 section 5; U7)

export interface Opt { code: string; label: string }
export interface ExRow { id: string; applianceId: string; title: string; exceedanceDate: string; outcome: string; overdue: boolean; lateDiscovered: boolean; repairDue: string | null }
export interface ExChange { kind: string; actorKind: string; actorId: string | null; actorName: string | null; at: string; reason: string | null; oldValue: string | null; newValue: string | null }
export interface ExClock {
  clockId: string; templateCode: string; templateName: string; status: string; startLocalDate: string; dueLocalDate: string; originalDueLocalDate: string; siteTzId: string;
  daysLeft: number; variant: string | null; variantLabel: string | null; startEvent: string; changes: ExChange[]; links: { calculationRunId: string | null; transactionId: string | null };
}
export interface ExTest { id: string; kind: string; status: string; leakEntryId: string | null; testMethod: string | null; performedOn: string | null; lateLabel: string | null }
export interface ExLeak { id: string; status: string; location: string | null; component: string | null; repairedOn: string | null; notRepairedReason: string | null; tests: ExTest[] }
export interface ExDetail {
  id: string; applianceId: string; calcRunId: string; transactionId: string | null; transactionNote: string | null; exceedanceDate: string; ratePercentExact: string | null;
  rateDisplay: string | null; threshold: string | null; ruleSet: string; lateDiscovered: boolean; shutdownRequired: boolean; chainState: string; leaks: ExLeak[]; tests: ExTest[];
  warnings: { id: string; status: string; addedOn: string | null; text: string }[]; clocks: ExClock[];
  workOrders: { id: string; number: string; title: string; status: string; role: string; templateCode: string | null; assigneeId: string | null }[];
  outcome: { state: string; anchor: string | null }; originalPeriodExceptions: { leakEntryId: string; kind: string; originalDue: string; missedOn: string }[];
  extensionRequests: { id: string; condition: string; epaNotice: string }[]; decisions: { entryId: string; decision: string; decisionKind: string; reason: string; at: string }[];
  restoreGap: { date: string } | null;
  options: { components: Opt[]; testMethods: Opt[]; notNormalReasons: Opt[]; conditions: Opt[] };
}
export interface ConfirmRow { taskId: string; applianceId: string; applianceName: string; runId: string; rootRunId: string; occurredOn: string | null; text: string }

const statusText = (st: string) => refR4.clockStatuses[st] ?? st.replace(/_/g, ' ');
const outcomeText = (st: string | null | undefined) => (st ? (refR4.outcomes[st] ?? st.replace(/_/g, ' ')) : refR4.outcomes['open']);

// ------------------------------------------------------------------------------------------------ the list

/** Run 14 R4 (spec 8): /refrigerant/exceedances: the records with their outcome, the repair due and the red past-due state. */
@Component({
  selector: 'ww-ref-exceedances',
  imports: [RouterLink, StateBanner, RefrigerantNav],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    <ww-ref-nav />
    <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
    @if (rows(); as list) {
      @if (list.length) {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table" data-testid="ref-ex-list"><caption class="ww-sr">{{ s.title }}</caption>
          <thead><tr><th scope="col">{{ s.appliance }}</th><th scope="col">{{ s.date }}</th><th scope="col">{{ s.due }}</th><th scope="col">{{ s.outcome }}</th></tr></thead>
          <tbody>@for (x of list; track x.id) {
            <tr><td><a [routerLink]="['/refrigerant/exceedances', x.id]">{{ x.title }}</a> {{ names()[x.applianceId] ?? '' }}
                @if (x.lateDiscovered) { <span class="ww-chip ww-chip--warning">{{ s.lateDiscovered }}</span> }</td>
              <td>{{ x.exceedanceDate }}</td>
              <td>{{ x.repairDue ?? c.dash }} @if (x.overdue) { <span class="ww-chip ww-chip--danger">{{ s.overdue }}</span> }</td><td>{{ outcome(x.outcome) }}</td></tr>
          }</tbody></table></div>
      } @else { <p class="ww-muted">{{ s.empty }}</p> }
    } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class ExceedanceListPage implements OnInit {
  readonly s = refR4.list;
  readonly c = ref.common;
  private readonly api = inject(Api);
  readonly rows = signal<ExRow[] | null>(null);
  readonly names = signal<Record<string, string>>({});
  readonly error = signal<ApiError | null>(null);
  outcome = outcomeText;

  ngOnInit(): void { void this.load(); }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      const list = itemsOf<ExRow>(await this.api.get('/refrigerant/exceedances'));
      const apps = itemsOf<{ id: string; tag: string; name: string }>(await this.api.get('/refrigerant/appliances', { includeNone: true }).catch(() => ({ items: [] })));
      this.names.set(Object.fromEntries(apps.map((a) => [a.id, `${a.tag} ${a.name}`])));
      this.rows.set(list);
    } catch (x) { this.error.set(x as ApiError); }
  }
}

// ------------------------------------------------------------------------------------------------ the detail

/**
 * Run 14 R4 (REF-39 to REF-47; spec 8): /refrigerant/exceedances/:id: the summary with the two-tap links, the clocks panel (due date in the zone
 * stored at the start), the work orders (unassigned until a person assigns), the leaks with their forms, the tests, the warnings, the outcome,
 * the leaks outside the initial period, the extension requests, the decisions and the restore banner. It shows the API's reading only.
 */
@Component({
  selector: 'ww-ref-exceedance',
  imports: [RouterLink, StateBanner, RefrigerantNav, WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.rx-grid{display:grid;gap:var(--ww-s3)}.rx-dialog .ww-input,.rx-dialog .ww-textarea{width:100%;max-width:100%;box-sizing:border-box}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/refrigerant/exceedances">{{ l.title }}</a></li><li aria-current="page">{{ s.summary }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.summary }}</h1></div></div>
    <ww-ref-nav />
    <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
    @if (d(); as x) {
      <div class="rx-grid">
        @if (x.restoreGap) { <p class="ww-banner ww-banner--warning" role="status">{{ restoreLine(x.restoreGap.date) }}</p> }
        <section class="ww-card" data-testid="ref-ex-summary" aria-labelledby="rx-sum"><h2 id="rx-sum">{{ s.summary }}</h2>
          <dl class="ww-kv"><dt>{{ s.date }}</dt><dd>{{ x.exceedanceDate }}</dd><dt>{{ s.ruleSet }}</dt><dd>{{ x.ruleSet }}</dd>
            <dt>{{ s.rate }}</dt><dd>{{ x.rateDisplay ?? c.dash }} % ({{ x.ratePercentExact ?? c.dash }})</dd><dt>{{ s.threshold }}</dt><dd>{{ x.threshold ?? c.dash }} %</dd></dl>
          <p><a [routerLink]="['/calculations/runs', x.calcRunId]">{{ s.calculation }}</a>
            @if (x.transactionId) { · <a [routerLink]="['/refrigerant/transactions', x.transactionId]">{{ s.transaction }}</a> } @else { · {{ s.transactionNotStored }} }</p>
          @if (x.lateDiscovered) { <span class="ww-chip ww-chip--warning">{{ s.lateDiscovered }}</span> }
          @if (x.shutdownRequired) { <span class="ww-chip ww-chip--neutral">{{ s.shutdown }}</span> }
        </section>

        <section class="ww-card" aria-labelledby="rx-clk"><h2 id="rx-clk">{{ s.clocks }}</h2>
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table" data-testid="ref-ex-clocks"><caption class="ww-sr">{{ s.clocks }}</caption>
            <thead><tr><th scope="col">{{ s.clock }}</th><th scope="col">{{ s.start }}</th><th scope="col">{{ s.due }}</th><th scope="col">{{ s.daysLeft }}</th>
              <th scope="col">{{ s.status }}</th><th scope="col">{{ s.changes }}</th></tr></thead>
            <tbody>@for (k of x.clocks; track k.clockId) {
              <tr><td>{{ k.templateName }} ({{ k.templateCode }}) @if (k.variantLabel) { <span class="ww-chip ww-chip--neutral">{{ k.variantLabel }}</span> }</td>
                <td>{{ k.startLocalDate }}</td>
                <td>{{ k.dueLocalDate }} ({{ k.siteTzId }}) @if (k.originalDueLocalDate !== k.dueLocalDate) { <span class="ww-muted">was {{ k.originalDueLocalDate }}</span> }</td>
                <td>{{ k.daysLeft }}</td><td [class.ww-error]="k.status === 'breached'">{{ status(k.status) }}</td>
                <td>@for (ch of k.changes; track $index) { <div class="ww-muted">{{ ch.kind }}: {{ ch.oldValue ?? '' }} to {{ ch.newValue ?? '' }}, {{ ch.reason ?? '' }}</div> }</td></tr>
            }</tbody></table></div>
        </section>

        <section class="ww-card" aria-labelledby="rx-wo"><h2 id="rx-wo">{{ s.orders }}</h2>
          <div class="ww-tablewrap"><table class="ww-table" data-testid="ref-ex-orders"><caption class="ww-sr">{{ s.orders }}</caption>
            <thead><tr><th scope="col">{{ s.number }}</th><th scope="col">{{ s.role }}</th><th scope="col">{{ s.status }}</th></tr></thead>
            <tbody>@for (w of x.workOrders; track w.id) {
              <tr><td><a [routerLink]="['/work-orders', w.id]">{{ w.number }}</a> {{ w.title }}</td><td>{{ roles[w.role] ?? w.role }}</td>
                <td>{{ w.status }} @if (!w.assigneeId) { <span class="ww-chip ww-chip--neutral">{{ s.unassigned }}</span> }</td></tr>
            }</tbody></table></div>
          @if (canCreate()) {
            <div class="ww-actions">@for (t of templateCodes; track t) {
              <button type="button" class="ww-btn" [disabled]="busy()" (click)="order(t)">{{ s.createOrder }}: {{ templates[t] }}</button> }</div>
          }
        </section>

        <section class="ww-card" aria-labelledby="rx-out"><h2 id="rx-out">{{ s.outcome }}</h2>
          <p data-testid="ref-ex-outcome"><span class="ww-chip" [class.ww-chip--danger]="x.outcome.state === 'failed'">{{ outcome(x.outcome.state) }}</span>
            @if (x.outcome.anchor) { <span class="ww-muted"> {{ s.anchor }} {{ x.outcome.anchor }}</span> }</p>
          @if (x.originalPeriodExceptions.length) {
            <h3>{{ s.originalPeriod }}</h3>
            <ul>@for (o of x.originalPeriodExceptions; track o.leakEntryId) { <li>{{ o.kind.replace('_', ' ') }}: {{ o.originalDue }} / {{ o.missedOn }}</li> }</ul>
          }
        </section>

        <section class="ww-card" aria-labelledby="rx-lk"><h2 id="rx-lk">{{ s.leaks }}</h2>
          @if (x.leaks.length) {
            <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table" data-testid="ref-ex-leaks"><caption class="ww-sr">{{ s.leaks }}</caption>
              <thead><tr><th scope="col">{{ s.location }}</th><th scope="col">{{ s.component }}</th><th scope="col">{{ s.status }}</th><th scope="col">{{ s.tests }}</th>
                <th scope="col"><span class="ww-sr">{{ s.markRepaired }}</span></th></tr></thead>
              <tbody>@for (k of x.leaks; track k.id) {
                <tr><td>{{ k.location }}</td><td>{{ k.component ?? c.dash }}</td><td>{{ k.status.replace('_', ' ') }} @if (k.repairedOn) { ({{ k.repairedOn }}) }</td>
                  <td>@for (t of k.tests; track t.id) { <div>{{ t.kind === 'initial_test' ? s.initialTest : s.followupTest }}: {{ t.status === 'held' ? s.held : s.failed }}</div> }</td>
                  <td>@if (canCreate() && k.status !== 'repaired') { <button type="button" class="ww-btn" (click)="repairing.set(k)">{{ s.markRepaired }}</button> }</td></tr>
              }</tbody></table></div>
          } @else { <p class="ww-muted" data-testid="ref-ex-leaks">{{ s.noLeaks }}</p> }
          @if (canCreate()) {
            <form data-ww-form="ref-ex-164" data-testid="ref-ex-leak-form" (submit)="$event.preventDefault(); addLeak()" novalidate>
              <div class="ww-field"><label for="ex-leak-location">{{ s.location }} {{ c.req }}</label>
                <input class="ww-input" id="ex-leak-location" name="location" maxlength="500" [value]="loc()" (input)="loc.set($any($event.target).value)" /></div>
              <div class="ww-field"><label for="ex-leak-component">{{ s.component }}</label>
                <select class="ww-select" id="ex-leak-component" name="component" (change)="comp.set($any($event.target).value)">
                  <option value="">{{ s.choose }}</option>@for (o of x.options.components; track o.code) { <option [value]="o.code">{{ o.label }}</option> }</select></div>
              <div class="ww-field"><label for="ex-leak-identified">{{ s.identified }}</label>
                <input class="ww-input" type="date" id="ex-leak-identified" name="identified" [value]="identified()" (input)="identified.set($any($event.target).value)" /></div>
              @if (leakError()) { <p class="ww-error" role="alert" data-testid="ref-ex-leak-error">{{ leakError() }}</p> }
              <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.addLeak }}</button>
            </form>
          }
        </section>

        <section class="ww-card" aria-labelledby="rx-ts"><h2 id="rx-ts">{{ s.tests }}</h2>
          @if (x.tests.length) {
            <ul>@for (t of x.tests; track t.id) { <li>{{ t.kind === 'initial_test' ? s.initialTest : s.followupTest }} {{ t.performedOn }}: {{ t.status === 'held' ? s.held : s.failed }}
              @if (t.lateLabel) { <span class="ww-chip ww-chip--neutral">{{ s.lateEntry }}</span> }</li> }</ul>
          } @else { <p class="ww-muted">{{ s.noTests }}</p> }
          @if (canCreate()) {
            <form data-ww-form="ref-ex-184" data-testid="ref-ex-test-form" (submit)="$event.preventDefault(); addTest()" novalidate>
              <div class="ww-field"><label for="ex-test-kind">{{ s.testKind }}</label>
                <select class="ww-select" id="ex-test-kind" name="kind" (change)="tKind.set($any($event.target).value)">
                  <option value="initial_test">{{ s.initialTest }}</option><option value="followup_test">{{ s.followupTest }}</option></select></div>
              <div class="ww-field"><label for="ex-test-leak">{{ s.testLeak }}</label>
                <select class="ww-select" id="ex-test-leak" name="leak" (change)="tLeak.set($any($event.target).value)">
                  <option value="">{{ s.choose }}</option>@for (k of x.leaks; track k.id) { <option [value]="k.id">{{ k.location }}</option> }</select></div>
              <div class="ww-field"><label for="ex-test-method">{{ s.testMethod }}</label>
                <select class="ww-select" id="ex-test-method" name="method" (change)="tMethod.set($any($event.target).value)">
                  <option value="">{{ s.choose }}</option>@for (o of x.options.testMethods; track o.code) { <option [value]="o.code">{{ o.label }}</option> }</select></div>
              <div class="ww-field"><label for="ex-test-result">{{ s.testResult }}</label>
                <select class="ww-select" id="ex-test-result" name="result" (change)="tResult.set($any($event.target).value)">
                  <option value="held">{{ s.held }}</option><option value="failed">{{ s.failed }}</option></select></div>
              @if (tKind() === 'followup_test') {
                <div class="ww-check"><input type="checkbox" id="ex-test-normal" name="normal" [checked]="tNormal()" (change)="tNormal.set($any($event.target).checked)" />
                  <label for="ex-test-normal">{{ s.normal }}</label></div>
                @if (!tNormal()) {
                  <div class="ww-field"><label for="ex-test-notnormal">{{ s.notNormalReason }}</label>
                    <select class="ww-select" id="ex-test-notnormal" (change)="tNotNormal.set($any($event.target).value)"><option value="">{{ s.choose }}</option>
                      @for (o of x.options.notNormalReasons; track o.code) { <option [value]="o.code">{{ o.label }}</option> }</select></div>
                }
              }
              @if (testError()) { <p class="ww-error" role="alert">{{ testError() }}</p> }
              @if (testNote()) { <p class="ww-hint" role="status">{{ testNote() }}</p> }
              <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.recordTest }}</button>
            </form>
          }
        </section>

        @if (x.warnings.length) {
          <section class="ww-card" aria-labelledby="rx-wn"><h2 id="rx-wn">{{ s.warnings }}</h2>
            <ul>@for (w of x.warnings; track w.id) { <li>{{ w.addedOn }}: {{ w.text }} ({{ w.status }})</li> }</ul></section>
        }

        <section class="ww-card" aria-labelledby="rx-rq"><h2 id="rx-rq">{{ s.requests }}</h2>
          <ul>@for (q of x.extensionRequests; track q.id) { <li><a [routerLink]="['/refrigerant/extension-requests', q.id]">{{ conditions[q.condition] ?? q.condition }}</a> ({{ q.epaNotice }})</li> }</ul>
          @if (canCreate()) {
            <form data-ww-form="ref-ex-221" (submit)="$event.preventDefault(); request()" novalidate>
              <div class="ww-field"><label for="ex-rq-condition">{{ s.condition }}</label>
                <select class="ww-select" id="ex-rq-condition" (change)="cond.set($any($event.target).value)"><option value="">{{ s.choose }}</option>
                  @for (o of x.options.conditions; track o.code) { <option [value]="o.code">{{ o.label }}</option> }</select></div>
              <button type="submit" class="ww-btn" [disabled]="busy() || !cond()">{{ s.newRequest }}</button></form>
          }
        </section>

        <section class="ww-card" aria-labelledby="rx-dc"><h2 id="rx-dc">{{ s.decisions }}</h2>
          <ul>@for (q of x.decisions; track q.entryId) { <li>{{ kinds[q.decisionKind] ?? q.decisionKind }} ({{ q.decision }}): {{ q.reason }}</li> }</ul>
          @if (canApprove()) {
            <form data-ww-form="ref-ex-232" (submit)="$event.preventDefault(); decide()" novalidate>
              <div class="ww-field"><label for="ex-dc-kind">{{ s.decisionKind }}</label>
                <select class="ww-select" id="ex-dc-kind" (change)="dKind.set($any($event.target).value)"><option value="">{{ s.choose }}</option>
                  @for (k of kindCodes; track k) { <option [value]="k">{{ kinds[k] }}</option> }</select></div>
              <div class="ww-field"><label for="ex-dc-reason">{{ s.reason }}</label>
                <textarea class="ww-textarea" id="ex-dc-reason" rows="2" maxlength="500" [value]="dReason()" (input)="dReason.set($any($event.target).value)"></textarea></div>
              <button type="submit" class="ww-btn" [disabled]="busy() || !dKind()">{{ s.decide }}</button></form>
          }
        </section>
        @if (failure()) { <p class="ww-error" role="alert">{{ failure() }}</p> }
      </div>
      @if (repairing(); as k) {
        <ww-wo-dialog [heading]="s.markRepaired + ': ' + (k.location ?? '')" (dismissed)="repairing.set(null)">
          <form data-ww-form="ref-ex-245" class="rx-dialog" (submit)="$event.preventDefault(); repaired(k)" novalidate>
            <div class="ww-field"><label for="ex-repaired-on">{{ s.repairedOn }} {{ c.req }}</label>
              <input class="ww-input" type="date" id="ex-repaired-on" [value]="repairedOn()" (input)="repairedOn.set($any($event.target).value)" /></div>
            <div class="ww-field"><label for="ex-status-reason">{{ s.statusReason }} {{ c.req }}</label>
              <textarea class="ww-textarea" id="ex-status-reason" rows="3" maxlength="500" [value]="statusReason()" (input)="statusReason.set($any($event.target).value)"></textarea></div>
            @if (dialogError()) { <p class="ww-error" role="alert">{{ dialogError() }}</p> }
            <div class="ww-actions"><button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.save }}</button>
              <button type="button" class="ww-btn" (click)="repairing.set(null)">{{ c.cancel }}</button></div>
          </form>
        </ww-wo-dialog>
      }
    } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class ExceedanceDetailPage implements OnInit {
  readonly s = refR4.detail;
  readonly l = refR4.list;
  readonly c = ref.common;
  readonly roles = refR4.roles;
  readonly templates = refR4.templates;
  readonly templateCodes = Object.keys(refR4.templates);
  readonly conditions = refR4.conditions;
  readonly kinds = refR4.decisionKinds;
  readonly kindCodes = Object.keys(refR4.decisionKinds);
  private readonly dirty = inject(DirtyTracker); // F1448: a stored write saves the form just used
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly id = inject(ActivatedRoute).snapshot.paramMap.get('id') ?? '';
  readonly d = signal<ExDetail | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  readonly canCreate = computed(() => this.session.can('refrigerant.create'));
  readonly canApprove = computed(() => this.session.can('refrigerant.approve'));
  readonly loc = signal('');
  readonly comp = signal('');
  readonly identified = signal('');
  readonly leakError = signal<string | null>(null);
  readonly tKind = signal('initial_test');
  readonly tLeak = signal('');
  readonly tMethod = signal('');
  readonly tResult = signal('held');
  readonly tNormal = signal(false);
  readonly tNotNormal = signal('');
  readonly testError = signal<string | null>(null);
  readonly testNote = signal<string | null>(null);
  readonly repairing = signal<ExLeak | null>(null);
  readonly repairedOn = signal('');
  readonly statusReason = signal('');
  readonly dialogError = signal<string | null>(null);
  readonly cond = signal('');
  readonly dKind = signal('');
  readonly dReason = signal('');
  private op: string | null = null;
  status = statusText;
  outcome = outcomeText;
  restoreLine = (date: string) => fmt(refR4.detail.restoreGap, { date });

  ngOnInit(): void { void this.load(); }

  async load(): Promise<void> {
    this.error.set(null);
    try { this.d.set(await this.api.get<ExDetail>(`/refrigerant/exceedances/${this.id}`)); } catch (x) { this.error.set(x as ApiError); }
  }

  private message = (x: unknown) => (x as ApiError)?.problem?.detail ?? (x as Error)?.message ?? '';

  /** A write of the page; the form argument names the data-ww-form key of the form it saves (R5 delta finding 1: the saved form by name, not the last-used guess). */
  private async write(path: string, body: unknown, form?: string): Promise<unknown> {
    this.op ??= uuidv7();
    try {
      const r = await this.api.post(path, body, { 'X-Client-Operation-Id': this.op });
      this.op = null;
      this.dirty.clear(form);
      return r;
    } catch (x) {
      if (!keepsOp(x)) this.op = null;
      throw x;
    }
  }

  async addLeak(): Promise<void> {
    this.leakError.set(null);
    if (!this.loc().trim()) { this.leakError.set(this.s.locationRequired); return; }
    this.busy.set(true);
    try {
      await this.write(`/pack-records/${this.id}/entries`, { entryKind: 'leak', occurredAt: new Date().toISOString(), refEntryId: null,
        fields: { location: this.loc().trim(), component: this.comp() || null, identified_on: this.identified() || null } }, 'ref-ex-164');
      this.loc.set('');
      await this.load();
    } catch (x) { this.leakError.set(this.message(x)); } finally { this.busy.set(false); }
  }

  async repaired(k: ExLeak): Promise<void> {
    this.dialogError.set(null);
    this.busy.set(true);
    try {
      await this.api.patch(`/pack-records/${this.id}/entries/${k.id}/status`, { status: 'repaired', reason: this.statusReason(), fields: { repaired_on: this.repairedOn() || null } });
      this.dirty.clear('ref-ex-245'); // F1448, R5 delta finding 1: the repaired dialog form
      this.repairing.set(null);
      this.repairedOn.set('');
      this.statusReason.set('');
      await this.load();
    } catch (x) { this.dialogError.set(this.message(x)); } finally { this.busy.set(false); }
  }

  async addTest(): Promise<void> {
    this.testError.set(null);
    this.testNote.set(null);
    this.busy.set(true);
    try {
      const fields: Record<string, unknown> = { status: this.tResult(), leak_entry_id: this.tLeak() || null, test_method: this.tMethod() || null };
      if (this.tKind() === 'followup_test') { fields['normal_operating_conditions'] = this.tNormal(); fields['not_normal_reason'] = this.tNormal() ? null : this.tNotNormal() || null; }
      const r = (await this.write(`/pack-records/${this.id}/entries`, { entryKind: this.tKind(), status: this.tResult(), occurredAt: new Date().toISOString(),
        refEntryId: this.tLeak() || null, fields }, 'ref-ex-184')) as { hook?: { warningCode?: string } | null };
      if (r?.hook?.warningCode) this.testNote.set(this.s.leaksUnresolved);
      await this.load();
    } catch (x) { this.testError.set(this.message(x)); } finally { this.busy.set(false); }
  }

  async order(template: string): Promise<void> {
    this.failure.set(null);
    this.busy.set(true);
    try { await this.write(`/refrigerant/exceedances/${this.id}/work-orders`, { templateCode: template, id: uuidv7() }); await this.load(); }
    catch (x) { this.failure.set(this.message(x)); } finally { this.busy.set(false); }
  }

  async request(): Promise<void> {
    this.failure.set(null);
    this.busy.set(true);
    try { await this.write(`/refrigerant/exceedances/${this.id}/extension-requests`, { condition: this.cond() }, 'ref-ex-221'); await this.load(); }
    catch (x) { this.failure.set(this.message(x)); } finally { this.busy.set(false); }
  }

  async decide(): Promise<void> {
    this.failure.set(null);
    this.busy.set(true);
    try { await this.write(`/refrigerant/exceedances/${this.id}/decisions`, { decisionKind: this.dKind(), decision: 'approved', reason: this.dReason() }, 'ref-ex-232'); this.dReason.set(''); await this.load(); }
    catch (x) { this.failure.set(this.message(x)); } finally { this.busy.set(false); }
  }
}

// ------------------------------------------------------------------------------------------------ confirm tasks

/** Run 14 R4 (REF-36 case b; spec 8): /refrigerant/confirm-tasks: recompute-found exceedances a person confirms (late discovered) or dismisses with a reason. */
@Component({
  selector: 'ww-ref-confirm-tasks',
  imports: [RouterLink, StateBanner, RefrigerantNav],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    <ww-ref-nav />
    <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
    @if (failure()) { <p class="ww-error" role="alert">{{ failure() }}</p> }
    @if (rows(); as list) {
      @if (list.length) {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table" data-testid="ref-confirm-tasks"><caption class="ww-sr">{{ s.title }}</caption>
          <thead><tr><th scope="col">{{ s.appliance }}</th><th scope="col">{{ s.occurred }}</th><th scope="col"><span class="ww-sr">{{ s.confirmBtn }}</span></th></tr></thead>
          <tbody>@for (x of list; track x.taskId) {
            <tr><td><a [routerLink]="['/refrigerant/appliances', x.applianceId]">{{ x.applianceName }}</a><div class="ww-muted">{{ x.text }}</div></td><td>{{ x.occurredOn }}</td>
              <td><button type="button" class="ww-btn ww-btn--primary" [disabled]="busy()" (click)="confirm(x)">{{ s.confirmBtn }}</button>
                <label class="ww-sr" [for]="'ct-r-' + x.taskId">{{ s.reason }}</label>
                <input class="ww-input" [id]="'ct-r-' + x.taskId" [placeholder]="s.reason" (input)="reasons[x.taskId] = $any($event.target).value" />
                <button type="button" class="ww-btn" [disabled]="busy()" (click)="dismiss(x)">{{ s.dismiss }}</button></td></tr>
          }</tbody></table></div>
      } @else { <p class="ww-muted">{{ s.empty }}</p> }
    } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class ConfirmTasksPage implements OnInit {
  readonly s = refR4.confirm;
  readonly c = ref.common;
  private readonly dirty = inject(DirtyTracker); // F1448: a stored write saves the form just used
  private readonly api = inject(Api);
  readonly rows = signal<ConfirmRow[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  readonly reasons: Record<string, string> = {};

  ngOnInit(): void { void this.load(); }

  async load(): Promise<void> {
    this.error.set(null);
    try { this.rows.set(itemsOf<ConfirmRow>(await this.api.get('/refrigerant/confirm-tasks'))); } catch (x) { this.error.set(x as ApiError); }
  }

  private async act(path: string, body: unknown): Promise<void> {
    this.failure.set(null);
    this.busy.set(true);
    try { await this.api.post(path, body, { 'X-Client-Operation-Id': uuidv7() }); this.dirty.saved(); await this.load(); }
    catch (x) { this.failure.set((x as ApiError)?.problem?.detail ?? ''); } finally { this.busy.set(false); }
  }

  confirm = (x: ConfirmRow) => this.act('/refrigerant/exceedances', { applianceId: x.applianceId, rootRunId: x.rootRunId, confirmTaskId: x.taskId });
  dismiss = (x: ConfirmRow) => this.act(`/refrigerant/confirm-tasks/${x.taskId}/dismiss`, { reason: this.reasons[x.taskId] ?? '' });
}

// ------------------------------------------------------------------------------------------------ the extension request

interface RequestView { id: string; exceedanceId: string; condition: string; estimatedCompletionOn: string | null; capRule: string; epaNotice: string;
  entries: Record<string, string | null>[]; clocks: { clockId: string; templateCode: string; name: string; status: string; startLocalDate: string; dueLocalDate: string }[] }

/** Run 14 R4 (REF-46; spec 8): /refrigerant/extension-requests/:id: the condition, the cap rule, the entries, the clocks and the forms; never a filing, never "approved". */
@Component({
  selector: 'ww-ref-extension-request',
  imports: [RouterLink, StateBanner, RefrigerantNav],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/refrigerant/exceedances">{{ l.title }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.filedNever }}</p></div></div>
    <ww-ref-nav />
    <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
    @if (v(); as x) {
      <section class="ww-card" data-testid="ref-request"><dl class="ww-kv"><dt>{{ s.condition }}</dt><dd>{{ conditions[x.condition] ?? x.condition }}</dd>
        <dt>{{ s.estimate }}</dt><dd>{{ x.estimatedCompletionOn ?? c.dash }}</dd><dt>{{ s.capRule }}</dt><dd>{{ x.capRule }}</dd><dt>{{ s.epa }}</dt><dd>{{ x.epaNotice }}</dd></dl>
        <p><a [routerLink]="['/refrigerant/exceedances', x.exceedanceId]">{{ l.title }}</a></p></section>
      <section class="ww-card"><h2>{{ s.clocks }}</h2><ul>@for (k of x.clocks; track k.clockId) { <li>{{ k.name }} ({{ k.templateCode }}): {{ k.startLocalDate }} to {{ k.dueLocalDate }}, {{ status(k.status) }}</li> }</ul></section>
      <section class="ww-card"><h2>{{ s.entries }}</h2><ul>@for (e of x.entries; track e['id']) { <li>{{ e['kind'] }}: {{ line(e) }}</li> }</ul></section>
      @if (x.condition === 'components_unavailable') {
        <form data-ww-form="ref-ex-465" class="ww-card" (submit)="$event.preventDefault(); delivery()" novalidate><h2>{{ s.delivery }}</h2>
          <div class="ww-field"><label for="rq-promised">{{ s.promised }}</label><input class="ww-input" type="date" id="rq-promised" (input)="promised.set($any($event.target).value)" /></div>
          <div class="ww-field"><label for="rq-delivered">{{ s.delivered }}</label><input class="ww-input" type="date" id="rq-delivered" (input)="delivered.set($any($event.target).value)" /></div>
          <button type="submit" class="ww-btn" [disabled]="busy()">{{ s.record }}</button></form>
      }
      <form data-ww-form="ref-ex-470" class="ww-card" (submit)="$event.preventDefault(); estimate()" novalidate><h2>{{ s.estimateChange }}</h2>
        <div class="ww-field"><label for="rq-est">{{ s.newEstimate }}</label><input class="ww-input" type="date" id="rq-est" (input)="newEstimate.set($any($event.target).value)" /></div>
        <div class="ww-field"><label for="rq-est-r">{{ d.reason }}</label><input class="ww-input" id="rq-est-r" (input)="estReason.set($any($event.target).value)" /></div>
        <button type="submit" class="ww-btn" [disabled]="busy()">{{ s.record }}</button></form>
      <form data-ww-form="ref-ex-474" class="ww-card" (submit)="$event.preventDefault(); submit()" novalidate><h2>{{ s.submission }}</h2>
        <div class="ww-field"><label for="rq-kind">{{ s.kind }}</label><select class="ww-select" id="rq-kind" (change)="subKind.set($any($event.target).value)">
          <option value="request">{{ s.kindRequest }}</option><option value="estimate_notice">{{ s.kindNotice }}</option></select></div>
        <div class="ww-field"><label for="rq-on">{{ s.submittedOn }}</label><input class="ww-input" type="date" id="rq-on" (input)="subOn.set($any($event.target).value)" /></div>
        <div class="ww-field"><label for="rq-ch">{{ s.channel }}</label><input class="ww-input" id="rq-ch" (input)="channel.set($any($event.target).value)" /></div>
        <div class="ww-field"><label for="rq-ec">{{ s.estimate }}</label><input class="ww-input" type="date" id="rq-ec" (input)="subEstimate.set($any($event.target).value)" /></div>
        <div class="ww-field"><label for="rq-epa">{{ s.epaNoticeOn }}</label><input class="ww-input" type="date" id="rq-epa" (input)="epaOn.set($any($event.target).value)" /></div>
        <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.record }}</button></form>
      @if (note()) { <p class="ww-hint" role="status">{{ note() }}</p> }
      @if (failure()) { <p class="ww-error" role="alert">{{ failure() }}</p> }
    } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class ExtensionRequestPage implements OnInit {
  readonly s = refR4.request;
  readonly d = refR4.detail;
  readonly l = refR4.list;
  readonly c = ref.common;
  readonly conditions = refR4.conditions;
  private readonly dirty = inject(DirtyTracker); // F1448: a stored write saves the form just used
  private readonly api = inject(Api);
  private readonly id = inject(ActivatedRoute).snapshot.paramMap.get('id') ?? '';
  readonly v = signal<RequestView | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly failure = signal<string | null>(null);
  readonly note = signal<string | null>(null);
  readonly busy = signal(false);
  readonly promised = signal('');
  readonly delivered = signal('');
  readonly newEstimate = signal('');
  readonly estReason = signal('');
  readonly subKind = signal('request');
  readonly subOn = signal('');
  readonly channel = signal('');
  readonly subEstimate = signal('');
  readonly epaOn = signal('');
  status = statusText;
  line = (e: Record<string, string | null>) => Object.entries(e).filter(([k, v]) => v && !['id', 'kind', 'status', 'recordedBy', 'occurredAt'].includes(k)).map(([k, v]) => `${k.replace(/_/g, ' ')} ${v}`).join(', ');

  ngOnInit(): void { void this.load(); }

  async load(): Promise<void> {
    this.error.set(null);
    try { this.v.set(await this.api.get<RequestView>(`/refrigerant/extension-requests/${this.id}`)); } catch (x) { this.error.set(x as ApiError); }
  }

  private async act(path: string, body: unknown, form?: string): Promise<unknown> {
    this.failure.set(null);
    this.note.set(null);
    this.busy.set(true);
    try { const r = await this.api.post(path, body, { 'X-Client-Operation-Id': uuidv7() }); this.dirty.clear(form); await this.load(); return r; }
    catch (x) { this.failure.set((x as ApiError)?.problem?.detail ?? ''); return null; } finally { this.busy.set(false); }
  }

  delivery = () => this.act(`/refrigerant/extension-requests/${this.id}/delivery`, { promisedOn: this.promised() || null, deliveredOn: this.delivered() || null }, 'ref-ex-465');
  estimate = () => this.act(`/refrigerant/extension-requests/${this.id}/estimate-changes`, { newEstimateOn: this.newEstimate() || null, reason: this.estReason() }, 'ref-ex-470');

  async submit(): Promise<void> {
    const r = (await this.act(`/refrigerant/extension-requests/${this.id}/submissions`, { submissionKind: this.subKind(), submittedOn: this.subOn() || null,
      channel: this.channel(), estimatedCompletionOn: this.subEstimate() || null, epaNoticeOn: this.epaOn() || null, note: null }, 'ref-ex-474')) as { late?: boolean; movedDue?: boolean; newDue?: string } | null;
    if (r) this.note.set(r.late ? this.s.late : r.movedDue ? fmt(this.s.moved, { date: r.newDue ?? '' }) : '');
  }
}
