import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, inject, signal } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { s6 } from '../../core/strings/safety-r6';
import { StateBanner } from '../../shell/ui';
import { attachmentUrl } from './parts-r2-models';
import { messageOf } from './parts-models';
import { prt2 } from './parts-r2-strings';

/** Run 12 R6 (SAF-64 AC3, K-SDS6): one chemical of an area's sheet list (GET /inventory/sds/areas/{id}). */
export interface SdsAreaItem {
  partId: string;
  description: string;
  sheetId: string | null;
  revisionLabel: string | null;
  receivedOn: string | null;
}

export interface SdsAreaView {
  locationNodeId: string;
  items: SdsAreaItem[];
  emptyText: string | null;
}

/**
 * Run 12 R6 (SAF-64 AC3, K-SDS6; F919): the safety data sheets of an area (/parts/sds/areas/:id, inventory.view): the current sheet of each
 * chemical recorded as used there, its revision and date received, each sheet opened through the part attachment route (surface area_list,
 * one access row per read, written by the server before the bytes). "Print area sheets" is a POST (the server records the print,
 * inventory.sds.list_printed) and only then opens the browser's print dialog; a refused record prints nothing. The server's empty text is
 * printed verbatim. One column at phone width.
 */
@Component({
  selector: 'ww-sds-area',
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`:host{display:block;min-width:0}td{overflow-wrap:anywhere}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/parts">{{ p.crumb }}</a></li><li aria-current="page">{{ s.areaTitle }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.areaTitle }}</h1><p class="ww-sub">{{ s.areaIntro }}</p></div>
      @if (view()?.items?.length) { <div class="ww-actions"><button type="button" class="ww-btn ww-btn--primary" [disabled]="busy()" (click)="print()">{{ s.print }}</button></div> }</div>
    @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ s.printFailed }}</h2><p>{{ f }}</p></div></div> }
    @if (notice(); as n) { <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ n }}</p></div> }
    <ww-state [error]="error()" [what]="s.areaTitle" (retry)="load()" />
    @if (view(); as v) {
      @if (!v.items.length) { <div class="ww-empty"><h2>{{ v.emptyText }}</h2></div> }
      @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.areaTitle }}</caption>
          <thead><tr><th scope="col">{{ s.chemical }}</th><th scope="col">{{ s.revision }}</th><th scope="col">{{ s.received }}</th><th scope="col">{{ s.sheet }}</th></tr></thead>
          <tbody>@for (i of v.items; track i.partId) {
            <tr><td><a class="ww-rec" [routerLink]="['/parts', i.partId]">{{ i.description }}</a></td><td>{{ i.revisionLabel ?? dash }}</td><td>{{ i.receivedOn ?? dash }}</td>
              <td>@if (i.sheetId) { <a [href]="sheetUrl(i)" target="_blank" rel="noopener" [attr.aria-label]="openName(i)">{{ s.openSheet }}</a> } @else { {{ dash }} }</td></tr>
          }</tbody></table></div>
      }
    } @else if (!error()) { <div class="ww-loading" role="status">{{ p.loading }}</div> }
  `,
})
export class SdsAreaPage implements OnInit {
  readonly s = s6.sds;
  readonly p = { crumb: s6.sds.partsCrumb, loading: prt2.common.loading };
  readonly dash = prt2.common.dash;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly destroyRef = inject(DestroyRef);
  private id = '';
  readonly view = signal<SdsAreaView | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly busy = signal(false);
  readonly failure = signal<string | null>(null);
  readonly notice = signal<string | null>(null);
  sheetUrl = (i: SdsAreaItem) => `${attachmentUrl(i.partId, i.sheetId ?? '')}?surface=area_list`;
  openName = (i: SdsAreaItem) => fmt(s6.sds.openSheetName, { part: i.description });

  ngOnInit(): void {
    const sub = this.route.paramMap.subscribe((m) => {
      this.id = m.get('id') ?? '';
      void this.load();
    });
    this.destroyRef.onDestroy(() => sub.unsubscribe());
  }

  async load(): Promise<void> {
    this.error.set(null);
    this.view.set(null);
    try {
      this.view.set(await this.api.get<SdsAreaView>(`/inventory/sds/areas/${encodeURIComponent(this.id)}`));
    } catch (x) {
      this.error.set(x as ApiError);
    }
  }

  /** POST .../print records the print first; the browser's print dialog opens only after the server answered (no row, no print). */
  async print(): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.failure.set(null);
    this.notice.set(null);
    try {
      const v = await this.api.post<SdsAreaView>(`/inventory/sds/areas/${encodeURIComponent(this.id)}/print`, {});
      if (v && Array.isArray(v.items)) this.view.set(v);
      this.notice.set(s6.sds.printed);
      setTimeout(() => window.print());
    } catch (x) {
      this.failure.set(x instanceof ApiError ? messageOf(x, s6.sds.printFailed) : s6.sds.printFailed);
    } finally {
      this.busy.set(false);
    }
  }
}
