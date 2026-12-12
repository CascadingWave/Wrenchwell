import { HttpClient } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { flt } from '../../core/strings/fleet';
import { flt4 } from '../../core/strings/fleet-r4';
import { StateBanner } from '../../shell/ui';
import { EmptyState } from '../../shell/table/empty-state';
import { downloadCsv } from '../scheduling/pm-csv';
import { FleetNav } from './fleet-pages';

/** One column of a pack report run (the server's column list). */
interface RunColumn { key: string; label: string; type?: string }

/** GET /reports/compliance/{code}: the run of a pack report definition. */
interface ReportRun { columns: RunColumn[]; rows: Record<string, unknown>[]; total?: number }

/** The text of a cell: an empty value is "Not set up" for a board column, a dash otherwise; true and false read Yes and No. */
export function cellText(v: unknown, notSetUp: string): string {
  if (v === null || v === undefined || v === '') return notSetUp;
  if (v === true) return flt.common.yes;
  if (v === false) return flt.common.no;
  return String(v);
}

/**
 * Run 13 R4 (FLT-52; spec R4 section 6): scr-flt-board (/fleet/board, reports.view). The fleet board: the pack report definition the route's
 * data names (reportCode), run live for the person's sites; one row per vehicle with its tag (opening the asset record), its maintained site and
 * one cell per column the pack declares. A column without a value reads "Not set up", never 0. Export writes the server's CSV. Facts only.
 */
@Component({
  selector: 'ww-fleet-board',
  imports: [RouterLink, StateBanner, EmptyState, FleetNav],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      <div class="ww-actions"><button type="button" class="ww-btn" (click)="exportCsv()" [disabled]="!rows()?.length">{{ s.export }}</button></div></div>
    <ww-fleet-nav />
    <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
    @if (rows(); as list) {
      @if (!list.length) { <ww-empty-state [title]="s.empty" [body]="s.emptyBody" /> }
      @else {
        <p class="ww-hint" role="status">{{ countLine(list.length) }}</p>
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table" data-testid="fleet-board"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr>@for (col of columns(); track col.key) { <th scope="col">{{ col.label }}</th> }</tr></thead>
          <tbody>@for (r of list; track $index) {
            <tr [attr.data-vehicle]="r['vehicle']">
              @for (col of columns(); track col.key) {
                @if (col.key === 'vehicle') { <td><a class="ww-rec" [routerLink]="['/assets', r['id']]">{{ r['vehicle'] }}</a></td> }
                @else { <td>{{ cell(r[col.key]) }}</td> }
              }
            </tr>
          }</tbody></table></div>
        <p class="ww-hint">{{ s.footer }}</p>
      }
    } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class FleetBoardPage implements OnInit {
  readonly s = flt4.board;
  readonly c = flt.common;
  private readonly api = inject(Api);
  private readonly http = inject(HttpClient);
  private readonly route = inject(ActivatedRoute);
  private readonly code = (this.route.snapshot.data['reportCode'] as string | undefined) ?? '';
  readonly run = signal<ReportRun | null>(null);
  readonly rows = computed(() => this.run()?.rows ?? null);
  readonly columns = computed(() => this.run()?.columns ?? []);
  readonly error = signal<ApiError | null>(null);
  countLine = (n: number) => fmt(flt4.board.count, { n });
  cell = (v: unknown) => cellText(v, flt4.board.notSetUp);

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    this.run.set(null);
    try {
      this.run.set(await this.api.get<ReportRun>(`/reports/compliance/${this.code}`, { page: 1, pageSize: 200 }));
    } catch (x) {
      this.error.set(x as ApiError);
    }
  }

  async exportCsv(): Promise<void> {
    await downloadCsv(this.http, `/reports/${this.code}/export.csv`, {}, `${this.code}.csv`);
  }
}

/**
 * Run 13 R4 (FLT-51; spec R4 section 6): scr-flt-files-in-retention (/fleet/files-in-retention, reports.view). The disposed vehicles' records
 * still kept, per record type: the count, the earliest review date, the files on legal hold and the state in words; read only, no purge here.
 */
@Component({
  selector: 'ww-fleet-files-in-retention',
  imports: [RouterLink, StateBanner, EmptyState, FleetNav],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    <ww-fleet-nav />
    <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
    @if (rows(); as list) {
      @if (!list.length) { <ww-empty-state [title]="s.empty" [body]="s.emptyBody" /> }
      @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table" data-testid="fleet-files"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.vehicle }}</th><th scope="col">{{ s.disposed }}</th><th scope="col">{{ s.type }}</th><th scope="col">{{ s.count }}</th>
            <th scope="col">{{ s.review }}</th><th scope="col">{{ s.hold }}</th><th scope="col">{{ s.state }}</th></tr></thead>
          <tbody>@for (r of list; track $index) {
            <tr><td><a class="ww-rec" [routerLink]="['/assets', r['id']]">{{ r['vehicle'] }}</a></td><td>{{ text(r['disposal_date']) }}</td><td>{{ text(r['record_type_name']) }}</td>
              <td class="ww-num">{{ text(r['count']) }}</td><td>{{ text(r['earliest_review_date']) }}</td><td class="ww-num">{{ text(r['on_hold']) }}</td><td>{{ text(r['state']) }}</td></tr>
          }</tbody></table></div>
      }
    } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class FleetFilesInRetentionPage implements OnInit {
  readonly s = flt4.files;
  readonly c = flt.common;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly code = (this.route.snapshot.data['reportCode'] as string | undefined) ?? '';
  readonly rows = signal<Record<string, unknown>[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  text = (v: unknown) => cellText(v, flt.common.dash);

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    this.rows.set(null);
    try {
      this.rows.set((await this.api.get<ReportRun>(`/reports/compliance/${this.code}`, { page: 1, pageSize: 200 }))?.rows ?? []);
    } catch (x) {
      this.error.set(x as ApiError);
    }
  }
}
