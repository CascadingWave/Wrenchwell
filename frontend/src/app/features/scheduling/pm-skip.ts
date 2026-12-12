import { ChangeDetectionStrategy, Component, computed, inject, input, output, signal } from '@angular/core';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { DirtyTracker } from '../../shell/dirty';
import { WoDialog } from '../work-orders/dialog';
import { PM_SKIP_FORM, PM_SKIP_GROUP_FORM, PM_SKIP_REJECT_FORM } from './form-keys';
import { PmCycleFact, PmInstanceView, PmScheduleView, problemErrors, refusalOf } from './pm-models';
import { pm } from './strings';

export type PmSkipMode = 'skip' | 'reject';

/** What the dialog did: the PM after the change and the sentence for the toast. */
export interface PmSkipResult { view: PmScheduleView; message: string }

/**
 * The pm-skip dialog of scr-pm-detail (PMS-12 AC4, AC5; spec 7.5): "Skip this cycle" with a reason from the "PM skip reason" list
 * (required) and optional details. A non-regulated PM's cycle is skipped at once (scheduling.edit); a regulated PM's skip is a request
 * (scheduling.suspend) a different person with scheduling.approve approves, and the dialog says so. Mode "reject" (pm-skip-reject) asks
 * the reason a skip request is rejected (required by the server) and posts the decision.
 */
@Component({
  selector: 'ww-pm-skip-dialog',
  imports: [WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <ww-wo-dialog [heading]="heading()" [intro]="intro()" (dismissed)="close()">
      @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
        <div><h2>{{ s.failed }}</h2><p>{{ f }}</p></div></div> }
      @if (mode() === 'skip') {
        <form class="ww-form" [attr.data-ww-form]="skipKey" [attr.aria-label]="s.label" (submit)="$event.preventDefault(); skip()" novalidate>
          <div class="ww-field" [class.is-invalid]="!!errors()['reason']"><label for="pk-why">{{ s.reason }} <span class="ww-req">{{ c.req }}</span></label>
            <select class="ww-select" id="pk-why" (change)="choice.set($any($event.target).value)" [attr.aria-invalid]="errors()['reason'] ? 'true' : null" aria-describedby="pk-why-e">
              <option value="" [selected]="!choice()">{{ s.chooseReason }}</option>
              @for (r of s.reasons; track r) { <option [value]="r" [selected]="r === choice()">{{ r }}</option> }
            </select>
            @if (errors()['reason']) { <span class="ww-error" id="pk-why-e">{{ errors()['reason'] }}</span> }</div>
          <div class="ww-field"><label for="pk-more">{{ s.details }} <span class="ww-req">{{ c.opt }}</span></label>
            <textarea class="ww-textarea" id="pk-more" rows="2" maxlength="800" [value]="details()" (input)="details.set($any($event.target).value)"></textarea></div>
          <div class="ww-formfoot">
            <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ pmView().regulated ? s.submitRegulated : s.submit }}</button>
            <button class="ww-btn" type="button" (click)="close()">{{ c.cancel }}</button>
          </div>
        </form>
      } @else {
        <form class="ww-form" [attr.data-ww-form]="rejectKey" [attr.aria-label]="s.rejectLabel" (submit)="$event.preventDefault(); reject()" novalidate>
          <div class="ww-field" [class.is-invalid]="!!errors()['reason']"><label for="pk-rej">{{ s.rejectReason }} <span class="ww-req">{{ c.req }}</span></label>
            <textarea class="ww-textarea" id="pk-rej" rows="3" maxlength="1000" [value]="details()" (input)="details.set($any($event.target).value)"
              [attr.aria-invalid]="errors()['reason'] ? 'true' : null" aria-describedby="pk-rej-e"></textarea>
            @if (errors()['reason']) { <span class="ww-error" id="pk-rej-e">{{ errors()['reason'] }}</span> }</div>
          <div class="ww-formfoot">
            <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ s.rejectSubmit }}</button>
            <button class="ww-btn" type="button" (click)="close()">{{ c.cancel }}</button>
          </div>
        </form>
      }
    </ww-wo-dialog>
  `,
})
export class PmSkipDialog {
  readonly s = pm.skip;
  readonly c = pm.common;
  readonly skipKey = PM_SKIP_FORM;
  readonly rejectKey = PM_SKIP_REJECT_FORM;
  readonly pmView = input.required<PmScheduleView>();
  readonly instance = input.required<PmInstanceView>();
  readonly mode = input<PmSkipMode>('skip');
  readonly done = output<PmSkipResult>();
  readonly closed = output<void>();
  private readonly api = inject(Api);
  private readonly dirty = inject(DirtyTracker);

  readonly choice = signal('');
  readonly details = signal('');
  readonly errors = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  private readonly asset = computed(() => this.instance().assetLabel ?? this.pmView().number);
  readonly heading = computed(() => fmt(this.mode() === 'skip' ? this.s.title : this.s.rejectTitle, { asset: this.asset() }));
  readonly intro = computed(() => {
    if (this.mode() !== 'skip') return '';
    const i = this.instance();
    const date = `${i.effectiveDueLocalDate ?? i.nextDueLocalDate ?? ''} ${i.siteTzId}`.trim();
    return fmt(this.pmView().regulated ? this.s.regulatedIntro : this.s.intro, { date });
  });

  private key(): string {
    return this.mode() === 'skip' ? PM_SKIP_FORM : PM_SKIP_REJECT_FORM;
  }

  async skip(): Promise<void> {
    if (this.busy()) return;
    const pick = this.choice().trim();
    if (!pick) {
      this.errors.set({ reason: this.s.reasonRequired });
      setTimeout(() => document.getElementById('pk-why')?.focus());
      return;
    }
    const more = this.details().trim();
    const reason = more ? `${pick}: ${more}` : pick;
    const regulated = this.pmView().regulated;
    await this.run(() => this.api.post<PmScheduleView>(`/scheduling/pm/instances/${this.instance().id}/skip`, { reason }),
      fmt(regulated ? this.s.requested : this.s.done, { asset: this.asset() }));
  }

  async reject(): Promise<void> {
    if (this.busy()) return;
    const reason = this.details().trim();
    if (!reason) {
      this.errors.set({ reason: this.s.rejectRequired });
      setTimeout(() => document.getElementById('pk-rej')?.focus());
      return;
    }
    await this.run(() => this.api.post<PmScheduleView>(`/scheduling/pm/instances/${this.instance().id}/skip/decide`, { approve: false, reason }),
      fmt(pm.cycles.rejected, { asset: this.asset() }));
  }

  private async run(call: () => Promise<PmScheduleView>, message: string): Promise<void> {
    this.busy.set(true);
    this.errors.set({});
    this.failure.set(null);
    try {
      const view = await call();
      this.dirty.clear(this.key());
      this.done.emit({ view, message });
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const fe = problemErrors(x);
      if (fe['reason']) this.errors.set({ reason: fe['reason'] });
      else this.failure.set(refusalOf(x).detail || Object.values(fe)[0] || this.s.failed);
    } finally {
      this.busy.set(false);
    }
  }

  close(): void {
    this.dirty.clear(this.key());
    this.closed.emit();
  }
}

/**
 * The pm-skip-group dialog of scr-pm-detail's Cycles tab (PMS-08 AC3, K53): "Skip task group" on a child cycle consolidated into a parent
 * work order that is still open. A reason is required (the PM skip reason list plus optional details); the dialog says the child's next
 * due does not move. Posts POST /scheduling/pm/cycles/{cycleId}/skip-group { reason } and answers the PM.
 */
@Component({
  selector: 'ww-pm-skip-group-dialog',
  imports: [WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <ww-wo-dialog [heading]="heading()" [intro]="intro()" (dismissed)="close()">
      @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
        <div><h2>{{ s.failed }}</h2><p>{{ f }}</p></div></div> }
      <form class="ww-form" [attr.data-ww-form]="key" [attr.aria-label]="g.label" (submit)="$event.preventDefault(); skip()" novalidate>
        <div class="ww-field" [class.is-invalid]="!!errors()['reason']"><label for="pg-why">{{ s.reason }} <span class="ww-req">{{ c.req }}</span></label>
          <select class="ww-select" id="pg-why" (change)="choice.set($any($event.target).value)" [attr.aria-invalid]="errors()['reason'] ? 'true' : null" aria-describedby="pg-why-e">
            <option value="" [selected]="!choice()">{{ s.chooseReason }}</option>
            @for (r of s.reasons; track r) { <option [value]="r" [selected]="r === choice()">{{ r }}</option> }
          </select>
          @if (errors()['reason']) { <span class="ww-error" id="pg-why-e">{{ errors()['reason'] }}</span> }</div>
        <div class="ww-field"><label for="pg-more">{{ s.details }} <span class="ww-req">{{ c.opt }}</span></label>
          <textarea class="ww-textarea" id="pg-more" rows="2" maxlength="800" [value]="details()" (input)="details.set($any($event.target).value)"></textarea></div>
        <div class="ww-formfoot">
          <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ g.submit }}</button>
          <button class="ww-btn" type="button" (click)="close()">{{ c.cancel }}</button>
        </div>
      </form>
    </ww-wo-dialog>
  `,
})
export class PmSkipGroupDialog {
  readonly s = pm.skip;
  readonly g = pm.group;
  readonly c = pm.common;
  readonly key = PM_SKIP_GROUP_FORM;
  readonly pmView = input.required<PmScheduleView>();
  readonly cycle = input.required<PmCycleFact>();
  readonly done = output<PmSkipResult>();
  readonly closed = output<void>();
  private readonly api = inject(Api);
  private readonly dirty = inject(DirtyTracker);

