import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { cal7, calR7Text, certificateBody, certificateErrors } from './cal-r7'; // Run 15 R7 (FDA-32)
import { Title } from '@angular/platform-browser';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { localInZone } from '../assets/models';
import { OpApi } from '../work-orders/op-api';
import {
  CalibrationExtensionView, CalibrationPointR6, CalibrationProfile, ExtForm, NO_PROFILE, calR6Text, extErrors, extensionBody, profileOf, requiredOf, tolErrors, toleranceBody,
  toleranceText, approvedRevisions, revisionSummary,
} from './cal-r6';
import { FoodSourceOffers } from '../food/food-r7'; // Run 16 R5 (FX16-46, FX16-47): the calibration's offers and the records opened from it
import { SourceOffer } from '../food/food-r7-models';
import { cal6 } from './cal-r6-strings';
import { INVENTORY_FORMS, OpAttempt, codeOf, fieldErrors, itemsOf, messageOf } from './parts-models';
import { CalibrationListRow, CalibrationPointView, CalibrationView, PointInput, calTone, instrumentsOf, pointErrors, pointResult } from './parts-r4-models';
import { p4 } from './parts-r4-strings';

/** Run 15 R6 (FDA-26, FDA-27): a point also carries its tolerance mode, the tolerance as typed and the span (profile sites). */
interface Row extends PointInput { key: string; tolMode: string; tolValue: string; tolSpan: string }
/** Run 15 R6: the view of a record and of a point with the R6 fields (absent on an older server or off-profile). */
type PointR6 = CalibrationPointView & CalibrationPointR6;
type ViewR6 = Omit<CalibrationView, 'points'> & {
  extension?: CalibrationExtensionView | null; correctedByRecordIds?: string[]; pmCycleId?: string | null; outOfTolerance?: boolean | null; statusEventId?: string | null;
  points: PointR6[];
};
let seq = 0;
const blank = (): Row => ({ key: `cp${++seq}`, nominal: '', unit: '', asFound: '', asLeft: '', tolPlus: '', tolMinus: '', tolMode: '', tolValue: '', tolSpan: '' });
const str = (n: number | null | undefined) => (typeof n === 'number' ? String(n) : '');

/**
 * scr-cal-record (/parts/calibration/new?assetId= and /parts/calibration/:id; INV-30; K227-K229): Instrument, Calibration date, Provider,
 * Standard used, Standard certificate reference, Next due, Notes and the readings (Nominal value, Unit, As found, As left, Tolerance plus,
 * Tolerance minus; Add point). "Record calibration" creates a Draft CAL- record (POST), "Save draft" edits it (PUT with rowVersion); the
 * result (Pass, Adjusted, Fail) is the server's. "Approve and seal" (inventory.edit, a person who neither performed nor recorded it; the server
 * refuses 409 approver_is_performer, shown as sent). An approved record is read only, with the corrective work order link and the impact
 * list. Every write carries X-Client-Operation-Id. Never "compliant" or "certified".
 * Run 15 R6 (FDA-24 to FDA-28; spec Pack D R6 4.8 to 4.10): where GET /inventory/calibration/profile?assetId= answers applies true, the form
 * shows what the profile names (record kind, when the work was done with the late reason, the method, the reference standard instrument and its
 * certificate expiry, the environment, the adjusted yes or no, the correction reason) and each point takes a tolerance mode, the tolerance as typed
 * and the span instead of plus and minus. The limits and the formula text of each comparison are the server's, shown read only (never computed
 * here). After an approval the out-of-tolerance outcome links the status change; a profile refusal lists what approval still needs.
 */
