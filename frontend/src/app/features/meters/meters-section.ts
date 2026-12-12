import { ChangeDetectionStrategy, Component, OnChanges, inject, input, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { MatDialog } from '@angular/material/dialog';
import { firstValueFrom } from 'rxjs';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { mtr } from '../../core/strings/meters';
import { StateBanner } from '../../shell/ui';
import { ActionDialogData, AssetActionDialog } from '../assets/dialogs';
import { SortHeader, SortState } from '../../shell/table/sort';
import { StatusBadge } from '../../shell/table/status-badge';
import { ListFoot } from '../../shell/table/list-foot';
import { EmptyState } from '../../shell/table/empty-state';
import {
  AssetMeters, MeterLookups, MeterSummary, addMeterDialog, defaultMeter, enterReadingDialog, num, reasonDialog, replaceMeterDialog,
} from './models';

/**
 * The Meters section of the asset record (scr-ast-asset-detail, Meters card; AST-22). The table follows the screen design:
 * meter, unit, source, epoch, current reading, flag. A meter whose latest reading is a flagged decrease shows it with
 * "Needs reason". The action bar applies to the meter chosen in "Meter for the actions below" (an addition to the
 * mockup, needed once an asset has more than one meter). The meter name opens its history screen, where any reading
 * can be corrected.
 */
@Component({
  selector: 'ww-asset-meters',
  imports: [FormsModule, RouterLink, StateBanner, SortHeader, StatusBadge, ListFoot, EmptyState],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="ww-card" id="t-meters">
      <h2 id="t-meters-h" tabindex="-1">{{ s.title }}</h2>
      @if (!canView) {
        <p class="ww-muted">{{ s.denied }}</p>
      } @else {
        <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
        @if (notice()) { <div class="ww-banner ww-banner--success" role="status"><div><p>{{ notice() }}</p></div></div> }
        @if (loading()) {
          <div role="status" aria-live="polite" class="ww-loading">{{ s.loading }}</div>
        } @else if (data(); as d) {
          @if (d.meters.length === 0) {
            <ww-empty-state [title]="s.none" [body]="s.noneBody" />
          } @else {
            <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
              <thead><tr><th wwSort="meter" [state]="sort" [label]="s.meter"></th><th wwSort="unit" [state]="sort" [label]="s.unit"></th><th wwSort="source" [state]="sort" [label]="s.source"></th><th scope="col">{{ s.epoch }}</th>
                <th wwSort="current" [state]="sort" [label]="s.current"></th><th scope="col">{{ s.flag }}</th></tr></thead>
              <tbody>
                @for (m of sorted(d.meters); track m.id) {
                  <tr>
                    <td><a class="ww-rec" [routerLink]="['/assets', d.assetId, 'meters', m.id]" [attr.aria-label]="historyLabel(m)">{{ m.name }}</a></td>
                    <td>{{ m.unitLabel }}</td>
                    <td>{{ sourceLabel(m.source) }}</td>
                    <td>{{ epochText(m) }}</td>
                    <td><span class="ww-num">{{ currentText(m) }}</span></td>
                    <td>
                      @if (m.status === 'retired') { <ww-status-badge [label]="s.retired" tone="neutral" /> }
                      @else { {{ dash }} }
                    </td>
                  </tr>
                  @if (m.needsReasonCount > 0 && m.latestNeedsReasonValue !== null) {
                    <tr><td>{{ m.name }}</td><td>{{ m.unitLabel }}</td><td>{{ sourceLabel(m.source) }}</td><td>{{ epochText(m) }}</td>
                      <td><span class="ww-num">{{ decreaseText(m) }}</span></td><td><ww-status-badge [label]="s.needsReason" tone="warning" /></td></tr>
                  }
                }
              </tbody></table></div>
            <ww-list-foot [shown]="d.meters.length" [total]="d.meters.length" [noun]="s.noun" [showZone]="false" />
          }
          @if (d.permissions.canRecord || d.permissions.canEdit) {
            <div class="ww-actions">
              @if (active(d).length > 1) {
                <div class="ww-field"><label for="mtr-pick">{{ s.forActions }}</label>
                  <select class="ww-select" id="mtr-pick" [ngModel]="picked()" (ngModelChange)="picked.set($event)">
                    @for (m of active(d); track m.id) { <option [value]="m.id">{{ m.name }}</option> }
                  </select></div>
              }
              @if (d.permissions.canEdit) { <span><button class="ww-btn" type="button" [disabled]="!lookups()" (click)="add(d)">{{ s.add }}</button></span> }
              @if (chosen(d); as m) {
                @if (d.permissions.canRecord) { <span><button class="ww-btn" type="button" (click)="enter(d, m)">{{ s.enter }}</button></span> }
                @if (d.permissions.canEdit) {
                  <span><button class="ww-btn" type="button" (click)="replace(d, m)">{{ s.replace }}</button></span>
                  <span><a class="ww-btn" [routerLink]="['/assets', d.assetId, 'meters', m.id]" fragment="m-readings">{{ s.correct }}</a></span>
                  @if (m.latestNeedsReasonId) { <span><button class="ww-btn" type="button" (click)="reason(m)">{{ s.reason }}</button></span> }
                }
              }
            </div>
          }
          <p class="ww-hint">{{ s.hint }}</p>
        }
      }
    </div>
  `,
})
export class AssetMetersSection implements OnChanges {
  readonly assetId = input.required<string>();
  readonly s = mtr.section;
  readonly dash = '-';
  private readonly api = inject(Api);
  private readonly dialog = inject(MatDialog);
  readonly canView = inject(Session).can('meters.view');
  readonly data = signal<AssetMeters | null>(null);
  readonly lookups = signal<MeterLookups | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly loading = signal(true);
  readonly notice = signal<string | null>(null);
  readonly picked = signal('');
  /** UX1 rule 9.3: loaded whole, sorted in the browser (Run 1 order until a header is chosen). */
  readonly sort = new SortState('');
  sorted = (list: MeterSummary[]) => this.sort.apply(list, {
    meter: (m) => m.name, unit: (m) => m.unitLabel, source: (m) => this.sourceLabel(m.source), current: (m) => m.current?.value ?? null,
  });

  sourceLabel = (src: string) => mtr.sources[src] ?? src;
  epochText = (m: MeterSummary) => fmt(this.s.epochN, { n: m.currentEpochNo });
  currentText = (m: MeterSummary) => (m.current ? `${num(m.current.value)}` : this.s.noReading);
  decreaseText = (m: MeterSummary) => fmt(this.s.decreaseValue, { value: num(m.latestNeedsReasonValue) });
  historyLabel = (m: MeterSummary) => fmt(this.s.history, { name: m.name });
  active = (d: AssetMeters) => d.meters.filter((m) => m.status !== 'retired');
  chosen = (d: AssetMeters) => this.active(d).find((m) => m.id === this.picked()) ?? null;

  ngOnChanges(): void {
    if (!this.canView) return;
    void this.load();
    if (!this.lookups()) void this.api.get<MeterLookups>('/meters/lookups').then((l) => this.lookups.set(l), () => undefined);
  }

  async load(): Promise<void> {
    this.loading.set(true);
    this.error.set(null);
    try {
      const d = await this.api.get<AssetMeters>(`/assets/${this.assetId()}/meters`);
      this.data.set(d);
      if (!this.active(d).some((m) => m.id === this.picked())) this.picked.set(defaultMeter(d.meters));
    } catch (x) {
      this.error.set(x as ApiError);
    } finally {
      this.loading.set(false);
    }
  }

  add(d: AssetMeters): void {
    void this.open(addMeterDialog(d.assetId, this.lookups()!), () => this.s.added, (r) => this.picked.set((r as { id: string }).id));
  }

  enter(d: AssetMeters, m: MeterSummary): void { void this.open(enterReadingDialog(m, d.timeZone), readingDone); }

  replace(d: AssetMeters, m: MeterSummary): void { void this.open(replaceMeterDialog(m, d.timeZone), () => this.s.replaced); }

  reason(m: MeterSummary): void { void this.open(reasonDialog(m, m.latestNeedsReasonId!, m.latestNeedsReasonValue ?? 0), () => this.s.reasonSaved); }

  private async open(data: ActionDialogData, done: (result: unknown) => string, after?: (result: unknown) => void): Promise<void> {
    this.notice.set(null);
    const result = await firstValueFrom(this.dialog.open(AssetActionDialog, { data, width: '560px', autoFocus: 'first-tabbable', restoreFocus: true }).afterClosed());
    if (!result) return;
    after?.(result);
    await this.load();
    this.notice.set(done(result));
    setTimeout(() => document.getElementById('t-meters-h')?.focus());
  }
}

/** The confirmation after a reading is submitted: saved, saved and flagged, rolled over, or already recorded. */
export function readingDone(result: unknown): string {
  const r = result as { outcome?: string; flags?: string[]; rollover?: boolean };
  if (r.outcome === 'duplicate') return mtr.history.duplicate;
  const blocking = (r.flags ?? []).find((f) => f !== 'future_time');
  if (blocking) return fmt(mtr.history.savedFlagged, { flag: mtr.flags[blocking] ?? blocking });
  if (r.rollover) return mtr.history.savedRollover;
  return mtr.history.saved;
}
