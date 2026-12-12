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
import { StatusBadge, Tone } from '../../shell/table/status-badge';
import { ExactPipe, FriendlyPipe } from '../../shell/when';
import { Saved } from '../../shell/feedback';
import { Pager, when } from '../records/common';
import { DeliveryDetail, DeliveryPage, DeliveryRow, NotificationTypeOption, outcomeTone } from './models';

/**
 * scr-ntf-delivery-list (SCR-NTF-003): every delivery attempt with time, channel, recipient address, outcome and reason;
 * dead messages can be re-queued by an administrator; auditors read only (PLT-27 AC4/AC5, PLT-28 AC1).
 */
@Component({
  selector: 'ww-ntf-delivery',
  imports: [FormsModule, RouterLink, StateBanner, Pager, SortHeader, ListFoot, EmptyState, FilterChips, SavedFilters, StatusBadge, FriendlyPipe, ExactPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/admin/users">{{ s.delivery.crumbAdmin }}</a></li><li aria-current="page">{{ s.delivery.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1>{{ s.delivery.title }}</h1><p class="ww-sub">{{ s.delivery.intro }}</p></div>
    </div>
    @if (!canRetry()) {
      <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span><div><h2>{{ s.delivery.readOnlyTitle }}</h2><p>{{ s.delivery.readOnlyBody }}</p></div></div>
    }
    @if (page()?.mailConfigured === false) {
      <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#8505;</span>
        <div><h2>{{ s.delivery.noMailTitle }}</h2><p>{{ s.delivery.noMailBody }}</p>
          @if (session.can('organization.edit')) { <div class="ww-actions"><a class="ww-btn" routerLink="/admin/settings">{{ s.delivery.settings }}</a></div> }</div></div>
    }
    <ww-state [error]="actionError()" what="retry" [retryable]="false" />
    @if (detail(); as d) {
      <section class="ww-card" aria-labelledby="dl-detail" tabindex="-1" id="dl-detail-card">
        <h2 id="dl-detail">{{ s.delivery.detailTitle }}</h2>
        <dl class="ww-kv">
          <dt>{{ s.delivery.time }}</dt><dd>{{ time(d.entry.attemptedAt) }}</dd>
          <dt>{{ s.delivery.channel }}</dt><dd>{{ channel(d.entry.channel) }}</dd>
          <dt>{{ s.delivery.recipient }}</dt><dd>{{ d.entry.recipientAddress }}</dd>
          <dt>{{ s.delivery.type }}</dt><dd>{{ d.entry.typeName ?? (d.entry.isTestSend ? s.delivery.test : dash) }}</dd>
          <dt>{{ s.delivery.outcome }}</dt><dd><ww-status-badge [label]="outcome(d.entry.outcome)" [tone]="tone(d.entry.outcome)" /></dd>
          <dt>{{ s.delivery.reason }}</dt><dd>{{ d.entry.failureReason ?? dash }}</dd>
          <dt>{{ s.delivery.attempts }}</dt><dd>{{ nextText(d) }}</dd>
          @if (d.lastError) { <dt>{{ s.delivery.lastError }}</dt><dd>{{ d.lastError }}</dd> }
        </dl>
        @if (d.attempts.length > 1) {
          <h3>{{ s.delivery.history }}</h3>
          <ul>@for (a of d.attempts; track a.id) { <li>{{ time(a.attemptedAt) }}: {{ outcome(a.outcome) }}{{ a.failureReason ? ' - ' + a.failureReason : '' }}</li> }</ul>
        }
        <div class="ww-actions">
          @if (d.entry.canRetry) {
            @if (canRetry()) { <button type="button" class="ww-btn ww-btn--primary" [disabled]="retrying()" (click)="retry(d.entry)">{{ retrying() ? s.delivery.retrying : s.delivery.retry }}</button> }
            @else { <button type="button" class="ww-btn" disabled>{{ s.delivery.retry }}</button><span class="ww-btn-why">{{ s.delivery.needsAdmin }}</span> }
          }
          <button type="button" class="ww-btn" (click)="detail.set(null)">{{ s.delivery.close }}</button>
        </div>
      </section>
    }
    <form class="ww-filters" role="search" [attr.aria-label]="s.delivery.filterLabel" (ngSubmit)="apply()">
      <div class="ww-field"><label for="fs">{{ s.delivery.status }}</label>
        <select class="ww-select" id="fs" name="fs" [(ngModel)]="status"><option value="">{{ c.any }}</option>
          @for (o of outcomes; track o) { <option [value]="o">{{ outcome(o) }}</option> }</select></div>
      <div class="ww-field"><label for="fc">{{ s.delivery.channel }}</label>
        <select class="ww-select" id="fc" name="fc" [(ngModel)]="channelFilter"><option value="">{{ c.any }}</option><option value="email">{{ channel('email') }}</option><option value="in_app">{{ channel('in_app') }}</option><option value="push">{{ channel('push') }}</option></select></div>
      <div class="ww-field"><label for="ft">{{ s.delivery.type }}</label>
        <select class="ww-select" id="ft" name="ft" [(ngModel)]="type"><option value="">{{ c.any }}</option>
          @for (t of types(); track t.code) { <option [value]="t.code">{{ t.name }}</option> }</select></div>
      <div class="ww-field"><label for="d1">{{ s.delivery.from }} <span class="ww-req">{{ c.optional }}</span></label><input class="ww-input" id="d1" name="d1" type="date" [(ngModel)]="from" /></div>
      <div class="ww-field"><label for="d2">{{ s.delivery.to }} <span class="ww-req">{{ c.optional }}</span></label><input class="ww-input" id="d2" name="d2" type="date" [(ngModel)]="to" /></div>
      <button class="ww-btn" type="submit">{{ c.apply }}</button>
      <ww-saved-filters listId="delivery-log" [current]="applied()" (apply)="applySaved($event)" />
    </form>
    <ww-filter-chips [chips]="chips()" (remove)="removeChip($event)" (clearAll)="clear()" />
    <ww-state [error]="error()" [what]="s.delivery.what" [unavailableTitle]="s.delivery.unavailableTitle" [unavailableBody]="s.delivery.unavailableBody" (retry)="load()" />
    @if (loading()) {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ s.delivery.loading }}</div></div>
    } @else if (page(); as p) {
      @if (p.total === 0 && !filtered()) {
        <ww-empty-state [title]="s.delivery.empty" [body]="s.delivery.emptyBody">
          @if (session.can('organization.edit')) { <a class="ww-btn" routerLink="/admin/settings" [queryParams]="{ tab: 'mail' }">{{ s.delivery.settings }}</a> }</ww-empty-state>
      } @else if (p.items.length === 0) {
        <ww-empty-state [title]="s.delivery.noResults" [body]="s.delivery.noResultsBody"><button type="button" class="ww-btn" (click)="clear()">{{ c.clear }}</button></ww-empty-state>
      } @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
          <caption class="ww-sr">{{ s.delivery.caption }}</caption>
          <thead><tr><th wwSort="attemptedAt" [state]="sort" [label]="s.delivery.time" (sorted)="reload()"></th><th wwSort="channel" [state]="sort" [label]="s.delivery.channel" (sorted)="reload()"></th><th wwSort="recipientAddress" [state]="sort" [label]="s.delivery.recipient" (sorted)="reload()"></th><th scope="col">{{ s.delivery.type }}</th>
            <th wwSort="outcome" [state]="sort" [label]="s.delivery.outcome" (sorted)="reload()"></th><th scope="col">{{ s.delivery.reason }}</th><th scope="col">{{ s.delivery.attempts }}</th><th scope="col">{{ s.delivery.actions }}</th></tr></thead>
          <tbody>@for (r of p.items; track r.id) {
            <tr>
              <td><time [attr.datetime]="r.attemptedAt" [title]="r.attemptedAt | exact">{{ r.attemptedAt | friendly }}</time></td><td>{{ channel(r.channel) }}</td><td>{{ r.recipientAddress }}</td><td>{{ r.typeName ?? (r.isTestSend ? s.delivery.test : dash) }}</td>
              <td><ww-status-badge [label]="outcome(r.outcome)" [tone]="tone(r.outcome)" /></td>
              <td>{{ r.failureReason ?? dash }}</td><td>{{ r.attempts }}</td>
              <td><div class="ww-rowact">
                <button type="button" class="ww-btn ww-btn-sm" (click)="open(r)">{{ s.delivery.open }}<span class="ww-sr">: {{ r.recipientAddress }}</span></button>
                @if (r.canRetry && canRetry()) { <button type="button" class="ww-btn ww-btn-sm" [disabled]="retrying()" (click)="retry(r)">{{ s.delivery.retry }}<span class="ww-sr">: {{ r.recipientAddress }}</span></button> }
              </div></td>
            </tr>
          }</tbody>
        </table></div>
        <ww-list-foot [shown]="p.items.length" [total]="p.total" [noun]="u.nouns['deliveries']" [filtered]="filtered()">
          <ww-pager [total]="p.total" [size]="p.pageSize" [page]="pageNo()" (pageChange)="go($event)" />
        </ww-list-foot>
        <p class="ww-hint">{{ s.delivery.hint }}</p>
      }
    }
    <p class="ww-foot">{{ timeNote() }}</p>
  `,
})
export class DeliveryLogPage implements OnInit {
  readonly s = ntf;
  readonly c = en.common;
  readonly dash = ntf.common.dash;
  private readonly api = inject(Api);
  readonly session = inject(Session);
  readonly outcomes = ['sent', 'deferred', 'failed', 'bounced', 'dead'];
  readonly page = signal<DeliveryPage | null>(null);
  readonly types = signal<NotificationTypeOption[]>([]);
  readonly detail = signal<DeliveryDetail | null>(null);
  readonly loading = signal(true);
  readonly retrying = signal(false);
  readonly error = signal<ApiError | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  private readonly saved = inject(Saved);
  readonly u = ntf.ux;
  readonly sort = new SortState('attemptedAt', 'desc');
  readonly applied = signal<Record<string, string>>({ status: '', channel: '', type: '', from: '', to: '' });
  readonly chips = computed<FilterChip[]>(() => {
    const a = this.applied();
    const c: FilterChip[] = [];
    const add = (key: string, label: string, value: string) => {
      if (value) c.push({ key, label: fmt(ntf.ux.chip, { label, value }) });
    };
    add('status', ntf.ux.status, a['status'] ? this.outcome(a['status']) : '');
    add('channel', ntf.ux.channel, a['channel'] ? this.channel(a['channel']) : '');
    add('type', ntf.ux.type, a['type'] ? this.types().find((t) => t.code === a['type'])?.name ?? a['type'] : '');
    add('from', ntf.ux.from, a['from']);
    add('to', ntf.ux.to, a['to']);
    return c;
  });
  readonly pageNo = signal(1);
  readonly filtered = signal(false);
  readonly canRetry = computed(() => this.session.can('notifications.administer'));
  readonly timeNote = computed(() => fmt(ntf.common.timeNote, { zone: this.session.me()?.organization.defaultTimeZone }));
  status = '';
  channelFilter = '';
  type = '';
  from = '';
  to = '';
  time = (v: string | null) => when(v);
  tone = (o: string) => outcomeTone(o) as Tone;
  outcome = (o: string) => ntf.delivery.outcomes[o] ?? o;
  channel = (c: string) => ntf.delivery.channels[c] ?? c;
  nextText = (d: DeliveryDetail) => fmt(ntf.delivery.nextRetry, { attempts: d.entry.attempts, next: d.nextAttemptAt ? when(d.nextAttemptAt) : ntf.delivery.nextNone });

  ngOnInit(): void {
    void this.api.get<NotificationTypeOption[]>('/notifications/types').then((t) => this.types.set(t), () => this.types.set([]));
    void this.load();
  }

  apply(): void {
    this.filtered.set(!!(this.status || this.channelFilter || this.type || this.from || this.to));
    this.applied.set({ status: this.status, channel: this.channelFilter, type: this.type, from: this.from, to: this.to });
    this.pageNo.set(1);
    void this.load();
  }

  clear(): void {
    this.status = this.channelFilter = this.type = this.from = this.to = '';
    this.apply();
  }

  applySaved(f: Record<string, string>): void {
    this.status = f['status'] ?? '';
    this.channelFilter = f['channel'] ?? '';
    this.type = f['type'] ?? '';
    this.from = f['from'] ?? '';
    this.to = f['to'] ?? '';
    this.apply();
  }

  removeChip(key: string): void {
    if (key === 'status') this.status = '';
    if (key === 'channel') this.channelFilter = '';
    if (key === 'type') this.type = '';
    if (key === 'from') this.from = '';
    if (key === 'to') this.to = '';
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
      this.page.set(await this.api.get<DeliveryPage>('/notifications/delivery', {
        status: a['status'], channel: a['channel'], type: a['type'], from: a['from'], to: a['to'], page: this.pageNo(), pageSize: 25, ...this.sort.query(),
      }));
    } catch (e) {
      this.error.set(e as ApiError);
      this.page.set(null);
    } finally {
      this.loading.set(false);
    }
  }

  async open(r: DeliveryRow): Promise<void> {
    this.actionError.set(null);
    try {
      this.detail.set(await this.api.get<DeliveryDetail>(`/notifications/delivery/${r.id}`));
      setTimeout(() => document.getElementById('dl-detail-card')?.focus());
    } catch (e) {
      this.actionError.set(e as ApiError);
    }
  }

  async retry(r: DeliveryRow): Promise<void> {
    if (!r.outboxMessageId) return;
    this.retrying.set(true);
    this.actionError.set(null);
    try {
      await this.api.post(`/notifications/delivery/messages/${r.outboxMessageId}/retry`);
      this.saved.saved(ntf.delivery.requeued);
      this.detail.set(null);
      await this.load();
    } catch (e) {
      this.actionError.set(e as ApiError);
    } finally {
      this.retrying.set(false);
    }
  }
}
