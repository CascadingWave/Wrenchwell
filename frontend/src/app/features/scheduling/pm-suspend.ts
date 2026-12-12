import { NgTemplateOutlet } from '@angular/common';
import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input, output, signal } from '@angular/core';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { WoDialog } from '../work-orders/dialog';
import { PM_RESUME_FORM, PM_RETIRE_FORM, PM_SUSPEND_FORM } from './form-keys';
import { PmRetireCheck, PmRetireItem, PmScheduleView, inputOf, oneZone, problemErrors, refusalOf } from './pm-models';
import { pm } from './strings';

export type PmDialogMode = 'suspend' | 'resume' | 'retire';

/** What the dialog did: the PM after the change, or a proposal that leaves the PM as it is. */
export interface PmDialogResult { view: PmScheduleView | null; message: string }

/**
 * scr-pm-suspend (PMS-14), opened from scr-pm-detail: one dialog per mode with the mockup's form keys. Suspend (pm-suspend): a reason
 * from the list (required) with optional details and an optional resume date (site local date with the zone). Resume (pm-resume): an
 * optional reason; the server rebases the due dates from the resume date (the mockup's "Due dates after resuming" choice has no API
 * field and is left out, Developer finding F33). Retire (pm-retire): a reason and one decision per open work order and open clock from
 * GET /retire-check (Cancel / Keep / Convert); "Retire PM schedule" stays disabled until every row is decided. A regulated PM "Needs an
 * approved retire proposal": the direct retire stays disabled and "Propose retire" posts a proposal with the reason "Retire: ..." and
 * the schedule unchanged.
 */
