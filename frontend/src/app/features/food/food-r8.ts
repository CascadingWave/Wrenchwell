import { ChangeDetectionStrategy, Component, inject, input, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { food } from '../../core/strings/food';
import { CLIENT_OPERATION_HEADER, isRetryableFailure, uuidv7 } from '../work-orders/client-id';

/**
 * Run 15 R8 (FDA-52, PD29; spec Pack D R8 3.5, 4.4): "Request the instrument file" on the calibration section of a measuring instrument
 * (records.export and reports.export; the server decides the site, the Food pack and the instrument). POST /exports { kind record_packet,
 * entityType instrument, entityId, formats readable and electronic, cover } with X-Client-Operation-Id (kept for a retry after no answer). The
 * packet is then found on Audit packets; a person hands it over. 404 (Food off at the site, not an instrument, out of view) is said in words.
 */
@Component({
  selector: 'ww-food-instrument-packet',
  imports: [RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`:host{display:block;min-width:0}`],
  template: `
    @if (allowed) {
      <div class="ww-actions"><button type="button" class="ww-btn" [disabled]="busy()" aria-describedby="fip-h" (click)="request()">{{ busy() ? s.requesting : s.request }}</button></div>
      <p class="ww-hint" id="fip-h">{{ s.intro }}</p>
      @if (done()) { <p class="ww-hint" role="status" data-testid="instrument-packet-queued">{{ s.queued }} <a routerLink="/reports/packets">{{ s.open }}</a></p> }
      @if (failure(); as f) { <p class="ww-error" role="alert">{{ f }}</p> }
    }
  `,
})
export class FoodInstrumentPacket {
  readonly s = food.r8.packet;
  readonly assetId = input.required<string>();
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  readonly allowed = this.session.can('records.export') && this.session.can('reports.export');
  readonly busy = signal(false);
  readonly done = signal(false);
  readonly failure = signal<string | null>(null);
  private op: string | null = null;

  async request(): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.done.set(false);
    this.failure.set(null);
    this.op ??= uuidv7();
    try {
      await this.api.post('/exports', { kind: 'record_packet', entityType: 'instrument', entityId: this.assetId(), formats: ['readable', 'electronic'], deliveredTo: null, cover: true },
        { [CLIENT_OPERATION_HEADER]: this.op });
      this.op = null;
      this.done.set(true);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (!isRetryableFailure(x)) this.op = null;
      this.failure.set(isRetryableFailure(x) ? this.s.notSaved : x.status === 404 ? this.s.notOffered : x.status === 403 ? this.s.denied
        : (x.problem?.detail ?? this.s.failed));
    } finally {
      this.busy.set(false);
    }
  }
}
