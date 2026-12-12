import { ChangeDetectionStrategy, Component, OnInit, computed, effect, inject, signal, untracked } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { ref, refR2 } from '../../core/strings/refrigerant';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { localInZone, uuidv7, zonedToMs } from '../assets/models';
import {
  ADDITION_REASONS, ApplianceRow, CodeLabel, Cylinder, FormOptions, OTHER_TYPE, PostedCalculation, PostedTransaction, REMOVAL_REASONS, formOptionsOf, itemsOf,
  reasonTextNeeded, toPounds,
} from './refrigerant-models';
import { RefrigerantNav, keepsOp } from './refrigerant-pages';
import { CalcStrip } from './refrigerant-calc';
import { StampChips } from '../identity/stamp-chips'; // Run 14 R6 (REF-60 to REF-63)
import { idnR6 } from '../../core/strings/identity-r6';

interface LocationOption { id: string; path: string; siteId: string; open: boolean }
interface Pick { id: string; label: string }

const FORM_KEY = 'ref-post';

/** The live quantity line: "12 lb 8 oz = 12.5 lb", the refusal of an inexact or invalid quantity, or '' while nothing is typed. */
export function quantityLine(pounds: string, ounces: string): { text: string; error: boolean } {
  if (!pounds.trim() && !ounces.trim()) return { text: '', error: false };
  const q = toPounds(pounds, ounces);
  if (q.ok) return { text: ounces.trim() ? fmt(ref.post.exact, { lb: pounds.trim() || '0', oz: ounces.trim(), total: q.pounds }) : fmt(ref.post.exactPounds, { total: q.pounds }), error: false };
  const text = q.problem === 'quantity_not_exact' ? fmt(ref.post.notExact, { total: q.exact }) : q.problem === 'ounces_out_of_range' ? ref.post.ouncesRange
    : q.problem === 'number_invalid' ? ref.post.numberInvalid : ref.post.quantityInvalid;
  return { text, error: true };
}

/**
 * Run 14 R1 (REF-09, REF-10; spec R1 sections 4.5, 6): /refrigerant/post (refrigerant.create; ?appliance= preselects one). An existing
 * appliance or a new one inline (name, location, parent equipment), the direction, the date and time (or the date only), pounds and ounces
 * with the exact result shown live (refused client-side as the server refuses), the refrigerant type, the parts and service types, the
 * performer, the work order and a late reason when the server asks for one. Every problem of a 422 is shown at its field and nothing typed is
 * lost; the warnings and the result ("not calculated yet") are shown after the post. The leave guard asks before unsaved input is lost.
 */
