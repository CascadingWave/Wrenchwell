import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input, signal } from '@angular/core';
import { NgTemplateOutlet } from '@angular/common';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { StatusBadge } from '../../shell/table/status-badge';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { localInZone } from '../assets/models';
import { whenIn } from '../records/common';
import { WoDialog } from '../work-orders/dialog';
import { remainingText, siteInstant } from '../work-orders/models';
import { CLK_CLOSE_FORM, CLK_CORRECTION_FORM, CLK_DECIDE_FORM, CLK_EXTENSION_FORM, CLK_PAUSE_FORM, CLK_START_FORM } from './form-keys';
import { clkR9 } from '../../core/strings/clocks-r9';
import { uuidv7 } from '../work-orders/client-id';
import { ClockExtension, ClockTemplateSummary, DeadlineClock, OPEN_STATUSES, ResponseClock, WorkOrderClocks, fieldErrorsOf, statusTone, statusWord, ruleText } from './models';
import { clk } from './strings';

type Verb = 'start' | 'extension' | 'approve' | 'refuse' | 'correct' | 'close' | 'pause' | 'resume';
type Dlg =
  | { kind: 'start' }
  | { kind: 'extension'; clock: DeadlineClock }
  | { kind: 'approve' | 'refuse'; clock: DeadlineClock; ext: ClockExtension }
  | { kind: 'correct'; clock: DeadlineClock }
  | { kind: 'close'; clock: DeadlineClock }
  | { kind: 'pause'; clock: DeadlineClock };

const KEYS: Record<Verb, string> = {
  start: CLK_START_FORM, extension: CLK_EXTENSION_FORM, approve: CLK_DECIDE_FORM, refuse: CLK_DECIDE_FORM, correct: CLK_CORRECTION_FORM, close: CLK_CLOSE_FORM,
  pause: CLK_PAUSE_FORM, resume: CLK_PAUSE_FORM,
};

/**
 * scr-clk-wo-panel (the Clocks card on scr-wom-detail; PMS-21, Developer ruling R1c-2): the table "Clocks on this work order" with the
 * mockup's columns Clock / Started / Target / Due / State, one row for the response clock and one per deadline clock (template name and
 * version, "Link n of chain" on a chained clock, every date with the site zone label the clock keeps for its life, PMS-21-AC6). Under the
 * table each deadline clock has its row-actions area (CK-C2): Request extension, Approve / Refuse on a waiting request, Correct start and
 * Close clock, each disabled with its reason when the person lacks the verb; the requester never decides their own request (AC3). The
 * explanation, the extension history and the start corrections (old start and due date kept, AC4) are listed there. Start clock opens the
 * start dialog. Every write goes to the server, then the panel reloads; the browser never counts dates.
 */
