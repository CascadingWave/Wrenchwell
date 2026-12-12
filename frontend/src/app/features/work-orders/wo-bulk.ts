import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { Title } from '@angular/platform-browser';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { wo } from '../../core/strings/work-orders';
import { w7 } from '../../core/strings/work-orders-r7a';
import { DirtyTracker } from '../../shell/dirty';
import { StateBanner } from '../../shell/ui';
import { StatusBadge } from '../../shell/table/status-badge';
import { CreateAttempt } from './client-id';
import { WOM_BULK_DUE_FORM, WOM_BULK_FORM } from './form-keys';
import { w4 } from './strings-run4';
import { LookupValue, OTHER_REASON_CODE, REASON_TEXT_MAX, WorkOrderLookups, problemCode, problemDetail, reasonErrors, statusText } from './models';
import { itemsOf } from './models-r5a';
import { BULK_OPERATIONS, BulkOperation, BulkSelection, BulkResponse, BulkResult, bulkAllowed, bulkBody, bulkSummary } from './models-r7a';

interface Choice { id: string; name: string }

/** Run 4 R1c CO-5: the bulk due date change (server operation change_due_date; not in BULK_OPERATIONS, which spec 7.9 pins). */
const DUE_OP = 'change_due_date';
type Op = BulkOperation | typeof DUE_OP;

/**
 * scr-wom-bulk (/work-orders/bulk; WOM-37 AC3, spec 7.9, contract F123): the orders ticked on scr-wom-list (router state, never the
 * URL) get one change: Assign, Change priority, Put on hold, Release from hold or Cancel (with a reason from the admin list). The
 * server applies each order on its own, with its own checks and audit (POST /work-orders/bulk, one client id per attempt so a
 * repeat applies nothing twice), and the page then lists each order as Changed or Skipped with the reason ("Applied to 3 of 5 work
 * orders"). Close, verify, sign and complete are never offered. With nothing selected the page says so and offers no Apply; without
 * work_orders.edit it shows the denied state. Cancel discards the entries and returns to the list.
 */
