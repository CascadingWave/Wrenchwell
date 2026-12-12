import { ChangeDetectionStrategy, Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { tec } from '../../core/strings/technician';
import { w5 } from '../../core/strings/work-orders-r5a';
import { WorkOrderAssetLine, WorkOrderView, siteTime } from './models';
import { AssetHistoryItem, AssetLineR5a, itemsOf } from './models-r5a';

/** Five at a time (WOM-16 AC4: the five most recent failures first; bounded so a busy asset opens fast). */
const PAGE = 5;

interface AssetPage {
  items: AssetHistoryItem[];
  next: string | null;
  busy: boolean;
  failed: boolean;
}

/**
 * The Asset history section of scr-wom-execute (WOM-16 AC4; WorkOrders spec 7.5, 9.1; contract F73, F75): per asset on the
 * order, the five most recent orders with a failure on it (the caller's sites only), then Load more by cursor, and a link to
 * the asset's full history.
 */
@Component({
  selector: 'ww-wo-asset-history',
  imports: [RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    :host{display:block;min-width:0}
    p,li,h3{overflow-wrap:anywhere}
    .ww-r5-asset{border-top:1px solid var(--ww-border);padding:var(--ww-s2) 0;min-width:0}
    .ww-r5-asset h3{font-size:1rem;margin:0 0 var(--ww-s1)}
    .ww-r5-asset ul{margin:0 0 var(--ww-s2);padding-left:var(--ww-s4)}
    .ww-r5-asset li{margin-bottom:var(--ww-s1)}
    .ww-r5-asset a{display:inline-flex;align-items:center;min-height:44px}
    .ww-actions{flex-wrap:wrap}
  `],
  template: `
    <section class="ww-card" aria-labelledby="ah-h">
      <h2 id="ah-h">{{ s.title }}</h2>
      @if (!lines().length) {
        <p class="ww-muted">{{ w5.down.noAssets }}</p>
      } @else {
        <p class="ww-hint">{{ s.intro }}</p>
        @for (a of lines(); track a.lineId) {
          <div class="ww-r5-asset">
            <h3 [id]="'ah-a-' + a.lineId">{{ assetName(a) }}</h3>
            @if (pages()[a.assetId]; as p) {
              @if (p.items.length) {
                <ul [attr.aria-labelledby]="'ah-a-' + a.lineId">
                  @for (h of p.items; track $index) { <li><span class="ww-mono">{{ h.number }}</span> {{ h.title }}@if (whenText(h); as wt) { <span class="ww-hint"> - {{ wt }}</span> }</li> }
                </ul>
              } @else if (!p.failed) { <p class="ww-muted">{{ s.none }}</p> }
              @if (p.failed) {
                <p class="ww-error" role="alert">{{ s.loadFailed }}</p>
                <div class="ww-actions"><button type="button" class="ww-btn" [disabled]="p.busy" (click)="more(a, !p.items.length)">{{ c.tryAgain }}</button></div>
              } @else if (p.next) {
                <div class="ww-actions"><button type="button" class="ww-btn" [disabled]="p.busy" [attr.aria-describedby]="'ah-a-' + a.lineId" (click)="more(a, false)">{{ s.loadMore }}</button></div>
              }
            } @else {
              <div role="status" aria-live="polite"><div class="ww-loading">{{ c.loading }}</div></div>
            }
            <p><a [routerLink]="['/assets', a.assetId]">{{ seeAll(a) }}</a></p>
          </div>
        }
      }
    </section>
  `,
})
export class WoAssetHistory {
  readonly view = input.required<WorkOrderView>();

  readonly s = w5.history;
  readonly w5 = w5;
  readonly c = tec.common;
  private readonly api = inject(Api);

  readonly pages = signal<Record<string, AssetPage>>({});
  readonly zone = computed(() => this.view().siteTimeZone || 'UTC');
  readonly lines = computed(() => (this.view().assets as AssetLineR5a[]).filter((a) => !a.removed && !a.removedAt));
  /** The assets on the order as one value, so a reload of the same order does not fetch the history again. */
  private readonly assetKey = computed(() => `${this.view().id}|${this.lines().map((a) => a.assetId).join(',')}`);

  constructor() {
    effect(() => {
      this.assetKey();
      untracked(() => {
        this.pages.set({});
        for (const a of this.lines()) void this.more(a, true);
      });
    });
  }

  assetName = (a: WorkOrderAssetLine) => `${a.tag || a.shortCode} ${a.name}`.trim();
  seeAll = (a: WorkOrderAssetLine) => fmt(this.s.seeAll, { name: this.assetName(a) });

  whenText(h: AssetHistoryItem): string {
    const at = h.failureOccurredAt ?? h.completedAt;
    return at ? siteTime(at, this.zone()).slice(0, 10) : '';
  }

  private set(assetId: string, p: AssetPage): void {
    this.pages.set({ ...this.pages(), [assetId]: p });
  }

  /** The first page (fresh) or the next one by cursor. */
  async more(a: WorkOrderAssetLine, fresh: boolean): Promise<void> {
    const cur = this.pages()[a.assetId];
    const before = fresh ? null : cur?.next ?? null;
    if (cur) this.set(a.assetId, { ...cur, busy: true, failed: false });
    const q = `assetId=${encodeURIComponent(a.assetId)}&limit=${PAGE}` + (before ? `&before=${encodeURIComponent(before)}` : '');
    try {
      const body = await this.api.get<unknown>(`/work-orders/${this.view().id}/asset-history?${q}`);
      const items = itemsOf<AssetHistoryItem>(body);
      const next = (body as { nextCursor?: string | null } | null)?.nextCursor ?? null;
      const prev = fresh ? [] : this.pages()[a.assetId]?.items ?? [];
      this.set(a.assetId, { items: [...prev, ...items], next, busy: false, failed: false });
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const p = this.pages()[a.assetId];
      this.set(a.assetId, { items: p?.items ?? [], next: p?.next ?? null, busy: false, failed: true });
    }
  }
}
