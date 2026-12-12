import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { rvw } from '../../core/strings/reviews';
import { DirtyTracker } from '../../shell/dirty';
import { StatusBadge } from '../../shell/table/status-badge';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { WoDialog } from '../work-orders/dialog';
import { RVW_CANCEL_FORM, RVW_COMPLETE_FORM, RVW_EXTEND_FORM } from './form-keys';
import { ReviewTask, problemText, recordText, roleOf, stateTone, stateWord, subjectWord, zoneOf } from './models';

type Dlg = 'extend' | 'complete' | 'cancel';
const KEYS: Record<Dlg, string> = { extend: RVW_EXTEND_FORM, complete: RVW_COMPLETE_FORM, cancel: RVW_CANCEL_FORM };

/** The full due clock of a task (GET /clocks/instances/{id}, clocks.view): its explanation and extension history. */
interface TaskClock {
  dueLocalDate?: string;
  dueLocal?: string | null;
  status?: string;
  explanation?: string[];
  extensions?: { id: string; status: string; newDueLocalDate: string; reason: string }[];
}

/**
 * scr-rvw-task-detail (/reviews/:id; PEN-10-AC3, AC7, AC8; reviews.view): the task (review, record, role, state, who claimed it) and its
 * clock card (the due date with the site zone, the clock state and, when the person may read clocks, how the due date was counted and the
 * extension requests). Claim and Complete (an outcome; reviews.approve), Extend (a new due date and a reason; reviews.approve; another person
 * decides) and Cancel task (a reason; reviews.administer). A refusal of the server is shown in the dialog; nothing is counted in the browser.
 */
