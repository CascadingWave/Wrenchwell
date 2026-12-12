import { ChangeDetectionStrategy, Component, DestroyRef, Injectable, OnInit, WritableSignal, computed, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { DirtyTracker } from '../../shell/dirty';
import { OpApi } from '../work-orders/op-api';
import { LocationView, OpAttempt, decimal, itemsOf, messageOf } from '../parts/parts-models';
import { CountLine, PURCHASING_FORMS, PoLineView, PurchaseOrderListRow, PurchaseOrderView, ReceiptView, heldTotal, listOf, price, qtyText, receivePreview, stepOf } from './pur-models';
import { pur } from './pur-strings';
import { MatDialog } from '@angular/material/dialog';
import { withWarningReason } from '../parts/part-check-warning';

const RECEIVABLE = ['sent', 'partially_received'];

/** The receive wizard's entries across its step routes (kept for the session of the wizard; nothing posts until Receive). */
@Injectable({ providedIn: 'root' })
export class ReceiveDraft {
  readonly order = signal<PurchaseOrderView | null>(null);
  readonly poNumber = signal('');
  readonly packingSlip = signal('');
  readonly note = signal('');
  readonly counts = signal<Record<string, string>>({});
  readonly slipPrices = signal<Record<string, string>>({});
  readonly bins = signal<Record<string, string>>({});
  readonly expires = signal<Record<string, string>>({});
  readonly result = signal<ReceiptView | null>(null);
  /** One receipt attempt: a retry after a lost answer sends the same X-Client-Operation-Id (the receipt's idempotency key). */
  readonly attempt = new OpAttempt();

  reset(): void {
    this.order.set(null);
    this.poNumber.set('');
    this.packingSlip.set('');
    this.note.set('');
    this.counts.set({});
    this.slipPrices.set({});
    this.bins.set({});
    this.expires.set({});
    this.result.set(null);
    this.attempt.done();
  }
}

/**
 * scr-wiz-po-receive (/purchasing/receiving/new/step/:n; INV-24, INV-11; PUR s.7): 5 steps, one route each, nothing posted until the last:
 * 1 "Find the order" (type or scan the purchase order number), 2 "Count what arrived" (Received now per line, packing slip, note; Ordered,
 * Received so far, Backorder after), 3 "Check differences" (at tolerance 0 the excess over the open quantity and a price other than the order
 * price are held for approval; "Not needed" when nothing differs: the step keeps its number), 4 "Put away" (Bin per line, MAIN by default,
 * Expires on), 5 "Review and receive" ("Receive"). The server decides what is held and refuses a receiver who requested or approved the
 * order (409 receiver_conflict, shown as sent). Phone first: one column, line cards, no sideways scroll at 320 px.
 */
@Component({
  selector: 'ww-rcv-wizard',
  imports: [RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  preserveWhitespaces: true,
  styles: [`
    :host{display:block;min-width:0;max-width:100%;overflow-wrap:anywhere}
    .rw-steps{list-style:none;margin:0 0 var(--ww-s4);padding:0;display:flex;flex-wrap:wrap;gap:var(--ww-s1) var(--ww-s3)}
    .rw-steps li{font-size:14px;color:var(--ww-mid);min-width:0}.rw-steps li[aria-current="step"]{color:var(--ww-ink);font-weight:600}
    .rw-form{min-width:0;max-width:640px}
    .rw-form .ww-input,.rw-form .ww-select,.rw-form .ww-textarea{width:100%;max-width:100%;box-sizing:border-box}
    .rw-cards{list-style:none;margin:0 0 var(--ww-s3);padding:0;display:grid;gap:var(--ww-s2)}
    .rw-cards > li{border:1px solid var(--ww-border);border-radius:8px;padding:var(--ww-s3);min-width:0}
    .rw-facts{display:flex;flex-wrap:wrap;gap:var(--ww-s1) var(--ww-s3);margin:var(--ww-s1) 0}
    .rw-acts{display:flex;flex-wrap:wrap;gap:var(--ww-s2);margin-top:var(--ww-s3)}
    @media (max-width:480px){.rw-acts .ww-btn{flex:1 1 100%;min-height:48px}}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/purchasing/receiving">{{ rl.title }}</a></li><li aria-current="page">{{ w.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ w.title }}</h1><p class="ww-sub">{{ w.intro }}</p></div></div>
    @if (d.result(); as r) {
      <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><div><h2>{{ fmtText(w.posted, { number: r.number }) }}</h2>
        @if (heldIn(r); as n) { <p>{{ fmtText(w.willHold, { n: n }) }}</p> }</div></div>
      <div class="rw-acts">
        @if (labelParts(r); as ids) { <a class="ww-btn" routerLink="/parts/labels" [queryParams]="{ partIds: ids }">{{ w.printLabels }}</a> }
        @if (r.purchaseOrderId) { <a class="ww-btn" [routerLink]="['/purchasing/orders', r.purchaseOrderId]">{{ w.openReceipt }}</a> }
        <button type="button" class="ww-btn" (click)="another()">{{ w.another }}</button>
      </div>
    } @else {
      <ol class="rw-steps" [attr.aria-label]="w.formLabel">
        @for (name of w.steps; track name; let i = $index) {
          <li [attr.aria-current]="step() === i + 1 ? 'step' : null">{{ i + 1 }} {{ name }}: {{ stepState(i + 1) }}</li>
        }
      </ol>
      <form class="ww-form rw-form" [attr.data-ww-form]="key" [attr.aria-label]="w.formLabel" (submit)="$event.preventDefault(); next()" novalidate>
        <h2 id="rw-h" tabindex="-1">{{ fmtText(w.stepOf, { n: step() }) }}: {{ w.steps[step() - 1] }}</h2>
        @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h3>{{ w.failed }}</h3><p>{{ f }}</p></div></div> }
        @let e = errs();
        @switch (step()) {
          @case (1) {
            <div class="ww-field" [class.is-invalid]="!!e['po']"><label for="rw-po">{{ w.poNumber }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input ww-mono" id="rw-po" name="poNumber" autocomplete="off" maxlength="40" [value]="d.poNumber()" (input)="typed($any($event.target).value)"
                [attr.aria-invalid]="e['po'] ? 'true' : null" [attr.aria-describedby]="e['po'] ? 'rw-po-h rw-po-e' : 'rw-po-h'">
              <span class="ww-hint" id="rw-po-h">{{ w.poHint }}</span>
              @if (e['po']) { <span class="ww-error" id="rw-po-e">{{ e['po'] }}</span> }</div>
            @if (d.order(); as po) {
              <div class="rw-facts" role="status"><span>{{ w.vendor }}: {{ po.vendorName }}</span><span>{{ w.state }}: {{ ps[po.state] ?? po.state }}</span>
                <span>{{ fmtText(w.openLines, { n: openLines().length }) }}</span></div>
            }
          }
          @case (2) {
            <p class="ww-mono">{{ d.order()?.number }}</p>
            @if (e['counts']) { <p class="ww-error" role="alert">{{ e['counts'] }}</p> }
            <ul class="rw-cards">
              @for (l of openLines(); track l.id) {
                <li><strong class="ww-mono">{{ l.partNumber ?? '' }}</strong> {{ l.description }}
                  <p class="rw-facts"><span>{{ w.ordered }}: {{ q(l.quantityOrdered) }}</span><span>{{ w.soFar }}: {{ q(l.receivedQty) }}</span></p>
                  <div class="ww-field" [class.is-invalid]="!!e[l.id]"><label [for]="'rw-c-' + l.id">{{ fmtText(w.thisReceipt, { n: l.lineNo }) }} <span class="ww-req">{{ c.opt }}</span></label>
                    <input class="ww-input ww-num" [id]="'rw-c-' + l.id" name="quantity" inputmode="decimal" [value]="d.counts()[l.id] ?? ''" (input)="setMap(d.counts, l.id, $any($event.target).value)"
                      [attr.aria-invalid]="e[l.id] ? 'true' : null" [attr.aria-describedby]="'rw-b-' + l.id + (e[l.id] ? ' rw-c-e-' + l.id : '')">
                    <span class="ww-hint" [id]="'rw-b-' + l.id">{{ fmtText(w.backorderAfter, { q: q(backorderOf(l)) }) }}</span>
                    @if (e[l.id]) { <span class="ww-error" [id]="'rw-c-e-' + l.id">{{ e[l.id] }}</span> }</div>
                  @if (hasPrice(l)) {
                    <div class="ww-field" [class.is-invalid]="!!e['p.' + l.id]"><label [for]="'rw-p-' + l.id">{{ fmtText(w.slipPrice, { n: l.lineNo }) }} <span class="ww-req">{{ c.opt }}</span></label>
                      <input class="ww-input ww-num" [id]="'rw-p-' + l.id" name="unitPriceUsd" inputmode="decimal" [value]="d.slipPrices()[l.id] ?? ''" (input)="setMap(d.slipPrices, l.id, $any($event.target).value)"
                        [attr.aria-invalid]="e['p.' + l.id] ? 'true' : null" [attr.aria-describedby]="'rw-p-h-' + l.id">
                      <span class="ww-hint" [id]="'rw-p-h-' + l.id">{{ w.slipPriceHint }}</span></div>
                  }
                </li>
              }
            </ul>
            <div class="ww-field"><label for="rw-slip">{{ w.packingSlip }} <span class="ww-req">{{ c.opt }}</span></label>
              <input class="ww-input" id="rw-slip" name="packingSlipRef" maxlength="60" [value]="d.packingSlip()" (input)="d.packingSlip.set($any($event.target).value)"></div>
            <div class="ww-field"><label for="rw-note">{{ w.note }} <span class="ww-req">{{ c.opt }}</span></label>
              <textarea class="ww-textarea" id="rw-note" name="note" rows="2" maxlength="500" [value]="d.note()" (input)="d.note.set($any($event.target).value)"></textarea></div>
          }
          @case (3) {
            @if (heldCount() > 0) {
              <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9650;</span><div><h3>{{ fmtText(w.willHold, { n: q(heldCount()) }) }}</h3><p>{{ w.heldIntro }}</p></div></div>
              <ul class="rw-cards">
                @for (p of differences(); track p.line.id) {
                  <li><strong class="ww-mono">{{ p.line.partNumber ?? '' }}</strong> {{ p.line.description }}
                    <p>{{ p.priceHeld ? fmtText(w.priceHeld, { got: p.slip, ordered: unit(p.line.unitPriceUsd) }) : fmtText(w.overHeld, { got: q(p.count), open: q(p.line.openQty), extra: q(p.held) }) }}</p></li>
                }
              </ul>
            } @else { <p role="status">{{ w.noDifferences }}</p> }
          }
          @case (4) {
            <ul class="rw-cards">
              @for (l of countedLines(); track l.id) {
                <li><strong class="ww-mono">{{ l.partNumber ?? '' }}</strong> {{ l.description }}
                  <p>{{ fmtText(w.postsNow, { q: q(acceptedOf(l)) }) }}</p>
                  <div class="ww-field" [class.is-invalid]="!!e['bin.' + l.id]"><label [for]="'rw-bin-' + l.id">{{ fmtText(w.bin, { n: l.lineNo }) }} <span class="ww-req">{{ c.req }}</span></label>
                    <select class="ww-select" [id]="'rw-bin-' + l.id" name="binId" (change)="setMap(d.bins, l.id, $any($event.target).value)"
                      [attr.aria-invalid]="e['bin.' + l.id] ? 'true' : null" [attr.aria-describedby]="e['bin.' + l.id] ? 'rw-bin-e-' + l.id : null">
                      <option value="" [selected]="!d.bins()[l.id]">{{ w.chooseBin }}</option>
                      @for (b of bins(); track b.id) { <option [value]="b.id" [selected]="d.bins()[l.id] === b.id">{{ b.code }}</option> }
                    </select>
                    @if (e['bin.' + l.id]) { <span class="ww-error" [id]="'rw-bin-e-' + l.id">{{ e['bin.' + l.id] }}</span> }</div>
                  <div class="ww-field"><label [for]="'rw-x-' + l.id">{{ fmtText(w.expires, { n: l.lineNo }) }} <span class="ww-req">{{ c.opt }}</span></label>
                    <input class="ww-input" [id]="'rw-x-' + l.id" name="expiresOn" type="date" [value]="d.expires()[l.id] ?? ''" (change)="setMap(d.expires, l.id, $any($event.target).value)"></div>
                </li>
              }
            </ul>
          }
          @case (5) {
            <p class="ww-mono">{{ d.order()?.number }}@if (d.packingSlip()) { , {{ w.packingSlip }}: {{ d.packingSlip() }} }</p>
            <ul class="rw-cards">
              @for (l of countedLines(); track l.id) {
                <li><strong class="ww-mono">{{ l.partNumber ?? '' }}</strong> {{ l.description }}
                  <p class="rw-facts"><span>{{ fmtText(w.postsNow, { q: q(acceptedOf(l)) }) }}</span>@if (heldOf(l)) { <span>{{ fmtText(w.willHold, { n: q(heldOf(l)) }) }}</span> }
                    <span>{{ fmtText(w.backorderAfter, { q: q(backorderOf(l)) }) }}</span><span>{{ binCode(l) }}</span></p></li>
              }
            </ul>
          }
        }
        <div class="rw-acts">
          <a class="ww-btn" routerLink="/purchasing/receiving" (click)="d.reset()">{{ w.cancel }}</a>
          @if (step() > 1) { <button type="button" class="ww-btn" (click)="go(step() - 1)">{{ w.back }}</button> }
          @if (step() < 5) { <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ w.next }}</button> }
          @else { <button type="button" class="ww-btn ww-btn--primary" [disabled]="busy()" (click)="receive()">{{ w.receive }}</button> }
        </div>
      </form>
    }
  `,
})
export class RcvWizard implements OnInit {
  readonly w = pur.wizard;
  readonly rl = pur.receiving;
  readonly c = pur.common;
  readonly ps = pur.poStates;
  readonly key = PURCHASING_FORMS.receive;
  readonly d = inject(ReceiveDraft);
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly pcDialog = inject(MatDialog); // Run 9 R6 (PEN-46): the part check warning dialog
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly dirty = inject(DirtyTracker);
  private readonly title = inject(Title);
  private readonly destroy = inject(DestroyRef);

  readonly step = signal(1);
  readonly errs = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  readonly bins = signal<LocationView[]>([]);

  readonly openLines = computed(() => (this.d.order()?.lines ?? []).filter((l) => !l.cancelled && l.openQty > 0));
  private readonly countLines = computed<CountLine[]>(() => this.openLines().map((l) => ({
    poLineId: l.id, open: l.openQty, count: this.num(this.d.counts()[l.id]), orderedPrice: l.unitPriceUsd ?? null, slipPrice: this.num(this.d.slipPrices()[l.id]),
  })));
  readonly preview = computed(() => receivePreview(this.countLines()));
  readonly heldCount = computed(() => heldTotal(this.preview()));
  readonly countedLines = computed(() => this.openLines().filter((l) => (this.num(this.d.counts()[l.id]) ?? 0) > 0));
  readonly differences = computed(() => this.preview().filter((p) => p.held > 0).map((p) => {
    const line = this.openLines().find((l) => l.id === p.poLineId)!;
    return { line, held: p.held, priceHeld: p.priceHeld, count: this.num(this.d.counts()[line.id]) ?? 0, slip: price(this.num(this.d.slipPrices()[line.id])) };
  }));

  ngOnInit(): void {
    this.title.setTitle(this.w.pageTitle);
    if (this.d.result()) this.d.reset(); // a finished receipt is not shown again on a new visit
    const sub = this.route.paramMap.subscribe((p) => void this.enter(stepOf(p.get('n'))));
    this.destroy.onDestroy(() => sub.unsubscribe());
    const po = this.route.snapshot.queryParamMap.get('po');
    if (po && this.d.order()?.id !== po) {
      this.d.reset();
      void this.loadOrder(po);
    }
  }

  /** A step route: without a found order every step shows step 1. */
  private async enter(n: number): Promise<void> {
    this.errs.set({});
    this.failure.set(null);
    if (n > 1 && !this.d.order() && !this.route.snapshot.queryParamMap.get('po')) {
      void this.router.navigate(['/purchasing/receiving/new/step/1'], { replaceUrl: true });
      return;
    }
    this.step.set(n);
    if (n === 4) this.defaultBins();
    setTimeout(() => document.getElementById('rw-h')?.focus());
  }

  private num(v: string | undefined): number | null {
    const n = decimal(v ?? '');
    return typeof n === 'number' ? n : null;
  }

  typed(v: string): void {
    this.d.poNumber.set(v);
    if (this.d.order() && this.d.order()!.number.toLowerCase() !== v.trim().toLowerCase()) this.d.order.set(null);
  }

  private async loadOrder(id: string): Promise<boolean> {
    try {
      const po = await this.api.get<PurchaseOrderView>(`/purchasing/orders/${id}`);
      this.d.order.set(po);
      this.d.poNumber.set(po.number);
      void this.loadBins(po.shipToStoreroomId);
      return true;
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.failure.set(messageOf(x, this.w.failed));
      return false;
    }
  }

  private async loadBins(roomId: string): Promise<void> {
    try {
      const rows = itemsOf<LocationView>(await this.api.get<unknown>('/inventory/locations', { kind: 'bin', parentId: roomId }));
      this.bins.set(rows.filter((b) => b.kind === 'bin' && b.status === 'active'));
      this.defaultBins();
    } catch {
      this.bins.set([]);
    }
  }

  /** The bin of each counted line: kept when chosen, else MAIN, else the first bin of the ship-to storeroom. */
  private defaultBins(): void {
    const list = this.bins();
    if (!list.length) return;
    const main = list.find((b) => b.code.toUpperCase() === 'MAIN') ?? list[0];
    const cur = { ...this.d.bins() };
    for (const l of this.openLines()) if (!cur[l.id]) cur[l.id] = main.id;
    this.d.bins.set(cur);
  }

  /** Step 1: the order by its number among the receivable orders at the caller's sites. */
  private async find(): Promise<boolean> {
    const number = this.d.poNumber().trim();
    if (!number) {
      this.errs.set({ po: this.w.pickOrder });
      return false;
    }
    if (this.d.order()?.number.toLowerCase() === number.toLowerCase()) return true;
    this.busy.set(true);
    try {
      const rows = listOf<PurchaseOrderListRow>(await this.api.get<unknown>('/purchasing/orders', { q: number }));
      const hit = rows.find((r) => r.number.toLowerCase() === number.toLowerCase() && RECEIVABLE.includes(r.state));
      if (!hit) {
        this.errs.set({ po: fmt(this.w.notFound, { number }) });
        return false;
      }
      return await this.loadOrder(hit.id);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.failure.set(messageOf(x, this.w.failed));
      return false;
    } finally {
      this.busy.set(false);
    }
  }

  setMap(sig: WritableSignal<Record<string, string>>, id: string, value: string): void {
    sig.set({ ...sig(), [id]: value });
  }

  async next(): Promise<void> {
    const n = this.step();
    this.errs.set({});
    if (n === 1 && !(await this.find())) return;
    if (n === 2) {
      const e: Record<string, string> = {};
      let any = false;
      for (const l of this.openLines()) {
        const raw = (this.d.counts()[l.id] ?? '').trim();
        const v = decimal(raw);
        if (v === 'bad' || (typeof v === 'number' && v < 0)) e[l.id] = this.w.countBad;
        if (typeof v === 'number' && v > 0) any = true;
        const p = decimal(this.d.slipPrices()[l.id] ?? '');
        if (p === 'bad' || (typeof p === 'number' && p < 0)) e['p.' + l.id] = this.w.countBad;
      }
      if (!any && !Object.keys(e).length) e['counts'] = this.w.nothing;
      this.errs.set(e);
      if (Object.keys(e).length) return;
    }
    if (n === 4) {
      const e: Record<string, string> = {};
      for (const l of this.countedLines()) if (!this.d.bins()[l.id]) e['bin.' + l.id] = this.w.binRequired;
      this.errs.set(e);
      if (Object.keys(e).length) return;
    }
    this.go(n + 1);
  }

  go(n: number): void {
    this.dirty.clear(this.key); // the entries live in the wizard draft; a step change loses nothing
    const po = this.d.order()?.id;
    void this.router.navigate(['/purchasing/receiving/new/step', n], { queryParams: po ? { po } : {} });
  }

  async receive(): Promise<void> {
    const po = this.d.order();
    if (!po || this.busy()) return;
    const lines = this.countedLines().map((l) => {
      const slip = this.num(this.d.slipPrices()[l.id]);
      return { poLineId: l.id, quantity: this.num(this.d.counts()[l.id]) as number, unitPriceUsd: slip, binId: this.d.bins()[l.id] || null, expiresOn: this.d.expires()[l.id] || null };
    });
    if (!lines.length) {
      this.failure.set(this.w.nothing);
      return;
    }
    const body = { packingSlipRef: this.d.packingSlip().trim() || null, note: this.d.note().trim() || null, lines };
    this.busy.set(true);
    this.failure.set(null);
    try {
      // Run 9 R6 (PEN-46): a receipt into food-contact storage may warn (warning_reason_required); the reason is asked and sent again
      const r = await withWarningReason(this.pcDialog, (warningReason) => {
        const b = warningReason ? { ...body, warningReason } : body;
        return this.op.post<ReceiptView>(`/purchasing/orders/${po.id}/receipts`, b, this.d.attempt.op({ po: po.id, ...b }));
      });
      this.d.attempt.done();
      this.dirty.clear(this.key);
      this.d.result.set(r);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.d.attempt.done(x);
      this.failure.set(x.status === 0 || x.status >= 500 ? `${messageOf(x, this.w.failed)} ${this.c.retryLost}` : messageOf(x, this.w.failed));
    } finally {
      this.busy.set(false);
    }
  }

  another(): void {
    this.d.reset();
    void this.router.navigate(['/purchasing/receiving/new/step/1']);
  }

  stepState(n: number): string {
    if (n === 3 && this.step() > 3 && this.heldCount() === 0) return this.w.notNeeded;
    return n < this.step() ? this.w.done : n === this.step() ? this.w.current : this.w.upcoming;
  }

  private previewOf = (l: PoLineView) => this.preview().find((p) => p.poLineId === l.id);
  acceptedOf = (l: PoLineView) => this.previewOf(l)?.accepted ?? 0;
  heldOf = (l: PoLineView) => this.previewOf(l)?.held ?? 0;
  backorderOf = (l: PoLineView) => this.previewOf(l)?.backorderAfter ?? l.openQty;
  hasPrice = (l: PoLineView) => typeof l.unitPriceUsd === 'number';
  binCode = (l: PoLineView) => this.bins().find((b) => b.id === this.d.bins()[l.id])?.code ?? '';
  heldIn = (r: ReceiptView) => r.lines.filter((l) => l.state === 'held').reduce((s, l) => s + l.quantity, 0);
  labelParts = (r: ReceiptView) => [...new Set(r.lines.filter((l) => l.state === 'accepted' && l.partId).map((l) => l.partId as string))].join(',');
  q = (n: number) => qtyText(n);
  unit = (n: number | null | undefined) => price(n);
  fmtText = (t: string, v: Record<string, string | number | null | undefined>) => fmt(t, v);
}
