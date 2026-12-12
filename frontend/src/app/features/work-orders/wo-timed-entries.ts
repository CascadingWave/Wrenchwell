import { ChangeDetectionStrategy, Component, untracked, effect, inject, input, signal } from '@angular/core';
import { Api } from '../../core/api';
import { Session } from '../../core/session';
import { Saved } from '../../shell/feedback';
import { OperationIds, sentence } from '../identity/r4-models';
import { siteInstant, siteTime } from './models';

/** Run 9 R6 (PEN-47) words of the Timed entries panel (lazy: the work order detail chunk; the initial bundle has no room). */
const TE = {
  title: 'Timed entries', none: 'No timed entry plan is running on this work order.', intro: 'Entries due at fixed times (a fire watch, for example). Times are in {zone}.',
  slot: 'Slot {n}', due: 'Due', status: 'Status', entry: 'Entry', note: 'Note', record: 'Record', recordName: 'Record slot {n}', reason: 'Reason', occurred: 'Occurred at',
  addAddendum: 'Add addendum', cancel: 'Cancel', req: 'Required', opt: 'Optional', reasonRequired: 'Give a reason of at least 3 characters.',
  slotRequired: 'Choose the slot.', closedNote: 'This record is closed. A missing entry is added as an addendum with a reason.', saving: 'Saving...',
  recorded: 'Entry recorded.', addended: 'Addendum added.', started: 'Timed entry plan started.', failed: 'The entry was not saved. Try again.',
  loadFailed: 'The timed entries could not be loaded.', addendumMark: 'addendum', state: { running: 'Running', ended: 'Ended', ended_early: 'Ended early', completed: 'Completed' } as Record<string, string>,
  statuses: { open: 'Open', on_time: 'On time', late: 'Late', missed: 'Missed' } as Record<string, string>,
  start: 'Start timed entries', planKey: 'Plan', planKeyHint: 'A short key, for example fire_watch.', startedAt: 'First entry due from', interval: 'Interval (minutes)',
  count: 'Number of entries', grace: 'Grace (minutes)', startRequired: 'Give the plan key, the start time, the interval and the number of entries.',
};
const fill = (t: string, v: Record<string, string | number>) => t.replace(/\{(\w+)\}/g, (_, k) => String(v[k] ?? ''));

interface Slot { slotNo: number; dueAt: string; dueLocal: string; status: string }
interface Entry { id: string; slotNo: number | null; occurredAt: string; recordedAt: string; timeliness: string; isAddendum: boolean; addendumReason: string | null; note: string | null; recordedByName?: string | null }
interface Plan { id: string; planKey: string; state: string; slots: Slot[]; entries: Entry[] }
interface Entries { parentClosed?: boolean; plans: Plan[] }

/**
 * PEN-47 (T8): the timed entry plans of a work order (GET /records/work_order/{id}/timed-entries): each slot with its due time in the site zone
 * and its status. While the order is open an open slot offers Record (form timed-entry: Note; POST .../entries { slotNo, note }); once the
 * order is closed there is no Record, only "Add addendum" (form timed-addendum: Slot, Occurred at, Note, Reason of 3+ characters; POST
 * .../entries/addendum). With work_orders.edit on an open order without a running plan, "Start timed entries" posts a plan.
 */
