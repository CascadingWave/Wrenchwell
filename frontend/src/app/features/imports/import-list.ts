import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { FormsModule } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { MatDialog } from '@angular/material/dialog';
import { firstValueFrom } from 'rxjs';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { imp } from '../../core/strings/imports';
import { Saved } from '../../shell/feedback';
import { Icon } from '../../shell/icons';
import { EmptyState } from '../../shell/table/empty-state';
import { FilterChip, FilterChips } from '../../shell/table/filter-chips';
import { ListFoot } from '../../shell/table/list-foot';
import { MainAction } from '../../shell/table/main-action';
import { SavedFilters } from '../../shell/table/saved-filters';
import { SortHeader, SortState } from '../../shell/table/sort';
import { StatusBadge, Tone } from '../../shell/table/status-badge';
import { ConfirmData, ConfirmDialog, StateBanner } from '../../shell/ui';
import { ExactPipe, FriendlyPipe } from '../../shell/when';
import { Pager } from '../records/common';
import { ImportBatchDetail, ImportListItem, ImportPage, OtherDraftItem, downloadFile, kindLabel, statusLabel, statusTone } from './models';

const STATUSES = ['uploaded', 'validated', 'dry_run_done', 'committed', 'rejected', 'undone', 'discarded'];
const KINDS = ['asset_classes', 'locations', 'assets', 'asset_hierarchy', 'meters', 'meter_readings'];

/**
 * scr-ast-import-list (SCR-AST-016, AST-08): batches with status and row counts; auditors read only (Start import shown
 * disabled with the reason). UX1 Round B: the shared table kit (server sort, badges, row count, friendly dates, chips,
 * saved filters "imports", main action), the caller's drafts as "Draft - step n of 5" with Resume and Discard
 * (Standard 10.4), and, for imports.administer, other people's drafts (discard only; no resume, no rows).
 */