@Component({
  selector: 'ww-cal-record',
  imports: [RouterLink, StateBanner, FoodSourceOffers],
  changeDetection: ChangeDetectionStrategy.OnPush,
  preserveWhitespaces: true,
  styles: [`
    .cr-form{min-width:0;max-width:760px}.cr-form .ww-input,.cr-form .ww-select,.cr-form .ww-textarea{width:100%;max-width:100%;box-sizing:border-box}
    .cr-row{display:flex;flex-wrap:wrap;gap:var(--ww-s3)}.cr-row > .ww-field{flex:1 1 180px;min-width:0}
    .cr-point{border:1px solid var(--ww-border);border-radius:8px;padding:var(--ww-s3);margin:0 0 var(--ww-s3);min-width:0}.cr-point legend{font-weight:600}
    .cr-point .cr-row > .ww-field{flex:1 1 120px}
    .cr-acts{display:flex;flex-wrap:wrap;gap:var(--ww-s2);align-items:flex-start;margin-top:var(--ww-s3)}
    .cr-why{font-size:13px;color:var(--ww-mid);margin:4px 0 0;max-width:360px}
    .cr-facts{display:grid;grid-template-columns:repeat(auto-fill,minmax(180px,1fr));gap:var(--ww-s3)}.cr-facts dt{font-size:13px;color:var(--ww-mid)}.cr-facts dd{margin:0;font-weight:600;overflow-wrap:anywhere}
    td{overflow-wrap:anywhere}
    .cr-calc{border-top:1px solid var(--ww-border);padding-top:var(--ww-s2);margin-top:var(--ww-s2);min-width:0}.cr-formula{overflow-wrap:anywhere;white-space:normal;margin:4px 0}
    .cr-ext{min-width:0}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/parts/calibration">{{ cl.title }}</a></li><li aria-current="page">{{ v()?.number ?? s.titleNew }}</li></ol></nav>
    @if (loadError(); as e) {
      @if (e.kind === 'not-found') { <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.notFound }}</h1></div></div> }
      @else { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    } @else if (ready()) {
      <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ v() ? fmtText(s.title, { number: v()!.number }) : s.titleNew }}</h1>
        <p class="ww-sub">{{ s.intro }}</p>
        @if (v(); as r) { <p class="ww-sub">{{ s.states[r.state] ?? r.state }}
          @if (r.result) { <span [class]="'ww-chip ww-chip--' + tone(r.result)">{{ fmtText(s.result, { result: s.results[r.result] ?? r.result }) }}</span> }</p> }</div></div>
      @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ s.failed }}</h2><p>{{ f }}</p></div></div> }
      @if (outcome(); as o) {
        @if (o.outOfTolerance) {
          <div class="ww-banner ww-banner--hold" role="status" data-testid="cal-oot"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span><div><h2>{{ r6.ootTitle }}</h2>
            <p>{{ o.statusEventId ? r6.ootSet : r6.ootAlready }}</p>
            @if (o.statusEventId) { <p><a [routerLink]="['/assets', v()!.assetId, 'timeline']">{{ r6.ootLink }}</a></p> }</div></div>
        } @else { <p class="ww-hint" role="status">{{ r6.withinTitle }}</p> }
      }
      @if (profile().applies) { <p class="ww-hint" data-testid="cal-profile">{{ fmtText(r6.profileLine, { code: profile().profileCode, version: profile().version }) }}</p> }
      @if (sealed()) {
        @let r = v()!;
        <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span><p>{{ s.sealed }}</p></div>
        <dl class="cr-facts">
          <div><dt>{{ s.asset }}</dt><dd><a [routerLink]="['/assets', r.assetId]">{{ assetText(r) }}</a></dd></div>
          <div><dt>{{ s.performedOn }}</dt><dd>{{ r.performedOn }}</dd></div>
          @if (r.performedByName) { <div><dt>{{ s.performedBy }}</dt><dd>{{ r.performedByName }}</dd></div> }
          @if (r.createdByName) { <div><dt>{{ s.recordedBy }}</dt><dd>{{ r.createdByName }}</dd></div> }
          @if (r.approvedByName) { <div><dt>{{ s.approvedBy }}</dt><dd>{{ r.approvedByName }}</dd></div> }
          @if (r.provider) { <div><dt>{{ s.provider }}</dt><dd>{{ r.provider }}</dd></div> }
          @if (certOf(r).date) { <div><dt>{{ c7.certificate.date }}</dt><dd>{{ certOf(r).date }}</dd></div> }
          @if (certOf(r).expiry) { <div><dt>{{ c7.certificate.expiry }}</dt><dd>{{ certOf(r).expiry }}</dd></div> }
          <div><dt>{{ s.standard }}</dt><dd>{{ r.standardUsed }}</dd></div>
          @if (r.standardCertificateRef) { <div><dt>{{ s.standardRef }}</dt><dd>{{ r.standardCertificateRef }}</dd></div> }
          @if (r.nextDue) { <div><dt>{{ s.nextDue }}</dt><dd>{{ r.nextDue }}</dd></div> }
          @if (r.note) { <div><dt>{{ s.note }}</dt><dd>{{ r.note }}</dd></div> }
          @if (r.extension; as x) {
            <div><dt>{{ r6.kind }}</dt><dd>{{ r6.kinds[x.recordKind] ?? x.recordKind }}</dd></div>
            @if (x.occurredAt) { <div><dt>{{ r6.occurredAtShort }}</dt><dd>{{ siteTime(x.occurredAt) }}</dd></div> }
            <div><dt>{{ r6.recordedAt }}</dt><dd>{{ siteTime(r.createdAt) }}</dd></div>
            @if (x.lateEntry) { <div><dt>{{ r6.lateEntry }}</dt><dd>{{ fmtText(r6.lateYes, { reason: x.lateReason ?? c.dash }) }}</dd></div> }
            @if (x.procedureText) { <div><dt>{{ r6.procedureShort }}</dt><dd>{{ x.procedureText }}</dd></div> }
            @if (x.procedureDocumentId && x.procedureDocumentTitle) {
              <div><dt>{{ r6.methodShort }}</dt><dd><a [routerLink]="['/documents', x.procedureDocumentId]">{{ summary(x.procedureDocumentTitle, x.procedureDocumentRevisionNo ?? '') }}</a></dd></div>
            }
            @if (x.standardAssetId) { <div><dt>{{ r6.standardShort }}</dt><dd><a [routerLink]="['/assets', x.standardAssetId]">{{ x.standardAssetTag ?? r6.standardShort }}</a></dd></div> }
            @if (x.standardCertExpiry) { <div><dt>{{ r6.standardCertExpiry }}</dt><dd>{{ x.standardCertExpiry }}</dd></div> }
            @if (x.environmentText) { <div><dt>{{ r6.environmentShort }}</dt><dd>{{ x.environmentText }}</dd></div> }
            @if (x.adjustmentMade !== null && x.adjustmentMade !== undefined) { <div><dt>{{ r6.adjustment }}</dt><dd>{{ x.adjustmentMade ? r6.adjustedYes : r6.adjustedNo }}</dd></div> }
            @if (x.correctionReason) { <div><dt>{{ r6.correctionShort }}</dt><dd>{{ x.correctionReason }}</dd></div> }
            @if (x.sourceWorkOrderId) { <div><dt>{{ r6.sourceWorkOrder }}</dt><dd><a [routerLink]="['/work-orders', x.sourceWorkOrderId]">{{ r6.openJob }}</a></dd></div> }
            @if (r.pmCycleId ?? x.pmCycleId) { <div><dt>{{ r6.pmCycle }}</dt><dd>{{ r6.pmCycleYes }}</dd></div> }
            @if (x.profileCode) { <div><dt>{{ r6.profile }}</dt><dd>{{ x.profileCode }} {{ x.profileVersion ?? '' }}</dd></div> }
          }
        </dl>
        @if (canPackView) {
          <!-- Run 16 R5 (FX16-46, FX16-47): what this approved calibration offers to draft (confirm only) and the records opened from it -->
          <ww-food-source-offers sourceKind="calibration" [sourceId]="r.id" [offers]="offers()" />
        }
        @if (r.correctsRecordId) { <p><a [routerLink]="['/parts/calibration', r.correctsRecordId]">{{ r6.correctsOpen }}</a></p> }
        @if (r.correctedByRecordIds?.length) {
          <h2>{{ r6.correctedBy }}</h2>
          <ul>@for (id of r.correctedByRecordIds!; track id; let n = $index) { <li><a [routerLink]="['/parts/calibration', id]">{{ fmtText(r6.correctedByOne, { n: n + 1 }) }}</a></li> }</ul>
        }
        @if (canCreate && profile().applies) { <p><a [routerLink]="['/parts/calibration/new']" [queryParams]="{ assetId: r.assetId, corrects: r.id }">{{ r6.correct }}</a></p> }
        <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ s.pointsCaption }}</caption>
          <thead><tr><th scope="col">#</th><th scope="col" class="ww-r">{{ s.nominal }}</th><th scope="col">{{ s.unit }}</th><th scope="col" class="ww-r">{{ s.asFound }}</th>
            <th scope="col" class="ww-r">{{ s.asLeft }}</th><th scope="col">{{ s.tolerance }}</th><th scope="col">{{ s.pointResult }}</th></tr></thead>
          <tbody>@for (pt of r.points; track $index; let i = $index) {
            <tr><td>{{ i + 1 }}</td><td class="ww-r ww-num">{{ pt.nominalValue }}</td><td>{{ pt.unit }}</td><td class="ww-r ww-num">{{ pt.asFoundValue }}</td>
              <td class="ww-r ww-num">{{ pt.asLeftValue ?? c.dash }}</td><td>{{ tolText(pt) }}</td><td>{{ pointWord(pt) }}</td></tr>
          }</tbody></table></div>
        @for (pt of r.points; track $index; let i = $index) {
          @if (pt.foundFormulaText || pt.leftFormulaText) {
            <section class="cr-calc" [attr.aria-label]="fmtText(s.point, { n: i + 1 })"><h3>{{ fmtText(s.point, { n: i + 1 }) }}: {{ r6.formula }}</h3>
              <dl class="cr-facts">
                @if (pt.foundLimit !== null && pt.foundLimit !== undefined) { <div><dt>{{ r6.foundLimit }}</dt><dd class="ww-num">{{ pt.foundLimit }}</dd></div> }
                @if (pt.leftLimit !== null && pt.leftLimit !== undefined) { <div><dt>{{ r6.leftLimit }}</dt><dd class="ww-num">{{ pt.leftLimit }}</dd></div> }
              </dl>
              @if (pt.foundFormulaText) { <p class="ww-mono cr-formula">{{ fmtText(r6.foundFormula, { text: pt.foundFormulaText }) }}</p> }
              @if (pt.leftFormulaText) { <p class="ww-mono cr-formula">{{ fmtText(r6.leftFormula, { text: pt.leftFormulaText }) }}</p> }
            </section>
          }
        }
        @if (hasFormula()) { <p class="ww-hint">{{ r6.computedBy }}</p> }
        @if (r.followUpWorkOrderId) {
          <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span><div><h2>{{ s.followUp }}</h2><p>{{ s.followUpBody }}</p>
            <p><a [routerLink]="['/work-orders', r.followUpWorkOrderId]">{{ fmtText(s.openOrder, { number: r.followUpWorkOrderNumber ?? s.followUp }) }}</a></p></div></div>
        }
        @if (r.impactedWorkOrders) {
          <h2>{{ s.impact }}</h2>
          @if (r.impactNote) { <p class="ww-hint">{{ r.impactNote }}</p> }
          @if (r.impactedWorkOrders.length) {
            <ul>@for (o of r.impactedWorkOrders; track o.id) { <li><a class="ww-mono" [routerLink]="['/work-orders', o.id]">{{ o.number }}</a> {{ o.title }}@if (o.closedAt) { , {{ s.closed }} {{ o.closedAt.slice(0, 10) }} }</li> }</ul>
          } @else { <p class="ww-muted">{{ s.impactNone }}</p> }
        }
      } @else {
        <form class="ww-form cr-form" [attr.data-ww-form]="key" [attr.aria-label]="s.formLabel" (submit)="$event.preventDefault(); save()" novalidate>
          @let e = errs();
          <div class="cr-row">
            <div class="ww-field" [class.is-invalid]="!!e['assetId']"><label for="cr-asset">{{ s.asset }} <span class="ww-req">{{ c.req }}</span></label>
              <select class="ww-select" id="cr-asset" name="assetId" [disabled]="!!v()" (change)="pickAsset($any($event.target).value)"
                [attr.aria-invalid]="e['assetId'] ? 'true' : null" [attr.aria-describedby]="e['assetId'] ? 'cr-asset-e' : null">
                <option value="" [selected]="!assetId()">{{ s.chooseAsset }}</option>
                @for (a of instruments(); track a.assetId) { <option [value]="a.assetId" [selected]="assetId() === a.assetId">{{ a.label }}</option> }
              </select>
              @if (e['assetId']) { <span class="ww-error" id="cr-asset-e">{{ e['assetId'] }}</span> }</div>
            @if (!needs().occurredAt) {
            <div class="ww-field" [class.is-invalid]="!!e['performedOn']"><label for="cr-on">{{ s.performedOn }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input" id="cr-on" name="performedOn" type="date" [value]="f()['performedOn'] ?? ''" (input)="set('performedOn', $any($event.target).value)" (change)="set('performedOn', $any($event.target).value)"
                [attr.aria-invalid]="e['performedOn'] ? 'true' : null" [attr.aria-describedby]="e['performedOn'] ? 'cr-on-e' : null">
              @if (e['performedOn']) { <span class="ww-error" id="cr-on-e">{{ e['performedOn'] }}</span> }</div>
            }
          </div>
          @if (profile().applies) {
            @let x = ext();
            @let q = needs();
            <fieldset class="ww-fieldset cr-ext"><legend>{{ r6.profileFields }}</legend>
              <div class="cr-row">
                <div class="ww-field" [class.is-invalid]="!!e['ext.recordKind']"><label for="cr-kind">{{ r6.kind }} <span class="ww-req">{{ c.req }}</span></label>
                  <select class="ww-select" id="cr-kind" name="recordKind" [disabled]="!!v()" (change)="setExt('recordKind', $any($event.target).value)"
                    [attr.aria-invalid]="e['ext.recordKind'] ? 'true' : null" [attr.aria-describedby]="e['ext.recordKind'] ? 'cr-kind-e' : null">
                    @for (k of profile().kinds; track k) { <option [value]="k" [selected]="x.recordKind === k">{{ r6.kinds[k] ?? k }}</option> }
                  </select>
                  @if (e['ext.recordKind']) { <span class="ww-error" id="cr-kind-e">{{ e['ext.recordKind'] }}</span> }</div>
                <div class="ww-field" [class.is-invalid]="!!e['ext.occurredAt']"><label for="cr-at">{{ fmtText(r6.occurredAt, { zone: zone() }) }} <span class="ww-req">{{ q.occurredAt ? c.req : c.opt }}</span></label>
                  <input class="ww-input" id="cr-at" name="occurredAt" type="datetime-local" [value]="x.occurredAt ?? ''" (input)="setExt('occurredAt', $any($event.target).value)" (change)="setExt('occurredAt', $any($event.target).value)"
                    [attr.aria-invalid]="e['ext.occurredAt'] ? 'true' : null" [attr.aria-describedby]="e['ext.occurredAt'] ? 'cr-at-h cr-at-e' : 'cr-at-h'">
                  <span class="ww-hint" id="cr-at-h">{{ r6.occurredHint }}</span>
                  @if (e['ext.occurredAt']) { <span class="ww-error" id="cr-at-e">{{ e['ext.occurredAt'] }}</span> }</div>
              </div>
              <div class="ww-field" [class.is-invalid]="!!e['ext.lateReason']"><label for="cr-late">{{ r6.lateReason }} <span class="ww-req">{{ c.opt }}</span></label>
                <textarea class="ww-textarea" id="cr-late" name="lateReason" rows="2" maxlength="500" [value]="x.lateReason ?? ''" (input)="setExt('lateReason', $any($event.target).value)"
                  [attr.aria-invalid]="e['ext.lateReason'] ? 'true' : null" [attr.aria-describedby]="e['ext.lateReason'] ? 'cr-late-h cr-late-e' : 'cr-late-h'"></textarea>
                <span class="ww-hint" id="cr-late-h">{{ r6.lateHint }}</span>
                @if (e['ext.lateReason']) { <span class="ww-error" id="cr-late-e">{{ e['ext.lateReason'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="!!e['ext.procedureText']"><label for="cr-proc">{{ r6.procedure }} <span class="ww-req">{{ q.procedure ? c.req : c.opt }}</span></label>
                <input class="ww-input" id="cr-proc" name="procedureText" maxlength="300" [value]="x.procedureText ?? ''" (input)="setExt('procedureText', $any($event.target).value)"
                  [attr.aria-invalid]="e['ext.procedureText'] ? 'true' : null" [attr.aria-describedby]="e['ext.procedureText'] ? 'cr-proc-h cr-proc-e' : 'cr-proc-h'">
                <span class="ww-hint" id="cr-proc-h">{{ r6.procedureHint }}</span>
                @if (e['ext.procedureText']) { <span class="ww-error" id="cr-proc-e">{{ e['ext.procedureText'] }}</span> }</div>
              <!-- Run 16 R5 (FX16-44): the method document revision; lazy (searched on Enter or leaving the field), approved revisions only -->
              <div class="cr-row">
                <div class="ww-field" [class.is-invalid]="!!e['ext.procedureDocumentRevisionId']"><label for="cr-mdoc-q">{{ r6.methodDocument }} <span class="ww-req">{{ c.opt }}</span></label>
                  <input class="ww-input" id="cr-mdoc-q" name="methodDocumentQuery" type="search" maxlength="200" [value]="docQuery()" (change)="searchDocs($any($event.target).value)"
                    [attr.aria-invalid]="e['ext.procedureDocumentRevisionId'] ? 'true' : null"
                    [attr.aria-describedby]="e['ext.procedureDocumentRevisionId'] ? 'cr-mdoc-h cr-mdoc-e' : 'cr-mdoc-h'">
                  <span class="ww-hint" id="cr-mdoc-h">{{ r6.methodDocumentHint }}</span>
                  <!-- OR26: a stored revision is always shown with Clear, even one this person can no longer see (no title is sent for it) -->
                  @if (x.procedureDocumentRevisionId) { <span class="ww-hint" data-testid="cal-method-chosen">{{ fmtText(r6.methodChosen, { line: methodLine() ?? r6.methodHidden }) }}
                    <button type="button" class="ww-btn ww-btn-sm" (click)="clearMethod()">{{ r6.methodClear }}</button></span> }
                  @if (docsSearched() && !docs().length) { <span class="ww-hint" role="status">{{ r6.methodDocumentNone }}</span> }
                  @if (e['ext.procedureDocumentRevisionId']) { <span class="ww-error" id="cr-mdoc-e">{{ e['ext.procedureDocumentRevisionId'] }}</span> }</div>
                @if (docs().length) {
                  <div class="ww-field"><label for="cr-mdoc">{{ r6.methodDocumentChoose }}</label>
                    <select class="ww-select" id="cr-mdoc" name="methodDocumentId" (change)="pickDoc($any($event.target).value)">
                      <option value="">{{ r6.methodDocumentChoose }}</option>
                      @for (d of docs(); track d.id) { <option [value]="d.id" [selected]="docId() === d.id">{{ d.title }}</option> }
                    </select></div>
                }
                @if (docId()) {
                  <div class="ww-field"><label for="cr-mrev">{{ r6.methodRevision }}</label>
                    <select class="ww-select" id="cr-mrev" name="procedureDocumentRevisionId" (change)="pickRev($any($event.target).value)">
                      <option value="">{{ r6.methodRevisionChoose }}</option>
                      @for (rv of revs(); track rv.id) { <option [value]="rv.id" [selected]="x.procedureDocumentRevisionId === rv.id">{{ summary(docTitle(), rv.revisionNo) }}</option> }
                    </select>
                    @if (!revs().length) { <span class="ww-hint" role="status">{{ r6.methodRevisionNone }}</span> }</div>
                }
              </div>
              <div class="cr-row">
                <div class="ww-field" [class.is-invalid]="!!e['ext.standardAssetId']"><label for="cr-stda">{{ r6.standardAsset }} <span class="ww-req">{{ q.standard ? c.req : c.opt }}</span></label>
                  <select class="ww-select" id="cr-stda" name="standardAssetId" (change)="setExt('standardAssetId', $any($event.target).value)"
                    [attr.aria-invalid]="e['ext.standardAssetId'] ? 'true' : null" [attr.aria-describedby]="e['ext.standardAssetId'] ? 'cr-stda-e' : null">
                    <option value="" [selected]="!x.standardAssetId">{{ r6.chooseStandard }}</option>
                    @for (a of standards(); track a.assetId) { <option [value]="a.assetId" [selected]="x.standardAssetId === a.assetId">{{ a.label }}</option> }
                  </select>
                  @if (e['ext.standardAssetId']) { <span class="ww-error" id="cr-stda-e">{{ e['ext.standardAssetId'] }}</span> }</div>
                <div class="ww-field" [class.is-invalid]="!!e['ext.standardCertExpiry']"><label for="cr-stdx">{{ r6.standardCertExpiry }} <span class="ww-req">{{ c.opt }}</span></label>
                  <input class="ww-input" id="cr-stdx" name="standardCertExpiry" type="date" [value]="x.standardCertExpiry ?? ''" (input)="setExt('standardCertExpiry', $any($event.target).value)" (change)="setExt('standardCertExpiry', $any($event.target).value)"
                    [attr.aria-invalid]="e['ext.standardCertExpiry'] ? 'true' : null" [attr.aria-describedby]="e['ext.standardCertExpiry'] ? 'cr-stdx-e' : null">
                  @if (e['ext.standardCertExpiry']) { <span class="ww-error" id="cr-stdx-e">{{ e['ext.standardCertExpiry'] }}</span> }</div>
              </div>
              <div class="ww-field" [class.is-invalid]="!!e['ext.environmentText']"><label for="cr-env">{{ r6.environment }} <span class="ww-req">{{ q.environment ? c.req : c.opt }}</span></label>
                <input class="ww-input" id="cr-env" name="environmentText" maxlength="300" [value]="x.environmentText ?? ''" (input)="setExt('environmentText', $any($event.target).value)"
                  [attr.aria-invalid]="e['ext.environmentText'] ? 'true' : null" [attr.aria-describedby]="e['ext.environmentText'] ? 'cr-env-e' : null">
                @if (e['ext.environmentText']) { <span class="ww-error" id="cr-env-e">{{ e['ext.environmentText'] }}</span> }</div>
              @if (x.recordKind === 'calibration') {
                <fieldset class="ww-fieldset" [class.is-invalid]="!!e['ext.adjustmentMade']" [attr.aria-describedby]="e['ext.adjustmentMade'] ? 'cr-adj-e' : null">
                  <legend>{{ r6.adjustment }} <span class="ww-req">{{ q.adjustment ? c.req : c.opt }}</span></legend>
                  <div class="ww-radio"><input type="radio" id="cr-adj-yes" name="adjustmentMade" value="yes" [checked]="x.adjustmentMade === 'yes'" (change)="setExt('adjustmentMade', 'yes')" />
                    <label for="cr-adj-yes">{{ r6.adjustedYes }}</label></div>
                  <div class="ww-radio"><input type="radio" id="cr-adj-no" name="adjustmentMade" value="no" [checked]="x.adjustmentMade === 'no'" (change)="setExt('adjustmentMade', 'no')" />
                    <label for="cr-adj-no">{{ r6.adjustedNo }}</label></div>
                  @if (e['ext.adjustmentMade']) { <span class="ww-error" id="cr-adj-e">{{ e['ext.adjustmentMade'] }}</span> }
                </fieldset>
              }
              @if (corrects()) {
                <p class="ww-hint">{{ r6.correctsHint }} <a [routerLink]="['/parts/calibration', corrects()]">{{ r6.correctsOpen }}</a></p>
                <div class="ww-field" [class.is-invalid]="!!e['ext.correctionReason']"><label for="cr-corr">{{ r6.correctionReason }} <span class="ww-req">{{ c.req }}</span></label>
                  <textarea class="ww-textarea" id="cr-corr" name="correctionReason" rows="2" maxlength="500" [value]="x.correctionReason ?? ''" (input)="setExt('correctionReason', $any($event.target).value)"
                    [attr.aria-invalid]="e['ext.correctionReason'] ? 'true' : null" [attr.aria-describedby]="e['ext.correctionReason'] ? 'cr-corr-e' : null"></textarea>
                  @if (e['ext.correctionReason']) { <span class="ww-error" id="cr-corr-e">{{ e['ext.correctionReason'] }}</span> }</div>
              }
            </fieldset>
          }
          <div class="cr-row">
            <div class="ww-field"><label for="cr-prov">{{ s.provider }} <span class="ww-req">{{ c.opt }}</span></label>
              <input class="ww-input" id="cr-prov" name="provider" maxlength="120" [value]="f()['provider'] ?? ''" (input)="set('provider', $any($event.target).value)" aria-describedby="cr-prov-h">
              <span class="ww-hint" id="cr-prov-h">{{ s.providerHint }}</span></div>
            <div class="ww-field" [class.is-invalid]="!!e['standardUsed']"><label for="cr-std">{{ s.standard }} <span class="ww-req">{{ standardTextNeeded() ? c.req : c.opt }}</span></label>
              <input class="ww-input" id="cr-std" name="standardUsed" maxlength="200" [value]="f()['standardUsed'] ?? ''" (input)="set('standardUsed', $any($event.target).value)"
                [attr.aria-invalid]="e['standardUsed'] ? 'true' : null" [attr.aria-describedby]="e['standardUsed'] ? 'cr-std-e' : (profile().applies ? 'cr-std-h' : null)">
              @if (profile().applies) { <span class="ww-hint" id="cr-std-h">{{ r6.standardUsedHint }}</span> }
              @if (e['standardUsed']) { <span class="ww-error" id="cr-std-e">{{ e['standardUsed'] }}</span> }</div>
          </div>
          <!-- Run 15 R7 (FDA-32): the vendor certificate's date and expiry (a vendor record at a profile site needs both at approval) -->
          <fieldset class="ww-fieldset"><legend>{{ c7.certificate.legend }}</legend>
            <p class="ww-hint" id="cr-cert-h">{{ c7.certificate.hint }}</p>
            <div class="cr-row">
              <div class="ww-field"><label for="cr-cert-date">{{ c7.certificate.date }} <span class="ww-req">{{ c.opt }}</span></label>
                <input class="ww-input" id="cr-cert-date" name="certificateDate" type="date" [value]="certDate()" (input)="setCert('date', $any($event.target).value)"
                  (change)="setCert('date', $any($event.target).value)" aria-describedby="cr-cert-h"></div>
              <div class="ww-field" [class.is-invalid]="!!e['certificateExpiry']"><label for="cr-cert-exp">{{ c7.certificate.expiry }} <span class="ww-req">{{ c.opt }}</span></label>
                <input class="ww-input" id="cr-cert-exp" name="certificateExpiry" type="date" [value]="certExpiry()" (input)="setCert('expiry', $any($event.target).value)"
                  (change)="setCert('expiry', $any($event.target).value)" [attr.aria-invalid]="e['certificateExpiry'] ? 'true' : null"
                  [attr.aria-describedby]="e['certificateExpiry'] ? 'cr-cert-exp-e cr-cert-h' : 'cr-cert-h'">
                @if (e['certificateExpiry']) { <span class="ww-error" id="cr-cert-exp-e">{{ e['certificateExpiry'] }}</span> }</div>
            </div>
          </fieldset>
          <div class="cr-row">
            <div class="ww-field"><label for="cr-ref">{{ s.standardRef }} <span class="ww-req">{{ c.opt }}</span></label>
              <input class="ww-input" id="cr-ref" name="standardCertificateRef" maxlength="120" [value]="f()['standardCertificateRef'] ?? ''" (input)="set('standardCertificateRef', $any($event.target).value)"></div>
            <div class="ww-field" [class.is-invalid]="!!e['nextDue']"><label for="cr-due">{{ s.nextDue }} <span class="ww-req">{{ c.opt }}</span></label>
              <input class="ww-input" id="cr-due" name="nextDue" type="date" [value]="f()['nextDue'] ?? ''" (input)="set('nextDue', $any($event.target).value)" (change)="set('nextDue', $any($event.target).value)"
                [attr.aria-invalid]="e['nextDue'] ? 'true' : null" [attr.aria-describedby]="e['nextDue'] ? 'cr-due-e cr-due-h' : 'cr-due-h'">
              <span class="ww-hint" id="cr-due-h">{{ s.nextDueHint }}</span>
              @if (e['nextDue']) { <span class="ww-error" id="cr-due-e">{{ e['nextDue'] }}</span> }</div>
          </div>
          <h2>{{ s.points }}</h2>
          @if (e['points']) { <p class="ww-error" role="alert">{{ e['points'] }}</p> }
          @for (p of points(); track p.key; let i = $index) {
            <fieldset class="cr-point"><legend>{{ fmtText(s.point, { n: i + 1 }) }}@if (resultOf(i); as rw) { <span class="ww-hint"> {{ rw }}</span> }</legend>
              <div class="cr-row">
                @for (fd of shownFields(); track fd.key) {
                  <div class="ww-field" [class.is-invalid]="!!e[p.key + '.' + fd.key]"><label [for]="'cr-' + fd.key + '-' + p.key">{{ fmtText(s.field, { field: fd.label, n: i + 1 }) }} <span class="ww-req">{{ fd.key === 'asLeft' && !needs().asLeft ? c.opt : c.req }}</span></label>
                    <input class="ww-input" [class.ww-num]="fd.key !== 'unit'" [id]="'cr-' + fd.key + '-' + p.key" [name]="fd.key" [attr.inputmode]="fd.key === 'unit' ? null : 'decimal'" maxlength="40"
                      [value]="p[fd.key]" (input)="setPoint(p.key, fd.key, $any($event.target).value)"
                      [attr.aria-invalid]="e[p.key + '.' + fd.key] ? 'true' : null" [attr.aria-describedby]="e[p.key + '.' + fd.key] ? 'cr-' + fd.key + '-e-' + p.key : null">
                    @if (e[p.key + '.' + fd.key]) { <span class="ww-error" [id]="'cr-' + fd.key + '-e-' + p.key">{{ e[p.key + '.' + fd.key] }}</span> }</div>
                }
              </div>
              @if (profile().applies) {
                <div class="cr-row">
                  <div class="ww-field" [class.is-invalid]="!!e[p.key + '.tolMode']"><label [for]="'cr-tolMode-' + p.key">{{ fmtText(s.field, { field: r6.toleranceMode, n: i + 1 }) }} <span class="ww-req">{{ c.req }}</span></label>
                    <select class="ww-select" [id]="'cr-tolMode-' + p.key" name="toleranceMode" (change)="setPointR6(p.key, 'tolMode', $any($event.target).value)"
                      [attr.aria-invalid]="e[p.key + '.tolMode'] ? 'true' : null" [attr.aria-describedby]="e[p.key + '.tolMode'] ? 'cr-tolMode-e-' + p.key : null">
                      <option value="" [selected]="!p.tolMode">{{ r6.chooseMode }}</option>
                      @for (md of profile().toleranceModes; track md) { <option [value]="md" [selected]="p.tolMode === md">{{ r6.modes[md] ?? md }}</option> }
                    </select>
                    @if (e[p.key + '.tolMode']) { <span class="ww-error" [id]="'cr-tolMode-e-' + p.key">{{ e[p.key + '.tolMode'] }}</span> }</div>
                  <div class="ww-field" [class.is-invalid]="!!e[p.key + '.tolValue']"><label [for]="'cr-tolValue-' + p.key">{{ fmtText(s.field, { field: tolLabel(p), n: i + 1 }) }} <span class="ww-req">{{ c.req }}</span></label>
                    <input class="ww-input ww-num" [id]="'cr-tolValue-' + p.key" name="toleranceValue" inputmode="decimal" maxlength="40" [value]="p.tolValue" (input)="setPointR6(p.key, 'tolValue', $any($event.target).value)"
                      [attr.aria-invalid]="e[p.key + '.tolValue'] ? 'true' : null" [attr.aria-describedby]="e[p.key + '.tolValue'] ? 'cr-tolValue-e-' + p.key : null">
                    @if (e[p.key + '.tolValue']) { <span class="ww-error" [id]="'cr-tolValue-e-' + p.key">{{ e[p.key + '.tolValue'] }}</span> }</div>
                  @if (p.tolMode === 'percent_of_span') {
                    <div class="ww-field" [class.is-invalid]="!!e[p.key + '.tolSpan']"><label [for]="'cr-tolSpan-' + p.key">{{ fmtText(s.field, { field: r6.span, n: i + 1 }) }} <span class="ww-req">{{ c.req }}</span></label>
                      <input class="ww-input ww-num" [id]="'cr-tolSpan-' + p.key" name="span" inputmode="decimal" maxlength="40" [value]="p.tolSpan" (input)="setPointR6(p.key, 'tolSpan', $any($event.target).value)"
                        [attr.aria-invalid]="e[p.key + '.tolSpan'] ? 'true' : null" [attr.aria-describedby]="e[p.key + '.tolSpan'] ? 'cr-tolSpan-e-' + p.key : null">
                      @if (e[p.key + '.tolSpan']) { <span class="ww-error" [id]="'cr-tolSpan-e-' + p.key">{{ e[p.key + '.tolSpan'] }}</span> }</div>
                  }
                </div>
              }
              @if (savedPoint(i); as sp) {
                @if (sp.foundFormulaText || sp.leftFormulaText) {
                  <div class="cr-calc" [attr.data-point-calc]="i + 1">
                    <p class="ww-hint">{{ r6.computedBy }}</p>
                    @if (sp.foundLimit !== null && sp.foundLimit !== undefined) { <p>{{ r6.foundLimit }}: <span class="ww-num">{{ sp.foundLimit }}</span></p> }
                    @if (sp.leftLimit !== null && sp.leftLimit !== undefined) { <p>{{ r6.leftLimit }}: <span class="ww-num">{{ sp.leftLimit }}</span></p> }
                    @if (sp.foundFormulaText) { <p class="ww-mono cr-formula">{{ fmtText(r6.foundFormula, { text: sp.foundFormulaText }) }}</p> }
                    @if (sp.leftFormulaText) { <p class="ww-mono cr-formula">{{ fmtText(r6.leftFormula, { text: sp.leftFormulaText }) }}</p> }
                  </div>
                }
              }
              @if (points().length > 1) { <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="fmtText(s.removePoint, { n: i + 1 })" (click)="removePoint(p.key)">{{ removeWord }}</button> }
            </fieldset>
          }
          <button type="button" class="ww-btn" id="cr-add" (click)="addPoint()">{{ s.addPoint }}</button>
          <div class="ww-field"><label for="cr-note">{{ s.note }} <span class="ww-req">{{ c.opt }}</span></label>
            <textarea class="ww-textarea" id="cr-note" name="note" rows="2" maxlength="1000" [value]="f()['note'] ?? ''" (input)="set('note', $any($event.target).value)"></textarea></div>
          <div class="cr-acts">
            @if (!v() || v()!.allowedActions.includes('edit')) { <button type="submit" class="ww-btn" [class.ww-btn--primary]="!v()" [disabled]="busy()">{{ v() ? s.saveDraft : s.record }}</button> }
            @if (v(); as r) {
              <div><button type="button" class="ww-btn ww-btn--primary" [disabled]="busy() || !!approveWhy()" [attr.aria-describedby]="approveWhy() ? 'cr-why' : null" (click)="approve()">{{ s.approve }}</button>
                @if (approveWhy(); as w) { <p class="cr-why" id="cr-why">{{ w }}</p> }</div>
            }
            <a class="ww-btn" routerLink="/parts/calibration">{{ c.cancel }}</a>
          </div>
        </form>
      }
    } @else { <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ c.loading }}</div></div> }
  `,
})
export class CalRecord implements OnInit {
  readonly s = p4.record;
  readonly cl = p4.calibration;
  readonly c = p4.common;
  readonly key = INVENTORY_FORMS.calibration;
  readonly removeWord = p4.counts.remove;
  readonly fields: { key: keyof PointInput; label: string }[] = [
    { key: 'nominal', label: p4.record.nominal }, { key: 'unit', label: p4.record.unit }, { key: 'asFound', label: p4.record.asFound }, { key: 'asLeft', label: p4.record.asLeft },
    { key: 'tolPlus', label: p4.record.tolPlus }, { key: 'tolMinus', label: p4.record.tolMinus },
  ];
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly router = inject(Router);
  private readonly toast = inject(Toast);
  private readonly dirty = inject(DirtyTracker);
  private readonly title = inject(Title);
  private readonly route = inject(ActivatedRoute);
  private readonly session = inject(Session);
  private readonly id = this.route.snapshot.paramMap.get('id');
  readonly canApprove = this.session.can('inventory.edit');
  private readonly attempt = new OpAttempt();

  readonly v = signal<ViewR6 | null>(null);
  readonly ready = signal(false);
  readonly loadError = signal<ApiError | null>(null);
  readonly failure = signal<string | null>(null);
  readonly errs = signal<Record<string, string>>({});
  readonly busy = signal(false);
  readonly instruments = signal<{ assetId: string; label: string }[]>([]);
  readonly assetId = signal('');
  readonly f = signal<Record<string, string>>({});
  readonly points = signal<Row[]>([blank()]);
  /** The server's refusal of an approve by the performer or recorder, shown next to the button once known. */
  readonly refused = signal<string | null>(null);

  // ------------------------------------------------------------------ Run 15 R6 (FDA-24 to FDA-28)
  readonly r6 = cal6.record;
  readonly canCreate = this.session.can('inventory.create');
  /** The calibration profile at the instrument's site (applies false: the form is as before). */
  readonly profile = signal<CalibrationProfile>(NO_PROFILE);
  readonly ext = signal<ExtForm>({ recordKind: 'calibration' });
  /** The site time zone of the instrument (the occurred-at is read in it). */
  readonly zone = signal('UTC');
  /** The record a new record corrects (?corrects= or the draft's correctsRecordId). */
  readonly corrects = signal<string | null>(null);
  /** The approve answer's out-of-tolerance outcome (FDA-28), shown once after the approval. */
  readonly outcome = signal<{ outOfTolerance: boolean; statusEventId: string | null } | null>(null);
  private readonly siteOf = new Map<string, string>();
  private profileSeq = 0;
  readonly needs = computed(() => (this.profile().applies ? requiredOf(this.profile(), this.ext().recordKind) : { occurredAt: false, procedure: false, standard: false, adjustment: false, asLeft: false, environment: false }));
  readonly shownFields = computed(() => (this.profile().applies ? this.fields.filter((x) => x.key !== 'tolPlus' && x.key !== 'tolMinus') : this.fields));
  readonly standards = computed(() => this.instruments().filter((x) => x.assetId !== this.assetId()));
  readonly standardTextNeeded = computed(() => !(this.profile().applies && this.ext().standardAssetId));
  readonly hasFormula = computed(() => (this.v()?.points ?? []).some((p) => !!(p.foundFormulaText || p.leftFormulaText)));

  readonly sealed = computed(() => this.v()?.state === 'approved');

  // ------------------------------------------------------------------ Run 16 R5 (FX16-44): the method document revision picker
  readonly docQuery = signal('');
  readonly docs = signal<{ id: string; title: string }[]>([]);
  readonly docsSearched = signal(false);
  readonly docId = signal('');
  readonly docTitle = signal('');
  readonly revs = signal<{ id: string; revisionNo: number }[]>([]);
  /** The stored revision's line from the view (title and number), kept until the person picks another. */
  private readonly storedMethod = signal<{ id: string; line: string } | null>(null);
  private docSeq = 0;
  summary = (title: string, n: number | string) => revisionSummary(title, n);
  readonly methodLine = computed(() => {
    const id = this.ext().procedureDocumentRevisionId;
    if (!id) return null;
    const picked = this.revs().find((r) => r.id === id);
    if (picked) return revisionSummary(this.docTitle(), picked.revisionNo);
    const stored = this.storedMethod();
    return stored && stored.id === id ? stored.line : null;
  });

  async searchDocs(q: string): Promise<void> {
    const term = q.trim();
    this.docQuery.set(q);
    const mine = ++this.docSeq;
    if (!term) {
      this.docs.set([]);
      this.docsSearched.set(false);
      return;
    }
    try {
      const b = await this.api.get<unknown>('/documents', { q: term });
      if (mine !== this.docSeq) return;
      this.docs.set(itemsOf<{ id: string; title: string }>(b).map((d) => ({ id: d.id, title: d.title })));
    } catch {
      if (mine === this.docSeq) this.docs.set([]);
    }
    if (mine === this.docSeq) this.docsSearched.set(true);
  }

  async pickDoc(id: string): Promise<void> {
    this.docId.set(id);
    this.revs.set([]);
    // OR27: another document drops the revision chosen from the previous one (a revision of another document is never sent)
    if (this.ext().procedureDocumentRevisionId) this.setExt('procedureDocumentRevisionId', '');
    const mine = ++this.docSeq;
    if (!id) return;
    try {
      const d = await this.api.get<{ title?: string }>(`/documents/${id}`);
      if (mine !== this.docSeq) return;
      this.docTitle.set(d?.title ?? this.docs().find((x) => x.id === id)?.title ?? '');
      this.revs.set(approvedRevisions(d));
    } catch {
      if (mine === this.docSeq) this.revs.set([]);
    }
  }

  pickRev(id: string): void {
    this.setExt('procedureDocumentRevisionId', id);
  }

  clearMethod(): void {
    this.setExt('procedureDocumentRevisionId', '');
  }

  // ------------------------------------------------------------------ Run 16 R5 (FX16-46, FX16-47): the approved calibration's offers
  readonly canPackView = this.session.can('pack_records.view');
  readonly offers = signal<SourceOffer[]>([]);
  private offersFor: string | null = null;

  private loadOffers(r: ViewR6): void {
    if (r.state !== 'approved' || !this.canPackView || this.offersFor === r.id) return;
    this.offersFor = r.id;
    void this.api.get<unknown>('/pack-records/offers', { kind: 'calibration', id: r.id }).then(
      (b) => this.offers.set(itemsOf<SourceOffer>(b).filter((o) => !!o?.recordTypeCode)),
      () => this.offers.set([]), // a 404 or another refusal: no offers; the record still shows
    );
  }
  readonly approveWhy = computed(() => {
    const r = this.v();
    if (!r) return null;
    if (!this.canApprove) return this.s.approveWhy;
    // the server lists approve only for an inventory.edit holder who neither recorded nor performed the calibration (K228)
    if (!r.allowedActions.includes('approve')) return this.s.reasons['approver_is_performer'];
    return this.refused();
  });

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    void this.api.get<unknown>('/inventory/calibration').then((b) => {
      const rows = itemsOf<CalibrationListRow>(b);
      for (const r of rows) this.siteOf.set(r.assetId, r.siteId);
      this.instruments.set(this.merge(instrumentsOf(rows)));
      if (!this.v() && this.assetId()) this.zoneFor(this.assetId(), null);
    }, () => undefined);
    void this.load();
  }

  /** Run 15 R6: the instrument changed: its site's time zone and the calibration profile there (applies false when none or not readable). */
  pickAsset(id: string): void {
    this.assetId.set(id);
    this.zoneFor(id, null);
    void this.loadProfile(id);
  }

  private zoneFor(assetId: string, siteId: string | null): void {
    const site = siteId ?? this.siteOf.get(assetId) ?? null;
    const z = this.session.me()?.sites?.find((x) => x.id === site)?.timeZone;
    if (z) this.zone.set(z);
  }

  private async loadProfile(assetId: string): Promise<void> {
    const mine = ++this.profileSeq;
    if (!assetId) {
      this.profile.set(NO_PROFILE);
      return;
    }
    try {
      const p = profileOf(await this.api.get<unknown>('/inventory/calibration/profile', { assetId }));
      if (mine !== this.profileSeq) return;
      this.profile.set(p);
      if (p.applies && !p.kinds.includes(this.ext().recordKind) && p.kinds.length) this.ext.set({ ...this.ext(), recordKind: p.kinds[0] });
    } catch {
      if (mine === this.profileSeq) this.profile.set(NO_PROFILE); // the server still enforces what approval needs
    }
  }

  setExt(k: keyof ExtForm, value: string): void {
    this.ext.set({ ...this.ext(), [k]: value });
    const ek = 'ext.' + k;
    if (ek in this.errs()) {
      const next = { ...this.errs() };
      delete next[ek];
      this.errs.set(next);
    }
  }

  setPointR6(key: string, field: 'tolMode' | 'tolValue' | 'tolSpan', value: string): void {
    this.points.set(this.points().map((p) => (p.key === key ? { ...p, [field]: value } : p)));
  }

  /** The value label of a point by its mode (a percentage, or the unit of the point). */
  tolLabel(p: Row): string {
    return p.tolMode && p.tolMode !== 'absolute' ? `${this.r6.toleranceValue} (%)` : `${this.r6.toleranceValue}${p.unit.trim() ? ` (${p.unit.trim()})` : ''}`;
  }

  /** The saved point at this position (its limits and formula text, read only). */
  savedPoint(i: number): PointR6 | null {
    return this.v()?.points?.[i] ?? null;
  }

  tolText = (pt: PointR6) => toleranceText(pt);
  siteTime = (iso: string | null | undefined) => (iso ? `${localInZone(Date.parse(iso), this.zone()).replace('T', ' ')} (${this.zone()})` : this.c.dash);

  /** The list's instruments plus any already offered (the linked asset), one per asset. */
  private merge(list: { assetId: string; label: string }[]): { assetId: string; label: string }[] {
    const seen = new Set(list.map((x) => x.assetId));
    return [...list, ...this.instruments().filter((x) => !seen.has(x.assetId))];
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    if (!this.id) {
      const q = this.route.snapshot.queryParamMap;
      const a = q.get('assetId');
      // Run 15 R6 (FDA-25, FDA-26): a correction names the record it corrects; the calibration job and its method come from the work order link
      this.corrects.set(q.get('corrects'));
      this.ext.set({ ...this.ext(), procedureText: q.get('procedureText') ?? '', sourceWorkOrderId: q.get('sourceWorkOrderId') ?? '' });
      if (a) {
        this.pickAsset(a);
        // the instrument of the link is offered even before the list answers
        void this.api.get<{ id: string; tag: string; name: string; siteTimeZone?: string }>(`/assets/${a}`).then((x) => {
          if (x.siteTimeZone) this.zone.set(x.siteTimeZone);
          if (!this.instruments().some((i) => i.assetId === x.id)) this.instruments.set([...this.instruments(), { assetId: x.id, label: `${x.tag} ${x.name}`.trim() }]);
        }, () => undefined);
      }
      this.ready.set(true);
      return;
    }
    try {
      this.show(await this.api.get<ViewR6>(`/inventory/calibration/${this.id}`));
      this.ready.set(true);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.loadError.set(x);
    }
  }

  private show(r: ViewR6): void {
    const first = this.v()?.id !== r.id;
    this.v.set(r);
    this.title.setTitle(`${r.number} - Wrenchwell`);
    this.assetId.set(r.assetId);
    this.zoneFor(r.assetId, r.siteId);
    if (first) void this.loadProfile(r.assetId);
    this.corrects.set(r.correctsRecordId ?? null);
    const x = r.extension;
    if (x) {
      this.ext.set({
        recordKind: x.recordKind, occurredAt: x.occurredAt ? localInZone(Date.parse(x.occurredAt), this.zone()) : '', lateReason: x.lateReason ?? '', procedureText: x.procedureText ?? '',
        standardAssetId: x.standardAssetId ?? '', standardCertExpiry: x.standardCertExpiry ?? '', environmentText: x.environmentText ?? '',
        adjustmentMade: x.adjustmentMade === true ? 'yes' : x.adjustmentMade === false ? 'no' : '', correctionReason: x.correctionReason ?? '', sourceWorkOrderId: x.sourceWorkOrderId ?? '',
        procedureDocumentRevisionId: x.procedureDocumentRevisionId ?? '', // Run 16 R5 (FX16-44): a stored revision is sent again on save
      });
      this.storedMethod.set(x.procedureDocumentRevisionId && x.procedureDocumentTitle
        ? { id: x.procedureDocumentRevisionId, line: revisionSummary(x.procedureDocumentTitle, x.procedureDocumentRevisionNo ?? '') } : null);
    }
    this.loadOffers(r); // Run 16 R5 (FX16-46)
    const cert = this.certOf(r); // Run 15 R7 (FDA-32)
    this.certDate.set(cert.date);
    this.certExpiry.set(cert.expiry);
    this.f.set({ performedOn: r.performedOn ?? '', provider: r.provider ?? '', standardUsed: r.standardUsed ?? '', standardCertificateRef: r.standardCertificateRef ?? '',
      nextDue: r.nextDue ?? '', note: r.note ?? '' });
    this.points.set((r.points ?? []).map((p) => ({ key: blank().key, nominal: str(p.nominalValue), unit: p.unit ?? '', asFound: str(p.asFoundValue), asLeft: str(p.asLeftValue),
      tolPlus: str(p.tolerancePlus), tolMinus: str(p.toleranceMinus), tolMode: p.toleranceMode ?? '', tolValue: str(p.toleranceInput), tolSpan: str(p.span) })));
    if (!this.points().length) this.points.set([blank()]);
    if (!this.instruments().some((i) => i.assetId === r.assetId)) this.instruments.set([...this.instruments(), { assetId: r.assetId, label: this.assetText(r) }]);
  }

  set(k: string, value: string): void {
    this.f.set({ ...this.f(), [k]: value });
    // Run 6 R2b CO-R6-5: the error of a field clears when the person edits that field (other fields keep theirs)
    if (k in this.errs()) {
      const next = { ...this.errs() };
      delete next[k];
      this.errs.set(next);
    }
  }

  setPoint(key: string, field: keyof PointInput, value: string): void {
    this.points.set(this.points().map((p) => (p.key === key ? { ...p, [field]: value } : p)));
  }

  addPoint(): void {
    const p = blank();
    const last = this.points()[this.points().length - 1];
    if (last) p.unit = last.unit; // a calibration is usually in one unit
    this.points.set([...this.points(), p]);
    setTimeout(() => document.getElementById(`cr-nominal-${p.key}`)?.focus());
  }

  removePoint(key: string): void {
    this.points.set(this.points().filter((p) => p.key !== key));
    setTimeout(() => document.getElementById('cr-add')?.focus());
  }

  private validate(): Record<string, string> {
    const e: Record<string, string> = {};
    const v = this.f();
    const applies = this.profile().applies;
    const x = this.ext();
    if (!this.assetId()) e['assetId'] = this.s.assetRequired;
    // Run 15 R6: at a profile site the date is the site date of the occurred-at (the server derives it)
    if (applies && this.needs().occurredAt) { if (!x.occurredAt) e['ext.occurredAt'] = this.r6.occurredRequired; }
    else if (!v['performedOn'] && !(applies && x.occurredAt)) e['performedOn'] = this.s.dateRequired;
    if (this.standardTextNeeded() && !(v['standardUsed'] ?? '').trim()) e['standardUsed'] = this.s.standardRequired;
    if (!this.points().length) e['points'] = this.s.noPoints;
    for (const p of this.points()) {
      for (const [k, kind] of Object.entries(pointErrors(p))) {
        if (applies && (k === 'tolPlus' || k === 'tolMinus')) continue;
        e[`${p.key}.${k}`] = kind === 'unit' ? this.s.unitRequired : kind === 'tol' ? this.s.tolBad : this.s.numberBad;
      }
      if (applies) {
        for (const [k, kind] of Object.entries(tolErrors({ mode: p.tolMode, value: p.tolValue, span: p.tolSpan }))) {
          const key = k === 'mode' ? 'tolMode' : k === 'span' ? 'tolSpan' : 'tolValue';
          e[`${p.key}.${key}`] = kind === 'mode' ? this.r6.modeRequired : kind === 'span' ? this.r6.spanBad : kind === 'percent' ? this.r6.percentBad : this.r6.valueBad;
        }
      }
    }
    if (applies) for (const [k, m] of Object.entries(extErrors(x, !!this.corrects()))) e['ext.' + k] = m;
    Object.assign(e, certificateErrors(this.certDate(), this.certExpiry())); // Run 15 R7 (FDA-32)
    return e;
  }

  private body() {
    const v = this.f();
    const n = (t: string) => (t.trim() ? Number(t.trim()) : null);
    const applies = this.profile().applies;
    const x = this.ext();
    const base = {
      assetId: this.assetId(), performedOn: applies && x.occurredAt ? null : v['performedOn'] || null, performedByUserId: null, provider: (v['provider'] ?? '').trim() || null,
      standardUsed: (v['standardUsed'] ?? '').trim() || (applies ? null : ''),
      standardCertificateRef: (v['standardCertificateRef'] ?? '').trim() || null, certificateFileId: null, nextDue: v['nextDue'] || null, note: (v['note'] ?? '').trim() || null,
      correctsRecordId: this.corrects(),
      points: this.points().map((p) => ({ nominalValue: n(p.nominal), unit: p.unit.trim(), asFoundValue: n(p.asFound), asLeftValue: n(p.asLeft),
        // Run 15 R6 (FDA-27): at a profile site the mode, the tolerance as typed and the span; the plus and minus are the legacy point
        ...(applies ? toleranceBody({ mode: p.tolMode, value: p.tolValue, span: p.tolSpan }) : { tolerancePlus: n(p.tolPlus), toleranceMinus: n(p.tolMinus) }) })),
      rowVersion: this.v()?.rowVersion ?? null,
    };
    // Run 15 R7 (FDA-32): the vendor certificate's dates, sent once a date is entered or the record carries one (older bodies stay as they were)
    const cert = this.certDate() || this.certExpiry() || this.certOf(this.v()).date || this.certOf(this.v()).expiry ? certificateBody(this.certDate(), this.certExpiry()) : {};
    return applies ? { ...base, ...cert, extension: extensionBody(x, this.zone()) } : { ...base, ...cert };
  }

  async save(): Promise<void> {
    if (this.busy()) return;
    const e = this.validate();
    this.errs.set(e);
    if (Object.keys(e).length) {
      setTimeout(() => (document.querySelector(`form[data-ww-form="${this.key}"] [aria-invalid="true"]`) as HTMLElement | null)?.focus());
      return;
    }
    const body = this.body();
    this.busy.set(true);
    this.failure.set(null);
    try {
      const cur = this.v();
      const r = cur ? await this.op.put<ViewR6>(`/inventory/calibration/${cur.id}`, body, this.attempt.op({ id: cur.id, ...body }))
        : await this.op.post<ViewR6>('/inventory/calibration', body, this.attempt.op(body));
      this.attempt.done();
      this.dirty.clear(this.key);
      this.toast.show(fmt(cur ? this.s.saved : this.s.recorded, { number: r.number }));
      if (cur) this.show(r);
      else void this.router.navigate(['/parts/calibration', r.id], { replaceUrl: true });
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      const fe = fieldErrors(x);
      const mapped: Record<string, string> = {};
      for (const [k, m] of Object.entries(fe)) {
        const pm = /^points\[(\d+)\]\.(\w+)$/i.exec(k);
        const fieldKey: Record<string, string> = { nominalValue: 'nominal', unit: 'unit', asFoundValue: 'asFound', asLeftValue: 'asLeft', tolerancePlus: 'tolPlus', toleranceMinus: 'tolMinus',
          toleranceMode: 'tolMode', toleranceValue: 'tolValue', span: 'tolSpan' }; // Run 15 R6: the tolerance mode, value and span
        const xm = /^extension\.(\w+)$/i.exec(k); // Run 15 R6: the extension fields
        if (pm && this.points()[Number(pm[1])] && fieldKey[pm[2]]) mapped[`${this.points()[Number(pm[1])].key}.${fieldKey[pm[2]]}`] = m;
        else if (xm) mapped['ext.' + xm[1].charAt(0).toLowerCase() + xm[1].slice(1)] = m;
        else mapped[k] = m;
      }
      this.errs.set(mapped);
      this.failure.set(x.status === 412 ? this.c.conflict : calR7Text(x) ?? calR6Text(x) ?? messageOf(x, this.s.failed));
    } finally {
      this.busy.set(false);
    }
  }

  async approve(): Promise<void> {
    const r = this.v();
    if (!r || this.busy()) return;
    this.busy.set(true);
    this.failure.set(null);
    this.outcome.set(null);
    try {
      const res = await this.op.post<ViewR6>(`/inventory/calibration/${r.id}/approve`, {}, this.attempt.op({ approve: r.id }));
      this.attempt.done();
      this.toast.show(fmt(this.s.approved, { number: r.number }));
      // Run 15 R6 (FDA-28): the approve answer says whether an as-found reading was outside its tolerance and names the status change (null off-profile)
      if (res && typeof res.outOfTolerance === 'boolean') this.outcome.set({ outOfTolerance: res.outOfTolerance, statusEventId: res.statusEventId ?? null });
      if (res && typeof res === 'object' && 'state' in res && 'points' in res) this.show(res);
      else this.show(await this.api.get<ViewR6>(`/inventory/calibration/${r.id}`));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      // Run 15 R6 (FDA-26): a profile refusal lists what approval still needs, in words
      const m = calR7Text(x) ?? calR6Text(x) ?? messageOf(x, this.s.failed); // Run 15 R7 (FDA-32): the certificate codes in words
      if (codeOf(x) === 'approver_is_performer') this.refused.set(m);
      this.failure.set(m);
    } finally {
      this.busy.set(false);
    }
  }

  /** The point's result when the server sent one (never derived here). */
  resultOf(i: number): string | null {
    const pt = this.v()?.points?.[i];
    return pt ? this.pointWord(pt) || null : null;
  }

  pointWord = (pt: CalibrationPointView) => pointResult(pt);
  assetText = (r: { assetTag: string; assetName: string }) => `${r.assetTag} ${r.assetName}`.trim();
  tone = (s: string) => calTone(s);
  fmtText = (t: string, v: Record<string, string | number | null | undefined>) => fmt(t, v);

  // Run 15 R7 (FDA-32): the vendor certificate's date and expiry (body and view certificateDate, certificateExpiry)
  readonly c7 = cal7;
  readonly certDate = signal('');
  readonly certExpiry = signal('');
  certOf = (r: unknown): { date: string; expiry: string } => {
    const x = (r ?? {}) as { certificateDate?: string | null; certificateExpiry?: string | null };
    return { date: x.certificateDate ?? '', expiry: x.certificateExpiry ?? '' };
  };

  setCert(which: 'date' | 'expiry', value: string): void {
    (which === 'date' ? this.certDate : this.certExpiry).set(value);
    if ('certificateExpiry' in this.errs()) {
      const next = { ...this.errs() };
      delete next['certificateExpiry'];
      this.errs.set(next);
    }
  }
}
