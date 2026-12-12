import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { fmt } from '../../core/i18n';
import { BarChart, BarChartBar } from './charts/bar-chart';
import { ReportColumn, ReportRun } from './reports-models';
import { cellText, countText } from './reports-r3';
import { rpt } from './reports-strings';

const NUMERIC = new Set(['int', 'num', 'number', 'usd', 'money', 'percent', 'hours', 'days']);

/**
 * Run 6 R3b the result of a report run (viewer, print view, builder, saved report): exactly the SERVER's columns (a cost column the viewer may
 * not see is absent, never a blank or 0 column) and rows in the server's order, the server's notice verbatim, the empty text, and the row cap
 * line ("Showing the first N of M rows"). A grouped result with one figure column also draws a hand-written bar chart above the table.
 */
@Component({
  selector: 'ww-rpt-result',
  imports: [BarChart],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`:host{display:block;min-width:0}td{overflow-wrap:anywhere}`],
  template: `
    @let r = run();
    @if (r.notice) { <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span><div><p>{{ r.notice }}</p></div></div> }
    @if (capText(); as t) { <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span><div><p>{{ t }}</p></div></div> }
    @if (!r.rows.length) {
      <div class="ww-empty"><h2>{{ r.emptyText ?? c.noData }}</h2></div>
    } @else {
      @if (bars(); as b) { <ww-bar-chart [bars]="b" [label]="chartLabel()" [format]="fmtNumber" /> }
      <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ r.title }}</caption>
        <thead><tr>@for (col of r.columns; track col.key) { <th scope="col" [class.ww-r]="numeric(col)">{{ col.label }}</th> }</tr></thead>
        <tbody>@for (row of r.rows; track $index) {
          <tr>@for (col of r.columns; track col.key) { <td [class.ww-r]="numeric(col)">{{ cell(row, col) }}&ngsp;</td> }</tr>
        }</tbody></table></div>
      <p class="ww-hint">{{ rowsText() }}</p>
    }
  `,
})
export class ReportResult {
  readonly s = rpt.viewer;
  readonly c = rpt.common;
  readonly run = input.required<ReportRun>();
  /** The print view prints its own cap line when the server's print notice is absent. */
  readonly printCap = input<number | null>(null);

  numeric = (col: ReportColumn) => NUMERIC.has(col.type);
  cell = (row: Record<string, unknown>, col: ReportColumn) => cellText(row[col.key]);
  fmtNumber = (v: number) => new Intl.NumberFormat('en-US', { maximumFractionDigits: 2 }).format(v);

  readonly capText = computed(() => {
    const r = this.run();
    const cap = this.printCap();
    if (cap !== null) {
      if (r.notice || r.total <= r.rows.length) return null;
      return fmt(this.s.printCap, { shown: countText(Math.min(cap, r.rows.length)), total: countText(r.total) });
    }
    if (!r.truncated) return null;
    return fmt(this.s.truncated, { shown: countText(Math.min(r.maxRows, r.total)), total: countText(r.total) });
  });

  readonly rowsText = computed(() => fmt(this.s.count, { count: countText(this.run().total) }));
  readonly chartLabel = computed(() => fmt(this.s.chart, { title: this.run().title }));

  /** A grouped result (one label column and one figure column, at most 30 rows) as bars. */
  readonly bars = computed<BarChartBar[] | null>(() => {
    const r = this.run();
    if (r.columns.length !== 2 || r.rows.length < 2 || r.rows.length > 30 || this.printCap() !== null) return null;
    const [a, b] = r.columns;
    if (this.numeric(a) || !this.numeric(b)) return null;
    return r.rows.map((row) => ({ label: cellText(row[a.key]), value: typeof row[b.key] === 'number' ? (row[b.key] as number) : null }));
  });
}