@Component({
  selector: 'ww-import-list',
  imports: [FormsModule, RouterLink, StateBanner, Pager, Icon, EmptyState, FilterChips, ListFoot, MainAction, SavedFilters, SortHeader, StatusBadge, FriendlyPipe, ExactPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/assets">{{ c.assets }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      @if (page(); as p) { <ww-main-action [label]="s.start" link="/imports/new" [disabledReason]="p.canStart ? '' : s.startWhy" /> }
    </div>
    <ww-state [error]="actionError()" [what]="s.what" [retryable]="false" />
    <form class="ww-filters" role="search" [attr.aria-label]="s.filterLabel" (ngSubmit)="apply()">
      <div class="ww-field"><label for="ist">{{ s.status }} <span class="ww-req">{{ c.opt }}</span></label>
        <select class="ww-select" id="ist" name="ist" [(ngModel)]="status"><option value="">{{ c.any }}</option>
          @for (st of statuses; track st) { <option [value]="st">{{ statusLabel(st) }}</option> }</select></div>
      <div class="ww-field"><label for="ikind">{{ s.kind }} <span class="ww-req">{{ c.opt }}</span></label>
        <select class="ww-select" id="ikind" name="ikind" [(ngModel)]="kind"><option value="">{{ c.any }}</option>
          @for (k of kinds; track k) { <option [value]="k">{{ kindLabel(k) }}</option> }</select></div>
      <button class="ww-btn" type="submit">{{ c.apply }}</button>
      <ww-saved-filters listId="imports" [current]="filtersAsRecord()" (apply)="applySaved($event)" />
    </form>
    <ww-filter-chips [chips]="chips()" (remove)="clearOne($event)" (clearAll)="clearAll()" />
    <ww-state [error]="error()" [what]="s.what" [whatData]="s.whatData" [unavailableTitle]="s.unavailableTitle" [unavailableBody]="s.unavailableBody" (retry)="load()" />
    @if (loading()) {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ s.loading }}</div></div>
    } @else if (page(); as p) {
      @if (!p.anyBatches) {
        <ww-empty-state [title]="s.empty" [body]="s.emptyBody">
          @if (p.canStart) { <a class="ww-btn ww-btn--primary" routerLink="/imports/new">{{ s.start }}</a> }
        </ww-empty-state>
      } @else if (p.items.length === 0) {
        <ww-empty-state [title]="s.noResults" [body]="s.noResultsBody">
          <button type="button" class="ww-btn" (click)="clearAll()">{{ c.clearAll }}</button>
        </ww-empty-state>
      } @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
          <caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr>
            <th wwSort="batchNumber" [state]="sort" [label]="s.batch" (sorted)="resort()"></th>
            <th wwSort="kind" [state]="sort" [label]="s.kindCol" (sorted)="resort()"></th>
            <th wwSort="fileName" [state]="sort" [label]="s.file" (sorted)="resort()"></th>
            <th wwSort="uploadedByName" [state]="sort" [label]="s.by" (sorted)="resort()"></th>
            <th wwSort="uploadedAt" [state]="sort" [label]="s.uploaded" (sorted)="resort()"></th>
            <th wwSort="status" [state]="sort" [label]="s.statusCol" (sorted)="resort()"></th>
            <th wwSort="rowsTotal" [state]="sort" [label]="s.rows" (sorted)="resort()"></th>
            <th scope="col"><span class="ww-sr">{{ s.actions }}</span></th></tr></thead>
          <tbody>@for (r of p.items; track r.id) {
            <tr><td><a class="ww-rec" [routerLink]="['/imports', r.id]">{{ r.batchNumber }}</a></td><td>{{ kindLabel(r.kind) }}</td><td>{{ r.fileName }}</td>
              <td>{{ r.uploadedByName }}</td><td><time [attr.datetime]="r.uploadedAt" [title]="r.uploadedAt | exact">{{ r.uploadedAt | friendly }}</time></td>
              <td>@if (r.draft) { <span class="wz-draft"><ww-icon name="circle" />{{ draftText(r) }}</span> }
                @else { <ww-status-badge [label]="statusLabel(r.status)" [tone]="tone(r.status)" /> }</td>
              <td>{{ rowsText(r) }}</td>
              <td><div class="ww-rowact">
                @if (r.draft) {
                  <button type="button" class="ww-btn ww-btn-sm ww-btn--primary" (click)="resume(r)">{{ s.resume }}<span class="ww-sr"> {{ r.batchNumber }}</span></button>
                  @if (r.discardable) {
                    <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" (click)="discardMine(r)">{{ s.discard }}<span class="ww-sr"> {{ r.batchNumber }}</span></button>
                  }
                } @else {
                  <a class="ww-btn ww-btn-sm" [routerLink]="['/imports', r.id]" [attr.aria-label]="openLabel(r)">{{ s.open }}</a>
                  @if (r.hasErrorFile) { <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="errorsLabel(r)" (click)="errors(r)">{{ c.downloadErrors }}</button> }
                }
              </div></td></tr>
          }</tbody>
        </table></div>
        <ww-list-foot [shown]="p.items.length" [total]="p.total" [noun]="s.noun" [filtered]="chips().length > 0">
          <ww-pager [total]="p.total" [size]="pageSize" [page]="pageNo()" (pageChange)="go($event)" />
        </ww-list-foot>
      }
    }

    @if (administer) {
      <section class="ww-card" aria-labelledby="others-h" style="margin-top:24px">
        <h2 id="others-h">{{ s.othersTitle }}</h2>
        <p class="ww-hint">{{ s.othersIntro }}</p>
        <ww-state [error]="othersError()" [what]="s.othersWhat" (retry)="loadOthers()" />
        @if (othersLoading()) {
          <div class="ww-loading" role="status">{{ s.othersLoading }}</div>
        } @else if (others(); as list) {
          @if (list.length === 0) {
            <p>{{ s.othersEmpty }}</p>
          } @else {
            <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
              <caption class="ww-sr">{{ s.othersCaption }}</caption>
              <thead><tr>
                <th wwSort="number" [state]="otherSort" [label]="s.batch"></th>
                <th wwSort="kind" [state]="otherSort" [label]="s.kindCol"></th>
                <th wwSort="fileName" [state]="otherSort" [label]="s.file"></th>
                <th wwSort="ownerName" [state]="otherSort" [label]="s.owner"></th>
                <th wwSort="createdAt" [state]="otherSort" [label]="s.started"></th>
                <th wwSort="step" [state]="otherSort" [label]="s.stepCol"></th>
                <th scope="col"><span class="ww-sr">{{ s.actions }}</span></th></tr></thead>
              <tbody>@for (o of othersSorted(); track o.id) {
                <tr><td>{{ o.number }}</td><td>{{ kindLabel(o.kind) }}</td><td>{{ o.fileName }}</td><td>{{ o.ownerName }}</td>
                  <td><time [attr.datetime]="o.createdAt" [title]="o.createdAt | exact">{{ o.createdAt | friendly }}</time></td>
                  <td><span class="wz-draft"><ww-icon name="circle" />{{ stepText(o) }}</span></td>
                  <td><button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" (click)="discardOther(o)">{{ s.discard }}<span class="ww-sr"> {{ o.number }}</span></button></td></tr>
              }</tbody>
            </table></div>
            <ww-list-foot [shown]="list.length" [total]="list.length" [noun]="s.noun" />
          }
        }
      </section>
    }
  `,
})
export class ImportListPage implements OnInit {
  readonly s = imp.list;
  readonly c = imp.common;
  readonly statuses = STATUSES;
  readonly kinds = KINDS;
  readonly pageSize = 25;
  private readonly api = inject(Api);
  private readonly http = inject(HttpClient);
  private readonly router = inject(Router);
  private readonly dialog = inject(MatDialog);
  private readonly saved = inject(Saved);
  readonly administer = inject(Session).can('imports.administer');
  /** Server sort (contract E, sort_keys.md); the Run 1 default order is uploadedAt descending. */
  readonly sort = new SortState('uploadedAt', 'desc');
  readonly otherSort = new SortState('createdAt', 'desc');
  readonly page = signal<ImportPage | null>(null);
  readonly loading = signal(true);
  readonly busy = signal(false);
  readonly error = signal<ApiError | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  readonly pageNo = signal(1);
  readonly applied = signal<{ status: string; kind: string }>({ status: '', kind: '' });
  readonly others = signal<OtherDraftItem[] | null>(null);
  readonly othersLoading = signal(false);
  readonly othersError = signal<ApiError | null>(null);
  readonly othersSorted = computed(() =>
    this.otherSort.apply(this.others() ?? [], {
      number: (o) => o.number, kind: (o) => kindLabel(o.kind), fileName: (o) => o.fileName, ownerName: (o) => o.ownerName, createdAt: (o) => o.createdAt, step: (o) => o.step,
    }),
  );
  status = '';
  kind = '';

  kindLabel = kindLabel;
  statusLabel = statusLabel;
  tone = (status: string) => statusTone(status) as Tone;
  rowsText = (r: ImportListItem) => fmt(imp.list.rowsValue, { total: r.rowsTotal, ok: r.rowsOk, error: r.rowsError });
  openLabel = (r: ImportListItem) => fmt(imp.list.openNamed, { batch: r.batchNumber });
  errorsLabel = (r: ImportListItem) => fmt(imp.list.errorsNamed, { batch: r.batchNumber });
  draftText = (r: ImportListItem) => fmt(imp.list.draft, { step: r.draft?.step ?? 0, of: r.draft?.of ?? 5 });
  stepText = (o: OtherDraftItem) => fmt(imp.list.stepValue, { step: o.step, of: o.of });
  readonly chips = computed<FilterChip[]>(() => {
    const a = this.applied();
    const out: FilterChip[] = [];
    if (a.status) out.push({ key: 'status', label: fmt(imp.list.chipStatus, { value: statusLabel(a.status) }) });
    if (a.kind) out.push({ key: 'kind', label: fmt(imp.list.chipKind, { value: kindLabel(a.kind) }) });
    return out;
  });
  filtersAsRecord = (): Record<string, string> => {
    const out: Record<string, string> = {};
    if (this.applied().status) out['status'] = this.applied().status;
    if (this.applied().kind) out['kind'] = this.applied().kind;
    return out;
  };

  ngOnInit(): void {
    void this.load();
    if (this.administer) void this.loadOthers();
  }

  apply(): void {
    this.pageNo.set(1);
    void this.load();
  }

  applySaved(f: Record<string, string>): void {
    this.status = STATUSES.includes(f['status']) ? f['status'] : '';
    this.kind = KINDS.includes(f['kind']) ? f['kind'] : '';
    this.apply();
  }

  clearOne(key: string): void {
    if (key === 'status') this.status = '';
    if (key === 'kind') this.kind = '';
    this.apply();
  }

  clearAll(): void {
    this.status = '';
    this.kind = '';
    this.apply();
  }

  resort(): void {
    this.pageNo.set(1);
    void this.load();
  }

  go(n: number): void {
    this.pageNo.set(n);
    void this.load();
  }

  async load(): Promise<void> {
    const snapshot = { status: this.status, kind: this.kind };
    this.loading.set(true);
    this.error.set(null);
    try {
      this.page.set(await this.api.get<ImportPage>('/imports', {
        status: snapshot.status || null, kind: snapshot.kind || null, page: this.pageNo(), pageSize: this.pageSize, ...this.sort.query(),
      }));
      this.applied.set(snapshot);
    } catch (x) {
      this.page.set(null);
      this.error.set(x as ApiError);
    } finally {
      this.loading.set(false);
    }
  }

  async loadOthers(): Promise<void> {
    this.othersLoading.set(true);
    this.othersError.set(null);
    try {
      this.others.set((await this.api.get<{ items: OtherDraftItem[] }>('/imports/drafts/others')).items);
    } catch (x) {
      this.others.set(null);
      this.othersError.set(x as ApiError);
    } finally {
      this.othersLoading.set(false);
    }
  }

  /** Resume opens the first step that is not Done (Standard 10.4). */
  async resume(r: ImportListItem): Promise<void> {
    await this.router.navigate(['/imports', r.id, 'step', r.draft?.step ?? 3]);
  }

  async errors(r: ImportListItem): Promise<void> {
    this.actionError.set(null);
    try {
      await downloadFile(this.http, `/imports/${r.id}/error-file`, `${r.batchNumber}-errors.csv`);
    } catch (x) {
      this.actionError.set(x as ApiError);
    }
  }

  /** The owner's draft: the list item has no row version, so the batch is read first (it is the owner's, so readable). */
  async discardMine(r: ImportListItem): Promise<void> {
    if (!(await this.confirmDiscard(r.batchNumber, r.fileName))) return;
    await this.discard(r.batchNumber, async () => {
      const b = await this.api.get<ImportBatchDetail>(`/imports/${r.id}`);
      await this.api.post(`/imports/${r.id}/discard`, { rowVersion: b.rowVersion });
    });
  }

  async discardOther(o: OtherDraftItem): Promise<void> {
    if (!(await this.confirmDiscard(o.number, o.fileName))) return;
    await this.discard(o.number, () => this.api.post(`/imports/${o.id}/discard`, { rowVersion: o.rowVersion }));
  }

  /** Irreversible, so confirmed first naming the batch and never offered Undo (Standard 9.10). */
  private async confirmDiscard(batch: string, file: string): Promise<boolean> {
    const data: ConfirmData = {
      title: fmt(imp.list.discardTitle, { batch }), body: fmt(imp.list.discardBody, { batch, file }), confirmLabel: imp.list.discardConfirm, danger: true,
    };
    return (await firstValueFrom(this.dialog.open(ConfirmDialog, { data, width: '520px' }).afterClosed())) === true;
  }

  private async discard(batch: string, call: () => Promise<unknown>): Promise<void> {
    this.busy.set(true);
    this.actionError.set(null);
    try {
      await call();
      this.saved.saved(fmt(imp.list.discarded, { batch }));
      await this.load();
      if (this.administer) await this.loadOthers();
    } catch (x) {
      this.actionError.set(x as ApiError);
    } finally {
      this.busy.set(false);
    }
  }
}
