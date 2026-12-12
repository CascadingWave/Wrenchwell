import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import { fmt } from '../../core/i18n';
import { Sparkline } from './charts/sparkline';
import { RagStatus } from './rag-status';
import { formatValue, linkParts } from './reports-models';
import { DashboardTile, frontendLink } from './reports-r3';
import { rpt } from './reports-strings';

/**
 * Run 6 R3b one dashboard tile (Home, a dashboard, the operations overview; RPT-19-AC3/AC4, RPT-20, RPT-22-AC2/AC3). The tile is RESOLVED by
 * the server with the viewer's access: the figure, the RAG word, the as-of text, the notice ("Not available for your role", "No data this
 * period", "Not set up", "This report was retired", "You do not have access to this tile") and the link are printed verbatim. A tile without a
 * figure says so in words, never 0; a restricted tile shows no number, no trend and no link; a live list carries no as-of.
 */
@Component({
  selector: 'ww-rpt-tile',
  imports: [RouterLink, RagStatus, Sparkline],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    :host{display:block;min-width:0}
    .rpt-tile{height:100%;display:flex;flex-direction:column;gap:var(--ww-s1);min-width:0;box-sizing:border-box}
    .rpt-tile h3{margin:0;overflow-wrap:anywhere}
    .rpt-fig{font-size:28px;font-weight:600;line-height:1.2;margin:0;overflow-wrap:anywhere}
    .rpt-notice{margin:0;color:var(--ww-mid)}
    .rpt-tile p{margin:0}
    .rpt-links{display:flex;flex-wrap:wrap;gap:var(--ww-s3);margin-top:auto}
  `],
  template: `
    @let t = tile();
    <article class="ww-card rpt-tile" [attr.aria-label]="t.title || null" [attr.data-tile]="t.ref">
      @if (t.title) { <h3 class="ww-h3">{{ t.title }}</h3> }
      @if (t.notice) {
        <p class="rpt-notice">{{ t.notice }}</p>
      } @else if (t.kind === 'note') {
        <p>{{ t.ref }}</p>
      } @else if (hasValue()) {
        <p class="rpt-fig">{{ figure() }}</p>
      } @else {
        <p class="rpt-notice">{{ s.noData }}</p>
      }
      @if (!t.restricted && t.ragText) { <p><ww-rpt-rag [rag]="t.rag" [text]="t.ragText" /></p> }
      @if (!t.restricted && trendValues().length > 1) { <ww-sparkline [values]="trendValues()" [label]="sparkLabel()" /> }
      @if (!t.restricted && t.kind !== 'note') {
        @if (t.live) { <p class="ww-asof">{{ s.live }}</p> }
        @else if (t.asOfText) { <p class="ww-asof">{{ t.asOfText }}</p> }
      }
      @if (!t.restricted && (link() || definition())) {
        <p class="rpt-links">
          @if (link(); as l) { <a [routerLink]="l.path" [queryParams]="l.query">{{ linkText() }}</a> }
          @if (definition(); as d) { <a [routerLink]="d.path" [queryParams]="d.query">{{ definitionText() }}</a> }
        </p>
      }
    </article>
  `,
})
export class DashboardTileCard {
  readonly s = rpt.tile;
  readonly tile = input.required<DashboardTile>();

  readonly hasValue = computed(() => typeof this.tile().value === 'number' && Number.isFinite(this.tile().value));
  readonly figure = computed(() => formatValue(this.tile().value as number, this.tile().unit ?? 'count'));
  readonly trendValues = computed(() => (this.tile().trend ?? []).map((p) => (typeof p.value === 'number' ? p.value : null)));
  readonly sparkLabel = computed(() => fmt(this.s.sparkline, { title: this.tile().title, n: this.trendValues().length }));
  readonly link = computed(() => linkParts(frontendLink(this.tile().link)));
  readonly definition = computed(() => {
    const t = this.tile();
    if (t.versionNo === null || t.versionNo === undefined) return null;
    const d = linkParts(frontendLink(t.definitionLink));
    return d && d.path !== this.link()?.path ? d : null;
  });
  readonly linkText = computed(() => (this.tile().kind === 'kpi' ? this.s.viewTrend : this.tile().kind === 'list' ? this.s.openList : this.s.openReport));
  readonly definitionText = computed(() => fmt(this.s.definition, { n: this.tile().versionNo ?? '' }));
}

/** The tiles of a dashboard in the server's position order (a responsive grid; one column on a phone, no sideways scroll). */
@Component({
  selector: 'ww-rpt-tiles',
  imports: [DashboardTileCard],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`:host{display:block;min-width:0}
    .rpt-grid{list-style:none;margin:0;padding:0;display:grid;grid-template-columns:repeat(auto-fill,minmax(min(100%,240px),1fr));gap:var(--ww-s3)}
    .rpt-grid>li{min-width:0;display:block}`],
  template: `
    <ul class="rpt-grid" [attr.aria-label]="label() || null">
      @for (t of ordered(); track $index) { <li><ww-rpt-tile [tile]="t" /></li> }
    </ul>
  `,
})
export class DashboardTiles {
  readonly tiles = input<DashboardTile[]>([]);
  readonly label = input('');
  readonly ordered = computed(() => [...this.tiles()].sort((a, b) => a.position - b.position));
}
