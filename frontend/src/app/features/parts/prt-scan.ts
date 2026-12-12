import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { StateBanner } from '../../shell/ui';
import { BinContentRow, BinStockRow, LedgerRow, PartView, PrtStatus, ScanResolution, itemsOf, qty, signedQty } from './parts-models';
import { prt } from './parts-strings';
import { PrtHazard } from './part-pick';
import { PartContextView } from './parts-r2-models';

/**
 * /parts/p/:code (the URL a part or bin label's QR encodes, through the top-level redirect p/:code; INV-08, INV-10): phone first (320 px, no
 * sideways scroll, ww-phone 48 px buttons). GET /inventory/scan/resolve?code= answers a part (shown with the hazard and Retired banners and its
 * stock by bin as cards) or a bin (what it holds per part, each linking to the part, and its recent movements). An unknown code, another organization's or one outside the caller's sites is the same
 * 404: "Code not found".
 */
@Component({
  selector: 'ww-prt-scan',
  imports: [RouterLink, StateBanner, PrtStatus, PrtHazard],
  changeDetection: ChangeDetectionStrategy.OnPush,
  preserveWhitespaces: true,
  styles: [`
    .prt-scan{max-width:480px;margin:0 auto;min-width:0;overflow-wrap:anywhere}
    .prt-scan h1{font-size:1.375rem}
    .prt-cards{list-style:none;padding:0;margin:0;display:grid;gap:var(--ww-s2)}
    .prt-cards li{border:1px solid var(--ww-border);border-radius:8px;padding:var(--ww-s3);background:var(--ww-surface, transparent)}
    .prt-cards strong{display:block}
  `],
  template: `
    <div class="prt-scan ww-phone">
      @if (loadError(); as e) {
        @if (e.kind === 'not-found') { <h1 id="page-h" tabindex="-1">{{ s.notFound }}</h1><p>{{ s.notFoundBody }}</p> }
        @else { <ww-state [error]="e" [what]="s.part" (retry)="load()" /> }
      } @else if (part(); as p) {
        <h1 id="page-h" tabindex="-1"><span class="ww-mono">{{ p.partNumber }}</span> {{ p.description }}</h1>
        <p><ww-prt-status [status]="p.status" /> <span class="ww-mono">{{ p.shortCode }}</span></p>
        @if (p.status === 'retired') {
          <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span><div><h2>{{ d.retiredTitle }}</h2><p>{{ d.retiredBody }}</p></div></div>
        }
        @if (p.hazardous) {
          <ww-prt-hazard [partId]="p.id" [sdsId]="sdsId()" [heading]="fmtText(d.hazardTitle, { part: p.partNumber })" [body]="d.hazardBody" />
        }
        <h2>{{ s.stock }}</h2>
        @if (stock().length) {
          <ul class="prt-cards">@for (b of stock(); track b.binId) {
            <li><strong class="ww-mono">{{ b.storeroomCode }} / {{ b.binCode }}</strong> {{ s.onHand }} {{ q(b.onHand) }} {{ p.baseUnitCode }}</li>
          }</ul>
        } @else { <p class="ww-muted">{{ s.noStock }}</p> }
        <p><a class="ww-btn" [routerLink]="['/parts', p.id]">{{ s.openPart }}</a></p>
      } @else if (bin(); as b) {
        <h1 id="page-h" tabindex="-1">{{ fmtText(s.bin, { room: b.storeroomCode ?? '', bin: b.binCode ?? '' }) }}</h1>
        <p class="ww-mono">{{ b.code }}</p>
        <h2>{{ s.contents }}</h2>
        @if (contents().length) {
          <ul class="prt-cards">@for (c of contents(); track c.partId) {
            <li><a class="ww-rec ww-mono" [routerLink]="['/parts', c.partId]">{{ c.partNumber }}</a> {{ c.description }} <ww-prt-status [status]="c.status" />
              @if (c.hazardous) { <span class="ww-chip ww-chip--warning">{{ l.hazardChip }}</span> } <strong class="ww-num">{{ s.onHand }} {{ q(c.onHand) }}</strong></li>
          }</ul>
        } @else { <p class="ww-muted">{{ s.empty }}</p> }
        <h2>{{ s.moves }}</h2>
        @if (moves().length) {
          <ul class="prt-cards">@for (t of moves(); track t.id) {
            <li><strong class="ww-mono">{{ t.partNumber }}</strong> {{ kindWord(t.kind) }} {{ sq(t.quantityBase) }} {{ t.unitCode }} <span class="ww-hint">{{ when(t.recordedAt) }}</span></li>
          }</ul>
        } @else { <p class="ww-muted">{{ s.noMoves }}</p> }
        <p><a class="ww-btn" routerLink="/parts/stock/ledger" [queryParams]="{ binId: b.id }">{{ s.openLedger }}</a></p>
      } @else { <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ c.loading }}</div></div> }
    </div>
  `,
})
export class PrtScan implements OnInit {
  readonly s = prt.scan;
  readonly d = prt.detail;
  readonly l = prt.list;
  readonly c = prt.common;
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly title = inject(Title);
  private readonly code = inject(ActivatedRoute).snapshot.paramMap.get('code') ?? '';
  readonly loadError = signal<ApiError | null>(null);
  readonly part = signal<PartView | null>(null);
  readonly stock = signal<BinStockRow[]>([]);
  readonly bin = signal<ScanResolution | null>(null);
  readonly moves = signal<LedgerRow[]>([]);
  readonly contents = signal<BinContentRow[]>([]);
  /** Run 5 R2b: the current safety data sheet of a hazardous part (GET /parts/{id}/context), or null. */
  readonly sdsId = signal<string | null>(null);

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    void this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    try {
      const r = await this.api.get<ScanResolution>('/inventory/scan/resolve', { code: this.code });
      if (r.kind === 'part') {
        const [p, s] = await Promise.all([this.api.get<PartView>(`/parts/${r.id}`), this.api.get<unknown>(`/parts/${r.id}/stock`)]);
        this.stock.set(itemsOf<BinStockRow>(s));
        this.part.set(p);
        if (p.hazardous) void this.api.get<PartContextView>(`/parts/${r.id}/context`).then((c) => this.sdsId.set(c?.currentSdsId ?? null), () => undefined);
      } else {
        const [contents, moves] = await Promise.all([this.api.get<unknown>(`/inventory/locations/${r.id}/stock`),
          this.api.get<unknown>('/inventory/transactions', { binId: r.id, take: 20 }).catch(() => [])]);
        this.contents.set(itemsOf<BinContentRow>(contents));
        this.moves.set(itemsOf<LedgerRow>(moves));
        this.bin.set(r);
      }
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.loadError.set(x);
    }
  }

  q = (n: number) => qty(n);
  sq = (n: number) => signedQty(n);
  kindWord = (k: string) => prt.kinds[k] ?? k;
  fmtText = (t: string, v: Record<string, string | number | null | undefined>) => fmt(t, v);
  when = (iso: string) => {
    const zone = this.session.me()?.organization.defaultTimeZone ?? 'UTC';
    const t = new Date(iso);
    return Number.isNaN(t.getTime()) ? iso : `${t.toLocaleString('en-US', { dateStyle: 'medium', timeStyle: 'short', timeZone: zone })} (${zone})`;
  };
}
