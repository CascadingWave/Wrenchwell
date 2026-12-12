import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { NgTemplateOutlet } from '@angular/common';
import { Title } from '@angular/platform-browser';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { OpApi } from '../work-orders/op-api';
import { WoDialog } from '../work-orders/dialog';
import { OpAttempt, decimal, messageOf } from '../parts/parts-models';
import { HeldLineRow, PURCHASING_FORMS, ReceiptLineView, ReceiptListRow, ReceiptView, listOf, price, qtyText, reasonText } from './pur-models';
import { pur } from './pur-strings';
import { exportHref } from '../parts/parts-r4-models';

type Ask = { kind: 'approve' | 'decline'; line: ReceiptLineView; part: string } | { kind: 'return'; line: ReceiptLineView; part: string } | null;

/**
 * scr-rcv-list (/purchasing/receiving; INV-24, PUR s.7): the receipts of the caller's sites with a "Held only" filter, the held lines (why held,
 * price variance, receiver) with Approve and Decline (a reason; enabled only when the server's decision says the caller may decide: never the
 * receiver), and a receipt's lines with "Return to vendor" (a quantity up to the returnable and a reason). "Receive against an order" opens the
 * 5-step wizard. Every decision carries X-Client-Operation-Id.
 */
@Component({
  selector: 'ww-rcv-list',
  imports: [RouterLink, NgTemplateOutlet, StateBanner, WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  preserveWhitespaces: true,
  styles: [`
    .pur-filter{display:flex;flex-wrap:wrap;gap:var(--ww-s3);align-items:flex-end;margin-bottom:var(--ww-s3)}
    .pur-acts{display:flex;flex-wrap:wrap;gap:var(--ww-s2);align-items:flex-start}
    .pur-why{font-size:13px;color:var(--ww-mid);margin:4px 0 0;max-width:260px}
    .pur-sec{margin-top:var(--ww-s4)}.pur-sec h2{font-size:1.0625rem}
    .pur-dlg{min-width:0;max-width:100%}.pur-dlg .ww-input,.pur-dlg .ww-textarea{width:100%;max-width:100%;box-sizing:border-box}
    td{overflow-wrap:anywhere}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.parts }}</li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      <div class="ww-mainaction">
        @if (canReceive) { <a class="ww-btn ww-btn--primary" routerLink="/purchasing/receiving/new/step/1">{{ s.newReceipt }}</a> }
        @else { <button type="button" class="ww-btn ww-btn--primary" disabled aria-describedby="rcv-why">{{ s.newReceipt }}</button><p class="pur-why" id="rcv-why">{{ s.receiveWhy }}</p> }
        @if (canExport) { <p><a class="ww-btn" [href]="exportUrl()" download>{{ c.exportCsv }}</a></p> }
      </div>
    </div>
    <form class="pur-filter" role="search" [attr.aria-label]="s.filterForm" (submit)="$event.preventDefault(); load()">
      <label class="ww-check" for="rcv-held"><input type="checkbox" id="rcv-held" name="held" [checked]="heldOnly()" (change)="heldOnly.set($any($event.target).checked); load()"> {{ s.heldOnly }}</label>
    </form>
    @if (note(); as n) { <p [class]="n.error ? 'ww-error' : 'ww-hint'" [attr.role]="n.error ? 'alert' : 'status'">{{ n.text }}</p> }
    @if (loadError(); as e) { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    @else if (rows(); as list) {
      @if (list.length) {
        <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.number }}</th><th scope="col">{{ s.order }}</th><th scope="col">{{ s.vendor }}</th><th scope="col">{{ s.receivedBy }}</th><th scope="col">{{ s.date }}</th>
            <th scope="col" class="ww-r">{{ s.lines }}</th><th scope="col">{{ s.held }}</th></tr></thead>
          <tbody>@for (r of list; track r.id) {
            <tr><td><button type="button" class="ww-btn ww-btn-sm ww-mono" [attr.aria-expanded]="openId() === r.id" (click)="openReceipt(r.id)">{{ r.number }}</button></td>
              <td>@if (r.purchaseOrderId) { <a class="ww-mono" [routerLink]="['/purchasing/orders', r.purchaseOrderId]">{{ r.purchaseOrderNumber }}</a> } @else { {{ c.dash }} }</td>
              <td>{{ r.vendorName ?? c.dash }}</td><td>{{ r.receivedByName ?? c.dash }}</td><td>{{ when(r.receivedAt) }}</td><td class="ww-r">{{ r.lineCount }}</td>
              <td>@if (r.heldCount) { <span class="ww-chip ww-chip--warning">{{ fmtText(s.heldCount, { n: r.heldCount }) }}</span> } @else { {{ s.noneHeld }} }</td></tr>
          }</tbody></table></div>
      } @else { <div class="ww-empty"><h2>{{ s.empty }}</h2></div> }
    } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }

    @if (detail(); as d) {
      <section class="pur-sec" aria-labelledby="rcv-d-h"><h2 id="rcv-d-h" tabindex="-1">{{ fmtText(s.detailTitle, { number: d.number }) }}</h2>
        <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ s.linesCaption }}</caption>
          <thead><tr><th scope="col">#</th><th scope="col">{{ s.part }}</th><th scope="col" class="ww-r">{{ s.quantity }}</th><th scope="col">{{ s.state }}</th><th scope="col">{{ s.bin }}</th><th scope="col">{{ s.actions }}</th></tr></thead>
          <tbody>@for (l of d.lines; track l.id) {
            <tr><td>{{ l.lineNo }}</td><td><span class="ww-mono">{{ l.partNumber ?? c.dash }}</span> {{ l.description ?? '' }}</td><td class="ww-r ww-num">{{ q(l.quantity) }}</td>
              <td>{{ lineStates[l.state] ?? l.state }}@if (l.holdReason) { <span class="ww-hint"> {{ holds[l.holdReason] ?? l.holdReason }}</span> }</td><td class="ww-mono">{{ l.binCode ?? c.dash }}</td>
              <td>@if (canReceive && l.state === 'accepted' && l.kind === 'receive' && l.returnableQty > 0) {
                <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="fmtText(s.returnName, { part: l.partNumber ?? l.description ?? '' })" (click)="open({ kind: 'return', line: l, part: l.partNumber ?? l.description ?? '' })">{{ s.returnToVendor }}</button> }</td></tr>
          }</tbody></table></div>
      </section>
    }

    <section class="pur-sec" aria-labelledby="rcv-held-h"><h2 id="rcv-held-h">{{ s.heldTitle }}</h2>
      @if (held(); as hl) {
        @if (hl.length) {
          <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ s.heldCaption }}</caption>
            <thead><tr><th scope="col">{{ s.number }}</th><th scope="col">{{ s.part }}</th><th scope="col" class="ww-r">{{ s.quantity }}</th><th scope="col">{{ s.reason }}</th>
              <th scope="col" class="ww-r">{{ s.variance }}</th><th scope="col">{{ s.receivedBy }}</th><th scope="col">{{ s.actions }}</th></tr></thead>
            <tbody>@for (h of hl; track h.line.id) {
              <tr><td class="ww-mono">{{ h.receiptNumber }} <span class="ww-chip ww-chip--warning">{{ s.held }}</span></td><td><span class="ww-mono">{{ h.line.partNumber ?? c.dash }}</span> {{ h.line.description ?? '' }}</td>
                <td class="ww-r ww-num">{{ q(h.line.quantity) }}</td><td>{{ holds[h.line.holdReason ?? ''] ?? h.line.holdReason ?? c.dash }}</td>
                <td class="ww-r">{{ variance(h.line) }}</td><td>{{ h.receivedByName ?? c.dash }}</td>
                <td><div class="pur-acts">
                  <div><button type="button" class="ww-btn ww-btn-sm" [disabled]="!h.line.decision.canDecide || busy()" [attr.aria-label]="fmtText(s.approveName, { part: partOf(h) })"
                    [attr.aria-describedby]="h.line.decision.canDecide ? null : 'rcv-why-' + h.line.id" (click)="open({ kind: 'approve', line: h.line, part: partOf(h) })">{{ s.approve }}</button></div>
                  <div><button type="button" class="ww-btn ww-btn-sm" [disabled]="!h.line.decision.canDecide || busy()" [attr.aria-label]="fmtText(s.declineName, { part: partOf(h) })"
                    [attr.aria-describedby]="h.line.decision.canDecide ? null : 'rcv-why-' + h.line.id" (click)="open({ kind: 'decline', line: h.line, part: partOf(h) })">{{ s.decline }}</button></div>
                  @if (!h.line.decision.canDecide) { <p class="pur-why" [id]="'rcv-why-' + h.line.id">{{ why(h.line) }}</p> }
                </div></td></tr>
            }</tbody></table></div>
        } @else { <p class="ww-muted">{{ s.noHeld }}</p> }
      } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
    </section>

    @if (asking(); as a) {
      @if (a.kind === 'return') {
        <ww-wo-dialog [heading]="fmtText(s.returnTitle, { part: a.part })" [intro]="fmtText(s.returnIntro, { q: q(a.line.returnableQty) })" (dismissed)="dismiss(f.ret)">
          <form class="ww-form pur-dlg" [attr.data-ww-form]="f.ret" (submit)="$event.preventDefault(); returnLine(a.line)" novalidate>
            @if (dlgError(); as m) { <p class="ww-error" role="alert">{{ m }}</p> }
            <div class="ww-field" [class.is-invalid]="!!errs()['quantity']"><label for="rcv-rq">{{ s.returnQty }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input ww-num" id="rcv-rq" name="quantity" inputmode="decimal" [value]="dv()['quantity'] ?? ''" (input)="setD('quantity', $any($event.target).value)"
                [attr.aria-invalid]="errs()['quantity'] ? 'true' : null" [attr.aria-describedby]="errs()['quantity'] ? 'rcv-rq-e' : null">
              @if (errs()['quantity']) { <span class="ww-error" id="rcv-rq-e">{{ errs()['quantity'] }}</span> }</div>
            <ng-container [ngTemplateOutlet]="reasonField" />
            <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="dismiss(f.ret)">{{ c.cancel }}</button>
              <button type="submit" class="ww-btn ww-btn--danger" [disabled]="busy()">{{ s.returnSave }}</button></div>
          </form>
        </ww-wo-dialog>
      } @else {
        <ww-wo-dialog [heading]="fmtText(s.decideTitle, { action: a.kind === 'approve' ? s.approve : s.decline, part: a.part })" (dismissed)="dismiss(f.hold)">
          <form class="ww-form pur-dlg" [attr.data-ww-form]="f.hold" (submit)="$event.preventDefault(); decide(a.kind, a.line)" novalidate>
            @if (dlgError(); as m) { <p class="ww-error" role="alert">{{ m }}</p> }
            <ng-container [ngTemplateOutlet]="reasonField" />
            <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="dismiss(f.hold)">{{ c.cancel }}</button>
              <button type="submit" class="ww-btn" [class.ww-btn--primary]="a.kind === 'approve'" [class.ww-btn--danger]="a.kind === 'decline'" [disabled]="busy()">{{ a.kind === 'approve' ? s.approve : s.decline }}</button></div>
          </form>
        </ww-wo-dialog>
      }
    }
    <ng-template #reasonField>
      <div class="ww-field" [class.is-invalid]="!!errs()['reason']"><label for="rcv-reason">{{ c.reason }} <span class="ww-req">{{ c.req }}</span></label>
        <textarea class="ww-textarea" id="rcv-reason" name="reason" rows="3" maxlength="500" [value]="dv()['reason'] ?? ''" (input)="setD('reason', $any($event.target).value)"
          [attr.aria-invalid]="errs()['reason'] ? 'true' : null" [attr.aria-describedby]="errs()['reason'] ? 'rcv-reason-e' : null"></textarea>
        @if (errs()['reason']) { <span class="ww-error" id="rcv-reason-e">{{ errs()['reason'] }}</span> }</div>
    </ng-template>
  `,
})
export class RcvList implements OnInit {
  readonly s = pur.receiving;
  readonly c = pur.common;
  readonly holds = pur.receiving.holdReasons;
  readonly lineStates = pur.receiving.lineStates;
  readonly f = PURCHASING_FORMS;
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly toast = inject(Toast);
  private readonly dirty = inject(DirtyTracker);
  private readonly title = inject(Title);
  private readonly session = inject(Session);
  private readonly route = inject(ActivatedRoute);
  readonly canReceive = this.session.can('purchasing.receive');
  readonly canExport = this.session.can('purchasing.export');
  exportUrl = () => exportHref('/purchasing/receipts/export.csv');
  private readonly attempt = new OpAttempt();

  readonly heldOnly = signal(false);
  readonly rows = signal<ReceiptListRow[] | null>(null);
  readonly held = signal<HeldLineRow[] | null>(null);
  readonly detail = signal<ReceiptView | null>(null);
  readonly openId = signal<string | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly note = signal<{ text: string; error: boolean } | null>(null);
  readonly busy = signal(false);
  readonly asking = signal<Ask>(null);
  readonly dlgError = signal<string | null>(null);
  readonly errs = signal<Record<string, string>>({});
  readonly dv = signal<Record<string, string>>({});

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    void this.load();
    const r = this.route.snapshot.queryParamMap.get('receipt');
    if (r) void this.openReceipt(r);
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    this.rows.set(null);
    try {
      this.rows.set(listOf<ReceiptListRow>(await this.api.get<unknown>('/purchasing/receipts', { held: this.heldOnly() || null })));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.loadError.set(x);
    }
    void this.api.get<unknown>('/purchasing/receipts/held').then((b) => this.held.set(listOf<HeldLineRow>(b)), () => this.held.set([]));
  }

  async openReceipt(id: string): Promise<void> {
    this.openId.set(id);
    try {
      this.detail.set(await this.api.get<ReceiptView>(`/purchasing/receipts/${id}`));
      setTimeout(() => document.getElementById('rcv-d-h')?.focus());
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.note.set({ text: messageOf(x, this.c.failed), error: true });
    }
  }

  open(a: NonNullable<Ask>): void {
    this.errs.set({});
    this.dlgError.set(null);
    this.dv.set(a.kind === 'return' ? { quantity: String(a.line.returnableQty) } : {});
    this.asking.set(a);
  }

  dismiss(key: string): void {
    this.dirty.clear(key);
    this.asking.set(null);
  }

  setD(k: string, value: string): void {
    this.dv.set({ ...this.dv(), [k]: value });
  }

  private reason(): string | null {
    const r = (this.dv()['reason'] ?? '').trim();
    if (r.length < 3 || r.length > 500) {
      this.errs.set({ ...this.errs(), reason: this.c.reasonRequired });
      return null;
    }
    return r;
  }

  private async post(key: string, url: string, body: unknown, done: string): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.dlgError.set(null);
    try {
      await this.op.post(url, body, this.attempt.op({ url, body }));
      this.attempt.done();
      this.dirty.clear(key);
      this.asking.set(null);
      this.toast.show(done);
      this.note.set({ text: done, error: false });
      await this.load();
      const id = this.openId();
      if (id) await this.openReceipt(id);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      this.dlgError.set(messageOf(x, this.c.failed));
    } finally {
      this.busy.set(false);
    }
  }

  async decide(kind: 'approve' | 'decline', l: ReceiptLineView): Promise<void> {
    this.errs.set({});
    const reason = this.reason();
    if (reason === null) return;
    await this.post(this.f.hold, `/purchasing/receipt-lines/${l.id}/${kind}`, { reason }, kind === 'approve' ? this.s.approved : this.s.declined);
  }

  async returnLine(l: ReceiptLineView): Promise<void> {
    this.errs.set({});
    const n = decimal(this.dv()['quantity'] ?? '');
    if (n === null || n === 'bad' || n <= 0 || n > l.returnableQty) this.errs.set({ quantity: fmt(this.s.returnQtyBad, { q: qtyText(l.returnableQty) }) });
    const reason = this.reason();
    if (reason === null || Object.keys(this.errs()).length) return;
    await this.post(this.f.ret, `/purchasing/receipt-lines/${l.id}/return`, { quantity: n, reason }, this.s.returned);
  }

  partOf = (h: HeldLineRow) => h.line.partNumber ?? h.line.description ?? h.receiptNumber;
  why = (l: ReceiptLineView) => reasonText(l.decision.reasonCode) ?? pur.decisionReasons['receiver_cannot_decide'];
  variance = (l: ReceiptLineView) => (typeof l.priceVariancePct === 'number' ? `${price(l.priceVariancePct)} %` : this.c.dash);
  q = (n: number) => qtyText(n);
  fmtText = (t: string, v: Record<string, string | number | null | undefined>) => fmt(t, v);
  when = (iso: string) => {
    const zone = this.session.me()?.organization.defaultTimeZone ?? 'UTC';
    const t = new Date(iso);
    return Number.isNaN(t.getTime()) ? iso : `${t.toLocaleString('en-US', { dateStyle: 'medium', timeStyle: 'short', timeZone: zone })} (${zone})`;
  };
}