@Component({
  selector: 'ww-clk-wo-panel',
  imports: [NgTemplateOutlet, RouterLink, StateBanner, StatusBadge, WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    .clk-row{border-top:1px solid var(--ww-border);padding-top:var(--ww-s3);margin-top:var(--ww-s3)}
    .clk-row h3{margin:0 0 var(--ww-s2)} .clk-row ul{margin:var(--ww-s2) 0;padding-left:1.25rem}
    .clk-why{display:block;font-size:.875rem;color:var(--ww-mid)} .clk-sub{display:block;font-size:.875rem;color:var(--ww-mid)}
    .clk-detail h4{margin:var(--ww-s2) 0 var(--ww-s1)} .clk-detail ul{margin:var(--ww-s1) 0;padding-left:1.25rem}
    .clk-pauses{margin-top:var(--ww-s2)} .clk-pauses caption{text-align:left;font-weight:600;padding-bottom:var(--ww-s1)}
  `],
  template: `
    <section class="ww-card" aria-labelledby="clk-panel-h">
      <h2 id="clk-panel-h">{{ s.title }}</h2>
      <div class="ww-actions">
        <button type="button" class="ww-btn" [disabled]="!canEdit" [attr.aria-describedby]="canEdit ? null : 'clk-why-start'" (click)="open({ kind: 'start' })">{{ s.start }}</button>
        @if (!canEdit) { <span class="clk-why" id="clk-why-start">{{ s.needEdit }}</span> }
      </div>
      @if (error(); as e) { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
      @else if (data(); as d) {
        @if (!d.deadlines.length && !responseShown(d.response)) {
          <div class="ww-empty"><h2>{{ s.none }}</h2><p>{{ s.noneBody }}</p></div>
        } @else {
          @if (notice(); as n) { <p class="ww-error" role="alert">{{ n }}</p> }
          <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
            <thead><tr><th scope="col">{{ s.clock }}</th><th scope="col">{{ s.started }}</th><th scope="col">{{ s.target }}</th><th scope="col">{{ s.due }}</th><th scope="col">{{ s.state }}</th>
              <th scope="col">{{ r9.actionsCol }}</th></tr></thead>
            @if (d.response; as r) { @if (responseShown(r)) {
              <tbody><tr><td> {{ s.response }}</td><td> {{ instant(r.startedAt) }}</td><td> {{ targetText(r) }}</td><td> {{ c.dash }}</td>
                <td><ww-status-badge [label]="responseWord(r)" [tone]="responseTone(r)" />@if (responseLeft(r); as left) { <span class="clk-sub"> {{ left }}</span> }</td><td></td></tr></tbody>
            } }
            <!-- Run 9 R1: each deadline clock is its own row group, a region named "Clock <template name>" (the clock card): the summary row with
                 the verbs, then a detail row (explanation, pause history, extensions, corrections) that does not repeat the name -->
            @for (k of d.deadlines; track k.id) {
              <tbody role="region" [attr.aria-label]="regionLabel(k)">
                <tr><td> {{ k.templateName }} v{{ k.version }}@if (k.regulated) { <span class="ww-chip ww-chip--warning">{{ reg }}</span> }
                    @if (k.linkIndex > 0) { <span class="clk-sub"> {{ linkText(k) }}</span> }
                    @if (k.sourceRunId) { <a class="clk-sub" [routerLink]="['/admin/calculations/runs', k.sourceRunId]">{{ r9.sourceRun }}</a> }</td>
                  <td> {{ k.startLocalDate }} {{ k.siteTzId }}</td>
                  <td>@if (k.kind) { {{ ruleOf(k) }} }@if (k.capLocalDate) { <span class="clk-sub"> {{ capLine(k) }}</span> } @else if (k.completeBefore) { <span class="clk-sub"> {{ beforeLine(k) }}</span> } @else if (!k.kind) { {{ c.dash }} }</td>
                  <td> {{ dueText(k) }}@if (k.earliestCloseAt) { <span class="clk-sub"> {{ earliestLine(k) }}</span> }</td>
                  <td><ww-status-badge [label]="word(k.status)" [tone]="tone(k.status)" />
                    @if (isOpen(k)) { <span class="clk-sub"> {{ remaining(k) }}</span> }
                    @if (k.late) { <span class="clk-sub"> {{ s.late }}</span> }</td>
                  <td><div class="ww-actions" role="group" [attr.aria-label]="actionsLabel(k)">
                      @for (v of rowVerbs(k); track v.verb) {
                        <button type="button" class="ww-btn ww-btn-sm" [disabled]="!!v.why || busy()" [attr.aria-describedby]="v.why ? whyId(v.verb, k) : null" (click)="act(v.verb, k)">{{ v.label }}</button>
                      }
                    </div>
                    @for (v of rowVerbs(k); track v.verb) { @if (v.why) { <span class="clk-why" [id]="whyId(v.verb, k)">{{ v.label }}: {{ v.why }}</span> } }</td></tr>
                @if (hasDetail(k)) {
                  <tr class="clk-detail"><td colspan="6">
                    @if (k.closedReasonText) { <p>{{ closedLine(k) }}</p> }
                    @if (k.explanation.length) {
                      <h4>{{ s.explanation }}</h4>
                      <ul>@for (line of k.explanation; track $index) { <li>{{ line }}</li> }</ul>
                    }
                    @if (k.pauses?.length) {
                      <table class="ww-table clk-pauses"><caption>{{ r9.pauseHistory }}</caption>
                        <thead><tr><th scope="col">{{ r9.pausedAt }}</th><th scope="col">{{ r9.resumedAt }}</th><th scope="col">{{ r9.reason }}</th><th scope="col">{{ r9.daysShifted }}</th><th scope="col">{{ r9.by }}</th></tr></thead>
                        <tbody>@for (p of k.pauses; track $index) {
                          <tr><td> {{ zoned(p.pausedAt, k) }}</td><td> {{ p.resumedAt ? zoned(p.resumedAt, k) : r9.stillPaused }}</td><td> {{ p.reason ?? c.dash }}</td>
                            <td> {{ p.daysShifted ?? c.dash }}</td><td> {{ p.pausedByName ?? c.dash }}</td></tr>
                        }</tbody></table>
                    }
                    @if (k.extensions.length) {
                      <h4>{{ s.extensions }}</h4>
                      <ul>@for (x of k.extensions; track x.id) { <li>{{ extensionLine(x, k) }}@if (x.decisionReason) { <span class="clk-sub"> {{ decisionLine(x) }}</span> }</li> }</ul>
                    }
                    @if (k.corrections.length) {
                      <h4>{{ s.corrections }}</h4>
                      <ul>@for (x of k.corrections; track x.id) { <li>{{ correctionLine(x, k) }}</li> }</ul>
                    }
                  </td></tr>
                }
              </tbody>
            }
          </table></div>
        }
      } @else {
        <div role="status" aria-live="polite" class="ww-loading">{{ s.loading }}</div>
      }
    </section>

    <!-- the dialogs sit outside the card: their option texts are not panel content -->
    @if (dialog(); as g) {
        @let e = errors();
        <ww-wo-dialog [heading]="dialogTitle(g)" [intro]="dialogIntro(g)" (dismissed)="close()">
          @switch (g.kind) {
            @case ('start') {
              <form class="ww-form" [attr.data-ww-form]="k.CLK_START_FORM" (submit)="$event.preventDefault(); save()" novalidate>
                @if (templatesNote()) { <p class="ww-hint" role="status">{{ templatesNote() }}</p> }
                <div class="ww-field" [class.is-invalid]="e['templateId']"><label for="clk-tpl">{{ s.template }} <span class="ww-req">{{ c.req }}</span></label>
                  <select class="ww-select" id="clk-tpl" (change)="templateId.set($any($event.target).value)" [attr.aria-invalid]="e['templateId'] ? 'true' : null" aria-describedby="clk-tpl-e">
                    <option value="" [selected]="!templateId()">{{ s.chooseTemplate }}</option>
                    @for (t of templates(); track t.id) { <option [value]="t.id" [selected]="t.id === templateId()">{{ t.name }} ({{ t.code }})</option> }
                  </select>
                  @if (e['templateId']) { <span class="ww-error" id="clk-tpl-e">{{ e['templateId'] }}</span> }</div>
                <div class="ww-field" [class.is-invalid]="e['startAt']"><label for="clk-at">{{ startLabel() }} <span class="ww-req">{{ c.opt }}</span></label>
                  <input class="ww-input" id="clk-at" type="datetime-local" [value]="when()" (input)="when.set($any($event.target).value)"
                    [attr.aria-invalid]="e['startAt'] ? 'true' : null" aria-describedby="clk-at-h clk-at-e" />
                  <span class="ww-hint" id="clk-at-h">{{ s.startNow }}</span>
                  @if (e['startAt']) { <span class="ww-error" id="clk-at-e">{{ e['startAt'] }}</span> }</div>
                <div class="ww-field" [class.is-invalid]="e['secondInputLocalDate']"><label for="clk-second">{{ s.secondDate }} <span class="ww-req">{{ c.opt }}</span></label>
                  <input class="ww-input" id="clk-second" type="date" [value]="second()" (input)="second.set($any($event.target).value)"
                    [attr.aria-invalid]="e['secondInputLocalDate'] ? 'true' : null" aria-describedby="clk-second-h clk-second-e" />
                  <span class="ww-hint" id="clk-second-h">{{ s.secondHint }}</span>
                  @if (e['secondInputLocalDate']) { <span class="ww-error" id="clk-second-e">{{ e['secondInputLocalDate'] }}</span> }</div>
                @if (failure(); as f) { <p class="ww-error" role="alert">{{ f }}</p> }
                <div class="ww-formfoot"><button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ s.start }}</button>
                  <button class="ww-btn" type="button" (click)="close()">{{ c.cancel }}</button></div>
              </form>
            }
            @case ('extension') {
              <form class="ww-form" [attr.data-ww-form]="k.CLK_EXTENSION_FORM" (submit)="$event.preventDefault(); save()" novalidate>
                <div class="ww-field" [class.is-invalid]="e['newDueLocalDate']"><label for="clk-due">{{ s.newDue }} <span class="ww-req">{{ c.req }}</span></label>
                  <input class="ww-input" id="clk-due" type="date" [value]="due()" (input)="due.set($any($event.target).value)"
                    [attr.aria-invalid]="e['newDueLocalDate'] ? 'true' : null" aria-describedby="clk-due-h clk-due-e" />
                  <span class="ww-hint" id="clk-due-h">{{ dueHint(g.clock) }}</span>
                  @if (e['newDueLocalDate']) { <span class="ww-error" id="clk-due-e">{{ e['newDueLocalDate'] }}</span> }</div>
                <ng-container *ngTemplateOutlet="reasonField; context: { $implicit: 'reason' }" />
                @if (failure(); as f) { <p class="ww-error" role="alert">{{ f }}</p> }
                <div class="ww-formfoot"><button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ s.extension }}</button>
                  <button class="ww-btn" type="button" (click)="close()">{{ c.cancel }}</button></div>
              </form>
            }
            @case ('correct') {
              <form class="ww-form" [attr.data-ww-form]="k.CLK_CORRECTION_FORM" (submit)="$event.preventDefault(); save()" novalidate>
                <div class="ww-field" [class.is-invalid]="e['newStartAt']"><label for="clk-new">{{ newStartLabel(g.clock) }} <span class="ww-req">{{ c.req }}</span></label>
                  <input class="ww-input" id="clk-new" type="datetime-local" [value]="when()" (input)="when.set($any($event.target).value)"
                    [attr.aria-invalid]="e['newStartAt'] ? 'true' : null" aria-describedby="clk-new-e" />
                  @if (e['newStartAt']) { <span class="ww-error" id="clk-new-e">{{ e['newStartAt'] }}</span> }</div>
                <ng-container *ngTemplateOutlet="reasonField; context: { $implicit: 'reason' }" />
                @if (failure(); as f) { <p class="ww-error" role="alert">{{ f }}</p> }
                <div class="ww-formfoot"><button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ s.correct }}</button>
                  <button class="ww-btn" type="button" (click)="close()">{{ c.cancel }}</button></div>
              </form>
            }
            @case ('pause') {
              <form class="ww-form" [attr.data-ww-form]="k.CLK_PAUSE_FORM" (submit)="$event.preventDefault(); save()" novalidate>
                <ng-container *ngTemplateOutlet="reasonField; context: { $implicit: 'reason' }" />
                @if (failure(); as f) { <p class="ww-error" role="alert">{{ f }}</p> }
                <div class="ww-formfoot"><button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ r9.pause }}</button>
                  <button class="ww-btn" type="button" (click)="close()">{{ c.cancel }}</button></div>
              </form>
            }
            @case ('close') {
              <form class="ww-form" [attr.data-ww-form]="k.CLK_CLOSE_FORM" (submit)="$event.preventDefault(); save()" novalidate>
                <ng-container *ngTemplateOutlet="reasonField; context: { $implicit: 'reasonText' }" />
                @if (failure(); as f) { <p class="ww-error" role="alert">{{ f }}</p> }
                <div class="ww-formfoot"><button class="ww-btn ww-btn--danger" type="submit" [disabled]="busy()">{{ s.close }}</button>
                  <button class="ww-btn" type="button" (click)="close()">{{ c.cancel }}</button></div>
              </form>
            }
            @default {
              <form class="ww-form" [attr.data-ww-form]="k.CLK_DECIDE_FORM" (submit)="$event.preventDefault(); save()" novalidate>
                <ng-container *ngTemplateOutlet="reasonField; context: { $implicit: 'reason' }" />
                @if (failure(); as f) { <p class="ww-error" role="alert">{{ f }}</p> }
                <div class="ww-formfoot"><button class="ww-btn" [class.ww-btn--primary]="g.kind === 'approve'" [class.ww-btn--danger]="g.kind === 'refuse'" type="submit"
                    [disabled]="busy()">{{ g.kind === 'approve' ? s.approve : s.refuse }}</button>
                  <button class="ww-btn" type="button" (click)="close()">{{ c.cancel }}</button></div>
              </form>
            }
          }
        </ww-wo-dialog>
      }
      <ng-template #reasonField let-key>
        <div class="ww-field" [class.is-invalid]="errors()[key]"><label for="clk-reason">{{ c.reason }} <span class="ww-req">{{ c.req }}</span></label>
          <textarea class="ww-textarea" id="clk-reason" rows="3" maxlength="500" [value]="reason()" (input)="reason.set($any($event.target).value)"
            [attr.aria-invalid]="errors()[key] ? 'true' : null" aria-describedby="clk-reason-e"></textarea>
          @if (errors()[key]) { <span class="ww-error" id="clk-reason-e">{{ errors()[key] }}</span> }</div>
      </ng-template>
  `,
})
export class ClkWoPanel implements OnInit {
  readonly s = clk.panel;
  readonly c = clk.common;
  /** The form keys (form-keys.ts), one constant per form. */
  readonly k = { CLK_START_FORM, CLK_EXTENSION_FORM, CLK_CORRECTION_FORM, CLK_CLOSE_FORM, CLK_DECIDE_FORM, CLK_PAUSE_FORM };
  readonly r9 = clkR9.panel;
  readonly reg = clk.list.regulated;
  readonly workOrderId = input.required<string>();
  /** The work order's site zone (scr-wom-detail passes it); the start dialog reads its date and time in it. */
  readonly zone = input('');
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  readonly canEdit = this.session.can('work_orders.edit');
  private readonly canApprove = this.session.can('work_orders.approve');
  private readonly canCorrect = this.session.can('work_orders.correct');
  private readonly canClose = this.session.can('work_orders.close');
  private readonly me = this.session.me()?.user.id ?? '';

  readonly data = signal<WorkOrderClocks | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly dialog = signal<Dlg | null>(null);
  readonly errors = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  readonly templates = signal<ClockTemplateSummary[]>([]);
  readonly templatesNote = signal('');
  readonly templateId = signal('');
  readonly when = signal('');
  readonly second = signal('');
  readonly due = signal('');
  readonly reason = signal('');
  /** Run 9 R1: a refusal of a verb without a dialog (Resume), shown above the table. */
  readonly notice = signal<string | null>(null);

  /** The zone of the work order's site: the input, else a clock's, else the organization's. */
  readonly siteZone = computed(() => this.zone() || this.data()?.deadlines[0]?.siteTzId || this.session.me()?.organization.defaultTimeZone || 'UTC');
  readonly startLabel = computed(() => fmt(this.s.startAt, { zone: this.siteZone() }));

  word = statusWord;
  tone = statusTone;
  isOpen = (k: DeadlineClock) => OPEN_STATUSES.includes(k.status);
  instant = (iso: string | null) => (iso ? whenIn(iso, this.siteZone()) : this.c.dash);
  linkText = (k: DeadlineClock) => fmt(this.s.link, { n: k.linkIndex + 1 });
  ruleOf = (k: DeadlineClock) => ruleText({ kind: k.kind ?? '', length: k.length ?? 0, unit: k.unit ?? '', fixedMonth: k.fixedMonth ?? null, fixedDay: k.fixedDay ?? null });
  capLine = (k: DeadlineClock) => `${fmt(this.s.capLine, { date: k.capLocalDate })} ${k.siteTzId}`;
  beforeLine = (k: DeadlineClock) => `${fmt(this.s.completeBefore, { date: k.completeBefore })} ${k.siteTzId}`;
  remaining = (k: DeadlineClock) => {
    if (k.unit === 'hours' && k.remainingSeconds !== null && k.remainingSeconds !== undefined) {
      const h = Math.floor(Math.max(0, k.remainingSeconds) / 3600);
      return h === 0 ? this.r9.lessThanHour : h === 1 ? this.r9.hourLeft : fmt(this.r9.hoursLeft, { n: h });
    }
    return k.daysRemaining === 1 ? this.s.remainingOne : fmt(this.s.remaining, { n: k.daysRemaining });
  };
  closedLine = (k: DeadlineClock) => fmt(this.s.closedReason, { reason: k.closedReasonText });
  regionLabel = (k: DeadlineClock) => fmt(this.r9.clockRegion, { name: k.templateName });
  /** PEN-02: an hour clock's due instant as the server wrote it ("2027-06-01 19:00 CDT"); a day clock's local date with the site zone. */
  dueText = (k: DeadlineClock) => k.dueLocal || `${k.dueLocalDate} ${k.siteTzId}`;
  zoned = (iso: string, k: DeadlineClock) => whenIn(iso, k.siteTzId);
  earliestLine = (k: DeadlineClock) => {
    const when = fmt(this.r9.earliestClose, { when: whenIn(k.earliestCloseAt, k.siteTzId) });
    const mode = k.earlyCloseMode === 'block' ? this.r9.earliestCloseBlock : k.earlyCloseMode === 'reason' ? this.r9.earliestCloseReason : '';
    return mode ? `${when} (${mode})` : when;
  };
  hasDetail = (k: DeadlineClock) => !!(k.closedReasonText || k.explanation.length || k.pauses?.length || k.extensions.length || k.corrections.length);
  actionsLabel = (k: DeadlineClock) => fmt(this.s.actions, { name: `${k.templateName} v${k.version}` });
  whyId = (verb: Verb, k: DeadlineClock) => `clk-why-${verb}-${k.id}`;
  dueHint = (k: DeadlineClock) => fmt(this.s.newDueHint, { zone: k.siteTzId });
  newStartLabel = (k: DeadlineClock) => fmt(this.s.newStart, { zone: k.siteTzId });
  responseShown = (r: ResponseClock | null) => !!r && !!r.state && r.state !== 'none';
  responseWord = (r: ResponseClock) => this.s.responseStates[r.state] ?? statusWord(r.state);
  responseTone = (r: ResponseClock) => ({ running: 'info', paused: 'warning', stopped: 'success', breached: 'danger' } as const)[r.state as 'running'] ?? 'neutral';
  responseLeft = (r: ResponseClock) => (r.state === 'running' && r.remainingMinutes !== null && r.remainingMinutes !== undefined ? remainingText(r.remainingMinutes) : '');
  targetText = (r: ResponseClock) => {
    const m = r.targetMinutes;
    if (!m) return this.c.dash;
    return m % 60 === 0 ? fmt(this.s.responseTarget, { h: m / 60 }) : fmt(this.s.responseTargetMin, { m });
  };
  extensionLine = (x: ClockExtension, k: DeadlineClock) =>
    fmt(this.s.extensionLine, { status: this.s.extStatuses[x.status] ?? x.status, date: x.newDueLocalDate, zone: k.siteTzId, reason: x.reason, name: x.requestedByName ?? '' });
  decisionLine = (x: ClockExtension) => fmt(this.s.decisionLine, { name: x.decidedByName ?? '', reason: x.decisionReason });
  correctionLine = (x: { oldStartLocalDate: string; oldDueLocalDate: string; newStartLocalDate: string; newDueLocalDate: string; reason: string; correctedByName: string | null }, k: DeadlineClock) =>
    fmt(this.s.correctionLine, {
      oldStart: x.oldStartLocalDate, oldDue: x.oldDueLocalDate, newStart: x.newStartLocalDate, newDue: x.newDueLocalDate, zone: k.siteTzId, reason: x.reason, name: x.correctedByName ?? '',
    });

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      const d = await this.api.get<WorkOrderClocks>(`/work-orders/${this.workOrderId()}/clocks`);
      this.data.set({ response: d.response ?? null, deadlines: d.deadlines ?? [] });
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.error.set(x);
    }
  }

  private pending(k: DeadlineClock): ClockExtension | undefined {
    return k.extensions.find((x) => x.status === 'requested');
  }

  /** The verbs of one clock with the reason each is not offered (CK-C2): permission first, then the clock's state. */
  rowVerbs(k: DeadlineClock): { verb: Verb; label: string; why: string }[] {
    const open = this.isOpen(k);
    const state = open ? '' : k.status === 'paused' ? this.r9.pausedWhy : this.s.notOpen;
    const out: { verb: Verb; label: string; why: string }[] = [{ verb: 'extension', label: this.s.extension, why: !this.canEdit ? this.s.needEdit : state }];
    // Run 9 R1 (PEN-04): Pause on an open clock, Resume on a paused one (work_orders.approve; the clock's rule is checked by the server)
    if (k.status === 'paused') out.push({ verb: 'resume', label: this.r9.resume, why: !this.canApprove ? this.r9.needApprove : '' });
    else out.push({ verb: 'pause', label: this.r9.pause, why: !this.canApprove ? this.r9.needApprove : state });
    const p = this.pending(k);
    if (p) {
      const why = !this.canApprove ? this.s.needApprove : p.requestedBy === this.me ? this.s.ownRequest : '';
      out.push({ verb: 'approve', label: this.s.approve, why }, { verb: 'refuse', label: this.s.refuse, why });
    }
    out.push(
      { verb: 'correct', label: this.s.correct, why: !this.canCorrect ? this.s.needCorrect : state },
      { verb: 'close', label: this.s.close, why: !this.canClose ? this.s.needClose : state },
    );
    return out;
  }

  act(verb: Verb, k: DeadlineClock): void {
    if (verb === 'resume') {
      void this.resume(k);
      return;
    }
    if (verb === 'approve' || verb === 'refuse') {
      const ext = this.pending(k);
      if (ext) this.open({ kind: verb, clock: k, ext });
    } else if (verb !== 'start') this.open({ kind: verb, clock: k } as Dlg);
  }

  /** PEN-04: Resume posts at once (the pause reason is already on the record); the operation id makes a retry one resume. */
  private async resume(k: DeadlineClock): Promise<void> {
    if (this.busy()) return;
    this.notice.set(null);
    this.busy.set(true);
    try {
      await this.api.post(`/work-orders/${this.workOrderId()}/clocks/${k.id}/resume`, { reason: null }, { 'X-Client-Operation-Id': uuidv7() });
      this.toast.show(this.r9.done['resume']);
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.notice.set(`${this.s.failed}. ${x.problem?.detail ?? Object.values(fieldErrorsOf(x))[0] ?? this.s.failedBody}`);
    } finally {
      this.busy.set(false);
    }
  }

  /** One operation id per opened pause dialog: a retry of the same submit is one pause (RequiresOperationId). */
  private pauseOp = uuidv7();

  open(g: Dlg): void {
    if (g.kind === 'pause') this.pauseOp = uuidv7();
    this.errors.set({});
    this.failure.set(null);
    this.reason.set('');
    this.notice.set(null);
    this.due.set('');
    this.second.set('');
    this.templateId.set('');
    if (g.kind === 'start') {
      this.when.set('');
      void this.loadTemplates();
    } else if (g.kind === 'correct') {
      this.when.set(localInZone(Date.parse(g.clock.startedAt), g.clock.siteTzId));
    }
    this.dialog.set(g);
  }

  private async loadTemplates(): Promise<void> {
    this.templatesNote.set('');
    try {
      const r = await this.api.get<{ items: ClockTemplateSummary[] }>('/clocks/templates');
      const active = (r.items ?? []).filter((t) => t.state !== 'retired');
      this.templates.set(active);
      if (!active.length) this.templatesNote.set(this.s.noTemplates);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.templates.set([]);
      this.templatesNote.set(this.s.noTemplates);
    }
  }

  dialogTitle(g: Dlg): string {
    return {
      start: this.s.startTitle, extension: this.s.extensionTitle, approve: this.s.decideTitle, refuse: this.s.decideTitle, correct: this.s.correctTitle, close: this.s.closeTitle,
      pause: this.r9.pauseTitle,
    }[g.kind];
  }

  dialogIntro(g: Dlg): string {
    if (g.kind === 'approve' || g.kind === 'refuse') return fmt(this.s.decideIntro, { date: g.ext.newDueLocalDate, zone: g.clock.siteTzId, reason: g.ext.reason });
    if (g.kind === 'correct') return this.s.correctIntro;
    if (g.kind === 'close') return this.s.closeIntro;
    if (g.kind === 'pause') return this.r9.pauseIntro;
    return '';
  }

  close(): void {
    const g = this.dialog();
    if (g) this.dirty.clear(KEYS[g.kind]);
    this.dialog.set(null);
  }

  /** The dialog's write; field errors from the server show at their field, anything else in the dialog. */
  async save(): Promise<void> {
    const g = this.dialog();
    if (!g || this.busy()) return;
    const id = this.workOrderId();
    const reason = this.reason().trim();
    const e: Record<string, string> = {};
    let url = '';
    let body: object = {};
    let headers: Record<string, string> | undefined;
    switch (g.kind) {
      case 'pause':
        // PEN-04: the clock's rule decides whether a reason is needed and whether a pause is allowed (server); a retry is one pause
        url = `/work-orders/${id}/clocks/${g.clock.id}/pause`;
        body = { reason: reason || null };
        headers = { 'X-Client-Operation-Id': this.pauseOp };
        break;
      case 'start': {
        if (!this.templateId()) e['templateId'] = this.s.templateRequired;
        url = `/work-orders/${id}/clocks`;
        body = { templateId: this.templateId(), startAt: siteInstant(this.when(), this.siteZone()), startEventRef: null, secondInputLocalDate: this.second() || null };
        break;
      }
      case 'extension':
        if (!this.due()) e['newDueLocalDate'] = this.s.dueRequired;
        if (!reason) e['reason'] = this.c.reasonRequired;
        url = `/work-orders/${id}/clocks/${g.clock.id}/extensions`;
        body = { newDueLocalDate: this.due(), reason };
        break;
      case 'approve':
      case 'refuse':
        if (!reason) e['reason'] = this.c.reasonRequired;
        url = `/work-orders/${id}/clocks/${g.clock.id}/extensions/${g.ext.id}/decide`;
        body = { approve: g.kind === 'approve', reason };
        break;
      case 'correct': {
        const at = siteInstant(this.when(), g.clock.siteTzId);
        if (!at) e['newStartAt'] = this.s.startRequired;
        if (!reason) e['reason'] = this.c.reasonRequired;
        url = `/work-orders/${id}/clocks/${g.clock.id}/corrections`;
        body = { newStartAt: at, reason };
        break;
      }
      case 'close':
        if (!reason) e['reasonText'] = this.c.reasonRequired;
        url = `/work-orders/${id}/clocks/${g.clock.id}/close`;
        body = { reasonText: reason };
        break;
    }
    this.errors.set(e);
    this.failure.set(null);
    if (Object.keys(e).length) return;
    this.busy.set(true);
    try {
      await this.api.post(url, body, headers);
      this.close();
      this.toast.show(g.kind === 'pause' ? this.r9.done['pause'] : this.s.done[g.kind]);
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const fe = fieldErrorsOf(x);
      if (Object.keys(fe).length) this.errors.set(fe);
      const shown = Object.keys(fe).some((k) => ['templateId', 'startAt', 'secondInputLocalDate', 'newDueLocalDate', 'reason', 'newStartAt', 'reasonText'].includes(k));
      if (!shown) this.failure.set(`${this.s.failed}. ${x.problem?.detail ?? Object.values(fe)[0] ?? this.s.failedBody}`);
    } finally {
      this.busy.set(false);
    }
  }
}
