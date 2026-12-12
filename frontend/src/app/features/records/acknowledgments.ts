import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { pk } from '../../core/strings/pack-records';
import { StateBanner } from '../../shell/ui';
import { ListFoot } from '../../shell/table/list-foot';
import { EmptyState } from '../../shell/table/empty-state';
import { dateIn, itemsOf } from '../pack-records/pack-models';
import { RecordTypeView, periodText } from './common';

/** One acknowledgment of a retention period shorter than the source floor (GET /records/retention/acknowledgments; PEN-15-AC4). */
export interface AcknowledgmentRow {
  id: string;
  recordTypeId?: string;
  recordTypeCode: string;
  recordTypeName: string;
  floorValue: number;
  floorUnit: string;
  floorCitation?: string | null;
  setValue: number;
  setUnit: string;
  reason: string;
  acknowledgedBy: string;
  acknowledgedByName: string | null;
  acknowledgedAt: string;
  effectiveFrom: string | null;
  status?: string;
}

/** A CSV cell: quoted, and a leading formula character neutralised (a spreadsheet never runs a cell). */
function cell(v: string | number | null | undefined): string {
  let s = v === null || v === undefined ? '' : String(v);
  if (/^[=+\-@\t\r]/.test(s)) s = `'${s}`;
  return `"${s.replace(/"/g, '""')}"`;
}

/** scr-retention-acknowledgments (/admin/records/acknowledgments; PEN-15-AC4): type, floor, set period, who, why and when; Export list. */
@Component({
  selector: 'ww-retention-acknowledgments',
  imports: [RouterLink, StateBanner, ListFoot, EmptyState],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/records/retention">{{ s.crumb }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1>{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      <div class="ww-mainaction">
        @if (canExport) { <button type="button" class="ww-btn" [disabled]="!rows()?.length" (click)="exportList()">{{ s.exportList }}</button> }
        @else { <button type="button" class="ww-btn" disabled aria-describedby="ack-export-why">{{ s.exportList }}</button><span class="ww-mainaction-why" id="ack-export-why">{{ s.exportWhy }}</span> }
      </div>
    </div>
    <form class="ww-filters" role="search" [attr.aria-label]="s.filterLabel" (submit)="$event.preventDefault(); apply()">
      <div class="ww-field"><label for="ack-type">{{ s.recordType }} <span class="ww-req">{{ c.opt }}</span></label>
        <select class="ww-select" id="ack-type" name="recordType" (change)="type.set($any($event.target).value)"><option value="">{{ s.any }}</option>
          @for (t of types(); track t.id) { <option [value]="t.code" [selected]="type() === t.code">{{ t.name }}</option> }</select></div>
      <div class="ww-field"><label for="ack-from">{{ s.from }} <span class="ww-req">{{ c.opt }}</span></label>
        <input class="ww-input" id="ack-from" name="from" type="date" [value]="from()" (input)="from.set($any($event.target).value)" /></div>
      <div class="ww-field"><label for="ack-to">{{ s.to }} <span class="ww-req">{{ c.opt }}</span></label>
        <input class="ww-input" id="ack-to" name="to" type="date" [value]="to()" (input)="to.set($any($event.target).value)" /></div>
      <button class="ww-btn" type="submit">{{ s.apply }}</button>
    </form>
    <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
    @if (rows(); as list) {
      @if (list.length === 0) { <ww-empty-state [title]="s.empty" [body]="s.emptyBody" /> }
      @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.type }}</th><th scope="col">{{ s.floor }}</th><th scope="col">{{ s.set }}</th><th scope="col">{{ s.who }}</th>
            <th scope="col">{{ s.why }}</th><th scope="col">{{ s.when }}</th><th scope="col">{{ s.effective }}</th></tr></thead>
          <tbody>@for (a of list; track a.id) {
            <tr><td>{{ a.recordTypeName }}</td><td>{{ floor(a) }}</td><td>{{ set(a) }}</td><td>{{ a.acknowledgedByName ?? c.dash }}</td><td>{{ a.reason }}</td>
              <td><time [attr.datetime]="a.acknowledgedAt">{{ day(a.acknowledgedAt) }}</time></td><td>{{ a.effectiveFrom ?? c.dash }}</td></tr>
          }</tbody></table></div>
        <ww-list-foot [shown]="list.length" [total]="list.length" [noun]="s.noun" [showZone]="false" />
      }
    } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class AcknowledgmentsPage implements OnInit {
  readonly s = pk.acks;
  readonly c = pk.common;
  readonly session = inject(Session);
  private readonly api = inject(Api);
  readonly canExport = this.session.can('records.export');
  readonly types = signal<RecordTypeView[]>([]);
  readonly rows = signal<AcknowledgmentRow[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly type = signal('');
  readonly from = signal('');
  readonly to = signal('');
  private readonly zone = computed(() => this.session.me()?.organization.defaultTimeZone ?? 'UTC');
  floor = (a: AcknowledgmentRow) => periodText({ periodValue: a.floorValue, periodUnit: a.floorUnit });
  set = (a: AcknowledgmentRow) => periodText({ periodValue: a.setValue, periodUnit: a.setUnit });
  day = (v: string) => dateIn(v, this.zone());

  ngOnInit(): void {
    void this.load();
    void this.api.get<unknown>('/records/record-types').then((b) => this.types.set(itemsOf<RecordTypeView>(b)), () => undefined);
  }

  apply(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      this.rows.set(itemsOf<AcknowledgmentRow>(await this.api.get<unknown>('/records/retention/acknowledgments', { recordType: this.type(), from: this.from(), to: this.to() })));
    } catch (e) {
      this.error.set(e as ApiError);
      this.rows.set(null);
    }
  }

  /** The list as shown (the applied filters), written in the browser: no second derivation of any figure. */
  exportList(): void {
    const s = this.s;
    const lines = [[s.type, s.floor, s.set, s.who, s.why, s.when, s.effective].map(cell).join(',')];
    for (const a of this.rows() ?? []) lines.push([a.recordTypeName, this.floor(a), this.set(a), a.acknowledgedByName, a.reason, this.day(a.acknowledgedAt), a.effectiveFrom].map(cell).join(','));
    const url = URL.createObjectURL(new Blob([lines.join('\r\n') + '\r\n'], { type: 'text/csv;charset=utf-8' }));
    const link = document.createElement('a');
    link.href = url;
    link.download = s.fileName;
    link.click();
    setTimeout(() => URL.revokeObjectURL(url), 0);
  }
}