@Component({
  selector: 'ww-wo-bulk',
  imports: [RouterLink, StateBanner, StatusBadge],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'ww-wo' },
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/work-orders">{{ wl }}</a></li><li aria-current="page">{{ s.crumb }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    @if (!canEdit) {
      <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
        <div><h2>{{ s.deniedTitle }}</h2><p>{{ s.deniedBody }}</p></div></div>
    } @else if (results(); as res) {
      @let sum = summary();
      <div [class]="'ww-banner ' + (sum.refused ? 'ww-banner--hold' : 'ww-banner--success')" role="status" id="res-h" tabindex="-1">
        <span class="ww-banner-ico" aria-hidden="true">@if (sum.refused) { &#9650; } @else { &#10004; }</span>
        @if (doneOp() === 'change_due_date') {
          <div><h2>{{ dueResult(sum.applied, sum.refused) }}</h2><p>{{ sum.refused ? d4.resultBody : d4.resultAll }}</p></div>
        } @else {
          <div><h2>{{ sum.text }}</h2><p>{{ sum.refused ? refusedLine(sum.refused) : s.appliedAll }}</p></div>
        }</div>
      <div class="ww-tablewrap"><table class="ww-table" [attr.aria-label]="s.results"><caption class="ww-sr">{{ s.results }}</caption>
        <thead><tr><th scope="col">{{ s.number }}</th><th scope="col">{{ s.result }}</th><th scope="col">{{ s.why }}</th></tr></thead>
        <tbody>@for (r of res; track r.id) {
          <tr><td>{{ r.number || numberOf(r.id) }}</td>
            <td>@if (r.outcome === 'applied') { <ww-status-badge [label]="s.changed" tone="success" /> } @else { <ww-status-badge [label]="s.skipped" tone="neutral" /> }</td>
            <td>{{ r.reason || c.dash }}</td></tr>
        }</tbody></table></div>
      <div class="ww-actions"><a class="ww-btn ww-btn--primary" routerLink="/work-orders">{{ s.back }}</a></div>
    } @else if (!items().length) {
      <div class="ww-empty"><h2>{{ s.none }}</h2><p>{{ s.noneBody }}</p>
        <div class="ww-actions ww-empty-actions"><a class="ww-btn" routerLink="/work-orders">{{ s.back }}</a></div></div>
    } @else {
      <div class="ww-card"><h2>{{ selectedLine() }}</h2>
        <ul>@for (x of items(); track x.id) { <li>{{ itemLine(x) }}</li> }</ul></div>
      @if (failure(); as f) {
        <div class="ww-banner ww-banner--error" role="alert" id="fail-h" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ s.errorTitle }}</h2><p>{{ f }}</p></div></div>
      }
      @if (loadError(); as e) { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
      @let e = errors();
      <form class="ww-form" [attr.data-ww-form]="action() === 'change_due_date' ? dueKey : formKey"[attr.aria-label]="s.formLabel" (submit)="$event.preventDefault(); apply()" (change)="attempt.reset()" novalidate>
        <div class="ww-field" [class.is-invalid]="e['action']"><label for="b-act">{{ s.action }} <span class="ww-req">{{ c.req }}</span></label>
          <select class="ww-select" id="b-act" name="b-act" (change)="setAction($any($event.target).value)" [attr.aria-invalid]="!!e['action']" aria-describedby="b-act-e">
            <option value="" [selected]="!action()">{{ s.chooseAction }}</option>
            @for (op of ops; track op.code) { <option [value]="op.code" [selected]="op.code === action()">{{ op.label }}</option> }
          </select>
          @if (e['action']) { <span class="ww-error" id="b-act-e">{{ e['action'] }}</span> }</div>
        @switch (action()) {
          @case ('assign') {
            <div class="ww-field" [class.is-invalid]="e['who']"><label for="b-who">{{ s.assignTo }} <span class="ww-req">{{ c.req }}</span></label>
              <select class="ww-select" id="b-who" name="b-who" (change)="person.set($any($event.target).value)" [attr.aria-invalid]="!!e['who']" aria-describedby="b-who-h b-who-e">
                <option value="" [selected]="!person()">{{ s.choosePerson }}</option>
                @for (p of people(); track p.id) { <option [value]="p.id" [selected]="p.id === person()">{{ p.name }}</option> }
              </select>
              <span class="ww-hint" id="b-who-h">{{ s.assignHint }}</span>
              @if (e['who']) { <span class="ww-error" id="b-who-e">{{ e['who'] }}</span> }</div>
            @if (teams().length) {
              <div class="ww-field"><label for="b-team">{{ s.team }} <span class="ww-req">{{ c.opt }}</span></label>
                <select class="ww-select" id="b-team" name="b-team" (change)="team.set($any($event.target).value)">
                  <option value="" [selected]="!team()">{{ s.noTeam }}</option>
                  @for (t of teams(); track t.id) { <option [value]="t.id" [selected]="t.id === team()">{{ t.name }}</option> }
                </select></div>
            }
          }
          @case ('reprioritize') {
            <div class="ww-field" [class.is-invalid]="e['priority']"><label for="b-pri">{{ s.priority }} <span class="ww-req">{{ c.req }}</span></label>
              <select class="ww-select" id="b-pri" name="b-pri" (change)="priority.set($any($event.target).value)" [attr.aria-invalid]="!!e['priority']" aria-describedby="b-pri-h b-pri-e">
                <option value="" [selected]="!priority()">{{ s.choosePriority }}</option>
                @for (p of priorities(); track p.valueId) { <option [value]="p.valueId" [selected]="p.valueId === priority()">{{ p.label }}</option> }
              </select>
              <span class="ww-hint" id="b-pri-h">{{ s.priorityHint }}</span>
              @if (e['priority']) { <span class="ww-error" id="b-pri-e">{{ e['priority'] }}</span> }</div>
          }
          @case ('release') { <p class="ww-hint">{{ s.releaseHint }}</p> }
          @case ('change_due_date') {
            <div class="ww-field" [class.is-invalid]="e['dueDate']"><label for="b-due">{{ d4.due }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input" id="b-due" name="b-due" type="date" [value]="dueDate()" (input)="dueDate.set($any($event.target).value)" (change)="dueDate.set($any($event.target).value)"
                [attr.aria-invalid]="e['dueDate'] ? 'true' : null" aria-describedby="b-due-h b-due-e" />
              <span class="ww-hint" id="b-due-h">{{ d4.dueHint }}</span>
              @if (e['dueDate']) { <span class="ww-error" id="b-due-e">{{ e['dueDate'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['dueReason']"><label for="b-due-rsn">{{ d4.reason }} <span class="ww-req">{{ c.req }}</span></label>
              <textarea class="ww-textarea" id="b-due-rsn" name="b-due-rsn" rows="2" [attr.maxlength]="textMax" [value]="dueReason()" (input)="dueReason.set($any($event.target).value)"
                [attr.aria-invalid]="e['dueReason'] ? 'true' : null" aria-describedby="b-due-rsn-h b-due-rsn-e"></textarea>
              <span class="ww-hint" id="b-due-rsn-h">{{ d4.reasonHint }}</span>
              @if (e['dueReason']) { <span class="ww-error" id="b-due-rsn-e">{{ e['dueReason'] }}</span> }</div>
          }
          @default {
            @if (action() === 'hold' || action() === 'cancel') {
              <div class="ww-field" [class.is-invalid]="e['reason']"><label for="b-rsn">{{ action() === 'hold' ? s.holdReason : s.cancelReason }} <span class="ww-req">{{ c.req }}</span></label>
                <select class="ww-select" id="b-rsn" name="b-rsn" (change)="reason.set($any($event.target).value)" [attr.aria-invalid]="!!e['reason']" aria-describedby="b-rsn-e">
                  <option value="" [selected]="!reason()">{{ s.chooseReason }}</option>
                  @for (x of reasons(); track x.valueId) { <option [value]="x.valueId" [selected]="x.valueId === reason()">{{ x.label }}</option> }
                </select>
                @if (e['reason']) { <span class="ww-error" id="b-rsn-e">{{ e['reason'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="e['text']"><label for="b-txt">{{ s.reasonText }} <span class="ww-req">{{ otherChosen() ? c.req : c.opt }}</span></label>
                <textarea class="ww-textarea" id="b-txt" name="b-txt" rows="2" [attr.maxlength]="textMax" [value]="text()" (input)="text.set($any($event.target).value)"
                  [attr.aria-invalid]="!!e['text']" aria-describedby="b-txt-e"></textarea>
                @if (e['text']) { <span class="ww-error" id="b-txt-e">{{ e['text'] }}</span> }</div>
            }
          }
        }
        @if (busy()) { <div role="status" class="ww-loading">{{ c.saving }}</div> }
        <div class="ww-formfoot">
          <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy() || !!dueWhy()" [attr.aria-describedby]="dueWhy() ? 'b-due-why' : null">{{ applyLabel() }}</button>
          <button class="ww-btn" type="button" (click)="cancel()">{{ c.cancel }}</button>
          @if (dueWhy(); as why) { <span class="ww-btn-why" id="b-due-why">{{ why }}</span> }
        </div>
      </form>
    }
  `,
})
export class WorkOrderBulkPage implements OnInit {
  readonly s = w7.bulk;
  readonly c = wo.common;
  readonly wl = wo.list.title;
  readonly formKey = WOM_BULK_FORM;
  readonly textMax = REASON_TEXT_MAX;
  readonly dueKey = WOM_BULK_DUE_FORM;
  readonly d4 = w4.bulk;
  /** Run 4 R1c CO-5: Change due date sits after Change priority, as the mockup orders the actions. */
  readonly ops: { code: Op; label: string }[] = BULK_OPERATIONS.flatMap((code) => {
    const op = { code: code as Op, label: w7.bulk[code] };
    return code === 'reprioritize' ? [op, { code: DUE_OP as Op, label: w4.bulk.changeDueDate }] : [op];
  });
  private readonly api = inject(Api);
  private readonly router = inject(Router);
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  private readonly title = inject(Title);
  readonly canEdit = this.session.can('work_orders.edit');
  /** One client id per attempt: a repeat of the same call is answered with the same bulk operation and applies nothing twice. */
  readonly attempt = new CreateAttempt();

  readonly items = signal<BulkSelection[]>([]);
  readonly action = signal<Op | ''>('');
  readonly dueDate = signal('');
  readonly dueReason = signal('');
  /** The operation the shown results belong to. */
  readonly doneOp = signal<Op | ''>('');
  readonly person = signal('');
  readonly team = signal('');
  readonly priority = signal('');
  readonly reason = signal('');
  readonly text = signal('');
  readonly people = signal<Choice[]>([]);
  readonly teams = signal<Choice[]>([]);
  readonly priorities = signal<{ valueId: string; label: string }[]>([]);
  readonly holdReasons = signal<LookupValue[]>([]);
  readonly cancelReasons = signal<LookupValue[]>([]);
  readonly errors = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly busy = signal(false);
  readonly results = signal<BulkResult[] | null>(null);

  readonly reasons = computed(() => (this.action() === 'hold' ? this.holdReasons() : this.cancelReasons()));
  readonly otherChosen = computed(() => this.reasons().find((x) => x.valueId === this.reason())?.code === OTHER_REASON_CODE);
  readonly summary = computed(() => bulkSummary(this.results() ?? []));
  readonly applyLabel = computed(() => (this.items().length === 1 ? this.s.applyOne : fmt(this.s.apply, { count: this.items().length })));
  selectedLine = () => (this.items().length === 1 ? this.s.selectedOne : fmt(this.s.selected, { count: this.items().length }));
  itemLine = (x: BulkSelection) => fmt(this.s.item, { number: x.number, title: x.title, status: statusText(x.status, x.statusLabel) });
  numberOf = (id: string) => this.items().find((x) => x.id === id)?.number ?? id;
  refusedLine = (n: number) => fmt(this.s.appliedBody, { refused: n });
  dueResult = (changed: number, refused: number) => fmt(this.d4.result, { changed, refused });
  /** CO-5-AC3: Apply stays disabled, with the reason, until a real date (an impossible date reads empty) and a reason are entered. */
  readonly dueWhy = computed(() => {
    if (this.action() !== DUE_OP) return '';
    const date = /^\d{4}-\d{2}-\d{2}$/.test(this.dueDate());
    const reason = !!this.dueReason().trim();
    return !date && !reason ? this.d4.whyNothing : !date ? this.d4.whyDate : !reason ? this.d4.whyReason : '';
  });

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    const state = (typeof history !== 'undefined' ? history.state : null) as { wwBulk?: BulkSelection[] } | null;
    const list = Array.isArray(state?.wwBulk) ? state!.wwBulk.filter((x) => x && typeof x.id === 'string') : [];
    this.items.set(list);
    if (this.canEdit && list.length) void this.load();
  }

  /** The choices: priorities and reasons from GET /work-orders/lookups; people and teams as scr-wom-assign reads them. */
  async load(): Promise<void> {
    this.loadError.set(null);
    try {
      const [lk, users, teams] = await Promise.all([
        this.api.get<WorkOrderLookups>('/work-orders/lookups'),
        this.session.can('work_orders.assign') ? this.api.get<unknown>('/users', { pageSize: 100, status: 'active' }).catch(() => ({ items: [] })) : Promise.resolve({ items: [] }),
        this.session.can('teams.view') ? this.api.get<unknown>('/teams', { pageSize: 100, status: 'active' }).catch(() => ({ items: [] })) : Promise.resolve({ items: [] }),
      ]);
      this.priorities.set([...lk.priorities].sort((a, b) => a.rank - b.rank).map((p) => ({ valueId: p.valueId, label: p.label })));
      this.holdReasons.set(lk.holdReasons ?? []);
      this.cancelReasons.set(lk.cancelReasons ?? []);
      const byName = (a: Choice, b: Choice) => a.name.localeCompare(b.name);
      this.people.set(itemsOf<{ id: string; fullName?: string; name?: string; status?: string }>(users).filter((u) => !u.status || u.status === 'active')
        .map((u) => ({ id: u.id, name: u.fullName ?? u.name ?? '' })).sort(byName));
      this.teams.set(itemsOf<{ id: string; name: string; status?: string }>(teams).filter((t) => !t.status || t.status === 'active').map((t) => ({ id: t.id, name: t.name })).sort(byName));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.loadError.set(x);
    }
  }

  setAction(v: string): void {
    this.action.set(v === DUE_OP || bulkAllowed(v) ? (v as Op) : '');
    this.dueDate.set('');
    this.dueReason.set('');
    this.reason.set('');
    this.text.set('');
    this.errors.set({});
  }

  private params(op: Op): object {
    switch (op) {
      case DUE_OP:
        return { dueDate: this.dueDate(), reason: this.dueReason().trim() };
      case 'assign':
        return { userIds: this.person() ? [this.person()] : [], teamId: this.team() || null, acknowledgeWarnings: false, reason: null };
      case 'reprioritize':
        return { priorityId: this.priority() };
      case 'hold':
      case 'cancel':
        return { reasonId: this.reason(), reasonText: this.text().trim() || null };
      default:
        return {};
    }
  }

  private validate(op: Op | ''): Record<string, string> {
    const e: Record<string, string> = {};
    if (!op) e['action'] = this.s.actionRequired;
    else if (op === 'assign' && !this.person() && !this.team()) e['who'] = this.s.personRequired;
    else if (op === 'reprioritize' && !this.priority()) e['priority'] = this.s.priorityRequired;
    else if (op === 'hold' || op === 'cancel') {
      const code = this.reasons().find((x) => x.valueId === this.reason())?.code ?? (this.reason() ? 'x' : '');
      Object.assign(e, reasonErrors(code, this.text()));
    }
    return e;
  }

  async apply(): Promise<void> {
    if (this.busy() || this.dueWhy()) return;
    const op = this.action();
    const e = this.validate(op);
    this.errors.set(e);
    this.failure.set(null);
    if (Object.keys(e).length || !op) {
      const first = e['action'] ? 'b-act' : e['who'] ? 'b-who' : e['priority'] ? 'b-pri' : e['reason'] ? 'b-rsn' : 'b-txt';
      setTimeout(() => document.getElementById(first)?.focus());
      return;
    }
    this.busy.set(true);
    try {
      const ids = this.items().map((x) => x.id);
      const res = await this.api.post<BulkResponse>('/work-orders/bulk', bulkBody(op, ids, this.params(op), this.attempt.current()));
      this.attempt.reset();
      this.dirty.clear(this.formKey);
      this.dirty.clear(this.dueKey);
      this.doneOp.set(op);
      this.results.set(res.results ?? []);
      setTimeout(() => document.getElementById('res-h')?.focus());
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (op === DUE_OP) {
        // CO-5-AC3: the server's refusal of the date or the reason shows at its field
        const fe = x.fieldErrors();
        const at: Record<string, string> = {};
        if (fe['dueDate'] ?? fe['params.dueDate']) at['dueDate'] = fe['dueDate'] ?? fe['params.dueDate'];
        if (fe['reason'] ?? fe['params.reason']) at['dueReason'] = fe['reason'] ?? fe['params.reason'];
        this.errors.set(at);
      }
      // bulk_too_many and bulk_not_allowed carry their own sentence (the cap is rule data, never repeated here); nothing was changed
      this.failure.set(problemCode(x) ? problemDetail(x) || this.s.errorBody : `${problemDetail(x)} ${this.s.errorBody}`.trim());
      setTimeout(() => document.getElementById('fail-h')?.focus());
    } finally {
      this.busy.set(false);
    }
  }

  /** Cancel discards the entries, so nothing is left unsaved and the leave prompt never fires. */
  cancel(): void {
    this.dirty.clear(this.formKey);
    this.dirty.clear(this.dueKey);
    void this.router.navigate(['/work-orders']);
  }
}
