import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { OpApi } from '../work-orders/op-api';
import { WoDialog } from '../work-orders/dialog';
import { PartPick } from '../parts/part-pick';
import { PickedPart } from '../parts/parts-r2-models';
import { ListValue, LocationView, OpAttempt, codeOf, decimal, inventoryLists, itemsOf, messageOf } from '../parts/parts-models';
import { PURCHASING_FORMS, PurchaseOrderView, RequisitionView, VendorListRow, listOf, money, price, qtyText } from './pur-models';
import { pur } from './pur-strings';

interface LineRow {
  key: string; lineId: string | null; partId: string; partLabel: string; description: string; quantity: string; unitText: string; price: string; categoryId: string;
  storeroomId: string; neededBy: string;
}
type Ask = 'cancel' | 'record' | null;

let seq = 0;
const nextKey = () => `rl${++seq}`;

/**
 * scr-req-form (/purchasing/requisitions/new, /new?kind=direct&workOrderId= and /:id; INV-23, INV-18; PUR s.5). A draft is edited here:
 * Site, Vendor, Required by, Justification and the lines (standard: Part, Quantity, Estimated unit price, Category, Ship-to storeroom, Needed by;
 * direct: ONE line with Description, Quantity, Unit, Estimated unit price, Category, for the work order it came from). "Save as draft" and
 * "Submit for approval" (an expired or missing vendor insurance asks for the insurance reason the server requires). Any other state is read
 * only with the server's allowedActions: Approve (the approval page), Resubmit, Edit ("Editing returns it for approval"), Create purchase
 * order, Record purchase (direct), Cancel requisition (reason), Copy as new draft. Every POST carries X-Client-Operation-Id.
 */
