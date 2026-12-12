import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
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
import { OpAttempt, codeOf, messageOf } from '../parts/parts-models';
import { PURCHASING_FORMS, PoLineView, PurchaseOrderView, VendorInvoiceView, money, poAction, price, qtyText, referenceOk } from './pur-models';
import { pur } from './pur-strings';

type Ask = { kind: 'send' } | { kind: 'close' } | { kind: 'cancel' } | { kind: 'short'; line: PoLineView } | { kind: 'void'; invoice: VendorInvoiceView } | null;
const METHODS = ['printed', 'handed_over', 'emailed_outside'];

/**
 * scr-po-detail (/purchasing/orders/:id; INV-24, PUR s.6): the order with Lines (Ordered, Received, Backorder = open, Held, prices only when
 * the server sent them), Receipts, Revisions and Sends. Actions from the server's allowedActions, the blocked ones disabled with the server's
 * reason: Approve, Record send (the dialog states "This records that you sent it. Wrenchwell does not send anything to the vendor."),
 * Print view (the HTML print view), Download CSV, Revise, Short-close (per line), Close order, Cancel order (reason), Receive (the wizard).
 * A send is shown as "Recorded as sent"; the product never sends anything. Every POST carries X-Client-Operation-Id.
 */
@Component({
  selector: 'ww-po-detail',
  imports: [RouterLink, NgTemplateOutlet, StateBanner, WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  preserveWhitespaces: true,
  styles: [`
    .pur-acts{display:flex;flex-wrap:wrap;gap:var(--ww-s2);align-items:flex-start}
    .pur-why{font-size:13px;color:var(--ww-mid);margin:4px 0 0;max-width:280px}
    .pur-facts{display:grid;grid-template-columns:repeat(auto-fill,minmax(180px,1fr));gap:var(--ww-s3);margin-bottom:var(--ww-s3)}.pur-facts dt{font-size:13px;color:var(--ww-mid)}.pur-facts dd{margin:0;font-weight:600;overflow-wrap:anywhere}
    .pur-sec{margin-top:var(--ww-s4)}.pur-sec h2{font-size:1.0625rem}
    .pur-dlg{min-width:0;max-width:100%}.pur-dlg .ww-input,.pur-dlg .ww-select,.pur-dlg .ww-textarea{width:100%;max-width:100%;box-sizing:border-box}
    td{overflow-wrap:anywhere}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/purchasing/orders">{{ ol.title }}</a></li><li aria-current="page">{{ v()?.number ?? '' }}</li></ol></nav>
    @if (loadError(); as e) {
      @if (e.kind === 'not-found') { <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.notFound }}</h1></div></div> }
      @else { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    } @else if (v(); as po) {
      <div class="ww-pagehead">
        <div><h1 id="page-h" tabindex="-1">{{ fmtText(s.title, { number: po.number }) }}</h1><p class="ww-sub">{{ ps[po.state] ?? po.state }}</p></div>
        <div class="pur-acts">
          @let ap = act('approve');
          @if (ap.show) { <div><button type="button" class="ww-btn ww-btn--primary" [disabled]="!ap.enabled || busy()" [attr.aria-describedby]="ap.why ? 'po-why-approve' : null" (click)="approve()">{{ s.approve }}</button>
            @if (ap.why) { <p class="pur-why" id="po-why-approve">{{ ap.why }}</p> }</div> }
          @if (po.allowedActions.includes('edit')) { <div><a class="ww-btn" [routerLink]="['/purchasing/orders', po.id, 'edit']">{{ s.edit }}</a></div> }
          @if (po.allowedActions.includes('send')) { <div><button type="button" class="ww-btn ww-btn--primary" [disabled]="busy()" (click)="open({ kind: 'send' })">{{ s.recordSend }}</button></div> }
          @if (po.allowedActions.includes('revise')) { <div><a class="ww-btn" [routerLink]="['/purchasing/orders', po.id, 'edit']" [queryParams]="{ revise: 1 }">{{ s.revise }}</a></div> }
          @let rc = act('receive');
          @if (rc.show) {
            <div>@if (rc.enabled) { <a class="ww-btn" routerLink="/purchasing/receiving/new/step/1" [queryParams]="{ po: po.id }">{{ s.receive }}</a> }
              @else { <button type="button" class="ww-btn" disabled aria-describedby="po-why-receive">{{ s.receive }}</button><p class="pur-why" id="po-why-receive">{{ rc.why }}</p> }</div>
          }
          @if (po.allowedActions.includes('print')) { <div><a class="ww-btn" [routerLink]="['/purchasing/orders', po.id, 'print']" target="_blank" rel="noopener">{{ s.printView }}</a></div> }
          @if (po.allowedActions.includes('csv')) { <div><a class="ww-btn" [href]="csvUrl(po.id)" download>{{ s.csv }}</a></div> }
          @let cl = act('close');
          @if (cl.show) { <div><button type="button" class="ww-btn" [disabled]="!cl.enabled || busy()" [attr.aria-describedby]="cl.why ? 'po-why-close' : null" (click)="open({ kind: 'close' })">{{ s.close }}</button>
            @if (cl.why) { <p class="pur-why" id="po-why-close">{{ cl.why }}</p> }</div> }
          @let cn = act('cancel');
          @if (cn.show) { <div><button type="button" class="ww-btn ww-btn--danger" [disabled]="!cn.enabled || busy()" [attr.aria-describedby]="cn.why ? 'po-why-cancel' : null" (click)="open({ kind: 'cancel' })">{{ s.cancel }}</button>
            @if (cn.why) { <p class="pur-why" id="po-why-cancel">{{ cn.why }}</p> }</div> }
        </div>
      </div>
      @if (po.blockedReasons['all']; as all) { <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span><p>{{ all }}</p></div> }
      @if (po.unsentRevision) { <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span><p>{{ fmtText(s.unsentRevision, { n: po.revisionNo }) }}</p></div> }
      @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ s.failed }}</h2><p>{{ f }}</p></div></div> }
      <dl class="pur-facts">
        <div><dt>{{ s.vendor }}</dt><dd><a [routerLink]="['/purchasing/vendors', po.vendorId]">{{ po.vendorName }}</a></dd></div>
        <div><dt>{{ s.requisition }}</dt><dd><a class="ww-mono" [routerLink]="['/purchasing/requisitions', po.requisitionId]">{{ po.requisitionNumber }}</a></dd></div>
        <div><dt>{{ s.site }}</dt><dd>{{ po.siteName ?? c.dash }}</dd></div>
        <div><dt>{{ s.shipTo }}</dt><dd class="ww-mono">{{ po.shipToStoreroomCode }}</dd></div>
        <div><dt>{{ s.expected }}</dt><dd>{{ po.expectedDate ?? c.dash }}</dd></div>
        @if (po.paymentTermsSnapshot) { <div><dt>{{ s.terms }}</dt><dd>{{ po.paymentTermsSnapshot }}</dd></div> }
        @if (money(po.totalUsd)) { <div><dt>{{ s.total }}</dt><dd class="ww-num">{{ money(po.totalUsd) }} {{ c.usd }}</dd></div> }
        @if (money(po.approvedTotalUsd)) { <div><dt>{{ s.approvedTotal }}</dt><dd class="ww-num">{{ money(po.approvedTotalUsd) }} {{ c.usd }}</dd></div> }
        @if (po.approvedByName) { <div><dt>{{ s.approve }}</dt><dd>{{ fmtText(s.approvedBy, { name: po.approvedByName }) }}</dd></div> }
        @if (po.sentAt) { <div><dt>{{ ps['sent'] }}</dt><dd>{{ fmtText(s.recordedSent, { date: when(po.sentAt), method: methodWord(po.sentMethod) }) }}</dd></div> }
        @if (po.revisionNo > 0) { <div><dt>{{ ol.state }}</dt><dd>{{ fmtText(s.revision, { n: po.revisionNo }) }}</dd></div> }
        @if (po.notes) { <div><dt>{{ s.notes }}</dt><dd>{{ po.notes }}</dd></div> }
      </dl>

      <section class="pur-sec" aria-labelledby="po-lines-h"><h2 id="po-lines-h">{{ s.tabs.lines }}</h2>
        <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ s.linesCaption }}</caption>
          <thead><tr><th scope="col">{{ s.line }}</th><th scope="col">{{ s.part }}</th><th scope="col">{{ s.description }}</th><th scope="col">{{ s.unit }}</th>
            <th scope="col" class="ww-r">{{ s.ordered }}</th><th scope="col" class="ww-r">{{ s.received }}</th><th scope="col" class="ww-r">{{ s.backorder }}</th><th scope="col" class="ww-r">{{ s.held }}</th>
            @if (prices()) { <th scope="col" class="ww-r">{{ s.unitPrice }}</th><th scope="col" class="ww-r">{{ s.amount }}</th> }
            @if (po.allowedActions.includes('short_close')) { <th scope="col"><span class="ww-sr">{{ s.shortClose }}</span></th> }</tr></thead>
          <tbody>@for (l of po.lines; track l.id) {
            <tr><td>{{ l.lineNo }}</td><td class="ww-mono">{{ l.partNumber ?? c.dash }}@if (l.vendorPartNumber) { <span class="ww-hint"> {{ l.vendorPartNumber }}</span> }</td>
              <td>{{ l.description }}@if (l.shortClosedQty) { <span class="ww-chip ww-chip--neutral">{{ fmtText(s.shortClosed, { q: q(l.shortClosedQty) }) }}</span> }</td>
              <td>{{ l.purchaseUnitCode ?? c.dash }}</td><td class="ww-r ww-num">{{ q(l.quantityOrdered) }}</td><td class="ww-r ww-num">{{ q(l.receivedQty) }}</td>
              <td class="ww-r ww-num">{{ q(l.openQty) }}</td><td class="ww-r ww-num">{{ q(l.heldQty) }}</td>
              @if (prices()) { <td class="ww-r ww-num">{{ unit(l.unitPriceUsd) }}</td><td class="ww-r ww-num">{{ money(l.amountUsd) }}</td> }
              @if (po.allowedActions.includes('short_close')) {
                <td>@if (l.openQty > 0) { <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="fmtText(s.shortCloseName, { n: l.lineNo })" (click)="open({ kind: 'short', line: l })">{{ s.shortClose }}</button> }</td>
              }</tr>
          }</tbody></table></div>
      </section>
      <section class="pur-sec" aria-labelledby="po-rcv-h"><h2 id="po-rcv-h">{{ s.tabs.receipts }}</h2>
        @if (po.receipts.length) {
          <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ s.receiptsCaption }}</caption>
            <thead><tr><th scope="col">{{ s.receipt }}</th><th scope="col">{{ s.date }}</th><th scope="col">{{ s.receivedBy }}</th><th scope="col" class="ww-r">{{ rv.lines }}</th><th scope="col">{{ s.held }}</th></tr></thead>
            <tbody>@for (r of po.receipts; track r.id) {
              <tr><td><a class="ww-rec ww-mono" routerLink="/purchasing/receiving" [queryParams]="{ receipt: r.id }">{{ r.number }}</a></td><td>{{ when(r.receivedAt) }}</td><td>{{ r.receivedByName ?? c.dash }}</td>
                <td class="ww-r">{{ r.lineCount }}</td><td>@if (r.heldCount) { <span class="ww-chip ww-chip--warning">{{ fmtText(rv.heldCount, { n: r.heldCount }) }}</span> } @else { {{ c.dash }} }</td></tr>
            }</tbody></table></div>
        } @else { <p class="ww-muted">{{ s.noReceipts }}</p> }
      </section>
      @if (po.invoiceSummary; as sum) {
        <section class="pur-sec" aria-labelledby="po-inv-h"><h2 id="po-inv-h">{{ iv.section }}</h2>
          @if (invoiceError(); as ie) { <p class="ww-error" role="alert" data-testid="po-invoices-error">{{ invoicesFailed(ie) }}</p> }
          <p><span class="ww-chip" [class.ww-chip--warning]="sum.status === 'differs'" [class.ww-chip--neutral]="sum.status !== 'differs'" [attr.data-ww-invoice-status]="sum.status">{{ iv.badge[sum.status] }}</span></p>
          <dl class="pur-facts">
            <div><dt>{{ iv.goodsInvoiced }}</dt><dd class="ww-num">{{ money(sum.goodsInvoicedUsd) }} {{ c.usd }}</dd></div>
            <div><dt>{{ iv.otherInvoiced }}</dt><dd class="ww-num">{{ money(sum.otherInvoicedUsd) }} {{ c.usd }}</dd></div>
            <div><dt>{{ iv.tax }}</dt><dd class="ww-num">{{ money(sum.taxInvoicedUsd) }} {{ c.usd }}</dd></div>
            <div><dt>{{ iv.receivedValue }}</dt><dd class="ww-num">{{ money(sum.receivedValueUsd) }} {{ c.usd }}</dd></div>
            <div><dt>{{ iv.difference }}</dt><dd class="ww-num">{{ money(sum.differenceUsd) }} {{ c.usd }}@if (sum.differencePct !== null) { <span class="ww-hint"> {{ fmtText(iv.differencePct, { pct: sum.differencePct }) }}</span> }</dd></div>
          </dl>
          <p class="ww-hint">{{ iv.note }}</p>
          @let ri = act('record_invoice');
          @if (ri.show) {
            <div class="pur-acts">@if (ri.enabled) { <a class="ww-btn" [routerLink]="['/purchasing/orders', po.id, 'invoices', 'new']">{{ iv.record }}</a> }
              @else { <div><button type="button" class="ww-btn" disabled aria-describedby="po-why-invoice">{{ iv.record }}</button><p class="pur-why" id="po-why-invoice">{{ ri.why }}</p></div> }</div>
          }
          @if (invoices().length) {
            <div class="ww-tablewrap"><table class="ww-table" id="po-inv-table"><caption class="ww-sr">{{ iv.caption }}</caption>
              <thead><tr><th scope="col">{{ iv.number }}</th><th scope="col">{{ iv.date }}</th><th scope="col">{{ iv.due }}</th><th scope="col" class="ww-r">{{ iv.total }}</th>
                <th scope="col" class="ww-r">{{ iv.tax }}</th><th scope="col">{{ iv.state }}</th><th scope="col">{{ iv.document }}</th>
                @if (canOrder) { <th scope="col"><span class="ww-sr">{{ iv.voidSave }}</span></th> }</tr></thead>
              <tbody>@for (i of invoices(); track i.id) {
                <tr><td class="ww-mono">{{ i.invoiceNumber }}</td><td>{{ i.invoiceDate }}</td><td>{{ i.dueDate ?? c.dash }}</td><td class="ww-r ww-num">{{ money(i.totalUsd) }}</td>
                  <td class="ww-r ww-num">{{ money(i.taxTotalUsd) }}</td>
                  <td>{{ iv.states[i.state] ?? i.state }}@if (i.voidReason) { <span class="ww-hint"> {{ fmtText(iv.voidedBecause, { reason: i.voidReason }) }}</span> }</td>
                  <td>@if (i.hasDocument) { <a [href]="docUrl(po.id, i.id)" [attr.aria-label]="fmtText(iv.download, { name: i.documentName ?? i.invoiceNumber })">{{ i.documentName ?? iv.document }}</a> } @else { {{ c.dash }} }</td>
                  @if (canOrder) { <td>@if (i.state === 'recorded') { <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="fmtText(iv.voidName, { number: i.invoiceNumber })" (click)="open({ kind: 'void', invoice: i })">{{ iv.voidSave }}</button> }</td> }</tr>
              }</tbody></table></div>
          } @else { <p class="ww-muted">{{ iv.none }}</p> }
        </section>
      }
      <section class="pur-sec" aria-labelledby="po-rev-h"><h2 id="po-rev-h">{{ s.tabs.revisions }}</h2>
        @if (po.revisions.length) {
          <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ s.revisionsCaption }}</caption>
            <thead><tr><th scope="col">#</th><th scope="col">{{ s.date }}</th><th scope="col">{{ s.changedBy }}</th><th scope="col">{{ c.reason }}</th>
              @if (prices()) { <th scope="col" class="ww-r">{{ s.before }}</th><th scope="col" class="ww-r">{{ s.after }}</th> }</tr></thead>
            <tbody>@for (r of po.revisions; track r.revisionNo) {
              <tr><td>{{ r.revisionNo }}</td><td>{{ when(r.changedAt) }}</td><td>{{ r.changedByName ?? c.dash }}</td><td>{{ r.reason }}</td>
                @if (prices()) { <td class="ww-r ww-num">{{ money(r.totalBeforeUsd) }}</td><td class="ww-r ww-num">{{ money(r.totalAfterUsd) }}</td> }</tr>
            }</tbody></table></div>
        } @else { <p class="ww-muted">{{ s.noRevisions }}</p> }
      </section>
      <section class="pur-sec" aria-labelledby="po-send-h"><h2 id="po-send-h">{{ s.tabs.sends }}</h2>
        @if (po.sends.length) {
          <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ s.sendsCaption }}</caption>
            <thead><tr><th scope="col">#</th><th scope="col">{{ s.date }}</th><th scope="col">{{ s.method }}</th><th scope="col">{{ s.sendReference }}</th><th scope="col">{{ s.sentBy }}</th></tr></thead>
            <tbody>@for (x of po.sends; track x.sentAt) {
              <tr><td>{{ x.revisionNo }}</td><td>{{ ps['sent'] }} {{ when(x.sentAt) }}</td><td>{{ methodWord(x.method) }}</td><td>{{ x.reference ?? c.dash }}</td><td>{{ x.sentByName ?? c.dash }}</td></tr>
            }</tbody></table></div>
        } @else { <p class="ww-muted">{{ s.noSends }}</p> }
      </section>

      @if (asking(); as a) {
        @switch (a.kind) {
          @case ('send') {
            <ww-wo-dialog [heading]="fmtText(s.sendTitle, { number: po.number })" [intro]="s.sendIntro" (dismissed)="dismiss(f.poSend)">
              <form class="ww-form pur-dlg" [attr.data-ww-form]="f.poSend" (submit)="$event.preventDefault(); send()" novalidate>
                @if (dlgError(); as m) { <p class="ww-error" role="alert">{{ m }}</p> }
                @let e = errs();
                <div class="ww-field" [class.is-invalid]="!!e['method']"><label for="po-method">{{ s.sendMethod }} <span class="ww-req">{{ c.req }}</span></label>
                  <select class="ww-select" id="po-method" name="method" (change)="setD('method', $any($event.target).value)"
                    [attr.aria-invalid]="e['method'] ? 'true' : null" [attr.aria-describedby]="e['method'] ? 'po-method-e' : null">
                    <option value="" [selected]="!dv()['method']">{{ s.methodRequired }}</option>
                    @for (m of methods; track m) { <option [value]="m" [selected]="dv()['method'] === m">{{ s.methods[m] }}</option> }
                  </select>
                  @if (e['method']) { <span class="ww-error" id="po-method-e">{{ e['method'] }}</span> }</div>
                <div class="ww-field" [class.is-invalid]="!!e['reference']"><label for="po-ref">{{ s.sendReference }} <span class="ww-req">{{ c.opt }}</span></label>
                  <input class="ww-input" id="po-ref" name="reference" maxlength="200" [value]="dv()['reference'] ?? ''" (input)="setD('reference', $any($event.target).value)"
                    [attr.aria-invalid]="e['reference'] ? 'true' : null" [attr.aria-describedby]="e['reference'] ? 'po-ref-h po-ref-e' : 'po-ref-h'">
                  <span class="ww-hint" id="po-ref-h">{{ s.sendReferenceHint }}</span>
                  @if (e['reference']) { <span class="ww-error" id="po-ref-e">{{ e['reference'] }}</span> }</div>
                @if (askInsurance()) { <ng-container [ngTemplateOutlet]="insuranceField" /> }
                <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="dismiss(f.poSend)">{{ c.cancel }}</button>
                  <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.sendSave }}</button></div>
              </form>
            </ww-wo-dialog>
          }
          @case ('close') {
            <ww-wo-dialog [heading]="fmtText(s.closeTitle, { number: po.number })" (dismissed)="dismiss(f.poClose)">
              <form class="ww-form pur-dlg" [attr.data-ww-form]="f.poClose" (submit)="$event.preventDefault(); closeOrder()" novalidate>
                @if (dlgError(); as m) { <p class="ww-error" role="alert">{{ m }}</p> }
                <div class="ww-field"><label for="po-cnote">{{ s.closeNote }} <span class="ww-req">{{ c.opt }}</span></label>
                  <textarea class="ww-textarea" id="po-cnote" name="note" rows="2" maxlength="300" [value]="dv()['note'] ?? ''" (input)="setD('note', $any($event.target).value)"></textarea></div>
                <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="dismiss(f.poClose)">{{ c.cancel }}</button>
                  <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.closeSave }}</button></div>
              </form>
            </ww-wo-dialog>
          }
          @case ('cancel') {
            <ww-wo-dialog [heading]="fmtText(s.cancelTitle, { number: po.number })" [intro]="po.state === 'sent' ? s.cancelIntroSent : ''" (dismissed)="dismiss(f.poCancel)">
              <form class="ww-form pur-dlg" [attr.data-ww-form]="f.poCancel" (submit)="$event.preventDefault(); cancelOrder()" novalidate>
                @if (dlgError(); as m) { <p class="ww-error" role="alert">{{ m }}</p> }
                <ng-container [ngTemplateOutlet]="reasonField" />
                <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="dismiss(f.poCancel)">{{ s.keep }}</button>
                  <button type="submit" class="ww-btn ww-btn--danger" [disabled]="busy()">{{ s.cancelSave }}</button></div>
              </form>
            </ww-wo-dialog>
          }
          @case ('void') {
            @if (a.kind === 'void') {
              <ww-wo-dialog [heading]="fmtText(iv.voidTitle, { number: a.invoice.invoiceNumber })" [intro]="iv.voidIntro" (dismissed)="dismiss(f.invoiceVoid)">
                <form class="ww-form pur-dlg" [attr.data-ww-form]="f.invoiceVoid" (submit)="$event.preventDefault(); voidInvoice(a.invoice)" novalidate>
                  @if (dlgError(); as m) { <p class="ww-error" role="alert">{{ m }}</p> }
                  <ng-container [ngTemplateOutlet]="reasonField" />
                  <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="dismiss(f.invoiceVoid)">{{ c.cancel }}</button>
                    <button type="submit" class="ww-btn ww-btn--danger" [disabled]="busy()">{{ iv.voidSave }}</button></div>
                </form>
              </ww-wo-dialog>
            }
          }
          @case ('short') {
            @if (a.kind === 'short') {
              <ww-wo-dialog [heading]="fmtText(s.shortTitle, { n: a.line.lineNo })" [intro]="s.shortIntro" (dismissed)="dismiss(f.poShortClose)">
                <form class="ww-form pur-dlg" [attr.data-ww-form]="f.poShortClose" (submit)="$event.preventDefault(); shortClose(a.line)" novalidate>
                  @if (dlgError(); as m) { <p class="ww-error" role="alert">{{ m }}</p> }
                  <ng-container [ngTemplateOutlet]="reasonField" />
                  <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="dismiss(f.poShortClose)">{{ c.cancel }}</button>
                    <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.shortSave }}</button></div>
                </form>
              </ww-wo-dialog>
            }
          }
        }
      }
      <ng-template #reasonField>
        <div class="ww-field" [class.is-invalid]="!!errs()['reason']"><label for="po-reason">{{ c.reason }} <span class="ww-req">{{ c.req }}</span></label>
          <textarea class="ww-textarea" id="po-reason" name="reason" rows="3" maxlength="320" [value]="dv()['reason'] ?? ''" (input)="setD('reason', $any($event.target).value)"
            [attr.aria-invalid]="errs()['reason'] ? 'true' : null" [attr.aria-describedby]="errs()['reason'] ? 'po-reason-e' : null"></textarea>
          @if (errs()['reason']) { <span class="ww-error" id="po-reason-e">{{ errs()['reason'] }}</span> }</div>
      </ng-template>
      <ng-template #insuranceField>
        <div class="ww-field" [class.is-invalid]="!!errs()['insurance']"><label for="po-ins">{{ s.insuranceReason }} <span class="ww-req">{{ c.req }}</span></label>
          <textarea class="ww-textarea" id="po-ins" name="insuranceOverrideReason" rows="2" maxlength="500" [value]="dv()['insurance'] ?? ''" (input)="setD('insurance', $any($event.target).value)"
            [attr.aria-invalid]="errs()['insurance'] ? 'true' : null" [attr.aria-describedby]="errs()['insurance'] ? 'po-ins-e' : null"></textarea>
          @if (errs()['insurance']) { <span class="ww-error" id="po-ins-e">{{ errs()['insurance'] }}</span> }</div>
      </ng-template>
    } @else { <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ c.loading }}</div></div> }
  `,
})
export class PoDetail implements OnInit {
  readonly s = pur.order;
  readonly iv = pur.invoices;
  readonly ol = pur.orders;
  readonly rv = pur.receiving;
  readonly c = pur.common;
  readonly ps = pur.poStates;
  readonly f = PURCHASING_FORMS;
  readonly methods = METHODS;
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly toast = inject(Toast);
  private readonly dirty = inject(DirtyTracker);
  private readonly title = inject(Title);
  private readonly session = inject(Session);
  private readonly id = inject(ActivatedRoute).snapshot.paramMap.get('id') ?? '';
  private readonly attempt = new OpAttempt();

  readonly v = signal<PurchaseOrderView | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  readonly asking = signal<Ask>(null);
  /** Run 16 R2 (INV-25d): the order's invoices (read only when the server sent the summary, i.e. the caller sees the order's prices). */
  readonly invoices = signal<VendorInvoiceView[]>([]);
  readonly invoiceError = signal<ApiError | null>(null);
  invoicesFailed = (x: ApiError) => messageOf(x, this.iv.loadFailed);
  readonly canOrder = this.session.can('purchasing.order');
  readonly dlgError = signal<string | null>(null);
  readonly errs = signal<Record<string, string>>({});
  readonly dv = signal<Record<string, string>>({});
  readonly askInsurance = signal(false);
  /** Prices are shown only when the server sent them (purchasing.order / view_costs); never as 0. */
  readonly prices = computed(() => (this.v()?.lines ?? []).some((l) => typeof l.unitPriceUsd === 'number'));

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    void this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    try {
      const po = await this.api.get<PurchaseOrderView>(`/purchasing/orders/${this.id}`);
      this.v.set({ ...po, blockedReasons: po.blockedReasons ?? {}, allowedActions: po.allowedActions ?? [] });
      this.title.setTitle(`${po.number} - Wrenchwell`);
      this.askInsurance.set(po.vendorInsuranceStatus === 'expired' || po.vendorInsuranceStatus === 'none');
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.loadError.set(x);
      return;
    }
    await this.loadInvoices();
  }

  /** OR8: the invoice list is read on its own; its failure shows inside the invoice section and never blanks the order page. */
  private async loadInvoices(): Promise<void> {
    this.invoiceError.set(null);
    if (!this.v()?.invoiceSummary) {
      this.invoices.set([]);
      return;
    }
    try {
      this.invoices.set(await this.api.get<VendorInvoiceView[]>(`/purchasing/orders/${this.id}/invoices`));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.invoices.set([]);
      this.invoiceError.set(x);
    }
  }

  act(a: string) {
    const po = this.v();
    return po ? poAction(po, a) : { show: false, enabled: false, why: null };
  }

  open(a: NonNullable<Ask>): void {
    this.errs.set({});
    this.dlgError.set(null);
    this.failure.set(null);
    this.dv.set({});
    this.asking.set(a);
  }

  dismiss(key: string): void {
    this.dirty.clear(key);
    this.asking.set(null);
  }

  setD(k: string, value: string): void {
    this.dv.set({ ...this.dv(), [k]: value });
  }

  private insurance(): string | null | false {
    if (!this.askInsurance()) return null;
    const r = (this.dv()['insurance'] ?? '').trim();
    if (r.length < 3 || r.length > 500) {
      this.errs.set({ ...this.errs(), insurance: this.c.reasonRequired });
      return false;
    }
    return r;
  }

  private async post(url: string, body: unknown, done: string, key: string | null, reload = false): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.failure.set(null);
    this.dlgError.set(null);
    try {
      const res = await this.op.post<PurchaseOrderView>(url, body, this.attempt.op({ url, body }));
      this.attempt.done();
      if (key) this.dirty.clear(key);
      this.asking.set(null);
      this.toast.show(done);
      if (reload) await this.load();
      else if (res && typeof res === 'object' && 'lines' in res) this.v.set({ ...res, blockedReasons: res.blockedReasons ?? {}, allowedActions: res.allowedActions ?? [] });
      else await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      if (codeOf(x) === 'insurance_reason_required') this.askInsurance.set(true);
      const m = x.status === 412 ? this.c.conflict : messageOf(x, this.s.failed);
      if (key) this.dlgError.set(m);
      else this.failure.set(m);
    } finally {
      this.busy.set(false);
    }
  }

  async approve(): Promise<void> {
    const po = this.v();
    if (!po) return;
    const ins = this.askInsurance() ? (this.dv()['insurance'] ?? '').trim() || null : null;
    await this.post(`/purchasing/orders/${po.id}/approve`, { insuranceOverrideReason: ins, rowVersion: po.rowVersion }, fmt(this.s.approved, { number: po.number }), null);
  }

  async send(): Promise<void> {
    const po = this.v();
    if (!po) return;
    const d = this.dv();
    const e: Record<string, string> = {};
    if (!d['method']) e['method'] = this.s.methodRequired;
    const ref = (d['reference'] ?? '').trim();
    if (!referenceOk(ref)) e['reference'] = this.s.sendReferenceHint;
    this.errs.set(e);
    const ins = this.insurance();
    if (Object.keys(e).length || ins === false) return;
    await this.post(`/purchasing/orders/${po.id}/send`, { method: d['method'], reference: ref || null, insuranceOverrideReason: ins }, fmt(this.s.sent, { number: po.number }), this.f.poSend);
  }

  async closeOrder(): Promise<void> {
    const po = this.v();
    if (!po) return;
    await this.post(`/purchasing/orders/${po.id}/close`, { note: (this.dv()['note'] ?? '').trim() || null }, fmt(this.s.closed, { number: po.number }), this.f.poClose);
  }

  private reason(message = this.c.reasonRequired): string | null {
    const r = (this.dv()['reason'] ?? '').trim();
    if (r.length < 3 || r.length > 300) {
      this.errs.set({ reason: message });
      return null;
    }
    return r;
  }

  async cancelOrder(): Promise<void> {
    const po = this.v();
    const reason = this.reason();
    if (!po || reason === null) return;
    await this.post(`/purchasing/orders/${po.id}/cancel`, { reason }, fmt(this.s.cancelled, { number: po.number }), this.f.poCancel);
  }

  async shortClose(l: PoLineView): Promise<void> {
    const po = this.v();
    const reason = this.reason();
    if (!po || reason === null) return;
    await this.post(`/purchasing/orders/${po.id}/short-close-line`, { lineId: l.id, reason }, fmt(this.s.shortDone, { n: l.lineNo }), this.f.poShortClose);
  }

  /** Run 16 R2 (INV-25c): void with a reason (3 to 300); one POST per attempt (busy guard), the order and its invoices are read again. */
  async voidInvoice(i: VendorInvoiceView): Promise<void> {
    const po = this.v();
    const reason = this.reason(this.iv.voidReasonBad);
    if (!po || reason === null) return;
    await this.post(`/purchasing/orders/${po.id}/invoices/${i.id}/void`, { reason }, fmt(this.iv.voided, { number: i.invoiceNumber }), this.f.invoiceVoid, true);
  }

  docUrl = (po: string, inv: string) => `/api/v1/purchasing/orders/${po}/invoices/${inv}/document/content`;
  csvUrl = (id: string) => `/api/v1/purchasing/orders/${id}/csv`;
  methodWord = (m: string | null) => (m ? this.s.methods[m] ?? m : this.c.dash);
  money = (n: number | null | undefined) => money(n);
  unit = (n: number | null | undefined) => price(n);
  q = (n: number) => qtyText(n);
  fmtText = (t: string, v: Record<string, string | number | null | undefined>) => fmt(t, v);
  when = (iso: string) => {
    const zone = this.session.me()?.organization.defaultTimeZone ?? 'UTC';
    const t = new Date(iso);
    return Number.isNaN(t.getTime()) ? iso : `${t.toLocaleString('en-US', { dateStyle: 'medium', timeStyle: 'short', timeZone: zone })} (${zone})`;
  };
}
