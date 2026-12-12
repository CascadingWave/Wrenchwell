import { ChangeDetectionStrategy, Component, OnInit, inject, input, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { MatDialog } from '@angular/material/dialog';
import { firstValueFrom } from 'rxjs';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { cus } from '../../core/strings/custody';
import { Saved } from '../../shell/feedback';
import { StateBanner } from '../../shell/ui';
import { StatusBadge } from '../../shell/table/status-badge';
import { ActionDialogData, AssetActionDialog } from './dialogs';
import { AssetCustodyViewModel, CustodyConditionView, CustodyRecordView, overdueText, siteDay, stateOf, unitOf } from './custody-models';
import { localInZone, zonedToMs } from './models';

/** The "Change due date" dialog: a new date (site time) and an optional reason; the record's rowVersion guards the write. */
export function changeDueDialog(r: CustodyRecordView): ActionDialogData {
  const zone = r.siteTimeZone || 'UTC';
  return {
    title: fmt(cus.panel.changeDueTitle, { asset: r.assetShortCode }), intro: cus.panel.changeDueIntro, confirm: cus.panel.changeDueConfirm,
    initial: { due: siteDay(r.dueBackAt, zone), reason: '' },
    fields: [
      { key: 'due', label: cus.panel.newDue, kind: 'date', required: true },
      { key: 'reason', label: cus.panel.changeDueReason, kind: 'textarea', maxlength: 500 },
    ],
    validate: (v) => {
      const e: Record<string, string> = {};
      if (!/^\d{4}-\d{2}-\d{2}$/.test(String(v['due']))) e['due'] = cus.panel.changeDueRequired;
      return e;
    },
    request: (v) => {
      // keep the time of day of the current due-back; the end of the day when that time has already passed
      const time = localInZone(Date.parse(r.dueBackAt), zone).slice(11);
      let ms = zonedToMs(`${String(v['due'])}T${time}`, zone);
      if (!Number.isNaN(ms) && ms <= Date.now()) ms = zonedToMs(`${String(v['due'])}T23:59`, zone);
      return { path: `/custody/${r.id}/due`, body: { dueBackAt: Number.isNaN(ms) ? null : new Date(ms).toISOString(), reason: String(v['reason']).trim() || null, rowVersion: r.rowVersion } };
    },
  };
}

/**
 * The Custody tab of scr-ast-asset-detail (SCR-AST-008, changed): the current record, Check in / Check out / Change due
 * date, and the history. Rendered by the page only for a portable asset and a person with custody.view.
 */
@Component({
  selector: 'ww-asset-custody',
  imports: [RouterLink, StateBanner, StatusBadge],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="ww-card" id="t-custody">
      <h2 id="t-custody-h" tabindex="-1">{{ s.heading }}</h2>
      @if (error(); as e) {
        <ww-state [error]="e" [what]="s.what" [unavailableTitle]="s.unavailableTitle" [unavailableBody]="c.unavailableBody" (retry)="load()" />
      } @else if (view(); as v) {
        @if (v.current; as cur) {
          @if (cur.overdue) {
            <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span>
              <div><h2>{{ overdueTitle(cur) }}</h2><p>{{ overdueBody(cur) }}</p></div></div>
          }
          <dl class="ww-kv">
            <dt>{{ s.current }}</dt><dd>{{ cur.holderName ?? c.dash }}</dd>
            <dt>{{ s.checkedOut }}</dt><dd>{{ outLine(cur) }}</dd>
            <dt>{{ s.dueBack }}</dt><dd>{{ day(cur.dueBackAt, cur) }} <ww-status-badge [label]="stateLabel(cur)" [tone]="stateTone(cur)" /></dd>
            <dt>{{ s.conditionOut }}</dt><dd>{{ conditionLabel(cur.conditionOut) }}</dd>
          </dl>
          <div class="ww-actions">
            @if (cur.canCheckIn) { <a class="ww-btn ww-btn--primary" [routerLink]="['/assets/custody', cur.id, 'check-in']">{{ s.checkIn }}</a> }
            @if (cur.canChangeDue) { <span><button type="button" class="ww-btn" [disabled]="busy()" (click)="changeDue(cur)">{{ s.changeDue }}</button></span> }
          </div>
          @if (!cur.canCheckIn && !cur.canChangeDue) { <p class="ww-hint">{{ s.readOnly }}</p> }
        } @else {
          <p><b>{{ s.available }}</b> {{ s.notOut }}</p>
          @if (canCheckOut()) { <div class="ww-actions"><a class="ww-btn ww-btn--primary" routerLink="/assets/custody/check-out" [queryParams]="{ asset: assetId() }">{{ s.checkOut }}</a></div> }
          @else if (!canCreate) { <p class="ww-hint">{{ s.readOnly }}</p> }
        }
        <h3>{{ s.historyTitle }}</h3>
        @if (rows().length) {
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.historyCaption }}</caption>
            <thead><tr><th scope="col">{{ s.holder }}</th><th scope="col">{{ s.out }}</th><th scope="col">{{ s.back }}</th><th scope="col">{{ s.conditionOut }}</th><th scope="col">{{ s.conditionIn }}</th><th scope="col">{{ s.state }}</th></tr></thead>
            <tbody>@for (r of rows(); track r.id) {
              <tr><td>{{ r.holderName ?? c.dash }}</td><td>{{ day(r.checkedOutAt, r) }}</td><td>{{ r.checkedInAt ? day(r.checkedInAt, r) : c.notYet }}</td>
                <td>{{ conditionLabel(r.conditionOut) }}</td><td>{{ r.conditionIn ? conditionLabel(r.conditionIn) : c.dash }}</td>
                <td><ww-status-badge [label]="stateLabel(r)" [tone]="stateTone(r)" /></td></tr>
            }</tbody></table></div>
        } @else {
          <div class="ww-empty"><h3>{{ s.noHistoryTitle }}</h3><p>{{ s.noHistoryBody }}</p></div>
        }
      } @else {
        <div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading" role="status">{{ s.loading }}</div>
      }
    </div>
  `,
})
export class AssetCustodyPanel implements OnInit {
  readonly s = cus.panel;
  readonly c = cus.common;
  readonly assetId = input.required<string>();
  /** The asset can be checked out now (live and not out of service); the server still decides. */
  readonly available = input(true);
  private readonly api = inject(Api);
  private readonly dialog = inject(MatDialog);
  private readonly saved = inject(Saved);
  readonly canCreate = inject(Session).can('custody.create');
  readonly view = signal<AssetCustodyViewModel | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly conditions = signal<CustodyConditionView[]>([]);
  readonly busy = signal(false);

  canCheckOut = () => this.canCreate && this.available();
  /** The current record first (when open), then the returned ones; the open record is not listed twice. */
  rows = (): CustodyRecordView[] => {
    const v = this.view();
    if (!v) return [];
    return [...(v.current ? [v.current] : []), ...v.history.filter((h) => h.id !== v.current?.id)];
  };
  day = (iso: string, r: CustodyRecordView) => siteDay(iso, r.siteTimeZone);
  outLine = (r: CustodyRecordView) => fmt(this.s.checkedOutLine, { date: this.day(r.checkedOutAt, r), who: r.checkedOutByName ?? this.c.dash });
  conditionLabel = (code: string | null) => this.conditions().find((v) => v.code === code)?.label ?? (code ? code.charAt(0).toUpperCase() + code.slice(1) : this.c.dash);
  stateLabel = (r: CustodyRecordView) => (r.overdue && r.status === 'out' ? overdueText(r.daysOverdue) : stateOf(r).label);
  stateTone = (r: CustodyRecordView) => stateOf(r).tone;
  overdueTitle = (r: CustodyRecordView) => fmt(this.s.overdueTitle, { days: r.daysOverdue ?? 0, unit: unitOf(r.daysOverdue ?? 0) });
  overdueBody = (r: CustodyRecordView) => fmt(this.s.overdueBody, { due: this.day(r.dueBackAt, r) });

  ngOnInit(): void {
    void this.load();
    void this.loadConditions();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      this.view.set(await this.api.get<AssetCustodyViewModel>(`/assets/${this.assetId()}/custody`));
    } catch (x) {
      this.error.set(x as ApiError);
    }
  }

  private async loadConditions(): Promise<void> {
    try {
      this.conditions.set(await this.api.get<CustodyConditionView[]>('/custody/conditions'));
    } catch {
      this.conditions.set([]);
    }
  }

  async changeDue(r: CustodyRecordView): Promise<void> {
    const result = await firstValueFrom(this.dialog.open(AssetActionDialog, { data: changeDueDialog(r), width: '520px', autoFocus: 'first-tabbable', restoreFocus: true }).afterClosed());
    if (!result) return;
    this.saved.saved(this.s.changeDueDone);
    await this.load();
  }
}
