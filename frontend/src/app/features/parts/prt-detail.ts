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
import {
  BinStockRow, INVENTORY_FORMS, LedgerRow, LocationView, OpAttempt, PartView, PrtStatus, StoreroomSettingView, UnitView, UsedOnRow, decimal, fieldErrors, itemsOf,
  messageOf, qty, signedQty, usd,
} from './parts-models';
import { prt } from './parts-strings';
import { StkAdjust } from './stk-adjust';
import { StkPack } from './stk-pack';
import { pk } from '../../core/strings/pack-records';
import { PrtContext } from './prt-context';
import { PrtHazard } from './part-pick';
import { PartContextView } from './parts-r2-models';
import { prt2 } from './parts-r2-strings';
import { PrtCostLayers } from './prt-cost-layers';

type Tab = 'overview' | 'stock' | 'ledger' | 'usedOn' | 'alternates' | 'attachments';
type Ask =
  | { kind: 'transition'; transition: 'retire' | 'reactivate' }
  | { kind: 'criticality' }
  | { kind: 'conversion' }
  | { kind: 'supplier' }
  | { kind: 'levels'; room: LocationView; setting: StoreroomSettingView | null }
  | { kind: 'move' }
  | { kind: 'pack' };
type Field = Record<string, string>;

/**
 * scr-prt-detail (/parts/:id; INV-01, INV-04, INV-06, INV-09, INV-10): the header (part number, description, status word, Hazard and criticality
 * chips, the hazard banner and the Retired banner), the actions (Edit part, Retire part or Reactivate part from the server's allowedTransitions,
 * Override criticality: inventory.edit; Print labels; Post a movement: inventory.receive or inventory.adjust) and the tabs Overview (facts,
 * quantities from the server, units and conversions prt-conversion, supplier part numbers prt-supplier, stocking levels per storeroom
 * prt-storeroom-setting), Stock by bin, Ledger (the part's recent movements) and Used on (asset bills of materials). Costs only with
 * work_orders.view_costs (the server omits them otherwise). Every write carries X-Client-Operation-Id.
 */
