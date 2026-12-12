import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { MatDialog } from '@angular/material/dialog';
import { firstValueFrom } from 'rxjs';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { ReportsAccess } from '../../core/reports-access';
import { ast } from '../../core/strings/assets';
import { ConfirmData, ConfirmDialog, StateBanner } from '../../shell/ui';
import { Pager } from '../records/common';
import { DataQualityListItem, DataQualityPage, dqTone, sortQuery } from './models';
import { SortHeader, SortState } from '../../shell/table/sort';
import { StatusBadge } from '../../shell/table/status-badge';
import { ListFoot } from '../../shell/table/list-foot';
import { EmptyState } from '../../shell/table/empty-state';
import { FilterChips } from '../../shell/table/filter-chips';
import { SavedFilters } from '../../shell/table/saved-filters';
import { ExactPipe, FriendlyPipe } from '../../shell/when';
import { Toast } from '../../shell/toast';

const KINDS = ['catch_all_asset', 'duplicate_serial', 'similar_name', 'tag_reuse', 'missing_field', 'import_warning', 'meter_decrease', 'naming_convention', 'date_order'];
const STATES = ['open', 'acknowledged', 'resolved'];

/** scr-ast-dq-list (SCR-AST-013, AST-06/07/08): the capture list; acknowledge needs a reason. Read only without edit. */
@Component({
  selector: 'ww-dq-list',
  imports: [FormsModule, RouterLink, StateBanner, Pager, SortHeader, StatusBadge, ListFoot, EmptyState, FilterChips, SavedFilters, FriendlyPipe, ExactPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/assets">{{ ast.list.title }}</a></li><li aria-current="page">{{ s.crumb }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}
      @if (page() && !page()!.canEdit) { <span class="ww-chip ww-chip--neutral">{{ ast.common.readOnly }}</span> }</p>
      @if (page() && !page()!.canEdit) { <p class="ww-hint">{{ s.roleNote }}</p> }</div>
      @if (dashboard()) { <div class="ww-actions"><a class="ww-btn" routerLink="/reports/data-quality">{{ dashboardLink }}</a></div> }</div>
    <ww-state [error]="actionError()" [what]="s.what" (retry)="load()" />
    <form class="ww-filters" role="search" [attr.aria-label]="s.filterLabel" (ngSubmit)="apply()">
      <div class="ww-field"><label for="dqk">{{ s.kind }} <span class="ww-req">{{ c.opt }}</span></label>
        <select class="ww-select" id="dqk" name="dqk" [(ngModel)]="kind"><option value="">{{ c.any }}</option>
          @for (k of kinds; track k) { <option [value]="k">{{ kindLabel(k) }}</option> }</select></div>
      <div class="ww-field"><label for="dqs">{{ s.status }} <span class="ww-req">{{ c.opt }}</span></label>
        <select class="ww-select" id="dqs" name="dqs" [(ngModel)]="status"><option value="">{{ c.any }}</option>
          @for (st of states; track st) { <option [value]="st">{{ stateLabel(st) }}</option> }</select></div>
      <button class="ww-btn" type="submit">{{ c.apply }}</button>
      <ww-saved-filters listId="data-quality" [current]="filtersAsRecord()" (apply)="applySaved($event)" />
    </form>
    <ww-filter-chips [chips]="chips()" (remove)="clearOne($any($event))" (clearAll)="clearAll()" />
    <ww-state [error]="error()" [what]="s.what" [whatData]="s.whatData" [unavailableTitle]="s.unavailableTitle" [unavailableBody]="s.unavailableBody" (retry)="load()" />
    @if (loading()) {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ s.loading }}</div></div>
    } @else if (page(); as p) {
      @if (!p.anyItems) {
        <ww-empty-state [title]="s.empty" [body]="s.emptyBody"><a class="ww-btn" routerLink="/assets">{{ s.goAssets }}</a></ww-empty-state>
      } @else if (p.items.length === 0) {
        <ww-empty-state [title]="s.noResults" [body]="s.noResultsBody"><button type="button" class="ww-btn" (click)="clearAll()">{{ c.clearAll }}</button></ww-empty-state>
      } @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
          <caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th wwSort="kind" [state]="sort" [label]="s.kindCol" (sorted)="apply()"></th><th scope="col">{{ s.subject }}</th><th wwSort="detectedAt" [state]="sort" [label]="s.when" (sorted)="apply()"></th><th scope="col">{{ s.detectedBy }}</th>
            <th wwSort="status" [state]="sort" [label]="s.statusCol" (sorted)="apply()"></th><th scope="col">{{ s.ackReason }}</th><th scope="col"><span class="ww-sr">{{ s.actions }}</span></th></tr></thead>
          <tbody>@for (r of p.items; track r.id) {
            <tr><td>{{ kindLabel(r.kind) }}</td><td>{{ r.subjectLabel }}</td><td><time [attr.datetime]="r.detectedAt" [title]="r.detectedAt | exact">{{ r.detectedAt | friendly }}</time></td><td>{{ r.detectedBy }}</td>
              <td><ww-status-badge [label]="stateLabel(r.status)" [tone]="tone(r.status)" /></td><td>{{ r.statusReason ?? c.dash }}</td>
              <td><div class="ww-rowact">
                @if (p.canEdit && r.status === 'open') { <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" (click)="acknowledge(r)">{{ s.acknowledge }}</button> }
                @if (p.canEdit && r.status !== 'resolved') { <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" (click)="resolve(r)">{{ s.resolve }}</button> }
                @if (subjectLink(r); as link) { <a class="ww-btn ww-btn-sm" [routerLink]="link" [attr.aria-label]="openLabel(r)">{{ s.openSubject }}</a> }
              </div></td></tr>
          }</tbody>
        </table></div>
        <ww-list-foot [shown]="p.items.length" [total]="p.total" [noun]="s.noun" [filtered]="chips().length > 0">
          <ww-pager [total]="p.total" [size]="pageSize" [page]="pageNo()" (pageChange)="go($event)" /></ww-list-foot>
        <p class="ww-hint">{{ s.reportsNote }}</p>
      }
    }
  `,
})
export class DataQualityPageView implements OnInit {
  readonly ast = ast;
  readonly s = ast.dq;
  readonly c = ast.common;
  readonly kinds = KINDS;
  readonly states = STATES;
  readonly pageSize = 25;
  private readonly api = inject(Api);
  private readonly dialog = inject(MatDialog);
  private readonly toast = inject(Toast);
  private readonly reportsAccess = inject(ReportsAccess);
  /** Run 6 R2b C-16: the link to the reports dashboard, only on the server's catalog decision (no request without reports.view). Lazy literal. */
  readonly dashboardLink = 'Open data-quality dashboard';
  readonly dashboard = signal(false);
  /** UX1 rule 9.3: server sort (keys kind, status, detectedAt; contract E), newest first by default. */
  readonly sort = new SortState('detectedAt', 'desc');
  readonly page = signal<DataQualityPage | null>(null);
  readonly loading = signal(true);
  readonly busy = signal(false);
  readonly error = signal<ApiError | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  readonly pageNo = signal(1);
  readonly applied = signal<{ kind: string; status: string }>({ kind: '', status: '' });
  kind = '';
  status = '';

  kindLabel = (k: string) => ast.dq.kinds[k] ?? k;
  stateLabel = (st: string) => ast.dq.states[st] ?? st;
  tone = dqTone;
  filtersAsRecord = (): Record<string, string> => {
    const a = this.applied();
    const out: Record<string, string> = {};
    if (a.kind) out['kind'] = a.kind;
    if (a.status) out['status'] = a.status;
    return out;
  };
  openLabel = (r: DataQualityListItem) => fmt(ast.dq.openSubjectNamed, { subject: r.subjectLabel });
  subjectLink = (r: DataQualityListItem) => (r.subjectType === 'asset' ? ['/assets', r.subjectId] : null);
  chips = () => {
    const a = this.applied();
    const out: { key: 'kind' | 'status'; label: string }[] = [];
    if (a.kind) out.push({ key: 'kind', label: fmt(ast.dq.chipKind, { value: this.kindLabel(a.kind) }) });
    if (a.status) out.push({ key: 'status', label: fmt(ast.dq.chipStatus, { value: this.stateLabel(a.status) }) });
    return out;
  };

  ngOnInit(): void {
    void this.load();
    this.reportsAccess.load().then((v) => this.dashboard.set(v?.catalog === true));
  }

  apply(): void {
    this.pageNo.set(1);
    void this.load();
  }

  applySaved(r: Record<string, string>): void {
    this.kind = r['kind'] ?? '';
    this.status = r['status'] ?? '';
    this.apply();
  }

  clearOne(key: 'kind' | 'status'): void {
    this[key] = '';
    this.apply();
  }

  clearAll(): void {
    this.kind = '';
    this.status = '';
    this.apply();
  }

  go(n: number): void {
    this.pageNo.set(n);
    void this.load();
  }

  async load(): Promise<void> {
    const snapshot = { kind: this.kind, status: this.status };
    this.loading.set(true);
    this.error.set(null);
    try {
      this.page.set(await this.api.get<DataQualityPage>('/data-quality', { kind: snapshot.kind || null, status: snapshot.status || null, page: this.pageNo(), pageSize: this.pageSize, ...sortQuery(this.sort, 'detectedAt', 'desc') }));
      this.applied.set(snapshot);
    } catch (x) {
      this.page.set(null);
      this.error.set(x as ApiError);
    } finally {
      this.loading.set(false);
    }
  }

  async acknowledge(r: DataQualityListItem): Promise<void> {
    const data: ConfirmData = { title: ast.dq.ackTitle, body: ast.dq.ackBody, records: [`${this.kindLabel(r.kind)}: ${r.subjectLabel}`], confirmLabel: ast.dq.acknowledge, reasonLabel: ast.common.reason };
    const reason = await firstValueFrom(this.dialog.open(ConfirmDialog, { data, width: '520px' }).afterClosed());
    if (typeof reason !== 'string' || !reason.trim()) return;
    await this.act(`/data-quality/${r.id}/acknowledge`, { reason: reason.trim(), rowVersion: r.rowVersion }, ast.dq.acknowledged);
  }

  async resolve(r: DataQualityListItem): Promise<void> {
    const data: ConfirmData = {
      title: fmt(ast.dq.resolveTitle, { kind: this.kindLabel(r.kind).toLowerCase(), subject: r.subjectLabel }), body: ast.dq.resolveBody,
      records: [`${this.kindLabel(r.kind)}: ${r.subjectLabel}`], confirmLabel: ast.dq.resolve,
    };
    const ok = await firstValueFrom(this.dialog.open(ConfirmDialog, { data, width: '520px' }).afterClosed());
    if (!ok) return;
    await this.act(`/data-quality/${r.id}/resolve`, { reason: null, rowVersion: r.rowVersion }, ast.dq.resolved);
  }

  private async act(path: string, body: unknown, done: string): Promise<void> {
    this.busy.set(true);
    this.actionError.set(null);
    try {
      await this.api.post(path, body);
      this.toast.show(done); // UX1 rule 9.10: a recorded acknowledgement or resolution cannot be undone, so no Undo
      await this.load();
    } catch (x) {
      this.actionError.set(x as ApiError);
    } finally {
      this.busy.set(false);
    }
  }
}
