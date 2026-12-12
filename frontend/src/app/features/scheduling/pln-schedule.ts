import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input, output, signal } from '@angular/core';
import { NgTemplateOutlet } from '@angular/common';
import { Title } from '@angular/platform-browser';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { uuidv7 } from '../work-orders/client-id';
import { WoDialog } from '../work-orders/dialog';
import { ConfigListView, WorkOrderView } from '../work-orders/models';
import { PLN_SCHEDULE_FORM } from './form-keys';
import { instantInZone } from './pm-models';
import {
  ScheduleCommand, ScheduleGuard, ScheduleHistoryRow, SchedulePreview, fieldErrorsOf, hoursText, instantOf, listOf, localDateOf, localTimeOf, planningList, problemBody,
} from './pln-models';
import { pl6 } from './pln-strings';
import { pl7 } from './pln-strings-r6b';

/** What a caller may preset: the slot of a drop on the board (moveKind drag) or nothing (the order's current schedule). */
export interface SchedulePrefill {
  assigneeUserId?: string | null;
  assigneeTeamId?: string | null;
  date?: string | null;
  time?: string | null;
  moveKind?: 'drag' | 'dialog';
}

interface Candidate { id: string; name: string }

const FIELD_IDS: Record<string, string> = { person: 'sd-who', date: 'sd-date', start: 'sd-start', duration: 'sd-hrs', reason: 'sd-reason', confirm: 'sd-confirms' };

/**
 * scr-pln-schedule-dialog (PLN-02, PLN-03 AC1/AC2, PLN-04 break-in, PLN-01 AC3; spec 7.5, decision table SC1-SC10; K102, K108): the single
 * schedule command used by the board (drag and keyboard), the work order detail and the route /scheduling/schedule/:workOrderId. Person or
 * crew, Date, Start time (site-local), Duration (default from the estimate), Reason (only when the live preview asks for one: a later move
 * than the original, a hard-max warning, a frozen week), the confirmations the preview names, Notify assignee. Every change asks the
 * schedule-preview for the live guards (hard-max line with date, zone and PM; freeze state; capacity numbers; leave; readiness); a hard-max
 * block disables Save. A stale row version answers the conflict banner naming who changed it. The history panel lists every schedule_change
 * row with from, to, reason, actor and actor kind. Embedded (board) it is a modal dialog; on its route it is a page.
 */
