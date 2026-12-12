import { Session } from '../../core/session';
import { ChangeDetectionStrategy, Component, inject, input, signal } from '@angular/core';
import { Api } from '../../core/api';
import { fmt } from '../../core/i18n';
import { ApiError } from '../../core/api';
import { CostLayersView, messageOf, qty, usd } from './parts-models';
import { p16 } from './parts-r16-strings';

/**
 * Run 16 R1 (INV-14c, spec 4.9): the part detail cost block additions for cost viewers: "Costing: FIFO since {date}", "Next unit costs {x}"
 * and a collapsed "Cost layers" table loaded only when opened (GET /inventory/parts/{id}/cost-layers). Read only.
 */
@Component({
  selector: 'ww-prt-cost-layers',
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.pcl-sum{cursor:pointer;min-height:44px;display:flex;align-items:center;font-weight:600}`],
  template: `
    <p class="ww-sub" id="prt-costing-line">
      @if (method() === 'fifo' && since()) { {{ text(t.fifoSince, { at: day(since()) }) }} } @else { {{ text(t.costing, { method: methodWord(method()) }) }} }
      @if (method() === 'fifo' && nextCost() !== null && nextCost() !== undefined) { · <span id="prt-next-unit">{{ text(t.nextUnit, { cost: money(nextCost()) }) }}</span> }
    </p>
    <!-- OR3 (security): the layers and their consumption are organization-wide, so the server answers them only to inventory.view on every site -->
    @if (canOpen) {
    <details id="prt-cost-layers" (toggle)="toggled($any($event.target).open)">
      <summary class="pcl-sum">{{ t.show }}</summary>
      @if (error(); as e) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ e }}</p></div></div> }
      @else if (view(); as v) {
        @if (v.layers.length) {
          <div class="ww-tablewrap"><table class="ww-table" id="prt-layers-table"><caption class="ww-sr">{{ t.caption }}</caption>
            <thead><tr><th scope="col">{{ t.seq }}</th><th scope="col">{{ t.kind }}</th><th scope="col">{{ t.received }}</th>
              <th scope="col" class="ww-r">{{ t.original }}</th><th scope="col" class="ww-r">{{ t.remaining }}</th><th scope="col" class="ww-r">{{ t.unitCost }}</th></tr></thead>
            <tbody>@for (l of v.layers; track l.id) {
              <tr><td class="ww-num">{{ l.seq }}</td><td>{{ t.kinds[l.sourceKind] ?? l.sourceKind }}</td><td>{{ day(l.createdAt) }}</td>
                <td class="ww-r ww-num">{{ q(l.originalQty) }}</td><td class="ww-r ww-num">{{ q(l.remainingQty) }}</td>
                <td class="ww-r ww-num">{{ l.unitCostUsd === null ? t.unpriced : money(l.unitCostUsd) }}</td></tr>
            }</tbody></table></div>
        } @else { <p class="ww-sub" id="prt-layers-empty">{{ t.empty }}</p> }
        @if (v.uncoveredQty > 0) { <p class="ww-sub">{{ text(t.uncovered, { qty: q(v.uncoveredQty) }) }}</p> }
      } @else if (loading()) { <p class="ww-loading" role="status">{{ t.loading }}</p> }
    </details>
    }
  `,
})
export class PrtCostLayers {
  private readonly api = inject(Api);
  /** OR3: the cost layers are shown to an inventory.view holder on all sites only (the server's OnAllSites). */
  readonly canOpen = inject(Session).canOnAllSites('inventory.view') && inject(Session).canOnAllSites('work_orders.view_costs'); // CSE16-1
  readonly partId = input.required<string>();
  readonly method = input<string | null | undefined>('average');
  readonly since = input<string | null | undefined>(null);
  readonly nextCost = input<number | null | undefined>(null);
  readonly t = p16.layers;
  readonly view = signal<CostLayersView | null>(null);
  readonly loading = signal(false);
  readonly error = signal<string | null>(null);

  async toggled(open: boolean): Promise<void> {
    if (!open || this.view() || this.loading()) return;
    this.loading.set(true);
    this.error.set(null);
    try {
      this.view.set(await this.api.get<CostLayersView>(`/inventory/parts/${this.partId()}/cost-layers`));
    } catch (x) {
      this.error.set(messageOf(x as ApiError, this.t.failed));
    } finally {
      this.loading.set(false);
    }
  }

  methodWord(m: string | null | undefined): string { return p16.costing.methods[m ?? 'average'] ?? (m ?? ''); }
  text(s: string, v: Record<string, string | number>): string { return fmt(s, v); }
  money(v: number | null | undefined): string { return usd(v ?? null); }
  q(v: number): string { return qty(v); }
  day(v: string | null | undefined): string { return v ? v.slice(0, 10) : ''; }
}
