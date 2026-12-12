import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { MatDialog } from '@angular/material/dialog';
import { firstValueFrom } from 'rxjs';
import { Api, ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { en, fmt } from '../../core/i18n';
import { ntf } from '../../core/strings/notifications';
import { ConfirmData, ConfirmDialog, StateBanner } from '../../shell/ui';
import { SortHeader, SortState } from '../../shell/table/sort';
import { ListFoot } from '../../shell/table/list-foot';
import { EmptyState } from '../../shell/table/empty-state';
import { FilterChip, FilterChips } from '../../shell/table/filter-chips';
import { SavedFilters } from '../../shell/table/saved-filters';
import { StatusBadge, Tone } from '../../shell/table/status-badge';
import { ExactPipe, FriendlyPipe } from '../../shell/when';
import { Saved } from '../../shell/feedback';
import { Pager, when } from '../records/common';
import { JobPage, JobRow, JobsRuntime, jobTone } from './models';

/**
 * scr-plt-jobs-list (SCR-PLT-007): the organization's background jobs, failures first and highlighted; failure detail,
 * retry and cancel for administrators; an unreadable job store is shown as unavailable, never as an empty list (PLT-06).
 */
@Component({
  selector: 'ww-jobs',
  imports: [FormsModule, RouterLink, StateBanner, Pager, SortHeader, ListFoot, EmptyState, FilterChips, SavedFilters, StatusBadge, FriendlyPipe, ExactPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/admin/users">{{ s.jobs.crumbAdmin }}</a></li><li aria-current="page">{{ s.jobs.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1>{{ s.jobs.title }}</h1><p class="ww-sub">{{ s.jobs.intro }}</p></div></div>
    <!-- Run 7 fix round 3 FR-R7-5: the running .NET runtime against the minimum (warn only; the page never blocks) -->
    @if (page()?.runtime; as rt) {
      <p class="ww-hint" role="status">{{ runtimeLine(rt) }}</p>
      @if (rt.status === 'warn') {
        <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9650;</span><div><p>{{ runtimeUpdate(rt) }}</p></div></div>
      }
    }
    @if (!canManage()) {
      <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span><div><h2>{{ s.jobs.readOnlyTitle }}</h2><p>{{ s.jobs.readOnlyBody }}</p></div></div>
    }
    <ww-state [error]="actionError()" what="job action" [retryable]="false" />
    @if (failure(); as f) {
      <div class="ww-banner ww-banner--error" role="alert" tabindex="-1" id="job-failure"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
        <div><h2>{{ failedTitle(f) }}</h2><p>{{ failedBody(f) }} {{ f.alertRaised ? s.jobs.alertRaised : s.jobs.alertPending }}</p>
          <div class="ww-actions">
            @if (f.canRetry && canManage()) { <button type="button" class="ww-btn ww-btn--primary" (click)="retry(f)">{{ s.jobs.retry }}</button> }
            @else if (!f.canRetry) { <span class="ww-hint">{{ s.jobs.notRetryable }}</span> }
            @else { <button type="button" class="ww-btn" disabled>{{ s.jobs.retry }}</button><span class="ww-btn-why">{{ s.jobs.needsAdmin }}</span> }
            <button type="button" class="ww-btn" (click)="failure.set(null)">{{ s.jobs.close }}</button>
          </div></div>
      </div>
    }
    <form class="ww-filters" role="search" [attr.aria-label]="s.jobs.filterLabel" (ngSubmit)="apply()">
      <div class="ww-field ww-search"><label for="q">{{ s.jobs.search }} <span class="ww-req">{{ c.optional }}</span></label><input class="ww-input" id="q" name="q" type="search" [(ngModel)]="search" /></div>
      <div class="ww-field"><label for="fs">{{ s.jobs.status }}</label>
        <select class="ww-select" id="fs" name="fs" [(ngModel)]="status"><option value="">{{ c.any }}</option>
          @for (st of statuses; track st) { <option [value]="st">{{ statusText(st) }}</option> }</select></div>
      <div class="ww-field"><label for="fk">{{ s.jobs.kind }}</label>
        <select class="ww-select" id="fk" name="fk" [(ngModel)]="kind"><option value="">{{ c.any }}</option>
          @for (k of kinds; track k) { <option [value]="k">{{ kindText(k) }}</option> }</select></div>
      <button class="ww-btn" type="submit">{{ c.apply }}</button>
      <ww-saved-filters listId="background-jobs" [current]="applied()" (apply)="applySaved($event)" />
    </form>
    <ww-filter-chips [chips]="chips()" (remove)="removeChip($event)" (clearAll)="clear()" />
    <ww-state [error]="error()" [what]="s.jobs.what" [unavailableTitle]="s.jobs.unavailableTitle" [unavailableBody]="s.jobs.unavailableBody" (retry)="load()" />
    @if (loading()) {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ s.jobs.loading }}</div></div>
    } @else if (page(); as p) {
      @if (p.total === 0 && !filtered()) {
        <ww-empty-state [title]="s.jobs.empty" [body]="s.jobs.emptyBody" />
      } @else if (p.items.length === 0) {
        <ww-empty-state [title]="s.jobs.noResults" [body]="s.jobs.noResultsBody"><button type="button" class="ww-btn" (click)="clear()">{{ c.clear }}</button></ww-empty-state>
      } @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
          <caption class="ww-sr">{{ s.jobs.caption }}</caption>
          <thead><tr><th wwSort="kind" [state]="sort" [label]="s.jobs.kind" (sorted)="reload()"></th><th wwSort="status" [state]="sort" [label]="s.jobs.status" (sorted)="reload()"></th><th wwSort="startedAt" [state]="sort" [label]="s.jobs.started" (sorted)="reload()"></th><th wwSort="finishedAt" [state]="sort" [label]="s.jobs.finished" (sorted)="reload()"></th>
            <th scope="col">{{ s.jobs.attempts }}</th><th scope="col">{{ s.jobs.failure }}</th><th scope="col">{{ s.jobs.actions }}</th></tr></thead>
          <tbody>@for (j of p.items; track j.id) {
            <tr>
              <td>@if (j.status === 'failed') { <button type="button" class="ww-btn ww-btn--text" (click)="showFailure(j)">{{ kindText(j.kind) }}</button> } @else { {{ kindText(j.kind) }} }</td>
              <td><ww-status-badge [label]="statusText(j.status)" [tone]="tone(j.status)" /></td>
              <td>@if (j.startedAt) { <time [attr.datetime]="j.startedAt" [title]="j.startedAt | exact">{{ j.startedAt | friendly }}</time> } @else { {{ dash }} }</td>
              <td>@if (j.finishedAt) { <time [attr.datetime]="j.finishedAt" [title]="j.finishedAt | exact">{{ j.finishedAt | friendly }}</time> } @else { {{ dash }} }</td><td>{{ j.attempts }}</td><td>{{ j.failureDetail ?? dash }}</td>
              <td><div class="ww-rowact">
                @if (j.status === 'failed') { <button type="button" class="ww-btn ww-btn-sm" (click)="showFailure(j)">{{ s.jobs.openFailure }}<span class="ww-sr">: {{ kindText(j.kind) }}</span></button> }
                @if (j.canRetry && canManage()) { <button type="button" class="ww-btn ww-btn-sm" (click)="retry(j)">{{ s.jobs.retry }}<span class="ww-sr">: {{ kindText(j.kind) }}</span></button> }
                @if (j.canCancel && canManage()) { <button type="button" class="ww-btn ww-btn-sm" (click)="cancel(j)">{{ s.jobs.cancel }}<span class="ww-sr">: {{ kindText(j.kind) }}</span></button> }
              </div></td>
            </tr>
          }</tbody>
        </table></div>
        <ww-list-foot [shown]="p.items.length" [total]="p.total" [noun]="u.nouns['jobs']" [filtered]="filtered()">
          <ww-pager [total]="p.total" [size]="p.pageSize" [page]="pageNo()" (pageChange)="go($event)" />
        </ww-list-foot>
        <p class="ww-hint">{{ hint() }}</p>
      }
    }
    <p class="ww-foot">{{ timeNote() }}</p>
  `,
})
export class JobsPage implements OnInit {
  readonly s = ntf;
  readonly c = en.common;
  readonly dash = ntf.common.dash;
  private readonly api = inject(Api);
  private readonly dialog = inject(MatDialog);
  readonly session = inject(Session);
  private readonly route = inject(ActivatedRoute); // R6d
  readonly statuses = ['failed', 'running', 'queued', 'succeeded', 'cancelled'];
  readonly kinds = ['tenant_full_export', 'nightly_records', 'notification_delivery', 'import'];
  readonly page = signal<JobPage | null>(null);
  runtimeLine = (r: JobsRuntime) => `Runtime ${r.version} (minimum ${r.minimum})`;
  runtimeUpdate = (r: JobsRuntime) => `Update the .NET runtime to ${r.minimum} or newer.`;
  readonly failure = signal<JobRow | null>(null);
  readonly loading = signal(true);
  readonly error = signal<ApiError | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  private readonly saved = inject(Saved);
  readonly u = ntf.ux;
  /** No column sorted at first: the Run 1 order (failures first, then newest queued); a chosen sort replaces it. */
  readonly sort = new SortState('');
  readonly applied = signal<Record<string, string>>({ search: '', status: '', kind: '' });
  readonly chips = computed<FilterChip[]>(() => {
    const a = this.applied();
    const c: FilterChip[] = [];
    if (a['search']) c.push({ key: 'search', label: fmt(ntf.ux.chip, { label: ntf.ux.search, value: a['search'] }) });
    if (a['status']) c.push({ key: 'status', label: fmt(ntf.ux.chip, { label: ntf.ux.status, value: this.statusText(a['status']) }) });
    if (a['kind']) c.push({ key: 'kind', label: fmt(ntf.ux.chip, { label: ntf.ux.kind, value: this.kindText(a['kind']) }) });
    return c;
  });
  readonly pageNo = signal(1);
  readonly filtered = signal(false);
  readonly canManage = computed(() => this.session.can('organization.administer'));
  readonly hint = computed(() => fmt(ntf.jobs.hint, { org: this.session.me()?.organization.name }));
  readonly timeNote = computed(() => fmt(ntf.common.timeNote, { zone: this.session.me()?.organization.defaultTimeZone }));
  search = '';
  status = '';
  kind = '';
  time = (v: string | null) => when(v);
  tone = (st: string) => jobTone(st) as Tone;
  statusText = (st: string) => ntf.jobs.statuses[st] ?? st;
  kindText = (k: string) => ntf.jobs.kinds[k] ?? k.replace(/_/g, ' ');
  failedTitle = (j: JobRow) => fmt(ntf.jobs.failedTitle, { kind: this.kindText(j.kind) });
  failedBody = (j: JobRow) => fmt(ntf.jobs.failedBody, { attempts: j.attempts, when: when(j.finishedAt), detail: j.failureDetail ?? ntf.common.dash });

  ngOnInit(): void {
    // R6d PLT-41 AC5: the exports screen links here with ?kind=tenant_full_export
    const k = this.route.snapshot.queryParamMap.get('kind');
    if (k && this.kinds.includes(k)) {
      this.kind = k;
      this.filtered.set(true);
      this.applied.set({ search: '', status: '', kind: k });
    }

    void this.load();
  }

  apply(): void {
    this.filtered.set(!!(this.search || this.status || this.kind));
    this.applied.set({ search: this.search, status: this.status, kind: this.kind });
    this.pageNo.set(1);
    void this.load();
  }

  clear(): void {
    this.search = this.status = this.kind = '';
    this.apply();
  }

  applySaved(f: Record<string, string>): void {
    this.search = f['search'] ?? '';
    this.status = f['status'] ?? '';
    this.kind = f['kind'] ?? '';
    this.apply();
  }

  removeChip(key: string): void {
    if (key === 'search') this.search = '';
    if (key === 'status') this.status = '';
    if (key === 'kind') this.kind = '';
    this.apply();
  }

  /** A new sort starts again at page 1; the order is the server's, so it survives paging (rule 9.3). */
  reload(): void {
    this.pageNo.set(1);
    void this.load();
  }

  go(n: number): void {
    this.pageNo.set(n);
    void this.load();
  }

  async load(): Promise<void> {
    this.loading.set(true);
    this.error.set(null);
    try {
      const a = this.applied();
      this.page.set(await this.api.get<JobPage>('/jobs', { search: a['search'], status: a['status'], kind: a['kind'], page: this.pageNo(), pageSize: 25, ...(this.sort.key() ? this.sort.query() : {}) }));
    } catch (e) {
      this.error.set(e as ApiError);
      this.page.set(null);
    } finally {
      this.loading.set(false);
    }
  }

  showFailure(j: JobRow): void {
    this.failure.set(j);
    setTimeout(() => document.getElementById('job-failure')?.focus());
  }

  async retry(j: JobRow): Promise<void> {
    await this.act(() => this.api.post<JobRow>(`/jobs/${j.id}/retry`), ntf.jobs.retried);
  }

  async cancel(j: JobRow): Promise<void> {
    const data: ConfirmData = { title: ntf.jobs.cancelTitle, body: ntf.jobs.cancelBody, records: [this.kindText(j.kind)], confirmLabel: ntf.jobs.cancel, danger: true };
    const ok = await firstValueFrom(this.dialog.open(ConfirmDialog, { data }).afterClosed());
    if (!ok) return;
    await this.act(() => this.api.post<JobRow>(`/jobs/${j.id}/cancel`, {}), ntf.jobs.cancelled);
  }

  private async act(call: () => Promise<JobRow>, done: string): Promise<void> {
    this.actionError.set(null);
    try {
      await call();
      this.saved.saved(done);
      this.failure.set(null);
      await this.load();
    } catch (e) {
      this.actionError.set(e as ApiError);
    }
  }
}
