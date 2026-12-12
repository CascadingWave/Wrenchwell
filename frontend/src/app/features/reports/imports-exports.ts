import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { StateBanner } from '../../shell/ui';
import { formatWhen, humanize, linkParts } from './reports-models';
import { ImportExportCatalog, ImportExportEntry, countText } from './reports-r3';
import { rpt } from './reports-strings';

/**
 * scr-imp-catalog "Imports and exports" (/reports/imports-exports; PLT-31-AC1/AC8): GET /reports/imports-exports, every entry the server's:
 * its permission (plus what it also requires), the row limit in force (the rule value) and whether the CALLER may run it ("Available" or
 * "Needs permission", never hidden and never a working action). An entry with its own import path (the PM schedules seam) states and links
 * it. Search filters the server list on the screen.
 */
@Component({
  selector: 'ww-rpt-imports-exports',
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`td{overflow-wrap:anywhere}`],
  template: `
    <nav class="ww-crumbs" [attr.aria-label]="c.breadcrumb"><ol><li>{{ c.reports }}&ngsp;</li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      <div class="ww-actions"><a class="ww-btn" routerLink="/reports/imports-exports/onboarding">{{ s.onboarding }}</a></div></div>
    @if (error(); as e) { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    @else if (view(); as v) {
      <form class="ww-filters" role="search" [attr.aria-label]="s.filters" (submit)="$event.preventDefault()">
        <div class="ww-field"><label for="ie-q">{{ s.search }} <span class="ww-req">{{ c.opt }}</span></label>
          <input class="ww-input" id="ie-q" type="search" name="q" [value]="q()" (input)="q.set($any($event.target).value)"></div>
      </form>
      @if (v.asOf) { <p class="ww-asof">{{ asOf(v.asOf) }}</p> }
      @for (sec of sections(); track sec.key) {
        <section [attr.aria-labelledby]="'ie-' + sec.key">
          <h2 [id]="'ie-' + sec.key">{{ sec.title }}</h2>
          @if (!sec.items.length) { <p class="ww-hint">{{ s.empty }}</p> }
          @else {
            <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ sec.title }}</caption>
              <thead><tr><th scope="col">{{ s.name }}</th><th scope="col">{{ s.kind }}</th><th scope="col">{{ s.area }}</th><th scope="col">{{ s.permission }}</th>
                <th scope="col" class="ww-r">{{ s.limit }}</th><th scope="col">{{ s.forYou }}</th></tr></thead>
              <tbody>
                @for (x of sec.items; track x.code) {
                  <tr>
                    <td class="ww-rec">{{ x.title }}
                      @if (x.note) { <span class="ww-hint">{{ x.note }}</span> }
                      @if (x.allowed && link(x); as l) { <a [routerLink]="l.path" [queryParams]="l.query">{{ s.open }}</a> }&ngsp;</td>
                    <td>{{ x.direction === 'import' ? s.import : s.export }}&ngsp;</td>
                    <td>{{ area(x.area) }}&ngsp;</td>
                    <td>{{ permissionText(x) }}&ngsp;</td>
                    <td class="ww-r">{{ x.limit === null ? s.noLimit : count(x.limit) }}&ngsp;</td>
                    <td><span [class]="'ww-status ww-status--' + (x.allowed ? 'success' : 'neutral')">{{ x.allowed ? s.available : s.needs }}</span>&ngsp;</td>
                  </tr>
                }
              </tbody></table></div>
          }
        </section>
      }
    } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class ImportsExportsPage implements OnInit {
  readonly s = rpt.impexp;
  readonly c = rpt.common;
  private readonly api = inject(Api);
  private readonly session = inject(Session);

  readonly view = signal<ImportExportCatalog | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly q = signal('');

  readonly sections = computed(() => {
    const v = this.view();
    const q = this.q().trim().toLowerCase();
    const hit = (x: ImportExportEntry) => !q || `${x.title} ${x.code} ${x.area} ${x.permission}`.toLowerCase().includes(q);
    return [
      { key: 'imports', title: this.s.imports, items: (v?.imports ?? []).filter(hit) },
      { key: 'exports', title: this.s.exports, items: (v?.exports ?? []).filter(hit) },
    ];
  });

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      const v = await this.api.get<ImportExportCatalog>('/reports/imports-exports');
      this.view.set({ imports: v?.imports ?? [], exports: v?.exports ?? [], asOf: v?.asOf ?? null });
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.error.set(x);
    }
  }

  count = countText;
  area = humanize;
  asOf = (iso: string) => fmt(this.s.asOf, { when: formatWhen(iso, this.session.me()?.organization?.defaultTimeZone ?? 'UTC') });
  permissionText = (x: ImportExportEntry) => [x.permission, ...(x.alsoRequires ?? [])].join(' + ');
  /** A frontend route of the entry (the seam's own import page); an API path is not a page. */
  link = (x: ImportExportEntry) => (x.route && !x.route.startsWith('/api/') ? linkParts(x.route) : null);
}
