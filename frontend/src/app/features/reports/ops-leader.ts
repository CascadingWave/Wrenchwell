import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { StateBanner } from '../../shell/ui';
import { DashboardTiles } from './dashboard-tile';
import { OpsLeaderView } from './reports-r3';
import { rpt } from './reports-strings';

/**
 * scr-rpt-ops-leader "Operations overview" (/reports/operations; RPT-20-AC1..AC7, K317): GET /reports/operations?siteId= answers the fixed
 * leader page, every tile from snapshots with the server's figure, as-of, RAG word and notice (a cost tile without the right says "Not available
 * for your role"; no budget says "No budget set up", never 0). The site filter offers the server's sites; the server refuses the baseline
 * Technician and Storeroom roles (the page shows the refusal, no figure).
 */
@Component({
  selector: 'ww-rpt-ops-leader',
  imports: [RouterLink, StateBanner, DashboardTiles],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" [attr.aria-label]="c.breadcrumb"><ol><li>{{ c.reports }}&ngsp;</li><li><a routerLink="/reports/dashboards">{{ rpt.dash.title }}</a>&ngsp;</li>
      <li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    @if (error(); as e) { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    @else if (view(); as v) {
      <form class="ww-filters" role="search" [attr.aria-label]="s.filters" (submit)="$event.preventDefault(); load()">
        <div class="ww-field"><label for="ops-site">{{ s.site }} <span class="ww-req">{{ c.opt }}</span></label>
          <select class="ww-select" id="ops-site" name="siteId" [value]="site()" (change)="site.set($any($event.target).value)">
            <option value="">{{ s.allSites }}</option>
            @for (st of v.sites; track st.id) { <option [value]="st.id" [selected]="st.id === site()">{{ st.name }}</option> }
          </select></div>
        <div class="ww-field"><button type="submit" class="ww-btn">{{ s.apply }}</button></div>
      </form>
      <p class="ww-asof">{{ v.scopeLabel }}</p>
      <ww-rpt-tiles [tiles]="v.tiles" [label]="s.title" />
    } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class OpsLeaderPage implements OnInit {
  readonly rpt = rpt;
  readonly s = rpt.ops;
  readonly c = rpt.common;
  private readonly api = inject(Api);
  private seq = 0;

  readonly view = signal<OpsLeaderView | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly site = signal('');

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    const seq = ++this.seq;
    this.error.set(null);
    try {
      const v = await this.api.get<OpsLeaderView>('/reports/operations', { siteId: this.site() || null });
      if (seq === this.seq) this.view.set(v);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (seq === this.seq) {
        this.view.set(null);
        this.error.set(x);
      }
    }
  }
}
