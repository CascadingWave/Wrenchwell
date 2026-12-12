import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { StateBanner } from '../../shell/ui';
import { linkParts } from './reports-models';
import { CatalogFamily, CatalogItem, CatalogView, frontendLink } from './reports-r3';
import { rpt } from './reports-strings';
import { MyExports } from './report-exports';

/**
 * scr-rpt-catalog "Report catalog" (/reports/catalog; RPT-01-AC1/AC3/AC6, A11/K315): GET /reports/catalog, grouped by the server's families.
 * The list is the server's: a report the caller cannot source is absent (never greyed); a report that is not set up states the server's reason
 * and has no run link. Each available report opens the viewer /reports/catalog/<code>; a KPI-linked report links its KPI definition screen.
 * Search and Family filter the server list on the screen (no extra request).
 */
@Component({
  selector: 'ww-rpt-catalog',
  imports: [RouterLink, StateBanner, MyExports],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`td{overflow-wrap:anywhere}`],
  template: `
    <nav class="ww-crumbs" [attr.aria-label]="c.breadcrumb"><ol><li>{{ c.reports }}&ngsp;</li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    @if (error(); as e) { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    @else if (view(); as v) {
      <form class="ww-filters" role="search" [attr.aria-label]="s.filters" (submit)="$event.preventDefault()">
        <div class="ww-field"><label for="cat-q">{{ s.search }} <span class="ww-req">{{ c.opt }}</span></label>
          <input class="ww-input" id="cat-q" type="search" name="q" [value]="q()" (input)="q.set($any($event.target).value)"></div>
        <div class="ww-field"><label for="cat-family">{{ s.family }} <span class="ww-req">{{ c.opt }}</span></label>
          <select class="ww-select" id="cat-family" name="family" [value]="family()" (change)="family.set($any($event.target).value)">
            <option value="">{{ s.allFamilies }}</option>
            @for (f of v.families; track f.family) { <option [value]="f.family" [selected]="f.family === family()">{{ f.title }}</option> }
          </select></div>
      </form>
      @if (!v.families.length) { <div class="ww-empty"><h2>{{ s.none }}</h2></div> }
      @else if (!shown().length) { <div class="ww-empty"><h2>{{ s.empty }}</h2><p>{{ s.emptyBody }}</p></div> }
      @else {
        @for (f of shown(); track f.family) {
          <section [attr.aria-labelledby]="'cat-f-' + f.family">
            <h2 [id]="'cat-f-' + f.family">{{ f.title }}</h2>
            <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ f.title }}</caption>
              <thead><tr><th scope="col">{{ s.report }}</th><th scope="col">{{ s.description }}</th><th scope="col">{{ s.basis }}</th><th scope="col">{{ s.definition }}</th></tr></thead>
              <tbody>
                @for (r of f.items; track r.code) {
                  <tr>
                    <td class="ww-rec">@if (r.available) { <a [routerLink]="['/reports/catalog', r.code]">{{ r.title }}</a> } @else { {{ r.title }} }&ngsp;</td>
                    <td>{{ r.description }}
                      @if (!r.available) { <span class="ww-chip ww-chip--neutral">{{ s.notSetUp }}</span> @if (r.reason) { {{ r.reason }} } }&ngsp;</td>
                    <td>{{ r.live ? s.live : s.snapshot }}&ngsp;</td>
                    <td>@if (definition(r); as d) { <a [routerLink]="d.path" [queryParams]="d.query">{{ s.definition }}</a> } @else { {{ c.none }} }&ngsp;</td>
                  </tr>
                }
              </tbody></table></div>
          </section>
        }
        <p class="ww-hint">{{ countText() }}</p>
      }
      <!-- Run 7 R3 (ONB-R7-8): the person's queued exports -->
      <ww-rpt-my-exports />
    } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class CatalogPage implements OnInit {
  readonly s = rpt.catalog;
  readonly c = rpt.common;
  private readonly api = inject(Api);

  readonly view = signal<CatalogView | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly q = signal('');
  readonly family = signal('');

  readonly shown = computed<CatalogFamily[]>(() => {
    const q = this.q().trim().toLowerCase();
    const fam = this.family();
    return (this.view()?.families ?? [])
      .filter((f) => !fam || f.family === fam)
      .map((f) => ({ ...f, items: f.items.filter((r) => !q || `${r.title} ${r.description} ${r.code}`.toLowerCase().includes(q)) }))
      .filter((f) => f.items.length > 0);
  });
  readonly countText = computed(() => fmt(this.s.count, { count: this.shown().reduce((n, f) => n + f.items.length, 0) }));

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      const v = await this.api.get<CatalogView>('/reports/catalog');
      this.view.set({ families: v?.families ?? [], count: v?.count ?? 0 });
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.error.set(x);
    }
  }

  /** The KPI definition screen of a KPI-linked report (the built definitionLink is an API-style path: made a frontend route). */
  definition(r: CatalogItem): ReturnType<typeof linkParts> {
    if (r.kpiCode) return linkParts(`/reports/kpi/${r.kpiCode}/versions`);
    return linkParts(frontendLink(r.definitionLink));
  }
}
