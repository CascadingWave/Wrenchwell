import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { rvw } from '../../core/strings/reviews';
import { StatusBadge } from '../../shell/table/status-badge';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { ReviewTask, itemsOf, problemText, recordText, roleOf, stateTone, stateWord, zoneOf } from './models';

type Tab = 'open' | 'late' | 'done';

/**
 * scr-rvw-task-list (/reviews; PEN-10-AC2, AC6; reviews.view): the review queue in three tabs, Open, Late and Done; each tab asks the
 * server with ?state= (the queue is filtered in the query, never in the browser). Columns Record (opens the task), Review, Role, Due (the
 * site-local date with the zone), State and Claimed by; "Claim" (reviews.approve) takes an open task that nobody has claimed.
 */
@Component({
  selector: 'ww-rvw-list',
  imports: [RouterLink, StatusBadge, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.rvw-tabs{display:flex;flex-wrap:wrap;margin:var(--ww-s3) 0 var(--ww-s4);border-bottom:1px solid var(--ww-border)}
    .rvw-tab{border:0;background:none;min-height:44px;padding:0 var(--ww-s4);border-bottom:3px solid transparent;cursor:pointer;font:inherit;color:var(--ww-ink)}
    .rvw-tab[aria-selected="true"]{border-bottom-color:var(--ww-brand-dark);color:var(--ww-brand-dark);font-weight:600}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      @if (canAdminister) { <a class="ww-btn" routerLink="/reviews/templates">{{ s.templates }}</a> }
    </div>
    <div class="rvw-tabs" role="tablist" [attr.aria-label]="s.tabs">
      @for (t of tabs; track t) {
        <button type="button" class="rvw-tab" role="tab" [id]="'rvw-tab-' + t" [attr.aria-selected]="t === tab()" [attr.aria-controls]="'rvw-panel'"
          [attr.tabindex]="t === tab() ? 0 : -1" (click)="choose(t)" (keydown)="key($event, t)">{{ tabLabel(t) }}</button>
      }
    </div>
    <div id="rvw-panel" role="tabpanel" [attr.aria-labelledby]="'rvw-tab-' + tab()">
      @if (notice(); as n) { <p class="ww-error" role="alert">{{ n }}</p> }
      @if (error(); as e) { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
      @else if (items(); as list) {
        @if (!list.length) { <div class="ww-empty"><h2>{{ s.empty[tab()] }}</h2><p>{{ s.emptyBody }}</p></div> }
        @else {
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ caption() }}</caption>
            <thead><tr><th scope="col">{{ s.record }}</th><th scope="col">{{ s.review }}</th><th scope="col">{{ s.role }}</th><th scope="col">{{ s.due }}</th>
              <th scope="col">{{ s.state }}</th><th scope="col">{{ s.claimedBy }}</th><th scope="col">{{ s.actions }}</th></tr></thead>
            <tbody>@for (t of list; track t.id) {
              <tr><td><a [routerLink]="['/reviews', t.id]">{{ record(t) }}</a></td><td> {{ t.templateName ?? c.dash }}</td><td> {{ role(t) }}</td>
                <td> {{ t.dueLocalDate ?? c.dash }}@if (t.dueLocalDate) { {{ zone(t) }} }</td>
                <td><ww-status-badge [label]="word(t)" [tone]="tone(t)" /></td>
                <td> {{ claimer(t) }}</td>
                <td>@if (t.state === 'open' && !t.claimedBy) {
                  <button type="button" class="ww-btn ww-btn-sm" [disabled]="!canClaim || busy()" [attr.aria-describedby]="canClaim ? null : 'rvw-claim-why'" (click)="claim(t)">{{ s.claim }}</button>
                }</td></tr>
            }</tbody></table></div>
          <div class="ww-listfoot"><span role="status">{{ countText(list.length) }}</span></div>
          @if (!canClaim) { <span class="ww-btn-why" id="rvw-claim-why">{{ s.claimWhy }}</span> }
        }
      } @else {
        <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ s.loading }}</div></div>
      }
    </div>
  `,
})
export class RvwList implements OnInit {
  readonly s = rvw.list;
  readonly c = rvw.common;
  readonly tabs: Tab[] = ['open', 'late', 'done'];
  private readonly api = inject(Api);
  private readonly title = inject(Title);
  private readonly toast = inject(Toast);
  private readonly session = inject(Session);
  readonly canClaim = this.session.can('reviews.approve');
  readonly canAdminister = this.session.can('reviews.administer');
  private readonly me = this.session.me()?.user.id ?? '';

  readonly tab = signal<Tab>('open');
  readonly items = signal<ReviewTask[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly notice = signal<string | null>(null);
  readonly busy = signal(false);
  readonly caption = computed(() => fmt(this.s.caption, { tab: this.tabLabel(this.tab()) }));
  private seq = 0;

  record = recordText;
  role = roleOf;
  word = stateWord;
  tone = stateTone;
  tabLabel = (t: Tab) => this.s[t];
  zone = (t: ReviewTask) => zoneOf(t, this.session.me()?.sites ?? [], this.session.me()?.organization.defaultTimeZone ?? 'UTC');
  claimer = (t: ReviewTask) => (!t.claimedBy ? this.s.notClaimed : t.claimedByName ?? (t.claimedBy === this.me ? rvw.detail.you : rvw.detail.someone));
  countText = (n: number) => (n === 1 ? this.s.countOne : fmt(this.s.count, { count: n }));

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    void this.load();
  }

  choose(t: Tab): void {
    if (t === this.tab() && this.items()) return;
    this.tab.set(t);
    void this.load();
  }

  /** Arrow keys move between the tabs (the tablist pattern). */
  key(e: KeyboardEvent, t: Tab): void {
    const i = this.tabs.indexOf(t);
    const next = e.key === 'ArrowRight' ? this.tabs[(i + 1) % 3] : e.key === 'ArrowLeft' ? this.tabs[(i + 2) % 3] : null;
    if (!next) return;
    e.preventDefault();
    this.choose(next);
    setTimeout(() => document.getElementById('rvw-tab-' + next)?.focus());
  }

  async load(): Promise<void> {
    const mine = ++this.seq;
    this.error.set(null);
    this.items.set(null);
    try {
      const r = await this.api.get<ReviewTask[] | { items: ReviewTask[] }>('/reviews/tasks', { state: this.tab() });
      if (mine === this.seq) this.items.set(itemsOf(r));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (mine === this.seq) this.error.set(x);
    }
  }

  async claim(t: ReviewTask): Promise<void> {
    if (this.busy() || !this.canClaim) return;
    this.notice.set(null);
    this.busy.set(true);
    try {
      await this.api.post(`/reviews/tasks/${t.id}/claim`, {});
      this.toast.show(this.s.claimed);
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.notice.set(`${this.s.failed}. ${problemText(x)}`.trim());
    } finally {
      this.busy.set(false);
    }
  }
}
