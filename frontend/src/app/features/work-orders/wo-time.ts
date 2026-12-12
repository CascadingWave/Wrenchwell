import { ChangeDetectionStrategy, ChangeDetectorRef, Component, DestroyRef, computed, effect, inject, input, output, signal, untracked } from '@angular/core';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { tec } from '../../core/strings/technician';
import { w5 } from '../../core/strings/work-orders-r5a';
import { DirtyTracker } from '../../shell/dirty';
import { RestoreForm } from '../../shell/restore-form';
import { drf } from '../../core/strings/drafts-r7b';
import { Toast } from '../../shell/toast';
import { localInZone } from '../assets/models';
import { CreateAttempt, isRetryableFailure } from './client-id';
import { WoDialog } from './dialog';
import { WOM_CORRECTION_REQUEST_FORM, WOM_TIME_ADD_FORM, WOM_TIME_ASK_FIX_FORM, WOM_TIME_CORRECT_FORM } from './form-keys';
import { w6b } from '../../core/strings/work-orders-r6b';
import { askFixRoute, correctionBody } from './models-r6b';
import { WorkOrderView, problemCode, problemDetail, siteInstant, siteTime } from './models';
import {
  TimeCorrection, TimeEntryView, TimeViewR5a, currentHours, fixPending, fixReasonOf, decimalOf, elapsedText, hoursText, lateNeeded, rateText, costText, sortedEntries, timeBody, timeViewOf,
  varianceText,
} from './models-r5a';
import { OpApi } from './op-api';

const SEALED = ['closed', 'cancelled', 'declined'];
/** Statuses in which time may be added by hand (TE3: not Closed; the work has started). */
const ADDABLE = ['in_progress', 'on_hold', 'completed'];
const MAX_HOURS = 24;

type Errors = Record<string, string>;

/**
 * The Time section (WOM-17, MOB-09; WorkOrders spec 6.4 TE1-TE5, 7.5, 9.1 scr-wom-execute and scr-wom-time-add; contract F68,
 * F74, F75). On scr-wom-execute: Start timer / Stop timer (the elapsed time counts from the SERVER start), Add time (the
 * scr-wom-time-add dialog), estimate against actual. On scr-wom-detail the same read view for planners. Every entry shows
 * its corrections beside the recorded value (the entry itself never changes); the owner may Ask for a fix, a holder of
 * work_orders.correct may Correct time with a reason. Rate and cost show only when the server sends them (view_costs),
 * and a missing rate says Rate missing, never 0.
 */
