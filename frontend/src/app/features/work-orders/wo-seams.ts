import { ChangeDetectionStrategy, Component, computed, inject, input, output, signal } from '@angular/core';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { wo } from '../../core/strings/work-orders';
import { w7 } from '../../core/strings/work-orders-r7a';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { WoDialog } from './dialog';
import { WOM_BROKE_IN_FORM } from './form-keys';
import { WorkOrderView, problemDetail } from './models';
import { FINAL_STATUSES, PM_LINE, R7aViewFields, brokeInBody, brokeInLabel, plannedLocked, woDeepLink } from './models-r7a';
import { WoQr } from './wo-qr';

type SeamView = WorkOrderView & R7aViewFields;

/**
 * The R7a seams on scr-wom-detail (F127, F128; WOM-07, WOM-45, WOM-39): the Planning card with planned or unplanned (locked to
 * planned for a generated or PM-linked order), the PM schedule line (no navigation until the PM module), and Broke into the
 * schedule, shown "Not evaluated" until the PM module supplies a freeze point, with an override for work_orders.override holders
 * (POST /work-orders/{id}/broke-in with a reason; who and why are kept); and the QR card with the order's deep link image.
 */
@Component({
  selector: 'ww-wo-seams',
  imports: [WoDialog, WoQr],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    .ww-sm-qr{display:flex;flex-wrap:wrap;gap:var(--ww-s3);align-items:center}
    .ww-sm-qr p{flex:1 1 180px;min-width:0;margin:0}
  `],
  template: `
    @let v = view();
    <section class="ww-card" aria-labelledby="sm-h">
      <h2 id="sm-h">{{ s.title }}</h2>
      @if (locked()) { <p class="ww-hint">{{ s.plannedLocked }}</p> }
      <dl class="ww-kv">
        @if (v.pmScheduleId) { <dt>{{ pmTerm }}</dt><dd>{{ pmLine }}</dd> }
        <dt>{{ s.brokeIn }}</dt><dd>{{ brokeIn() }}
          @if (v.brokeInOverrideReason) { <span class="ww-hint"> {{ overriddenText() }}</span> }
          @if (canOverride()) { <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="s.overrideName" (click)="open()">{{ s.override }}</button> }</dd>
      </dl>
    </section>
    @if (v.qrCode) {
      <section class="ww-card" aria-labelledby="sm-qr-h">
        <h2 id="sm-qr-h">{{ q.title }}</h2>
        <div class="ww-sm-qr"><ww-wo-qr [text]="link()" [number]="v.number" /><p class="ww-hint">{{ q.hint }}</p></div>
      </section>
    }
    @if (dialogOpen()) {
      <ww-wo-dialog [heading]="s.dialog" [intro]="s.dialogIntro" (dismissed)="close()">
        @let e = errors();
        <form class="ww-form" [attr.data-ww-form]="formKey" (submit)="$event.preventDefault(); save()" novalidate>
          <fieldset class="ww-fieldset" [class.is-invalid]="e['value']" aria-describedby="bi-v-e"><legend>{{ s.value }} <span class="ww-req">{{ c.req }}</span></legend>
            <div class="ww-radio"><input type="radio" id="bi-y" name="bi-v" [checked]="value() === true" (change)="value.set(true)" /><label for="bi-y">{{ s.yes }}</label></div>
            <div class="ww-radio"><input type="radio" id="bi-n" name="bi-v" [checked]="value() === false" (change)="value.set(false)" /><label for="bi-n">{{ s.no }}</label></div>
            @if (e['value']) { <span class="ww-error" id="bi-v-e">{{ e['value'] }}</span> }
          </fieldset>
          <div class="ww-field" [class.is-invalid]="e['reason']"><label for="bi-r">{{ s.reason }} <span class="ww-req">{{ c.req }}</span></label>
            <textarea class="ww-textarea" id="bi-r" name="bi-r" rows="3" maxlength="1000" [value]="reason()" (input)="reason.set($any($event.target).value)"
              [attr.aria-invalid]="!!e['reason']" aria-describedby="bi-r-e"></textarea>
            @if (e['reason']) { <span class="ww-error" id="bi-r-e">{{ e['reason'] }}</span> }</div>
          @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ f }}</p></div></div> }
          <div class="ww-dialog-actions">
            <button type="button" class="ww-btn" (click)="close()">{{ c.cancel }}</button>
            <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.save }}</button>
          </div>
        </form>
      </ww-wo-dialog>
    }
  `,
})
export class WoSeams {
  readonly s = w7.seams;
  readonly q = w7.qr;
  readonly c = wo.common;
  readonly pmLine = PM_LINE;
  readonly pmTerm = PM_LINE.split(' (')[0];
  readonly formKey = WOM_BROKE_IN_FORM;
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);

  readonly view = input.required<SeamView>();
  /** The order view the override answered (the parent shows it). */
  readonly changed = output<WorkOrderView>();

  readonly dialogOpen = signal(false);
  readonly value = signal<boolean | null>(null);
  readonly reason = signal('');
  readonly errors = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);

  readonly locked = computed(() => plannedLocked(this.view()));
  readonly brokeIn = computed(() => brokeInLabel(this.view().brokeIntoSchedule));
  readonly canOverride = computed(() => this.session.can('work_orders.override') && !FINAL_STATUSES.includes(this.view().status));
  readonly link = computed(() => woDeepLink(location.origin, this.view().qrCode));
  overriddenText = () => fmt(this.s.overridden, { who: this.view().brokeInOverriddenByName ?? '', reason: this.view().brokeInOverrideReason ?? '' });

  open(): void {
    const v = this.view().brokeIntoSchedule;
    this.value.set(v === true || v === false ? v : null);
    this.reason.set('');
    this.errors.set({});
    this.failure.set(null);
    this.dialogOpen.set(true);
  }

  /** Cancel and Esc discard the entries (the form key is cleared, so the leave prompt never fires). */
  close(): void {
    this.dirty.clear(this.formKey);
    this.dialogOpen.set(false);
  }

  async save(): Promise<void> {
    if (this.busy()) return;
    const e: Record<string, string> = {};
    const value = this.value();
    if (value === null) e['value'] = this.s.valueRequired;
    if (!this.reason().trim()) e['reason'] = this.s.reasonRequired;
    this.errors.set(e);
    if (Object.keys(e).length || value === null) {
      setTimeout(() => document.getElementById(e['value'] ? 'bi-y' : 'bi-r')?.focus());
      return;
    }
    this.busy.set(true);
    this.failure.set(null);
    try {
      const v = this.view();
      const next = await this.api.post<WorkOrderView>(`/work-orders/${v.id}/broke-in`, brokeInBody(value, this.reason(), v.rowVersion));
      this.close();
      this.toast.show(fmt(this.s.saved, { value: brokeInLabel(value) }));
      this.changed.emit(next);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const fe = x.fieldErrors();
      if (fe['reason'] || fe['value']) this.errors.set({ ...(fe['reason'] ? { reason: fe['reason'] } : {}), ...(fe['value'] ? { value: fe['value'] } : {}) });
      else this.failure.set(problemDetail(x) || this.c.notSavedBody);
    } finally {
      this.busy.set(false);
    }
  }
}
