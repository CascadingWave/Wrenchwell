import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { en, fmt } from '../../core/i18n';
import { ntf } from '../../core/strings/notifications';
import { StateBanner } from '../../shell/ui';
import { SortHeader, SortState } from '../../shell/table/sort';
import { ListFoot } from '../../shell/table/list-foot';
import { EmptyState } from '../../shell/table/empty-state';
import { FilterChip, FilterChips } from '../../shell/table/filter-chips';
import { SavedFilters } from '../../shell/table/saved-filters';
import { StatusBadge } from '../../shell/table/status-badge';
import { ExactPipe, FriendlyPipe } from '../../shell/when';
import { Toast } from '../../shell/toast';
import { Pager, recordLink, when } from '../records/common';
import { InboxItem, InboxPage as InboxResult, NotificationTypeOption } from './models';

/** scr-ntf-inbox-list (SCR-NTF-001): the user's own notifications; emergencies pinned; acknowledge and mark read (PLT-27 AC1-AC3). */
@Component({
  selector: 'ww-inbox',
  imports: [FormsModule, RouterLink, StateBanner, Pager, SortHeader, ListFoot, EmptyState, FilterChips, SavedFilters, StatusBadge, FriendlyPipe, ExactPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/notifications">{{ s.inbox.title }}</a></li><li aria-current="page">{{ s.inbox.crumb }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1>{{ s.inbox.title }}</h1><p class="ww-sub">{{ s.inbox.intro }}</p></div>
      <div class="ww-mainaction"><button type="button" class="ww-btn ww-btn--primary" [disabled]="!page()?.unread" (click)="markAll()">{{ s.inbox.markAll }}</button></div>
    </div>
    <ww-state [error]="actionError()" what="notification action" [retryable]="false" />
    <form class="ww-filters" role="search" [attr.aria-label]="s.inbox.filterLabel" (ngSubmit)="apply()">
      <div class="ww-field"><label for="fu">{{ s.inbox.unread }}</label>
        <select class="ww-select" id="fu" name="fu" [(ngModel)]="unread"><option value="">{{ c.any }}</option><option value="true">{{ s.inbox.unreadOnly }}</option></select></div>
      <div class="ww-field"><label for="ft">{{ s.inbox.type }}</label>
        <select class="ww-select" id="ft" name="ft" [(ngModel)]="type"><option value="">{{ c.any }}</option>
          @for (t of types(); track t.code) { <option [value]="t.code">{{ t.name }}</option> }</select></div>
      <button class="ww-btn" type="submit">{{ c.apply }}</button>
      <ww-saved-filters listId="notifications" [current]="filtersAsRecord()" (apply)="applySaved($event)" />
    </form>
    <ww-filter-chips [chips]="chips()" (remove)="removeChip($event)" (clearAll)="clear()" />
    <ww-state [error]="error()" [what]="s.inbox.what" [unavailableTitle]="s.inbox.unavailableTitle" [unavailableBody]="s.inbox.unavailableBody" (retry)="load()" />
    @if (loading()) {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ s.inbox.loading }}</div></div>
    } @else if (page(); as p) {
      @if (p.total === 0 && !filtered()) {
        <ww-empty-state [title]="s.inbox.empty" [body]="s.inbox.emptyBody"><a class="ww-btn" routerLink="/account/notifications">{{ s.inbox.preferences }}</a></ww-empty-state>
      } @else if (p.items.length === 0) {
        <ww-empty-state [title]="s.inbox.noResults" [body]="s.inbox.noResultsBody"><button type="button" class="ww-btn" (click)="clear()">{{ c.clear }}</button></ww-empty-state>
      } @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
          <caption class="ww-sr">{{ s.inbox.caption }}</caption>
          <thead><tr><th scope="col">{{ s.inbox.priority }}</th><th scope="col">{{ s.inbox.subject }}</th><th scope="col">{{ s.inbox.type }}</th><th scope="col">{{ s.inbox.recipient }}</th>
            <th wwSort="createdAt" [state]="sort" [label]="s.inbox.created" (sorted)="reload()"></th><th wwSort="readAt" [state]="sort" [label]="s.inbox.state" (sorted)="reload()"></th><th scope="col">{{ s.inbox.acknowledge }}</th><th scope="col">{{ s.inbox.actions }}</th></tr></thead>
          <tbody>@for (n of p.items; track n.id) {
            <tr>
              <td>@if (n.emergency && !n.acknowledgedAt) { <ww-status-badge [label]="s.inbox.emergencyPinned" tone="danger" /> }</td>
              <td>@if (link(n); as l) { <a class="ww-rec" [routerLink]="l">{{ n.subject }}</a> } @else { {{ n.subject }} }
                <div class="ww-hint">{{ n.body }}</div></td>
              <td>{{ n.typeName }}</td>
              <td>{{ self() }}</td>
              <td><time [attr.datetime]="n.createdAt" [title]="n.createdAt | exact">{{ n.createdAt | friendly }}</time></td>
              <td>
                @if (n.acknowledgedAt) { <ww-status-badge [label]="ackChip(n)" tone="success" /> }
                @else if (n.readAt) { <ww-status-badge [label]="s.inbox.stateRead" tone="neutral" /> }
                @else { <ww-status-badge [label]="s.inbox.stateUnread" tone="info" /> }
              </td>
              <td>{{ n.acknowledgedAt ? s.inbox.ackDone : n.requiresAcknowledgement ? s.inbox.ackRequired : s.inbox.ackNo }}</td>
              <td><div class="ww-rowact">
                @if (n.requiresAcknowledgement && !n.acknowledgedAt) {
                  <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy() === n.id" (click)="acknowledge(n)">{{ s.inbox.acknowledge }}<span class="ww-sr">: {{ n.subject }}</span></button>
                } @else if (!n.readAt) {
                  <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy() === n.id" (click)="markRead(n)">{{ s.inbox.markRead }}<span class="ww-sr">: {{ n.subject }}</span></button>
                }
                @if (link(n); as l) { <a class="ww-btn ww-btn-sm" [routerLink]="l">{{ s.inbox.open }}<span class="ww-sr">: {{ n.subject }}</span></a> }
              </div></td>
            </tr>
          }</tbody>
        </table></div>
        <ww-list-foot [shown]="p.items.length" [total]="p.total" [noun]="u.nouns['notifications']" [filtered]="filtered()">
          <ww-pager [total]="p.total" [size]="p.pageSize" [page]="pageNo()" (pageChange)="go($event)" />
        </ww-list-foot>
        <p class="ww-hint">{{ s.inbox.hint }}</p>
      }
    }
    <p class="ww-foot">{{ timeNote() }}</p>
  `,
})
export class InboxPage implements OnInit {
  readonly s = ntf;
  readonly c = en.common;
  private readonly api = inject(Api);
  readonly session = inject(Session);
  readonly page = signal<InboxResult | null>(null);
  readonly types = signal<NotificationTypeOption[]>([]);
  readonly loading = signal(true);
  readonly error = signal<ApiError | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  private readonly toast = inject(Toast);
  readonly u = ntf.ux;
  /** No column sorted at first: the Run 1 order (emergencies first, newest first); a chosen sort keeps unacknowledged emergencies on top. */
  readonly sort = new SortState('');
  readonly busy = signal<string | null>(null);
  readonly pageNo = signal(1);
  readonly applied = signal({ unread: false, type: '' });
  readonly filtered = computed(() => this.applied().unread || !!this.applied().type);
  readonly self = computed(() => fmt(ntf.inbox.self, { name: this.session.me()?.user.name }));
  readonly chipType = computed(() => fmt(ntf.inbox.chipType, { type: this.types().find((t) => t.code === this.applied().type)?.name ?? this.applied().type }));
  readonly chips = computed<FilterChip[]>(() => {
    const c: FilterChip[] = [];
    if (this.applied().unread) c.push({ key: 'unread', label: fmt(ntf.ux.chip, { label: ntf.ux.unread, value: ntf.inbox.unreadOnly }) });
    if (this.applied().type) c.push({ key: 'type', label: this.chipType() });
    return c;
  });
  readonly timeNote = computed(() => fmt(ntf.common.timeNote, { zone: this.session.me()?.organization.defaultTimeZone }));
  unread = '';
  type = '';
  time = (v: string | null) => when(v);
  link = (n: InboxItem) => (n.subjectRecordType && n.subjectRecordId ? recordLink(n.subjectRecordType, n.subjectRecordId) : null);
  ackChip = (n: InboxItem) => fmt(ntf.inbox.acknowledgedChip, { when: when(n.acknowledgedAt), name: n.acknowledgedByName ?? this.session.me()?.user.name });

  ngOnInit(): void {
    void this.loadTypes();
    void this.load();
  }

  async loadTypes(): Promise<void> {
    try {
      this.types.set(await this.api.get<NotificationTypeOption[]>('/notifications/types'));
    } catch {
      this.types.set([]);
    }
  }

  apply(): void {
    this.applied.set({ unread: this.unread === 'true', type: this.type });
    this.pageNo.set(1);
    void this.load();
  }

  clear(): void {
    this.unread = '';
    this.type = '';
    this.apply();
  }

  filtersAsRecord = (): Record<string, string> => ({ unread: this.applied().unread ? 'true' : '', type: this.applied().type });

  applySaved(f: Record<string, string>): void {
    this.unread = f['unread'] ?? '';
    this.type = f['type'] ?? '';
    this.apply();
  }

  removeChip(key: string): void {
    if (key === 'unread') this.unread = '';
    if (key === 'type') this.type = '';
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
      const f = this.applied();
      this.page.set(await this.api.get<InboxResult>('/notifications', { unread: f.unread || null, type: f.type, page: this.pageNo(), pageSize: 25, ...(this.sort.key() ? this.sort.query() : {}) }));
    } catch (e) {
      this.error.set(e as ApiError);
      this.page.set(null);
    } finally {
      this.loading.set(false);
    }
  }

  async markRead(n: InboxItem): Promise<void> {
    await this.act(n, () => this.api.post<InboxItem>(`/notifications/${n.id}/read`));
  }

  async acknowledge(n: InboxItem): Promise<void> {
    await this.act(n, () => this.api.post<InboxItem>(`/notifications/${n.id}/acknowledge`));
  }

  async markAll(): Promise<void> {
    this.actionError.set(null);
    try {
      const r = await this.api.post<{ marked: number; ids?: string[] }>('/notifications/read-all');
      await this.load();
      // rule 9.10: marking read is reversible, so the toast offers Undo (the same call as the bell's)
      const ids = r.ids ?? [];
      this.toast.show(fmt(ntf.inbox.markedAll, { count: r.marked }), ids.length ? async () => {
        await this.api.post('/notifications/unread', { ids });
        await this.load();
      } : undefined);
    } catch (e) {
      this.actionError.set(e as ApiError);
    }
  }

  private async act(n: InboxItem, call: () => Promise<InboxItem>): Promise<void> {
    this.busy.set(n.id);
    this.actionError.set(null);
    try {
      const updated = await call();
      const p = this.page();
      if (p) this.page.set({ ...p, items: p.items.map((x) => (x.id === updated.id ? updated : x)), unread: Math.max(0, p.unread - (n.readAt ? 0 : 1)) });
    } catch (e) {
      this.actionError.set(e as ApiError);
    } finally {
      this.busy.set(null);
    }
  }
}