@Component({
  selector: 'ww-ref-post',
  imports: [RouterLink, RefrigerantNav, CalcStrip, StampChips],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.rp-row{display:flex;flex-wrap:wrap;gap:var(--ww-s3);align-items:flex-end}.rp-row .ww-field{min-width:8rem}
    .rp-part{display:flex;flex-wrap:wrap;gap:var(--ww-s2);align-items:flex-end;margin-bottom:var(--ww-s2)}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    <ww-ref-nav />
    @if (result(); as r) {
      <section class="ww-card" aria-labelledby="rp-res" data-testid="ref-post-result" role="status"><h2 id="rp-res" tabindex="-1">{{ s.resultTitle }}</h2>
        <p>{{ resultLine(r) }}</p>
        @if (r.applianceCreated) { <p>{{ s.applianceCreated }}</p> }
        <ww-stamp-chips [stamp]="r.transaction.performerCert" [rowFlags]="r.transaction.stampFlags" [warnings]="r.stampWarnings ?? []" />
        @if (r.warnings.length) { <h3>{{ s.warnings }}</h3><ul data-testid="ref-post-warnings">@for (w of r.warnings; track w.code) { <li>{{ w.message }}</li> }</ul> }
        <!-- Run 14 R2 (REF-12 to REF-16): the calculation result strip (state, reason, rate, link to the calculation read) -->
        <ww-ref-calc-strip [calc]="calcOf(r)" [transactionId]="r.transaction.id" />
        <a [routerLink]="['/refrigerant/transactions', r.transaction.id]">{{ r2.tx.open }} {{ r2.tx.title.toLowerCase() }}</a>
        <div class="ww-actions"><a class="ww-btn" [routerLink]="['/refrigerant/appliances', r.transaction.applianceId]">{{ s.openAppliance }}</a>
          <button type="button" class="ww-btn ww-btn--primary" (click)="another()">{{ s.another }}</button></div>
      </section>
    } @else {
      <form class="ww-form ww-card" [attr.data-ww-form]="formKey" (submit)="$event.preventDefault(); submit()" novalidate [attr.aria-label]="s.legend">
        <fieldset class="ww-field"><legend>{{ s.appliance }} {{ c.req }}</legend>
          <div class="ww-radio"><input type="radio" id="rp-m-ex" name="mode" value="existing" [checked]="mode() === 'existing'" (change)="mode.set('existing')" /><label for="rp-m-ex">{{ s.existing }}</label></div>
          <div class="ww-radio"><input type="radio" id="rp-m-new" name="mode" value="new" [checked]="mode() === 'new'" (change)="setNew()" /><label for="rp-m-new">{{ s.newAppliance }}</label></div>
        </fieldset>
        @if (mode() === 'existing') {
          <div class="ww-field"><label for="rp-app">{{ s.appliance }} {{ c.req }}</label>
            <select class="ww-select" id="rp-app" name="applianceId" (change)="applianceId.set($any($event.target).value)" [attr.aria-invalid]="e('applianceId') ? true : null"
              [attr.aria-describedby]="e('applianceId') ? 'rp-app-e' : null">
              <option value="" [selected]="!applianceId()">{{ s.chooseAppliance }}</option>
              @for (a of appliances(); track a.id) { <option [value]="a.id" [selected]="applianceId() === a.id">{{ a.tag }} {{ a.name }}</option> }
            </select>
            @if (e('applianceId')) { <span class="ww-error" id="rp-app-e">{{ e('applianceId') }}</span> }</div>
        } @else {
          <p class="ww-hint">{{ s.newHint }}</p>
          @if (duplicate().length) {
            <div class="ww-banner ww-banner--stale" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span><div><p>{{ s.duplicate }}</p>
              <div class="ww-check"><input type="checkbox" id="rp-ack" name="ack" [checked]="ack()" (change)="ack.set($any($event.target).checked)" /><label for="rp-ack">{{ s.acknowledge }}</label></div></div></div>
          }
          <div class="ww-field"><label for="rp-nn">{{ s.newName }} {{ c.req }}</label>
            <input class="ww-input" id="rp-nn" name="newName" maxlength="200" [value]="newName()" (input)="newName.set($any($event.target).value)"
              [attr.aria-invalid]="e('newAppliance.name') ? true : null" [attr.aria-describedby]="e('newAppliance.name') ? 'rp-nn-e' : null" />
            @if (e('newAppliance.name')) { <span class="ww-error" id="rp-nn-e">{{ e('newAppliance.name') }}</span> }</div>
          <div class="ww-field"><label for="rp-loc">{{ s.location }} {{ c.req }}</label>
            <select class="ww-select" id="rp-loc" name="locationId" (change)="locationId.set($any($event.target).value)"
              [attr.aria-invalid]="e('newAppliance.locationId') ? true : null" [attr.aria-describedby]="e('newAppliance.locationId') ? 'rp-loc-e' : null">
              <option value="" [selected]="!locationId()">{{ s.chooseLocation }}</option>
              @for (l of locations(); track l.id) { <option [value]="l.id" [selected]="locationId() === l.id">{{ l.path }}</option> }
            </select>
            @if (e('newAppliance.locationId')) { <span class="ww-error" id="rp-loc-e">{{ e('newAppliance.locationId') }}</span> }</div>
          <div class="rp-row">
            <div class="ww-field"><label for="rp-ps">{{ s.parent }} {{ c.opt }}</label>
              <input class="ww-input" id="rp-ps" name="parentSearch" [value]="parentQ()" (input)="parentQ.set($any($event.target).value)" (keydown.enter)="$event.preventDefault(); findParents()" /></div>
            <button type="button" class="ww-btn" (click)="findParents()">{{ s.woFind }}</button>
            <div class="ww-field"><label for="rp-par" class="ww-sr">{{ s.parent }}</label>
              <select class="ww-select" id="rp-par" name="parentAssetId" (change)="parentId.set($any($event.target).value)">
                <option value="" [selected]="!parentId()">{{ s.noParent }}</option>
                @for (p of parents(); track p.id) { <option [value]="p.id" [selected]="parentId() === p.id">{{ p.label }}</option> }
              </select></div>
          </div>
        }
        <div class="ww-field"><label for="rp-dir">{{ s.direction }} {{ c.req }}</label>
          <select class="ww-select" id="rp-dir" name="direction" (change)="setDirection($any($event.target).value)" [attr.aria-invalid]="e('direction') ? true : null"
            [attr.aria-describedby]="e('direction') ? 'rp-dir-e' : null">
            <option value="" [selected]="!direction()">{{ s.chooseDirection }}</option>
            @for (d of directionCodes; track d) { <option [value]="d" [selected]="direction() === d">{{ dirs[d] }}</option> }
          </select>
          @if (e('direction')) { <span class="ww-error" id="rp-dir-e">{{ e('direction') }}</span> }</div>
        <!-- Run 14 R2 (REF-12 to REF-14; spec R2 3.1): the reason code (required for an addition), its text, the seasonal confirmation -->
        @if (direction()) {
          <div class="ww-field"><label for="rp-reason">{{ t.reason }} @if (direction() === 'add') { {{ c.req }} } @else { {{ c.opt }} }</label>
            <select class="ww-select" id="rp-reason" name="reasonCode" (change)="reasonCode.set($any($event.target).value)" [attr.aria-invalid]="e('reasonCode') ? true : null"
              [attr.aria-describedby]="e('reasonCode') ? 'rp-reason-e' : null">
              <option value="" [selected]="!reasonCode()">{{ t.chooseReason }}</option>
              @for (k of reasonCodes(); track k) { <option [value]="k" [selected]="reasonCode() === k">{{ r2.reasons[k] }}</option> }
            </select>
            @if (e('reasonCode')) { <span class="ww-error" id="rp-reason-e">{{ e('reasonCode') }}</span> }</div>
          @if (textNeeded()) {
            <div class="ww-field"><label for="rp-rtext">{{ t.reasonText }} {{ c.req }}</label>
              <textarea class="ww-textarea" id="rp-rtext" name="reasonText" rows="2" maxlength="500" [value]="reasonText()" (input)="reasonText.set($any($event.target).value)"
                [attr.aria-invalid]="e('reasonText') ? true : null" [attr.aria-describedby]="e('reasonText') ? 'rp-rtext-e' : null"></textarea>
              @if (e('reasonText')) { <span class="ww-error" id="rp-rtext-e">{{ e('reasonText') }}</span> }</div>
          }
          @if (seasonAsked()) {
            <div class="ww-check"><input type="checkbox" id="rp-season" name="confirmedSeasonChange" [checked]="season()" (change)="season.set($any($event.target).checked)"
              aria-describedby="rp-season-h" /><label for="rp-season">{{ t.season }}</label></div>
            <p class="ww-hint" id="rp-season-h">{{ t.seasonHint }}</p>
            @if (e('confirmedSeasonChange')) { <span class="ww-error" role="alert">{{ e('confirmedSeasonChange') }}</span> }
          }
        }
        <fieldset class="ww-field"><legend>{{ s.when }}</legend>
          <div class="ww-radio"><input type="radio" id="rp-w-dt" name="whenMode" value="dateTime" [checked]="whenMode() === 'dateTime'" (change)="whenMode.set('dateTime')" /><label for="rp-w-dt">{{ s.dateTime }}</label></div>
          <div class="ww-radio"><input type="radio" id="rp-w-d" name="whenMode" value="dateOnly" [checked]="whenMode() === 'dateOnly'" (change)="whenMode.set('dateOnly')" /><label for="rp-w-d">{{ s.dateOnly }}</label></div>
        </fieldset>
        @if (whenMode() === 'dateTime') {
          <div class="ww-field"><label for="rp-at">{{ atLabel() }} {{ c.req }}</label>
            <input class="ww-input" type="datetime-local" id="rp-at" name="occurredAt" [value]="occurredAt()" (input)="atTouched = true; occurredAt.set($any($event.target).value)"
              [attr.aria-invalid]="e('occurredAt') ? true : null" [attr.aria-describedby]="e('occurredAt') ? 'rp-at-e' : null" />
            @if (e('occurredAt')) { <span class="ww-error" id="rp-at-e">{{ e('occurredAt') }}</span> }</div>
        } @else {
          <div class="ww-field"><label for="rp-on">{{ s.occurredOn }} {{ c.req }}</label>
            <input class="ww-input" type="date" id="rp-on" name="occurredOn" [value]="occurredOn()" (input)="occurredOn.set($any($event.target).value)"
              aria-describedby="rp-on-h" [attr.aria-invalid]="e('occurredOn') ? true : null" />
            <span class="ww-hint" id="rp-on-h">{{ s.dateOnlyHint }}</span>
            @if (e('occurredOn')) { <span class="ww-error" role="alert">{{ e('occurredOn') }}</span> }</div>
        }
        <fieldset class="ww-field"><legend>{{ s.quantityLegend }} {{ c.req }}</legend>
          <div class="rp-row">
            <div class="ww-field"><label for="rp-lb">{{ s.pounds }}</label>
              <input class="ww-input" id="rp-lb" name="pounds" inputmode="decimal" [value]="pounds()" (input)="pounds.set($any($event.target).value)" aria-describedby="rp-q" /></div>
            <div class="ww-field"><label for="rp-oz">{{ s.ounces }}</label>
              <input class="ww-input" id="rp-oz" name="ounces" inputmode="decimal" [value]="ounces()" (input)="ounces.set($any($event.target).value)" aria-describedby="rp-q" /></div>
          </div>
          <p id="rp-q" [class]="qty().error || qtyError() ? 'ww-error' : 'ww-hint'" aria-live="polite" data-testid="ref-quantity">{{ qtyError() || qty().text }}</p>
        </fieldset>
        @if (typeChoices().length) {
          <div class="ww-field"><label for="rp-tsel">{{ s.type }} {{ c.req }}</label>
            <select class="ww-select" id="rp-tsel" name="refrigerantTypeChoice" (change)="typeChoice.set($any($event.target).value)"
              [attr.aria-invalid]="e('refrigerantType') && !typeOther() ? true : null">
              <option value="" [selected]="!typeChoice()">{{ s.chooseType }}</option>
              @for (t of typeChoices(); track t) { <option [value]="t" [selected]="typeChoice() === t">{{ t === other ? s.otherType : t }}</option> }
            </select>
            @if (e('refrigerantType') && !typeOther()) { <span class="ww-error" role="alert">{{ e('refrigerantType') }}</span> }</div>
        }
        @if (!typeChoices().length || typeOther()) {
          <div class="ww-field"><label for="rp-type">{{ typeChoices().length ? s.typeOther : s.type }} {{ c.req }}</label>
            <input class="ww-input" id="rp-type" name="refrigerantType" maxlength="60" [value]="type()" (input)="type.set($any($event.target).value)" aria-describedby="rp-type-h"
              [attr.aria-invalid]="e('refrigerantType') ? true : null" />
            <span class="ww-hint" id="rp-type-h">{{ s.typeHint }}</span>
            @if (e('refrigerantType')) { <span class="ww-error" role="alert">{{ e('refrigerantType') }}</span> }</div>
        }
        <!-- Run 14 R2 (REF-11, REF-15, REF-19): the service event reference, a contractor service, the cylinder -->
        <div class="ww-field"><label for="rp-evt">{{ t.eventRef }} {{ c.opt }}</label>
          <input class="ww-input" id="rp-evt" name="serviceEventRef" maxlength="100" [value]="eventRef()" (input)="eventRef.set($any($event.target).value)" aria-describedby="rp-evt-h" />
          <span class="ww-hint" id="rp-evt-h">{{ t.eventHint }}</span>
          @if (e('serviceEventRef')) { <span class="ww-error" role="alert">{{ e('serviceEventRef') }}</span> }</div>
        <fieldset class="ww-field"><legend>{{ t.source }}</legend>
          <div class="ww-radio"><input type="radio" id="rp-src-own" name="source" value="own" [checked]="source() === 'own'" (change)="source.set('own')" /><label for="rp-src-own">{{ t.own }}</label></div>
          <div class="ww-radio"><input type="radio" id="rp-src-con" name="source" value="contractor" [checked]="source() === 'contractor'" (change)="source.set('contractor')" /><label for="rp-src-con">{{ t.contractor }}</label></div>
        </fieldset>
        @if (source() === 'contractor') {
          <div class="ww-field"><label for="rp-co">{{ t.company }} {{ c.req }}</label>
            <input class="ww-input" id="rp-co" name="contractorCompany" maxlength="200" [value]="company()" (input)="company.set($any($event.target).value)"
              [attr.aria-invalid]="e('contractorCompany') ? true : null" [attr.aria-describedby]="e('contractorCompany') ? 'rp-co-e' : null" />
            @if (e('contractorCompany')) { <span class="ww-error" id="rp-co-e">{{ e('contractorCompany') }}</span> }</div>
          <div class="ww-field"><label for="rp-tech">{{ t.technician }} {{ c.req }}</label>
            <input class="ww-input" id="rp-tech" name="performedByName" maxlength="200" [value]="technician()" (input)="technician.set($any($event.target).value)"
              [attr.aria-invalid]="e('performedByName') ? true : null" [attr.aria-describedby]="e('performedByName') ? 'rp-tech-e' : null" />
            @if (e('performedByName')) { <span class="ww-error" id="rp-tech-e">{{ e('performedByName') }}</span> }</div>
        }
        <div class="ww-field"><label for="rp-cyl">{{ t.cylinder }} {{ c.opt }}</label>
          <select class="ww-select" id="rp-cyl" name="cylinderId" (change)="cylinderId.set($any($event.target).value)" aria-describedby="rp-cyl-h"
            [attr.aria-invalid]="e('cylinderId') ? true : null">
            <option value="" [selected]="!cylinderId()">{{ t.noCylinder }}</option>
            @for (k of cylinderChoices(); track k.id) { <option [value]="k.id" [selected]="cylinderId() === k.id">{{ k.cylinderCode }} ({{ k.balance?.expectedOnHand ?? c.dash }} lb)</option> }
          </select>
          <span class="ww-hint" id="rp-cyl-h">{{ t.cylinderHint }}</span>
          @if (e('cylinderId')) { <span class="ww-error" role="alert">{{ e('cylinderId') }}</span> }</div>
        <fieldset class="ww-field"><legend>{{ s.parts }} {{ c.opt }}</legend>
          @if (!partChoices().length || !serviceChoices().length) { <p class="ww-hint">{{ s.partsUnread }}</p> }
          @else {
            @for (p of parts(); track $index; let i = $index) {
              <div class="rp-part">
                <div class="ww-field"><label [for]="'rp-pp-' + i">{{ s.part }} {{ i + 1 }}</label>
                  <select class="ww-select" [id]="'rp-pp-' + i" [name]="'part' + i" (change)="setPart(i, 'part', $any($event.target).value)" [attr.aria-invalid]="e('parts[' + i + '].part') ? true : null">
                    <option value="" [selected]="!p.part">{{ s.choosePart }}</option>
                    @for (v of partChoices(); track v.code) { <option [value]="v.code" [selected]="p.part === v.code">{{ v.label }}</option> }
                  </select>
                  @if (e('parts[' + i + '].part')) { <span class="ww-error">{{ e('parts[' + i + '].part') }}</span> }</div>
                <div class="ww-field"><label [for]="'rp-ps-' + i">{{ s.service }} {{ i + 1 }}</label>
                  <select class="ww-select" [id]="'rp-ps-' + i" [name]="'service' + i" (change)="setPart(i, 'service', $any($event.target).value)" [attr.aria-invalid]="e('parts[' + i + '].service') ? true : null">
                    <option value="" [selected]="!p.service">{{ s.chooseService }}</option>
                    @for (v of serviceChoices(); track v.code) { <option [value]="v.code" [selected]="p.service === v.code">{{ v.label }}</option> }
                  </select>
                  @if (e('parts[' + i + '].service')) { <span class="ww-error">{{ e('parts[' + i + '].service') }}</span> }</div>
                <button type="button" class="ww-btn ww-btn-sm" (click)="removePart(i)">{{ removeLabel(i) }}</button>
              </div>
            }
            <button type="button" class="ww-btn ww-btn-sm" (click)="addPart()">{{ s.addPart }}</button>
            @if (e('parts')) { <span class="ww-error">{{ e('parts') }}</span> }
          }
        </fieldset>
        <div class="ww-field"><label for="rp-perf">{{ s.performer }}</label>
          <select class="ww-select" id="rp-perf" name="performer" (change)="performer.set($any($event.target).value)">
            <option value="" [selected]="!performer()">{{ meLabel() }}</option>
            @for (u of people(); track u.id) { <option [value]="u.id" [selected]="performer() === u.id">{{ u.label }}</option> }
          </select>
          @if (e('performedByUserId')) { <span class="ww-error">{{ e('performedByUserId') }}</span> }</div>
        <!-- Run 14 R6 (REF-63): the supervising technician (optional; an apprentice names one, never required) -->
        <div class="ww-field"><label for="rp-sup">{{ supLabel }} {{ c.opt }}</label>
          <select class="ww-select" id="rp-sup" name="supervisor" (change)="supervisor.set($any($event.target).value)">
            <option value="" [selected]="!supervisor()">{{ noSup }}</option>
            @for (u of people(); track u.id) { <option [value]="u.id" [selected]="supervisor() === u.id">{{ u.label }}</option> }
          </select>
          @if (e('supervisorUserId')) { <span class="ww-error">{{ e('supervisorUserId') }}</span> }</div>
        @if (canWorkOrders) {
          <div class="rp-row">
            <div class="ww-field"><label for="rp-wq">{{ s.woSearch }} {{ c.opt }}</label>
              <input class="ww-input" id="rp-wq" name="woSearch" [value]="woQ()" (input)="woQ.set($any($event.target).value)" (keydown.enter)="$event.preventDefault(); findWorkOrders()" /></div>
            <button type="button" class="ww-btn" (click)="findWorkOrders()">{{ s.woFind }}</button>
            <div class="ww-field"><label for="rp-wo">{{ s.workOrder }}</label>
              <select class="ww-select" id="rp-wo" name="workOrderId" (change)="workOrderId.set($any($event.target).value)">
                <option value="" [selected]="!workOrderId()">{{ s.noWorkOrder }}</option>
                @for (w of workOrders(); track w.id) { <option [value]="w.id" [selected]="workOrderId() === w.id">{{ w.label }}</option> }
              </select></div>
          </div>
          @if (woSearched() && !workOrders().length) { <p class="ww-hint" role="status">{{ s.woNone }}</p> }
        }
        @if (lateNeeded()) {
          <div class="ww-field"><label for="rp-late">{{ s.lateReason }} {{ c.req }}</label>
            <textarea class="ww-textarea" id="rp-late" name="lateReason" rows="3" maxlength="500" [value]="lateReason()" (input)="lateReason.set($any($event.target).value)"
              aria-describedby="rp-late-h" [attr.aria-invalid]="e('lateReason') ? true : null"></textarea>
            <span class="ww-hint" id="rp-late-h">{{ s.lateHint }}</span>
            @if (e('lateReason')) { <span class="ww-error" role="alert">{{ e('lateReason') }}</span> }</div>
        }
        @if (failure()) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ failure() }}</p></div> }
        <div class="ww-actions"><button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ busy() ? s.posting : s.submit }}</button></div>
      </form>
    }
  `,
})
export class PostTransactionPage implements OnInit {
  readonly s = ref.post;
  readonly c = ref.common;
  readonly dirs = ref.directions;
  readonly directionCodes = Object.keys(ref.directions);
  readonly formKey = FORM_KEY;
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  private readonly route = inject(ActivatedRoute);
  readonly canWorkOrders = this.session.can('work_orders.view');

  readonly mode = signal<'existing' | 'new'>('existing');
  readonly applianceId = signal('');
  readonly newName = signal('');
  readonly locationId = signal('');
  readonly parentQ = signal('');
  readonly parentId = signal('');
  readonly direction = signal('');
  readonly whenMode = signal<'dateTime' | 'dateOnly'>('dateTime');
  readonly occurredAt = signal('');
  readonly occurredOn = signal('');
  readonly pounds = signal('');
  readonly ounces = signal('');
  readonly type = signal('');
  // Run 14 R2 (spec R2 3.1, 5): reason code and text, the seasonal confirmation, the service event, who did the service, the cylinder
  readonly r2 = refR2;
  readonly t = refR2.post;
  readonly reasonCode = signal('');
  readonly reasonText = signal('');
  readonly season = signal(false);
  readonly eventRef = signal('');
  readonly source = signal<'own' | 'contractor'>('own');
  readonly company = signal('');
  readonly technician = signal('');
  readonly cylinderId = signal('');
  readonly cylinders = signal<Cylinder[]>([]);
  private cylinderSite = '';
  /** The refrigerant type chosen from the list ('other' lets the person type one). */
  readonly typeChoice = signal('');
  readonly other = OTHER_TYPE;
  readonly parts = signal<{ part: string; service: string }[]>([]);
  readonly performer = signal('');
  /** Run 14 R6 (REF-63): the supervising technician named (optional). */
  readonly supervisor = signal('');
  readonly supLabel = idnR6.stampForm.supervisor;
  readonly noSup = idnR6.stampForm.none;
  readonly woQ = signal('');
  readonly workOrderId = signal('');
  readonly lateNeeded = signal(false);
  readonly lateReason = signal('');
  readonly ack = signal(false);
  readonly duplicate = signal<string[]>([]);

  readonly appliances = signal<ApplianceRow[]>([]);
  readonly locations = signal<LocationOption[]>([]);
  readonly parents = signal<Pick[]>([]);
  readonly people = signal<Pick[]>([]);
  readonly workOrders = signal<Pick[]>([]);
  readonly woSearched = signal(false);
  /** GET /refrigerant/form-options: parts, service types and refrigerant type choices (empty when unreadable: free text type, no parts). */
  readonly options = signal<FormOptions>(formOptionsOf(null));
  readonly partChoices = computed<CodeLabel[]>(() => this.options().parts);
  readonly serviceChoices = computed<CodeLabel[]>(() => this.options().serviceTypes);
  readonly typeChoices = computed<string[]>(() => this.options().attributeChoices['ref_refrigerant_type'] ?? []);
  readonly typeOther = computed(() => this.typeChoice() === OTHER_TYPE);
  /** The type sent: the chosen one, or the typed one with "other" (or when there is no list). */
  readonly typeValue = computed(() => (this.typeChoices().length && !this.typeOther() ? this.typeChoice() : this.type().trim()));

  readonly errors = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  readonly result = signal<PostedTransaction | null>(null);
  private op: string | null = null;
  /** The person changed the service time (else the default follows the zone of the appliance once it is known). */
  atTouched = false;

  /** The reason codes of the direction: the five addition codes, or the removal codes. */
  readonly reasonCodes = computed<readonly string[]>(() => (this.direction() === 'add' ? ADDITION_REASONS : REMOVAL_REASONS));
  /** An addition needs a reason text unless it is leak service (a removal's text is optional and not asked). */
  /** Run 14 review fix R2-7: the seasonal confirmation is asked (and checked) only for an addition coded seasonal variance. */
  readonly seasonAsked = computed(() => this.direction() === 'add' && this.reasonCode() === 'seasonal_variance');

  /** R2-7: a changed direction clears the reason code and the seasonal confirmation (the reason lists differ by direction). */
  setDirection(v: string): void {
    if (v === this.direction()) return;
    this.direction.set(v);
    this.reasonCode.set('');
    this.season.set(false);
  }

  readonly textNeeded = computed(() => this.direction() === 'add' && reasonTextNeeded(this.reasonCode()));
  /** The site of the entry (the appliance's, or the new appliance's location's). */
  readonly siteOf = computed(() => (this.mode() === 'existing' ? this.appliances().find((a) => a.id === this.applianceId())?.siteId
    : this.locations().find((l) => l.id === this.locationId())?.siteId) ?? '');
  /** The active cylinders of the entry's site holding the same refrigerant type. */
  readonly cylinderChoices = computed(() => this.cylinders().filter((k) => k.siteId === this.siteOf() && k.status === 'active' && k.refrigerantType === this.typeValue()));
  calcOf = (r: PostedTransaction) => (r.calculation ?? null) as PostedCalculation | null;

  readonly qty = computed(() => quantityLine(this.pounds(), this.ounces()));
  readonly qtyError = computed(() => this.errors()['enteredOunces'] ?? this.errors()['enteredPounds'] ?? this.errors()['quantityPounds'] ?? '');
  /** The zone of the service time: the site of the chosen appliance or location, else the organization's. */
  readonly zone = computed(() => {
    const me = this.session.me();
    const site = this.mode() === 'existing' ? this.appliances().find((a) => a.id === this.applianceId())?.siteId : this.locations().find((l) => l.id === this.locationId())?.siteId;
    return me?.sites?.find((x) => x.id === site)?.timeZone ?? me?.organization.defaultTimeZone ?? 'UTC';
  });
  readonly atLabel = computed(() => fmt(ref.post.occurredAt, { zone: this.zone() }));
  readonly meLabel = computed(() => fmt(ref.post.me, { name: this.session.me()?.user.name ?? '' }));
  e = (k: string) => this.errors()[k] ?? '';
  removeLabel = (i: number) => fmt(ref.post.removePart, { n: i + 1 });
  dirText = (d: string) => ref.directions[d] ?? d;
  calcText = (v: unknown) => (typeof v === 'string' ? v : JSON.stringify(v));
  resultLine = (r: PostedTransaction) =>
    fmt(ref.post.resultBody, { qty: String(r.transaction.quantityPounds), direction: this.dirText(r.transaction.direction).toLowerCase(), date: r.transaction.serviceDate ?? r.transaction.occurredAt });

  constructor() {
    // Run 14 R2: the cylinders of the entry's site are read once the site is known (and again when it changes)
    effect(() => {
      this.siteOf();
      untracked(() => this.loadCylinders());
    });
  }

  ngOnInit(): void {
    const pre = this.route.snapshot.queryParamMap.get('appliance');
    if (pre) this.applianceId.set(pre);
    this.occurredAt.set(localInZone(Date.now(), this.zone()));
    void this.api.get<unknown>('/refrigerant/appliances').then((b) => {
      this.appliances.set(itemsOf<ApplianceRow>(b));
      if (!this.atTouched) this.occurredAt.set(localInZone(Date.now(), this.zone()));
    }, () => undefined);
    if (this.session.can('users.view'))
      void this.api.get<unknown>('/users', { pageSize: 100, status: 'active' }).then(
        (b) => this.people.set(itemsOf<{ id: string; fullName: string }>(b).map((u) => ({ id: u.id, label: u.fullName }))), () => undefined);
    void this.api.get<Partial<FormOptions>>('/refrigerant/form-options').then((o) => this.options.set(formOptionsOf(o)), () => undefined);
  }

  /** The active cylinders of the entry's site (read once per site, when the cylinder list is opened). */
  loadCylinders(): void {
    const site = this.siteOf();
    if (!site || site === this.cylinderSite) return;
    this.cylinderSite = site;
    void this.api.get<unknown>('/refrigerant/cylinders', { siteId: site, status: 'active' }).then((b) => this.cylinders.set(itemsOf<Cylinder>(b)), () => this.cylinders.set([]));
  }

  setNew(): void {
    this.mode.set('new');
    if (!this.locations().length)
      void this.api.get<{ locations?: LocationOption[] }>('/assets/lookups').then((l) => this.locations.set((l?.locations ?? []).filter((x) => x.open !== false)), () => undefined);
  }

  async findParents(): Promise<void> {
    const q = this.parentQ().trim();
    if (!q) return;
    try {
      const b = await this.api.get<unknown>('/assets', { search: q, pageSize: 20 });
      this.parents.set(itemsOf<{ id: string; tag: string; name: string }>(b).map((a) => ({ id: a.id, label: `${a.tag} ${a.name}` })));
    } catch {
      this.parents.set([]);
    }
  }

  async findWorkOrders(): Promise<void> {
    const q = this.woQ().trim();
    if (!q) return;
    try {
      const b = await this.api.get<unknown>('/work-orders', { q, pageSize: 20 });
      this.workOrders.set(itemsOf<{ id: string; number: string; title: string }>(b).map((w) => ({ id: w.id, label: `${w.number} ${w.title}` })));
    } catch {
      this.workOrders.set([]);
    }
    this.woSearched.set(true);
  }

  addPart(): void {
    this.parts.update((p) => [...p, { part: '', service: '' }]);
  }

  removePart(i: number): void {
    this.parts.update((p) => p.filter((_, k) => k !== i));
  }

  setPart(i: number, key: 'part' | 'service', v: string): void {
    this.parts.update((p) => p.map((x, k) => (k === i ? { ...x, [key]: v } : x)));
  }

  /** The client checks (the server repeats every one): an appliance, a direction, a date, an exact quantity and a type. */
  private check(): Record<string, string> {
    const e: Record<string, string> = {};
    if (this.mode() === 'existing' && !this.applianceId()) e['applianceId'] = this.s.applianceRequired;
    if (this.mode() === 'new' && !this.newName().trim()) e['newAppliance.name'] = this.s.nameRequired;
    if (this.mode() === 'new' && !this.locationId()) e['newAppliance.locationId'] = this.s.locationRequired;
    if (!this.direction()) e['direction'] = this.s.directionRequired;
    if (this.whenMode() === 'dateTime' && Number.isNaN(zonedToMs(this.occurredAt(), this.zone()))) e['occurredAt'] = this.s.dateRequired;
    if (this.whenMode() === 'dateOnly' && !/^\d{4}-\d{2}-\d{2}$/.test(this.occurredOn())) e['occurredOn'] = this.s.dateRequired;
    const q = this.qty();
    if (!q.text) e['enteredOunces'] = this.s.quantityInvalid;
    else if (q.error) e['enteredOunces'] = q.text;
    if (!this.typeValue()) e['refrigerantType'] = this.s.typeRequired;
    if (this.direction() === 'add' && !this.reasonCode()) e['reasonCode'] = this.t.reasonRequired;
    if (this.textNeeded()) {
      const r = this.reasonText().trim();
      if (r.length < 3 || r.length > 500) e['reasonText'] = this.t.reasonTextRequired;
    }
    if (this.seasonAsked() && !this.season()) e['confirmedSeasonChange'] = this.t.seasonRequired;
    if (this.source() === 'contractor' && !this.company().trim()) e['contractorCompany'] = this.t.companyRequired;
    if (this.source() === 'contractor' && !this.technician().trim()) e['performedByName'] = this.t.technicianRequired;
    if (this.lateNeeded()) {
      const r = this.lateReason().trim();
      if (r.length < 3 || r.length > 500) e['lateReason'] = this.s.lateReasonRequired;
    }
    return e;
  }

  private body(): Record<string, unknown> {
    const num = (v: string) => (v.trim() ? Number(v.trim()) : null);
    const ack = this.ack() ? this.duplicate() : [];
    return {
      applianceId: this.mode() === 'existing' ? this.applianceId() : null,
      newAppliance: this.mode() === 'new' ? { name: this.newName().trim(), locationId: this.locationId(), parentAssetId: this.parentId() || null, tag: null, acknowledgedWarnings: ack } : null,
      direction: this.direction(),
      occurredAt: this.whenMode() === 'dateTime' ? new Date(zonedToMs(this.occurredAt(), this.zone())).toISOString() : null,
      occurredOn: this.whenMode() === 'dateOnly' ? this.occurredOn() : null,
      enteredPounds: num(this.pounds()) ?? (this.ounces().trim() ? 0 : null),
      enteredOunces: num(this.ounces()),
      refrigerantType: this.typeValue(),
      parts: this.parts().filter((p) => p.part || p.service).map((p) => ({ part: p.part || null, service: p.service || null })),
      performedByUserId: this.performer() || null,
      supervisorUserId: this.source() === 'contractor' ? null : this.supervisor() || null,
      workOrderId: this.workOrderId() || null,
      lateReason: this.lateNeeded() ? this.lateReason().trim() : null,
      acknowledgedWarnings: ack,
      reasonCode: this.reasonCodes().includes(this.reasonCode()) ? this.reasonCode() || null : null,
      reasonText: this.reasonText().trim() || null,
      confirmedSeasonChange: this.seasonAsked() ? this.season() : null,
      serviceEventRef: this.eventRef().trim() || null,
      source: this.source(),
      contractorCompany: this.source() === 'contractor' ? this.company().trim() : null,
      performedByName: this.source() === 'contractor' ? this.technician().trim() : null,
      cylinderId: this.cylinderChoices().some((k) => k.id === this.cylinderId()) ? this.cylinderId() : null,
    };
  }

  async submit(): Promise<void> {
    if (this.busy()) return;
    const e = this.check();
    this.errors.set(e);
    this.failure.set(null);
    if (Object.keys(e).length) return;
    this.busy.set(true);
    this.op ??= uuidv7();
    try {
      const r = await this.api.post<PostedTransaction>('/refrigerant/transactions', this.body(), { 'X-Client-Operation-Id': this.op });
      this.op = null;
      this.dirty.clear(FORM_KEY);
      this.toast.show(this.s.resultTitle);
      this.result.set({ ...r, warnings: r?.warnings ?? [] });
    } catch (x) {
      if (!keepsOp(x)) this.op = null;
      const ex = x as ApiError;
      if (ex instanceof ApiError && ex.kind === 'validation') {
        const fe = ex.fieldErrors();
        if (fe['lateReason'] || fe['lateReason.code']) this.lateNeeded.set(true);
        const dup = ex.problem?.errors?.['acknowledgedWarnings'] ?? [];
        this.duplicate.set(dup);
        if (dup.length) this.ack.set(false);
        this.errors.set(fe);
        this.failure.set(dup.length ? this.s.duplicate : (ex.problem?.detail ?? this.s.failed));
      } else this.failure.set(ex instanceof ApiError && ex.status ? (ex.problem?.detail ?? this.s.failed) : ref.common.notSaved);
    } finally {
      this.busy.set(false);
    }
  }

  another(): void {
    this.result.set(null);
    this.pounds.set('');
    this.ounces.set('');
    this.parts.set([]);
    this.reasonText.set('');
    this.season.set(false);
    this.cylinderId.set('');
    this.lateNeeded.set(false);
    this.lateReason.set('');
    this.duplicate.set([]);
    this.ack.set(false);
    this.errors.set({});
    this.occurredAt.set(localInZone(Date.now(), this.zone()));
  }
}
