import { ChangeDetectionStrategy, ChangeDetectorRef, Component, DestroyRef, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { tec } from '../../core/strings/technician';
import { w5 } from '../../core/strings/work-orders-r5a';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { localInZone } from '../assets/models';
import { PartPick, PrtHazard } from '../parts/part-pick';
import { AlternateRow, PickedPart } from '../parts/parts-r2-models';
import { CreateAttempt, isRetryableFailure } from './client-id';
import { WoDialog } from './dialog';
import { WOM_OTHER_COST_FORM, WOM_PART_LINE_FORM, WO_PART_ISSUE_FORM, WO_PART_RETURN_FORM, WO_PART_SUBSTITUTE_FORM } from './form-keys';
import { ConfigListView, WorkOrderAssetLine, WorkOrderView, problemCode, problemDetail, siteInstant, siteTime } from './models';
import {
  AssetLineR5a, ListOption, NOT_TRACKED, OtherCost, PARTS_NOTICE, PartLine, costText, decimalOf, itemsOf, lineActions, optionsOf, overridePossible,
} from './models-r5a';
import { OpApi } from './op-api';
import { MatDialog } from '@angular/material/dialog';
import { withWarningReason } from '../parts/part-check-warning';

const SEALED = ['closed', 'cancelled', 'declined'];
/** Statuses in which the technician lists parts on scr-wom-execute. */
const LISTABLE = ['in_progress', 'on_hold'];
const SUGGEST_DELAY_MS = 250;
const SUGGEST_MIN = 2;

type Errors = Record<string, string>;
interface BinOption { binId: string; storeroomCode: string; binCode: string; siteId: string; available: number }
interface UnitOption { id: string; code: string }
interface BomSuggestion { partId: string; partNumber: string; description: string; quantity: number; assetId: string; assetName: string }

const q4 = new Intl.NumberFormat('en-US', { minimumFractionDigits: 4, maximumFractionDigits: 4 });
const qty = (n: number | null | undefined) => (n === null || n === undefined ? '-' : q4.format(n));

/** One client operation id per action and line: the same id for a retry after a lost answer, a new one for any other call. */
class KeyedAttempt {
  private key = '';
  private readonly a = new CreateAttempt();
  op(key: string): string {
    if (key !== this.key) {
      this.a.reset();
      this.key = key;
    }
    return this.a.current();
  }
  done(x?: { status: number } | null): void {
    if (x && isRetryableFailure(x)) return;
    this.a.reset();
    this.key = '';
  }
}

/**
 * The Parts section (WOM-21, WOM-22, INV-15, INV-02, INV-04; WorkOrders spec 7.5, 9.1, D15; Run 5 r2_design.md sections 3 and 9). The notice
 * is the server's (the Run 3 text "Parts are listed here for the record. Stock is not tracked yet." for an order without catalogue lines).
 * A catalogue line shows its part number, the availability pill (the server's stock.text) and only the actions the server allows
 * (allowedActions): Reserve, Unreserve, Issue, Return, Substitute, Not used; a text line keeps Mark used. Issue (wo-part-issue) shows the
 * hazard banner with the safety data sheet before anything is posted, the server's 409 message verbatim with the bin quantity, and the
 * Override reason only after a 409 insufficient_stock for a holder of inventory.override where negative stock is allowed. Return
 * (wo-part-return): Return to stock or Scrap. Substitute (wo-part-substitute): the part's alternates, "Needs approval" on an unapproved one.
 * Add part picks from the catalogue (or a typed P- code) or keeps a one-off description; "Parts for this asset" lists the asset bills of
 * materials. Every stock call carries X-Client-Operation-Id. On scr-wom-detail the list plus Other costs.
 */
@Component({
  selector: 'ww-wo-parts',
  imports: [RouterLink, WoDialog, PartPick, PrtHazard],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    :host{display:block;min-width:0}
    p,li{overflow-wrap:anywhere}
    .ww-chip{white-space:normal;max-width:100%;overflow-wrap:anywhere}
    .ww-r5-list{list-style:none;margin:var(--ww-s3) 0 0;padding:0}
    .ww-r5-item{border-top:1px solid var(--ww-border);padding:var(--ww-s2) 0;min-width:0}
    .ww-r5-item p{margin:0 0 var(--ww-s1)}
    .ww-r5-facts{display:flex;flex-wrap:wrap;gap:var(--ww-s1) var(--ww-s3)}
    .ww-r5-k{color:var(--ww-mid)}
    .ww-actions{flex-wrap:wrap}
    .ww-r5-form{min-width:0;max-width:100%}
    .ww-r5-form .ww-input,.ww-r5-form .ww-select,.ww-r5-form .ww-textarea{width:100%;max-width:100%;box-sizing:border-box}
    .ww-r5-radios{border:0;padding:0;margin:0 0 var(--ww-s3)}.ww-r5-radios legend{font-weight:600;margin-bottom:var(--ww-s1)}
    @media (max-width:480px){.ww-r5-item .ww-btn,.ww-dialog-actions .ww-btn{flex:1 1 100%;min-height:48px}}
  `],
  template: `
    <section class="ww-card" aria-labelledby="pt-h">
      <h2 id="pt-h">{{ s.title }}</h2>
      <p class="ww-hint">{{ notice() }}</p>
      @if (failed()) {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><p>{{ s.loadFailed }}</p><div class="ww-actions"><button type="button" class="ww-btn" (click)="load()">{{ c.tryAgain }}</button></div></div></div>
      } @else if (lines(); as list) {
        @if (canAdd() || canRequest()) {
          <div class="ww-actions">@if (canAdd()) { <button type="button" class="ww-btn" (click)="openPart()">{{ s.add }}</button> }
            @if (canRequest()) { <a class="ww-btn" routerLink="/purchasing/requisitions/new" [queryParams]="{ kind: 'direct', workOrderId: view().id }">{{ r.requestPurchase }}</a> }</div>
        }
        @if (note(); as n) { <p [class]="n.error ? 'ww-error' : 'ww-hint'" [attr.role]="n.error ? 'alert' : 'status'">{{ n.text }}</p> }
        @if (list.length) {
          <ul class="ww-r5-list" [attr.aria-label]="s.title">
            @for (l of list; track l.id) {
              <li class="ww-r5-item">
                <p>@if (l.partNumber) { <strong class="ww-mono">{{ l.partNumber }}</strong> } <strong>{{ l.description }}</strong>@if (l.itemRef && !l.partNumber) { <span class="ww-hint"> {{ l.itemRef }}</span> }
                  @if (l.hazardous) { <span class="ww-chip ww-chip--warning">{{ r.hazard }}</span> }
                  @if (l.reviewFlag) { <span class="ww-chip ww-chip--warning">{{ s.review }}</span> }</p>
                <p class="ww-r5-facts">
                  <span><span class="ww-r5-k">{{ s.quantity }}:</span> {{ l.quantity }} {{ l.unit ?? '' }}</span>
                  <span><span class="ww-r5-k">{{ s.availability }}:</span> <span [class]="'ww-chip ww-chip--' + pillTone(l)">{{ pill(l) }}</span></span>
                  @if (l.partId) {
                    <span><span class="ww-r5-k">{{ r.reserved }}:</span> {{ q(l.reservedQuantity) }}</span>
                    @if (l.backorderQuantity) { <span><span class="ww-r5-k">{{ r.backorder }}:</span> {{ q(l.backorderQuantity) }}</span> }
                    <span><span class="ww-r5-k">{{ r.issued }}:</span> {{ q(l.issuedQuantity) }}</span>
                    @if (l.returnedQuantity) { <span><span class="ww-r5-k">{{ r.returned }}:</span> {{ q(l.returnedQuantity) }}</span> }
                  }
                  <span><span class="ww-r5-k">{{ s.unitCost }}:</span> {{ l.costText || cost(l.unitCostUsd) }}</span>
                  @if (l.lineCostUsd !== null && l.lineCostUsd !== undefined) { <span><span class="ww-r5-k">{{ r.lineCost }}:</span> {{ cost(l.lineCostUsd) }}</span> }
                  <span><span class="ww-r5-k">{{ s.state }}:</span> {{ stateWord(l) }}</span>
                  @if (assetOf(l); as an) { <span>{{ an }}</span> }
                </p>
                @if (l.warning) { <p><span class="ww-chip ww-chip--warning">{{ l.warning }}</span></p> }
                @let acts = actionsOf(l);
                @if (acts.length || showMarkUsed(l)) {
                  <div class="ww-actions">
                    @for (a of acts; track a) {
                      <button type="button" class="ww-btn" [disabled]="busy()" [attr.aria-label]="actionName(a, l)" (click)="act(a, l)">{{ r.actions[a] }}</button>
                    }
                    @if (showMarkUsed(l)) { <button type="button" class="ww-btn" [disabled]="busy()" [attr.aria-label]="usedName(l)" (click)="markUsed(l)">{{ s.markUsed }}</button> }
                  </div>
                }
              </li>
            }
          </ul>
        } @else { <p class="ww-muted">{{ s.none }}</p> }
        @if (canAdd() && bom().length) {
          <h3>{{ r.suggestions }}</h3>
          <ul class="ww-r5-list" [attr.aria-label]="r.suggestions">
            @for (b of bom(); track b.partId + b.assetId) {
              <li class="ww-r5-item"><p>{{ suggestionText(b) }}</p>
                <div class="ww-actions"><button type="button" class="ww-btn" [disabled]="busy()" [attr.aria-label]="addSuggestionName(b)" (click)="addSuggestion(b)">{{ r.addSuggestion }}</button></div></li>
            }
          </ul>
        }
      } @else {
        <div role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ c.loading }}</div></div>
      }

      @if (mode() === 'detail') {
        <h3>{{ o.title }}</h3>
        @if (canAddOther()) { <div class="ww-actions"><button type="button" class="ww-btn" (click)="openOther()">{{ o.add }}</button></div> }
        @if (others(); as ol) {
          @if (ol.length) {
            <ul class="ww-r5-list" [attr.aria-label]="o.title">
              @for (x of ol; track x.id) {
                <li class="ww-r5-item"><p><strong>{{ x.description }}</strong> @if (x.categoryLabel) { <span class="ww-hint">{{ x.categoryLabel }}</span> }</p>
                  <p class="ww-r5-facts"><span>{{ usd(x.amountUsd) }}</span><span>{{ when(x.occurredAt) }}</span>@if (x.enteredByName) { <span>{{ x.enteredByName }}</span> }</p></li>
              }
            </ul>
          } @else { <p class="ww-muted">{{ o.none }}</p> }
        }
      }

      @if (partOpen()) {
        <ww-wo-dialog [heading]="s.dialogTitle" [intro]="notice()" (dismissed)="closePart()">
          <form class="ww-form ww-r5-form" [attr.data-ww-form]="partKey" (submit)="$event.preventDefault(); savePart()" novalidate>
            @if (partFailure(); as f) { <p class="ww-error" role="alert">{{ f }}</p> }
            <ww-part-pick inputId="pl-part" [reqText]="c.req" [optText]="c.opt" (chosen)="pickPart($event)" />
            @if (!part().partId) { <p class="ww-hint">{{ r.orTyped }}</p> }
            <div class="ww-field" [class.is-invalid]="!!partErrors()['description']"><label for="pl-d">{{ s.description }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input" id="pl-d" name="pl-d" type="text" maxlength="500" autocomplete="off" list="pl-d-list" [value]="part().description"
                (input)="setPart('description', $any($event.target).value)" aria-describedby="pl-d-h pl-d-e" [attr.aria-invalid]="!!partErrors()['description']" />
              <datalist id="pl-d-list">@for (sg of suggestions(); track sg) { <option [value]="sg"></option> }</datalist>
              <span class="ww-hint" id="pl-d-h">{{ s.descHint }}</span>
              @if (partErrors()['description']) { <span class="ww-error" id="pl-d-e">{{ partErrors()['description'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="!!partErrors()['quantity']"><label for="pl-q">{{ s.quantity }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input" id="pl-q" name="pl-q" type="text" inputmode="decimal" autocomplete="off" [value]="part().quantity" (input)="setPart('quantity', $any($event.target).value)"
                aria-describedby="pl-q-e" [attr.aria-invalid]="!!partErrors()['quantity']" />
              @if (partErrors()['quantity']) { <span class="ww-error" id="pl-q-e">{{ partErrors()['quantity'] }}</span> }</div>
            @if (!part().partId) {
              <div class="ww-field"><label for="pl-u">{{ s.unit }} <span class="ww-req">{{ c.opt }}</span></label>
                <input class="ww-input" id="pl-u" name="pl-u" type="text" maxlength="40" [value]="part().unit" (input)="setPart('unit', $any($event.target).value)" /></div>
              <div class="ww-field"><label for="pl-r">{{ s.itemRef }} <span class="ww-req">{{ c.opt }}</span></label>
                <input class="ww-input" id="pl-r" name="pl-r" type="text" maxlength="100" autocomplete="off" [value]="part().itemRef" (input)="setPart('itemRef', $any($event.target).value)"
                  aria-describedby="pl-r-h" />
                <span class="ww-hint" id="pl-r-h">{{ s.itemRefHint }}</span></div>
              <div class="ww-field" [class.is-invalid]="!!partErrors()['unitCostUsd']"><label for="pl-c">{{ s.cost }} <span class="ww-req">{{ c.opt }}</span></label>
                <input class="ww-input" id="pl-c" name="pl-c" type="text" inputmode="decimal" autocomplete="off" [value]="part().cost" (input)="setPart('cost', $any($event.target).value)"
                  aria-describedby="pl-c-h pl-c-e" [attr.aria-invalid]="!!partErrors()['unitCostUsd']" />
                <span class="ww-hint" id="pl-c-h">{{ s.costHint }}</span>
                @if (partErrors()['unitCostUsd']) { <span class="ww-error" id="pl-c-e">{{ partErrors()['unitCostUsd'] }}</span> }</div>
            }
            @if (assetLines().length > 1) {
              <div class="ww-field"><label for="pl-a">{{ s.asset }} <span class="ww-req">{{ c.opt }}</span></label>
                <select class="ww-select" id="pl-a" name="pl-a" (change)="setPart('line', $any($event.target).value)">
                  <option value="" [selected]="!part().line">{{ s.wholeOrder }}</option>
                  @for (a of assetLines(); track a.lineId) { <option [value]="a.lineId" [selected]="a.lineId === part().line">{{ assetName(a) }}</option> }
                </select></div>
            }
            <div class="ww-dialog-actions"><button type="button" class="ww-btn" (click)="closePart()">{{ c.cancel }}</button>
              <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.save }}</button></div>
          </form>
        </ww-wo-dialog>
      }

      @if (issuing(); as l) {
        <ww-wo-dialog [heading]="fmtText(r.issueTitle, { name: lineName(l) })" (dismissed)="closeDialog(issueKey)">
          <form class="ww-form ww-r5-form" [attr.data-ww-form]="issueKey" (submit)="$event.preventDefault(); issue(false)" novalidate>
            @if (l.hazardous && l.partId) { <ww-prt-hazard [partId]="l.partId" [sdsId]="l.sdsFileId" /> }
            @if (dlgFailure(); as f) {
              <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ r.issueFailed }}</h2><p>{{ f }}</p>
                @if (binOnHand() !== null) { <p>{{ fmtText(r.binOnHand, { q: q(binOnHand()) }) }}</p> }</div></div>
            }
            @let ie = dlgErrors();
            <div class="ww-field" [class.is-invalid]="!!ie['binId']"><label for="pi-bin">{{ r.bin }} <span class="ww-req">{{ c.req }}</span></label>
              <select class="ww-select" id="pi-bin" name="binId" (change)="setIssue('binId', $any($event.target).value)"
                [attr.aria-invalid]="ie['binId'] ? 'true' : null" [attr.aria-describedby]="ie['binId'] ? 'pi-bin-e' : null">
                <option value="" [selected]="!issueForm().binId">{{ r.chooseBin }}</option>
                @for (b of bins(); track b.binId) { <option [value]="b.binId" [selected]="issueForm().binId === b.binId">{{ binLabel(b) }}</option> }
              </select>
              @if (binsLoaded() && !bins().length) { <span class="ww-hint">{{ r.noBins }}</span> }
              @if (ie['binId']) { <span class="ww-error" id="pi-bin-e">{{ ie['binId'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="!!ie['quantity']"><label for="pi-qty">{{ r.quantity }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input" id="pi-qty" name="quantity" type="text" inputmode="decimal" autocomplete="off" [value]="issueForm().quantity" (input)="setIssue('quantity', $any($event.target).value)"
                [attr.aria-invalid]="ie['quantity'] ? 'true' : null" [attr.aria-describedby]="ie['quantity'] ? 'pi-qty-e' : null" />
              @if (ie['quantity']) { <span class="ww-error" id="pi-qty-e">{{ ie['quantity'] }}</span> }</div>
            @if (units().length > 1) {
              <div class="ww-field"><label for="pi-unit">{{ r.unit }} <span class="ww-req">{{ c.req }}</span></label>
                <select class="ww-select" id="pi-unit" name="unitId" (change)="setIssue('unitId', $any($event.target).value)">
                  @for (u of units(); track u.id) { <option [value]="u.id" [selected]="issueForm().unitId === u.id">{{ u.code }}</option> }
                </select></div>
            }
            @if (canOverrideNow()) {
              <div class="ww-field" [class.is-invalid]="!!ie['overrideReason']"><label for="pi-ov">{{ r.overrideReason }} <span class="ww-req">{{ c.req }}</span></label>
                <textarea class="ww-textarea" id="pi-ov" name="overrideReason" rows="2" maxlength="520" [value]="issueForm().overrideReason" (input)="setIssue('overrideReason', $any($event.target).value)"
                  [attr.aria-invalid]="ie['overrideReason'] ? 'true' : null" [attr.aria-describedby]="ie['overrideReason'] ? 'pi-ov-h pi-ov-e' : 'pi-ov-h'"></textarea>
                <span class="ww-hint" id="pi-ov-h">{{ r.overrideHint }}</span>
                @if (ie['overrideReason']) { <span class="ww-error" id="pi-ov-e">{{ ie['overrideReason'] }}</span> }</div>
            }
            <div class="ww-dialog-actions"><button type="button" class="ww-btn" (click)="closeDialog(issueKey)">{{ c.cancel }}</button>
              @if (canOverrideNow()) { <button type="button" class="ww-btn ww-btn--danger" [disabled]="busy()" (click)="issue(true)">{{ r.overrideSave }}</button> }
              <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ r.issueSave }}</button></div>
          </form>
        </ww-wo-dialog>
      }

      @if (returning(); as l) {
        <ww-wo-dialog [heading]="fmtText(r.returnTitle, { name: lineName(l) })" [intro]="fmtText(r.returnIntro, { issued: q(l.issuedQuantity), returned: q(l.returnedQuantity) })" (dismissed)="closeDialog(returnKey)">
          <form class="ww-form ww-r5-form" [attr.data-ww-form]="returnKey" (submit)="$event.preventDefault(); returnPart()" novalidate>
            @if (dlgFailure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ r.returnFailed }}</h2><p>{{ f }}</p></div></div> }
            @let re = dlgErrors();
            <div class="ww-field" [class.is-invalid]="!!re['quantity']"><label for="pr-qty">{{ r.quantity }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input" id="pr-qty" name="quantity" type="text" inputmode="decimal" autocomplete="off" [value]="returnForm().quantity" (input)="setReturn('quantity', $any($event.target).value)"
                [attr.aria-invalid]="re['quantity'] ? 'true' : null" [attr.aria-describedby]="re['quantity'] ? 'pr-qty-e' : null" />
              @if (re['quantity']) { <span class="ww-error" id="pr-qty-e">{{ re['quantity'] }}</span> }</div>
            <fieldset class="ww-r5-radios"><legend>{{ r.mode }} <span class="ww-req">{{ c.req }}</span></legend>
              <label class="ww-radio" for="pr-restock"><input type="radio" id="pr-restock" name="mode" value="restock" [checked]="returnForm().mode === 'restock'" (change)="setReturn('mode', 'restock')"> {{ r.restock }}</label>
              <label class="ww-radio" for="pr-scrap"><input type="radio" id="pr-scrap" name="mode" value="scrap" [checked]="returnForm().mode === 'scrap'" (change)="setReturn('mode', 'scrap')"> {{ r.scrap }}</label>
            </fieldset>
            <div class="ww-field" [class.is-invalid]="!!re['reasonText']"><label for="pr-reason">{{ r.reason }} <span class="ww-req">{{ returnForm().mode === 'scrap' ? c.req : c.opt }}</span></label>
              <textarea class="ww-textarea" id="pr-reason" name="reasonText" rows="2" maxlength="520" [value]="returnForm().reasonText" (input)="setReturn('reasonText', $any($event.target).value)"
                [attr.aria-invalid]="re['reasonText'] ? 'true' : null" [attr.aria-describedby]="re['reasonText'] ? 'pr-reason-h pr-reason-e' : 'pr-reason-h'"></textarea>
              <span class="ww-hint" id="pr-reason-h">{{ r.reasonHint }}</span>
              @if (re['reasonText']) { <span class="ww-error" id="pr-reason-e">{{ re['reasonText'] }}</span> }</div>
            <div class="ww-dialog-actions"><button type="button" class="ww-btn" (click)="closeDialog(returnKey)">{{ c.cancel }}</button>
              <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ r.returnSave }}</button></div>
          </form>
        </ww-wo-dialog>
      }

      @if (substituting(); as l) {
        <ww-wo-dialog [heading]="fmtText(r.substituteTitle, { name: lineName(l) })" [intro]="r.substituteIntro" (dismissed)="closeDialog(substituteKey)">
          <form class="ww-form ww-r5-form" [attr.data-ww-form]="substituteKey" (submit)="$event.preventDefault(); substitute()" novalidate>
            @if (dlgFailure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ r.substituteFailed }}</h2><p>{{ f }}</p></div></div> }
            @let se = dlgErrors();
            <div class="ww-field" [class.is-invalid]="!!se['partId']"><label for="ps-alt">{{ r.alternate }} <span class="ww-req">{{ c.req }}</span></label>
              <select class="ww-select" id="ps-alt" name="partId" (change)="setSub('partId', $any($event.target).value)"
                [attr.aria-invalid]="se['partId'] ? 'true' : null" [attr.aria-describedby]="se['partId'] ? 'ps-alt-e' : null">
                <option value="" [selected]="!subForm().partId">{{ r.chooseAlternate }}</option>
                @for (a of alternates(); track a.id) { <option [value]="a.partId" [selected]="subForm().partId === a.partId">{{ a.partNumber }}{{ a.approved ? '' : ' - ' + r.needsApproval }}</option> }
              </select>
              @if (alternatesLoaded() && !alternates().length) { <span class="ww-hint">{{ r.noAlternates }}</span> }
              @if (chosenAlternate(); as ca) { <span><span [class]="'ww-chip ww-chip--' + (ca.approved ? 'success' : 'warning')">{{ ca.approved ? r.approved : r.needsApproval }}</span></span> }
              @if (se['partId']) { <span class="ww-error" id="ps-alt-e">{{ se['partId'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="!!se['reason']"><label for="ps-reason">{{ r.reason }} <span class="ww-req">{{ c.req }}</span></label>
              <textarea class="ww-textarea" id="ps-reason" name="reason" rows="2" maxlength="520" [value]="subForm().reason" (input)="setSub('reason', $any($event.target).value)"
                [attr.aria-invalid]="se['reason'] ? 'true' : null" [attr.aria-describedby]="se['reason'] ? 'ps-reason-e' : null"></textarea>
              @if (se['reason']) { <span class="ww-error" id="ps-reason-e">{{ se['reason'] }}</span> }</div>
            <div class="ww-dialog-actions"><button type="button" class="ww-btn" (click)="closeDialog(substituteKey)">{{ c.cancel }}</button>
              <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ r.substituteSave }}</button></div>
          </form>
        </ww-wo-dialog>
      }

      @if (otherOpen()) {
        <ww-wo-dialog [heading]="o.dialogTitle" (dismissed)="closeOther()">
          <form class="ww-form" [attr.data-ww-form]="otherKey" (submit)="$event.preventDefault(); saveOther()" novalidate>
            @if (otherFailure(); as f) { <p class="ww-error" role="alert">{{ f }}</p> }
            <div class="ww-field" [class.is-invalid]="!!otherErrors()['description']"><label for="oc-d">{{ o.description }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input" id="oc-d" name="oc-d" type="text" maxlength="500" [value]="other().description" (input)="setOther('description', $any($event.target).value)"
                aria-describedby="oc-d-e" [attr.aria-invalid]="!!otherErrors()['description']" />
              @if (otherErrors()['description']) { <span class="ww-error" id="oc-d-e">{{ otherErrors()['description'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="!!otherErrors()['categoryId']"><label for="oc-c">{{ o.category }} <span class="ww-req">{{ c.req }}</span></label>
              <select class="ww-select" id="oc-c" name="oc-c" (change)="setOther('categoryId', $any($event.target).value)" aria-describedby="oc-c-e" [attr.aria-invalid]="!!otherErrors()['categoryId']">
                <option value="" [selected]="!other().categoryId">{{ choose }}</option>
                @for (k of categories(); track k.id) { <option [value]="k.id" [selected]="k.id === other().categoryId">{{ k.label }}</option> }
              </select>
              @if (otherErrors()['categoryId']) { <span class="ww-error" id="oc-c-e">{{ otherErrors()['categoryId'] }}</span> }
              @if (categoriesLoaded() && !categories().length) { <span class="ww-hint">{{ o.noCategories }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="!!otherErrors()['amountUsd']"><label for="oc-a">{{ o.amount }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input" id="oc-a" name="oc-a" type="text" inputmode="decimal" autocomplete="off" [value]="other().amount" (input)="setOther('amount', $any($event.target).value)"
                aria-describedby="oc-a-e" [attr.aria-invalid]="!!otherErrors()['amountUsd']" />
              @if (otherErrors()['amountUsd']) { <span class="ww-error" id="oc-a-e">{{ otherErrors()['amountUsd'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="!!otherErrors()['occurredAt']"><label for="oc-t">{{ o.date }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input" id="oc-t" name="oc-t" type="date" [value]="other().date" (input)="setOther('date', $any($event.target).value)" (change)="setOther('date', $any($event.target).value)"
                aria-describedby="oc-t-e" [attr.aria-invalid]="!!otherErrors()['occurredAt']" />
              @if (otherErrors()['occurredAt']) { <span class="ww-error" id="oc-t-e">{{ otherErrors()['occurredAt'] }}</span> }</div>
            <div class="ww-dialog-actions"><button type="button" class="ww-btn" (click)="closeOther()">{{ c.cancel }}</button>
              <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ o.save }}</button></div>
          </form>
        </ww-wo-dialog>
      }
    </section>
  `,
})
export class WoParts {
  readonly view = input.required<WorkOrderView>();
  readonly mode = input<'execute' | 'detail'>('execute');

  readonly s = w5.parts;
  readonly r = w5.parts.r5;
  readonly o = w5.other;
  readonly c = tec.common;
  readonly choose = tec.steps.choose;
  readonly notTracked = NOT_TRACKED;
  readonly partKey = WOM_PART_LINE_FORM;
  readonly otherKey = WOM_OTHER_COST_FORM;
  readonly issueKey = WO_PART_ISSUE_FORM;
  readonly returnKey = WO_PART_RETURN_FORM;
  readonly substituteKey = WO_PART_SUBSTITUTE_FORM;
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly pcDialog = inject(MatDialog); // Run 9 R6 (PEN-46): the part check warning dialog
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  private readonly cdr = inject(ChangeDetectorRef);

  /** The server's notice (the Run 3 text for an order without catalogue lines). */
  readonly notice = signal<string>(PARTS_NOTICE);
  readonly lines = signal<PartLine[] | null>(null);
  readonly others = signal<OtherCost[] | null>(null);
  readonly bom = signal<BomSuggestion[]>([]);
  readonly failed = signal(false);
  readonly busy = signal(false);
  readonly note = signal<{ text: string; error: boolean } | null>(null);

  readonly partOpen = signal(false);
  readonly part = signal({ description: '', quantity: '1', unit: '', itemRef: '', cost: '', line: '', partId: '' });
  readonly partErrors = signal<Errors>({});
  readonly partFailure = signal<string | null>(null);
  readonly suggestions = signal<string[]>([]);
  private readonly partAttempt = new CreateAttempt();
  private readonly usedAttempt = new CreateAttempt();
  private readonly actAttempt = new KeyedAttempt();
  private suggestTimer: ReturnType<typeof setTimeout> | null = null;

  // issue / return / substitute dialogs
  readonly issuing = signal<PartLine | null>(null);
  readonly returning = signal<PartLine | null>(null);
  readonly substituting = signal<PartLine | null>(null);
  readonly dlgErrors = signal<Errors>({});
  readonly dlgFailure = signal<string | null>(null);
  readonly binOnHand = signal<number | null>(null);
  readonly bins = signal<BinOption[]>([]);
  readonly binsLoaded = signal(false);
  readonly units = signal<UnitOption[]>([]);
  readonly issueForm = signal({ binId: '', quantity: '', unitId: '', overrideReason: '' });
  /** Set after a 409 insufficient_stock; the Override reason shows only when overridePossible() also holds. */
  readonly shortCode = signal('');
  private readonly allowNegative = signal(false);
  readonly canOverride = this.session.can('inventory.override');
  readonly canOverrideNow = computed(() => overridePossible(this.shortCode(), this.canOverride, this.allowNegative()));
  readonly returnForm = signal({ quantity: '', mode: 'restock' as 'restock' | 'scrap', reasonText: '' });
  readonly alternates = signal<AlternateRow[]>([]);
  readonly alternatesLoaded = signal(false);
  readonly subForm = signal({ partId: '', reason: '' });
  readonly chosenAlternate = computed(() => this.alternates().find((a) => a.partId === this.subForm().partId) ?? null);

  readonly otherOpen = signal(false);
  readonly other = signal({ description: '', categoryId: '', amount: '', date: '' });
  readonly otherErrors = signal<Errors>({});
  readonly otherFailure = signal<string | null>(null);
  readonly categories = signal<ListOption[]>([]);
  readonly categoriesLoaded = signal(false);
  private readonly otherAttempt = new CreateAttempt();

  readonly zone = computed(() => this.view().siteTimeZone || 'UTC');
  readonly assetLines = computed(() => (this.view().assets as AssetLineR5a[]).filter((a) => !a.removed && !a.removedAt));
  readonly canAdd = computed(() => this.mode() === 'execute' && LISTABLE.includes(this.view().status));
  /** Run 5 R3b (INV-18): "Request purchase" opens a direct requisition prefilled with this order (purchasing.create; not on a sealed order). */
  readonly canRequest = computed(() => !SEALED.includes(this.view().status) && this.session.can('purchasing.create'));
  readonly canAddOther = computed(() => this.mode() === 'detail' && !SEALED.includes(this.view().status) && this.session.can('work_orders.edit'));

  /** The order and its version as one value: a reload of the same version does not read the section again. */
  private readonly loadKey = computed(() => `${this.view().id}|${this.view().rowVersion}`);

  constructor() {
    effect(() => {
      this.loadKey();
      untracked(() => void this.load());
    });
    inject(DestroyRef).onDestroy(() => {
      if (this.suggestTimer) clearTimeout(this.suggestTimer);
    });
  }

  async load(): Promise<void> {
    try {
      const body = await this.api.get<unknown>(`/work-orders/${this.view().id}/part-lines`);
      const n = (body as { notice?: unknown } | null)?.notice;
      if (typeof n === 'string' && n) this.notice.set(n);
      this.lines.set(itemsOf<PartLine>(body));
      this.failed.set(false);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (!this.lines()) this.failed.set(true);
    }
    if (this.canAdd()) void this.loadBom();
    if (this.mode() === 'detail') {
      try {
        this.others.set(itemsOf<OtherCost>(await this.api.get<unknown>(`/work-orders/${this.view().id}/other-costs`)));
      } catch {
        this.others.set(this.others() ?? []);
      }
    }
  }

  /** "Parts for this asset" (INV-06): the asset bills of materials linked to catalogue parts. */
  private async loadBom(): Promise<void> {
    try {
      this.bom.set(itemsOf<BomSuggestion>(await this.api.get<unknown>(`/work-orders/${this.view().id}/part-lines/bom-suggestions`)));
    } catch {
      this.bom.set([]);
    }
  }

  cost = (v: number | null | undefined) => {
    const t = costText(v);
    return v === null || v === undefined ? t : fmt(this.s.usd, { v: t });
  };
  usd = (v: number | null | undefined) => this.cost(v);
  q = (n: number | null | undefined) => qty(n ?? 0);
  when = (iso: string | null | undefined) => siteTime(iso, this.zone()).slice(0, 10);
  assetName = (a: WorkOrderAssetLine) => `${a.tag || a.shortCode} ${a.name}`.trim();
  usedName = (l: PartLine) => fmt(this.s.markUsedName, { name: l.description });
  lineName = (l: PartLine) => (l.partNumber ? `${l.partNumber} ${l.description}` : l.description);
  actionName = (a: string, l: PartLine) => fmt(this.r.actionName, { action: this.r.actions[a] ?? a, name: this.lineName(l) });
  fmtText = (t: string, v: Record<string, string | number | null | undefined>) => fmt(t, v);
  stateWord = (l: PartLine) => this.r.states[l.state] ?? (l.state === 'used' ? this.s.used : this.s.planned);
  suggestionText = (b: BomSuggestion) => fmt(this.r.suggestionLine, { part: b.partNumber, description: b.description, q: b.quantity, asset: b.assetName });
  addSuggestionName = (b: BomSuggestion) => fmt(this.r.addSuggestionName, { part: `${b.partNumber} ${b.description}` });
  binLabel = (b: BinOption) => fmt(this.r.binOption, { room: b.storeroomCode, bin: b.binCode, q: qty(b.available) });

  /** The availability pill: the server's text; a text line keeps "Not tracked", never a number. */
  pill(l: PartLine): string {
    const exp = l.stock?.onOrderExpected;
    if (l.stock?.text) return exp ? fmt(this.r.onOrderExpected, { text: l.stock.text, date: exp.slice(0, 10) }) : l.stock.text;
    const a = (l as { availability?: unknown }).availability;
    if (typeof a === 'string' && a) return a;
    return l.partId ? this.r.notChecked : this.notTracked;
  }

  pillTone = (l: PartLine) => (l.stock?.state === 'short' ? 'warning' : l.stock?.state === 'available' || l.stock?.state === 'reserved' || l.stock?.state === 'issued' ? 'success' : 'neutral');

  /** Only the server's allowedActions (never re-derived here). */
  actionsOf = (l: PartLine) => lineActions(l.allowedActions);

  /** Mark used (Run 3): the server's mark_used; a pre-Run 5 answer without allowedActions keeps the Run 3 rule. Execute screen only. */
  showMarkUsed(l: PartLine): boolean {
    if (!this.canAdd()) return false;
    return l.allowedActions ? l.allowedActions.includes('mark_used') : l.state !== 'used';
  }

  assetOf(l: PartLine): string {
    if (!l.workOrderAssetId || this.assetLines().length < 2) return '';
    const a = this.assetLines().find((x) => x.lineId === l.workOrderAssetId);
    return a ? this.assetName(a) : '';
  }

  private refusal(x: ApiError): string {
    if (isRetryableFailure(x)) return this.c.notSaved;
    if (problemCode(x) === 'use_addendum') return w5.time.closed;
    if (x.status === 403) return this.c.denied;
    return problemDetail(x) || this.c.refused;
  }

  /** The server's message verbatim (problem detail), the code in brackets. */
  private verbatim(x: ApiError): string {
    if (isRetryableFailure(x)) return this.c.notSaved;
    const code = problemCode(x);
    const b = (x.body && typeof x.body === 'object' ? x.body : {}) as Record<string, unknown>;
    const d = problemDetail(x) || (typeof b['detail'] === 'string' ? (b['detail'] as string) : '') || (x.status === 403 ? this.c.denied : this.c.refused);
    return code ? `${d} (${code})` : d;
  }

  // ------------------------------------------------------------------------------------------ Add part

  openPart(): void {
    this.part.set({ description: '', quantity: '1', unit: this.s.unitDefault, itemRef: '', cost: '', line: '', partId: '' });
    this.partErrors.set({});
    this.partFailure.set(null);
    this.suggestions.set([]);
    this.partAttempt.reset();
    this.partOpen.set(true);
    this.cdr.detectChanges();
  }

  closePart(): void {
    this.dirty.clear(this.partKey);
    this.partOpen.set(false);
  }

  setPart(field: 'description' | 'quantity' | 'unit' | 'itemRef' | 'cost' | 'line', value: string): void {
    this.part.set({ ...this.part(), [field]: value });
    this.partAttempt.reset();
    if (field === 'description' && !this.part().partId) this.suggest(value);
  }

  /** A catalogue pick: the description defaults to the part's; unit, part number and cost come from the catalogue (server). */
  pickPart(p: PickedPart | null): void {
    const cur = this.part();
    this.part.set(p ? { ...cur, partId: p.id, description: p.description, itemRef: '', cost: '', unit: '' } : { ...cur, partId: '', unit: this.s.unitDefault });
    this.suggestions.set([]);
    this.partAttempt.reset();
  }

  /** Descriptions already entered (GET .../part-lines/suggest?q=), so the same one-off part is not listed twice. */
  private suggest(q: string): void {
    if (this.suggestTimer) clearTimeout(this.suggestTimer);
    const text = q.trim();
    if (text.length < SUGGEST_MIN) {
      this.suggestions.set([]);
      return;
    }
    this.suggestTimer = setTimeout(async () => {
      try {
        const body = await this.api.get<unknown>(`/work-orders/${this.view().id}/part-lines/suggest?q=${encodeURIComponent(text)}`);
        const list = itemsOf<string | { description?: string }>(body).map((x) => (typeof x === 'string' ? x : x.description ?? '')).filter((x) => !!x);
        this.suggestions.set([...new Set(list)]);
      } catch {
        this.suggestions.set([]);
      }
    }, SUGGEST_DELAY_MS);
  }

  async savePart(): Promise<void> {
    if (this.busy()) return;
    const f = this.part();
    const e: Errors = {};
    if (!f.partId && !f.description.trim()) e['description'] = this.s.descRequired; // a catalogue part takes its description from the catalogue (server default)
    const q = decimalOf(f.quantity);
    if (Number.isNaN(q) || q <= 0) e['quantity'] = this.s.qtyRange;
    const cost = !f.partId && f.cost.trim() ? decimalOf(f.cost) : null;
    if (cost !== null && Number.isNaN(cost)) e['unitCostUsd'] = this.s.costInvalid;
    this.partErrors.set(e);
    if (Object.keys(e).length) return;
    const itemRef = f.partId ? null : f.itemRef.trim() || null;
    const body = f.partId
      ? { workOrderAssetId: f.line || null, itemRef: null, description: f.description.trim() || null, quantity: q, unit: null, unitCostUsd: null, nonCatalogue: false, partId: f.partId }
      : { workOrderAssetId: f.line || null, itemRef, description: f.description.trim(), quantity: q, unit: f.unit.trim() || null, unitCostUsd: cost, nonCatalogue: !itemRef };
    this.busy.set(true);
    this.partFailure.set(null);
    try {
      await this.op.post(`/work-orders/${this.view().id}/part-lines`, body, this.partAttempt.current());
      this.partAttempt.reset();
      this.closePart();
      this.toast.show(fmt(this.s.added, { name: f.description.trim() }));
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (!isRetryableFailure(x)) this.partAttempt.reset();
      const fe = x.fieldErrors();
      const known = ['description', 'quantity', 'unitCostUsd'].filter((k) => fe[k]);
      this.partErrors.set(Object.fromEntries(known.map((k) => [k, fe[k]])));
      if (!known.length) this.partFailure.set(this.verbatim(x));
    } finally {
      this.busy.set(false);
    }
  }

  /** "Parts for this asset": Add posts a catalogue line for the asset's line of the order. */
  async addSuggestion(b: BomSuggestion): Promise<void> {
    if (this.busy()) return;
    const line = this.assetLines().find((a) => a.assetId === b.assetId);
    const body = { workOrderAssetId: line?.lineId ?? null, itemRef: null, description: b.description, quantity: b.quantity, unit: null, unitCostUsd: null, nonCatalogue: false, partId: b.partId };
    this.busy.set(true);
    this.note.set(null);
    try {
      await this.op.post(`/work-orders/${this.view().id}/part-lines`, body, this.actAttempt.op(`bom|${b.partId}|${b.assetId}`));
      this.actAttempt.done();
      this.note.set({ text: fmt(this.r.suggestionAdded, { name: b.partNumber }), error: false });
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.actAttempt.done(x);
      this.note.set({ text: this.verbatim(x), error: true });
    } finally {
      this.busy.set(false);
    }
  }

  async markUsed(l: PartLine): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.note.set(null);
    try {
      await this.op.put(`/work-orders/${this.view().id}/part-lines/${l.id}`, { state: 'used', quantity: l.quantity, rowVersion: l.rowVersion ?? null }, this.usedAttempt.current());
      this.usedAttempt.reset();
      this.note.set({ text: fmt(this.s.updated, { name: l.description }), error: false });
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (!isRetryableFailure(x)) this.usedAttempt.reset();
      this.note.set({ text: this.refusal(x), error: true });
      if (x.status === 412) await this.load();
    } finally {
      this.busy.set(false);
    }
  }

  // ------------------------------------------------------------------------------------------ line actions (server's allowedActions)

  act(a: string, l: PartLine): void {
    if (a === 'issue') void this.openIssue(l);
    else if (a === 'return') this.openReturn(l);
    else if (a === 'substitute') void this.openSubstitute(l);
    else void this.simple(a, l);
  }

  /** Reserve, Unreserve and Not used: one POST each, no dialog. */
  private async simple(a: string, l: PartLine): Promise<void> {
    if (this.busy()) return;
    const route = a === 'not_used' ? 'not-used' : a;
    const body = a === 'reserve' ? {} : { reasonCode: null };
    this.busy.set(true);
    this.note.set(null);
    try {
      await this.op.post(`/work-orders/${this.view().id}/part-lines/${l.id}/${route}`, body, this.actAttempt.op(`${a}|${l.id}`));
      this.actAttempt.done();
      this.note.set({ text: fmt(this.r.done[a] ?? '{name}', { name: this.lineName(l) }), error: false });
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.actAttempt.done(x);
      this.note.set({ text: this.verbatim(x), error: true });
    } finally {
      this.busy.set(false);
    }
  }

  private resetDialog(): void {
    this.dlgErrors.set({});
    this.dlgFailure.set(null);
    this.binOnHand.set(null);
    this.shortCode.set('');
  }

  closeDialog(key: string): void {
    this.dirty.clear(key);
    this.issuing.set(null);
    this.returning.set(null);
    this.substituting.set(null);
  }

  async openIssue(l: PartLine): Promise<void> {
    this.resetDialog();
    const remaining = Math.max(0, (l.quantity ?? 0) - (l.issuedQuantity ?? 0));
    this.issueForm.set({ binId: l.binId ?? '', quantity: String(remaining > 0 ? remaining : l.quantity), unitId: '', overrideReason: '' });
    this.bins.set([]);
    this.binsLoaded.set(false);
    this.units.set([]);
    this.issuing.set(l);
    this.cdr.detectChanges();
    if (!l.partId) return;
    const site = this.view().siteId;
    void this.api.get<unknown>(`/parts/${l.partId}/stock`).then((b) => {
      const rows = itemsOf<BinOption>(b).filter((r) => !site || !r.siteId || r.siteId === site);
      this.bins.set(rows);
      if (!this.issueForm().binId && rows.length === 1) this.issueForm.set({ ...this.issueForm(), binId: rows[0].binId });
      this.binsLoaded.set(true);
    }, () => this.binsLoaded.set(true));
    void this.api.get<{ baseUnitId: string; baseUnitCode: string; conversions?: { unitId: string; unitCode: string; forIssue: boolean; retired: boolean }[] }>(`/parts/${l.partId}`).then((p) => {
      this.units.set([{ id: p.baseUnitId, code: p.baseUnitCode }, ...(p.conversions ?? []).filter((c) => c.forIssue && !c.retired).map((c) => ({ id: c.unitId, code: c.unitCode }))]);
      if (!this.issueForm().unitId) this.issueForm.set({ ...this.issueForm(), unitId: p.baseUnitId });
    }, () => undefined);
    if (this.canOverride) {
      void this.api.get<{ allowNegativeStock?: boolean }>('/inventory/settings').then((st) => this.allowNegative.set(!!st?.allowNegativeStock), () => this.allowNegative.set(false));
    }
  }

  setIssue(field: 'binId' | 'quantity' | 'unitId' | 'overrideReason', value: string): void {
    this.issueForm.set({ ...this.issueForm(), [field]: value });
  }

  async issue(withOverride: boolean): Promise<void> {
    const l = this.issuing();
    if (!l || this.busy()) return;
    const f = this.issueForm();
    const e: Errors = {};
    if (!f.binId) e['binId'] = this.r.binRequired;
    const n = decimalOf(f.quantity);
    if (Number.isNaN(n) || n <= 0) e['quantity'] = this.r.qtyBad;
    const ov = f.overrideReason.trim();
    if (withOverride && (ov.length < 3 || ov.length > 500)) e['overrideReason'] = this.r.overrideRequired;
    this.dlgErrors.set(e);
    if (Object.keys(e).length) return;
    const body = { binId: f.binId, quantity: n, unitId: f.unitId || null, override: withOverride ? { reason: ov } : null };
    this.busy.set(true);
    this.dlgFailure.set(null);
    try {
      await withWarningReason(this.pcDialog, (warningReason) => {
        const b = warningReason ? { ...body, warningReason } : body;
        return this.op.post(`/work-orders/${this.view().id}/part-lines/${l.id}/issue`, b, this.actAttempt.op(`issue|${l.id}|${JSON.stringify(b)}`));
      });
      this.actAttempt.done();
      this.closeDialog(this.issueKey);
      this.toast.show(fmt(this.r.issued_, { name: this.lineName(l) }));
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.actAttempt.done(x);
      const code = problemCode(x) ?? '';
      const b = (x.body && typeof x.body === 'object' ? x.body : {}) as Record<string, unknown>;
      this.binOnHand.set(typeof b['binOnHand'] === 'number' ? (b['binOnHand'] as number) : null);
      if (code === 'insufficient_stock') this.shortCode.set(code);
      else if (!withOverride) this.shortCode.set('');
      const fe = x.fieldErrors();
      const known = ['binId', 'quantity'].filter((k) => fe[k]);
      if (known.length) this.dlgErrors.set(Object.fromEntries(known.map((k) => [k, fe[k]])));
      this.dlgFailure.set(this.verbatim(x));
    } finally {
      this.busy.set(false);
    }
  }

  openReturn(l: PartLine): void {
    this.resetDialog();
    const open = Math.max(0, (l.issuedQuantity ?? 0) - (l.returnedQuantity ?? 0));
    this.returnForm.set({ quantity: open ? String(open) : '', mode: 'restock', reasonText: '' });
    this.returning.set(l);
    this.cdr.detectChanges();
  }

  setReturn(field: 'quantity' | 'mode' | 'reasonText', value: string): void {
    const cur = this.returnForm();
    this.returnForm.set(field === 'mode' ? { ...cur, mode: value === 'scrap' ? 'scrap' : 'restock' } : { ...cur, [field]: value });
  }

  async returnPart(): Promise<void> {
    const l = this.returning();
    if (!l || this.busy()) return;
    const f = this.returnForm();
    const e: Errors = {};
    const n = decimalOf(f.quantity);
    if (Number.isNaN(n) || n <= 0) e['quantity'] = this.r.qtyBad;
    if (f.mode === 'scrap' && f.reasonText.trim().length < 3) e['reasonText'] = this.r.reasonRequired;
    this.dlgErrors.set(e);
    if (Object.keys(e).length) return;
    const body = { quantity: n, mode: f.mode, binId: null, reasonCodeId: null, reasonText: f.reasonText.trim() || null };
    this.busy.set(true);
    this.dlgFailure.set(null);
    try {
      await this.op.post(`/work-orders/${this.view().id}/part-lines/${l.id}/return`, body, this.actAttempt.op(`return|${l.id}|${JSON.stringify(body)}`));
      this.actAttempt.done();
      this.closeDialog(this.returnKey);
      this.toast.show(fmt(this.r.returned_, { name: this.lineName(l) }));
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.actAttempt.done(x);
      const fe = x.fieldErrors();
      const known = ['quantity', 'reasonText'].filter((k) => fe[k]);
      if (known.length) this.dlgErrors.set(Object.fromEntries(known.map((k) => [k, fe[k]])));
      this.dlgFailure.set(this.verbatim(x));
    } finally {
      this.busy.set(false);
    }
  }

  async openSubstitute(l: PartLine): Promise<void> {
    this.resetDialog();
    this.subForm.set({ partId: '', reason: '' });
    this.alternates.set([]);
    this.alternatesLoaded.set(false);
    this.substituting.set(l);
    this.cdr.detectChanges();
    if (!l.partId) return;
    try {
      const ctx = await this.api.get<{ alternates?: AlternateRow[] }>(`/parts/${l.partId}/context`);
      // an alternate may replace this part when the pair runs both ways or one way towards it; a retired part is never offered
      this.alternates.set((ctx?.alternates ?? []).filter((a) => !a.retired && a.direction !== 'one_way_reverse'));
    } catch {
      this.alternates.set([]);
    }
    this.alternatesLoaded.set(true);
  }

  setSub(field: 'partId' | 'reason', value: string): void {
    this.subForm.set({ ...this.subForm(), [field]: value });
  }

  async substitute(): Promise<void> {
    const l = this.substituting();
    if (!l || this.busy()) return;
    const f = this.subForm();
    const e: Errors = {};
    if (!f.partId) e['partId'] = this.r.alternateRequired;
    const reason = f.reason.trim();
    if (reason.length < 3 || reason.length > 500) e['reason'] = this.r.reasonText;
    this.dlgErrors.set(e);
    if (Object.keys(e).length) return;
    const body = { partId: f.partId, reason };
    this.busy.set(true);
    this.dlgFailure.set(null);
    try {
      await this.op.post(`/work-orders/${this.view().id}/part-lines/${l.id}/substitute`, body, this.actAttempt.op(`substitute|${l.id}|${JSON.stringify(body)}`));
      this.actAttempt.done();
      this.closeDialog(this.substituteKey);
      this.toast.show(fmt(this.r.substituted, { name: this.lineName(l) }));
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.actAttempt.done(x);
      this.dlgFailure.set(this.verbatim(x));
    } finally {
      this.busy.set(false);
    }
  }

  // ------------------------------------------------------------------------------------------ Other cost (detail)

  /** The "Other cost category" list: from the work order lookups when the server sends it there, else the configuration lists. */
  private async loadCategories(): Promise<void> {
    if (this.categories().length) return;
    let opts: ListOption[] = [];
    try {
      const lk = await this.api.get<Record<string, unknown>>('/work-orders/lookups');
      opts = optionsOf(lk['otherCostCategories']);
    } catch {
      opts = [];
    }
    if (!opts.length) {
      try {
        const lists = await this.api.get<ConfigListView[]>('/config/lists');
        const list = lists.find((l) => /^other cost categor/i.test(l.name));
        opts = optionsOf(list?.values ?? []);
      } catch {
        opts = [];
      }
    }
    this.categories.set(opts);
    this.categoriesLoaded.set(true);
  }

  openOther(): void {
    this.other.set({ description: '', categoryId: '', amount: '', date: localInZone(Date.now(), this.zone()).slice(0, 10) });
    this.otherErrors.set({});
    this.otherFailure.set(null);
    this.otherAttempt.reset();
    this.otherOpen.set(true);
    this.cdr.detectChanges();
    void this.loadCategories();
  }

  closeOther(): void {
    this.dirty.clear(this.otherKey);
    this.otherOpen.set(false);
  }

  setOther(field: 'description' | 'categoryId' | 'amount' | 'date', value: string): void {
    this.other.set({ ...this.other(), [field]: value });
    this.otherAttempt.reset();
  }

  async saveOther(): Promise<void> {
    if (this.busy()) return;
    const f = this.other();
    const e: Errors = {};
    if (!f.description.trim()) e['description'] = this.o.descRequired;
    if (!f.categoryId) e['categoryId'] = this.o.categoryRequired;
    const amount = decimalOf(f.amount);
    if (Number.isNaN(amount)) e['amountUsd'] = this.o.amountInvalid;
    if (!f.date) e['occurredAt'] = this.o.dateRequired;
    this.otherErrors.set(e);
    if (Object.keys(e).length) return;
    this.busy.set(true);
    this.otherFailure.set(null);
    try {
      await this.op.post(`/work-orders/${this.view().id}/other-costs`, {
        description: f.description.trim(), categoryId: f.categoryId, amountUsd: amount, occurredAt: siteInstant(`${f.date}T12:00`, this.zone()),
      }, this.otherAttempt.current());
      this.otherAttempt.reset();
      this.closeOther();
      this.toast.show(fmt(this.o.added, { name: f.description.trim() }));
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (!isRetryableFailure(x)) this.otherAttempt.reset();
      const fe = x.fieldErrors();
      const known = ['description', 'categoryId', 'amountUsd', 'occurredAt'].filter((k) => fe[k]);
      this.otherErrors.set(Object.fromEntries(known.map((k) => [k, fe[k]])));
      if (!known.length) this.otherFailure.set(this.refusal(x));
    } finally {
      this.busy.set(false);
    }
  }
}
