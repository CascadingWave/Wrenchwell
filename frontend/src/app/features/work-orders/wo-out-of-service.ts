import { ChangeDetectionStrategy, ChangeDetectorRef, Component, computed, inject, input, output, signal } from '@angular/core';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { tec } from '../../core/strings/technician';
import { w6 } from '../../core/strings/work-orders-r6a';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { CreateAttempt, isRetryableFailure } from './client-id';
import { WoDialog } from './dialog';
import { WOM_OUT_OF_SERVICE_FORM } from './form-keys';
import { WorkOrderView, problemDetail } from './models';
import { ListOption, optionsOf } from './models-r5a';
import { OutOfServiceEpisode } from './models-r6a';
import { OpApi } from './op-api';

/**
 * WOM-47 (Closeout spec 10.1 OS1; contract F101): "Take asset out of service" on scr-wom-execute and scr-wom-closeout. A dialog asks
 * the asset (when the order has more than one) and the reason from the Out-of-service reason list; POST
 * /work-orders/{id}/out-of-service with a client operation id (a lost answer retried writes one status event). The asset stays out
 * until the return to service is signed (at verification, a low-risk self-certification, or Return to service on the detail).
 */
@Component({
  selector: 'ww-wo-out-of-service',
  imports: [WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`:host{display:block;min-width:0} p{overflow-wrap:anywhere} .ww-chip{white-space:normal;max-width:100%;overflow-wrap:anywhere}`],
  template: `
    <section class="ww-card" aria-labelledby="oos-h">
      <h2 id="oos-h">{{ s.title }}</h2>
      <p class="ww-hint">{{ s.intro }}</p>
      @for (e of outNow(); track e.assetId) {
        <p role="status"><span class="ww-chip ww-chip--warning">{{ outText(e) }}</span></p>
      }
      <div class="ww-actions"><button type="button" class="ww-btn" (click)="open()">{{ s.action }}</button></div>
    </section>
    @if (dialogOpen()) {
      <ww-wo-dialog [heading]="s.title" [intro]="s.intro" (dismissed)="close()">
        <form class="ww-form" [attr.data-ww-form]="formKey" (submit)="$event.preventDefault(); save()" novalidate>
          @if (failure(); as f) {
            <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
              <div><p>{{ f }}</p>@if (retryable()) { <div class="ww-actions"><button type="submit" class="ww-btn">{{ w6.retry }}</button></div> }</div></div>
          }
          @if (view().assets.length > 1) {
            <div class="ww-field" [class.is-invalid]="!!errors()['asset']"><label for="oos-a">{{ s.asset }} <span class="ww-req">{{ c.req }}</span></label>
              <select class="ww-select" id="oos-a" name="oos-a" (change)="assetId.set($any($event.target).value); attempt.reset()" [attr.aria-invalid]="!!errors()['asset']"
                [attr.aria-describedby]="errors()['asset'] ? 'oos-a-e' : null">
                <option value="" [selected]="!assetId()">{{ c.choose }}</option>
                @for (a of view().assets; track a.lineId) { <option [value]="a.assetId" [selected]="a.assetId === assetId()">{{ assetName(a) }}</option> }
              </select>
              @if (errors()['asset']) { <span class="ww-error" id="oos-a-e">{{ errors()['asset'] }}</span> }</div>
          } @else if (view().assets.length === 1) {
            <p><b>{{ s.asset }}:</b> {{ assetName(view().assets[0]) }}</p>
          }
          <div class="ww-field" [class.is-invalid]="!!errors()['reason']"><label for="oos-r">{{ s.reason }} <span class="ww-req">{{ c.req }}</span></label>
            <select class="ww-select" id="oos-r" name="oos-r" (change)="reasonId.set($any($event.target).value); attempt.reset()" [attr.aria-invalid]="!!errors()['reason']"
              [attr.aria-describedby]="errors()['reason'] ? 'oos-r-e' : null">
              <option value="" [selected]="!reasonId()">{{ s.chooseReason }}</option>
              @for (r of reasons(); track r.id) { <option [value]="r.id" [selected]="r.id === reasonId()">{{ r.label }}</option> }
            </select>
            @if (reasonsLoaded() && !reasons().length) { <span class="ww-hint">{{ s.noReasons }}</span> }
            @if (errors()['reason']) { <span class="ww-error" id="oos-r-e">{{ errors()['reason'] }}</span> }</div>
          <div class="ww-dialog-actions">
            <button type="button" class="ww-btn" (click)="close()">{{ c.cancel }}</button>
            <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.save }}</button>
          </div>
        </form>
      </ww-wo-dialog>
    }
  `,
})
export class WoOutOfService {
  readonly view = input.required<WorkOrderView>();
  /** Episodes the closeout view reports (open ones show as "Out of service"). */
  readonly episodes = input<OutOfServiceEpisode[] | null | undefined>(null);
  readonly changed = output<void>();