@Component({
  selector: 'ww-prt-detail',
  imports: [RouterLink, NgTemplateOutlet, StateBanner, WoDialog, PrtStatus, StkAdjust, StkPack, PrtContext, PrtHazard, PrtCostLayers],
  changeDetection: ChangeDetectionStrategy.OnPush,
  preserveWhitespaces: true,
  styles: [`
    .prt-tabs{display:flex;flex-wrap:wrap;border-bottom:1px solid var(--ww-border);margin:var(--ww-s4) 0}
    .prt-tabs button{background:none;border:0;border-bottom:3px solid transparent;min-height:44px;padding:0 var(--ww-s4);font:inherit;color:var(--ww-ink);cursor:pointer}
    .prt-tabs button[aria-selected="true"]{border-bottom-color:var(--ww-brand-dark);font-weight:600;color:var(--ww-brand-dark)}
    .prt-facts{display:grid;grid-template-columns:repeat(auto-fill,minmax(170px,1fr));gap:var(--ww-s3);margin:0 0 var(--ww-s3)}
    .prt-facts > div{margin:0}.prt-facts dt{font-size:13px;color:var(--ww-mid)}.prt-facts dd{margin:0;font-weight:600}
    .prt-actions{display:flex;flex-wrap:wrap;gap:var(--ww-s2);align-items:flex-start}
    .prt-why{font-size:13px;color:var(--ww-mid);margin:4px 0 0;max-width:360px}
    .prt-sec{margin-top:var(--ww-s4)}.prt-sec h2{font-size:1.0625rem}
    .prt-row{display:flex;flex-wrap:wrap;gap:var(--ww-s3)}.prt-row > .ww-field{flex:1 1 140px;min-width:0}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.parts }}</li><li><a routerLink="/parts">{{ c.parts }}</a></li><li aria-current="page">{{ part()?.partNumber ?? '' }}</li></ol></nav>
    @if (loadError(); as e) {
      @if (e.kind === 'not-found') { <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ d.notFound }}</h1><p class="ww-sub">{{ d.notFoundBody }}</p></div></div> }
      @else { <ww-state [error]="e" [what]="d.what" (retry)="load()" /> }
    } @else if (part(); as p) {
      <div class="ww-pagehead">
        <div><h1 id="page-h" tabindex="-1"><span class="ww-mono">{{ p.partNumber }}</span> {{ p.description }}</h1>
          <p class="ww-sub"><ww-prt-status [status]="p.status" />
            @if (p.hazardous) { <span class="ww-chip ww-chip--warning"><svg class="ww-ico ww-ico--sm" aria-hidden="true" focusable="false"><use href="#i-alert"></use></svg>{{ l.hazardChip }}</span> }
            @if (p.criticality) { <span [class]="'ww-chip ww-chip--' + tone(p.criticality)">{{ fmtText(l.critChip, { c: p.criticality }) }}</span> }</p></div>
        <div class="prt-actions">
          @if (canEdit && p.status === 'active') { <div><a class="ww-btn" [routerLink]="['/parts', p.id, 'edit']">{{ d.edit }}</a></div> }
          @if (p.allowedTransitions.includes('retire')) {
            <div><button type="button" class="ww-btn ww-btn--danger" [disabled]="!canEdit" [attr.aria-describedby]="canEdit ? null : 'prt-edit-why'" (click)="open({ kind: 'transition', transition: 'retire' })">{{ d.retire }}</button></div>
          }
          @if (p.allowedTransitions.includes('reactivate')) {
            <div><button type="button" class="ww-btn" [disabled]="!canEdit" [attr.aria-describedby]="canEdit ? null : 'prt-edit-why'" (click)="open({ kind: 'transition', transition: 'reactivate' })">{{ d.reactivate }}</button></div>
          }
          <div><button type="button" class="ww-btn" [disabled]="!canEdit" [attr.aria-describedby]="canEdit ? null : 'prt-edit-why'" (click)="open({ kind: 'criticality' })">{{ d.override }}</button></div>
          <div><a class="ww-btn" routerLink="/parts/labels" [queryParams]="{ partIds: p.id }">{{ d.printLabels }}</a></div>
          @if (canPack && p.status === 'active') { <div><button type="button" class="ww-btn" (click)="open({ kind: 'pack' })">{{ pks.action }}</button></div> }
          @if (!canEdit) { <p class="prt-why" id="prt-edit-why">{{ editWhy }}</p> }
        </div>
      </div>
      @if (p.status === 'retired') {
        <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span><div><h2>{{ d.retiredTitle }}</h2><p>{{ d.retiredBody }}</p>
          @if (p.retiredReason) { <p>{{ fmtText(d.retiredReason, { reason: p.retiredReason }) }}</p> }</div></div>
      }
      @if (p.hazardous) {
        <ww-prt-hazard [partId]="p.id" [sdsId]="ctx()?.currentSdsId" [heading]="fmtText(d.hazardTitle, { part: p.partNumber })" [body]="d.hazardBody" />
      }
      @if (actionError(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ d.transitionFailed }}</h2><p>{{ f }}</p></div></div> }

      <div class="prt-tabs" role="tablist" [attr.aria-label]="p.partNumber">
        <button type="button" role="tab" id="prt-tab-overview" aria-controls="prt-panel" [attr.aria-selected]="tab() === 'overview'" (click)="go('overview')">{{ d.tabs.overview }}</button>
        <button type="button" role="tab" id="prt-tab-stock" aria-controls="prt-panel" [attr.aria-selected]="tab() === 'stock'" (click)="go('stock')">{{ d.tabs.stock }}</button>
        <button type="button" role="tab" id="prt-tab-ledger" aria-controls="prt-panel" [attr.aria-selected]="tab() === 'ledger'" (click)="go('ledger')">{{ d.tabs.ledger }}</button>
        <button type="button" role="tab" id="prt-tab-usedOn" aria-controls="prt-panel" [attr.aria-selected]="tab() === 'usedOn'" (click)="go('usedOn')">{{ d.tabs.usedOn }}</button>
        <button type="button" role="tab" id="prt-tab-alternates" aria-controls="prt-panel" [attr.aria-selected]="tab() === 'alternates'" (click)="go('alternates')">{{ x.tabs.alternates }}</button>
        <button type="button" role="tab" id="prt-tab-attachments" aria-controls="prt-panel" [attr.aria-selected]="tab() === 'attachments'" (click)="go('attachments')">{{ x.tabs.attachments }}</button>
      </div>
      <div id="prt-panel" role="tabpanel" [attr.aria-labelledby]="'prt-tab-' + tab()">
        @switch (tab()) {
          @case ('overview') {
            <dl class="prt-facts">
              <div><dt>{{ d.shortCode }}</dt> <dd class="ww-mono">{{ p.shortCode }}</dd></div>
              <div><dt>{{ d.baseUnit }}</dt> <dd>{{ p.baseUnitCode }}</dd></div>
              @if (p.manufacturer) { <div><dt>{{ d.manufacturer }}</dt> <dd>{{ p.manufacturer }}</dd></div> }
              @if (p.manufacturerPartNumber) { <div><dt>{{ d.mpn }}</dt> <dd class="ww-mono">{{ p.manufacturerPartNumber }}</dd></div> }
              <div><dt>{{ d.criticality }}</dt> <dd>{{ critText(p) }}</dd></div>
              <div><dt>{{ d.countTier }}</dt> <dd>{{ p.effectiveCountTier }}</dd></div>
              @if (p.shelfLifeDays) { <div><dt>{{ d.shelfLife }}</dt> <dd>{{ fmtText(d.days, { n: p.shelfLifeDays }) }}</dd></div> }
              <div><dt>{{ d.onHand }}</dt> <dd class="ww-num">{{ q(p.onHand) }} {{ p.baseUnitCode }}</dd></div>
              <div><dt>{{ d.reserved }}</dt> <dd class="ww-num">{{ q(p.reserved) }} {{ p.baseUnitCode }}</dd></div>
              <div><dt>{{ d.available }}</dt> <dd class="ww-num">{{ q(p.available) }} {{ p.baseUnitCode }}</dd></div>
              <div><dt>{{ d.onOrder }}</dt> <dd class="ww-num">{{ q(p.onOrder) }} {{ p.baseUnitCode }}</dd></div>
              <div><dt>{{ d.inTransit }}</dt> <dd class="ww-num">{{ q(p.inTransit) }} {{ p.baseUnitCode }}</dd></div>
              @if (canSeeCosts && p.averageUnitCostUsd !== undefined) { <div><dt>{{ fmtText(d.avgCost, { unit: p.baseUnitCode }) }}</dt> <dd>{{ money(p.averageUnitCostUsd) }}</dd></div> }
              @if (canSeeCosts && p.lastReceiptUnitCostUsd !== undefined) { <div><dt>{{ fmtText(d.lastCost, { unit: p.baseUnitCode }) }}</dt> <dd>{{ money(p.lastReceiptUnitCostUsd) }}</dd></div> }
            </dl>
            @if (canSeeCosts && p.costingMethod) { <ww-prt-cost-layers [partId]="p.id" [method]="p.costingMethod" [since]="p.costingSince" [nextCost]="p.nextIssueUnitCostUsd" /> }
            @if (rowError(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ f }}</p></div></div> }
            <section class="prt-sec" aria-labelledby="prt-conv-h"><h2 id="prt-conv-h">{{ d.conversions }}</h2>
              @if (liveConversions().length) {
                <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ d.conversionsCaption }}</caption>
                  <thead><tr><th scope="col">{{ d.unit }}</th><th scope="col" class="ww-r">{{ fmtText(d.factor, { unit: p.baseUnitCode }) }}</th><th scope="col">{{ d.purchase }}</th><th scope="col">{{ d.issue }}</th><th scope="col"><span class="ww-sr">{{ d.retireRow }}</span></th></tr></thead>
                  <tbody>@for (cv of liveConversions(); track cv.id) {
                    <tr><td>{{ cv.unitCode }}</td><td class="ww-r ww-num">{{ cv.factorToBase }}</td><td>{{ cv.forPurchase ? c.yes : c.no }}</td><td>{{ cv.forIssue ? c.yes : c.no }}</td>
                      <td>@if (canEdit) { <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="fmtText(d.retireConversion, { unit: cv.unitCode })" (click)="retireConversion(cv.id, cv.unitCode)">{{ d.retireRow }}</button> }</td></tr>
                  }</tbody></table></div>
              } @else { <p class="ww-muted">{{ d.noConversions }}</p> }
              @if (canEdit && p.status === 'active') { <button type="button" class="ww-btn" (click)="open({ kind: 'conversion' })">{{ d.addConversion }}</button> }
            </section>
            <section class="prt-sec" aria-labelledby="prt-sup-h"><h2 id="prt-sup-h">{{ d.suppliers }}</h2>
              @if (p.supplierNumbers.length) {
                <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ d.suppliersCaption }}</caption>
                  <thead><tr><th scope="col">{{ d.supplier }}</th><th scope="col">{{ d.supplierNumber }}</th><th scope="col">{{ d.note }}</th><th scope="col"><span class="ww-sr">{{ d.retireRow }}</span></th></tr></thead>
                  <tbody>@for (sn of p.supplierNumbers; track sn.id) {
                    <tr><td>{{ sn.supplierName ?? c.dash }}</td><td class="ww-mono">{{ sn.supplierPartNumber }}</td><td>{{ sn.note ?? c.dash }}</td>
                      <td>@if (canEdit) { <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="fmtText(d.retireSupplier, { number: sn.supplierPartNumber })" (click)="retireSupplier(sn.id, sn.supplierPartNumber)">{{ d.retireRow }}</button> }</td></tr>
                  }</tbody></table></div>
              } @else { <p class="ww-muted">{{ d.noSuppliers }}</p> }
              @if (canEdit && p.status === 'active') { <button type="button" class="ww-btn" (click)="open({ kind: 'supplier' })">{{ d.addSupplier }}</button> }
            </section>
            <section class="prt-sec" aria-labelledby="prt-lvl-h"><h2 id="prt-lvl-h">{{ d.levels }}</h2>
              @if (rooms().length) {
                <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ d.levelsCaption }}</caption>
                  <thead><tr><th scope="col">{{ d.storeroom }}</th><th scope="col" class="ww-r">{{ d.min }}</th><th scope="col" class="ww-r">{{ d.max }}</th><th scope="col" class="ww-r">{{ d.lead }}</th>
                    <th scope="col" class="ww-r">{{ d.safety }}</th><th scope="col">{{ d.reorder }}</th><th scope="col"><span class="ww-sr">{{ d.setLevels }}</span></th></tr></thead>
                  <tbody>@for (r of rooms(); track r.id) {
                    @let st = settingOf(r.id);
                    <tr><td>{{ r.code }}{{ r.name ? ' ' + r.name : '' }}</td><td class="ww-r ww-num">{{ q(st?.minQuantity) }}</td><td class="ww-r ww-num">{{ q(st?.maxQuantity) }}</td>
                      <td class="ww-r">{{ st?.leadTimeDays ?? c.dash }}</td><td class="ww-r ww-num">{{ q(st?.safetyStock) }}</td><td>{{ st ? (st.reorderEnabled ? c.yes : c.no) : c.dash }}</td>
                      <td>@if (canSetLevels) { <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="fmtText(d.setLevelsFor, { room: r.code })" (click)="open({ kind: 'levels', room: r, setting: st })">{{ d.setLevels }}</button> }</td></tr>
                  }</tbody></table></div>
              } @else { <p class="ww-muted">{{ d.noRooms }}</p> }
            </section>
          }
          @case ('stock') {
            <div class="ww-actions">
              <div><button type="button" class="ww-btn ww-btn--primary" [disabled]="!canMove || p.status !== 'active'" [attr.aria-describedby]="canMove ? null : 'prt-move-why'" (click)="open({ kind: 'move' })">{{ d.postMovement }}</button>
                @if (!canMove) { <p class="prt-why" id="prt-move-why">{{ d.moveWhy }}</p> }</div>
            </div>
            @if (stockError(); as se) { <ww-state [error]="se" [what]="d.what" (retry)="loadStock()" /> }
            @else if (stock(); as rows) {
              @if (rows.length) {
                <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ d.stockCaption }}</caption>
                  <thead><tr><th scope="col">{{ d.storeroom }}</th><th scope="col">{{ d.bin }}</th><th scope="col" class="ww-r">{{ d.onHand }}</th><th scope="col" class="ww-r">{{ d.reserved }}</th>
                    <th scope="col" class="ww-r">{{ d.available }}</th><th scope="col">{{ d.binStatus }}</th></tr></thead>
                  <tbody>@for (b of rows; track b.binId) {
                    <tr><td>{{ b.storeroomCode }}{{ b.storeroomName ? ' ' + b.storeroomName : '' }}</td><td class="ww-mono">{{ b.binCode }}</td><td class="ww-r ww-num">{{ q(b.onHand) }}</td>
                      <td class="ww-r ww-num">{{ q(b.reserved) }}</td><td class="ww-r ww-num">{{ q(b.available) }}</td><td><ww-prt-status [status]="b.binStatus" /></td></tr>
                  }</tbody></table></div>
              } @else { <div class="ww-empty"><h2>{{ d.noStock }}</h2></div> }
            } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
          }
          @case ('ledger') {
            @if (ledgerError(); as le) { <ww-state [error]="le" [what]="d.what" (retry)="loadLedger()" /> }
            @else if (ledger(); as rows) {
              @if (rows.length) {
                <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ d.ledgerCaption }}</caption>
                  <thead><tr><th scope="col">{{ d.date }}</th><th scope="col">{{ d.type }}</th><th scope="col">{{ d.bin }}</th><th scope="col" class="ww-r">{{ fmtText(d.quantity, { unit: p.baseUnitCode }) }}</th>
                    <th scope="col">{{ d.source }}</th><th scope="col">{{ d.by }}</th>@if (canAdjust) { <th scope="col"><span class="ww-sr">{{ pks.reverse }}</span></th> }</tr></thead>
                  <tbody>@for (t of rows; track t.id) {
                    <tr><td>{{ when(t.recordedAt) }}</td><td>{{ t.packTypeLabel ?? kindWord(t.kind) }}
                        @if (t.reversesTransactionId) { <span class="ww-chip ww-chip--info">{{ pks.reversal }}</span> }
                        @if (t.reversedById) { <span class="ww-chip ww-chip--neutral">{{ pks.reversed }}</span> }</td><td class="ww-mono">{{ t.storeroomCode }} / {{ t.binCode }}</td>
                      <td class="ww-r ww-num">{{ sq(t.quantityBase) }}</td><td>{{ sourceWord(t.sourceType) }}</td><td>{{ t.actorName ?? c.dash }}</td>
                      @if (canAdjust) { <td>@if (!t.reversedById && !t.reversesTransactionId) { <button type="button" class="ww-btn ww-btn-sm" (click)="reversing.set(t)">{{ pks.reverse }}</button> }</td> }</tr>
                  }</tbody></table></div>
              } @else { <div class="ww-empty"><h2>{{ d.noMoves }}</h2></div> }
              <p><a routerLink="/parts/stock/ledger" [queryParams]="{ partId: p.id }">{{ d.openLedger }}</a></p>
            } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
          }
          @case ('usedOn') {
            @if (usedOnError(); as ue) { <ww-state [error]="ue" [what]="d.what" (retry)="loadUsedOn()" /> }
            @else if (usedOn(); as rows) {
              @if (rows.length) {
                <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ d.usedOnCaption }}</caption>
                  <thead><tr><th scope="col">{{ d.asset }}</th><th scope="col" class="ww-r">{{ d.qtyPer }}</th><th scope="col">{{ d.band }}</th></tr></thead>
                  <tbody>@for (u of rows; track u.assetId) {
                    <tr><td><a class="ww-rec" [routerLink]="['/assets', u.assetId]">{{ u.shortCode }} {{ u.assetLabel }}</a></td><td class="ww-r ww-num">{{ q(u.quantity) }} {{ p.baseUnitCode }}</td><td>{{ u.band ?? c.dash }}</td></tr>
                  }</tbody></table></div>
              } @else { <div class="ww-empty"><h2>{{ d.noUse }}</h2></div> }
            } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
          }
          @case ('alternates') { <ww-prt-context [part]="p" [ctx]="ctx()" tab="alternates" (changed)="contextChanged($event)" /> }
          @case ('attachments') { <ww-prt-context [part]="p" [ctx]="ctx()" tab="attachments" (changed)="contextChanged($event)" /> }
        }
      </div>

      @if (reversing(); as rv) { <ww-stk-adjust [reverse]="rv" (done)="moved()" (closed)="reversing.set(null)" /> }
      @if (asking(); as a) {
        @switch (a.kind) {
          @case ('move') {
            <ww-stk-adjust [partId]="p.id" (done)="moved()" (closed)="asking.set(null)" />
          }
          @case ('pack') {
            <ww-stk-pack [partId]="p.id" (done)="moved()" (closed)="asking.set(null)" />
          }
          @case ('transition') {
            @if (a.kind === 'transition') {
              <ww-wo-dialog [heading]="fmtText(d.transitionTitle, { action: a.transition === 'retire' ? d.retire : d.reactivate, part: p.partNumber })"
                [intro]="a.transition === 'retire' ? d.retireIntro : d.reactivateIntro" (dismissed)="dismiss(f.transition)">
                <form class="ww-form" [attr.data-ww-form]="f.transition" (submit)="$event.preventDefault(); transition(a.transition)" novalidate>
                  <ng-container [ngTemplateOutlet]="reasonField" />
                  @if (dialogError(); as m) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ d.transitionFailed }}</h2><p>{{ m }}</p></div></div> }
                  <div class="ww-formfoot">
                    <button type="button" class="ww-btn" (click)="dismiss(f.transition)">{{ c.cancel }}</button>
                    <button type="submit" class="ww-btn" [class.ww-btn--danger]="a.transition === 'retire'" [class.ww-btn--primary]="a.transition !== 'retire'" [disabled]="busy()">{{ a.transition === 'retire' ? d.retire : d.reactivate }}</button>
                  </div>
                </form>
              </ww-wo-dialog>
            }
          }
          @case ('criticality') {
            <ww-wo-dialog [heading]="fmtText(d.criticalityTitle, { part: p.partNumber })" [intro]="d.criticalityIntro" (dismissed)="dismiss(f.criticality)">
              <form class="ww-form" [attr.data-ww-form]="f.criticality" (submit)="$event.preventDefault(); overrideCriticality()" novalidate>
                <div class="ww-field"><label for="prt-band">{{ d.bandField }} <span class="ww-req">{{ c.opt }}</span></label>
                  <select class="ww-select" id="prt-band" name="override" (change)="band.set($any($event.target).value)">
                    <option value="" [selected]="!band()">{{ d.bandClear }}</option>
                    @for (b of bands; track b) { <option [value]="b" [selected]="band() === b">{{ b }}</option> }
                  </select></div>
                <ng-container [ngTemplateOutlet]="reasonField" />
                @if (dialogError(); as m) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ d.criticalityFailed }}</h2><p>{{ m }}</p></div></div> }
                <div class="ww-formfoot">
                  <button type="button" class="ww-btn" (click)="dismiss(f.criticality)">{{ c.cancel }}</button>
                  <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ c.save }}</button>
                </div>
              </form>
            </ww-wo-dialog>
          }
          @case ('conversion') {
            <ww-wo-dialog [heading]="fmtText(d.conversionTitle, { part: p.partNumber })" [intro]="d.conversionIntro" (dismissed)="dismiss(f.conversion)">
              <form class="ww-form" [attr.data-ww-form]="f.conversion" (submit)="$event.preventDefault(); addConversion()" novalidate>
                @let fe = errs();
                <div class="ww-field" [class.is-invalid]="!!fe['unitId']"><label for="prt-cv-unit">{{ d.conversionUnit }} <span class="ww-req">{{ c.req }}</span></label>
                  <select class="ww-select" id="prt-cv-unit" name="unitId" (change)="cvUnit.set($any($event.target).value)"
                    [attr.aria-invalid]="fe['unitId'] ? 'true' : null" [attr.aria-describedby]="fe['unitId'] ? 'prt-cv-unit-e' : null">
                    <option value="" [selected]="!cvUnit()">{{ d.chooseUnit }}</option>
                    @for (u of otherUnits(); track u.id) { <option [value]="u.id" [selected]="cvUnit() === u.id">{{ u.code }} - {{ u.name }}</option> }
                  </select>
                  @if (fe['unitId']) { <span class="ww-error" id="prt-cv-unit-e">{{ fe['unitId'] }}</span> }</div>
                <div class="ww-field" [class.is-invalid]="!!fe['factorToBase']"><label for="prt-cv-factor">{{ d.factorLabel }} <span class="ww-req">{{ c.req }}</span></label>
                  <input class="ww-input ww-num" id="prt-cv-factor" name="factorToBase" inputmode="decimal" [value]="cvFactor()" (input)="cvFactor.set($any($event.target).value)"
                    [attr.aria-invalid]="fe['factorToBase'] ? 'true' : null" [attr.aria-describedby]="fe['factorToBase'] ? 'prt-cv-factor-h prt-cv-factor-e' : 'prt-cv-factor-h'">
                  <span class="ww-hint" id="prt-cv-factor-h">{{ d.factorHint }}</span>
                  @if (fe['factorToBase']) { <span class="ww-error" id="prt-cv-factor-e">{{ fe['factorToBase'] }}</span> }</div>
                <div class="ww-field" [class.is-invalid]="!!fe['forPurchase']">
                  <label class="ww-check" for="prt-cv-buy"><input type="checkbox" id="prt-cv-buy" name="forPurchase" [checked]="cvBuy()" (change)="cvBuy.set($any($event.target).checked)"> {{ d.forPurchase }}</label>
                  <label class="ww-check" for="prt-cv-issue"><input type="checkbox" id="prt-cv-issue" name="forIssue" [checked]="cvIssue()" (change)="cvIssue.set($any($event.target).checked)"> {{ d.forIssue }}</label>
                  @if (fe['forPurchase']) { <span class="ww-error" role="alert">{{ fe['forPurchase'] }}</span> }</div>
                @if (dialogError(); as m) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ d.conversionFailed }}</h2><p>{{ m }}</p></div></div> }
                <div class="ww-formfoot">
                  <button type="button" class="ww-btn" (click)="dismiss(f.conversion)">{{ c.cancel }}</button>
                  <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ d.addConversion }}</button>
                </div>
              </form>
            </ww-wo-dialog>
          }
          @case ('supplier') {
            <ww-wo-dialog [heading]="fmtText(d.supplierTitle, { part: p.partNumber })" (dismissed)="dismiss(f.supplier)">
              <form class="ww-form" [attr.data-ww-form]="f.supplier" (submit)="$event.preventDefault(); addSupplier()" novalidate>
                @let fe = errs();
                <div class="ww-field" [class.is-invalid]="!!fe['supplierName']"><label for="prt-sp-name">{{ d.supplierName }} <span class="ww-req">{{ c.req }}</span></label>
                  <input class="ww-input" id="prt-sp-name" name="supplierName" maxlength="140" [value]="spName()" (input)="spName.set($any($event.target).value)"
                    [attr.aria-invalid]="fe['supplierName'] ? 'true' : null" [attr.aria-describedby]="fe['supplierName'] ? 'prt-sp-name-e' : null">
                  @if (fe['supplierName']) { <span class="ww-error" id="prt-sp-name-e">{{ fe['supplierName'] }}</span> }</div>
                <div class="ww-field" [class.is-invalid]="!!fe['supplierPartNumber']"><label for="prt-sp-number">{{ d.supplierNumber }} <span class="ww-req">{{ c.req }}</span></label>
                  <input class="ww-input ww-mono" id="prt-sp-number" name="supplierPartNumber" maxlength="80" [value]="spNumber()" (input)="spNumber.set($any($event.target).value)"
                    [attr.aria-invalid]="fe['supplierPartNumber'] ? 'true' : null" [attr.aria-describedby]="fe['supplierPartNumber'] ? 'prt-sp-number-e' : null">
                  @if (fe['supplierPartNumber']) { <span class="ww-error" id="prt-sp-number-e">{{ fe['supplierPartNumber'] }}</span> }</div>
                <div class="ww-field"><label for="prt-sp-note">{{ d.note }} <span class="ww-req">{{ c.opt }}</span></label>
                  <input class="ww-input" id="prt-sp-note" name="note" maxlength="300" [value]="spNote()" (input)="spNote.set($any($event.target).value)"></div>
                @if (dialogError(); as m) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ d.supplierFailed }}</h2><p>{{ m }}</p></div></div> }
                <div class="ww-formfoot">
                  <button type="button" class="ww-btn" (click)="dismiss(f.supplier)">{{ c.cancel }}</button>
                  <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ d.addSupplier }}</button>
                </div>
              </form>
            </ww-wo-dialog>
          }
          @case ('levels') {
            @if (a.kind === 'levels') {
              <ww-wo-dialog [heading]="fmtText(d.setLevelsFor, { room: a.room.code })" (dismissed)="dismiss(f.storeroomSetting)">
                <form class="ww-form" [attr.data-ww-form]="f.storeroomSetting" (submit)="$event.preventDefault(); saveLevels(a.room)" novalidate>
                  @let fe = errs();
                  <div class="prt-row">
                    @for (k of levelKeys; track k.key) {
                      <div class="ww-field" [class.is-invalid]="!!fe[k.key]"><label [for]="'prt-lv-' + k.key">{{ k.label }} <span class="ww-req">{{ c.opt }}</span></label>
                        <input class="ww-input ww-num" [id]="'prt-lv-' + k.key" [name]="k.key" inputmode="decimal" [value]="lv()[k.key]" (input)="setLevel(k.key, $any($event.target).value)"
                          [attr.aria-invalid]="fe[k.key] ? 'true' : null" [attr.aria-describedby]="fe[k.key] ? 'prt-lv-' + k.key + '-e' : null">
                        @if (fe[k.key]) { <span class="ww-error" [id]="'prt-lv-' + k.key + '-e'">{{ fe[k.key] }}</span> }</div>
                    }
                  </div>
                  <div class="ww-field"><label for="prt-lv-bin">{{ d.defaultBin }} <span class="ww-req">{{ c.opt }}</span></label>
                    <select class="ww-select" id="prt-lv-bin" name="defaultBinId" (change)="setLevel('defaultBinId', $any($event.target).value)">
                      <option value="" [selected]="!lv()['defaultBinId']">{{ d.noDefaultBin }}</option>
                      @for (b of roomBins(); track b.id) { <option [value]="b.id" [selected]="lv()['defaultBinId'] === b.id">{{ b.code }}</option> }
                    </select></div>
                  <label class="ww-check" for="prt-lv-reorder"><input type="checkbox" id="prt-lv-reorder" name="reorderEnabled" [checked]="lvReorder()" (change)="lvReorder.set($any($event.target).checked)"> {{ d.reorderEnabled }}</label>
                  @if (dialogError(); as m) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ d.levelsFailed }}</h2><p>{{ m }}</p></div></div> }
                  <div class="ww-formfoot">
                    <button type="button" class="ww-btn" (click)="dismiss(f.storeroomSetting)">{{ c.cancel }}</button>
                    <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ c.save }}</button>
                  </div>
                </form>
              </ww-wo-dialog>
            }
          }
        }
      }
      <ng-template #reasonField>
        <div class="ww-field" [class.is-invalid]="!!errs()['reason']"><label for="prt-reason">{{ c.reason }} <span class="ww-req">{{ c.req }}</span></label>
          <textarea class="ww-textarea" id="prt-reason" name="reason" rows="3" maxlength="520" [value]="reason()" (input)="reason.set($any($event.target).value)"
            [attr.aria-invalid]="errs()['reason'] ? 'true' : null" [attr.aria-describedby]="errs()['reason'] ? 'prt-reason-h prt-reason-e' : 'prt-reason-h'"></textarea>
          <span class="ww-hint" id="prt-reason-h">{{ c.reasonHint }}</span>
          @if (errs()['reason']) { <span class="ww-error" id="prt-reason-e">{{ errs()['reason'] }}</span> }</div>
      </ng-template>
    } @else { <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ c.loading }}</div></div> }
  `,
})
export class PrtDetail implements OnInit {
  readonly d = prt.detail;
  readonly l = prt.list;
  readonly c = prt.common;
  readonly x = prt2.context;
  readonly f = INVENTORY_FORMS;
  readonly bands = ['A', 'B', 'C'];
  readonly levelKeys = [
    { key: 'minQuantity', label: prt.detail.min }, { key: 'maxQuantity', label: prt.detail.max }, { key: 'safetyStock', label: prt.detail.safety },
    { key: 'leadTimeDays', label: prt.detail.lead },
  ];
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly session = inject(Session);
  private readonly toast = inject(Toast);
  private readonly dirty = inject(DirtyTracker);
  private readonly title = inject(Title);
  private readonly id = inject(ActivatedRoute).snapshot.paramMap.get('id') ?? '';
  /** The part catalogue writes are organization-wide (OnAllSites): inventory.edit at every site. */
  readonly canEdit = this.session.canOnAllSites('inventory.edit');
  readonly editWhy = this.session.can('inventory.edit') ? prt.detail.editAllSitesWhy : prt.detail.editWhy;
  /** Stocking levels per storeroom are site-scoped (PUT /parts/{id}/storerooms/{roomId} has no OnAllSites): inventory.edit at the site is enough. */
  readonly canSetLevels = this.session.can('inventory.edit');
  readonly canMove = this.session.can('inventory.receive') || this.session.can('inventory.adjust');
  /** Run 9 R2 (PEN-18): a pack transaction posts through its base kind's route (issue, receive or adjust verbs); reversal is inventory.adjust. */
  readonly canPack = this.canMove || this.session.can('inventory.issue');
  readonly canAdjust = this.session.can('inventory.adjust');
  readonly pks = pk.stk;
  readonly reversing = signal<LedgerRow | null>(null);
  readonly canSeeCosts = this.session.can('work_orders.view_costs');
  private readonly attempt = new OpAttempt();

  readonly part = signal<PartView | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly actionError = signal<string | null>(null);
  readonly rowError = signal<string | null>(null);
  readonly tab = signal<Tab>('overview');
  readonly stock = signal<BinStockRow[] | null>(null);
  readonly stockError = signal<ApiError | null>(null);
  readonly ledger = signal<LedgerRow[] | null>(null);
  readonly ledgerError = signal<ApiError | null>(null);
  readonly usedOn = signal<UsedOnRow[] | null>(null);
  readonly usedOnError = signal<ApiError | null>(null);
  /** Run 5 R2b: the catalogue context (alternates, suitability, attachments, the current SDS of the hazard banner). */
  readonly ctx = signal<PartContextView | null>(null);
  readonly rooms = signal<LocationView[]>([]);
  readonly roomBins = signal<LocationView[]>([]);
  readonly units = signal<UnitView[]>([]);
  readonly asking = signal<Ask | null>(null);
  readonly busy = signal(false);
  readonly dialogError = signal<string | null>(null);
  readonly errs = signal<Field>({});
  readonly reason = signal('');
  readonly band = signal('');
  readonly cvUnit = signal('');
  readonly cvFactor = signal('');
  readonly cvBuy = signal(true);
  readonly cvIssue = signal(true);
  readonly spName = signal('');
  readonly spNumber = signal('');
  readonly spNote = signal('');
  readonly lv = signal<Record<string, string>>({});
  readonly lvReorder = signal(true);

  readonly liveConversions = computed(() => (this.part()?.conversions ?? []).filter((c) => !c.retired));
  readonly otherUnits = computed(() => this.units().filter((u) => u.active && u.id !== this.part()?.baseUnitId));

  ngOnInit(): void {
    this.title.setTitle(this.d.pageTitle);
    void this.load();
    void this.loadContext();
    void this.api.get<unknown>('/inventory/locations', { kind: 'storeroom' }).then((b) => this.rooms.set(itemsOf<LocationView>(b)), () => undefined);
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    try {
      this.part.set(await this.api.get<PartView>(`/parts/${this.id}`));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.loadError.set(x);
    }
  }

  async loadContext(): Promise<void> {
    try {
      this.ctx.set(await this.api.get<PartContextView>(`/parts/${this.id}/context`));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.ctx.set(this.ctx() ?? { alternates: [], suitability: [], attachments: [], hazardous: false, currentSdsId: null });
    }
  }

  contextChanged(v: PartContextView | null): void {
    if (v) this.ctx.set(v);
    else void this.loadContext();
  }

  async loadStock(): Promise<void> {
    this.stockError.set(null);
    try {
      this.stock.set(itemsOf<BinStockRow>(await this.api.get<unknown>(`/parts/${this.id}/stock`)));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.stockError.set(x);
    }
  }

  async loadLedger(): Promise<void> {
    this.ledgerError.set(null);
    try {
      this.ledger.set(itemsOf<LedgerRow>(await this.api.get<unknown>('/inventory/transactions', { partId: this.id, take: 25 })));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.ledgerError.set(x);
    }
  }

  async loadUsedOn(): Promise<void> {
    this.usedOnError.set(null);
    try {
      this.usedOn.set(itemsOf<UsedOnRow>(await this.api.get<unknown>(`/parts/${this.id}/used-on`)));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.usedOnError.set(x);
    }
  }

  go(t: Tab): void {
    this.tab.set(t);
    if (t === 'stock') void this.loadStock();
    if (t === 'ledger') void this.loadLedger();
    if (t === 'usedOn') void this.loadUsedOn();
  }

  settingOf(roomId: string): StoreroomSettingView | null {
    return this.part()?.storerooms.find((s) => s.storeroomId === roomId) ?? null;
  }

  open(a: Ask): void {
    this.reason.set('');
    this.errs.set({});
    this.dialogError.set(null);
    this.actionError.set(null);
    this.rowError.set(null);
    if (a.kind === 'criticality') this.band.set(this.part()?.criticalityOverride ?? '');
    if (a.kind === 'conversion') {
      this.cvUnit.set('');
      this.cvFactor.set('');
      this.cvBuy.set(true);
      this.cvIssue.set(true);
      if (!this.units().length) void this.api.get<unknown>('/inventory/units').then((b) => this.units.set(itemsOf<UnitView>(b)), () => undefined);
    }
    if (a.kind === 'supplier') {
      this.spName.set('');
      this.spNumber.set('');
      this.spNote.set('');
    }
    if (a.kind === 'levels') {
      const s = a.setting;
      const str = (n: number | null | undefined) => (n === null || n === undefined ? '' : String(n));
      this.lv.set({ minQuantity: str(s?.minQuantity), maxQuantity: str(s?.maxQuantity), safetyStock: str(s?.safetyStock), leadTimeDays: str(s?.leadTimeDays), defaultBinId: s?.defaultBinId ?? '' });
      this.lvReorder.set(s?.reorderEnabled ?? true);
      this.roomBins.set([]);
      void this.api.get<unknown>('/inventory/locations', { kind: 'bin', parentId: a.room.id }).then((b) => this.roomBins.set(itemsOf<LocationView>(b)), () => undefined);
    }
    this.asking.set(a);
  }

  dismiss(key: string): void {
    this.dirty.clear(key);
    this.asking.set(null);
  }

  setLevel(key: string, value: string): void {
    this.lv.set({ ...this.lv(), [key]: value });
  }

  moved(): void {
    this.asking.set(null);
    this.reversing.set(null);
    void this.load();
    void this.loadStock();
    this.ledger.set(null);
    if (this.tab() === 'ledger') void this.loadLedger();
  }

  /** One dialog write: X-Client-Operation-Id, field errors at their fields, the server message otherwise. */
  private async write(key: string, call: (op: string) => Promise<PartView | unknown>, body: unknown, failed: string, done: string): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.dialogError.set(null);
    try {
      const res = await call(this.attempt.op({ key, body }));
      this.attempt.done();
      if (res && typeof res === 'object' && 'partNumber' in (res as object)) this.part.set(res as PartView);
      else await this.load();
      this.dirty.clear(key);
      this.asking.set(null);
      this.toast.show(done);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      const fe = fieldErrors(x);
      if (Object.keys(fe).length) this.errs.set(fe);
      else this.dialogError.set(x.status === 412 ? prt.form.conflict : messageOf(x, failed));
    } finally {
      this.busy.set(false);
    }
  }

  private reasonOk(): string | null {
    const r = this.reason().trim();
    if (r.length < 3 || r.length > 500) {
      this.errs.set({ reason: this.c.reasonRequired });
      return null;
    }
    return r;
  }

  async transition(t: 'retire' | 'reactivate'): Promise<void> {
    const p = this.part();
    const reason = this.reasonOk();
    if (!p || reason === null) return;
    const body = { transition: t, reason };
    await this.write(this.f.transition, (op) => this.op.post(`/parts/${p.id}/transition`, body, op), body, this.d.transitionFailed,
      fmt(this.d.transitioned, { part: p.partNumber, state: prt.states[t === 'retire' ? 'retired' : 'active'] }));
  }

  async overrideCriticality(): Promise<void> {
    const p = this.part();
    const reason = this.reasonOk();
    if (!p || reason === null) return;
    const body = { override: this.band() || null, reason };
    await this.write(this.f.criticality, (op) => this.op.post(`/parts/${p.id}/criticality`, body, op), body, this.d.criticalityFailed,
      fmt(this.d.criticalityDone, { part: p.partNumber }));
  }

  async addConversion(): Promise<void> {
    const p = this.part();
    if (!p) return;
    const e: Field = {};
    if (!this.cvUnit()) e['unitId'] = this.d.chooseUnit;
    const factor = decimal(this.cvFactor());
    if (factor === null || factor === 'bad' || factor <= 0) e['factorToBase'] = this.d.factorBad;
    if (!this.cvBuy() && !this.cvIssue()) e['forPurchase'] = this.d.useRequired;
    this.errs.set(e);
    if (Object.keys(e).length) return;
    const body = { unitId: this.cvUnit(), factorToBase: factor as number, forPurchase: this.cvBuy(), forIssue: this.cvIssue() };
    const code = this.units().find((u) => u.id === body.unitId)?.code ?? '';
    await this.write(this.f.conversion, (op) => this.op.post(`/parts/${p.id}/conversions`, body, op), body, this.d.conversionFailed, fmt(this.d.conversionDone, { unit: code }));
  }

  async addSupplier(): Promise<void> {
    const p = this.part();
    if (!p) return;
    const e: Field = {};
    if (!this.spName().trim()) e['supplierName'] = this.d.supplierNameRequired;
    if (!this.spNumber().trim()) e['supplierPartNumber'] = this.d.supplierNumberRequired;
    this.errs.set(e);
    if (Object.keys(e).length) return;
    const body = { supplierName: this.spName().trim(), vendorId: null, supplierPartNumber: this.spNumber().trim(), note: this.spNote().trim() || null };
    await this.write(this.f.supplier, (op) => this.op.post(`/parts/${p.id}/supplier-numbers`, body, op), body, this.d.supplierFailed,
      fmt(this.d.supplierDone, { number: body.supplierPartNumber }));
  }

  async saveLevels(room: LocationView): Promise<void> {
    const p = this.part();
    if (!p) return;
    const v = this.lv();
    const e: Field = {};
    const out: Record<string, number | null> = {};
    for (const k of ['minQuantity', 'maxQuantity', 'safetyStock']) {
      const n = decimal(v[k] ?? '');
      if (n === 'bad' || (typeof n === 'number' && n < 0)) e[k] = this.d.negative;
      else out[k] = n;
    }
    const lead = (v['leadTimeDays'] ?? '').trim();
    if (lead && (!/^\d+$/.test(lead) || Number(lead) > 730)) e['leadTimeDays'] = this.d.leadBad;
    this.errs.set(e);
    if (Object.keys(e).length) return;
    const body = { ...out, leadTimeDays: lead ? Number(lead) : null, reorderEnabled: this.lvReorder(), defaultBinId: v['defaultBinId'] || null };
    await this.write(this.f.storeroomSetting, (op) => this.op.put(`/parts/${p.id}/storerooms/${room.id}`, body, op), body, this.d.levelsFailed,
      fmt(this.d.levelsDone, { room: room.code }));
  }

  async retireConversion(cid: string, unit: string): Promise<void> {
    await this.retireRow(`/parts/${this.id}/conversions/${cid}/retire`, unit);
  }

  async retireSupplier(sid: string, number: string): Promise<void> {
    await this.retireRow(`/parts/${this.id}/supplier-numbers/${sid}/retire`, number);
  }

  private async retireRow(url: string, what: string): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.rowError.set(null);
    try {
      const res = await this.op.post<unknown>(url, {}, this.attempt.op({ url }));
      this.attempt.done();
      if (res && typeof res === 'object' && 'partNumber' in (res as object)) this.part.set(res as PartView);
      else await this.load();
      this.toast.show(fmt(this.d.retiredRow, { what }));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      this.rowError.set(fmt(this.d.rowFailed, { detail: messageOf(x, '') }));
    } finally {
      this.busy.set(false);
    }
  }

  critText(p: PartView): string {
    if (p.criticalityOverride) return `${p.criticalityOverride}, ${fmt(this.d.overridden, { reason: p.criticalityOverrideReason ?? '', derived: p.criticalityDerived ?? this.d.none })}`;
    return p.criticalityDerived ? `${p.criticalityDerived}, ${this.d.derived}` : this.d.none;
  }

  tone = (b: string) => (b === 'A' ? 'danger' : b === 'B' ? 'warning' : 'neutral');
  q = (n: number | null | undefined) => qty(n);
  sq = (n: number) => signedQty(n);
  money = (n: number | null | undefined) => usd(n);
  kindWord = (k: string) => prt.kinds[k] ?? k;
  sourceWord = (s: string) => prt.sources[s] ?? s;
  fmtText = (t: string, v: Record<string, string | number | null | undefined>) => fmt(t, v);
  when = (iso: string) => {
    const zone = this.session.me()?.organization.defaultTimeZone ?? 'UTC';
    const t = new Date(iso);
    return Number.isNaN(t.getTime()) ? iso : `${t.toLocaleString('en-US', { dateStyle: 'medium', timeStyle: 'short', timeZone: zone })} (${zone})`;
  };
}
