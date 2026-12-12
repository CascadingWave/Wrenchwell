import { ChangeDetectionStrategy, Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { Api } from '../../core/api';
import { fmt } from '../../core/i18n';
import { w6 } from '../../core/strings/work-orders-r6a';
import { siteTime } from './models';
import { CostView, costOf, costRows } from './models-r6a';

/**
 * The cost panel of scr-wom-detail and scr-wom-verify (WOM-18 AC1/AC3/AC5; contract F96): GET /work-orders/{id}/cost, shown only to
 * holders of work_orders.view_costs (the parent decides; the API answers 403 otherwise). Labour from the time entries' rate snapshots
 * ("n time entries without a rate" when some have none), Parts "Not available" (never a zero, and not in the total), Other, and the
 * Total with "Parts not included". A failed load shows no figures at all, only the failure and Retry.
 */
@Component({
  selector: 'ww-wo-cost',
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`:host{display:block;min-width:0} td,th,p{overflow-wrap:anywhere}`],
  template: `
    <section class="ww-card" role="region" aria-labelledby="cost-h">
      <h2 id="cost-h">{{ s.title }}</h2>
      @if (failed()) {
        <div class="ww-banner ww-banner--unavailable" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span>
          <div><h3>{{ s.failed }}</h3><p>{{ s.failedBody }}</p><div class="ww-actions"><button type="button" class="ww-btn" (click)="load()">{{ w6.retry }}</button></div></div></div>
      } @else if (cost(); as c) {
        <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.item }}</th><th scope="col" class="ww-r">{{ s.amount }}</th></tr></thead>
          <tbody>@for (r of rows(); track r.label) {
            <tr><th scope="row">{{ r.label }}@if (r.note) { <br /><span class="ww-hint">{{ r.note }}</span> }</th><td class="ww-r">{{ r.amount }}</td></tr>
          }</tbody></table></div>
        @if (c.incompleteCost) { <p class="ww-hint">{{ s.incomplete }}</p> }
        <p class="ww-hint">{{ c.frozen && c.frozenAt ? frozenText(c.frozenAt) : s.live }}</p>
      } @else {
        <div class="ww-loading" role="status">{{ w6.cost.title }}...</div>
      }
    </section>
  `,
})
export class WoCost {
  readonly workOrderId = input.required<string>();
  readonly zone = input('UTC');
  /** Changes when the order was read again: the figures are read again. */
  readonly rowVersion = input<number>(0);
  readonly s = w6.cost;
  readonly w6 = w6;
  private readonly api = inject(Api);
  readonly cost = signal<CostView | null>(null);
  readonly failed = signal(false);
  readonly rows = computed(() => costRows(this.cost()));

  constructor() {
    effect(() => {
      this.workOrderId();
      this.rowVersion();
      untracked(() => void this.load());
    });
  }

  frozenText = (at: string) => fmt(this.s.frozen, { time: siteTime(at, this.zone()) });

  async load(): Promise<void> {
    this.failed.set(false);
    try {
      const c = costOf(await this.api.get<unknown>(`/work-orders/${this.workOrderId()}/cost`));
      this.cost.set(c);
      this.failed.set(!c);
    } catch {
      this.cost.set(null);
      this.failed.set(true);
    }
  }
}
