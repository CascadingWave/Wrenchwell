import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { MatDialog } from '@angular/material/dialog';
import { firstValueFrom } from 'rxjs';
import { Api, ApiError } from '../../core/api';
import { en, fmt } from '../../core/i18n';
import { ast } from '../../core/strings/assets';
import { mtr } from '../../core/strings/meters';
import { StateBanner } from '../../shell/ui';
import { whenIn } from '../records/common';
import { ActionDialogData, AssetActionDialog, DialogValues } from '../assets/dialogs';
import { localInZone, sortQuery, uuidv7 } from '../assets/models';
import {
  DailyPage, MeterDetail, ReadingPage, ReadingResult, ReadingRow, change, correctDialog, isoOf, num, parseNumber, readingErrors, reasonDialog, retireMeterDialog,
} from './models';
import { readingDone } from './meters-section';
import { SortHeader, SortState } from '../../shell/table/sort';
import { StatusBadge } from '../../shell/table/status-badge';
import { ListFoot } from '../../shell/table/list-foot';
import { EmptyState } from '../../shell/table/empty-state';
import { FilterChip, FilterChips } from '../../shell/table/filter-chips';
import { SavedFilters } from '../../shell/table/saved-filters';
import { FriendlyPipe } from '../../shell/when';
import { Saved } from '../../shell/feedback';

/**
 * The meter history screen (AST-22 "history", PLT-34): no mockup of its own, so it follows the nearest existing screen
 * (scr-ast-timeline: breadcrumb, page head, filter bar, cards with tables, paginator). A summary of the meter and its
 * epochs, the entry form (one idempotency key per form until it saves), daily totals of counted readings in the site
 * time zone, and every reading as recorded with its state; a reading is corrected or given a reason, never edited or
 * deleted. Tables only (no chart). Both lists are paged by the server.
 */