@Component({
  selector: 'ww-req-form',
  imports: [RouterLink, StateBanner, WoDialog, PartPick],
  changeDetection: ChangeDetectionStrategy.OnPush,
  preserveWhitespaces: true,
  styles: [`
    .pur-form{min-width:0;max-width:100%}
    .pur-form .ww-input,.pur-form .ww-select,.pur-form .ww-textarea,.pur-dlg .ww-input,.pur-dlg .ww-select{width:100%;max-width:100%;box-sizing:border-box}
    .pur-row{display:flex;flex-wrap:wrap;gap:var(--ww-s3)}.pur-row > .ww-field{flex:1 1 180px;min-width:0}
    .pur-line{border:1px solid var(--ww-border);border-radius:8px;padding:var(--ww-s3);margin:0 0 var(--ww-s3);min-width:0}.pur-line legend{font-weight:600}
    .pur-acts{display:flex;flex-wrap:wrap;gap:var(--ww-s2);align-items:flex-start;margin-top:var(--ww-s3)}
    .pur-why{font-size:13px;color:var(--ww-mid);margin:4px 0 0;max-width:360px}
    .pur-facts{display:grid;grid-template-columns:repeat(auto-fill,minmax(180px,1fr));gap:var(--ww-s3)}.pur-facts dt{font-size:13px;color:var(--ww-mid)}.pur-facts dd{margin:0;font-weight:600;overflow-wrap:anywhere}
    td{overflow-wrap:anywhere}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/purchasing/requisitions">{{ rl.title }}</a></li><li aria-current="page">{{ v()?.number ?? heading() }}</li></ol></nav>
    @if (loadError(); as e) {
      @if (e.kind === 'not-found') { <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.notFound }}</h1></div></div> }
      @else { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    } @else if (ready()) {
      <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ heading() }}</h1>
        <p class="ww-sub">@if (v(); as rv) { {{ kinds[rv.kind] ?? rv.kind }}, {{ st[rv.state] ?? rv.state }} } @else { {{ s.intro }} }</p>
        @if (woNumber(); as n) { <p class="ww-sub">{{ fmtText(s.fromOrder, { number: n }) }}</p> }</div></div>
      @if (v(); as rv) {
        @if (rv.state === 'rejected' && rv.rejectedReason) { <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span><p>{{ fmtText(s.rejectedBanner, { reason: rv.rejectedReason }) }}</p></div> }
        @if (rv.state === 'cancelled' && rv.cancelledReason) { <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span><p>{{ fmtText(s.cancelledBanner, { reason: rv.cancelledReason }) }}</p></div> }
        @if (rv.state === 'changed') { <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span><p>{{ s.changedBanner }}</p></div> }
      }
      @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ s.failed }}</h2><p>{{ f }}</p></div></div> }

      @if (editable()) {
        <form class="ww-form pur-form" [attr.data-ww-form]="f.requisition" [attr.aria-label]="s.formLabel" (submit)="$event.preventDefault(); save(false)" novalidate>
          @let e = errs();
          <div class="pur-row">
            @if (!direct() || !workOrderId()) {
              <div class="ww-field" [class.is-invalid]="!!e['siteId']"><label for="rq-site">{{ s.site }} <span class="ww-req">{{ c.req }}</span></label>
                <select class="ww-select" id="rq-site" name="siteId" (change)="siteId.set($any($event.target).value)"
                  [attr.aria-invalid]="e['siteId'] ? 'true' : null" [attr.aria-describedby]="e['siteId'] ? 'rq-site-e' : null">
                  <option value="" [selected]="!siteId()">{{ s.chooseSite }}</option>
                  @for (x of sites(); track x.id) { <option [value]="x.id" [selected]="siteId() === x.id">{{ x.name }}</option> }
                </select>
                @if (e['siteId']) { <span class="ww-error" id="rq-site-e">{{ e['siteId'] }}</span> }</div>
            }
            <div class="ww-field" [class.is-invalid]="!!e['vendorId']"><label for="rq-vendor">{{ s.vendor }} <span class="ww-req">{{ c.opt }}</span></label>
              <select class="ww-select" id="rq-vendor" name="vendorId" (change)="vendorId.set($any($event.target).value)"
                [attr.aria-invalid]="e['vendorId'] ? 'true' : null" [attr.aria-describedby]="e['vendorId'] ? 'rq-vendor-e' : null">
                <option value="" [selected]="!vendorId()">{{ s.noVendor }}</option>
                @for (x of vendors(); track x.id) { <option [value]="x.id" [selected]="vendorId() === x.id">{{ x.name }}</option> }
              </select>
              @if (e['vendorId']) { <span class="ww-error" id="rq-vendor-e">{{ e['vendorId'] }}</span> }</div>
            <div class="ww-field"><label for="rq-by">{{ s.requiredBy }} <span class="ww-req">{{ c.opt }}</span></label>
              <input class="ww-input" id="rq-by" name="requiredBy" type="date" [value]="requiredBy()" (input)="requiredBy.set($any($event.target).value)" (change)="requiredBy.set($any($event.target).value)"></div>
          </div>
          <div class="ww-field" [class.is-invalid]="!!e['justification']"><label for="rq-just">{{ s.justification }} <span class="ww-req">{{ direct() ? c.req : c.opt }}</span></label>
            <textarea class="ww-textarea" id="rq-just" name="justification" rows="2" maxlength="500" [value]="justification()" (input)="justification.set($any($event.target).value)"
              [attr.aria-invalid]="e['justification'] ? 'true' : null" [attr.aria-describedby]="e['justification'] ? 'rq-just-h rq-just-e' : 'rq-just-h'"></textarea>
            <span class="ww-hint" id="rq-just-h">{{ s.justificationHint }}</span>
            @if (e['justification']) { <span class="ww-error" id="rq-just-e">{{ e['justification'] }}</span> }</div>

          <h2>{{ s.linesTitle }}</h2>
          @for (l of lines(); track l.key; let i = $index) {
            <fieldset class="pur-line"><legend>{{ fmtText(s.line, { n: i + 1 }) }}</legend>
              @if (!direct()) {
                @if (l.partId && l.partLabel) {
                  <p><span class="ww-hint">{{ s.part }}:</span> {{ l.partLabel }} <button type="button" class="ww-btn ww-btn-sm" (click)="pickPart(l.key, null)">{{ changePart }}</button></p>
                } @else {
                  <ww-part-pick [inputId]="'rq-part-' + l.key" [label]="s.part" [required]="true" [error]="e[l.key + '.partId'] ?? null" (chosen)="pickPart(l.key, $event)" />
                }
              } @else {
                <div class="ww-field" [class.is-invalid]="!!e[l.key + '.description']"><label [for]="'rq-desc-' + l.key">{{ s.description }} <span class="ww-req">{{ c.req }}</span></label>
                  <input class="ww-input" [id]="'rq-desc-' + l.key" name="description" maxlength="200" [value]="l.description" (input)="setLine(l.key, 'description', $any($event.target).value)"
                    [attr.aria-invalid]="e[l.key + '.description'] ? 'true' : null" [attr.aria-describedby]="e[l.key + '.description'] ? 'rq-desc-e-' + l.key : null">
                  @if (e[l.key + '.description']) { <span class="ww-error" [id]="'rq-desc-e-' + l.key">{{ e[l.key + '.description'] }}</span> }</div>
              }
              <div class="pur-row">
                <div class="ww-field" [class.is-invalid]="!!e[l.key + '.quantity']"><label [for]="'rq-qty-' + l.key">{{ s.quantity }} <span class="ww-req">{{ c.req }}</span></label>
                  <input class="ww-input ww-num" [id]="'rq-qty-' + l.key" name="quantity" inputmode="decimal" [value]="l.quantity" (input)="setLine(l.key, 'quantity', $any($event.target).value)"
                    [attr.aria-invalid]="e[l.key + '.quantity'] ? 'true' : null" [attr.aria-describedby]="e[l.key + '.quantity'] ? 'rq-qty-e-' + l.key : null">
                  @if (e[l.key + '.quantity']) { <span class="ww-error" [id]="'rq-qty-e-' + l.key">{{ e[l.key + '.quantity'] }}</span> }</div>
                @if (direct()) {
                  <div class="ww-field" [class.is-invalid]="!!e[l.key + '.unitText']"><label [for]="'rq-unit-' + l.key">{{ s.unit }} <span class="ww-req">{{ c.req }}</span></label>
                    <input class="ww-input" [id]="'rq-unit-' + l.key" name="unitText" maxlength="20" [value]="l.unitText" (input)="setLine(l.key, 'unitText', $any($event.target).value)"
                      [attr.aria-invalid]="e[l.key + '.unitText'] ? 'true' : null" [attr.aria-describedby]="e[l.key + '.unitText'] ? 'rq-unit-e-' + l.key : null">
                    @if (e[l.key + '.unitText']) { <span class="ww-error" [id]="'rq-unit-e-' + l.key">{{ e[l.key + '.unitText'] }}</span> }</div>
                }
                <div class="ww-field" [class.is-invalid]="!!e[l.key + '.estimatedUnitPriceUsd']"><label [for]="'rq-price-' + l.key">{{ s.price }} <span class="ww-req">{{ c.req }}</span></label>
                  <input class="ww-input ww-num" [id]="'rq-price-' + l.key" name="estimatedUnitPriceUsd" inputmode="decimal" [value]="l.price" (input)="setLine(l.key, 'price', $any($event.target).value)"
                    [attr.aria-invalid]="e[l.key + '.estimatedUnitPriceUsd'] ? 'true' : null" [attr.aria-describedby]="e[l.key + '.estimatedUnitPriceUsd'] ? 'rq-price-e-' + l.key : null">
                  @if (e[l.key + '.estimatedUnitPriceUsd']) { <span class="ww-error" [id]="'rq-price-e-' + l.key">{{ e[l.key + '.estimatedUnitPriceUsd'] }}</span> }</div>
                <div class="ww-field"><label [for]="'rq-cat-' + l.key">{{ s.category }} <span class="ww-req">{{ c.opt }}</span></label>
                  <select class="ww-select" [id]="'rq-cat-' + l.key" name="categoryId" (change)="setLine(l.key, 'categoryId', $any($event.target).value)">
                    <option value="" [selected]="!l.categoryId">{{ s.chooseCategory }}</option>
                    @for (k of categories(); track k.id) { <option [value]="k.id" [selected]="l.categoryId === k.id">{{ k.label }}</option> }
                  </select></div>
                @if (!direct()) {
                  <div class="ww-field" [class.is-invalid]="!!e[l.key + '.storeroomId']"><label [for]="'rq-room-' + l.key">{{ s.storeroom }} <span class="ww-req">{{ c.req }}</span></label>
                    <select class="ww-select" [id]="'rq-room-' + l.key" name="storeroomId" (change)="setLine(l.key, 'storeroomId', $any($event.target).value)"
                      [attr.aria-invalid]="e[l.key + '.storeroomId'] ? 'true' : null" [attr.aria-describedby]="e[l.key + '.storeroomId'] ? 'rq-room-e-' + l.key : null">
                      <option value="" [selected]="!l.storeroomId">{{ s.chooseStoreroom }}</option>
                      @for (r of siteRooms(); track r.id) { <option [value]="r.id" [selected]="l.storeroomId === r.id">{{ r.code }}{{ r.name ? ' ' + r.name : '' }}</option> }
                    </select>
                    @if (e[l.key + '.storeroomId']) { <span class="ww-error" [id]="'rq-room-e-' + l.key">{{ e[l.key + '.storeroomId'] }}</span> }</div>
                  <div class="ww-field"><label [for]="'rq-need-' + l.key">{{ s.neededBy }} <span class="ww-req">{{ c.opt }}</span></label>
                    <input class="ww-input" [id]="'rq-need-' + l.key" name="neededBy" type="date" [value]="l.neededBy" (input)="setLine(l.key, 'neededBy', $any($event.target).value)"
                      (change)="setLine(l.key, 'neededBy', $any($event.target).value)"></div>
                }
              </div>
              @if (!direct() && lines().length > 1) {
                <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="fmtText(s.removeLineName, { n: i + 1 })" (click)="removeLine(l.key)">{{ s.removeLine }}</button>
              }
            </fieldset>
          }
          @if (e['lines']) { <p class="ww-error" role="alert">{{ e['lines'] }}</p> }
          @if (!direct()) { <button type="button" class="ww-btn" id="rq-add-line" (click)="addLine()">{{ s.addLine }}</button> }
          @if (askInsurance()) {
            <div class="ww-field" [class.is-invalid]="!!e['insuranceOverrideReason']"><label for="rq-ins">{{ s.insuranceReason }} <span class="ww-req">{{ c.req }}</span></label>
              <textarea class="ww-textarea" id="rq-ins" name="insuranceOverrideReason" rows="2" maxlength="500" [value]="insuranceReason()" (input)="insuranceReason.set($any($event.target).value)"
                [attr.aria-invalid]="e['insuranceOverrideReason'] ? 'true' : null" [attr.aria-describedby]="e['insuranceOverrideReason'] ? 'rq-ins-h rq-ins-e' : 'rq-ins-h'"></textarea>
              <span class="ww-hint" id="rq-ins-h">{{ s.insuranceHint }}</span>
              @if (e['insuranceOverrideReason']) { <span class="ww-error" id="rq-ins-e">{{ e['insuranceOverrideReason'] }}</span> }</div>
          }
          <div class="pur-acts">
            <button type="submit" class="ww-btn" [disabled]="busy()">{{ s.saveDraft }}</button>
            <div><button type="button" class="ww-btn ww-btn--primary" [disabled]="busy() || !!submitWhy()" [attr.aria-describedby]="submitWhy() ? 'rq-submit-why' : null" (click)="save(true)">{{ s.submit }}</button>
              @if (submitWhy(); as w) { <p class="pur-why" id="rq-submit-why">{{ w }}</p> }</div>
            @if (has('cancel')) { <button type="button" class="ww-btn ww-btn--danger" [disabled]="busy()" (click)="open('cancel')">{{ s.cancel }}</button> }
          </div>
        </form>
      } @else if (v(); as rv) {
        <dl class="pur-facts">
          <div><dt>{{ s.site }}</dt><dd>{{ rv.siteName ?? c.dash }}</dd></div>
          <div><dt>{{ s.vendor }}</dt><dd>@if (rv.vendorId) { <a [routerLink]="['/purchasing/vendors', rv.vendorId]">{{ rv.vendorName }}</a> } @else { {{ c.dash }} }</dd></div>
          <div><dt>{{ rl.requester }}</dt><dd>{{ rv.requesterName ?? c.dash }}</dd></div>
          @if (rv.workOrderId) { <div><dt>{{ s.workOrder }}</dt><dd><a class="ww-mono" [routerLink]="['/work-orders', rv.workOrderId]">{{ rv.workOrderNumber }}</a></dd></div> }
          @if (rv.requiredBy) { <div><dt>{{ s.requiredBy }}</dt><dd>{{ rv.requiredBy }}</dd></div> }
          @if (money(rv.totalUsd)) { <div><dt>{{ rl.total }}</dt><dd class="ww-num">{{ money(rv.totalUsd) }}</dd></div> }
          @if (rv.justification) { <div><dt>{{ s.justification }}</dt><dd>{{ rv.justification }}</dd></div> }
          @if (rv.orders.length) { <div><dt>{{ s.orders }}</dt><dd>@for (o of rv.orders; track o.id) { <a class="ww-mono" [routerLink]="['/purchasing/orders', o.id]">{{ o.number }}</a> }</dd></div> }
        </dl>
        <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ s.linesTitle }}</caption>
          <thead><tr><th scope="col">#</th><th scope="col">{{ s.part }}</th><th scope="col">{{ s.description }}</th><th scope="col" class="ww-r">{{ s.quantity }}</th>
            <th scope="col" class="ww-r">{{ s.price }}</th><th scope="col" class="ww-r">{{ s.lineTotal }}</th><th scope="col">{{ s.storeroom }}</th></tr></thead>
          <tbody>@for (l of rv.lines; track l.id) {
            <tr><td>{{ l.lineNo }}</td><td class="ww-mono">{{ l.partNumber ?? c.dash }}</td><td>{{ l.description }}@if (l.removed) { <span class="ww-chip ww-chip--neutral">{{ s.removed }}</span> }</td>
              <td class="ww-r ww-num">{{ q(l.quantity) }} {{ l.purchaseUnitCode ?? l.unitText ?? '' }}</td><td class="ww-r ww-num">{{ unit(l.estimatedUnitPriceUsd) }}</td>
              <td class="ww-r ww-num">{{ money(l.lineTotalUsd) }}</td><td>{{ l.storeroomCode ?? c.dash }}</td></tr>
          }</tbody></table></div>
        <div class="pur-acts">
          @if (rv.state === 'submitted') { <a class="ww-btn ww-btn--primary" [routerLink]="['/purchasing/requisitions', rv.id, 'approve']">{{ s.openApproval }}</a> }
          @if (has('resubmit')) { <button type="button" class="ww-btn ww-btn--primary" [disabled]="busy()" (click)="action('resubmit')">{{ s.resubmit }}</button> }
          @if (has('edit_after_approval')) { <div><button type="button" class="ww-btn" [disabled]="busy()" aria-describedby="rq-edit-warn" (click)="action('edit')">{{ s.edit }}</button>
            <p class="pur-why" id="rq-edit-warn">{{ s.editWarn }}</p></div> }
          @if (has('create_order')) { <button type="button" class="ww-btn ww-btn--primary" [disabled]="busy()" (click)="createOrder()">{{ s.createOrder }}</button> }
          @if (has('record_purchase')) { <button type="button" class="ww-btn ww-btn--primary" [disabled]="busy()" (click)="open('record')">{{ s.recordPurchase }}</button> }
          @if (has('cancel')) { <button type="button" class="ww-btn ww-btn--danger" [disabled]="busy()" (click)="open('cancel')">{{ s.cancel }}</button> }
          @if (has('copy')) { <button type="button" class="ww-btn" [disabled]="busy()" (click)="action('copy')">{{ s.copy }}</button> }
        </div>
        @if (rv.decisions.length) {
          <h2>{{ s.decisions }}</h2>
          <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ s.decisionsCaption }}</caption>
            <thead><tr><th scope="col">{{ s.round }}</th><th scope="col">{{ s.decision }}</th><th scope="col">{{ s.by }}</th><th scope="col">{{ s.at }}</th><th scope="col">{{ c.reason }}</th></tr></thead>
            <tbody>@for (d of rv.decisions; track d.roundNo + d.decision + d.decidedAt) {
              <tr><td>{{ d.roundNo }}</td><td>{{ s.decisionWords[d.decision] ?? d.decision }}</td><td>{{ d.decidedByName ?? c.dash }}</td><td>{{ when(d.decidedAt) }}</td><td>{{ d.reason ?? c.dash }}</td></tr>
            }</tbody></table></div>
        }
      }

      @if (asking() === 'cancel') {
        <ww-wo-dialog [heading]="fmtText(s.cancelTitle, { number: v()?.number ?? '' })" (dismissed)="dismiss(f.reqCancel)">
          <form class="ww-form pur-dlg" [attr.data-ww-form]="f.reqCancel" (submit)="$event.preventDefault(); cancelReq()" novalidate>
            @if (dlgError(); as m) { <p class="ww-error" role="alert">{{ m }}</p> }
            <div class="ww-field" [class.is-invalid]="!!dlgErrs()['reason']"><label for="rq-cr">{{ c.reason }} <span class="ww-req">{{ c.req }}</span></label>
              <textarea class="ww-textarea" id="rq-cr" name="reason" rows="3" maxlength="320" [value]="dv()['reason'] ?? ''" (input)="setD('reason', $any($event.target).value)"
                [attr.aria-invalid]="dlgErrs()['reason'] ? 'true' : null" [attr.aria-describedby]="dlgErrs()['reason'] ? 'rq-cr-e' : null"></textarea>
              @if (dlgErrs()['reason']) { <span class="ww-error" id="rq-cr-e">{{ dlgErrs()['reason'] }}</span> }</div>
            <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="dismiss(f.reqCancel)">{{ s.keep }}</button>
              <button type="submit" class="ww-btn ww-btn--danger" [disabled]="busy()">{{ s.cancelSave }}</button></div>
          </form>
        </ww-wo-dialog>
      }
      @if (asking() === 'record') {
        <ww-wo-dialog [heading]="fmtText(s.recordTitle, { number: v()?.number ?? '' })" [intro]="s.recordIntro" (dismissed)="dismiss(f.recordPurchase)">
          <form class="ww-form pur-dlg" [attr.data-ww-form]="f.recordPurchase" (submit)="$event.preventDefault(); recordPurchase()" novalidate>
            @if (dlgError(); as m) { <p class="ww-error" role="alert">{{ m }}</p> }
            @let de = dlgErrs();
            <div class="ww-field" [class.is-invalid]="!!de['vendor']"><label for="rp-vendor">{{ s.vendorName }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input" id="rp-vendor" name="vendorName" maxlength="120" list="rp-vendor-list" autocomplete="off" [value]="dv()['vendor'] ?? ''" (input)="setD('vendor', $any($event.target).value)"
                [attr.aria-invalid]="de['vendor'] ? 'true' : null" [attr.aria-describedby]="de['vendor'] ? 'rp-vendor-h rp-vendor-e' : 'rp-vendor-h'">
              <datalist id="rp-vendor-list">@for (x of vendors(); track x.id) { <option [value]="x.name"></option> }</datalist>
              <span class="ww-hint" id="rp-vendor-h">{{ s.vendorNameHint }}</span>
              @if (de['vendor']) { <span class="ww-error" id="rp-vendor-e">{{ de['vendor'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="!!de['quantity']"><label for="rp-qty">{{ s.quantity }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input ww-num" id="rp-qty" name="quantity" inputmode="decimal" [value]="dv()['quantity'] ?? ''" (input)="setD('quantity', $any($event.target).value)"
                [attr.aria-invalid]="de['quantity'] ? 'true' : null" [attr.aria-describedby]="de['quantity'] ? 'rp-qty-e' : null">
              @if (de['quantity']) { <span class="ww-error" id="rp-qty-e">{{ de['quantity'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="!!de['unitPriceUsd']"><label for="rp-price">{{ unitPriceLabel }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input ww-num" id="rp-price" name="unitPriceUsd" inputmode="decimal" [value]="dv()['unitPriceUsd'] ?? ''" (input)="setD('unitPriceUsd', $any($event.target).value)"
                [attr.aria-invalid]="de['unitPriceUsd'] ? 'true' : null" [attr.aria-describedby]="de['unitPriceUsd'] ? 'rp-price-e' : null">
              @if (de['unitPriceUsd']) { <span class="ww-error" id="rp-price-e">{{ de['unitPriceUsd'] }}</span> }</div>
            <div class="ww-field"><label for="rp-on">{{ s.purchasedOn }} <span class="ww-req">{{ c.opt }}</span></label>
              <input class="ww-input" id="rp-on" name="purchasedOn" type="date" [value]="dv()['purchasedOn'] ?? ''" (change)="setD('purchasedOn', $any($event.target).value)"></div>
            <div class="ww-field"><label for="rp-ref">{{ s.reference }} <span class="ww-req">{{ c.opt }}</span></label>
              <input class="ww-input" id="rp-ref" name="reference" maxlength="200" [value]="dv()['reference'] ?? ''" (input)="setD('reference', $any($event.target).value)"></div>
            <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="dismiss(f.recordPurchase)">{{ c.cancel }}</button>
              <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.recordSave }}</button></div>
          </form>
        </ww-wo-dialog>
      }
    } @else { <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ c.loading }}</div></div> }
  `,
})
export class ReqForm implements OnInit {
  readonly s = pur.requisition;
  readonly rl = pur.requisitions;
  readonly c = pur.common;
  readonly st = pur.reqStates;
  readonly kinds = pur.reqKinds;
  readonly f = PURCHASING_FORMS;
  readonly changePart = pur.requisition.changePart;
  readonly unitPriceLabel = pur.requisition.unitPrice;
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly router = inject(Router);
  private readonly toast = inject(Toast);
  private readonly dirty = inject(DirtyTracker);
  private readonly title = inject(Title);
  private readonly session = inject(Session);
  private readonly route = inject(ActivatedRoute);
  private readonly id = this.route.snapshot.paramMap.get('id');
  private readonly attempt = new OpAttempt();

  readonly v = signal<RequisitionView | null>(null);
  readonly ready = signal(false);
  readonly loadError = signal<ApiError | null>(null);
  readonly failure = signal<string | null>(null);
  readonly errs = signal<Record<string, string>>({});
  readonly busy = signal(false);
  readonly kind = signal<'standard' | 'direct'>('standard');
  readonly workOrderId = signal<string | null>(null);
  readonly woNumber = signal<string | null>(null);
  readonly siteId = signal('');
  readonly vendorId = signal('');
  readonly requiredBy = signal('');
  readonly justification = signal('');
  readonly lines = signal<LineRow[]>([]);
  readonly vendors = signal<VendorListRow[]>([]);
  readonly rooms = signal<LocationView[]>([]);
  readonly categories = signal<ListValue[]>([]);
  readonly askInsurance = signal(false);
  readonly insuranceReason = signal('');
  readonly asking = signal<Ask>(null);
  readonly dlgError = signal<string | null>(null);
  readonly dlgErrs = signal<Record<string, string>>({});
  readonly dv = signal<Record<string, string>>({});

  readonly sites = computed(() => this.session.me()?.sites ?? []);
  readonly direct = computed(() => this.kind() === 'direct');
  readonly siteRooms = computed(() => this.rooms().filter((r) => !this.siteId() || r.siteId === this.siteId()));
  readonly editable = computed(() => {
    const rv = this.v();
    return rv ? rv.state === 'draft' && rv.allowedActions.includes('edit') : this.session.can('purchasing.create');
  });
  readonly heading = computed(() => {
    const rv = this.v();
    return rv ? fmt(this.s.title, { number: rv.number }) : this.direct() ? this.s.titleDirect : this.s.titleNew;
  });
  /** A direct purchase without a work order cannot be submitted (the server refuses it too). */
  readonly submitWhy = computed(() => (this.direct() && !this.workOrderId() ? this.s.directNoWo : null));

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    void this.api.get<unknown>('/purchasing/vendors', { status: 'active' }).then((b) => this.vendors.set(listOf<VendorListRow>(b)), () => undefined);
    void this.api.get<unknown>('/inventory/locations', { kind: 'storeroom' }).then((b) => this.rooms.set(itemsOf<LocationView>(b).filter((r) => r.kind === 'storeroom' && r.status === 'active')), () => undefined);
    void inventoryLists(this.api).then((l) => this.categories.set(l.categories));
    void this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    if (!this.id) {
      const qp = this.route.snapshot.queryParamMap;
      this.kind.set(qp.get('kind') === 'direct' ? 'direct' : 'standard');
      const wo = qp.get('workOrderId');
      if (this.sites().length === 1) this.siteId.set(this.sites()[0].id);
      if (wo) {
        this.kind.set('direct');
        this.workOrderId.set(wo);
        try {
          const w = await this.api.get<{ number: string; siteId: string }>(`/work-orders/${wo}`);
          this.woNumber.set(w.number);
          this.siteId.set(w.siteId);
        } catch (x) {
          if (!(x instanceof ApiError)) throw x;
          this.loadError.set(x);
          return;
        }
      }
      this.lines.set([this.blank()]);
      this.ready.set(true);
      return;
    }
    try {
      this.show(await this.api.get<RequisitionView>(`/purchasing/requisitions/${this.id}`));
      this.ready.set(true);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.loadError.set(x);
    }
  }

  private show(rv: RequisitionView): void {
    this.v.set(rv);
    this.title.setTitle(`${rv.number} - Wrenchwell`);
    this.kind.set(rv.kind === 'direct' ? 'direct' : 'standard');
    this.workOrderId.set(rv.workOrderId);
    this.woNumber.set(rv.workOrderNumber);
    this.siteId.set(rv.siteId);
    this.vendorId.set(rv.vendorId ?? '');
    this.requiredBy.set(rv.requiredBy ?? '');
    this.justification.set(rv.justification ?? '');
    const str = (n: number | null | undefined) => (typeof n === 'number' ? String(n) : '');
    this.lines.set(rv.lines.filter((l) => !l.removed).map((l) => ({
      key: nextKey(), lineId: l.id, partId: l.partId ?? '', partLabel: l.partNumber ? `${l.partNumber} ${l.description}` : '', description: l.description, quantity: str(l.quantity),
      unitText: l.unitText ?? '', price: str(l.estimatedUnitPriceUsd), categoryId: l.categoryId ?? '', storeroomId: l.storeroomId ?? '', neededBy: l.neededBy ?? '',
    })));
    if (!this.lines().length) this.lines.set([this.blank()]);
  }

  private blank(): LineRow {
    return { key: nextKey(), lineId: null, partId: '', partLabel: '', description: '', quantity: '', unitText: '', price: '', categoryId: '', storeroomId: '', neededBy: '' };
  }

  has = (a: string) => !!this.v()?.allowedActions.includes(a);

  addLine(): void {
    const l = this.blank();
    if (this.siteRooms().length === 1) l.storeroomId = this.siteRooms()[0].id;
    this.lines.set([...this.lines(), l]);
    setTimeout(() => document.getElementById(`rq-part-${l.key}`)?.focus());
  }

  removeLine(key: string): void {
    this.lines.set(this.lines().filter((l) => l.key !== key));
    setTimeout(() => document.getElementById('rq-add-line')?.focus());
  }

  pickPart(key: string, p: PickedPart | null): void {
    this.lines.set(this.lines().map((l) => (l.key !== key ? l : p
      ? { ...l, partId: p.id, partLabel: `${p.partNumber} ${p.description}`, description: p.description.slice(0, 200) }
      : { ...l, partId: '', partLabel: '' })));
  }

  setLine(key: string, field: keyof LineRow, value: string): void {
    this.lines.set(this.lines().map((l) => (l.key === key ? { ...l, [field]: value } : l)));
  }

  /** Field checks before a save (the server checks again; price, category and the rest are required only at submit, by the server). */
  private validate(): Record<string, string> {
    const e: Record<string, string> = {};
    if (!this.siteId()) e['siteId'] = this.s.siteRequired;
    if (!this.lines().length) e['lines'] = this.s.noLines;
    for (const l of this.lines()) {
      if (!this.direct() && !l.partId) e[`${l.key}.partId`] = this.s.partRequired;
      if (this.direct() && !l.description.trim()) e[`${l.key}.description`] = this.s.descriptionRequired;
      const n = decimal(l.quantity);
      if (n === null || n === 'bad' || n <= 0) e[`${l.key}.quantity`] = this.s.qtyBad;
      const pr = decimal(l.price);
      if (pr === 'bad' || (typeof pr === 'number' && pr < 0)) e[`${l.key}.estimatedUnitPriceUsd`] = this.s.priceBad;
      if (!this.direct() && !l.storeroomId) e[`${l.key}.storeroomId`] = this.s.storeroomRequired;
    }
    return e;
  }

  private body() {
    return {
      kind: this.kind(), siteId: this.siteId(), vendorId: this.vendorId() || null, workOrderId: this.direct() ? this.workOrderId() : null, requiredBy: this.requiredBy() || null,
      justification: this.justification().trim() || null,
      lines: this.lines().map((l) => {
        const pr = decimal(l.price);
        return {
          lineId: l.lineId, partId: this.direct() ? null : l.partId || null, description: (this.direct() ? l.description : l.description || l.partLabel).trim().slice(0, 200) || null,
          quantity: decimal(l.quantity) as number, purchaseUnitId: null, unitText: this.direct() ? l.unitText.trim() || null : null,
          estimatedUnitPriceUsd: typeof pr === 'number' ? pr : null, categoryId: l.categoryId || null, storeroomId: this.direct() ? null : l.storeroomId || null, neededBy: l.neededBy || null,
        };
      }),
      rowVersion: this.v()?.rowVersion ?? null,
    };
  }

  /** Server field keys (lines[0].estimatedUnitPriceUsd) mapped onto the line rows. */
  private mapErrors(x: ApiError): Record<string, string> {
    const out: Record<string, string> = {};
    for (const [k, msg] of Object.entries(x.fieldErrors())) {
      const m = /^lines\[(\d+)\]\.(\w+)$/i.exec(k);
      const field = (s: string) => s.charAt(0).toLowerCase() + s.slice(1);
      if (m) {
        const row = this.lines()[Number(m[1])];
        if (row) out[`${row.key}.${field(m[2])}`] = msg;
      } else out[field(k)] = msg;
    }
    return out;
  }

  async save(submit: boolean): Promise<void> {
    if (this.busy()) return;
    const e = this.validate();
    if (submit && this.direct() && !this.justification().trim()) e['justification'] = this.s.justificationRequired;
    if (submit && this.askInsurance()) {
      const r = this.insuranceReason().trim();
      if (r.length < 3 || r.length > 500) e['insuranceOverrideReason'] = this.c.reasonRequired;
    }
    this.errs.set(e);
    if (Object.keys(e).length) {
      setTimeout(() => (document.querySelector(`form[data-ww-form="${this.f.requisition}"] [aria-invalid="true"]`) as HTMLElement | null)?.focus());
      return;
    }
    const body = this.body();
    this.busy.set(true);
    this.failure.set(null);
    let saved: RequisitionView;
    try {
      const cur = this.v();
      saved = cur ? await this.api.put<RequisitionView>(`/purchasing/requisitions/${cur.id}`, body)
        : await this.op.post<RequisitionView>('/purchasing/requisitions', body, this.attempt.op(body));
      this.attempt.done();
      this.dirty.clear(this.f.requisition);
      this.show(saved);
      if (!submit) this.toast.show(fmt(this.s.saved, { number: saved.number }));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      this.errs.set(this.mapErrors(x));
      this.failure.set(x.status === 412 ? this.c.conflict : messageOf(x, this.s.failed));
      this.busy.set(false);
      return;
    }
    if (submit) {
      const sb = { insuranceOverrideReason: this.askInsurance() ? this.insuranceReason().trim() : null };
      try {
        const res = await this.op.post<RequisitionView>(`/purchasing/requisitions/${saved.id}/submit`, sb, this.attempt.op({ submit: saved.id, ...sb }));
        this.attempt.done();
        this.toast.show(fmt(this.s.submitted, { number: saved.number }));
        if (res && typeof res === 'object' && 'state' in res) this.show(res);
        else await this.reload(saved.id);
      } catch (x) {
        if (!(x instanceof ApiError)) throw x;
        this.attempt.done(x);
        if (codeOf(x) === 'insurance_reason_required') this.askInsurance.set(true);
        this.errs.set(this.mapErrors(x));
        this.failure.set(messageOf(x, this.s.failed));
      }
    }
    this.busy.set(false);
    if (!this.id) void this.router.navigate(['/purchasing/requisitions', saved.id], { replaceUrl: true });
  }

  private async reload(id: string): Promise<void> {
    try {
      this.show(await this.api.get<RequisitionView>(`/purchasing/requisitions/${id}`));
    } catch {
      /* the page keeps the last answer */
    }
  }

  /** Resubmit, Edit (approved back to submitted) and Copy as new draft. */
  async action(a: 'resubmit' | 'edit' | 'copy'): Promise<void> {
    const rv = this.v();
    if (!rv || this.busy()) return;
    this.busy.set(true);
    this.failure.set(null);
    try {
      const body = a === 'resubmit' ? { insuranceOverrideReason: this.askInsurance() ? this.insuranceReason().trim() : null } : a === 'edit' ? null : {};
      const res = await this.op.post<RequisitionView>(`/purchasing/requisitions/${rv.id}/${a}`, body, this.attempt.op({ a, id: rv.id }));
      this.attempt.done();
      if (a === 'copy') {
        this.toast.show(fmt(this.s.copied, { number: res.number }));
        this.show(res); // the same route: the component stays, so the copy is shown here
        void this.router.navigate(['/purchasing/requisitions', res.id], { replaceUrl: true });
        return;
      }
      this.toast.show(fmt(a === 'resubmit' ? this.s.resubmitted : this.s.reopened, { number: rv.number }));
      if (res && typeof res === 'object' && 'state' in res) this.show(res);
      else await this.reload(rv.id);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      if (codeOf(x) === 'insurance_reason_required') this.askInsurance.set(true);
      this.failure.set(messageOf(x, this.s.failed));
    } finally {
      this.busy.set(false);
    }
  }

  async createOrder(): Promise<void> {
    const rv = this.v();
    if (!rv || this.busy()) return;
    this.busy.set(true);
    this.failure.set(null);
    const body = { vendorId: null, insuranceOverrideReason: this.askInsurance() ? this.insuranceReason().trim() : null };
    try {
      const res = await this.op.post<{ orders: PurchaseOrderView[] }>(`/purchasing/requisitions/${rv.id}/orders`, body, this.attempt.op({ orders: rv.id, ...body }));
      this.attempt.done();
      const orders = res?.orders ?? [];
      this.toast.show(fmt(this.rl.ordersCreated, { numbers: orders.map((o) => o.number).join(', ') }));
      if (orders.length) void this.router.navigate(['/purchasing/orders', orders[0].id]);
      else await this.reload(rv.id);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      if (codeOf(x) === 'insurance_reason_required') this.askInsurance.set(true);
      this.failure.set(messageOf(x, this.s.failed));
    } finally {
      this.busy.set(false);
    }
  }

  open(a: Ask): void {
    this.dlgError.set(null);
    this.dlgErrs.set({});
    const line = this.v()?.lines.find((l) => !l.removed);
    this.dv.set(a === 'record' ? { quantity: line ? String(line.quantity) : '', unitPriceUsd: typeof line?.estimatedUnitPriceUsd === 'number' ? String(line.estimatedUnitPriceUsd) : '',
      vendor: this.v()?.vendorName ?? '' } : {});
    this.asking.set(a);
  }

  dismiss(key: string): void {
    this.dirty.clear(key);
    this.asking.set(null);
  }

  setD(k: string, value: string): void {
    this.dv.set({ ...this.dv(), [k]: value });
  }

  private async dialogWrite(key: string, url: string, body: unknown, done: string): Promise<void> {
    const rv = this.v();
    if (!rv || this.busy()) return;
    this.busy.set(true);
    this.dlgError.set(null);
    try {
      const res = await this.op.post<RequisitionView>(url, body, this.attempt.op({ url, body }));
      this.attempt.done();
      this.dirty.clear(key);
      this.asking.set(null);
      this.toast.show(done);
      if (res && typeof res === 'object' && 'lines' in res) this.show(res);
      else await this.reload(rv.id);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      const fe: Record<string, string> = {};
      for (const [k, m] of Object.entries(x.fieldErrors())) fe[k.charAt(0).toLowerCase() + k.slice(1)] = m;
      if (Object.keys(fe).length) this.dlgErrs.set(fe);
      this.dlgError.set(messageOf(x, this.c.failed));
    } finally {
      this.busy.set(false);
    }
  }

  async cancelReq(): Promise<void> {
    const rv = this.v();
    const reason = (this.dv()['reason'] ?? '').trim();
    if (!rv) return;
    if (reason.length < 3 || reason.length > 300) {
      this.dlgErrs.set({ reason: this.c.reasonRequired });
      return;
    }
    await this.dialogWrite(this.f.reqCancel, `/purchasing/requisitions/${rv.id}/cancel`, { reason }, fmt(this.s.cancelled, { number: rv.number }));
  }

  /** Record purchase (direct): the vendor typed or matched by name, the actual quantity and unit price. */
  async recordPurchase(): Promise<void> {
    const rv = this.v();
    if (!rv) return;
    const d = this.dv();
    const e: Record<string, string> = {};
    const name = (d['vendor'] ?? '').trim();
    if (!name) e['vendor'] = this.s.vendorRequired;
    const q = decimal(d['quantity'] ?? '');
    if (q === null || q === 'bad' || q <= 0) e['quantity'] = this.s.qtyBad;
    const p = decimal(d['unitPriceUsd'] ?? '');
    if (p === null || p === 'bad' || p < 0) e['unitPriceUsd'] = this.s.priceBad;
    this.dlgErrs.set(e);
    if (Object.keys(e).length) return;
    const match = this.vendors().find((x) => x.name.trim().toLowerCase() === name.toLowerCase());
    const body = { vendorId: match?.id ?? null, vendorName: match ? null : name, quantity: q as number, unitPriceUsd: p as number, purchasedOn: d['purchasedOn'] || null,
      reference: (d['reference'] ?? '').trim() || null };
    await this.dialogWrite(this.f.recordPurchase, `/purchasing/requisitions/${rv.id}/record-purchase`, body, fmt(this.s.recorded, { number: rv.number }));
  }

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
