import { ChangeDetectionStrategy, Component, effect, inject, input, signal } from '@angular/core';
import { Api } from '../../core/api';
import { fmt } from '../../core/i18n';
import { s6 } from '../../core/strings/safety-r6';

/** Run 12 R6 (SAF-64, K-SDS4): one hazardous part line of the order's safety data sheet section. */
export interface SdsPanelItem {
  partLineId: string;
  partId: string;
  description: string;
  sheetId: string | null;
  revisionLabel: string | null;
  receivedOn: string | null;
  noSheetText: string | null;
}

/**
 * Run 12 R6 (SAF-64 AC1, AC2; K-SDS4, K-SDS5; F548, F919): the safety data sheet section of the work order safety panel. GET
 * /work-orders/{id}/safety/sds (work_orders.view at the order's site) lists the CURRENT sheet of each hazardous part line with its revision
 * and date received, or the server's "No safety data sheet on file for this chemical" (verbatim; the order can still be started). The sheet
 * opens through GET /work-orders/{id}/safety/sds/{attId}/content (one access row per read, written by the server before the bytes). The
 * section is not drawn when the read is refused or the order has no hazardous part (nothing to show, never an error on the panel).
 */
@Component({
  selector: 'ww-wo-sds',
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`:host{display:block;min-width:0}.ww-sds-list{list-style:none;margin:0 0 var(--ww-s3);padding:0}
    .ww-sds-list li{padding:var(--ww-s1) 0;overflow-wrap:anywhere}`],
  template: `
    @if (items(); as list) {
      @if (list.length) {
        <section aria-labelledby="sds-title" data-testid="wo-sds">
          <h3 id="sds-title">{{ s.panelTitle }}</h3>
          <p class="ww-hint">{{ s.panelIntro }}</p>
          <ul class="ww-sds-list">
            @for (i of list; track i.partLineId) {
              <li><strong>{{ i.description }}</strong>:
                @if (i.sheetId) {
                  <a [href]="sheetUrl(i)" target="_blank" rel="noopener" [attr.aria-label]="openName(i)">{{ s.openSheet }}</a>
                  <span class="ww-hint"> {{ line(i) }}</span>
                } @else { <span class="ww-chip ww-chip--warning">{{ i.noSheetText }}</span> }
              </li>
            }
          </ul>
        </section>
      }
    }
  `,
})
export class WoSdsSection {
  readonly workOrderId = input.required<string>();
  readonly s = s6.sds;
  private readonly api = inject(Api);
  readonly items = signal<SdsPanelItem[] | null>(null);
  sheetUrl = (i: SdsPanelItem) => `/api/v1/work-orders/${encodeURIComponent(this.workOrderId())}/safety/sds/${encodeURIComponent(i.sheetId ?? '')}/content`;
  openName = (i: SdsPanelItem) => fmt(s6.sds.openSheetName, { part: i.description });
  line = (i: SdsPanelItem) => (i.revisionLabel ? fmt(i.receivedOn ? s6.sds.sheetLine : s6.sds.sheetLineNoDate, { rev: i.revisionLabel, date: i.receivedOn ?? '' }) : '');

  constructor() {
    effect(() => void this.load(this.workOrderId()));
  }

  private async load(id: string): Promise<void> {
    try {
      const v = await this.api.get<{ items?: SdsPanelItem[] }>(`/work-orders/${encodeURIComponent(id)}/safety/sds`);
      if (id === this.workOrderId()) this.items.set(Array.isArray(v?.items) ? v.items : []);
    } catch {
      if (id === this.workOrderId()) this.items.set([]);
    }
  }
}
