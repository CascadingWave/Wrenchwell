import { ChangeDetectionStrategy, Component, OnInit, inject, input, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { lbl } from '../../core/strings/labels';
import { StateBanner } from '../../shell/ui';
import { SortHeader, SortState } from '../../shell/table/sort';
import { ListFoot } from '../../shell/table/list-foot';
import { ExactPipe, FriendlyPipe } from '../../shell/when';
import { LabelPrintRow } from './models';

/**
 * The Labels section of scr-ast-asset-detail (AST-24): the asset's label print records, 'reprint recommended' when
 * the tag changed after the last print, and links to print or reprint on the label print screen.
 */
@Component({
  selector: 'ww-asset-labels',
  imports: [RouterLink, StateBanner, SortHeader, ListFoot, FriendlyPipe, ExactPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="ww-card" id="t-labels">
      <h2 id="t-labels-h" tabindex="-1">{{ s.title }}</h2>
      @if (!canView) {
        <p class="ww-muted">{{ s.notPermitted }}</p>
      } @else {
        <ww-state [error]="error()" [what]="p.what" [whatData]="p.whatData" (retry)="load()" />
        @if (rows(); as list) {
          @if (list.length) {
            @if (list[0].reprintRecommended) { <p><span class="ww-chip ww-chip--warning">{{ p.reprintRecommended }}</span> {{ s.reprintNote }}</p> }
            <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
              <thead><tr><th wwSort="printedAt" [state]="sort" [label]="p.printedAt"></th><th wwSort="by" [state]="sort" [label]="p.by"></th><th wwSort="format" [state]="sort" [label]="p.formatCol"></th><th wwSort="code" [state]="sort" [label]="p.code"></th>
                <th wwSort="tag" [state]="sort" [label]="p.tagAtPrint"></th><th scope="col">{{ p.reasonCol }}</th></tr></thead>
              <tbody>@for (r of sorted(list); track r.id) {
                <tr><td><time [attr.datetime]="r.printedAt" [title]="r.printedAt | exact">{{ r.printedAt | friendly }}</time></td><td>{{ r.printedBy }}</td><td>{{ r.formatName }}</td><td><span class="ww-mono">{{ r.codePrinted }}</span></td>
                  <td>{{ r.tagPrinted }} @if (r.reprintRecommended) { <span class="ww-chip ww-chip--warning">{{ p.reprintRecommended }}</span> }</td>
                  <td>{{ r.reprintReason ?? p.firstPrint }}</td></tr>
              }</tbody></table></div>
            <ww-list-foot [shown]="list.length" [total]="list.length" [noun]="p.recordsNoun" />
          } @else { <p class="ww-muted">{{ s.none }}</p> }
        }
      }
      @if (canPrint) {
        <div class="ww-actions">
          <a class="ww-btn" routerLink="/assets/labels" [queryParams]="{ assetIds: assetId() }">{{ rows()?.length ? s.reprintLabel : s.printLabel }}</a>
        </div>
      }
    </div>
  `,
})
export class AssetLabelsSection implements OnInit {
  readonly s = lbl.section;
  readonly p = lbl.print;
  readonly assetId = input.required<string>();
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  readonly canView = this.session.can('labels.view');
  readonly canPrint = this.session.can('labels.create');
  readonly rows = signal<LabelPrintRow[] | null>(null);
  readonly error = signal<ApiError | null>(null);

  async ngOnInit(): Promise<void> {
    if (this.canView) await this.load();
  }

  /** UX1 rule 9.3: loaded whole, sorted in the browser (Run 1 order, newest first, until a header is chosen). */
  readonly sort = new SortState('');
  sorted = (list: LabelPrintRow[]) => this.sort.apply(list, {
    printedAt: (r) => r.printedAt, by: (r) => r.printedBy, format: (r) => r.formatName, code: (r) => r.codePrinted, tag: (r) => r.tagPrinted,
  });

  async load(): Promise<void> {
    this.error.set(null);
    try {
      this.rows.set(await this.api.get<LabelPrintRow[]>(`/labels/assets/${this.assetId()}`));
    } catch (e) {
      this.error.set(e as ApiError);
    }
  }
}