@Component({
  selector: 'ww-rvw-detail',
  imports: [RouterLink, StatusBadge, StateBanner, WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li><a routerLink="/reviews">{{ list }}</a></li>
      <li aria-current="page">{{ task() ? record(task()!) : s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1></div></div>
    @if (loadError(); as e) {
      @if (e.kind === 'not-found') { <div class="ww-empty"><h2>{{ s.notFound }}</h2></div> }
      @else { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    } @else if (task(); as t) {
      @if (notice(); as n) { <p class="ww-error" role="alert">{{ n }}</p> }
      <section class="ww-card" aria-labelledby="rvw-h">
        <h2 id="rvw-h">{{ record(t) }}</h2>
        <dl class="ww-kv">
          <dt>{{ s.template }}</dt><dd>{{ t.templateName ?? t.templateCode ?? c.dash }}</dd>
          <dt>{{ s.subject }}</dt><dd>{{ subject(t.subjectKind) }}</dd>
          @if (t.batchItems?.length) { <dt>{{ s.items }}</dt><dd>{{ t.batchItems!.join(', ') }}</dd> }
          <dt>{{ s.role }}</dt><dd>{{ role(t) }}</dd>
          <dt>{{ s.state }}</dt><dd><ww-status-badge [label]="word(t)" [tone]="tone(t)" /></dd>
          <dt>{{ s.claimedBy }}</dt><dd>{{ claimer(t) }}</dd>
          @if (t.outcome) { <dt>{{ s.outcome }}</dt><dd>{{ t.outcome }}</dd> }
          @if (t.cancelReason) { <dt>{{ s.cancelReason }}</dt><dd>{{ t.cancelReason }}</dd> }
        </dl>
        <div class="ww-actions">
          @for (v of verbs(); track v.verb) {
            <button type="button" class="ww-btn" [class.ww-btn--primary]="v.verb === 'complete'" [disabled]="!!v.why || busy()"
              [attr.aria-describedby]="v.why ? 'rvw-why-' + v.verb : null" (click)="act(v.verb)">{{ v.label }}</button>
          }
        </div>
        @for (v of verbs(); track v.verb) { @if (v.why) { <span class="ww-btn-why" [id]="'rvw-why-' + v.verb">{{ v.label }}: {{ v.why }}</span> } }
      </section>
      <section class="ww-card" aria-labelledby="rvw-clock-h">
        <h2 id="rvw-clock-h">{{ s.clock }}</h2>
        <dl class="ww-kv">
          <dt>{{ s.due }}</dt><dd>{{ dueText(t) }}@if (t.late) { <span class="ww-chip ww-chip--danger">{{ s.late }}</span> }</dd>
          @if (clockStatus(t); as st) { <dt>{{ s.clockState }}</dt><dd>{{ clockWord(st) }}</dd> }
        </dl>
        @if (explanation(t).length) {
          <h3>{{ s.explanation }}</h3>
          <ul>@for (line of explanation(t); track $index) { <li>{{ line }}</li> }</ul>
        }
        @if (extensions(t).length) {
          <h3>{{ s.extensions }}</h3>
          <ul>@for (x of extensions(t); track x.id) { <li>{{ extLine(x, t) }}</li> }</ul>
        }
      </section>

      @if (dialog(); as g) {
        @let e = errors();
        @switch (g) {
          @case ('extend') {
            <ww-wo-dialog [heading]="s.extendTitle" [intro]="extendIntro(t)" (dismissed)="close()">
              <form class="ww-form" [attr.data-ww-form]="k.RVW_EXTEND_FORM" (submit)="$event.preventDefault(); save()" novalidate>
                <div class="ww-field" [class.is-invalid]="e['newDueLocalDate']"><label for="rvw-due">{{ s.newDue }} <span class="ww-req">{{ c.req }}</span></label>
                  <input class="ww-input" id="rvw-due" type="date" [value]="due()" (input)="due.set($any($event.target).value)"
                    [attr.aria-invalid]="e['newDueLocalDate'] ? 'true' : null" aria-describedby="rvw-due-e" />
                  @if (e['newDueLocalDate']) { <span class="ww-error" id="rvw-due-e">{{ e['newDueLocalDate'] }}</span> }</div>
                <div class="ww-field" [class.is-invalid]="e['reason']"><label for="rvw-reason">{{ c.reason }} <span class="ww-req">{{ c.req }}</span></label>
                  <textarea class="ww-textarea" id="rvw-reason" rows="3" maxlength="500" [value]="reason()" (input)="reason.set($any($event.target).value)"
                    [attr.aria-invalid]="e['reason'] ? 'true' : null" aria-describedby="rvw-reason-e"></textarea>
                  @if (e['reason']) { <span class="ww-error" id="rvw-reason-e">{{ e['reason'] }}</span> }</div>
                @if (failure(); as f) { <p class="ww-error" role="alert">{{ f }}</p> }
                <div class="ww-formfoot"><button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ s.sendExtension }}</button>
                  <button class="ww-btn" type="button" (click)="close()">{{ c.cancel }}</button></div>
              </form>
            </ww-wo-dialog>
          }
          @case ('complete') {
            <ww-wo-dialog [heading]="s.completeTitle" [intro]="s.completeIntro" (dismissed)="close()">
              <form class="ww-form" [attr.data-ww-form]="k.RVW_COMPLETE_FORM" (submit)="$event.preventDefault(); save()" novalidate>
                <div class="ww-field" [class.is-invalid]="e['outcome']"><label for="rvw-outcome">{{ s.outcome }} <span class="ww-req">{{ c.req }}</span></label>
                  <input class="ww-input" id="rvw-outcome" type="text" maxlength="200" [value]="outcome()" (input)="outcome.set($any($event.target).value)"
                    [attr.aria-invalid]="e['outcome'] ? 'true' : null" aria-describedby="rvw-outcome-h rvw-outcome-e" />
                  <span class="ww-hint" id="rvw-outcome-h">{{ s.outcomeHint }}</span>
                  @if (e['outcome']) { <span class="ww-error" id="rvw-outcome-e">{{ e['outcome'] }}</span> }</div>
                @if (failure(); as f) { <p class="ww-error" role="alert">{{ f }}</p> }
                <div class="ww-formfoot"><button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ s.completeTask }}</button>
                  <button class="ww-btn" type="button" (click)="close()">{{ c.back }}</button></div>
              </form>
            </ww-wo-dialog>
          }
          @case ('cancel') {
            <ww-wo-dialog [heading]="s.cancelTitle" [intro]="s.cancelIntro" (dismissed)="close()">
              <form class="ww-form" [attr.data-ww-form]="k.RVW_CANCEL_FORM" (submit)="$event.preventDefault(); save()" novalidate>
                <div class="ww-field" [class.is-invalid]="e['reason']"><label for="rvw-creason">{{ c.reason }} <span class="ww-req">{{ c.req }}</span></label>
                  <textarea class="ww-textarea" id="rvw-creason" rows="3" maxlength="500" [value]="reason()" (input)="reason.set($any($event.target).value)"
                    [attr.aria-invalid]="e['reason'] ? 'true' : null" aria-describedby="rvw-creason-e"></textarea>
                  @if (e['reason']) { <span class="ww-error" id="rvw-creason-e">{{ e['reason'] }}</span> }</div>
                @if (failure(); as f) { <p class="ww-error" role="alert">{{ f }}</p> }
                <div class="ww-formfoot"><button class="ww-btn ww-btn--danger" type="submit" [disabled]="busy()">{{ s.cancelTask }}</button>
                  <button class="ww-btn" type="button" (click)="close()">{{ s.keep }}</button></div>
              </form>
            </ww-wo-dialog>
          }
        }
      }
    } @else {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ c.loading }}</div></div>
    }
  `,
})
export class RvwDetail implements OnInit {
  readonly s = rvw.detail;
  readonly c = rvw.common;
  readonly list = rvw.list.title;
  readonly k = { RVW_EXTEND_FORM, RVW_COMPLETE_FORM, RVW_CANCEL_FORM };
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly title = inject(Title);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  private readonly session = inject(Session);
  readonly canApprove = this.session.can('reviews.approve');
  readonly canAdminister = this.session.can('reviews.administer');
  private readonly canClocks = this.session.can('clocks.view');
  private readonly me = this.session.me()?.user.id ?? '';

  readonly task = signal<ReviewTask | null>(null);
  readonly clock = signal<TaskClock | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly notice = signal<string | null>(null);
  readonly dialog = signal<Dlg | null>(null);
  readonly errors = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  readonly due = signal('');
  readonly reason = signal('');
  readonly outcome = signal('');

  record = recordText;
  role = roleOf;
  word = stateWord;
  tone = stateTone;
  subject = subjectWord;
  clockWord = (st: string) => this.s.clockStates[st] ?? st;
  zone = (t: ReviewTask) => zoneOf(t, this.session.me()?.sites ?? [], this.session.me()?.organization.defaultTimeZone ?? 'UTC');
  dueText = (t: ReviewTask) => {
    const local = this.clock()?.dueLocal;
    if (local) return local;
    const d = t.dueLocalDate ?? t.clock?.dueLocalDate;
    return d ? `${d} ${this.zone(t)}` : this.c.dash;
  };
  clockStatus = (t: ReviewTask) => this.clock()?.status ?? t.clock?.status ?? t.clockStatus ?? null;
  explanation = (t: ReviewTask) => this.clock()?.explanation ?? t.clock?.explanation ?? [];
  extensions = (t: ReviewTask) => this.clock()?.extensions ?? t.extensions ?? [];
  extLine = (x: { status: string; newDueLocalDate: string; reason: string }, t: ReviewTask) =>
    fmt(this.s.extensionLine, { status: this.s.extStatuses[x.status] ?? x.status, date: x.newDueLocalDate, zone: this.zone(t), reason: x.reason });
  extendIntro = (t: ReviewTask) => fmt(this.s.extendIntro, { zone: this.zone(t) });
  claimer = (t: ReviewTask) => (!t.claimedBy ? rvw.list.notClaimed : t.claimedByName ?? (t.claimedBy === this.me ? this.s.you : this.s.someone));

  /** The verbs with the reason each is not offered: permission first, then the task's state (the server checks both again). */
  readonly verbs = computed(() => {
    const t = this.task();
    if (!t) return [];
    const open = t.state === 'open';
    const other = !!t.claimedBy && t.claimedBy !== this.me;
    const state = !open ? this.s.notOpen : '';
    const out: { verb: 'claim' | Dlg; label: string; why: string }[] = [];
    if (open && !t.claimedBy) out.push({ verb: 'claim', label: this.s.claim, why: !this.canApprove ? this.s.needApprove : '' });
    out.push(
      { verb: 'extend', label: this.s.extend, why: !this.canApprove ? this.s.needApprove : state },
      { verb: 'complete', label: this.s.complete, why: !this.canApprove ? this.s.needApprove : state || (other ? this.s.claimedByOther : '') },
      { verb: 'cancel', label: this.s.cancel, why: !this.canAdminister ? this.s.needAdminister : state },
    );
    return out;
  });

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    void this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    try {
      const t = await this.api.get<ReviewTask>(`/reviews/tasks/${this.route.snapshot.paramMap.get('id')}`);
      this.task.set(t);
      void this.loadClock(t);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.loadError.set(x);
    }
  }

  /** The clock's explanation and extensions, when the person may read clocks; the card shows the task's own due date otherwise. */
  private async loadClock(t: ReviewTask): Promise<void> {
    if (!this.canClocks || !t.clockId || t.clock) return;
    try {
      this.clock.set(await this.api.get<TaskClock>(`/clocks/instances/${t.clockId}`));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.clock.set(null);
    }
  }

  act(verb: 'claim' | Dlg): void {
    if (verb === 'claim') {
      void this.claim();
      return;
    }
    this.errors.set({});
    this.failure.set(null);
    this.due.set('');
    this.reason.set('');
    this.outcome.set('');
    this.dialog.set(verb);
  }

  close(): void {
    const g = this.dialog();
    if (g) this.dirty.clear(KEYS[g]);
    this.dialog.set(null);
  }

  private async claim(): Promise<void> {
    const t = this.task();
    if (!t || this.busy()) return;
    this.notice.set(null);
    this.busy.set(true);
    try {
      this.task.set(await this.api.post<ReviewTask>(`/reviews/tasks/${t.id}/claim`, {}));
      this.toast.show(this.s.done['claim']);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.notice.set(`${this.s.failed}. ${problemText(x)}`.trim());
    } finally {
      this.busy.set(false);
    }
  }

  /** The dialog's write: each required field is checked before anything is sent; field errors of the server show at their field. */
  async save(): Promise<void> {
    const t = this.task();
    const g = this.dialog();
    if (!t || !g || this.busy()) return;
    const reason = this.reason().trim();
    const e: Record<string, string> = {};
    let url = '';
    let body: object = {};
    if (g === 'extend') {
      if (!this.due()) e['newDueLocalDate'] = this.s.dueRequired;
      if (!reason) e['reason'] = this.s.reasonRequired;
      url = `/reviews/tasks/${t.id}/extensions`;
      body = { newDueLocalDate: this.due(), reason };
    } else if (g === 'complete') {
      if (!this.outcome().trim()) e['outcome'] = this.s.outcomeRequired;
      url = `/reviews/tasks/${t.id}/complete`;
      body = { outcome: this.outcome().trim() };
    } else {
      if (!reason) e['reason'] = this.s.reasonRequired;
      url = `/reviews/tasks/${t.id}/cancel`;
      body = { reason };
    }
    this.errors.set(e);
    this.failure.set(null);
    if (Object.keys(e).length) return;
    this.busy.set(true);
    try {
      await this.api.post(url, body);
      this.close();
      this.toast.show(this.s.done[g]);
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const fe: Record<string, string> = {};
      for (const [k, v] of Object.entries(x.fieldErrors())) fe[k.charAt(0).toLowerCase() + k.slice(1)] = v;
      const known = Object.keys(fe).filter((k) => ['newDueLocalDate', 'reason', 'outcome'].includes(k));
      if (known.length) this.errors.set(Object.fromEntries(known.map((k) => [k, fe[k]])));
      else this.failure.set(`${this.s.failed}. ${problemText(x)}`.trim());
    } finally {
      this.busy.set(false);
    }
  }
}
