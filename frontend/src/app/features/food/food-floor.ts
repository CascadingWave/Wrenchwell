import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { food } from '../../core/strings/food';
import { StateBanner } from '../../shell/ui';
import { FoodFloorItem, FoodFloorView, floorLink } from './food-r8-models';

/**
 * Run 15 R8 (FDA-55; spec Pack D R8 4.7): the Food floor list (/food/floor; food.view). One list, no inbox, no write: GET /food/floor?siteId=
 * answers the caller's items at the chosen site (work orders, review tasks, calibration drafts), overdue first, in the server's order. Each item
 * is ONE large link (one tap) to the screen where the work is done; overdue and state are words, never colour alone. A site picker, Refresh
 * (reads again) and a link to the existing scan page. 404 = Food is not on at the site, or the site is not visible (one answer).
 */
@Component({
  selector: 'ww-food-floor',
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    .ff-bar{display:flex;flex-wrap:wrap;align-items:flex-end;gap:var(--ww-s2);margin:0 0 var(--ww-s3)}
    .ff-bar .ww-field{margin:0;min-width:0;flex:1 1 200px}.ff-bar .ww-select{width:100%;max-width:100%;box-sizing:border-box}
    .ff-bar .ww-btn{min-height:48px}
    .ff-list{list-style:none;padding:0;margin:0;display:grid;gap:var(--ww-s2)}
    .ff-item{display:flex;flex-direction:column;gap:var(--ww-s1);min-height:64px;padding:var(--ww-s3);border:1px solid var(--ww-border);border-radius:var(--ww-r2);
      background:var(--ww-surface);color:inherit;text-decoration:none;overflow-wrap:anywhere}
    .ff-item:hover,.ff-item:focus-visible{border-color:var(--ww-primary-border)}
    .ff-item--overdue{border-left:6px solid var(--ww-danger)}
    .ff-title{font-weight:600;font-size:1.05rem}.ff-meta{display:flex;flex-wrap:wrap;gap:var(--ww-s2);align-items:center}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/food">{{ c.crumb }}</a></li><li aria-current="page">{{ s.crumb }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    @if (!sites().length) { <div class="ww-empty"><h2>{{ s.noSites }}</h2></div> }
    @else {
      <form class="ff-bar" role="search" [attr.aria-label]="s.site" (submit)="$event.preventDefault(); load()">
        <div class="ww-field"><label for="ff-site">{{ s.site }}</label>
          <select class="ww-select" id="ff-site" name="siteId" (change)="chooseSite($any($event.target).value)">
            @for (st of sites(); track st.id) { <option [value]="st.id" [selected]="st.id === siteId()">{{ st.name }}</option> }
          </select></div>
        <button type="submit" class="ww-btn" [disabled]="busy()">{{ busy() ? s.refreshing : s.refresh }}</button>
        <a class="ww-btn ww-btn--primary" routerLink="/assets/scan">{{ s.scan }}</a>
      </form>
      @if (notOn()) {
        <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span><div><p>{{ s.notOn }}</p></div></div>
      } @else if (error(); as e) { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
      @else if (view(); as v) {
        <p class="ww-asof" role="status">{{ asOf(v) }}</p>
        @if (!v.items.length) { <div class="ww-empty"><h2>{{ s.empty }}</h2><p>{{ s.emptyBody }}</p></div> }
        @else {
          <ul class="ff-list" data-testid="food-floor" [attr.aria-label]="s.caption">
            @for (i of v.items; track i.kind + i.id) {
              <li><a class="ff-item" [class.ff-item--overdue]="i.overdue" [routerLink]="link(i)">
                <span class="ff-title">{{ i.title }}</span>
                <span class="ff-meta">
                  @if (i.overdue) { <span class="ww-chip ww-chip--danger">{{ s.overdue }}</span> }
                  <span>{{ kind(i) }}</span>
                  @if (i.assetTag) { <span>{{ asset(i.assetTag) }}</span> }
                  <span>{{ due(i) }}</span>
                  <span class="ww-hint">{{ state(i) }}</span>
                </span>
              </a></li>
            }
          </ul>
        }
      } @else { <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ c.loading }}</div></div> }
    }
  `,
})
export class FoodFloorPage implements OnInit {
  readonly s = food.r8.floor;
  readonly c = food.common;
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  readonly sites = computed(() => this.session.me()?.sites ?? []);
  readonly siteId = signal('');
  readonly view = signal<FoodFloorView | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly notOn = signal(false);
  readonly busy = signal(false);
  private seq = 0;

  private readonly zone = computed(() => this.sites().find((x) => x.id === this.siteId())?.timeZone ?? this.session.me()?.organization?.defaultTimeZone ?? 'UTC');

  link = floorLink;
  kind = (i: FoodFloorItem) => this.s.kinds[i.kind] ?? i.kind.replace(/_/g, ' ');
  asset = (tag: string) => fmt(this.s.asset, { tag });
  state = (i: FoodFloorItem) => (i.state ? i.state.charAt(0).toUpperCase() + i.state.slice(1) : '');
  due = (i: FoodFloorItem) => (i.dueAt ? fmt(this.s.due, { when: this.when(i.dueAt) }) : this.s.noDue);
  asOf = (v: FoodFloorView) => fmt(this.s.asOf, { when: this.when(v.asOf) });

  ngOnInit(): void {
    const own = this.sites();
    const current = this.session.siteId();
    this.siteId.set(own.some((x) => x.id === current) ? current : (own[0]?.id ?? ''));
    if (this.siteId()) void this.load();
  }

  chooseSite(id: string): void {
    if (id === this.siteId()) return;
    this.siteId.set(id);
    void this.load();
  }

  async load(): Promise<void> {
    const site = this.siteId();
    if (!site) return;
    const mine = ++this.seq;
    this.busy.set(true);
    this.error.set(null);
    this.notOn.set(false);
    this.view.set(null);
    try {
      const v = await this.api.get<FoodFloorView>('/food/floor', { siteId: site });
      if (mine !== this.seq) return;
      this.view.set({ siteId: v?.siteId ?? site, asOf: v?.asOf ?? new Date().toISOString(), items: Array.isArray(v?.items) ? v.items : [] });
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (mine !== this.seq) return;
      if (x.status === 404) this.notOn.set(true);
      else this.error.set(x);
    } finally {
      if (mine === this.seq) this.busy.set(false);
    }
  }

  /** An instant in the site's zone with the zone named (stored UTC; shown in site time). */
  private when(iso: string): string {
    const d = new Date(iso);
    if (Number.isNaN(d.getTime())) return iso;
    try {
      return new Intl.DateTimeFormat('en-US', { dateStyle: 'medium', timeStyle: 'short', timeZone: this.zone(), timeZoneName: 'short' }).format(d);
    } catch {
      return d.toISOString();
    }
  }
}