  readonly s = w6.oos;
  readonly w6 = w6;
  readonly c = { ...tec.common, choose: tec.steps.choose };
  readonly formKey = WOM_OUT_OF_SERVICE_FORM;
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  private readonly cdr = inject(ChangeDetectorRef);
  readonly attempt = new CreateAttempt();

  readonly dialogOpen = signal(false);
  readonly assetId = signal('');
  readonly reasonId = signal('');
  readonly reasons = signal<ListOption[]>([]);
  readonly reasonsLoaded = signal(false);
  readonly errors = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly retryable = signal(false);
  readonly busy = signal(false);
  /** Assets taken out of service on this screen (until the parent reloads the closeout view). */
  readonly takenHere = signal<OutOfServiceEpisode[]>([]);

  readonly outNow = computed(() => {
    const open = (this.episodes() ?? []).filter((e) => e.open !== false);
    const extra = this.takenHere().filter((t) => !open.some((e) => e.assetId === t.assetId));
    return [...open, ...extra];
  });

  assetName(a: { tag?: string | null; shortCode?: string | null; name?: string | null }): string {
    return `${a.tag || a.shortCode || ''} ${a.name ?? ''}`.trim();
  }

  outText(e: OutOfServiceEpisode): string {
    const line = this.view().assets.find((a) => a.assetId === e.assetId);
    return fmt(this.s.isOut, { asset: e.assetName ?? (line ? this.assetName(line) : '') });
  }

  open(): void {
    this.assetId.set(this.view().assets.length === 1 ? this.view().assets[0].assetId : '');
    this.reasonId.set('');
    this.errors.set({});
    this.failure.set(null);
    this.retryable.set(false);
    this.attempt.reset();
    this.dialogOpen.set(true);
    this.cdr.detectChanges();
    void this.loadReasons();
  }

  close(): void {
    this.dirty.clear(this.formKey);
    this.reasonId.set('');
    this.assetId.set('');
    this.dialogOpen.set(false);
  }

  private async loadReasons(): Promise<void> {
    if (this.reasons().length) return;
    let opts: ListOption[] = [];
    try {
      opts = optionsOf((await this.api.get<Record<string, unknown>>('/work-orders/lookups'))['outOfServiceReasons']);
    } catch {
      opts = [];
    }
    this.reasons.set(opts);
    this.reasonsLoaded.set(true);
  }

  async save(): Promise<void> {
    if (this.busy()) return;
    const e: Record<string, string> = {};
    if (!this.assetId()) e['asset'] = this.s.assetRequired;
    if (!this.reasonId()) e['reason'] = this.s.reasonRequired;
    this.errors.set(e);
    if (Object.keys(e).length) {
      setTimeout(() => document.getElementById(e['asset'] ? 'oos-a' : 'oos-r')?.focus());
      return;
    }
    this.busy.set(true);
    this.failure.set(null);
    const v = this.view();
    const assetId = this.assetId();
    try {
      await this.op.post(`/work-orders/${v.id}/out-of-service`, { assetId, reasonId: this.reasonId(), occurredAt: null }, this.attempt.current());
      this.attempt.reset();
      const line = v.assets.find((a) => a.assetId === assetId);
      const name = line ? this.assetName(line) : '';
      this.takenHere.set([...this.takenHere().filter((t) => t.assetId !== assetId), { assetId, assetName: name, open: true }]);
      this.close();
      this.toast.show(fmt(this.s.done, { asset: name }));
      this.changed.emit();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const retry = isRetryableFailure(x);
      if (!retry) this.attempt.reset();
      this.retryable.set(retry);
      const f = x.fieldErrors();
      if (f['reasonId']) this.errors.set({ reason: f['reasonId'] });
      else if (f['assetId']) this.errors.set({ asset: f['assetId'] });
      else this.failure.set(retry ? w6.notSavedOffline : problemDetail(x) || this.s.refused);
    } finally {
      this.busy.set(false);
    }
  }
}
