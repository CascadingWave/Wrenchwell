import { ChangeDetectionStrategy, Component, effect, inject, input, signal, untracked } from '@angular/core';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { rec } from '../../core/strings/asset-records';
import { StateBanner } from '../../shell/ui';
import { whenIn } from '../records/common';
import { CostLine, CostOfOwnershipView, usd } from './models';
import { SortHeader, SortState } from '../../shell/table/sort';
import { ListFoot } from '../../shell/table/list-foot';
import { FriendlyPipe } from '../../shell/when';

/**
 * Cost of ownership inside the Cost section of scr-ast-asset-detail (AST-23). Computed by the API on demand; every
 * line shows the definition the API computed it by (the same text, from the same code), so the figure and its stated
 * definition cannot drift apart. Work-order cost lines are marked "provided with work orders", never shown as 0.
 * Reloads when the downtime cost rate changes (the parent passes a key).
 */
@Component({
  selector: 'ww-asset-cost',
  imports: [StateBanner, SortHeader, ListFoot, FriendlyPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <h3>{{ s.title }}</h3>
    @if (loadError()) {
      <ww-state [error]="loadError()" [what]="s.what" [whatData]="s.whatData" [unavailableTitle]="s.unavailableTitle" [unavailableBody]="s.unavailableBody" (retry)="load()" />
    } @else if (view(); as v) {
      <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
        <thead><tr><th scope="col">{{ s.colLine }}</th><th scope="col">{{ s.colAmount }}</th><th scope="col">{{ s.colIncluded }}</th><th scope="col">{{ s.colDefinition }}</th></tr></thead>
        <tbody>
          @for (l of v.lines; track l.code) {
            <tr [attr.data-testid]="'cost-' + l.code"><th scope="row">{{ l.label }}</th>
              <td>@switch (l.state) {
                @case ('provided_with_work_orders') { <span class="ww-chip ww-chip--info">{{ s.providedWithWorkOrders }}</span> }
                @case ('not_recorded') { <span class="ww-muted">{{ s.notRecorded }}</span> }
                @case ('reference') { {{ money(l.amount) }} <span class="ww-hint">{{ s.reference }}</span> }
                @default { <span class="ww-num">{{ money(l.amount) }}</span> }
              }</td>
              <td>{{ l.inTotal ? c.yes : c.no }}</td><td class="ww-hint">{{ l.definition }}</td></tr>
          }
          <tr data-testid="cost-total"><th scope="row">{{ s.total }}</th><td><b class="ww-num">{{ money(v.knownTotal) }}</b></td><td></td><td class="ww-hint">{{ v.knownTotalDefinition }}</td></tr>
        </tbody></table></div>
      <h3>{{ s.downtimeCaption }}</h3>
      @if (v.downtime.length) {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.downtimeCaption }}</caption>
          <thead><tr><th wwSort="start" [state]="sort" [label]="s.colStart"></th><th wwSort="end" [state]="sort" [label]="s.colEnd"></th><th wwSort="hours" [state]="sort" [label]="s.colHours"></th><th scope="col">{{ s.colRate }}</th>
            <th wwSort="cost" [state]="sort" [label]="s.colCost"></th><th scope="col">{{ s.colNotCounted }}</th></tr></thead>
          <tbody>@for (d of sorted(v.downtime); track d.start) {
            <tr><td><time [attr.datetime]="d.start" [title]="when(d.start, v)">{{ d.start | friendly }}</time></td>
              <td>@if (d.end) { <time [attr.datetime]="d.end" [title]="when(d.end, v)">{{ d.end | friendly }}</time> } @else { {{ s.stillOut }} }</td><td class="ww-num">{{ d.hours ?? c.dash }}</td>
              <td>{{ d.ratePerHour === null ? c.dash : money(d.ratePerHour) + ' (' + source(d.rateSource) + ')' }}</td><td class="ww-num">{{ money(d.cost) }}</td>
              <td>{{ d.notCountedReason ?? c.dash }}</td></tr>
          }</tbody></table></div>
        <ww-list-foot [shown]="v.downtime.length" [total]="v.downtime.length" [noun]="s.downtimeNoun" [showZone]="false" />
      } @else { <p class="ww-muted">{{ s.noDowntime }}</p> }
      <p class="ww-asof">{{ fmt(s.computedAt, { when: when(v.computedAt, v) }) }}</p>
    } @else {
      <div class="ww-loading" role="status">{{ s.loading }}</div>
    }
  `,
})
export class AssetCost {
  readonly s = rec.cost;
  readonly c = rec.common;
  readonly fmt = fmt;
  private readonly api = inject(Api);
  readonly assetId = input.required<string>();
  /** Changes when the downtime cost rate changes, so the figures are computed again. */
  readonly refresh = input<string>('');
  readonly view = signal<CostOfOwnershipView | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  /** UX1 rule 9.3: the downtime table sorts in the browser (Run 1 order until a header is chosen); the cost lines keep their defined order. */
  readonly sort = new SortState('');
  sorted = (rows: CostOfOwnershipView['downtime']) => this.sort.apply(rows, { start: (d) => d.start, end: (d) => d.end, hours: (d) => d.hours, cost: (d) => d.cost });

  money = usd;
  when = (v: string, view: CostOfOwnershipView) => whenIn(v, view.timeZone);
  source = (s: string | null) => (s ? rec.cost.rateSource[s] ?? s : rec.common.dash);
  included = (l: CostLine) => l.inTotal;

  constructor() {
    effect(() => {
      this.assetId();
      this.refresh();
      untracked(() => void this.load());
    });
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    try {
      this.view.set(await this.api.get<CostOfOwnershipView>(`/assets/${this.assetId()}/cost`));
    } catch (x) {
      this.loadError.set(x as ApiError);
    }
  }
}
