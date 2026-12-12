import { ChangeDetectionStrategy, Component, effect, inject, input, signal, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api } from '../../core/api';
import { fmt } from '../../core/i18n';
import { chk } from '../../core/strings/checklists';
import { InspectionRecordView, OrderStep, OrderSteps, StepGroup, inspectionResultLabel, itemsOf, progressText, stepTypeLabel, zonedTime } from '../checklists/models';
import { WorkOrderAssetLine } from './models';

/** Statuses after which an order can hold inspection records (IN1 at Complete; IN2 keeps the superseded ones). */
const RECORD_STATUSES = ['completed', 'closed', 'in_progress', 'on_hold'];

/**
 * The read-only Steps section of scr-wom-detail (WOM-13, spec 5.2; R4a): the order's checklist steps grouped by asset line
 * (order-level steps first), "n of m done", each step's type and result (value with unit, Outside range, skip reason,
 * follow-up link). Recording is on the work screen (scr-wom-execute, R4b); nothing here changes a step. When the order has
 * inspection records (WOM-48) they are linked to scr-chk-inspection-record.
 */
@Component({
  selector: 'ww-wo-steps',
  imports: [RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`:host{display:block;min-width:0} td{overflow-wrap:anywhere} .ww-wo-stepgroup{margin-top:var(--ww-s3)}`],
  template: `
    <section class="ww-card" aria-labelledby="wo-steps-title">
      <h2 id="wo-steps-title">{{ s.title }}</h2>
      @if (failed()) {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h3>{{ s.loadError }}</h3><div class="ww-actions"><button type="button" class="ww-btn" (click)="load()">{{ c.tryAgain }}</button></div></div></div>
      } @else if (data(); as d) {
        @if (!d.progress.total) {
          <p class="ww-muted">{{ s.none }}</p>
        } @else {
          <p><strong>{{ progress(d) }}</strong></p>
          @for (g of d.groups; track $index) {
            <div class="ww-wo-stepgroup">
              <h3>{{ groupName(g) }}</h3>
              <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ caption(g) }}</caption>
                <thead><tr><th scope="col">{{ s.colNo }}</th><th scope="col">{{ s.colStep }}</th><th scope="col">{{ s.colType }}</th><th scope="col">{{ s.colResult }}</th></tr></thead>
                <tbody>@for (st of g.steps; track st.id; let i = $index) {
                  <tr><td>{{ i + 1 }}</td><td>{{ st.label }}</td><td>{{ type(st.stepType) }}</td>
                    <td>{{ resultText(st) }}
                      @if (st.outOfTolerance) { <span class="ww-chip ww-chip--warning">{{ s.outside }}</span> }
                      @if (st.followUpWorkOrderId) { <a [routerLink]="['/work-orders', st.followUpWorkOrderId]">{{ s.followUp }}</a> }</td></tr>
                }</tbody></table></div>
            </div>
          }
          <p class="ww-hint">{{ s.recordedHere }}</p>
        }
      } @else {
        <div class="ww-loading" role="status">{{ c.loading }}</div>
      }
      @if (records().length) {
        <h3>{{ s.records }}</h3>
        <ul class="ww-list">
          @for (r of records(); track r.id) {
            <li><a [routerLink]="['/work-orders', workOrderId(), 'inspection', r.id]">{{ recordText(r) }}</a>@if (r.state === 'superseded') { <span class="ww-chip ww-chip--neutral">{{ s.superseded }}</span> }</li>
          }
        </ul>
      }
    </section>
  `,
})
export class WoSteps {
  readonly workOrderId = input.required<string>();
  readonly status = input.required<string>();
  readonly assets = input<WorkOrderAssetLine[]>([]);
  readonly zone = input('UTC');
  /** Changes when the order is reloaded (a transition), so the steps and records are read again. */
  readonly rowVersion = input<number>(0);
  readonly s = chk.steps;
  readonly c = chk.common;
  private readonly api = inject(Api);
  readonly data = signal<OrderSteps | null>(null);
  readonly failed = signal(false);
  readonly records = signal<InspectionRecordView[]>([]);

  constructor() {
    effect(() => {
      this.workOrderId();
      this.rowVersion();
      untracked(() => void this.load());
    });
  }

  progress = (d: OrderSteps) => progressText(d.progress.done, d.progress.total);
  type = (t: string) => stepTypeLabel(t);

  groupName(g: StepGroup): string {
    if (!g.workOrderAssetId && !g.assetId) return this.s.orderGroup;
    const a = this.assets().find((x) => x.lineId === g.workOrderAssetId || x.assetId === g.assetId);
    const tag = g.equipmentIdentifier ?? a?.tag ?? a?.shortCode ?? '';
    const name = g.assetName ?? a?.name ?? '';
    return `${tag} ${name}`.trim() || this.s.orderGroup;
  }

  caption = (g: StepGroup) => fmt(this.s.caption, { group: this.groupName(g) });

  resultText(st: OrderStep): string {
    if (st.result === 'skipped' && st.skipReason) return fmt(this.s.skippedWhy, { reason: st.skipReason });
    if (st.result === 'done' || st.result === 'passed' || st.result === 'failed') {
      const value = st.choiceValue ?? st.valueText ?? (st.valueNumber === null || st.valueNumber === undefined ? null : String(st.valueNumber));
      if (value) {
        const v = st.unit ? fmt(this.s.valueUnit, { value, unit: st.unit }) : value;
        return st.result === 'failed' ? fmt(this.s.failedValue, { value: v }) : v;
      }
    }
    return this.s.results[st.result] ?? st.result;
  }

  recordText = (r: InspectionRecordView) => fmt(this.s.recordLink, { when: zonedTime(r.occurredAt, this.zone()), result: inspectionResultLabel(r.result) });

  async load(): Promise<void> {
    const id = this.workOrderId();
    this.failed.set(false);
    try {
      this.data.set(await this.api.get<OrderSteps>(`/work-orders/${id}/steps`));
    } catch {
      this.failed.set(true);
    }
    if (RECORD_STATUSES.includes(this.status())) {
      try {
        this.records.set(itemsOf<InspectionRecordView>(await this.api.get<unknown>(`/work-orders/${id}/inspection-records`)));
      } catch {
        this.records.set([]);
      }
    } else this.records.set([]);
  }
}
