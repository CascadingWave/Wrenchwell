import { ChangeDetectionStrategy, Component, computed, effect, inject, signal } from '@angular/core';
import { ActivatedRoute, RouterLink, RouterLinkActive } from '@angular/router';
import { Api } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { food } from '../../core/strings/food';
import { PackNoticeComponent } from '../safety/pack-notice';
import { FOOD_NOTICE, FOOD_R6_REPORTS, FOOD_REPORTS, FoodNotice, foodNoticeOf, noticeGroups } from './food-models';

/**
 * Run 15 R5 (FDA-01; spec 4.9): the links between the Food screens (the shell menu keeps its one Food item), each shown by the verb its route
 * needs. The three reports open in the existing report screen.
 */
@Component({
  selector: 'ww-food-nav',
  imports: [RouterLink, RouterLinkActive],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.fn{display:flex;flex-wrap:wrap;gap:var(--ww-s2) var(--ww-s4);list-style:none;margin:0 0 var(--ww-s3);padding:0}
    .fn a[aria-current=page]{font-weight:600}`],
  template: `
    <nav [attr.aria-label]="s.label"><ul class="fn">
      @for (l of links; track l.route) {
        <li><a [routerLink]="l.route" routerLinkActive [routerLinkActiveOptions]="{ exact: true }" #a="routerLinkActive" [attr.aria-current]="a.isActive ? 'page' : null">{{ l.label }}</a></li>
      }
    </ul></nav>
  `,
})
export class FoodNav {
  readonly s = food.nav;
  private readonly session = inject(Session);
  readonly links = [
    { route: '/food', label: food.nav.home, verb: 'pack_records.view' },
    { route: '/food/notice', label: food.nav.notice, verb: 'pack_records.view' },
    { route: '/food/broken-parts', label: food.nav.broken, verb: 'pack_records.view' },
    { route: '/food/settings', label: food.nav.settings, verb: 'food.view' }, // Run 15 R6 (FDA-15)
    { route: '/food/reviews', label: food.r7.reviews.link, verb: 'reviews.view' }, // Run 15 R7 (FDA-36)
  ].filter((l) => this.session.can(l.verb));
}

/**
 * Run 15 R5 (FDA-01-AC1, spec 4.1): /food (pack_records.view). The Food content version and the notice in force at the chosen site with its
 * statements as data (version, effective date, source as retrieved, "counsel to confirm"), then the four Food lists with their definitions: the
 * three reports (through the existing report screen, each shown to a holder of reports.view) and the broken and missing part records.
 */
@Component({
  selector: 'ww-food-home',
  imports: [RouterLink, FoodNav],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.fl{list-style:none;margin:0;padding:0}.fl li{border-top:1px solid var(--ww-border);padding:var(--ww-s2) 0}.fl p{margin:0}`],
  template: `
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    <ww-food-nav />
    @if (!site()) { <p class="ww-muted">{{ c.pickSite }}</p> }
    @else if (loading()) { <p class="ww-loading" role="status">{{ c.loading }}</p> }
    @else {
      @if (notice(); as n) {
        <section class="ww-card" aria-labelledby="food-notice-h" data-testid="food-notice">
          <h2 id="food-notice-h">{{ contentLine(n) }}</h2>
          <p>{{ noticeLine(n) }}</p>
          @for (g of groups(n); track g.code) {
            <h3>{{ g.label }}</h3>
            <ul [attr.data-group]="g.code">@for (st of g.items; track st.code) {
              <li>{{ st.text }} @if (st.counselToConfirm) { <span class="ww-chip ww-chip--neutral">{{ s.counsel }}</span> }</li>
            }</ul>
          }
          <p class="ww-hint">{{ reference(n) }}</p>
          <p><a routerLink="/food/notice">{{ s.confirmLink }}</a></p>
        </section>
      } @else { <p class="ww-muted" data-testid="food-no-notice">{{ s.noNotice }}</p> }
    }
    <section class="ww-card" aria-labelledby="food-lists-h">
      <h2 id="food-lists-h">{{ s.lists }}</h2>
      <ul class="fl">
        @for (l of lists; track l.route) {
          <li><p>@if (l.shown) { <a [routerLink]="l.route">{{ l.label }}</a> } @else { {{ l.label }} }</p><p class="ww-hint">{{ l.definition }}</p></li>
        }
      </ul>
      <p class="ww-hint">{{ s.suitability }}</p>
      <p class="ww-hint">{{ s.attach }}</p>
      <p class="ww-hint">{{ s.release }}</p>
    </section>
  `,
})
export class FoodHomePage {
  readonly s = food.home;
  readonly c = food.common;
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  readonly site = computed(() => this.session.siteId() || null);
  readonly notice = signal<FoodNotice | null>(null);
  readonly loading = signal(false);
  private readonly canReports = this.session.can('reports.view');
  private readonly defs: Record<string, { label: string; definition: string }> = {
    'food.unclassified_assets': { label: food.home.unclassified, definition: food.home.unclassifiedDef },
    'food.part_warnings': { label: food.home.warnings, definition: food.home.warningsDef },
    'food.part_approvals': { label: food.home.approvals, definition: food.home.approvalsDef },
    // Run 15 R6 (FDA-14, FDA-21, FDA-24)
    'food.skipped_release_steps': { label: food.home.releaseSkips, definition: food.home.releaseSkipsDef },
    'food.facility_repairs': { label: food.home.facilityRepairs, definition: food.home.facilityRepairsDef },
    'food.instruments_no_schedule': { label: food.home.instrumentsNoSchedule, definition: food.home.instrumentsNoScheduleDef },
  };
  readonly lists = [
    ...[...FOOD_REPORTS, ...FOOD_R6_REPORTS].map((r) => ({ route: r.route, shown: this.canReports, ...this.defs[r.code] })),
    { route: '/food/broken-parts', shown: true, label: food.home.broken, definition: food.home.brokenDef },
    // Run 15 R7 (FDA-36): the Food review tasks (reviews.view)
    { route: '/food/reviews', shown: this.session.can('reviews.view'), label: food.r7.reviews.link, definition: food.r7.reviews.linkDef },
  ];
  groups = noticeGroups;
  contentLine = (n: FoodNotice) => (n.contentVersion ? fmt(food.home.content, { version: n.contentVersion }) : food.home.contentUnknown);
  noticeLine = (n: FoodNotice) => fmt(food.home.noticeLine, { code: n.code, version: n.version, date: n.effectiveFrom });
  reference = (n: FoodNotice) => fmt(food.home.reference, { citation: n.citation });

  constructor() {
    effect(() => {
      void this.load(this.site());
    });
  }

  async load(site: string | null): Promise<void> {
    this.notice.set(null);
    if (!site) return;
    this.loading.set(true);
    try {
      this.notice.set(foodNoticeOf(await this.api.get<FoodNotice[]>('/packs/notices', { siteId: site })));
    } catch {
      this.notice.set(null); // no notice in force at the site: the empty state says so
    } finally {
      this.loading.set(false);
    }
  }
}

/** Run 15 R5 (FDA-01-AC1): /food/notice (pack_records.view): the Food notice through the shared ww-pack-notice (read and confirm). */
@Component({
  selector: 'ww-food-notice',
  imports: [RouterLink, PackNoticeComponent, FoodNav],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/food">{{ c.crumb }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    <ww-food-nav />
    <ww-pack-notice [noticeCode]="code" />
  `,
})
export class FoodNoticePage {
  readonly s = food.notice;
  readonly c = food.common;
  private readonly route = inject(ActivatedRoute);
  readonly code: string = (this.route.snapshot.data['noticeCode'] as string | undefined) ?? FOOD_NOTICE;
}