@Component({
  selector: 'ww-wo-time',
  imports: [WoDialog, RestoreForm],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    :host{display:block;min-width:0}
    p,li{overflow-wrap:anywhere}
    .ww-chip{white-space:normal;max-width:100%;overflow-wrap:anywhere}
    .ww-r5-clock{display:flex;flex-wrap:wrap;align-items:baseline;gap:var(--ww-s2)}
    .ww-r5-elapsed{font-size:1.5rem;font-weight:600}
    .ww-r5-list{list-style:none;margin:var(--ww-s3) 0 0;padding:0}
    .ww-r5-item{border-top:1px solid var(--ww-border);padding:var(--ww-s2) 0;min-width:0}
    .ww-r5-row{display:flex;flex-wrap:wrap;gap:var(--ww-s1) var(--ww-s3);margin:0}
    .ww-r5-item p{margin:var(--ww-s1) 0 0}
    .ww-r5-item .ww-actions{margin-top:var(--ww-s2)}
    .ww-actions{flex-wrap:wrap}
  `],
  template: `
    <section class="ww-card" aria-labelledby="tm-h">
      <h2 id="tm-h">{{ t.title }}</h2>
      @if (failed()) {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><p>{{ t.loadFailed }}</p><div class="ww-actions"><button type="button" class="ww-btn" (click)="load()">{{ c.tryAgain }}</button></div></div></div>
      } @else if (data(); as d) {
        <p>{{ summary(d) }} @if (over(d)) { <span class="ww-chip ww-chip--warning">{{ t.over }}</span> }</p>
        @if (mine(); as r) {
          <p class="ww-r5-clock"><span class="ww-num ww-r5-elapsed">{{ elapsed(r) }}</span> <span>{{ runningText(r) }}</span></p>
          @if (r.overLimit) { <p class="ww-chip ww-chip--warning">{{ t.overLimit }}</p> }
        }
        @if (mode() === 'execute' || canAdd()) {
          <div class="ww-actions">
            @if (mode() === 'execute') {
              @if (mine(); as r) { <button type="button" class="ww-btn ww-btn--primary" [disabled]="busy()" (click)="stop(r)">{{ t.stop }}</button> }
              @else if (live()) { <button type="button" class="ww-btn ww-btn--primary" [disabled]="busy()" (click)="start()">{{ t.startTimer }}</button> }
            }
            @if (canAdd()) { <button type="button" class="ww-btn" (click)="openAdd()">{{ t.add }}</button> }
          </div>
        }
        @if (mode() === 'execute' && !live() && !mine() && !sealed()) { <p class="ww-hint">{{ t.notInProgress }}</p> }
        @if (note(); as n) { <p [class]="n.error ? 'ww-error' : 'ww-hint'" [attr.role]="n.error ? 'alert' : 'status'">{{ n.text }}</p> }
        @if (entries().length) {
          <ul class="ww-r5-list" [attr.aria-label]="t.listLabel">
            @for (e of entries(); track e.id) {
              <li class="ww-r5-item">
                <p class="ww-r5-row"><strong>{{ e.userName || c.dash }}</strong><span>{{ dateOf(e) }}</span>
                  <span class="ww-num">{{ e.state === 'running' ? t.runningLabel : hours(e.hours) }}</span></p>
                @if (e.lateEntry) { <p class="ww-hint">{{ lateText(e) }}</p> }
                @if (e.note) { <p>{{ e.note }}</p> }
                @if (showsRate(e)) { <p class="ww-hint">{{ rateLine(e) }}</p> }
                @for (cr of e.corrections ?? []; track $index) { <p><span class="ww-chip ww-chip--info">{{ correctedText(cr) }}</span></p> }
                @if (fixPendingOf(e)) { <p><span class="ww-chip ww-chip--warning">{{ fixText(e) }}</span></p> }
                @if (canAskFix(e) || canCorrect(e)) {
                  <div class="ww-actions">
                    @if (canAskFix(e)) { <button type="button" class="ww-btn" [attr.aria-label]="rowName(t.askFixName, e)" (click)="openFix(e)">{{ t.askFix }}</button> }
                    @if (canCorrect(e)) { <button type="button" class="ww-btn" [attr.aria-label]="rowName(t.correctName, e)" (click)="openCorrect(e)">{{ t.correct }}</button> }
                  </div>
                }
              </li>
            }
          </ul>
        } @else { <p class="ww-muted">{{ t.none }}</p> }
      } @else {
        <div role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ c.loading }}</div></div>
      }

      @if (addOpen()) {
        <ww-wo-dialog [heading]="a.title" [intro]="a.intro" (dismissed)="closeAdd()">
          <form class="ww-form" wwRestore [attr.data-ww-form]="addKey" (submit)="$event.preventDefault(); saveAdd()" novalidate>
            @if (addLost()) {
              <div class="ww-banner ww-banner--error" role="alert"><div><h3>{{ c.notSaved }}</h3><p>{{ c.notSavedBody }}</p>
                <div class="ww-actions"><button type="button" class="ww-btn ww-btn--primary" [disabled]="busy()" (click)="retryAdd()">{{ retryText }}</button></div></div></div>
            } @else if (addFailure(); as f) { <p class="ww-error" role="alert">{{ f }}</p> }
            @if (canOthers()) {
              <div class="ww-field" [class.is-invalid]="!!addErrors()['person']"><label for="ta-p">{{ a.person }} <span class="ww-req">{{ c.req }}</span></label>
                <select class="ww-select" id="ta-p" name="ta-p" (change)="setAdd('person', $any($event.target).value)" aria-describedby="ta-p-h ta-p-e" [attr.aria-invalid]="!!addErrors()['person']">
                  @for (p of people(); track p.id) { <option [value]="p.id" [selected]="p.id === add().person">{{ p.name }}</option> }
                </select>
                <span class="ww-hint" id="ta-p-h">{{ a.personHint }}</span>
                @if (addErrors()['person']) { <span class="ww-error" id="ta-p-e">{{ addErrors()['person'] }}</span> }</div>
            }
            <div class="ww-field" [class.is-invalid]="!!addErrors()['date']"><label for="ta-d">{{ a.date }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input" id="ta-d" name="ta-d" type="date" [max]="today()" [value]="add().date" (input)="setAdd('date', $any($event.target).value)"
                (change)="setAdd('date', $any($event.target).value)" aria-describedby="ta-d-h ta-d-e" [attr.aria-invalid]="!!addErrors()['date']" />
              <span class="ww-hint" id="ta-d-h">{{ zoneText() }}</span>
              @if (addErrors()['date']) { <span class="ww-error" id="ta-d-e">{{ addErrors()['date'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="!!addErrors()['hours']"><label for="ta-h">{{ a.hours }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input" id="ta-h" name="ta-h" type="text" inputmode="decimal" autocomplete="off" [value]="add().hours" (input)="setAdd('hours', $any($event.target).value)"
                aria-describedby="ta-h-h ta-h-e" [attr.aria-invalid]="!!addErrors()['hours']" />
              <span class="ww-hint" id="ta-h-h">{{ a.hoursHint }}</span>
              @if (addErrors()['hours']) { <span class="ww-error" id="ta-h-e">{{ addErrors()['hours'] }}</span> }</div>
            @if (overAfter(); as o) { <p class="ww-hint" role="status">{{ o }}</p> }
            <div class="ww-field"><label for="ta-n">{{ a.note }} <span class="ww-req">{{ c.opt }}</span></label>
              <textarea class="ww-input ww-textarea" id="ta-n" name="ta-n" rows="2" maxlength="1000" [value]="add().note" (input)="setAdd('note', $any($event.target).value)"></textarea></div>
            @if (lateShown()) {
              <div class="ww-field" [class.is-invalid]="!!addErrors()['lateReason']"><label for="ta-l">{{ a.late }} <span class="ww-req">{{ c.req }}</span></label>
                <textarea class="ww-input ww-textarea" id="ta-l" name="ta-l" rows="2" maxlength="500" [value]="add().lateReason" (input)="setAdd('lateReason', $any($event.target).value)"
                  aria-describedby="ta-l-h ta-l-e" [attr.aria-invalid]="!!addErrors()['lateReason']"></textarea>
                <span class="ww-hint" id="ta-l-h">{{ a.lateHint }}</span>
                @if (addErrors()['lateReason']) { <span class="ww-error" id="ta-l-e">{{ addErrors()['lateReason'] }}</span> }</div>
            }
            <div class="ww-dialog-actions"><button type="button" class="ww-btn" (click)="closeAdd()">{{ c.cancel }}</button>
              <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ a.save }}</button></div>
          </form>
        </ww-wo-dialog>
      }

      @if (fixFor(); as e) {
        <ww-wo-dialog [heading]="f.title" [intro]="sealedFix() ? cr.intro : f.intro" (dismissed)="closeFix()">
          <form class="ww-form" [attr.data-ww-form]="sealedFix() ? crKey : fixKey" (submit)="$event.preventDefault(); saveFix(e)" novalidate>
            @if (fixFailure(); as ff) { <p class="ww-error" role="alert">{{ ff }}</p> }
            <p>{{ entryLine(e) }}</p>
            <div class="ww-field" [class.is-invalid]="!!fixError()"><label for="tf-r">{{ f.reason }} <span class="ww-req">{{ c.req }}</span></label>
              <textarea class="ww-input ww-textarea" id="tf-r" name="tf-r" rows="3" maxlength="500" [value]="fixReason()" (input)="fixReason.set($any($event.target).value)"
                aria-describedby="tf-r-e" [attr.aria-invalid]="!!fixError()"></textarea>
              @if (fixError(); as fe) { <span class="ww-error" id="tf-r-e">{{ fe }}</span> }</div>
            @if (sealedFix()) {
              <!-- R6b F107/F115: on a Closed order the request is a correction request with the value asked for -->
              <div class="ww-field"><label for="tf-v">{{ cr.requested }} <span class="ww-req">{{ c.opt }}</span></label>
                <input class="ww-input" id="tf-v" name="tf-v" type="text" maxlength="1000" [value]="fixValue()" (input)="fixValue.set($any($event.target).value)" aria-describedby="tf-v-h" />
                <span class="ww-hint" id="tf-v-h">{{ cr.requestedHint }}</span></div>
            }
            <div class="ww-dialog-actions"><button type="button" class="ww-btn" (click)="closeFix()">{{ c.cancel }}</button>
              <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ sealedFix() ? cr.send : f.save }}</button></div>
          </form>
        </ww-wo-dialog>
      }

      @if (corrFor(); as e) {
        <ww-wo-dialog [heading]="k.title" [intro]="k.intro" (dismissed)="closeCorrect()">
          <form class="ww-form" [attr.data-ww-form]="corrKey" (submit)="$event.preventDefault(); saveCorrect(e)" novalidate>
            @if (corrFailure(); as cf) { <p class="ww-error" role="alert">{{ cf }}</p> }
            <p>{{ currentLine(e) }}</p>
            <div class="ww-field" [class.is-invalid]="!!corrErrors()['hours']"><label for="tc-h">{{ k.hours }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input" id="tc-h" name="tc-h" type="text" inputmode="decimal" autocomplete="off" [value]="corr().hours" (input)="setCorr('hours', $any($event.target).value)"
                aria-describedby="tc-h-e" [attr.aria-invalid]="!!corrErrors()['hours']" />
              @if (corrErrors()['hours']) { <span class="ww-error" id="tc-h-e">{{ corrErrors()['hours'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="!!corrErrors()['date']"><label for="tc-d">{{ k.date }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input" id="tc-d" name="tc-d" type="date" [max]="today()" [value]="corr().date" (input)="setCorr('date', $any($event.target).value)"
                (change)="setCorr('date', $any($event.target).value)" aria-describedby="tc-d-e" [attr.aria-invalid]="!!corrErrors()['date']" />
              @if (corrErrors()['date']) { <span class="ww-error" id="tc-d-e">{{ corrErrors()['date'] }}</span> }</div>
            <div class="ww-field"><label for="tc-n">{{ k.note }} <span class="ww-req">{{ c.opt }}</span></label>
              <textarea class="ww-input ww-textarea" id="tc-n" name="tc-n" rows="2" maxlength="1000" [value]="corr().note" (input)="setCorr('note', $any($event.target).value)"></textarea></div>
            <div class="ww-field" [class.is-invalid]="!!corrErrors()['reason']"><label for="tc-r">{{ k.reason }} <span class="ww-req">{{ c.req }}</span></label>
              <textarea class="ww-input ww-textarea" id="tc-r" name="tc-r" rows="3" maxlength="500" [value]="corr().reason" (input)="setCorr('reason', $any($event.target).value)"
                aria-describedby="tc-r-e" [attr.aria-invalid]="!!corrErrors()['reason']"></textarea>
              @if (corrErrors()['reason']) { <span class="ww-error" id="tc-r-e">{{ corrErrors()['reason'] }}</span> }</div>
            <div class="ww-dialog-actions"><button type="button" class="ww-btn" (click)="closeCorrect()">{{ c.cancel }}</button>
              <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ k.save }}</button></div>
          </form>
        </ww-wo-dialog>
      }
    </section>
  `,
})
export class WoTime {
  readonly view = input.required<WorkOrderView>();
  readonly mode = input<'execute' | 'detail'>('execute');

  readonly t = w5.time;
  readonly a = w5.add;
  readonly f = w5.fix;
  readonly k = w5.correct;
  readonly c = tec.common;
  readonly addKey = WOM_TIME_ADD_FORM;
  readonly fixKey = WOM_TIME_ASK_FIX_FORM;
  readonly corrKey = WOM_TIME_CORRECT_FORM;
  /** R6b F107: Ask for a fix on a Closed order is a correction request (a value may be asked for); the detail reloads its list. */
  readonly crKey = WOM_CORRECTION_REQUEST_FORM;
  readonly cr = w6b.askFix;
  readonly asked = output<void>();
  readonly fixValue = signal('');
  readonly sealedFix = computed(() => askFixRoute(this.view().status) === 'correction_request');
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  private readonly cdr = inject(ChangeDetectorRef);

  readonly data = signal<TimeViewR5a | null>(null);
  readonly failed = signal(false);
  readonly busy = signal(false);
  readonly now = signal(new Date());
  readonly note = signal<{ text: string; error: boolean } | null>(null);
  private readonly startAttempt = new CreateAttempt();
  private readonly stopAttempt = new CreateAttempt();
  private readonly addAttempt = new CreateAttempt();
  private readonly fixAttempt = new CreateAttempt();
  private readonly corrAttempt = new CreateAttempt();

  readonly addOpen = signal(false);
  readonly add = signal({ person: '', date: '', hours: '', note: '', lateReason: '' });
  readonly addErrors = signal<Errors>({});
  readonly addFailure = signal<string | null>(null);
  /** MOB-25-AC1 (Run 3 R7b): the add whose answer never arrived (status 0): Retry sends exactly this body with the same operation id. */
  readonly addLost = signal<{ body: ReturnType<typeof timeBody>; person: string | null } | null>(null);
  readonly retryText = drf.retry;
  private readonly lateAsked = signal(false);

  readonly fixFor = signal<TimeEntryView | null>(null);
  readonly fixReason = signal('');
  readonly fixError = signal<string | null>(null);
  readonly fixFailure = signal<string | null>(null);

  readonly corrFor = signal<TimeEntryView | null>(null);
  readonly corr = signal({ hours: '', date: '', note: '', reason: '' });
  readonly corrErrors = signal<Errors>({});
  readonly corrFailure = signal<string | null>(null);

  private readonly me = computed(() => this.session.me()?.user ?? null);
  readonly entries = computed(() => sortedEntries(this.data()?.entries ?? []));
  readonly mine = computed(() => this.entries().find((e) => e.state === 'running' && e.userId === this.me()?.id) ?? null);
  readonly live = computed(() => this.view().status === 'in_progress');
  readonly sealed = computed(() => SEALED.includes(this.view().status));
  readonly zone = computed(() => this.view().siteTimeZone || 'UTC');
  readonly today = computed(() => localInZone(this.now().getTime(), this.zone()).slice(0, 10));
  readonly canOthers = computed(() => this.session.can('work_orders.edit'));
  readonly canAdd = computed(() => ADDABLE.includes(this.view().status) && (this.mode() === 'execute' || this.canOthers()));
  readonly people = computed(() => {
    const me = this.me();
    const out: { id: string; name: string }[] = me ? [{ id: me.id, name: fmt(this.a.me, { name: me.name }) }] : [];
    for (const x of this.view().assignees ?? []) if (x.userId && !out.some((o) => o.id === x.userId)) out.push({ id: x.userId, name: x.name });
    return out;
  });
  readonly lateShown = computed(() => {
    if (this.lateAsked() || this.add().lateReason) return true;
    const at = this.occurredAt(this.add().date);
    return !!at && lateNeeded(new Date(at), this.now(), this.data()?.lateMarginMinutes ?? 0);
  });
  readonly overAfter = computed(() => {
    const d = this.data();
    const h = decimalOf(this.add().hours);
    const est = d?.estimateHours ?? this.view().estimatedHours;
    if (est === null || est === undefined || Number.isNaN(h) || h <= 0) return null;
    const after = this.actual(d) + h;
    return after > est ? fmt(this.a.overEstimate, { after: after.toFixed(2), est: est.toFixed(1) }) : null;
  });

  /** The order and its version as one value: a reload of the same version does not read the section again. */
  private readonly loadKey = computed(() => `${this.view().id}|${this.view().rowVersion}`);

  constructor() {
    effect(() => {
      this.loadKey();
      untracked(() => void this.load());
    });
    const tick = setInterval(() => {
      if (this.mine()) this.now.set(new Date());
    }, 1000);
    inject(DestroyRef).onDestroy(() => clearInterval(tick));
  }

  async load(): Promise<void> {
    try {
      this.data.set(timeViewOf(await this.api.get<unknown>(`/work-orders/${this.view().id}/time`)));
      this.failed.set(false);
      this.now.set(new Date());
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (!this.data()) this.failed.set(true);
    }
  }

  // ------------------------------------------------------------------------------------------ read view

  hours = (h: number | null | undefined) => hoursText(h);
  elapsed = (r: TimeEntryView) => elapsedText(r.startedAt ?? r.occurredAt ?? new Date().toISOString(), this.now());
  runningText = (r: TimeEntryView) => fmt(this.t.running, { time: siteTime(r.startedAt ?? r.occurredAt, this.zone()) });
  dateOf = (e: TimeEntryView) => siteTime(e.occurredAt ?? e.startedAt ?? e.recordedAt, this.zone()).slice(0, 10);
  lateText = (e: TimeEntryView) => (e.lateReason ? fmt(this.t.late, { reason: e.lateReason }) : this.t.lateNoReason);
  fixPendingOf = (e: TimeEntryView) => fixPending(e);
  fixText = (e: TimeEntryView) => { const r = fixReasonOf(e); return r ? fmt(this.t.fixAsked, { reason: r }) : this.t.fixAskedNoReason; };
  showsRate = (e: TimeEntryView) => 'rateSnapshotUsd' in e || 'costUsd' in e || 'laborCostUsd' in e || 'rateMissing' in e;
  rowName = (pattern: string, e: TimeEntryView) => fmt(pattern, { name: e.userName ?? '', hours: hoursText(e.hours), date: this.dateOf(e) });
  entryLine = (e: TimeEntryView) => `${e.userName ?? ''} ${this.dateOf(e)} ${hoursText(e.hours)}`.trim();
  currentLine = (e: TimeEntryView) => fmt(this.k.current, { hours: hoursText(currentHours(e)), date: this.dateOf(e) });

  rateLine(e: TimeEntryView): string {
    const parts = [e.rateSnapshotUsd === null || e.rateSnapshotUsd === undefined ? rateText(null) : fmt(this.t.rate, { rate: rateText(e.rateSnapshotUsd) })];
    if ('costUsd' in e || 'laborCostUsd' in e) parts.push(fmt(this.t.cost, { cost: costText(e.laborCostUsd ?? e.costUsd) }));
    return parts.join('. ');
  }

  private actual(d: TimeViewR5a | null): number {
    if (d?.actualHours !== null && d?.actualHours !== undefined) return d.actualHours;
    return (d?.entries ?? []).filter((e) => e.state !== 'running').reduce((s, e) => s + (currentHours(e) ?? 0), 0);
  }

  summary(d: TimeViewR5a): string {
    const est = d.estimateHours ?? this.view().estimatedHours;
    const act = this.actual(d);
    if (est === null || est === undefined) return fmt(this.t.noEstimate, { a: act.toFixed(1) });
    return fmt(this.t.estimate, { e: est.toFixed(1), a: act.toFixed(1), v: varianceText(est, act) });
  }

  over(d: TimeViewR5a): boolean {
    const est = d.estimateHours ?? this.view().estimatedHours;
    return est !== null && est !== undefined && this.actual(d) > est;
  }

  correctedText(k: TimeCorrection): string {
    const nv = k.newValues ?? {};
    const parts: string[] = [];
    if (typeof nv['hours'] === 'number') parts.push(hoursText(nv['hours'] as number));
    if (typeof nv['occurredAt'] === 'string') parts.push(siteTime(nv['occurredAt'] as string, this.zone()).slice(0, 10));
    if (typeof nv['note'] === 'string') parts.push(nv['note'] as string);
    return fmt(w5.time.corrected, { hours: parts.join(', ') || this.c.dash, name: k.actorName ?? '', time: siteTime(k.createdAt, this.zone()), reason: k.reason });
  }

  canAskFix(e: TimeEntryView): boolean {
    if (e.userId !== this.me()?.id || e.state === 'running') return false;
    // F107: on a Closed order the own entry's Ask for a fix stays, as a correction request; cancelled and declined orders take none
    return this.sealedFix() || (!fixPending(e) && !this.sealed());
  }

  canCorrect(e: TimeEntryView): boolean {
    return e.state !== 'running' && this.session.can('work_orders.correct') && !this.sealed();
  }

  private say(text: string, error = false): void {
    this.note.set({ text, error });
  }

  private refusal(x: ApiError): string {
    if (isRetryableFailure(x)) return this.c.notSaved;
    if (problemCode(x) === 'use_addendum') return this.t.closed;
    if (problemCode(x) === 'timer_running') return this.t.timerElsewhere;
    if (x.status === 403) return this.c.denied;
    return problemDetail(x) || this.c.refused;
  }

  // ------------------------------------------------------------------------------------------ timer (TE1, TE2)

  async start(): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.note.set(null);
    try {
      await this.op.post(`/work-orders/${this.view().id}/time/start`, {}, this.startAttempt.current());
      this.startAttempt.reset();
      this.say(this.t.started);
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (!isRetryableFailure(x)) this.startAttempt.reset();
      this.say(this.refusal(x), true);
      if (problemCode(x) === 'timer_running') await this.load();
    } finally {
      this.busy.set(false);
    }
  }

  async stop(r: TimeEntryView): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.note.set(null);
    try {
      const done = await this.op.post<TimeEntryView>(`/work-orders/${this.view().id}/time/${r.id}/stop`, { endedAt: null, lateReason: null }, this.stopAttempt.current());
      this.stopAttempt.reset();
      this.say(fmt(this.t.stopped, { hours: hoursText(done?.hours ?? null) }));
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (!isRetryableFailure(x)) this.stopAttempt.reset();
      this.say(this.refusal(x), true);
    } finally {
      this.busy.set(false);
    }
  }

  // ------------------------------------------------------------------------------------------ Add time (TE3, scr-wom-time-add)

  /** The instant of a date: now for today, noon in the site's zone for an earlier day. */
  private occurredAt(date: string): string | null {
    if (!date) return null;
    if (date === this.today()) return this.now().toISOString();
    return siteInstant(`${date}T12:00`, this.zone());
  }

  zoneText = () => fmt(this.c.zone, { zone: this.zone() });

  openAdd(): void {
    this.now.set(new Date());
    this.add.set({ person: this.me()?.id ?? '', date: this.today(), hours: '', note: '', lateReason: '' });
    this.addErrors.set({});
    this.addFailure.set(null);
    this.addLost.set(null);
    this.lateAsked.set(false);
    this.addAttempt.reset();
    this.addOpen.set(true);
    this.cdr.detectChanges();
  }

  closeAdd(): void {
    this.dirty.clear(this.addKey);
    this.addOpen.set(false);
  }

  setAdd(field: 'person' | 'date' | 'hours' | 'note' | 'lateReason', value: string): void {
    this.add.set({ ...this.add(), [field]: value });
    this.addAttempt.reset();
    this.addLost.set(null); // changed entries are a new attempt (Save), not a Retry of the lost one
  }

  async saveAdd(): Promise<void> {
    if (this.busy()) return;
    this.now.set(new Date());
    const f = this.add();
    const e: Errors = {};
    const h = decimalOf(f.hours);
    if (Number.isNaN(h) || h < 0.1 || h > MAX_HOURS) e['hours'] = this.a.hoursRange;
    if (!f.date) e['date'] = this.a.dateRequired;
    else if (f.date > this.today()) e['date'] = this.a.dateFuture;
    if (this.lateShown() && !f.lateReason.trim() && f.date && f.date < this.today()) e['lateReason'] = this.a.lateRequired;
    this.addErrors.set(e);
    if (Object.keys(e).length) return;
    const occurredAt = this.occurredAt(f.date) ?? this.now().toISOString();
    const person = f.person && f.person !== this.me()?.id ? f.person : null;
    await this.postAdd(timeBody({ ...f, person }, occurredAt), person);
  }

  /** MOB-25-AC1: the lost add again, the same body and the same client operation id (the server stores one entry). */
  async retryAdd(): Promise<void> {
    const lost = this.addLost();
    if (lost && !this.busy()) await this.postAdd(lost.body, lost.person);
  }

  private async postAdd(body: ReturnType<typeof timeBody>, person: string | null): Promise<void> {
    this.busy.set(true);
    this.addFailure.set(null);
    this.addLost.set(null);
    try {
      await this.op.post(`/work-orders/${this.view().id}/time`, body, this.addAttempt.current());
      this.addAttempt.reset();
      const name = this.people().find((p) => p.id === (person ?? this.me()?.id))?.name ?? '';
      this.closeAdd();
      this.toast.show(fmt(this.a.added, { hours: hoursText(body.hours), name }));
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (!isRetryableFailure(x)) this.addAttempt.reset();
      if (x.status === 0) {
        this.addLost.set({ body, person }); // MOB-25-AC1: "Not saved, no connection" with Retry; the entries stay
        return;
      }
      const fe = x.fieldErrors();
      const mapped: Errors = {};
      for (const [k, v] of Object.entries(fe)) {
        const key = k.charAt(0).toLowerCase() + k.slice(1);
        const field = key === 'occurredAt' ? 'date' : key === 'userId' ? 'person' : key;
        mapped[field] = v;
      }
      if (mapped['lateReason']) this.lateAsked.set(true);
      this.addErrors.set(mapped);
      if (!Object.keys(mapped).length) this.addFailure.set(this.refusal(x));
    } finally {
      this.busy.set(false);
    }
  }

  // ------------------------------------------------------------------------------------------ Ask for a fix (TE4)

  openFix(e: TimeEntryView): void {
    this.fixReason.set('');
    this.fixValue.set('');
    this.fixError.set(null);
    this.fixFailure.set(null);
    this.fixAttempt.reset();
    this.fixFor.set(e);
    this.cdr.detectChanges();
  }

  closeFix(): void {
    this.dirty.clear(this.sealedFix() ? this.crKey : this.fixKey);
    this.fixValue.set('');
    this.fixFor.set(null);
  }

  async saveFix(e: TimeEntryView): Promise<void> {
    if (this.busy()) return;
    const reason = this.fixReason().trim();
    if (!reason) {
      this.fixError.set(this.c.reasonRequired);
      return;
    }
    this.fixError.set(null);
    this.busy.set(true);
    try {
      const closed = this.sealedFix();
      if (closed) {
        await this.op.post(`/work-orders/${this.view().id}/correction-requests`, correctionBody('time_entry', e.id, reason, this.fixValue()), this.fixAttempt.current());
      } else {
        await this.op.post(`/work-orders/${this.view().id}/time/${e.id}/ask-fix`, { reason }, this.fixAttempt.current());
      }
      this.fixAttempt.reset();
      this.closeFix();
      this.toast.show(closed ? this.cr.sent : this.f.sent);
      if (closed) this.asked.emit();
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (!isRetryableFailure(x)) this.fixAttempt.reset();
      const fe = x.fieldErrors();
      if (fe['reason']) this.fixError.set(fe['reason']);
      else this.fixFailure.set(this.refusal(x));
    } finally {
      this.busy.set(false);
    }
  }

  // ------------------------------------------------------------------------------------------ Correct time (TE5)

  openCorrect(e: TimeEntryView): void {
    const h = currentHours(e);
    this.corr.set({ hours: h === null ? '' : String(h), date: this.dateOf(e), note: e.note ?? '', reason: '' });
    this.corrErrors.set({});
    this.corrFailure.set(null);
    this.corrAttempt.reset();
    this.corrFor.set(e);
    this.cdr.detectChanges();
  }

  closeCorrect(): void {
    this.dirty.clear(this.corrKey);
    this.corrFor.set(null);
  }

  setCorr(field: 'hours' | 'date' | 'note' | 'reason', value: string): void {
    this.corr.set({ ...this.corr(), [field]: value });
    this.corrAttempt.reset();
  }

  async saveCorrect(e: TimeEntryView): Promise<void> {
    if (this.busy()) return;
    this.now.set(new Date());
    const f = this.corr();
    const errors: Errors = {};
    const h = decimalOf(f.hours);
    if (Number.isNaN(h) || h < 0.1 || h > MAX_HOURS) errors['hours'] = this.a.hoursRange;
    if (!f.date) errors['date'] = this.a.dateRequired;
    else if (f.date > this.today()) errors['date'] = this.a.dateFuture;
    if (!f.reason.trim()) errors['reason'] = this.c.reasonRequired;
    const newValues: Record<string, unknown> = {};
    if (!errors['hours'] && h !== currentHours(e)) newValues['hours'] = h;
    if (!errors['date'] && f.date !== this.dateOf(e)) newValues['occurredAt'] = siteInstant(`${f.date}T12:00`, this.zone());
    if (f.note.trim() !== (e.note ?? '').trim()) newValues['note'] = f.note.trim() || null;
    if (!Object.keys(errors).length && !Object.keys(newValues).length) errors['hours'] = this.k.noChange;
    this.corrErrors.set(errors);
    if (Object.keys(errors).length) return;
    this.busy.set(true);
    this.corrFailure.set(null);
    try {
      await this.op.post(`/work-orders/${this.view().id}/time/${e.id}/correct`, { newValues, reason: f.reason.trim() }, this.corrAttempt.current());
      this.corrAttempt.reset();
      this.closeCorrect();
      this.toast.show(this.k.saved);
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (!isRetryableFailure(x)) this.corrAttempt.reset();
      const fe = x.fieldErrors();
      const mapped: Errors = {};
      for (const [k, v] of Object.entries(fe)) {
        const key = k.replace(/^newValues\./i, '');
        const low = key.charAt(0).toLowerCase() + key.slice(1);
        mapped[low === 'occurredAt' ? 'date' : low] = v;
      }
      this.corrErrors.set(mapped);
      if (!Object.keys(mapped).length) this.corrFailure.set(this.refusal(x));
    } finally {
      this.busy.set(false);
    }
  }
}