  readonly choice = signal('');
  readonly details = signal('');
  readonly errors = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  private readonly due = computed(() => `${this.cycle().dueLocalDate} ${this.cycle().siteTzId}`.trim());
  readonly heading = computed(() => fmt(this.g.title, { pm: `${this.pmView().number} ${this.pmView().name}` }));
  readonly intro = computed(() => fmt(this.g.intro, { order: this.cycle().workOrderNumber ?? '', date: this.due() }));

  async skip(): Promise<void> {
    if (this.busy()) return;
    const pick = this.choice().trim();
    if (!pick) {
      this.errors.set({ reason: this.s.reasonRequired });
      setTimeout(() => document.getElementById('pg-why')?.focus());
      return;
    }
    const more = this.details().trim();
    this.busy.set(true);
    this.errors.set({});
    this.failure.set(null);
    try {
      const view = await this.api.post<PmScheduleView>(`/scheduling/pm/cycles/${this.cycle().id}/skip-group`, { reason: more ? `${pick}: ${more}` : pick });
      this.dirty.clear(PM_SKIP_GROUP_FORM);
      this.done.emit({ view, message: fmt(this.g.done, { date: this.due() }) });
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const fe = problemErrors(x);
      if (fe['reason']) this.errors.set({ reason: fe['reason'] });
      else this.failure.set(refusalOf(x).detail || Object.values(fe)[0] || this.s.failed);
    } finally {
      this.busy.set(false);
    }
  }

  close(): void {
    this.dirty.clear(PM_SKIP_GROUP_FORM);
    this.closed.emit();
  }
}