@Component({
  selector: 'ww-pln-schedule',
  imports: [RouterLink, NgTemplateOutlet, WoDialog, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    .pln-order{margin:0 0 var(--ww-s3)}
    .pln-tz{font-size:12px;color:var(--ww-mid);border:1px solid var(--ww-border);border-radius:4px;padding:0 4px;margin-left:2px}
    .pln-guards{display:grid;gap:var(--ww-s2);margin-bottom:var(--ww-s3)}
    .pln-guards p{margin:0}
    .pln-check{display:flex;gap:var(--ww-s2);align-items:center;min-height:44px}
    .pln-hist{margin-top:var(--ww-s4)}
  `],
  template: `
    <ng-template #body>
      @if (loadError(); as e) {
        @if (e.kind === 'denied') {
          <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
            <div><h2>{{ s.deniedTitle }}</h2><p>{{ s.deniedBody }}</p></div></div>
        } @else if (e.kind === 'not-found') {
          <div class="ww-empty"><h2>{{ s.notFound }}</h2></div>
        } @else { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
      } @else if (w(); as v) {
        <p class="pln-order"><a class="ww-rec" [routerLink]="['/work-orders', v.id]">{{ v.number }}</a> {{ orderLine(v) }}
          @if (v.dueDate) { - {{ dueText(v) }} }</p>
        @if (conflict(); as cf) {
          <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
            <div><h2>{{ c.conflictTitle }}</h2><p>{{ cf }} {{ c.conflictBody }}</p>
              <div class="ww-actions"><button type="button" class="ww-btn" (click)="reloadOrder()">{{ c.reload }}</button></div></div></div>
        }
        @if (failure(); as f) {
          <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ s.failed }}</h2><p>{{ f }}</p></div></div>
        }
        @let e = errors();
        <form class="ww-form" [attr.data-ww-form]="key" [attr.aria-label]="s.formLabel" (submit)="$event.preventDefault(); save()" novalidate>
          <div class="pln-guards" aria-live="polite">
            @if (asked()) { <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span><div><p>{{ s.confirmAsked }}</p></div></div> }
            @if (notSchedulable()) {
              <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ s.notSchedulable }}</p></div></div>
            }
            @if (preview()?.hardMax) {
              @if (hardMaxBlocked()) {
                <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
                  <div><h2>{{ s.hardMaxBlocked }}</h2><p>{{ hardMaxText(s.hardMaxBlockedBody) }}</p></div></div>
              } @else if (hardMaxWarned()) {
                <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9650;</span>
                  <div><h2>{{ s.hardMaxWarn }}</h2><p>{{ hardMaxText(s.hardMaxWarnBody) }}</p></div></div>
              } @else { <p class="ww-hint">{{ hardMaxText(s.hardMaxLine) }}</p> }
            }
            @if (frozen()) {
              <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9650;</span>
                <div><h2>{{ s.frozen }}</h2><p>{{ frozenText() }}</p></div></div>
            }
            @if (preview()?.leave; as lv) { <p class="ww-chip ww-chip--warning">{{ leaveText(lv) }}</p> }
            @if (preview()?.capacity; as cp) {
              @if (cp.capacityNotSet) { <p class="ww-muted">{{ s.capacityNotSet }}</p> }
              @else {
                <p [class]="capacityWarned() ? 'ww-chip ww-chip--warning' : 'ww-hint'">{{ capacityText(cp) }}</p>
                @if (capacityWarned()) { <p class="ww-hint">{{ s.capacityOver }}</p> }
              }
            }
            @if (qualificationMissing(); as qm) {
              <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9650;</span>
                <div><h2>{{ s7.qualification }}</h2><p>{{ qualificationText(qm) }}</p></div></div>
            }
            @if (preview()?.readiness; as rd) { <p class="ww-muted">{{ readinessText(rd) }}</p> }
          </div>
          <div class="ww-field" [class.is-invalid]="!!e['person']"><label for="sd-who">{{ s.person }} <span class="ww-req">{{ c.req }}</span></label>
            <select class="ww-select" id="sd-who" (change)="pickPerson($any($event.target).value)" [attr.aria-invalid]="e['person'] ? 'true' : null" aria-describedby="sd-who-e">
              <option value="" [selected]="!assignee()">{{ s.choosePerson }}</option>
              @if (people().length) { <optgroup [label]="s.people">@for (p of people(); track p.id) { <option [value]="p.id" [selected]="p.id === assignee()">{{ p.name }}</option> }</optgroup> }
              @if (crews().length) { <optgroup [label]="s.crews">@for (t of crews(); track t.id) { <option [value]="t.id" [selected]="t.id === assignee()">{{ t.name }}</option> }</optgroup> }
            </select>
            @if (e['person']) { <span class="ww-error" id="sd-who-e">{{ e['person'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="!!e['date']"><label for="sd-date">{{ s.date }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="sd-date" type="date" [value]="date()" (input)="setDate($any($event.target).value)" (change)="setDate($any($event.target).value)"
              [attr.aria-invalid]="e['date'] ? 'true' : null" aria-describedby="sd-date-h sd-date-e" />
            <span class="ww-hint" id="sd-date-h">{{ zoneHint() }}</span>
            @if (e['date']) { <span class="ww-error" id="sd-date-e">{{ e['date'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="!!e['start']"><label for="sd-start">{{ s.start }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="sd-start" type="time" [value]="time()" (input)="setTime($any($event.target).value)" (change)="setTime($any($event.target).value)"
              [attr.aria-invalid]="e['start'] ? 'true' : null" aria-describedby="sd-start-h sd-start-e" />
            <span class="ww-hint" id="sd-start-h">{{ startHint(v) }}</span>
            @if (e['start']) { <span class="ww-error" id="sd-start-e">{{ e['start'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="!!e['duration']"><label for="sd-hrs">{{ s.duration }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" id="sd-hrs" type="text" inputmode="decimal" maxlength="6" [value]="duration()" (input)="setDuration($any($event.target).value)"
              (change)="setDuration($any($event.target).value)" [attr.aria-invalid]="e['duration'] ? 'true' : null" aria-describedby="sd-hrs-h sd-hrs-e" />
            <span class="ww-hint" id="sd-hrs-h">{{ v.estimatedHours === null || v.estimatedHours === undefined ? s.durationNoEstimate : s.durationHint }}</span>
            @if (e['duration']) { <span class="ww-error" id="sd-hrs-e">{{ e['duration'] }}</span> }</div>
          @if (reasonNeeded()) {
            @if (preview()?.laterThanOriginal && preview()?.originalStart) { <p class="ww-hint">{{ laterText() }}</p> }
            <div class="ww-field" [class.is-invalid]="!!e['reason']"><label for="sd-reason">{{ s.reason }} <span class="ww-req">{{ c.req }}</span></label>
              @if (reasons().length) {
                <select class="ww-select" id="sd-reason" (change)="setReasonCode($any($event.target).value)" [attr.aria-invalid]="e['reason'] ? 'true' : null" aria-describedby="sd-reason-h sd-reason-e">
                  <option value="" [selected]="!reasonCode()">{{ s.chooseReason }}</option>
                  @for (r of reasons(); track r.code) { <option [value]="r.code" [selected]="r.code === reasonCode()">{{ r.label }}</option> }
                </select>
              } @else {
                <textarea class="ww-textarea" id="sd-reason" rows="2" maxlength="200" [value]="reasonText()" (input)="setReasonText($any($event.target).value)"
                  [attr.aria-invalid]="e['reason'] ? 'true' : null" aria-describedby="sd-reason-h sd-reason-e"></textarea>
              }
              <span class="ww-hint" id="sd-reason-h">{{ s.reasonHint }}</span>
              @if (e['reason']) { <span class="ww-error" id="sd-reason-e">{{ e['reason'] }}</span> }</div>
            @if (reasons().length) {
              <div class="ww-field"><label for="sd-reason-text">{{ s.reasonDetails }} <span class="ww-req">{{ c.opt }}</span></label>
                <textarea class="ww-textarea" id="sd-reason-text" rows="2" maxlength="200" [value]="reasonText()" (input)="setReasonText($any($event.target).value)"></textarea></div>
            }
          }
          @if (confirmGuards().length) {
            <div class="ww-field" id="sd-confirms" tabindex="-1" [class.is-invalid]="!!e['confirm']">
              @for (g of confirmGuards(); track g) {
                <div class="pln-check"><input type="checkbox" [id]="'sd-cf-' + g" [checked]="confirmed().includes(g)" (change)="tick(g, $any($event.target).checked)" />
                  <label [attr.for]="'sd-cf-' + g">{{ confirmLabel(g) }}</label></div>
              }
              @if (e['confirm']) { <span class="ww-error" role="alert">{{ e['confirm'] }}</span> }
            </div>
          }
          <div class="pln-check"><input type="checkbox" id="sd-notify" [checked]="notify()" (change)="notify.set($any($event.target).checked)" /><label for="sd-notify">{{ s.notify }}</label></div>
          @if (busy()) { <div role="status" class="ww-loading">{{ s.saving }}</div> }
          @if (!canMove) { <p class="ww-hint" id="sd-ro">{{ s.readOnlyWhy }}</p> }
          <div class="ww-formfoot">
            <button class="ww-btn" type="button" (click)="close()">{{ c.cancel }}</button>
            <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy() || blocked() || !canMove" [attr.aria-describedby]="canMove ? null : 'sd-ro'">{{ frozen() ? s.saveBreakIn : s.save }}</button>
          </div>
        </form>
        <section class="pln-hist" aria-labelledby="sd-hist-h">
          <h3 id="sd-hist-h">{{ s.history }}</h3>
          @if (history().length) {
            <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.historyCaption }}</caption>
              <thead><tr><th scope="col">{{ s.when }}</th><th scope="col">{{ s.from }}</th><th scope="col">{{ s.to }}</th><th scope="col">{{ s.who }}</th>
                <th scope="col">{{ c.reason }}</th><th scope="col">{{ s.actor }}</th><th scope="col">{{ s.actorKind }}</th><th scope="col">{{ s.how }}</th><th scope="col">{{ s.outcome }}</th></tr></thead>
              <tbody>@for (h of history(); track $index) {
                <tr><td> {{ at(h.createdAt) }}</td><td> {{ h.fromStart ? at(h.fromStart) : s.unscheduled }}</td><td> {{ h.toStart ? at(h.toStart) : s.unscheduled }}</td>
                  <td> {{ h.toAssigneeName ?? c.dash }}</td><td> {{ reasonOf(h) }}</td><td> {{ h.actorName ?? c.dash }}</td><td> {{ kindOf(h.actorKind) }}</td>
                  <td> {{ moveOf(h.moveKind) }}</td><td> {{ outcomeOf(h.outcome) }}</td></tr>
              }</tbody></table></div>
          } @else { <p class="ww-muted">{{ s.historyEmpty }}</p> }
        </section>
      } @else {
        <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ s.loading }}</div></div>
      }
    </ng-template>
    @if (embedded()) {
      <ww-wo-dialog [heading]="s.title" (dismissed)="close()"><ng-container [ngTemplateOutlet]="body" /></ww-wo-dialog>
    } @else {
      <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/scheduling/board">{{ c.crumb }}</a></li><li aria-current="page">{{ s.crumb }}</li></ol></nav>
      <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.pageIntro }}</p></div></div>
      <div class="ww-card"><ng-container [ngTemplateOutlet]="body" /></div>
    }
  `,
})
export class PlnSchedule implements OnInit {
  readonly s = pl6.dialog;
  readonly s7 = pl7.dialog;
  readonly c = pl6.common;
  readonly key = PLN_SCHEDULE_FORM;
  readonly workOrderId = input<string | null>(null);
  readonly prefill = input<SchedulePrefill | null>(null);
  readonly embedded = input(false);
  /** The sentence for the toast after a save (the caller shows it and reloads). */
  readonly saved = output<string>();
  readonly closed = output<void>();
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  private readonly title = inject(Title);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  readonly canMove = this.session.can('scheduling.move');

  readonly w = signal<WorkOrderView | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly people = signal<Candidate[]>([]);
  readonly crews = signal<Candidate[]>([]);
  readonly reasons = signal<{ code: string; label: string }[]>([]);
  readonly history = signal<ScheduleHistoryRow[]>([]);
  readonly preview = signal<SchedulePreview | null>(null);
  readonly assignee = signal('');
  readonly date = signal('');
  readonly time = signal('');
  readonly duration = signal('');
  readonly reasonCode = signal('');
  readonly reasonText = signal('');
  readonly notify = signal(true);
  readonly confirmed = signal<string[]>([]);
  /** Guards the server asked to confirm (409 schedule_confirm_required) that the preview did not name. */
  readonly askedGuards = signal<string[]>([]);
  readonly asked = computed(() => this.askedGuards().length > 0);
  readonly errors = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly conflict = signal<string | null>(null);
  readonly busy = signal(false);
  private id = '';
  private moveKind: 'drag' | 'dialog' = 'dialog';
  private seq = 0;
  private attempt: { payload: string; id: string } | null = null;

  readonly zone = computed(() => this.preview()?.siteTzId || this.w()?.siteTimeZone || 'UTC');
  private readonly guards = computed<ScheduleGuard[]>(() => this.preview()?.guards ?? []);
  readonly notSchedulable = computed(() => this.guards().some((g) => g.name === 'wo_not_schedulable'));
  readonly hardMaxBlocked = computed(() => this.guards().some((g) => g.name === 'hard_max_blocked') || (this.preview()?.hardMax?.mode === 'block' && !!this.preview()?.hardMax?.exceeded));
  readonly hardMaxWarned = computed(() => this.guards().some((g) => g.name === 'hard_max_warned'));
  readonly frozen = computed(() => this.preview()?.freeze?.state === 'frozen' || this.guards().some((g) => g.name === 'frozen_week_confirmed'));
  readonly capacityWarned = computed(() => this.guards().some((g) => g.name === 'capacity_warned'));
  /** Run 4 R6b (K125): the missing qualification names of a qualification_warned preview (warning only; Save stays enabled), or null. */
  readonly qualificationMissing = computed(() => {
    const p = this.preview();
    const warned = this.guards().some((g) => g.name === 'qualification_warned') || !!p?.qualification?.warned;
    if (!warned) return null;
    const names = [...(p?.qualification?.missing ?? []), ...(p?.qualificationWarnings ?? [])].filter((x, i, all) => !!x && all.indexOf(x) === i);
    if (names.length) return names;
    const message = this.guards().find((g) => g.name === 'qualification_warned')?.message;
    return message ? [message] : null;
  });
  readonly blocked = computed(() => !!this.preview()?.blocked || this.guards().some((g) => g.blocking) || this.hardMaxBlocked());
  readonly reasonNeeded = computed(() => !!this.preview()?.laterThanOriginal || this.guards().some((g) => g.requiresReason));
  readonly confirmGuards = computed(() => {
    const out = this.guards().filter((g) => g.requiresConfirm && !g.blocking).map((g) => g.name);
    for (const a of this.askedGuards()) if (!out.includes(a)) out.push(a);
    return out;
  });

  ngOnInit(): void {
    if (!this.embedded()) this.title.setTitle(this.s.pageTitle);
    this.id = this.workOrderId() ?? this.route.snapshot.paramMap.get('workOrderId') ?? '';
    const q = this.route.snapshot.queryParamMap;
    const pre = this.prefill() ?? (this.embedded() ? null : {
      assigneeUserId: q.get('assignee'), assigneeTeamId: q.get('team'), date: q.get('date'), time: q.get('time'), moveKind: q.get('kind') === 'drag' ? 'drag' : 'dialog',
    } as SchedulePrefill);
    this.moveKind = pre?.moveKind === 'drag' ? 'drag' : 'dialog';
    void this.load(pre);
  }

  async load(pre: SchedulePrefill | null = null): Promise<void> {
    this.loadError.set(null);
    try {
      const [v, users, teams, lists] = await Promise.all([
        this.api.get<WorkOrderView>(`/work-orders/${this.id}`),
        this.api.get<unknown>('/users', { pageSize: 200, status: 'active' }).catch(() => ({ items: [] })),
        this.api.get<unknown>('/teams', { pageSize: 200, status: 'active' }).catch(() => ({ items: [] })),
        // Run 7 CO-R7-16 (D3): the two lists under scheduling.view (GET /config/lists needs configuration.view)
        this.api.get<ConfigListView[]>('/scheduling/lookups').catch(() => [] as ConfigListView[]),
      ]);
      const byName = (a: Candidate, b: Candidate) => a.name.localeCompare(b.name);
      this.people.set(listOf<{ id: string; fullName?: string; name?: string; status?: string }>(users).filter((u) => !u.status || u.status === 'active')
        .map((u) => ({ id: u.id, name: u.fullName ?? u.name ?? '' })).sort(byName));
      this.crews.set(listOf<{ id: string; name: string; status?: string }>(teams).filter((t) => !t.status || t.status === 'active').map((t) => ({ id: t.id, name: t.name })).sort(byName));
      const list = planningList<ConfigListView>(lists, 'reschedule_reason', 'Reschedule reason');
      this.reasons.set((list?.values ?? []).filter((x) => x.active).sort((a, b) => a.sortOrder - b.sortOrder).map((x) => ({ code: x.code, label: x.label })));
      this.w.set(v);
      this.fill(v, pre);
      void this.loadHistory();
      this.refresh();
      if (!this.embedded()) setTimeout(() => document.getElementById('page-h')?.focus());
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.loadError.set(x);
    }
  }

  private fill(v: WorkOrderView, pre: SchedulePrefill | null): void {
    const zone = v.siteTimeZone || 'UTC';
    const current = (v.assignees ?? []).find((a) => !a.inactive && (a.userId || a.teamId));
    this.assignee.set(pre?.assigneeUserId || pre?.assigneeTeamId || current?.userId || current?.teamId || '');
    this.date.set(pre?.date || (v.scheduledStart ? localDateOf(v.scheduledStart, zone) : ''));
    this.time.set(pre?.time || (v.scheduledStart ? localTimeOf(v.scheduledStart, zone) : ''));
    this.duration.set(v.estimatedHours === null || v.estimatedHours === undefined ? '' : String(v.estimatedHours));
  }

  async loadHistory(): Promise<void> {
    try {
      this.history.set(listOf<ScheduleHistoryRow>(await this.api.get<unknown>(`/scheduling/work-orders/${this.id}/schedule-history`)));
    } catch {
      this.history.set([]);
    }
  }

  /** Asks the live guards for the slot as it is now (no write); answers that arrive after a newer question are dropped. */
  refresh(): void {
    const v = this.w();
    if (!v) return;
    const start = instantOf(this.date(), this.time(), v.siteTimeZone || 'UTC');
    if (!start) {
      this.preview.set(null);
      return;
    }
    const n = ++this.seq;
    const hours = this.hoursValue();
    // Run 4 R6b (K128): a crew is asked as team=, a person as assignee=
    const crew = this.crews().some((t) => t.id === this.assignee());
    this.api.get<SchedulePreview>(`/scheduling/work-orders/${this.id}/schedule-preview`, {
      start, assignee: crew ? null : this.assignee() || null, team: crew ? this.assignee() : null, duration: hours === undefined ? null : hours,
    }).then((p) => {
      if (n !== this.seq) return;
      this.preview.set(p);
      const names = (p.guards ?? []).filter((g) => g.requiresConfirm).map((g) => g.name);
      this.confirmed.update((cs) => cs.filter((x) => names.includes(x) || this.askedGuards().includes(x)));
    }).catch(() => {
      if (n === this.seq) this.preview.set(null);
    });
  }

  private hoursValue(): number | null | undefined {
    const t = this.duration().trim().replace(',', '.');
    if (!t) return null;
    const n = Number(t);
    return Number.isFinite(n) && n > 0 ? n : undefined;
  }

  private changed(): void {
    this.askedGuards.set([]);
    this.conflict.set(null);
    this.refresh();
  }

  pickPerson(id: string): void {
    if (id === this.assignee()) return;
    this.assignee.set(id);
    this.clearError('person');
    this.changed();
  }

  setDate(value: string): void {
    if (value === this.date()) return;
    this.date.set(value);
    this.clearError('date');
    this.changed();
  }

  setTime(value: string): void {
    if (value === this.time()) return;
    this.time.set(value);
    this.clearError('start');
    this.changed();
  }

  setDuration(value: string): void {
    if (value === this.duration()) return;
    this.duration.set(value);
    this.clearError('duration');
    this.changed();
  }

  setReasonCode(code: string): void {
    this.reasonCode.set(code);
    this.clearError('reason');
  }

  setReasonText(text: string): void {
    this.reasonText.set(text);
    this.clearError('reason');
  }

  tick(name: string, on: boolean): void {
    this.confirmed.update((cs) => (on ? (cs.includes(name) ? cs : [...cs, name]) : cs.filter((x) => x !== name)));
    this.clearError('confirm');
  }

  private clearError(k: string): void {
    if (!this.errors()[k]) return;
    const rest = { ...this.errors() };
    delete rest[k];
    this.errors.set(rest);
  }

  async save(): Promise<void> {
    const v = this.w();
    if (!v || this.busy() || !this.canMove || this.blocked()) return;
    const e: Record<string, string> = {};
    const zone = v.siteTimeZone || 'UTC';
    if (!this.assignee()) e['person'] = this.s.personRequired;
    if (!this.date()) e['date'] = this.s.dateRequired;
    if (!this.time()) e['start'] = this.s.startRequired;
    const hours = this.hoursValue();
    if (hours === undefined) e['duration'] = this.s.durationInvalid;
    const code = this.reasonCode().trim();
    const text = this.reasonText().trim();
    if (this.reasonNeeded() && !code && !text) e['reason'] = this.s.reasonRequired;
    else if (this.reasonNeeded() && code === 'other' && !text) e['reason'] = this.s.otherNeedsText;
    if (this.confirmGuards().some((g) => !this.confirmed().includes(g))) e['confirm'] = this.s.confirmRequired;
    const start = instantOf(this.date(), this.time(), zone);
    if (!start && !e['date'] && !e['start']) e['date'] = this.s.dateRequired;
    this.errors.set(e);
    this.failure.set(null);
    if (Object.keys(e).length) {
      const first = Object.keys(FIELD_IDS).find((k) => e[k]);
      if (first) setTimeout(() => document.getElementById(FIELD_IDS[first])?.focus());
      return;
    }
    const team = this.crews().some((t) => t.id === this.assignee());
    const body: Omit<ScheduleCommand, 'clientOperationId'> = {
      assigneeUserId: team ? null : this.assignee(), assigneeTeamId: team ? this.assignee() : null, start: start!, durationHours: hours ?? null,
      reasonCode: this.reasonNeeded() ? code || null : null, reasonText: this.reasonNeeded() ? text || null : null,
      confirm: this.confirmGuards().filter((g) => this.confirmed().includes(g)), notifyAssignee: this.notify(), rowVersion: v.rowVersion, moveKind: this.moveKind,
    };
    const payload = JSON.stringify(body);
    if (!this.attempt || this.attempt.payload !== payload) this.attempt = { payload, id: uuidv7() };
    this.busy.set(true);
    try {
      await this.api.post<unknown>(`/scheduling/work-orders/${this.id}/schedule`, { clientOperationId: this.attempt.id, ...body });
      this.attempt = null;
      this.dirty.clear(this.key);
      const who = [...this.people(), ...this.crews()].find((p) => p.id === this.assignee())?.name;
      const when = `${this.date()} ${this.time()}`;
      const message = who ? fmt(this.s.savedTo, { number: v.number, name: who, date: when, zone }) : fmt(this.s.saved, { number: v.number, date: when, zone });
      if (this.embedded()) {
        this.saved.emit(message);
        return;
      }
      this.toast.show(message);
      this.askedGuards.set([]);
      this.confirmed.set([]);
      this.reasonCode.set('');
      this.reasonText.set('');
      await this.reloadOrder(false);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.refused(x);
    } finally {
      this.busy.set(false);
    }
  }

  private refused(x: ApiError): void {
    const b = problemBody(x);
    const code = typeof b['code'] === 'string' ? (b['code'] as string) : '';
    if (x.status === 412) {
      const name = typeof b['changedByName'] === 'string' ? (b['changedByName'] as string) : '';
      this.conflict.set(name ? fmt(this.c.changedBy, { name }) : this.c.conflictNoName);
      this.attempt = null;
      void this.reloadOrder(true);
      return;
    }
    if (code === 'schedule_confirm_required') {
      const list = Array.isArray(b['guards']) ? (b['guards'] as unknown[]).map((g) => (typeof g === 'string' ? g : String((g as { name?: string })?.name ?? ''))).filter(Boolean) : [];
      this.askedGuards.set(list);
      setTimeout(() => document.getElementById('sd-confirms')?.focus());
      return;
    }
    const fe = fieldErrorsOf(x);
    const mapped: Record<string, string> = {};
    if (fe['reason'] || fe['reasonText'] || fe['reasonCode']) mapped['reason'] = fe['reason'] ?? fe['reasonCode'] ?? fe['reasonText'];
    if (fe['start']) mapped['date'] = fe['start'];
    if (fe['durationHours']) mapped['duration'] = fe['durationHours'];
    if (fe['assigneeUserId'] || fe['assigneeTeamId']) mapped['person'] = fe['assigneeUserId'] ?? fe['assigneeTeamId'];
    if (!fe['reason'] && code === 'reason_required') mapped['reason'] = x.problem?.detail || this.s.reasonRequired;
    this.errors.set(mapped);
    const rest = Object.entries(fe).filter(([k]) => !['reason', 'reasonCode', 'reasonText', 'start', 'durationHours', 'assigneeUserId', 'assigneeTeamId'].includes(k)).map(([, m]) => m);
    if (!Object.keys(mapped).length || rest.length) this.failure.set(rest.join(' ') || x.problem?.detail || (typeof b['detail'] === 'string' ? (b['detail'] as string) : '') || this.s.failed);
    if (code === 'schedule_hard_max_blocked' || code === 'wo_not_schedulable') this.refresh();
  }

  /** Reads the order again (its row version and schedule); keepInputs leaves the person, date and time as the planner typed them. */
  async reloadOrder(keepInputs = true): Promise<void> {
    try {
      const v = await this.api.get<WorkOrderView>(`/work-orders/${this.id}`);
      this.w.set(v);
      if (!keepInputs) this.fill(v, null);
      void this.loadHistory();
      this.refresh();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.failure.set(x.problem?.detail ?? this.s.failed);
    }
  }

  close(): void {
    this.dirty.clear(this.key);
    if (this.embedded()) {
      this.closed.emit();
      return;
    }
    void this.router.navigate(['/work-orders', this.id]);
  }

  orderLine = (v: WorkOrderView) => fmt(this.s.orderLine, { number: '', title: v.title, priority: v.priorityLabel ?? '' }).trim();
  dueText = (v: WorkOrderView) => fmt(this.s.due, { date: v.dueDate ?? '', zone: this.zone() });
  zoneHint = () => fmt(this.c.zoneHint, { zone: this.zone() });
  startHint = (v: WorkOrderView) => fmt(this.s.startHint, { site: v.siteName ?? '', zone: this.zone() });
  at = (iso: string) => instantInZone(iso, this.zone());
  laterText = () => fmt(this.s.laterHint, { date: this.preview()?.originalStart ? instantInZone(this.preview()!.originalStart!, this.zone()).replace(` ${this.zone()}`, '') : '', zone: this.zone() });
  frozenText = () => fmt(this.s.frozenBody, { date: this.preview()?.freeze?.weekStart ?? this.date(), zone: this.zone() });
  capacityText = (cp: { scheduledHours: number; availableHours: number }) => {
    const who = [...this.people(), ...this.crews()].find((p) => p.id === this.assignee())?.name ?? this.c.person;
    return fmt(this.s.capacityLine, { who, scheduled: hoursText(cp.scheduledHours), available: hoursText(cp.availableHours) });
  };
  leaveText = (lv: { personName: string; localDate: string; leaveType: string | null }) =>
    fmt(this.s.leave, { name: lv.personName, date: `${lv.localDate} ${this.zone()}`, type: lv.leaveType ? fmt(this.s.leaveType, { type: lv.leaveType }) : '' });
  qualificationText = (names: string[]) => fmt(this.s7.qualificationBody, { names: names.join(', ') });
  readinessText = (r: string) => fmt(this.s.readiness, { state: pl6.board.readiness[r] ?? r });
  hardMaxText = (template: string) => {
    const hm = this.preview()?.hardMax;
    if (!hm) return '';
    const pm = [hm.pmNumber, hm.pmName].filter(Boolean).join(' ');
    return fmt(template, { date: hm.localDate, zone: hm.siteTzId || this.zone(), pm, citation: hm.citation ? fmt(this.s.citation, { citation: hm.citation }) : '' });
  };
  confirmLabel = (g: string) => this.s.confirms[g] ?? fmt(this.s.confirmOther, { name: g });
  reasonOf = (h: ScheduleHistoryRow) => {
    const label = h.reasonCode ? (this.reasons().find((r) => r.code === h.reasonCode)?.label ?? h.reasonCode) : '';
    return [label, h.reasonText ?? ''].filter(Boolean).join(': ') || this.c.dash;
  };
  kindOf = (k: string | null) => (k ? (this.s.kinds[k] ?? k) : this.c.dash);
  moveOf = (k: string | null) => (k ? (this.s.moveKinds[k] ?? k) : this.c.dash);
  outcomeOf = (k: string) => this.s.outcomes[k] ?? k;
}