@Component({
  selector: 'ww-wo-timed-entries',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section class="ww-card" id="wo-timed">
      <h2 id="wo-timed-h">{{ t.title }}</h2>
      <p class="ww-hint">{{ introText() }}</p>
      @if (failure()) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ failure() }}</p></div> }
      @if (isClosed()) { <p class="ww-hint">{{ t.closedNote }}</p> }
      @for (p of plans(); track p.id) {
        <h3>{{ p.planKey }} <span class="ww-chip ww-chip--neutral">{{ stateText(p.state) }}</span></h3>
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ p.planKey }}</caption>
          <thead><tr><th scope="col">{{ t.slot.replace(' {n}', '') }}</th><th scope="col">{{ t.due }}</th><th scope="col">{{ t.status }}</th><th scope="col">{{ t.entry }}</th></tr></thead>
          <tbody>@for (sl of p.slots; track sl.slotNo) {
            <tr><td>{{ slotText(sl.slotNo) }}</td><td><time [attr.datetime]="sl.dueAt">{{ sl.dueLocal }}</time></td><td>{{ statusText(sl.status) }}</td>
              <td>{{ entryText(p, sl.slotNo) }}
                @if (canRecord() && !isClosed() && p.state === 'running' && sl.status === 'open') {
                  <form class="ww-form" data-ww-form="timed-entry" [attr.aria-label]="recordName(sl.slotNo)" (submit)="$event.preventDefault(); record(p, sl.slotNo)" novalidate>
                    <div class="ww-field"><label [for]="'te-n-' + p.id + '-' + sl.slotNo">{{ t.note }} <span class="ww-req">{{ t.opt }}</span></label>
                      <input class="ww-input" [id]="'te-n-' + p.id + '-' + sl.slotNo" name="te-note" maxlength="1000" [value]="notes()[key(p, sl.slotNo)] ?? ''"
                        (input)="setNote(p, sl.slotNo, $any($event.target).value)" /></div>
                    <button type="submit" class="ww-btn ww-btn-sm" [disabled]="busy()">{{ t.record }}</button>
                  </form>
                }</td></tr>
          }</tbody></table></div>
        @if (addenda(p).length) {
          <ul>@for (e of addenda(p); track e.id) { <li>{{ addendumText(e) }}</li> }</ul>
        }
        @if (isClosed() && canRecord()) {
          @if (addendumFor() === p.id) {
            <form class="ww-form" data-ww-form="timed-addendum" [attr.aria-label]="t.addAddendum" (submit)="$event.preventDefault(); addendum(p)" novalidate>
              <div class="ww-grid2">
                <div class="ww-field" [class.is-invalid]="!!errors()['slot']"><label for="ta-slot">{{ t.slot.replace(' {n}', '') }} <span class="ww-req">{{ t.req }}</span></label>
                  <select class="ww-select" id="ta-slot" name="ta-slot" (change)="aSlot.set($any($event.target).value)" aria-describedby="ta-slot-e">
                    @for (sl of p.slots; track sl.slotNo) { <option [value]="'' + sl.slotNo" [selected]="aSlot() === '' + sl.slotNo">{{ slotText(sl.slotNo) }} ({{ sl.dueLocal }}, {{ statusText(sl.status) }})</option> }
                  </select>
                  @if (errors()['slot']) { <span class="ww-error" id="ta-slot-e">{{ errors()['slot'] }}</span> }</div>
                <div class="ww-field"><label for="ta-at">{{ t.occurred }} <span class="ww-req">{{ t.opt }}</span></label>
                  <input class="ww-input" id="ta-at" name="ta-at" type="datetime-local" [value]="aAt()" (input)="aAt.set($any($event.target).value)" (change)="aAt.set($any($event.target).value)" /></div>
              </div>
              <div class="ww-field"><label for="ta-note">{{ t.note }} <span class="ww-req">{{ t.opt }}</span></label>
                <textarea class="ww-textarea" id="ta-note" name="ta-note" maxlength="1000" [value]="aNote()" (input)="aNote.set($any($event.target).value)"></textarea></div>
              <div class="ww-field" [class.is-invalid]="!!errors()['reason']"><label for="ta-reason">{{ t.reason }} <span class="ww-req">{{ t.req }}</span></label>
                <textarea class="ww-textarea" id="ta-reason" name="ta-reason" maxlength="1000" [value]="aReason()" (input)="aReason.set($any($event.target).value)"
                  [attr.aria-invalid]="!!errors()['reason']" aria-describedby="ta-reason-e"></textarea>
                @if (errors()['reason']) { <span class="ww-error" id="ta-reason-e">{{ errors()['reason'] }}</span> }</div>
              @if (formFailure()) { <p class="ww-error" role="alert">{{ formFailure() }}</p> }
              <div class="ww-formfoot"><button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ t.addAddendum }}</button>
                <button type="button" class="ww-btn" (click)="addendumFor.set(null)">{{ t.cancel }}</button></div>
            </form>
          } @else {
            <div class="ww-actions"><button type="button" class="ww-btn" (click)="openAddendum(p)">{{ t.addAddendum }}</button></div>
          }
        }
      } @empty {
        @if (loaded()) { <p class="ww-muted">{{ t.none }}</p> }
      }
      @if (canStart()) {
        @if (starting()) {
          <form class="ww-form" data-ww-form="timed-plan" [attr.aria-label]="t.start" (submit)="$event.preventDefault(); start()" novalidate>
            <div class="ww-grid2">
              <div class="ww-field"><label for="tp-key">{{ t.planKey }} <span class="ww-req">{{ t.req }}</span></label>
                <input class="ww-input" id="tp-key" name="tp-key" maxlength="80" [value]="pKey()" (input)="pKey.set($any($event.target).value)" aria-describedby="tp-key-h" />
                <span class="ww-hint" id="tp-key-h">{{ t.planKeyHint }}</span></div>
              <div class="ww-field"><label for="tp-at">{{ t.startedAt }} <span class="ww-req">{{ t.req }}</span></label>
                <input class="ww-input" id="tp-at" name="tp-at" type="datetime-local" [value]="pAt()" (input)="pAt.set($any($event.target).value)" (change)="pAt.set($any($event.target).value)" /></div>
              <div class="ww-field"><label for="tp-int">{{ t.interval }} <span class="ww-req">{{ t.req }}</span></label>
                <input class="ww-input" id="tp-int" name="tp-int" inputmode="numeric" [value]="pInterval()" (input)="pInterval.set($any($event.target).value)" /></div>
              <div class="ww-field"><label for="tp-count">{{ t.count }} <span class="ww-req">{{ t.req }}</span></label>
                <input class="ww-input" id="tp-count" name="tp-count" inputmode="numeric" [value]="pCount()" (input)="pCount.set($any($event.target).value)" /></div>
              <div class="ww-field"><label for="tp-grace">{{ t.grace }} <span class="ww-req">{{ t.opt }}</span></label>
                <input class="ww-input" id="tp-grace" name="tp-grace" inputmode="numeric" [value]="pGrace()" (input)="pGrace.set($any($event.target).value)" /></div>
            </div>
            @if (formFailure()) { <p class="ww-error" role="alert">{{ formFailure() }}</p> }
            <div class="ww-formfoot"><button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ t.start }}</button>
              <button type="button" class="ww-btn" (click)="starting.set(false)">{{ t.cancel }}</button></div>
          </form>
        } @else {
          <div class="ww-actions"><button type="button" class="ww-btn" (click)="openStart()">{{ t.start }}</button></div>
        }
      }
    </section>
  `,
})
export class WoTimedEntries {
  readonly workOrderId = input.required<string>();
  readonly status = input<string>('');
  readonly zone = input<string>('UTC');

  readonly t = TE;
  private readonly api = inject(Api);
  private readonly saved = inject(Saved);
  private readonly session = inject(Session);
  private readonly ops = new OperationIds();
  readonly plans = signal<Plan[]>([]);
  readonly parentClosed = signal(false);
  readonly loaded = signal(false);
  readonly failure = signal<string | null>(null);
  readonly formFailure = signal<string | null>(null);
  readonly busy = signal(false);
  readonly errors = signal<Record<string, string>>({});
  readonly notes = signal<Record<string, string>>({});
  readonly addendumFor = signal<string | null>(null);
  readonly aSlot = signal('');
  readonly aAt = signal('');
  readonly aNote = signal('');
  readonly aReason = signal('');
  readonly starting = signal(false);
  readonly pKey = signal('');
  readonly pAt = signal('');
  readonly pInterval = signal('');
  readonly pCount = signal('');
  readonly pGrace = signal('');

  /** The edit right of the parent (K716: the server checks it again). */
  readonly canRecord = () => this.session.can('work_orders.execute') || this.session.can('work_orders.edit');
  readonly isClosed = () => this.parentClosed() || this.status() === 'closed';
  readonly canStart = () =>
    this.loaded() && this.session.can('work_orders.edit') && !this.isClosed() && !['cancelled', 'declined'].includes(this.status()) && !this.plans().some((p) => p.state === 'running');

  introText = () => fill(TE.intro, { zone: this.zone() });
  slotText = (n: number) => fill(TE.slot, { n });
  recordName = (n: number) => fill(TE.recordName, { n });
  statusText = (s: string) => TE.statuses[s] ?? s;
  stateText = (s: string) => TE.state[s] ?? s.replace(/_/g, ' ');
  key = (p: Plan, n: number) => `${p.id}:${n}`;
  addenda = (p: Plan) => (p.entries ?? []).filter((e) => e.isAddendum);
  entryText = (p: Plan, n: number) => {
    const e = (p.entries ?? []).find((x) => !x.isAddendum && x.slotNo === n);
    return e ? `${siteTime(e.occurredAt, this.zone())}${e.note ? `, ${e.note}` : ''}` : '';
  };
  addendumText = (e: Entry) =>
    `${e.slotNo ? `${this.slotText(e.slotNo)}: ` : ''}${siteTime(e.occurredAt, this.zone())} (${TE.addendumMark}${e.addendumReason ? `: ${e.addendumReason}` : ''})${e.note ? ` ${e.note}` : ''}`;

  constructor() {
    effect(() => {
      const id = this.workOrderId();
      untracked(() => { if (id) void this.load(id); });
    });
  }

  async load(id = this.workOrderId()): Promise<void> {
    try {
      const r = await this.api.get<Entries>(`/records/work_order/${id}/timed-entries`);
      this.plans.set(r?.plans ?? []);
      this.parentClosed.set(!!r?.parentClosed);
      this.failure.set(null);
    } catch (x) {
      this.failure.set(sentence(x, TE.loadFailed));
    } finally {
      this.loaded.set(true);
    }
  }

  setNote(p: Plan, n: number, v: string): void {
    this.notes.update((m) => ({ ...m, [this.key(p, n)]: v }));
  }

  async record(p: Plan, slotNo: number): Promise<void> {
    if (this.busy()) return;
    const note = (this.notes()[this.key(p, slotNo)] ?? '').trim() || null;
    await this.write(`entry-${p.id}-${slotNo}`, `/records/work_order/${this.workOrderId()}/timed-plans/${p.id}/entries`, { slotNo, occurredAt: null, note }, TE.recorded, () =>
      this.notes.update((m) => ({ ...m, [this.key(p, slotNo)]: '' })));
  }

  openAddendum(p: Plan): void {
    const first = p.slots.find((s) => s.status === 'missed' || s.status === 'open') ?? p.slots[0];
    this.aSlot.set(first ? String(first.slotNo) : '');
    this.aAt.set('');
    this.aNote.set('');
    this.aReason.set('');
    this.errors.set({});
    this.formFailure.set(null);
    this.addendumFor.set(p.id);
  }

  async addendum(p: Plan): Promise<void> {
    if (this.busy()) return;
    const e: Record<string, string> = {};
    if (this.aReason().trim().length < 3) e['reason'] = TE.reasonRequired;
    if (!this.aSlot()) e['slot'] = TE.slotRequired;
    this.errors.set(e);
    if (Object.keys(e).length) return;
    const body = { slotNo: Number(this.aSlot()), occurredAt: siteInstant(this.aAt(), this.zone()), note: this.aNote().trim() || null, reason: this.aReason().trim() };
    await this.write(`addendum-${p.id}`, `/records/work_order/${this.workOrderId()}/timed-plans/${p.id}/entries/addendum`, body, TE.addended, () => this.addendumFor.set(null));
  }

  openStart(): void {
    this.pKey.set('');
    this.pAt.set('');
    this.pInterval.set('');
    this.pCount.set('');
    this.pGrace.set('');
    this.formFailure.set(null);
    this.starting.set(true);
  }

  async start(): Promise<void> {
    if (this.busy()) return;
    const at = siteInstant(this.pAt(), this.zone());
    const interval = Number(this.pInterval());
    const count = Number(this.pCount());
    if (!this.pKey().trim() || !at || !(interval > 0) || !(count > 0)) {
      this.formFailure.set(TE.startRequired);
      return;
    }
    const grace = this.pGrace().trim() ? Number(this.pGrace()) : null;
    const body = { planKey: this.pKey().trim(), startedAt: at, intervalMinutes: interval, slotCount: count, graceMinutes: grace, remindUserId: null };
    await this.write('plan', `/records/work_order/${this.workOrderId()}/timed-plans`, body, TE.started, () => this.starting.set(false));
  }

  private async write(op: string, path: string, body: unknown, done: string, after: () => void): Promise<void> {
    this.busy.set(true);
    this.failure.set(null);
    this.formFailure.set(null);
    try {
      await this.ops.run(op, (h) => this.api.post(path, body, h));
      after();
      this.saved.saved(done);
      await this.load();
    } catch (x) {
      const msg = sentence(x, TE.failed);
      if (this.addendumFor() || this.starting()) this.formFailure.set(msg);
      else this.failure.set(msg);
    } finally {
      this.busy.set(false);
    }
  }
}