@Component({
  selector: 'ww-pm-suspend-dialog',
  imports: [NgTemplateOutlet, WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <ww-wo-dialog [heading]="heading()" (dismissed)="close()">
      @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
        <div><h2>{{ s.failed }}</h2><p>{{ f }}</p>@for (x of refusedItems(); track x.itemId) { <p>{{ x.label }}</p> }</div></div> }
      @switch (mode()) {
        @case ('suspend') {
          <form class="ww-form" [attr.data-ww-form]="k.PM_SUSPEND_FORM" [attr.aria-label]="s.suspendLabel" (submit)="$event.preventDefault(); suspend()" novalidate>
            <ng-container [ngTemplateOutlet]="reasonFields" />
            <div class="ww-field" [class.is-invalid]="errors()['until']"><label for="ps-until">{{ untilLabel() }} <span class="ww-req">{{ c.opt }}</span></label>
              <input class="ww-input" id="ps-until" type="date" [value]="until()" (input)="until.set($any($event.target).value)"
                [attr.aria-invalid]="errors()['until'] ? 'true' : null" aria-describedby="ps-until-h ps-until-e" />
              <span class="ww-hint" id="ps-until-h">{{ s.untilHint }}</span>
              @if (errors()['until']) { <span class="ww-error" id="ps-until-e">{{ errors()['until'] }}</span> }</div>
            <p class="ww-hint">{{ s.suspendNote }}</p>
            <div class="ww-formfoot">
              <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ s.suspend }}</button>
              <button class="ww-btn" type="button" (click)="close()">{{ c.cancel }}</button>
            </div>
          </form>
        }
        @case ('resume') {
          <form class="ww-form" [attr.data-ww-form]="k.PM_RESUME_FORM" [attr.aria-label]="s.resumeLabel" (submit)="$event.preventDefault(); resume()" novalidate>
            <div class="ww-field" [class.is-invalid]="errors()['reason']"><label for="ps-rreason">{{ s.resumeReason }}</label>
              <textarea class="ww-textarea" id="ps-rreason" rows="3" maxlength="500" [value]="details()" (input)="details.set($any($event.target).value)"
                [attr.aria-invalid]="errors()['reason'] ? 'true' : null" aria-describedby="ps-rreason-e"></textarea>
              @if (errors()['reason']) { <span class="ww-error" id="ps-rreason-e">{{ errors()['reason'] }}</span> }</div>
            <p class="ww-hint">{{ s.resumeNote }}</p>
            <div class="ww-formfoot">
              <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ s.resume }}</button>
              <button class="ww-btn" type="button" (click)="close()">{{ c.cancel }}</button>
            </div>
          </form>
        }
        @case ('retire') {
          <form class="ww-form" [attr.data-ww-form]="k.PM_RETIRE_FORM" [attr.aria-label]="s.retireLabel" (submit)="$event.preventDefault(); retire()" novalidate>
            <p>{{ s.retireIntro }}</p>
            @if (check(); as ck) {
              @if (ck.needsApprovedProposal) { <p class="ww-error" id="ps-needs" role="alert">{{ s.needsProposal }}</p> }
              @if (items().length) {
                <div class="ww-tablewrap"><table class="ww-table"><caption>{{ s.openTitle }}</caption>
                  <thead><tr><th scope="col">{{ s.item }}</th><th scope="col">{{ s.status }}</th><th scope="col">{{ s.decision }}</th></tr></thead>
                  <tbody>@for (x of items(); track x.itemId; let i = $index) {
                    <tr><td>{{ x.label }}</td><td>{{ x.status }}</td>
                      <td><label class="ww-sr" [for]="'ps-d-' + i">{{ s.decision }} {{ x.label }}</label>
                        <select class="ww-select" [id]="'ps-d-' + i" (change)="decide(x.itemId, $any($event.target).value)">
                          <option value="" [selected]="!decisions()[x.itemId]">{{ s.chooseDecision }}</option>
                          @for (d of decisionKeys; track d) { <option [value]="d" [selected]="decisions()[x.itemId] === d">{{ decisionText(d) }}</option> }
                        </select></td></tr>
                  }</tbody></table></div>
                @if (undecided()) { <p class="ww-hint" id="ps-decide">{{ s.decideAll }}</p> }
              } @else { <p>{{ s.noOpen }}</p> }
            } @else if (!failure()) { <p class="ww-loading" role="status">{{ s.loadingCheck }}</p> }
            <ng-container [ngTemplateOutlet]="reasonFields" />
            <div class="ww-formfoot">
              <button class="ww-btn ww-btn--primary ww-btn--danger" type="submit" [disabled]="busy() || !check() || !!check()?.needsApprovedProposal || undecided()"
                [attr.aria-describedby]="check()?.needsApprovedProposal ? 'ps-needs' : undecided() ? 'ps-decide' : null">{{ s.retire }}</button>
              @if (check()?.needsApprovedProposal) { <button class="ww-btn" type="button" [disabled]="busy()" (click)="proposeRetire()">{{ s.proposeRetire }}</button> }
              <button class="ww-btn" type="button" (click)="close()">{{ c.cancel }}</button>
            </div>
          </form>
        }
      }
      <ng-template #reasonFields>
        <div class="ww-field" [class.is-invalid]="errors()['reason']"><label for="ps-why">{{ s.reason }} <span class="ww-req">{{ c.req }}</span></label>
          <select class="ww-select" id="ps-why" (change)="choice.set($any($event.target).value)" [attr.aria-invalid]="errors()['reason'] ? 'true' : null" aria-describedby="ps-why-e">
            <option value="" [selected]="!choice()">{{ s.chooseReason }}</option>
            @for (r of reasons(); track r) { <option [value]="r" [selected]="r === choice()">{{ r }}</option> }
          </select>
          @if (errors()['reason']) { <span class="ww-error" id="ps-why-e">{{ errors()['reason'] }}</span> }</div>
        <div class="ww-field"><label for="ps-more">{{ s.details }} <span class="ww-req">{{ c.opt }}</span></label>
          <textarea class="ww-textarea" id="ps-more" rows="2" maxlength="400" [value]="details()" (input)="details.set($any($event.target).value)"></textarea></div>
      </ng-template>
    </ww-wo-dialog>
  `,
})
export class PmSuspendDialog implements OnInit {
  readonly s = pm.dlg;
  readonly c = pm.common;
  readonly k = { PM_SUSPEND_FORM, PM_RESUME_FORM, PM_RETIRE_FORM };
  readonly decisionKeys = ['cancel', 'keep', 'convert'];
  readonly pmView = input.required<PmScheduleView>();
  readonly mode = input.required<PmDialogMode>();
  readonly done = output<PmDialogResult>();
  readonly closed = output<void>();
  private readonly api = inject(Api);
  private readonly dirty = inject(DirtyTracker);
  private readonly session = inject(Session);

  readonly choice = signal('');
  readonly details = signal('');
  readonly until = signal('');
  readonly errors = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly refusedItems = signal<PmRetireItem[]>([]);
  readonly busy = signal(false);
  readonly check = signal<PmRetireCheck | null>(null);
  readonly items = signal<PmRetireItem[]>([]);
  readonly decisions = signal<Record<string, string>>({});
  readonly undecided = computed(() => this.items().some((x) => !this.decisions()[x.itemId]));
  readonly reasons = computed(() => (this.mode() === 'retire' ? this.s.retireReasons : this.s.suspendReasons));
  readonly heading = computed(() => {
    const t = { suspend: this.s.suspendTitle, resume: this.s.resumeTitle, retire: this.s.retireTitle }[this.mode()];
    return fmt(t, { number: this.pmView().number });
  });
  /** The site zone of the PM (its instances, else its target sites as the session knows them). */
  readonly zone = computed(() => {
    const v = this.pmView();
    const sites = this.session.me()?.sites ?? [];
    return oneZone(v.instances.map((i) => i.siteTzId)) ?? oneZone(v.targets.map((t) => sites.find((x) => x.id === t.siteId)?.timeZone));
  });
  readonly untilLabel = computed(() => (this.zone() ? fmt(this.s.until, { zone: this.zone() }) : this.s.untilNoZone));
  decisionText = (d: string) => this.s.decisions[d] ?? d;

  ngOnInit(): void {
    if (this.mode() === 'retire') void this.loadCheck();
  }

  private key(): string {
    return { suspend: PM_SUSPEND_FORM, resume: PM_RESUME_FORM, retire: PM_RETIRE_FORM }[this.mode()];
  }

  private async loadCheck(): Promise<void> {
    try {
      const r = await this.api.get<PmRetireCheck>(`/scheduling/pm/${this.pmView().id}/retire-check`);
      this.check.set(r);
      this.items.set(r.items ?? []);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.failure.set(refusalOf(x).detail || this.s.failed);
    }
  }

  decide(itemId: string, value: string): void {
    this.decisions.set({ ...this.decisions(), [itemId]: value });
  }

  /** The reason sent: the chosen reason, with the details after it when given. */
  private reasonText(): string | null {
    const pick = this.choice().trim();
    const more = this.details().trim();
    if (!pick) return null;
    return more ? `${pick}: ${more}` : pick;
  }

  private needReason(): string | null {
    const r = this.reasonText();
    if (!r) {
      this.errors.set({ reason: this.s.reasonRequired });
      setTimeout(() => document.getElementById('ps-why')?.focus());
    }
    return r;
  }

  async suspend(): Promise<void> {
    if (this.busy()) return;
    const reason = this.needReason();
    if (!reason) return;
    const v = this.pmView();
    await this.run(() => this.api.post<PmScheduleView>(`/scheduling/pm/${v.id}/suspend`, { reason, until: this.until() || null, rowVersion: v.rowVersion }),
      (res) => fmt(this.s.suspended, { number: res.number }));
  }

  async resume(): Promise<void> {
    if (this.busy()) return;
    const v = this.pmView();
    await this.run(() => this.api.post<PmScheduleView>(`/scheduling/pm/${v.id}/resume`, { reason: this.details().trim() || null, rowVersion: v.rowVersion }),
      (res) => fmt(this.s.resumed, { number: res.number }));
  }

  async retire(): Promise<void> {
    if (this.busy() || !this.check() || this.check()?.needsApprovedProposal || this.undecided()) return;
    const reason = this.needReason();
    if (!reason) return;
    const v = this.pmView();
    const decisions = this.items().map((x) => ({ itemType: x.itemType, itemId: x.itemId, decision: this.decisions()[x.itemId] }));
    await this.run(() => this.api.post<PmScheduleView>(`/scheduling/pm/${v.id}/retire`, { reason, decisions, rowVersion: v.rowVersion }),
      (res) => fmt(this.s.retired, { number: res.number }));
  }

  /** PMS-14 AC5: a regulated PM is retired through an approved proposal; the schedule is proposed unchanged with the reason "Retire: ...". */
  async proposeRetire(): Promise<void> {
    if (this.busy()) return;
    const reason = this.needReason();
    if (!reason) return;
    const v = this.pmView();
    this.busy.set(true);
    try {
      await this.api.post(`/scheduling/pm/${v.id}/proposals`, { schedule: inputOf(v), reason: fmt(this.s.retirePrefix, { reason }), effectiveDate: null, rowVersion: v.rowVersion });
      this.dirty.clear(this.key());
      this.done.emit({ view: null, message: fmt(this.s.retireProposed, { number: v.number }) });
    } catch (x) {
      this.refused(x);
    } finally {
      this.busy.set(false);
    }
  }

  private async run(call: () => Promise<PmScheduleView>, message: (v: PmScheduleView) => string): Promise<void> {
    this.busy.set(true);
    this.errors.set({});
    this.failure.set(null);
    this.refusedItems.set([]);
    try {
      const res = await call();
      this.dirty.clear(this.key());
      this.done.emit({ view: res, message: message(res) });
    } catch (x) {
      this.refused(x);
    } finally {
      this.busy.set(false);
    }
  }

  private refused(x: unknown): void {
    if (!(x instanceof ApiError)) throw x;
    const fe = problemErrors(x);
    if (fe['reason'] || fe['until']) {
      this.errors.set({ ...(fe['reason'] ? { reason: fe['reason'] } : {}), ...(fe['until'] ? { until: fe['until'] } : {}) });
      return;
    }
    const r = refusalOf(x);
    const named = Array.isArray(r.body['items']) ? (r.body['items'] as PmRetireItem[]) : [];
    if (named.length) {
      // the server names the open items still to decide: show them and let the person decide each row
      this.refusedItems.set(named);
      const known = new Set(this.items().map((i) => i.itemId));
      this.items.set([...this.items(), ...named.filter((i) => !known.has(i.itemId))]);
    }
    this.failure.set(r.detail || Object.values(fe)[0] || this.s.failed);
  }

  close(): void {
    this.dirty.clear(this.key());
    this.closed.emit();
  }
}