@Component({
  selector: 'ww-meter-history',
  imports: [FormsModule, RouterLink, StateBanner, SortHeader, StatusBadge, ListFoot, EmptyState, FilterChips, SavedFilters, FriendlyPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/assets">{{ ast.list.title }}</a></li>
      <li><a [routerLink]="['/assets', assetId]" fragment="t-meters">{{ detail()?.assetLabel ?? assetId }}</a></li>
      <li aria-current="page">{{ h.crumb }}</li></ol></nav>
    @if (loadError()?.kind === 'not-found') {
      <div class="ww-empty"><h1 id="page-h" tabindex="-1">{{ notFound }}</h1><p>{{ ast.common.notFoundBody }}</p><a class="ww-btn" routerLink="/assets">{{ ast.common.backToAssets }}</a></div>
    } @else {
      <ww-state [error]="loadError()" [what]="h.what" [whatData]="h.whatData" (retry)="loadAll()" />
      @if (!detail() && !loadError()) { <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ h.loading }}</div></div> }
      @if (detail(); as d) {
        <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ title(d) }}</h1><p class="ww-sub">{{ h.intro }}</p><p class="ww-hint">{{ zoneNote(d) }}</p></div>
          @if (d.permissions.canEdit && d.meter.status !== 'retired') { <div class="ww-actions"><button type="button" class="ww-btn ww-btn--danger" (click)="retire(d)">{{ h.retire }}</button></div> }
        </div>
        @if (notice()) { <div class="ww-banner ww-banner--success" role="status"><div><p>{{ notice() }}</p></div></div> }

        <div class="ww-card"><h2>{{ h.summary }}</h2>
          <dl class="ww-kv">
            <dt>{{ h.current }}</dt><dd><span class="ww-num" data-testid="current-value">{{ d.meter.current ? num(d.meter.current.value) + ' ' + d.meter.unitLabel : h.noCurrent }}</span></dd>
            <dt>{{ h.lifetime }}</dt><dd><span class="ww-num">{{ d.meter.current ? num(d.meter.current.lifetimeValue) : '-' }}</span></dd>
            <dt>{{ h.kind }}</dt><dd>{{ kindLabel(d.meter.kind) }}</dd>
            <dt>{{ h.unit }}</dt><dd>{{ d.meter.unitLabel }}</dd>
            <dt>{{ h.source }}</dt><dd>{{ sourceLabel(d.meter.source) }}</dd>
            <dt>{{ h.rollover }}</dt><dd>{{ d.meter.rolloverValue === null ? '-' : num(d.meter.rolloverValue) }}</dd>
            <dt>{{ h.status }}</dt><dd>{{ d.meter.status === 'retired' ? mtr.section.retired : (d.meter.needsReasonCount ? needsText(d) : en.rec.dash) }}</dd>
            <dt>{{ h.epochs }}</dt><dd><ul class="ww-plain">@for (e of d.epochs; track e.epochNo) { <li>{{ epochText(e, d) }}</li> }</ul></dd>
          </dl>
        </div>

        @if (d.meter.status === 'retired') {
          <p class="ww-hint">{{ h.retiredNote }}</p>
        } @else if (d.permissions.canRecord) {
          <div class="ww-card"><h2 id="entry-h">{{ h.entryTitle }}</h2>
            <ww-state [error]="entryError()" [what]="'change'" [retryable]="false" />
            <form data-ww-form="meter-history-submit" class="ww-form" [attr.aria-labelledby]="'entry-h'" (ngSubmit)="submit(d)" novalidate>
              <div class="ww-field" [class.is-invalid]="!!e()['value']"><label for="r-value">{{ valueLabel(d) }} <span class="ww-req">{{ ast.common.req }}</span></label>
                <input class="ww-input" id="r-value" name="value" type="text" inputmode="decimal" maxlength="30" [(ngModel)]="form.value" aria-describedby="r-value-e" [attr.aria-invalid]="!!e()['value']" />
                @if (e()['value']) { <span class="ww-error" id="r-value-e" role="alert">{{ e()['value'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="!!e()['observedAt']"><label for="r-at">{{ observedLabel(d) }} <span class="ww-req">{{ ast.common.req }}</span></label>
                <input class="ww-input" id="r-at" name="observedAt" type="datetime-local" [(ngModel)]="form.observedAt" aria-describedby="r-at-h r-at-e" [attr.aria-invalid]="!!e()['observedAt']" />
                <span class="ww-hint" id="r-at-h">{{ mtr.dlg.observedHint }}</span>
                @if (e()['observedAt']) { <span class="ww-error" id="r-at-e" role="alert">{{ e()['observedAt'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="!!e()['note']"><label for="r-note">{{ mtr.dlg.note }} <span class="ww-req">{{ ast.common.opt }}</span></label>
                <textarea class="ww-textarea" id="r-note" name="note" maxlength="450" [(ngModel)]="form.note" aria-describedby="r-note-e"></textarea>
                @if (e()['note']) { <span class="ww-error" id="r-note-e" role="alert">{{ e()['note'] }}</span> }</div>
              <div class="ww-actions"><button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ mtr.dlg.enterConfirm }}</button></div>
            </form>
          </div>
        } @else {
          <p class="ww-hint">{{ h.readOnly }}</p>
        }

        <form class="ww-filters" role="search" [attr.aria-label]="h.filterLabel" (ngSubmit)="applyFilter()">
          <div class="ww-field" [class.is-invalid]="!!dateError()"><label for="m-from">{{ h.from }} <span class="ww-req">{{ ast.common.opt }}</span></label>
            <input class="ww-input" id="m-from" name="from" type="date" [(ngModel)]="filter.from" /></div>
          <div class="ww-field" [class.is-invalid]="!!dateError()"><label for="m-to">{{ h.to }} <span class="ww-req">{{ ast.common.opt }}</span></label>
            <input class="ww-input" id="m-to" name="to" type="date" [(ngModel)]="filter.to" aria-describedby="m-to-e" [attr.aria-invalid]="!!dateError()" />
            @if (dateError()) { <span class="ww-error" id="m-to-e" role="alert">{{ dateError() }}</span> }</div>
          <button class="ww-btn" type="submit">{{ ast.common.apply }}</button>
          <ww-saved-filters listId="meter-readings" [current]="filtersAsRecord()" (apply)="applySaved($event)" />
        </form>
        <ww-filter-chips [chips]="chips()" (remove)="clearOne($event)" (clearAll)="clearAll()" />

        <div class="ww-card"><h2>{{ h.dailyTitle }}</h2>
          @if (daily(); as dp) {
            @if (dp.items.length === 0) { <p class="ww-muted">{{ h.noDaily }}</p> } @else {
              <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ h.dailyCaption }}</caption>
                <thead><tr><th wwSort="day" [state]="dailySort" [label]="dayLabel(d)" (sorted)="dailyPage(1)"></th><th wwSort="readings" [state]="dailySort" [label]="h.readings" (sorted)="dailyPage(1)"></th>
                  @if (d.meter.kind === 'cumulative') { <th wwSort="usage" [state]="dailySort" [label]="h.usage" (sorted)="dailyPage(1)"></th><th scope="col">{{ h.last }}</th><th scope="col">{{ h.life }}</th> }
                  @else { <th wwSort="min" [state]="dailySort" [label]="h.min" (sorted)="dailyPage(1)"></th><th wwSort="max" [state]="dailySort" [label]="h.max" (sorted)="dailyPage(1)"></th><th scope="col">{{ h.avg }}</th><th scope="col">{{ h.last }}</th> }</tr></thead>
                <tbody>@for (r of dp.items; track r.day) {
                  <tr><td>{{ r.day }}</td><td>{{ r.readings }}</td>
                    @if (d.meter.kind === 'cumulative') { <td class="ww-num">{{ change(r.usage) }}</td><td class="ww-num">{{ num(r.last) }}</td><td class="ww-num">{{ num(r.lastLifetime) }}</td> }
                    @else { <td class="ww-num">{{ num(r.min) }}</td><td class="ww-num">{{ num(r.max) }}</td><td class="ww-num">{{ num(r.average) }}</td><td class="ww-num">{{ num(r.last) }}</td> }</tr>
                }</tbody></table></div>
              <ww-list-foot [shown]="dp.items.length" [total]="dp.total" [noun]="h.dailyNoun" [filtered]="chips().length > 0" [showZone]="false">
              <div class="ww-paginator"><span>{{ pageText(dp.pageNumber) }} ({{ daysText(dp.total) }})</span>
                <button type="button" class="ww-btn ww-btn-sm" [disabled]="dp.pageNumber <= 1" (click)="dailyPage(dp.pageNumber - 1)">{{ ast.common.previous }}</button>
                <button type="button" class="ww-btn ww-btn-sm" [disabled]="dp.pageNumber * dp.pageSize >= dp.total" (click)="dailyPage(dp.pageNumber + 1)">{{ ast.common.next }}</button></div></ww-list-foot>
            }
          }
        </div>

        <div class="ww-card" id="m-readings"><h2 id="m-readings-h" tabindex="-1">{{ h.readingsTitle }}</h2>
          @if (readings(); as rp) {
            @if (rp.items.length === 0 && chips().length) {
              <ww-empty-state [title]="h.noResults" [body]="h.noResultsBody"><button type="button" class="ww-btn" (click)="clearAll()">{{ ast.common.clearAll }}</button></ww-empty-state>
            } @else if (rp.items.length === 0) { <ww-empty-state [title]="h.noReadings" [body]="h.noReadingsBody" /> } @else {
              <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ h.readingsCaption }}</caption>
                <thead><tr><th wwSort="observedAt" [state]="readSort" [label]="observedCol(d)" (sorted)="readingsPage(1)"></th><th wwSort="value" [state]="readSort" [label]="h.value" (sorted)="readingsPage(1)"></th><th scope="col">{{ h.change }}</th><th scope="col">{{ h.lifetime }}</th>
                  <th wwSort="source" [state]="readSort" [label]="h.source" (sorted)="readingsPage(1)"></th><th scope="col">{{ h.epoch }}</th><th scope="col">{{ h.state }}</th><th scope="col">{{ h.by }}</th>
                  @if (d.permissions.canEdit && d.meter.status !== 'retired') { <th scope="col">{{ h.actions }}</th> }</tr></thead>
                <tbody>@for (r of rp.items; track r.id) {
                  <tr [class.ww-muted]="r.superseded">
                    <td><time [attr.datetime]="r.observedAt" [title]="when(r.observedAt, d)">{{ r.observedAt | friendly }}</time></td><td class="ww-num">{{ num(r.value) }}</td><td class="ww-num">{{ change(r.delta) }}</td><td class="ww-num">{{ num(r.lifetimeValue) }}</td>
                    <td>{{ sourceLabel(r.source) }}</td><td>{{ r.epochNo }}</td>
                    <td>@if (r.superseded) { <ww-status-badge [label]="h.superseded" tone="neutral" /> }
                        @else if (r.needsReason) { <ww-status-badge [label]="h.needsReason" tone="warning" /> <span class="ww-hint">{{ flagText(r) }}</span> }
                        @else { <ww-status-badge [label]="h.counted" tone="success" /> }
                        @if (r.supersedesReadingId && r.flagReason) { <span class="ww-hint">{{ supersedesText(r) }}</span> }</td>
                    <td>{{ r.recordedByName ?? '-' }}</td>
                    @if (d.permissions.canEdit && d.meter.status !== 'retired') {
                      <td>@if (!r.superseded) {
                        @if (r.needsReason) { <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="reasonLabel(r, d)" (click)="giveReason(d, r)">{{ h.reason }}</button> }
                        <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="correctLabel(r, d)" (click)="correct(d, r)">{{ h.correct }}</button>
                      }</td>
                    }
                  </tr>
                }</tbody></table></div>
              <ww-list-foot [shown]="rp.items.length" [total]="rp.total" [noun]="h.noun" [filtered]="chips().length > 0" [showZone]="false">
              <div class="ww-paginator"><span>{{ pageText(rp.pageNumber) }} ({{ totalText(rp.total) }})</span>
                <button type="button" class="ww-btn ww-btn-sm" [disabled]="rp.pageNumber <= 1" (click)="readingsPage(rp.pageNumber - 1)">{{ ast.common.previous }}</button>
                <button type="button" class="ww-btn ww-btn-sm" [disabled]="rp.pageNumber * rp.pageSize >= rp.total" (click)="readingsPage(rp.pageNumber + 1)">{{ ast.common.next }}</button></div></ww-list-foot>
            }
          }
        </div>
      }
    }
  `,
})
export class MeterHistoryPage implements OnInit {
  readonly ast = ast;
  readonly mtr = mtr;
  readonly en = en;
  readonly h = mtr.history;
  readonly notFound = en.common.notFound;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly dialog = inject(MatDialog);
  private readonly saved = inject(Saved);
  /** UX1 rule 9.3: both lists are paged by the server and sorted there (contract E), newest first by default. */
  readonly readSort = new SortState('observedAt', 'desc');
  readonly dailySort = new SortState('day', 'desc');
  /** UX1 rule 9.6: the applied date range as chips. */
  readonly appliedRange = signal<{ from: string; to: string }>({ from: '', to: '' });
  chips = (): FilterChip[] => {
    const a = this.appliedRange();
    const out: FilterChip[] = [];
    if (a.from) out.push({ key: 'from', label: fmt(ast.timeline.chipFrom, { value: a.from }) });
    if (a.to) out.push({ key: 'to', label: fmt(ast.timeline.chipTo, { value: a.to }) });
    return out;
  };
  filtersAsRecord = (): Record<string, string> => {
    const out: Record<string, string> = {};
    if (this.applied.from) out['from'] = this.applied.from;
    if (this.applied.to) out['to'] = this.applied.to;
    return out;
  };
  readonly detail = signal<MeterDetail | null>(null);
  readonly readings = signal<ReadingPage | null>(null);
  readonly daily = signal<DailyPage | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly entryError = signal<ApiError | null>(null);
  readonly e = signal<Record<string, string>>({});
  readonly notice = signal<string | null>(null);
  readonly busy = signal(false);
  readonly dateError = signal<string | null>(null);
  assetId = '';
  meterId = '';
  form: { value: string; observedAt: string; note: string } = { value: '', observedAt: '', note: '' };
  filter = { from: '', to: '' };
  private applied = { from: '', to: '' };
  private key = '';

  num = num;
  change = change;
  sourceLabel = (src: string) => mtr.sources[src] ?? src;
  kindLabel = (k: string) => mtr.kindShort[k] ?? k;
  title = (d: MeterDetail) => fmt(this.h.title, { name: d.meter.name });
  zoneNote = (d: MeterDetail) => fmt(ast.common.zoneNote, { zone: d.timeZone });
  needsText = (d: MeterDetail) => fmt(mtr.section.needsReasonCount, { count: d.meter.needsReasonCount });
  valueLabel = (d: MeterDetail) => fmt(mtr.dlg.value, { unit: d.meter.unitLabel });
  observedLabel = (d: MeterDetail) => fmt(mtr.dlg.observedAt, { zone: d.timeZone });
  dayLabel = (d: MeterDetail) => fmt(this.h.day, { zone: d.timeZone });
  observedCol = (d: MeterDetail) => fmt(this.h.observed, { zone: d.timeZone });
  when = (v: string, d: MeterDetail) => whenIn(v, d.timeZone);
  flagText = (r: ReadingRow) => r.flags.filter((f) => f !== 'future_time').map((f) => mtr.flags[f] ?? f).join(', ');
  supersedesText = (r: ReadingRow) => fmt(this.h.supersedes, { reason: r.flagReason ?? '' });
  pageText = (n: number) => fmt(ast.common.page, { page: n });
  totalText = (n: number) => fmt(this.h.total, { total: n });
  daysText = (n: number) => fmt(this.h.days, { total: n });
  correctLabel = (r: ReadingRow, d: MeterDetail) => fmt(this.h.correctNamed, { value: num(r.value), time: this.when(r.observedAt, d) });
  reasonLabel = (r: ReadingRow, d: MeterDetail) => fmt(this.h.reasonNamed, { value: num(r.value), time: this.when(r.observedAt, d) });
  epochText = (ep: MeterDetail['epochs'][number], d: MeterDetail) => fmt(this.h.epochRow, {
    n: ep.epochNo, reason: this.h.epochReasons[ep.reason] ?? ep.reason, from: this.when(ep.startedAt, d), to: ep.endedAt ? fmt(this.h.epochTo, { to: this.when(ep.endedAt, d) }) : '',
  });

  ngOnInit(): void {
    this.route.paramMap.subscribe((p) => {
      this.assetId = p.get('id') ?? '';
      this.meterId = p.get('meterId') ?? '';
      void this.loadAll();
    });
  }

  async loadAll(): Promise<void> {
    this.loadError.set(null);
    try {
      const d = await this.api.get<MeterDetail>(`/meters/${this.meterId}`);
      this.detail.set(d);
      if (!this.key) this.resetForm(d);
      await Promise.all([this.loadReadings(1), this.loadDaily(1)]);
    } catch (x) {
      this.detail.set(null);
      this.loadError.set(x as ApiError);
    }
  }

  async loadReadings(page: number): Promise<void> {
    this.readings.set(await this.api.get<ReadingPage>(`/meters/${this.meterId}/readings`, { from: this.applied.from || null, to: this.applied.to || null, page, pageSize: 50, ...sortQuery(this.readSort, 'observedAt', 'desc') }));
  }

  async loadDaily(page: number): Promise<void> {
    this.daily.set(await this.api.get<DailyPage>(`/meters/${this.meterId}/daily`, { from: this.applied.from || null, to: this.applied.to || null, page, pageSize: 31, ...sortQuery(this.dailySort, 'day', 'desc') }));
  }

  readingsPage(n: number): void { void this.loadReadings(n).catch((x) => this.loadError.set(x as ApiError)); }

  dailyPage(n: number): void { void this.loadDaily(n).catch((x) => this.loadError.set(x as ApiError)); }

  applyFilter(): void {
    this.dateError.set(this.filter.from && this.filter.to && this.filter.to < this.filter.from ? this.h.dateOrder : null);
    if (this.dateError()) {
      setTimeout(() => document.getElementById('m-to')?.focus());
      return;
    }
    this.applied = { ...this.filter };
    this.appliedRange.set({ ...this.applied });
    void Promise.all([this.loadReadings(1), this.loadDaily(1)]).catch((x) => this.loadError.set(x as ApiError));
  }

  applySaved(r: Record<string, string>): void {
    this.filter = { from: r['from'] ?? '', to: r['to'] ?? '' };
    this.applyFilter();
  }

  clearOne(key: string): void {
    if (key === 'from') this.filter.from = '';
    if (key === 'to') this.filter.to = '';
    this.applyFilter();
  }

  clearAll(): void {
    this.filter = { from: '', to: '' };
    this.applyFilter();
  }

  async submit(d: MeterDetail): Promise<void> {
    this.notice.set(null);
    this.entryError.set(null);
    const values: DialogValues = { value: this.form.value, observedAt: this.form.observedAt, note: this.form.note };
    const errors = readingErrors(values, d.meter, d.timeZone);
    this.e.set(errors);
    if (Object.keys(errors).length) return this.focusError();
    this.busy.set(true);
    try {
      const r = await this.api.post<ReadingResult>(`/meters/${this.meterId}/readings`, {
        value: parseNumber(this.form.value), observedAt: isoOf(this.form.observedAt, d.timeZone), sourceRef: this.key, note: this.form.note.trim() || null,
        clientTime: new Date().toISOString(), deviceId: null,
      });
      this.key = '';
      // UX1 rule 9.10: the toast confirms what was saved; the Run 1 inline confirmation stays (Run 1 E2E asserts its text)
      this.saved.saved(fmt(this.h.savedToast, { value: this.form.value.trim(), unit: d.meter.unitLabel }));
      await this.loadAll();
      this.notice.set(readingDone(r));
      setTimeout(() => document.getElementById('page-h')?.focus());
    } catch (x) {
      const err = x as ApiError;
      const fields = err instanceof ApiError && err.kind === 'validation' ? err.fieldErrors() : {};
      if (Object.keys(fields).length) {
        this.e.set(fields);
        this.focusError();
      } else this.entryError.set(err);
    } finally {
      this.busy.set(false);
    }
  }

  correct(d: MeterDetail, r: ReadingRow): void { void this.open(correctDialog(d.meter, r), this.h.saved); }

  giveReason(d: MeterDetail, r: ReadingRow): void { void this.open(reasonDialog(d.meter, r.id, r.value), mtr.section.reasonSaved); }

  retire(d: MeterDetail): void { void this.open(retireMeterDialog(d.meter), mtr.section.retired); }

  private async open(data: ActionDialogData, done: string): Promise<void> {
    this.notice.set(null);
    const result = await firstValueFrom(this.dialog.open(AssetActionDialog, { data, width: '560px', autoFocus: 'first-tabbable', restoreFocus: true }).afterClosed());
    if (!result) return;
    await this.loadAll();
    this.notice.set(done);
  }

  private resetForm(d: MeterDetail): void {
    this.key = `ui:${uuidv7()}`;
    this.form = { value: '', observedAt: localInZone(Date.now(), d.timeZone), note: '' };
    this.e.set({});
  }

  private focusError(): void {
    setTimeout(() => document.querySelector<HTMLElement>('ww-meter-history .is-invalid input, ww-meter-history .is-invalid textarea')?.focus());
  }
}
