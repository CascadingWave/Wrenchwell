import { ChangeDetectionStrategy, Component, effect, inject, input, output, signal, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { Toast } from '../../shell/toast';
import { OpApi } from '../work-orders/op-api';
import { INVENTORY_FORMS, OpAttempt, messageOf } from './parts-models';
import { calTone } from './parts-r4-models';
import { p4 } from './parts-r4-strings';
import { CalSendOut } from './cal-r7'; // Run 15 R7 (FDA-32)
import { FoodInstrumentPacket } from '../food/food-r8'; // Run 15 R8 (FDA-52)

/**
 * The Calibration section of scr-ast-asset-detail (INV-30; K227): the "Measuring instrument" flag (assets.edit at the site; saved at once with
 * PUT /assets/{id}/measuring-instrument and X-Client-Operation-Id), the calibration status from the asset read (Current, Due soon, Overdue,
 * Never calibrated) and the links to record a calibration and to the calibration list. The page's Overdue banner is CalOverdue below.
 */
@Component({
  selector: 'ww-cal-asset',
  imports: [RouterLink, CalSendOut, FoodInstrumentPacket],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="ww-card" id="t-calibration">
      <h2 id="t-calibration-h" tabindex="-1">{{ s.section }}</h2>
      <form [attr.data-ww-form]="key" class="ww-form" (submit)="$event.preventDefault()" novalidate>
        @if (failure(); as f) { <p class="ww-error" role="alert">{{ f }}</p> }
        <label class="ww-check" for="ast-instr"><input type="checkbox" id="ast-instr" name="measuringInstrument" [checked]="flag()" [disabled]="!canEdit || busy()"
          [attr.aria-describedby]="canEdit ? 'ast-instr-h' : 'ast-instr-h ast-instr-why'" (change)="toggle($any($event.target).checked)"> {{ s.instrument }}</label>
        <p class="ww-hint" id="ast-instr-h">{{ s.instrumentHint }}</p>
        @if (!canEdit) { <p class="ww-hint" id="ast-instr-why">{{ s.instrumentWhy }}</p> }
      </form>
      @if (flag()) {
        <p>{{ s.status }}: <span [class]="'ww-chip ww-chip--' + tone(status())">{{ statusWord() }}</span></p>
        <div class="ww-actions">
          @if (canRecord) { <a class="ww-btn" routerLink="/parts/calibration/new" [queryParams]="{ assetId: assetId() }">{{ s.record }}</a> }
          @if (canView) { <a class="ww-btn" routerLink="/parts/calibration">{{ s.list }}</a> }
        </div>
        <!-- Run 15 R7 (FDA-32): send the instrument to a vendor (out of service, reason "At vendor"); the page reads the asset again -->
        <ww-cal-send-out [assetId]="assetId()" (sent)="changed.emit()" />
        <!-- Run 15 R8 (FDA-52): the instrument file (record packet kind instrument; the server decides Food and the instrument) -->
        <ww-food-instrument-packet [assetId]="assetId()" />
      } @else { <p class="ww-muted">{{ s.noneYet }}</p> }
    </div>
  `,
})
export class CalAsset {
  readonly assetId = input.required<string>();
  readonly instrument = input<boolean | null | undefined>(false);
  readonly calibrationStatus = input<string | null | undefined>(null);
  /** The flag was saved: the server bumped the asset's row version, so the page reads it again (its own Save would get 412 otherwise). */
  readonly changed = output<void>();
  /** True from the flag PUT until the page has the fresh row version; false again at once when the PUT fails. */
  readonly pending = output<boolean>();
  readonly s = p4.asset;
  readonly key = INVENTORY_FORMS.instrument;
  private readonly op = inject(OpApi);
  private readonly toast = inject(Toast);
  private readonly session = inject(Session);
  readonly canEdit = this.session.can('assets.edit');
  readonly canRecord = this.session.can('inventory.create');
  readonly canView = this.session.can('inventory.view');
  private readonly attempt = new OpAttempt();
  readonly flag = signal(false);
  readonly status = signal<string | null>(null);
  readonly busy = signal(false);
  readonly failure = signal<string | null>(null);

  constructor() {
    effect(() => {
      const f = !!this.instrument();
      const st = this.calibrationStatus() ?? null;
      untracked(() => {
        this.flag.set(f);
        this.status.set(st);
      });
    });
  }

  async toggle(on: boolean): Promise<void> {
    if (this.busy()) return;
    const body = { measuringInstrument: on };
    this.busy.set(true);
    this.failure.set(null);
    this.pending.emit(true);
    try {
      const res = await this.op.put<{ measuringInstrument?: boolean; calibrationStatus?: string | null }>(`/assets/${this.assetId()}/measuring-instrument`, body,
        this.attempt.op({ asset: this.assetId(), ...body }));
      this.attempt.done();
      this.flag.set(typeof res?.measuringInstrument === 'boolean' ? res.measuringInstrument : on);
      if (res && 'calibrationStatus' in res) this.status.set(res.calibrationStatus ?? null);
      else if (on && !this.status()) this.status.set('never');
      this.toast.show(this.s.saved);
      this.changed.emit();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      this.flag.set(!on);
      this.failure.set(messageOf(x, this.s.failed));
      this.pending.emit(false);
    } finally {
      this.busy.set(false);
    }
  }

  statusWord = () => p4.calibration.statuses[this.status() ?? 'never'] ?? this.status() ?? '';
  tone = (s: string | null) => calTone(s ?? 'never');
}

/** The Overdue banner of a measuring instrument past its calibration due date (asset detail, top of the page). */
@Component({
  selector: 'ww-cal-overdue',
  imports: [RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9650;</span><div><h2>{{ s.overdueTitle }}</h2><p>{{ s.overdueBody }}</p>
      <p><a routerLink="/parts/calibration/new" [queryParams]="{ assetId: assetId() }">{{ s.record }}</a></p></div></div>
  `,
})
export class CalOverdue {
  readonly assetId = input.required<string>();
  readonly s = p4.asset;
}
