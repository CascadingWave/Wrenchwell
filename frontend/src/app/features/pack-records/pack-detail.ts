import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, signal, viewChild } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { pk } from '../../core/strings/pack-records';
import { DirtyTracker } from '../../shell/dirty';
import { Saved } from '../../shell/feedback';
import { StateBanner } from '../../shell/ui';
import { StatusBadge } from '../../shell/table/status-badge';
import { ExactPipe, FriendlyPipe } from '../../shell/when';
import { WoDialog } from '../work-orders/dialog';
import { StampChips } from '../identity/stamp-chips'; // Run 14 R6 (REF-60)
import { sg } from '../../core/strings/signing';
import { CorrectiveWorkOrder, PackAddendum, PackField, PackRecord, PackRetention, PackSignature, PackType, certifyMissing, closeItemsOf, codedFieldErrors, siteZone, dateIn, itemsOf, labelOf, layoutFields, listChoices, listLabel, sendsAllFields, stampFieldsOf, shownFields, keepsOperation, levelOf, levelText, messageOf, operationId, operationReused, peopleOf, refusal } from './pack-models';
import { s6 } from '../../core/strings/safety-r6';
import { PackFields, changedFields, fieldErrors, formValue, statusLabel, statusTone, wireFields } from './pack-pages';
import { PackEntriesPanel, PackLinksPanel } from './pack-panels';
import { DEVIATION_KIND, InspectorsState, PackDeviationsPanel, PackInspectorsPanel, readInspectors } from './pack-inspection';
import { saf } from '../../core/strings/safety';
import { rr } from '../../core/strings/regulated-records'; // Run 15 R1 (REC-08, REC-09)
import { rr2 } from '../../core/strings/regulated-records-r2'; // Run 15 R2 (C1, C5)
import { rr3 } from '../../core/strings/regulated-records-r3'; // Run 15 R3 (E4)
import { codeOf, templatesOf } from '../regulated-records/rr-models';
import { SignManifest, SignPolicyFields, meaningChoices } from './sign-manifest';
import { rr4 } from '../../core/strings/regulated-records-r4'; // Run 15 R4 (D3, D5, D6)
import { GateDocument, addendumSignature, addendumSignatureOf, isAddendumSignature, policyGateDocuments } from '../regulated-records/rr-models-r4';
import { RrPolicyGate } from '../regulated-records/rr-r4-pages';
import { FoodRecordPanel } from '../food/food-r7'; // Run 15 R7 (FDA-40, FDA-41)
import { addendumPathOf, layoutOffers, warningsOf } from '../food/food-r7-models';
import { occurrenceRefusal } from '../food/food-r8-models'; // Run 15 R8 (FDA-47, FDA-49)
import { food } from '../../core/strings/food';

/** Run 15 R7 (FDA-40, FDA-41, FDA-36): the record types whose detail shows the Food panel (reclassify, offers, records opened from it). */
const FOOD_R7_TYPES = ['fda_corrective_action', 'fda_correction', 'fda_record_review'];

type Ask = 'sign' | 'slot' | 'addendum' | 'reopen' | 'corrective' | null;

/** Run 12 R6 (SAF-66 AC1): the caps of a corrective work order's title and description (the work order's own limits). */
const WO_TITLE_MAX = 200;
const WO_DESCRIPTION_MAX = 4000;

/** Run 9 R3 (PEN-20, PEN-26, PEN-27): one signature slot of the record (GET /pack-records/{id}/signature-slots). */
export interface SlotState {
  slotNo: number;
  label: string;
  meaning: string;
  meaningLabel?: string | null;
  signerMode: string;
  state: string;
  reasonCode?: string | null;
  reason: string | null;
  /** True only when the slot's rule allows a separation-of-duties override (the dialog then offers the override reason box). */
  allowOverride?: boolean;
  /** The signatures already given in this slot (the slot view carries signerName and signedAt). */
  signatures?: Pick<PackSignature, 'signerName' | 'signedAt'>[];
  /** Run 15 R2 (C5, REC-27): false when the caller holds no authority for this slot now (no sign verb at the site, or none of its templates). */
  callerMaySign?: boolean | null;
  /** Run 15 R2 (C5): the slot's role template codes (empty when none). */
  requiredTemplates?: unknown[] | null;
}

/** One person of a group slot's roster (GET /pack-records/{id}/signatures/pending). */
export interface PendingSigner {
  slotNo: number;
  userId: string;
  name: string;
  state: string;
  signedAt: string | null;
}

/** What the slot dialog asks now (GET /pack-records/{id}/signature-policy?slotNo=N under pack_records.sign; K523). */
interface SlotPolicy extends SignPolicyFields {
  level: string;
  requires: string[];
  componentsRequired: number;
  stepUpMode?: string;
  firstInSession?: boolean;
  slotNo?: number | null;
  slotMeaning?: string | null;
}

/**
 * scr-pack-record-detail (/records/pack/:typeCode/:id; PEN-13, PEN-14): the form generated from the type's fields_schema, the status with
 * Change status, Sign (password; an authenticator code too at the Part 11 style level), and once closed the addenda (a dated field change
 * with a reason; the stored field keeps its value), Reopen (a closed record of a type that is not regulated, pack_records.administer),
 * Export (records.export) and Place legal hold (records.administer). Actions are offered by verb; a closed record is never edited.
 */
@Component({
  selector: 'ww-pack-detail',
  imports: [RouterLink, StateBanner, StatusBadge, FriendlyPipe, ExactPipe, WoDialog, PackFields, PackLinksPanel, PackEntriesPanel, PackDeviationsPanel, PackInspectorsPanel, StampChips, SignManifest, RrPolicyGate, FoodRecordPanel],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    .pk-actions{display:flex;flex-wrap:wrap;gap:var(--ww-s2);align-items:flex-start}
    .pk-status{display:flex;flex-wrap:wrap;gap:var(--ww-s2);align-items:center;margin:0 0 var(--ww-s3)}
    .pk-row{display:flex;flex-wrap:wrap;gap:var(--ww-s3);align-items:flex-end}.pk-row > .ww-field{flex:1 1 180px;min-width:0}
    .pk-dialog .ww-input,.pk-dialog .ww-select,.pk-dialog .ww-textarea{width:100%;max-width:100%;box-sizing:border-box}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/records/pack">{{ l.crumb }}</a></li><li><a [routerLink]="['/records/pack', code]">{{ type()?.name ?? code }}</a></li>
      <li aria-current="page">{{ record()?.title ?? '' }}</li></ol></nav>
    @if (loadError(); as e) {
      @if (e.kind === 'not-found') { <div class="ww-empty"><h1>{{ c.notFound }}</h1><p>{{ c.notFoundBody }}</p><a class="ww-btn" [routerLink]="['/records/pack', code]">{{ l.crumb }}</a></div> }
      @else { <ww-state [error]="e" [what]="d.what" (retry)="load()" /> }
    } @else if (record(); as r) {
      <div class="ww-pagehead">
        <div><h1>{{ r.title }}</h1><p class="ww-sub">{{ type()?.name ?? r.recordTypeName ?? code }}</p></div>
        <div class="pk-actions">
          @if (legacySign()) { <button type="button" class="ww-btn" (click)="askSign(r)">{{ d.sign }}</button> }
          @if (closed() && canEdit) { <button type="button" class="ww-btn" (click)="ask('addendum')">{{ d.addAddendum }}</button> }
          @if (closed() && !r.sealedRegulated && canAdminister) { <button type="button" class="ww-btn" (click)="ask('reopen')">{{ d.reopen }}</button> }
          @if (canExport) { <button type="button" class="ww-btn" [disabled]="exporting()" (click)="exportRecord(r)">{{ d.export }}</button> }
          @if (printable()) {
            <a class="ww-btn" [routerLink]="['/records/pack', r.id, 'print']">{{ pl.print }}</a>
            @if (closed()) { <a class="ww-btn" [routerLink]="['/records/pack', r.id, 'summary']">{{ pl.summary }}</a> }
          }
          @if (canHold) { <a class="ww-btn" routerLink="/records/holds/new" [queryParams]="{ scopeKind: 'record', recordId: r.id }">{{ d.placeHold }}</a> }
          <!-- Run 12 R6 (SAF-66 AC1, F920, F980): a corrective work order linked to an open record; a closed record takes addenda only -->
          @if (!closed() && canEdit && canCreateOrder) { <button type="button" class="ww-btn" (click)="askCorrective()">{{ r6.corrective.action }}</button> }
          <!-- Run 12 R6 (SAF-69, F531): the record's audit packet (and, for a certifying record, the certification packet); the server checks the site -->
          @if (canPacket) {
            <a class="ww-btn" routerLink="/reports/packets" [queryParams]="packetQuery(r, 'pack_record')">{{ r6.packet.request }}</a>
            @if (inspectors() && r.lockedAt) { <a class="ww-btn" routerLink="/reports/packets" [queryParams]="packetQuery(r, 'certification')">{{ r6.packet.requestCertification }}</a> }
          }
          <!-- Run 12 R3 (SAF-32-AC4, F744, F750): the certificate of a locked record that has an inspector slot (its eligible-inspectors read answered) -->
          @if (inspectors() && r.lockedAt) { <a class="ww-btn" [routerLink]="['/safety/inspections', r.id, 'certificate']">{{ ins.openCertificate }}</a> }
        </div>
      </div>
      <div class="pk-status"><span>{{ d.status }}:</span> <ww-status-badge [label]="label(r.status)" [tone]="tone(r.status)" />
        @if (!canEdit && !canSign) { <span class="ww-chip ww-chip--neutral">{{ d.viewOnly }}</span> }</div>
      @if (notice(); as n) {
        <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ n }}
          @if (exportNotice()) { <a class="ww-rec" routerLink="/records/exports">{{ d.openExports }}</a> }</p></div>
      }
      @if (orderMade(); as o) {
        <div class="ww-banner ww-banner--success" role="status" data-testid="pack-corrective-made"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ madeLine(o) }}
          <a class="ww-rec" [routerLink]="['/work-orders', o.workOrderId]">{{ openOrderLine(o) }}</a></p></div>
      }
      @if (caution(); as n) { <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span><p>{{ n }}</p></div> }
      <!-- Run 12 R6 (SAF-66, F909): a refused close lists each open item of the layout's close_requires -->
      @if (closeOpen().length) {
        <div class="ww-banner ww-banner--error" role="alert" data-testid="pack-close-items"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ r6.close.title }}</h2>
          <p>{{ r6.close.body }}</p><ul>@for (m of closeOpen(); track m) { <li>{{ m }}</li> }</ul></div></div>
      }
      @if (actionError(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ d.failed }}</h2><p>{{ f }}</p></div></div> }
      <!-- Run 15 R7 (FDA-42): a sealed regulated record (409 record_sealed_regulated with its addendum path) takes dated addenda only -->
      @if (sealedAddendum()) {
        <div class="ww-banner ww-banner--locked" role="status" data-testid="pack-sealed-addendum"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span><div><h2>{{ r7.sealed.title }}</h2>
          <p>{{ r7.sealed.body }}</p>@if (canEdit) { <p><button type="button" class="ww-btn" (click)="ask('addendum')">{{ r7.sealed.addendum }}</button></p> }</div></div>
      }
      <!-- Run 15 R7 (FDA-36, D6): the warnings a signature answer carried (a warn-only qualification gap: the signature went on) -->
      @if (signWarnings().length) {
        <div class="ww-banner ww-banner--warning" role="status" data-testid="pack-sign-warnings"><span class="ww-banner-ico" aria-hidden="true">!</span><div><h2>{{ r7.warnings }}</h2>
          <ul>@for (w of signWarnings(); track $index) { <li>{{ w }}</li> }</ul></div></div>
      }
      <!-- Run 12 R3 (F503): the final signature was refused; each item it names is listed and marked under its field -->
      @if (missing().length) {
        <div class="ww-banner ww-banner--error" role="alert" data-testid="pack-certify-missing"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ ins.missingTitle }}</h2>
          <ul>@for (m of missing(); track m) { <li>{{ missingLabel(m) }}</li> }</ul></div></div>
      }
      @if (closed()) {
        <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span><div><h2>{{ d.closedBanner }}</h2>
          <p>{{ r.sealedRegulated ? d.sealedBody : d.closedBody }}</p></div></div>
      }
      <!-- Run 12 R1e (SAF-23, S5f, S42): a signed and locked record and the layout's warnings -->
      @if (r.lockedAt) {
        <div class="ww-banner ww-banner--locked" role="status" data-testid="pack-locked"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span><div><h2>{{ pp.lockedTitle }}</h2>
          <p>{{ lockedLine(r.lockedAt) }}</p></div></div>
      }
      @if (r.warnings?.length) {
        <div class="ww-banner ww-banner--warning" role="status" data-testid="pack-warnings"><span class="ww-banner-ico" aria-hidden="true">!</span><div><h2>{{ pp.warnings }}</h2>
          <ul>@for (w of r.warnings; track w.code + w.occurredOn) { <li>{{ w.message }}</li> }</ul></div></div>
      }
      <div class="ww-card">
        <h2>{{ d.fieldsTitle }}</h2>
        <dl class="ww-kv">
          <dt>{{ d.type }}</dt><dd>{{ type()?.name ?? r.recordTypeName ?? code }}</dd>
          <dt>{{ d.site }}</dt><dd>{{ siteName(r) }}</dd>
          <dt>{{ d.version }}</dt><dd>{{ r.recordVersion }}</dd>
          @if (r.closedAt) { <dt>{{ d.closedAt }}</dt><dd><time [attr.datetime]="r.closedAt" [title]="r.closedAt | exact">{{ r.closedAt | friendly }}</time></dd> }
          <!-- Run 12 R6 (SAF-68, F912): the record's retention (GET /pack-records/{id}/retention, the record's own visibility) -->
          @if (retention(); as rt) { <dt>{{ r6.retention.title }}</dt><dd data-testid="pack-retention">{{ retentionLine(rt) }}</dd>
            <!-- Run 15 R8 (FDA-49-AC1): the source citation of the policy that set the date (its "unverified" label as the content states it) -->
            @if (rt.citation) { <dt>{{ r8.retention.citation }}</dt><dd data-testid="pack-retention-citation">{{ rt.citation }}</dd> } }
          <!-- Run 14 R6 (REF-60): the stamp fields, read only (the qualification as at the record's day, written once by the server) -->
          @for (sf of stampFields(); track sf.code) { @if (r.fields[sf.code]) { <dt>{{ sf.label }}</dt><dd><ww-stamp-chips [stamp]="r.fields[sf.code]" /></dd> } }
        </dl>
        @if (saveError(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ f }}</h2>
          @if (conflict()) { <p><button type="button" class="ww-btn ww-btn-sm" (click)="load()">{{ d.reload }}</button></p> }</div></div> }
        @if (ownerView()) {
          <!-- Run 12 R6b (F1016, RS privacy): an owner view shows the record's own fields as text, read-only; no form, no action -->
          <p class="ww-muted" data-testid="pack-owner-view">{{ d.ownerView }}</p>
          <dl class="ww-kv" data-testid="pack-owner-fields">@for (x of shown(); track x.code) { <dt>{{ x.label }}</dt><dd>{{ ownerValue(x) }}</dd> }</dl>
        } @else {
        <form data-ww-form="pack-record" class="ww-form" (submit)="$event.preventDefault(); save(r)" novalidate>
          <ww-pack-fields [fields]="shown()" [values]="values()" [errors]="err()" prefix="pf-" [readonly]="sealed() || !canEdit" [people]="people()" [zone]="zone()" (changed)="setValue($event)" />
          @if (!sealed() && canEdit) { <div class="ww-formfoot"><button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ busy() ? c.saving : f.save }}</button></div> }
        </form>
        }
      </div>
      @if (!sealed() && canEdit && nextStatuses().length) {
        <div class="ww-card"><h2>{{ d.changeStatus }}</h2>
          <form data-ww-form="pack-status" class="ww-form" (submit)="$event.preventDefault(); changeStatus(r)" novalidate>
            <div class="pk-row">
              <div class="ww-field" [class.is-invalid]="statusErr()"><label for="pk-status">{{ d.newStatus }} <span class="ww-req">{{ c.req }}</span></label>
                <select class="ww-select" id="pk-status" name="toStatus" [attr.aria-invalid]="statusErr() ? 'true' : null" (change)="toStatus.set($any($event.target).value)">
                  <option value="" [selected]="!toStatus()">{{ d.chooseStatus }}</option>
                  @for (s of nextStatuses(); track s.code) { <option [value]="s.code" [selected]="toStatus() === s.code">{{ s.label }}</option> }
                </select>
                @if (statusErr()) { <span class="ww-error">{{ statusErr() }}</span> }</div>
              <div class="ww-field"><button type="submit" class="ww-btn" [disabled]="busy()">{{ d.changeStatus }}</button></div>
            </div>
          </form>
        </div>
      }
      @if (slotsError(); as e) {
        <section class="ww-card"><h2>{{ q.slotsTitle }}</h2>
          <ww-state [error]="e" [what]="q.slotsWhat" [whatData]="q.slotsTitle" [unavailableTitle]="q.slotsUnavailableTitle" [unavailableBody]="q.slotsUnavailableBody" (retry)="retrySlots()" /></section>
      }
      @if (slots()?.length) {
        <section class="ww-card"><h2>{{ q.slotsTitle }}</h2>
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table" [attr.aria-label]="q.slotsCaption">
            <thead><tr><th scope="col">{{ q.slot }}</th><th scope="col">{{ q.label }}</th><th scope="col">{{ q.meaning }}</th><th scope="col">{{ q.state }}</th>
              <th scope="col">{{ q.signers }}</th><th scope="col">{{ q.note }}</th>@if (canSign) { <th scope="col">{{ q.action }}</th> }</tr></thead>
            <tbody>@for (x of slots(); track x.slotNo) {
              <tr><td>{{ slotN(x.slotNo) }}</td><td>{{ x.label }}</td><td>{{ x.meaningLabel ?? x.meaning }}</td><td>{{ stateLabel(x.state) }}</td>
                <td>{{ signersOf(x) || c.dash }}</td><td>{{ x.reason ?? c.dash }}@if (templatesText(x); as tt) { <span class="ww-hint" data-testid="slot-templates">{{ tt }}</span> }</td>
                @if (canSign) { <td>@if (x.state === 'open' || x.state === 'blocked') {
                  <!-- Run 15 R2 (C5, REC-27): no sign action when the caller holds no authority for the slot now -->
                  @if (x.callerMaySign === false) { <span class="ww-muted" data-testid="slot-cannot-sign">{{ r2.slots.cannotSign }}</span> }
                  @else { <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="slotActionName(x)" (click)="askSlot(r, x)">{{ slotAction(x) }}</button> }
                }</td> }</tr>
            }</tbody></table></div>
          @if (pending().length) {
            <h3>{{ q.roster }}</h3>
            <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table" [attr.aria-label]="q.rosterCaption">
              <thead><tr><th scope="col">{{ q.slot }}</th><th scope="col">{{ q.person }}</th><th scope="col">{{ q.state }}</th><th scope="col">{{ q.at }}</th></tr></thead>
              <tbody>@for (p of pending(); track p.slotNo + '-' + p.userId) {
                <tr><td>{{ slotN(p.slotNo) }}</td><td>{{ p.name }}@if (p.userId === me()) { {{ ins.you }} }</td><td>{{ p.state === 'signed' ? (afterLock(p.signedAt) ? ins.reviewedAfter : q.signed) : q.pending }}</td>
                  <td>@if (p.signedAt) { <time [attr.datetime]="p.signedAt" [title]="p.signedAt | exact">{{ p.signedAt | friendly }}</time> } @else { {{ c.dash }} }</td></tr>
              }</tbody></table></div>
          }
        </section>
      }
      <!-- Run 12 R1e (SAF-23, S5b, S5c): links and entries of the record (later rounds reuse both panels); Run 12 R6b (F1016): none in an owner view -->
      @if (!ownerView()) {
      <ww-pack-entries [recordId]="r.id" [layout]="r.layout" [editable]="!sealed() && canEdit" [skip]="skipKinds()" [zone]="zone()" />
      <!-- Run 12 R3 (SAF-27, SAF-31; F744): the inspection's eligible inspectors (before the certification) and its deviations (also after it) -->
      @if (!r.lockedAt) { @if (inspectors(); as st) { <ww-pack-inspectors [state]="st" [showExcluded]="canEdit" /> } }
      @if (hasDeviations()) { <ww-pack-deviations [recordId]="r.id" [layout]="r.layout" [editable]="canEdit" [canApprove]="canApprove" [people]="people()" /> }
      <ww-pack-links #links [recordId]="r.id" [editable]="!sealed() && canEdit" />
      <div class="ww-card"><h2>{{ d.signatures }}</h2>
        @if (sigList(r).length) {
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table" [attr.aria-label]="d.signatures">
            <thead><tr><th scope="col">{{ q.slot }}</th><th scope="col">{{ d.meaning }}</th><th scope="col">{{ d.signer }}</th><th scope="col">{{ d.level }}</th><th scope="col">{{ d.version }}</th>
              <th scope="col">{{ d.method }}</th><th scope="col">{{ d.hash }}</th><th scope="col">{{ d.signedAt }}</th></tr></thead>
            <tbody>@for (g of sigList(r); track g.id) {
              <tr><td>{{ g.slotNo ?? c.dash }}</td><td>{{ g.meaningLabel ?? g.meaning }}@if (g.meaning === 'acknowledged' && afterLock(g.signedAt)) { <br /><span class="ww-muted">{{ ins.reviewedAfter }}</span> }</td><td>{{ g.signerName }}</td><td>{{ levelLabel(g.level) }}</td><td>{{ g.recordVersion }}</td><td>{{ g.authMethod }}</td>
                <td><code>{{ g.hashAlg }}</code>@if (g.hashPrefix) { <code> {{ g.hashPrefix }}</code> }</td>
                <td><time [attr.datetime]="g.signedAt" [title]="g.signedAt | exact">{{ g.signedAt | friendly }}</time>
                  @if (g.capturedOffline && g.clientTime) { <br /><span class="ww-muted">{{ q.capturedOffline }}</span> <time [attr.datetime]="g.clientTime" [title]="g.clientTime | exact">{{ g.clientTime | friendly }}</time> }</td></tr>
            }</tbody></table></div>
        } @else { <p class="ww-muted">{{ d.signaturesNone }}</p> }
      </div>
      }
      <!-- Run 15 R7 (FDA-40, FDA-41): reclassify, the layout's draft offers and the records opened from this record -->
      @if (foodPanel()) { <ww-food-record-panel [record]="r" /> }
      <div class="ww-card"><h2>{{ d.addenda }}</h2>
        @if (r.addenda.length) {
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table" [attr.aria-label]="d.addenda">
            <thead><tr><th scope="col">{{ d.seq }}</th><th scope="col">{{ d.field }}</th><th scope="col">{{ d.oldValue }}</th><th scope="col">{{ d.newValue }}</th>
              <th scope="col">{{ d.reason }}</th><th scope="col">{{ d.by }}</th><th scope="col">{{ d.at }}</th>@if (adSigned()) { <th scope="col">{{ ad4.signature }}</th> }</tr></thead>
            <tbody>@for (a of r.addenda; track a.id) {
              <tr><td>{{ a.seq }}</td><td>{{ fieldLabel(a.fieldCode) }}</td><td>{{ valueLabel(a.fieldCode, a.oldValue) }}</td><td>{{ valueLabel(a.fieldCode, a.newValue) }}</td><td>{{ a.reason }}</td>
                <td>{{ addedBy(a) }}</td><td>@if (addedAt(a); as at) { <time [attr.datetime]="at" [title]="at | exact">{{ at | friendly }}</time> } @else { {{ c.dash }} }</td>
                @if (adSigned()) { <td data-testid="addendum-signature">{{ addendumSigText(a, r) }}</td> }</tr>
            }</tbody></table></div>
        } @else { <p class="ww-muted">{{ d.addendaNone }}</p> }
      </div>

      @switch (asking()) {
        @case ('sign') {
          <ww-wo-dialog [heading]="d.signTitle" [intro]="part11() ? d.part11Hint : d.signIntro" (dismissed)="dismiss('pack-sign')">
            <form data-ww-form="pack-sign" class="ww-form pk-dialog" (submit)="$event.preventDefault(); sign(r)" novalidate>
              @if (dialogError(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ f }}</p></div> }
              <ww-rr-policy-gate [documents]="gateDocs()" />
              <!-- Run 15 R1 (REC-09): the signer, the record version and title, the content summary and the statement, before the password -->
              <ww-sign-manifest [policy]="signPolicy()" />
              <div class="ww-field" [class.is-invalid]="dErr()['meaning']"><label for="pk-meaning">{{ d.meaning }} <span class="ww-req">{{ c.req }}</span></label>
                @if (meanings(); as ms) {
                  <!-- Run 15 R1 (REC-08, spec 4.5): the meaning is an active value of the Signature meaning list (the server refuses any other) -->
                  <select class="ww-select" id="pk-meaning" name="meaning" aria-describedby="pk-meaning-h" [attr.aria-invalid]="dErr()['meaning'] ? 'true' : null"
                    (change)="meaning.set($any($event.target).value)">
                    <option value="" [selected]="!meaning()">{{ rm.chooseMeaning }}</option>
                    @for (m of ms; track m.code) { <option [value]="m.code" [selected]="meaning() === m.code">{{ m.label }}</option> }
                  </select><span class="ww-hint" id="pk-meaning-h">{{ rm.meaningHint }}</span>
                } @else {
                  <input class="ww-input" id="pk-meaning" name="meaning" type="text" maxlength="200" [value]="meaning()" aria-describedby="pk-meaning-h" [attr.aria-invalid]="dErr()['meaning'] ? 'true' : null"
                    (input)="meaning.set($any($event.target).value)" /><span class="ww-hint" id="pk-meaning-h">{{ d.meaningHint }}</span>
                }
                @if (dErr()['meaning']) { <span class="ww-error">{{ dErr()['meaning'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="dErr()['password']"><label for="pk-password">{{ d.password }} <span class="ww-req">{{ c.req }}</span></label>
                <input class="ww-input" id="pk-password" name="password" type="password" autocomplete="current-password" [value]="password()" [attr.aria-invalid]="dErr()['password'] ? 'true' : null"
                  (input)="password.set($any($event.target).value)" />
                @if (dErr()['password']) { <span class="ww-error">{{ dErr()['password'] }}</span> }</div>
              @if (part11()) {
                <div class="ww-field" [class.is-invalid]="dErr()['code']"><label for="pk-code">{{ d.code }} <span class="ww-req">{{ c.req }}</span></label>
                  <input class="ww-input" id="pk-code" name="secondFactorCode" type="text" inputmode="numeric" autocomplete="one-time-code" maxlength="6" [value]="secondFactor()"
                    [attr.aria-invalid]="dErr()['code'] ? 'true' : null" (input)="secondFactor.set($any($event.target).value)" />
                  @if (dErr()['code']) { <span class="ww-error">{{ dErr()['code'] }}</span> }</div>
              }
              <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="dismiss('pack-sign')">{{ c.cancel }}</button>
                <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ d.sign }}</button></div>
            </form>
          </ww-wo-dialog>
        }
        @case ('slot') {
          @if (slotOpen(); as x) {
          <ww-wo-dialog [heading]="signSlotText(x.slotNo)" [intro]="d.signIntro" (dismissed)="dismiss('pack-sign')">
            <form data-ww-form="pack-sign" class="ww-form pk-dialog" (submit)="$event.preventDefault(); signSlot(r, x)" novalidate>
              <p><strong>{{ slotTitle(x) }}</strong> ({{ x.meaningLabel ?? x.meaning }})</p>
              <!-- Run 15 R1 (REC-09): the same signing lines from the slot policy, before the password -->
              <ww-sign-manifest [policy]="policy()" />
              @if (x.state === 'blocked' && x.reason) { <div class="ww-banner ww-banner--warning" role="status"><span class="ww-banner-ico" aria-hidden="true">!</span><p>{{ x.reason }}</p></div> }
              @if (dialogError(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ f }}</p></div> }
              <ww-rr-policy-gate [documents]="gateDocs()" />
              @if (overrideAsked()) {
                <div class="ww-field" [class.is-invalid]="dErr()['override']"><label for="pk-override">{{ q.override }} @if (overrideRequired()) { <span class="ww-req">{{ c.req }}</span> }</label>
                  <textarea class="ww-textarea" id="pk-override" name="overrideReason" rows="2" maxlength="1000" aria-describedby="pk-override-h" [value]="overrideReason()"
                    [attr.aria-invalid]="dErr()['override'] ? 'true' : null" (input)="overrideReason.set($any($event.target).value)"></textarea><span class="ww-hint" id="pk-override-h">{{ q.overrideHint }}</span>
                  @if (dErr()['override']) { <span class="ww-error">{{ dErr()['override'] }}</span> }</div>
              }
              @if (qualAsked()) {
                <!-- Run 13 R4 (FLT-46-AC2): the signer lacks the qualification the record type asks at this slot: a reason signs anyway (warn) -->
                <div class="ww-field" [class.is-invalid]="dErr()['qual']"><label for="pk-qual-reason">{{ qualLabel }} <span class="ww-req">{{ c.req }}</span></label>
                  <textarea class="ww-textarea" id="pk-qual-reason" name="qualificationAckReason" rows="2" maxlength="1000" [value]="qualReason()"
                    [attr.aria-invalid]="dErr()['qual'] ? 'true' : null" (input)="qualReason.set($any($event.target).value)"></textarea>
                  @if (dErr()['qual']) { <span class="ww-error">{{ dErr()['qual'] }}</span> }</div>
              }
              <div class="ww-field" [class.is-invalid]="dErr()['password']"><label for="pk-s-password">{{ q.password }} <span class="ww-req">{{ c.req }}</span></label>
                <input class="ww-input" id="pk-s-password" name="password" type="password" autocomplete="current-password" [value]="password()" [attr.aria-invalid]="dErr()['password'] ? 'true' : null"
                  (input)="password.set($any($event.target).value)" />
                @if (dErr()['password']) { <span class="ww-error">{{ dErr()['password'] }}</span> }</div>
              @if (codeAsked()) {
                <div class="ww-field" [class.is-invalid]="dErr()['code']"><label for="pk-s-code">{{ q.code }} <span class="ww-req">{{ c.req }}</span></label>
                  <input class="ww-input" id="pk-s-code" name="secondFactorCode" type="text" inputmode="numeric" autocomplete="one-time-code" maxlength="6" [value]="secondFactor()"
                    [attr.aria-invalid]="dErr()['code'] ? 'true' : null" (input)="secondFactor.set($any($event.target).value)" />
                  @if (dErr()['code']) { <span class="ww-error">{{ dErr()['code'] }}</span> }</div>
              }
              <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="dismiss('pack-sign')">{{ c.cancel }}</button>
                <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ q.sign }}</button></div>
            </form>
          </ww-wo-dialog>
          }
        }
        @case ('addendum') {
          <ww-wo-dialog [heading]="d.addendumTitle" [intro]="d.addendumIntro" (dismissed)="dismiss('pack-addendum')">
            <form data-ww-form="pack-addendum" class="ww-form pk-dialog" (submit)="$event.preventDefault(); addAddendum(r)" novalidate>
              @if (dialogError(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ f }}</p></div> }
              <ww-rr-policy-gate [documents]="gateDocs()" />
              <div class="ww-field" [class.is-invalid]="dErr()['field']"><label for="pk-ad-field">{{ d.field }} <span class="ww-req">{{ c.req }}</span></label>
                <select class="ww-select" id="pk-ad-field" name="fieldCode" [attr.aria-invalid]="dErr()['field'] ? 'true' : null" (change)="adField.set($any($event.target).value); adValue.set('')">
                  <option value="" [selected]="!adField()">{{ d.chooseField }}</option>
                  @for (x of fields(); track x.code) { <option [value]="x.code" [selected]="adField() === x.code">{{ x.label }}</option> }
                </select>
                @if (dErr()['field']) { <span class="ww-error">{{ dErr()['field'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="dErr()['value']"><label for="pk-ad-value">{{ d.newValue }} <span class="ww-req">{{ c.req }}</span></label>
                @if (adKind() === 'choice' || adKind() === 'bool' || (adKind() === 'list' && adChoices().length)) {
                  <select class="ww-select" id="pk-ad-value" name="newValue" [attr.aria-invalid]="dErr()['value'] ? 'true' : null" (change)="adValue.set($any($event.target).value)">
                    <option value="" [selected]="!adValue()">{{ f.choose }}</option>
                    @for (o of adChoices(); track o.value) { <option [value]="o.value" [selected]="adValue() === o.value">{{ o.label }}</option> }
                  </select>
                } @else {
                  <input class="ww-input" id="pk-ad-value" name="newValue" [type]="adKind() === 'date' ? 'date' : 'text'" [value]="adValue()" [attr.aria-invalid]="dErr()['value'] ? 'true' : null"
                    (input)="adValue.set($any($event.target).value)" />
                }
                @if (dErr()['value']) { <span class="ww-error">{{ dErr()['value'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="dErr()['reason']"><label for="pk-ad-reason">{{ d.reason }} <span class="ww-req">{{ c.req }}</span></label>
                <textarea class="ww-textarea" id="pk-ad-reason" name="reason" rows="3" maxlength="1000" [value]="adReason()" [attr.aria-invalid]="dErr()['reason'] ? 'true' : null"
                  [attr.aria-describedby]="dErr()['reason'] ? 'pk-ad-reason-e' : null" (input)="adReason.set($any($event.target).value)"></textarea>
                @if (dErr()['reason']) { <span class="ww-error" id="pk-ad-reason-e">{{ dErr()['reason'] }}</span> }</div>
              @if (adSign()) {
                <!-- Run 15 R4 (REC-50, D6): the layout asks the addendum signed: the same password and authenticator code as a signature, in the same call -->
                <fieldset class="ww-fieldset" data-testid="addendum-ceremony"><legend>{{ ad4.signTitle }}</legend>
                  <p class="ww-hint">{{ adSignIntro() }}</p>
                  <div class="ww-field" [class.is-invalid]="dErr()['password']"><label for="pk-ad-password">{{ ad4.password }} <span class="ww-req">{{ c.req }}</span></label>
                    <input class="ww-input" id="pk-ad-password" name="password" type="password" autocomplete="current-password" [value]="password()"
                      [attr.aria-invalid]="dErr()['password'] ? 'true' : null" [attr.aria-describedby]="dErr()['password'] ? 'pk-ad-password-e' : null" (input)="password.set($any($event.target).value)" />
                    @if (dErr()['password']) { <span class="ww-error" id="pk-ad-password-e">{{ dErr()['password'] }}</span> }</div>
                  <div class="ww-field" [class.is-invalid]="dErr()['code']"><label for="pk-ad-code">{{ ad4.code }} <span class="ww-req">{{ c.req }}</span></label>
                    <input class="ww-input" id="pk-ad-code" name="secondFactorCode" type="text" inputmode="numeric" autocomplete="one-time-code" maxlength="6" [value]="secondFactor()"
                      [attr.aria-invalid]="dErr()['code'] ? 'true' : null" [attr.aria-describedby]="dErr()['code'] ? 'pk-ad-code-e' : null" (input)="secondFactor.set($any($event.target).value)" />
                    @if (dErr()['code']) { <span class="ww-error" id="pk-ad-code-e">{{ dErr()['code'] }}</span> }</div>
                </fieldset>
              }
              <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="dismiss('pack-addendum')">{{ c.cancel }}</button>
                <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ adSign() ? ad4.signTitle : d.addAddendum }}</button></div>
            </form>
          </ww-wo-dialog>
        }
        @case ('corrective') {
          <ww-wo-dialog [heading]="r6.corrective.title" [intro]="r6.corrective.intro" (dismissed)="dismiss('pack-corrective')">
            <form data-ww-form="pack-corrective" class="ww-form pk-dialog" (submit)="$event.preventDefault(); createCorrective(r)" novalidate>
              @if (dialogError(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ f }}</p></div> }
              <div class="ww-field" [class.is-invalid]="dErr()['title']"><label for="pk-cw-title">{{ r6.corrective.woTitle }} <span class="ww-req">{{ c.req }}</span></label>
                <input class="ww-input" id="pk-cw-title" name="title" type="text" [attr.maxlength]="woTitleMax" [value]="cwTitle()" [attr.aria-invalid]="dErr()['title'] ? 'true' : null"
                  [attr.aria-describedby]="dErr()['title'] ? 'pk-cw-title-e' : null" (input)="cwTitle.set($any($event.target).value)" />
                @if (dErr()['title']) { <span class="ww-error" id="pk-cw-title-e">{{ dErr()['title'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="dErr()['description']"><label for="pk-cw-desc">{{ r6.corrective.description }} <span class="ww-req">{{ c.opt }}</span></label>
                <textarea class="ww-textarea" id="pk-cw-desc" name="description" rows="3" [attr.maxlength]="woDescriptionMax" [value]="cwDescription()" [attr.aria-invalid]="dErr()['description'] ? 'true' : null"
                  [attr.aria-describedby]="dErr()['description'] ? 'pk-cw-desc-e' : null" (input)="cwDescription.set($any($event.target).value)"></textarea>
                @if (dErr()['description']) { <span class="ww-error" id="pk-cw-desc-e">{{ dErr()['description'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="dErr()['priority']"><label for="pk-cw-pri">{{ r6.corrective.priority }} <span class="ww-req">{{ c.req }}</span></label>
                <select class="ww-select" id="pk-cw-pri" name="priorityId" [attr.aria-invalid]="dErr()['priority'] ? 'true' : null"
                  [attr.aria-describedby]="dErr()['priority'] ? 'pk-cw-pri-e' : priorities().length ? null : 'pk-cw-pri-h'" (change)="cwPriority.set($any($event.target).value)">
                  <option value="" [selected]="!cwPriority()">{{ r6.corrective.choosePriority }}</option>
                  @for (p of priorities(); track p.valueId) { <option [value]="p.valueId" [selected]="cwPriority() === p.valueId">{{ p.label }}</option> }
                </select>
                @if (!priorities().length) { <span class="ww-hint" id="pk-cw-pri-h">{{ r6.corrective.noPriorities }}</span> }
                @if (dErr()['priority']) { <span class="ww-error" id="pk-cw-pri-e">{{ dErr()['priority'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="dErr()['dueOn']"><label for="pk-cw-due">{{ r6.corrective.dueOn }} <span class="ww-req">{{ c.opt }}</span></label>
                <input class="ww-input" id="pk-cw-due" name="dueOn" type="date" [value]="cwDue()" [attr.aria-invalid]="dErr()['dueOn'] ? 'true' : null"
                  [attr.aria-describedby]="dErr()['dueOn'] ? 'pk-cw-due-e' : null" (input)="cwDue.set($any($event.target).value)" />
                @if (dErr()['dueOn']) { <span class="ww-error" id="pk-cw-due-e">{{ dErr()['dueOn'] }}</span> }</div>
              <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="dismiss('pack-corrective')">{{ c.cancel }}</button>
                <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ r6.corrective.create }}</button></div>
            </form>
          </ww-wo-dialog>
        }
        @case ('reopen') {
          <ww-wo-dialog [heading]="d.reopenTitle" [intro]="d.reopenIntro" (dismissed)="dismiss('pack-reopen')">
            <form data-ww-form="pack-reopen" class="ww-form pk-dialog" (submit)="$event.preventDefault(); reopen(r)" novalidate>
              @if (dialogError(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ f }}</p></div> }
              <div class="ww-field" [class.is-invalid]="dErr()['reason']"><label for="pk-ro-reason">{{ d.reason }} <span class="ww-req">{{ c.req }}</span></label>
                <textarea class="ww-textarea" id="pk-ro-reason" name="reason" rows="3" maxlength="1000" [value]="roReason()" [attr.aria-invalid]="dErr()['reason'] ? 'true' : null"
                  (input)="roReason.set($any($event.target).value)"></textarea>
                @if (dErr()['reason']) { <span class="ww-error">{{ dErr()['reason'] }}</span> }</div>
              <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="dismiss('pack-reopen')">{{ c.cancel }}</button>
                <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ d.reopen }}</button></div>
            </form>
          </ww-wo-dialog>
        }
      }
    } @else { <div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class PackDetailPage implements OnInit {
  readonly d = pk.detail;
  readonly f = pk.form;
  readonly l = pk.list;
  readonly c = pk.common;
  readonly q = sg.pack;
  readonly session = inject(Session);
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly destroyRef = inject(DestroyRef);
  private readonly dirty = inject(DirtyTracker);
  private readonly saved = inject(Saved);
  /**
   * Run 12 R6b (F1016, RS privacy): the record was read as its creator through the owner-visible exception alone: the page is read-only on the
   * record's own fields - no action is offered and none of the slot, signature, entry, link, retention or people reads is asked (the server
   * keeps them the unknown-id 404).
   */
  readonly ownerView = computed(() => this.record()?.ownerView === true);
  private readonly verbs = {
    edit: this.session.can('pack_records.edit'), sign: this.session.can('pack_records.sign'), administer: this.session.can('pack_records.administer'),
    export: this.session.can('records.export'), hold: this.session.can('records.administer'), approve: this.session.can('pack_records.approve'),
    order: this.session.can('work_orders.create'), reports: this.session.can('reports.export'),
    // Run 15 Gate 4 (walkthrough D18): the record's people answer only a write right on the record (pack_records.edit, create or sign; the
    // server's PeopleRecordWithTypeAsync, else the unknown-id 404), so a read-only viewer (an external auditor) never asks for them
    people: ['pack_records.edit', 'pack_records.create', 'pack_records.sign'].some((k) => this.session.can(k)),
  };
  get canEdit(): boolean { return this.verbs.edit && !this.ownerView(); }
  get canSign(): boolean { return this.verbs.sign && !this.ownerView(); }
  get canAdminister(): boolean { return this.verbs.administer && !this.ownerView(); }
  get canExport(): boolean { return this.verbs.export && !this.ownerView(); }
  get canHold(): boolean { return this.verbs.hold && !this.ownerView(); }
  get canApprove(): boolean { return this.verbs.approve && !this.ownerView(); }
  /** Run 12 R6 (SAF-66 AC1): the order is created as the person (work_orders.create at its location, checked by the server). */
  get canCreateOrder(): boolean { return this.verbs.order && !this.ownerView(); }
  /** Run 12 R6 (SAF-69, F531): the packet needs records.export (at the record's site) and reports.export; the server decides the site. */
  get canPacket(): boolean { return this.verbs.export && this.verbs.reports && !this.ownerView(); }
  readonly r6 = s6;
  readonly r7 = food.r7;
  readonly r8 = food.r8; // Run 15 R8 (FDA-49)
  /** Run 15 R7 (FDA-42): the last write was refused as sealed regulated with an addendum path. */
  readonly sealedAddendum = signal(false);
  /** Run 15 R7 (FDA-36): the warnings of the last signature answer. */
  readonly signWarnings = signal<string[]>([]);
  readonly foodPanel = computed(() => {
    const r = this.record();
    return !!r && !this.ownerView() && (FOOD_R7_TYPES.includes(r.recordTypeCode) || layoutOffers(r.layout).length > 0);
  });
  readonly woTitleMax = WO_TITLE_MAX;
  readonly woDescriptionMax = WO_DESCRIPTION_MAX;
  /** Run 12 R6 (SAF-66, F909): the open items of the last refused close. */
  readonly closeOpen = signal<string[]>([]);
  /** Run 12 R6 (SAF-68, F912): the record's retention; null until read or when it cannot be read (nothing shown). */
  readonly retention = signal<PackRetention | null>(null);
  /** Run 12 R6 (SAF-66 AC1): the corrective work order dialog (title, description, priority, due on) and the last order made. */
  readonly cwTitle = signal('');
  readonly cwDescription = signal('');
  readonly cwPriority = signal('');
  readonly cwDue = signal('');
  readonly priorities = signal<{ valueId: string; label: string }[]>([]);
  readonly orderMade = signal<CorrectiveWorkOrder | null>(null);
  private readonly linksPanel = viewChild<PackLinksPanel>('links');
  private correctiveOp = operationId();
  readonly ins = saf.inspection;
  code = '';
  private id = '';
  readonly type = signal<PackType | null>(null);
  /** Run 13 R3 (FLT-38): the print and summary links of a layout with a print_template (layout data). */
  readonly pl = { print: 'Print', summary: 'Summary' } as const;
  readonly printable = computed(() => !!(this.record()?.layout as Record<string, unknown> | null | undefined)?.['printTemplate']);
  readonly record = signal<PackRecord | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly values = signal<Record<string, string | boolean>>({});
  readonly err = signal<Record<string, string>>({});
  readonly saveError = signal<string | null>(null);
  readonly conflict = signal(false);
  readonly actionError = signal<string | null>(null);
  readonly notice = signal<string | null>(null);
  /** Run 9 R4-FIX2 K650 (b): the sentence after the operation-id-reused 422 on a signing (check the reloaded record's signatures). */
  readonly caution = signal<string | null>(null);
  readonly exportNotice = signal(false);
  readonly exporting = signal(false);
  readonly busy = signal(false);
  readonly toStatus = signal('');
  readonly statusErr = signal<string | null>(null);
  readonly asking = signal<Ask>(null);
  readonly dialogError = signal<string | null>(null);
  readonly dErr = signal<Record<string, string>>({});
  readonly meaning = signal('');
  readonly password = signal('');
  readonly secondFactor = signal('');
  readonly adField = signal('');
  readonly adValue = signal('');
  readonly adReason = signal('');
  readonly roReason = signal('');
  // Run 9 R3 (PEN-20, PEN-21, PEN-26, PEN-27): the slots, the record signatures with slot and hash prefix, the group roster, the slot dialog
  readonly slots = signal<SlotState[] | null>(null);
  /** Run 9 R4-FIX3 Z5: the failed slots read (an error with a retry; no signing action is offered without the slots). */
  readonly slotsError = signal<ApiError | null>(null);
  readonly sigs = signal<PackSignature[] | null>(null);
  readonly pending = signal<PendingSigner[]>([]);
  readonly slotOpen = signal<SlotState | null>(null);
  readonly policy = signal<SlotPolicy | null>(null);
  /** Run 15 R1 (REC-08, REC-09): the record-level policy (GET /pack-records/{id}/signature-policy without a slot) of the Sign dialog. */
  readonly signPolicy = signal<SignPolicyFields | null>(null);
  /** The active meanings of the record-level policy; null while unanswered or from an older answer (the text box then stays). */
  readonly meanings = computed(() => meaningChoices(this.signPolicy()));
  readonly rm = rr.manifest;
  readonly overrideReason = signal('');
  // Run 13 R4 (FLT-46-AC2): the qualification warning of a slot signature (409 qualification_warning): a reason signs anyway
  readonly qualAsked = signal(false);
  readonly qualReason = signal('');
  readonly qualLabel = sg.pack.qualReason; // Run 13 fix round 2 (A6): from the strings module
  // Run 9 R3-FIX2 Z1: one id per slot signing operation: kept for the retry after an answer that is not definitive (status 0, timeout, 5xx);
  // new after a success, a definitive refusal (4xx) or a new opening of the dialog
  private slotOp = operationId();
  // Run 9 R3-FIX X2: the record sign and addendum routes require X-Client-Operation-Id (one id per dialog opening; a retry after a refusal gets a new one)
  private dialogOp = operationId();

  /** Run 12 R1f (F629, F630): the record's own layout (the API's), else the type's fields, else the record's own values. */
  readonly fields = computed<PackField[]>(() => layoutFields(this.record()?.layout, this.type(), this.record()?.fields));
  readonly stampFields = computed(() => stampFieldsOf(this.record()?.layout));
  /** Run 12 R1e (SAF-23, S5f): a locked record (signed) or a closed one is never edited; its edit actions are not offered. */
  readonly sealed = computed(() => this.closed() || !!this.record()?.lockedAt);
  /** Run 12 R3 (B-11): the fields drawn now (a required_when field while its condition holds over the stored and typed values). */
  readonly shown = computed(() => shownFields(this.fields(), { ...(this.record()?.fields ?? {}), ...this.values() }, this.err()));
  /** Run 12 R3 (F503): what the refused final signature named (field codes, or an entry kind needed at certify). */
  readonly missing = signal<string[]>([]);
  /**
   * Run 12 R3 (F750): the eligible inspectors of the record, read with its signing state: a record with an inspector slot answers 200 (the
   * panel and, once locked, the certificate link are offered); any other answers 404 (null: nothing shown). No record type is named here.
   * Run 12 RF D (O-1): asked only when the record's eligibleInspectorsApplicable is true (data from the server; missing means not asked).
   */
  readonly inspectors = signal<InspectorsState | null>(null);
  /** Run 12 R3 (SAF-31): a layout with the deviation entry kind draws it in the deviations panel, not in the generic entries panel. */
  readonly hasDeviations = computed(() => (this.record()?.layout?.entryKinds ?? []).some((k) => k.code === DEVIATION_KIND));
  readonly skipKinds = computed(() => (this.hasDeviations() ? [DEVIATION_KIND] : []));
  readonly me = computed(() => this.session.me()?.user.id ?? '');
  /** Run 12 R3 (stack rules, F718 as the permits): the zone of the record's site; datetime fields are shown and read on its wall clock. */
  readonly zone = computed(() => siteZone(this.session.me(), this.record()?.siteId));
  readonly pp = saf.packPanels;
  /** The people a user_ref field chooses from (read once per record, only when the layout has one; Run 12 R6b F1017). */
  readonly people = signal<{ id: string; name: string }[]>([]);
  private peopleFor = '';
  lockedLine = (at: string) => fmt(saf.packPanels.lockedBody, { time: dateIn(at, this.session.me()?.organization.defaultTimeZone) });
  /** Run 9 R3-FIX2 Z2: the legacy single Sign (a type without slots) only once the slots call answered, and answered with none. */
  readonly legacySign = computed(() => {
    const x = this.slots();
    return this.canSign && x !== null && x.length === 0;
  });
  readonly closed = computed(() => {
    const r = this.record();
    if (!r) return false;
    return !!r.closedAt || !!this.type()?.statuses.find((s) => s.code === r.status)?.closing;
  });
  readonly nextStatuses = computed(() => (this.type()?.statuses ?? []).filter((s) => s.code !== this.record()?.status));
  readonly part11 = computed(() => levelOf(this.type()) === 'part11');
  /** The authenticator code is asked when the policy needs a second factor (K523); without a policy answer, at the Part 11 style level. */
  readonly codeAsked = computed(() => {
    const p = this.policy();
    return p ? p.requires.includes('second_factor') || p.componentsRequired >= 2 : this.part11();
  });
  /** The override reason box is offered whenever the slot's rule allows an override; it is required when the slot shows blocked. */
  readonly overrideAsked = computed(() => !!this.slotOpen()?.allowOverride);
  readonly overrideRequired = computed(() => this.overrideAsked() && this.slotOpen()?.state === 'blocked');
  readonly adKind = computed(() => this.fields().find((x) => x.code === this.adField())?.kind ?? 'text');
  readonly adChoices = computed(() => {
    const x = this.fields().find((y) => y.code === this.adField());
    if (x?.kind === 'bool') return [{ value: 'true', label: pk.form.yes }, { value: 'false', label: pk.form.no }];
    // Run 12 R6 (S33): a list field's addendum takes an active value of its list (the held one is the old value)
    if (x?.kind === 'list') return listChoices(x, null).map((o) => ({ value: o.code, label: o.label }));
    return (x?.choices ?? []).map((o) => ({ value: o, label: o }));
  });
  /** Run 12 R6b (F1016): the record's own status by the answer's statusLabel when the type does not name it (an owner view has no type). */
  label = (code: string) => {
    const r = this.record();
    return r && code === r.status && r.statusLabel && !this.type()?.statuses.some((s) => s.code === code) ? r.statusLabel : statusLabel(this.type(), code);
  };
  tone = (code: string) => statusTone(this.type(), code);
  levelLabel = levelText;
  siteName = (r: PackRecord) => r.siteName ?? this.session.me()?.sites.find((x) => x.id === r.siteId)?.name ?? this.c.dash;
  fieldLabel = (code: string | null) => (code ? (this.fields().find((x) => x.code === code)?.label ?? code) : this.c.dash);
  /** Run 12 R6 (S33): an addendum value of a list field by its label; any other value as stored. */
  valueLabel = (code: string | null, v: string | null) => {
    if (v === null || v === undefined || v === '') return this.c.dash;
    const f = code ? this.fields().find((x) => x.code === code) : undefined;
    return f?.kind === 'list' ? listLabel(f, v) : v;
  };
  /** Run 12 R6b (F1016): a field of an owner view as text (a person field says only that one is recorded: no people read in an owner view). */
  ownerValue = (x: PackField): string => {
    const v = this.values()[x.code];
    if (x.kind === 'bool') return v === true ? pk.form.yes : pk.form.no;
    if (v === undefined || v === null || v === '' || v === false) return this.c.dash;
    if (x.kind === 'list') return listLabel(x, v);
    if (x.kind === 'user_ref') return this.d.personRecorded;
    if (x.kind === 'datetime') return `${String(v).replace('T', ' ')} (${this.zone()})`;
    return String(v);
  };
  retentionLine = (rt: PackRetention) => (rt.retainUntil ? `${fmt(s6.retention.keptUntil, { date: rt.retainUntil })}. ${rt.text}` : rt.text);
  madeLine = (o: CorrectiveWorkOrder) => fmt(s6.corrective.created, { number: o.workOrderNumber });
  openOrderLine = (o: CorrectiveWorkOrder) => fmt(s6.corrective.open, { number: o.workOrderNumber });
  /** Run 12 R6 (SAF-69): the packets page hand-over (?record=kind:id and the title as its label: the page reads nothing of the record). */
  packetQuery = (r: PackRecord, kind: string) => ({ record: `${kind}:${r.id}`, label: r.title });
  addedBy = (a: PackAddendum) => a.createdByName ?? a.addedByName ?? this.c.dash;
  addedAt = (a: PackAddendum) => a.createdAt ?? a.addedAt ?? null;
  slotN = (n: number) => fmt(sg.common.slotN, { n });
  signSlotText = (n: number) => fmt(sg.pack.signSlot, { n });
  readonly r2 = rr2;
  /** Run 15 R2 (C5): "Needs one of: ..." for a slot with role templates, null without. */
  templatesText = (x: SlotState) => {
    const t = templatesOf(x.requiredTemplates);
    return t.length ? fmt(rr2.slots.templates, { list: t.join(', ') }) : null;
  };
  /**
   * Run 12 R3 (SAF-26, SAF-29, SAF-32): the action of a slot by its meaning (data of the slot rule): acknowledged -> Acknowledge, certified
   * -> Certify, approved -> Approve; any other meaning keeps "Sign slot N".
   */
  slotAction = (x: SlotState) => ({ acknowledged: this.ins.acknowledge, certified: this.ins.certify, approved: this.ins.approve } as Record<string, string>)[x.meaning] ?? this.signSlotText(x.slotNo);
  slotActionName = (x: SlotState) => (this.slotAction(x) === this.signSlotText(x.slotNo) ? null : this.slotAction(x) + ' (' + this.slotN(x.slotNo) + ')');
  /** Run 12 R3 (S36, SAF-29-AC2): a signature given after the record was locked (the roster's review after the certification). */
  afterLock = (at: string | null | undefined) => {
    const locked = this.record()?.lockedAt;
    return !!at && !!locked && new Date(at).getTime() > new Date(locked).getTime();
  };
  missingLabel = (code: string) => this.fields().find((f) => f.code === code)?.label
    ?? (this.record()?.layout?.entryKinds ?? []).find((k) => k.code === code)?.label ?? labelOf(code);
  slotTitle = (x: SlotState) => fmt(sg.pack.dialogSlot, { n: x.slotNo, label: x.label });
  stateLabel = (st: string) => ({ open: sg.pack.open, blocked: sg.pack.blocked, signed: sg.pack.signed, complete: sg.pack.complete } as Record<string, string>)[st] ?? st;
  sigList = (r: PackRecord): PackSignature[] => this.allSigs(r).filter((g) => !isAddendumSignature(g));
  private allSigs = (r: PackRecord): PackSignature[] => this.sigs() ?? r.signatures ?? [];
  /** Run 15 R4 (REC-50, D6): the layout's addendum_signature (null when absent or not required) and the 422 that asks it all the same. */
  readonly adRule = computed(() => addendumSignatureOf(this.record()?.layout));
  readonly adAsked = signal(false);
  readonly adSign = computed(() => !!this.adRule() || this.adAsked());
  readonly ad4 = rr4.addendum;
  adSignIntro = () => fmt(this.ad4.signIntro, { meaning: this.adRule()?.meaning ?? this.ad4.meaningDefault });
  /** The addenda table shows the signature column when the type signs addenda or one addendum carries a signature. */
  readonly adSigned = computed(() => {
    const r = this.record();
    return !!this.adRule() || (!!r && (r.addenda ?? []).some((a) => !!addendumSignature(a, this.allSigs(r))));
  });
  addendumSigText = (a: PackAddendum, r: PackRecord) => {
    const g = addendumSignature(a, this.allSigs(r));
    if (!g) return this.ad4.unsigned;
    const time = g.signedAt ? dateIn(g.signedAt, this.session.me()?.organization.defaultTimeZone) : this.c.dash;
    return g.meaning ? fmt(this.ad4.signedMeaning, { name: g.name || this.c.dash, time, meaning: g.meaning }) : fmt(this.ad4.signedBy, { name: g.name || this.c.dash, time });
  };
  /** Run 15 R4 (REC-48, D3): the documents of the last 409 policy_ack_required in a dialog (links to acknowledge them). */
  readonly gateDocs = signal<GateDocument[]>([]);
  signersOf = (x: SlotState) => (x.signatures ?? (this.sigs() ?? this.record()?.signatures ?? []).filter((g) => g.slotNo === x.slotNo)).map((g) => g.signerName).join(', ');

  ngOnInit(): void {
    const sub = this.route.paramMap.subscribe((p) => {
      this.code = p.get('typeCode') ?? '';
      const id = p.get('id') ?? '';
      // Run 9 R3-FIX2 Z4: another record: nothing of the previous one's signing state is kept while its own reads are pending
      if (id !== this.id) this.clearSigning();
      this.id = id;
      void this.load();
    });
    this.destroyRef.onDestroy(() => sub.unsubscribe());
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    this.saveError.set(null);
    this.conflict.set(false);
    const id = this.id;
    try {
      const [types, r] = await Promise.all([this.api.get<unknown>('/pack-records/types'), this.api.get<PackRecord>(`/pack-records/${id}`)]);
      if (id !== this.id) return; // Run 9 R3-FIX2 Z4: the route moved on; the answer for the record left behind is ignored
      this.type.set(itemsOf<PackType>(types).find((t) => t.code === (r.recordTypeCode || this.code)) ?? null);
      this.show(r);
      if (r.ownerView === true) this.clearSigning(); // Run 12 R6b (F1016): an owner view asks none of the panel reads
      else this.loadSigning(r);
    } catch (e) {
      if (id === this.id) this.loadError.set(e as ApiError);
    }
  }

  /**
   * The slots, signatures and roster, each on its own (a type without slots answers an empty list; a failure leaves the R2 view). Run 9
   * R3-FIX2 Z4: each answer is tied to the record it was asked for; an answer for a record the route has left is ignored.
   */
  private loadSigning(r: PackRecord): void {
    const id = r.id;
    const mine = () => id === this.id;
    this.readSlots(id);
    // Run 12 R6 (SAF-68, F912): the record's retention; a failure shows nothing (the record stays readable)
    void this.api.get<PackRetention>(`/pack-records/${id}/retention`).then((x) => mine() && this.retention.set(x && typeof x.text === 'string' ? x : null),
      () => mine() && this.retention.set(null));
    // Run 12 RF D (O-1): the eligible inspectors are asked only when the record (already answered) says they apply; a missing flag = do not ask
    if (r.eligibleInspectorsApplicable === true) void readInspectors(this.api, id).then((x) => mine() && this.inspectors.set(x));
    else this.inspectors.set(null);
    void this.api.get<unknown>(`/pack-records/${id}/signatures`).then((b) => mine() && this.sigs.set(itemsOf<PackSignature>(b)), () => mine() && this.sigs.set(null));
    void this.api.get<unknown>(`/pack-records/${id}/signatures/pending`).then((b) => mine() && this.pending.set(itemsOf<PendingSigner>(b)), () => mine() && this.pending.set([]));
  }

  /** Run 9 R4-FIX3 Z5: the slots of the record; a failure shows an error with a retry (never the legacy Sign, never stale slots). */
  private readSlots(id: string): void {
    const mine = () => id === this.id;
    this.slotsError.set(null);
    void this.api.get<unknown>(`/pack-records/${id}/signature-slots`).then(
      (b) => {
        if (!mine()) return;
        this.slotsError.set(null);
        this.slots.set(itemsOf<SlotState>(b));
      },
      (e) => {
        if (!mine()) return;
        this.slots.set(null);
        this.slotsError.set(e as ApiError);
      },
    );
  }

  /** Run 9 R4-FIX3 Z5: reads the slots again after a failed read. */
  retrySlots(): void {
    const id = this.record()?.id;
    if (id) this.readSlots(id);
  }

  private clearSigning(): void {
    this.inspectors.set(null);
    this.retention.set(null);
    this.closeOpen.set([]);
    this.orderMade.set(null);
    this.slots.set(null);
    this.slotsError.set(null);
    this.sigs.set(null);
    this.pending.set([]);
    this.slotOpen.set(null);
    this.policy.set(null);
    this.signPolicy.set(null);
  }

  /** Run 15 R1 (REC-08, REC-09): opens the record-level Sign dialog and asks its policy (the meanings and the signing lines). */
  askSign(r: PackRecord): void {
    this.ask('sign');
    this.signPolicy.set(null);
    const id = r.id;
    void this.api.get<SignPolicyFields>(`/pack-records/${id}/signature-policy`).then((p) => {
      if (this.asking() === 'sign' && this.record()?.id === id && p && typeof p === 'object') this.signPolicy.set(p);
    }, () => undefined);
  }

  /** Opens the slot dialog and asks the policy for this record and slot (pack_records.sign; without an answer the level decides). */
  askSlot(r: PackRecord, x: SlotState): void {
    this.ask('slot');
    this.resetQualification(); // Run 13 fix round 2 (A6): a new opening asks the qualification reason only after the server does
    this.overrideReason.set('');
    this.policy.set(null);
    this.slotOp = operationId();
    this.slotOpen.set(x);
    void this.api.get<SlotPolicy>(`/pack-records/${r.id}/signature-policy`, { slotNo: x.slotNo }).then((p) => {
      if (this.slotOpen() === x && p && Array.isArray(p.requires)) this.policy.set(p);
    }, () => undefined);
  }

  async signSlot(r: PackRecord, x: SlotState): Promise<void> {
    const e: Record<string, string> = {};
    if (!this.password()) e['password'] = sg.pack.passwordRequired;
    if (this.codeAsked() && !/^\d{6}$/.test(this.secondFactor().trim())) e['code'] = sg.pack.codeRequired;
    const ov = this.overrideReason().trim();
    if (this.overrideRequired() ? ov.length < 3 : ov.length > 0 && ov.length < 3) e['override'] = sg.pack.overrideRequired;
    const qr = this.qualReason().trim();
    if (this.qualAsked() && qr.length < 3) e['qual'] = sg.pack.qualReasonRequired; // Run 13 fix round 2 (A6): from the strings module
    this.dErr.set(e);
    if (Object.keys(e).length) return;
    await this.dialogWrite('pack-sign', async () => {
      try {
        this.signWarnings.set([]);
        const answer = await this.api.post<unknown>(`/pack-records/${r.id}/signatures`, {
          slotNo: x.slotNo, recordVersion: r.recordVersion, password: this.password(), secondFactorCode: this.codeAsked() ? this.secondFactor().trim() : null,
          overrideReason: this.overrideAsked() && ov ? ov : null, qualificationAckReason: this.qualAsked() ? qr : null,
        }, { 'X-Client-Operation-Id': this.slotOp });
        this.signWarnings.set(warningsOf(answer)); // Run 15 R7 (FDA-36)
      } catch (err) {
        if (!keepsOperation(err)) this.slotOp = operationId(); // Run 9 R3-FIX2 Z1: only a definitive refusal ends the operation
        if (refusal(err as ApiError).code === 'qualification_warning') this.qualAsked.set(true);
        throw err;
      }
      this.qualAsked.set(false);
      this.qualReason.set('');
      this.slotOp = operationId();
      this.slotOpen.set(null);
      this.closeOpen.set([]); // Run 12 R6b (O-2): the refused close described the record before this signature
      this.notice.set(fmt(sg.pack.signedNotice, { n: x.slotNo }));
      // Run 13 R3 close (live E2E): a signature can open linked work orders (FLT-39 failed components), so the Links panel is read again
      void this.linksPanel()?.load(r.id);
    });
  }

  private show(r: PackRecord): void {
    const before = this.record();
    this.record.set(r);
    // Run 12 R6b (R6-D3, F1017, RS identity): the record's people (GET /pack-records/{id}/people, its detail rule, id and name only), once per
    // record and never GET /users (users.view); an owner view and a viewer without a write right ask nothing (read-only, F1016; Run 15 G4 D18)
    if (this.peopleFor !== r.id && r.ownerView !== true && this.verbs.people && this.fields().some((f) => f.kind === 'user_ref')) {
      const id = r.id;
      this.peopleFor = id;
      this.people.set([]);
      void this.api.get<unknown>(`/pack-records/${id}/people`).then((b) => this.peopleFor === id && this.people.set(peopleOf(b)), () => undefined);
    }
    const v: Record<string, string | boolean> = {};
    for (const f of this.fields()) v[f.code] = formValue(f, r.fields?.[f.code], this.zone());
    this.values.set(v);
    this.err.set({});
    // Run 12 R6b (O-2): a status chosen while the same record was read again (after a signature) is kept while it is still a move from the
    // record's status; a moved, another or a first record starts with no choice
    const kept = this.toStatus();
    if (!(before?.id === r.id && kept && kept !== r.status && (this.type()?.statuses ?? []).some((s) => s.code === kept))) this.toStatus.set('');
  }

  setValue(e: { code: string; value: string | boolean }): void {
    this.values.set({ ...this.values(), [e.code]: e.value });
  }

  async save(r: PackRecord): Promise<void> {
    const e = fieldErrors(this.fields(), this.values());
    this.err.set(e);
    if (Object.keys(e).length || this.busy()) return;
    this.busy.set(true);
    this.saveError.set(null);
    this.conflict.set(false);
    this.sealedAddendum.set(false);
    try {
      // a fields_schema type sends every field (as before); a record drawn from its layout sends only the changed fields (Run 12 R1f)
      const own = sendsAllFields(r.layout, this.type());
      const fields = own ? wireFields(this.fields(), this.values(), this.zone()) : changedFields(this.fields(), r.fields, this.values(), this.zone());
      const next = await this.api.patch<PackRecord>(`/pack-records/${r.id}`, { fields, rowVersion: r.rowVersion });
      this.dirty.clear('pack-record');
      this.missing.set([]);
      this.saved.saved(pk.form.saved);
      this.show(next);
    } catch (x) {
      const ex = x as ApiError;
      this.sealedAddendum.set(!!addendumPathOf(x)); // Run 15 R7 (FDA-42)
      // the person's values stay in the form: a concurrent save or a sealed record is explained, never silently overwritten
      this.conflict.set(ex.status === 409 && refusal(x).code !== 'record_sealed' && !addendumPathOf(x));
      if (ex.kind === 'validation' && Object.keys(ex.fieldErrors()).length) this.err.set(ex.fieldErrors());
      // Run 12 R3 (SAF-26, SAF-27): a coded refusal that names a field (inspector_not_eligible: performed_by; marker_approver_not_permitted:
      // approver, by the layout's rule) shows under that field with the server's sentence; it is not a concurrent-save conflict
      const coded = codedFieldErrors(x, this.fields(), r.layout);
      // Run 15 R8 (FDA-47): a late entry without its reason (the margin in words) or a future time: the readable text under its field, focus there
      const occ = occurrenceRefusal(x);
      if (occ?.field) {
        this.err.set({ ...this.err(), ...coded, [occ.field]: occ.text });
        this.conflict.set(false);
        this.saveError.set(occ.text);
        const id = 'pf-' + occ.field;
        setTimeout(() => document.getElementById(id)?.focus());
        return;
      }
      if (Object.keys(coded).length) {
        this.err.set({ ...this.err(), ...coded });
        this.conflict.set(false);
        this.saveError.set(messageOf(x, pk.form.saveFailed));
        return;
      }
      this.saveError.set(messageOf(x, ex.status === 409 ? pk.detail.conflict : pk.form.saveFailed));
    } finally {
      this.busy.set(false);
    }
  }

  async changeStatus(r: PackRecord): Promise<void> {
    if (!this.toStatus()) {
      this.statusErr.set(pk.detail.statusRequired);
      return;
    }
    this.statusErr.set(null);
    this.closeOpen.set([]);
    await this.write(async () => {
      const to = this.toStatus();
      let next: PackRecord;
      try {
        next = await this.api.post<PackRecord>(`/pack-records/${r.id}/status`, { toStatus: to, reason: null });
      } catch (x) {
        this.closeOpen.set(closeItemsOf(x)); // Run 12 R6 (F909): each open item listed; the chosen status stays for the next attempt
        throw x;
      }
      this.dirty.clear('pack-status');
      this.notice.set(fmt(pk.detail.statusChanged, { status: this.label(to) }));
      this.exportNotice.set(false);
      if (next && typeof next === 'object' && 'fields' in next) this.show(next);
      else await this.load();
    });
  }

  ask(what: Ask): void {
    this.dialogError.set(null);
    this.dErr.set({});
    this.meaning.set('');
    this.password.set('');
    this.secondFactor.set('');
    this.adField.set('');
    this.adValue.set('');
    this.adReason.set('');
    this.roReason.set('');
    this.gateDocs.set([]);
    this.adAsked.set(false);
    this.dialogOp = operationId();
    this.asking.set(what);
  }

  /** Run 12 R6 (SAF-66 AC1): opens the corrective work order dialog (a new operation; the priorities are read once). */
  askCorrective(): void {
    this.ask('corrective');
    this.cwTitle.set('');
    this.cwDescription.set('');
    this.cwPriority.set('');
    this.cwDue.set('');
    this.correctiveOp = operationId();
    if (!this.priorities().length) {
      void this.api.get<{ priorities?: { valueId: string; label: string; rank?: number }[] }>('/work-orders/lookups').then((l) => this.priorities.set(
        [...(l?.priorities ?? [])].sort((a, b) => (a.rank ?? 0) - (b.rank ?? 0)).map((p) => ({ valueId: p.valueId, label: p.label }))), () => undefined);
    }
  }

  /**
   * Run 12 R6 (SAF-66 AC1, F920, F980): POST /pack-records/{id}/corrective-work-orders with X-Client-Operation-Id (kept for the retry after an
   * answer that was not definitive). Field errors under their fields; 409 record_sealed (a closed record) and the person-only refusal in the
   * dialog with the person's entries kept; success closes the dialog, names the order and reads the links again.
   */
  async createCorrective(r: PackRecord): Promise<void> {
    const e: Record<string, string> = {};
    const title = this.cwTitle().trim();
    if (!title) e['title'] = s6.corrective.titleRequired;
    else if (title.length > WO_TITLE_MAX) e['title'] = fmt(s6.corrective.titleLong, { max: WO_TITLE_MAX });
    if (!this.cwPriority()) e['priority'] = s6.corrective.priorityRequired;
    this.dErr.set(e);
    if (Object.keys(e).length || this.busy()) return;
    this.busy.set(true);
    this.dialogError.set(null);
    this.orderMade.set(null);
    const body = { title, description: this.cwDescription().trim() || null, priorityId: this.cwPriority(), assetId: r.assetId ?? null, dueOn: this.cwDue() || null };
    try {
      const made = await this.api.post<CorrectiveWorkOrder>(`/pack-records/${r.id}/corrective-work-orders`, body, { 'X-Client-Operation-Id': this.correctiveOp });
      this.correctiveOp = operationId();
      this.dirty.clear('pack-corrective');
      this.asking.set(null);
      this.orderMade.set(made);
      void this.linksPanel()?.load(r.id);
    } catch (x) {
      if (!keepsOperation(x)) this.correctiveOp = operationId();
      const ex = x as ApiError;
      if (ex.kind === 'validation') {
        const names: Record<string, string> = { title: 'title', description: 'description', priorityId: 'priority', dueOn: 'dueOn' };
        const out: Record<string, string> = {};
        for (const [k, v] of Object.entries(ex.fieldErrors())) if (names[k] && !out[names[k]]) out[names[k]] = v;
        this.dErr.set(out);
      }
      this.dialogError.set(messageOf(x, pk.detail.failed));
      if (refusal(x).code === 'record_sealed') await this.load(); // the record closed meanwhile: its actions follow the reloaded state
    } finally {
      this.busy.set(false);
    }
  }

  dismiss(key: string): void {
    this.dirty.clear(key);
    this.password.set('');
    this.secondFactor.set('');
    this.resetQualification(); // Run 13 fix round 2 (A6): a closed dialog keeps no qualification reason
    this.asking.set(null);
  }

  /** Run 13 fix round 2 (A6): the slot dialog's qualification reason box and its text start empty at every opening and closing. */
  private resetQualification(): void {
    this.qualAsked.set(false);
    this.qualReason.set('');
  }

  async sign(r: PackRecord): Promise<void> {
    const e: Record<string, string> = {};
    if (!this.meaning().trim()) e['meaning'] = pk.detail.meaningRequired;
    if (!this.password()) e['password'] = pk.detail.passwordRequired;
    if (this.part11() && !/^\d{6}$/.test(this.secondFactor().trim())) e['code'] = pk.detail.codeRequired;
    this.dErr.set(e);
    if (Object.keys(e).length) return;
    await this.dialogWrite('pack-sign', async () => {
      try {
        this.signWarnings.set([]);
        const answer = await this.api.post<unknown>(`/pack-records/${r.id}/sign`, { meaning: this.meaning().trim(), password: this.password(), secondFactorCode: this.part11() ? this.secondFactor().trim() : null },
          { 'X-Client-Operation-Id': this.dialogOp });
        this.signWarnings.set(warningsOf(answer)); // Run 15 R7 (FDA-36)
      } catch (err) {
        this.dialogOp = operationId();
        throw err;
      }
      this.closeOpen.set([]); // Run 12 R6b (O-2): the refused close described the record before this signature
      this.notice.set(pk.detail.signed);
    });
  }

  async addAddendum(r: PackRecord): Promise<void> {
    const e: Record<string, string> = {};
    const field = this.fields().find((x) => x.code === this.adField());
    const value = this.adValue().trim();
    const reason = this.adReason().trim();
    if (!field) e['field'] = pk.detail.fieldRequired;
    if (!value) e['value'] = pk.detail.valueRequired;
    else if (field) {
      const fe = fieldErrors([{ ...field, required: true }], { [field.code]: value })[field.code];
      if (fe) e['value'] = fe;
    }
    if (reason.length < 3 || reason.length > 1000) e['reason'] = pk.detail.reasonRequired;
    const signing = this.adSign();
    if (signing && !this.password()) e['password'] = this.ad4.passwordRequired;
    if (signing && !/^\d{6}$/.test(this.secondFactor().trim())) e['code'] = this.ad4.codeRequired;
    this.dErr.set(e);
    if (Object.keys(e).length) return;
    await this.dialogWrite('pack-addendum', async () => {
      try {
        const body: Record<string, unknown> = { fieldCode: field!.code, newValue: value, reason };
        if (signing) Object.assign(body, { password: this.password(), secondFactorCode: this.secondFactor().trim() });
        await this.api.post(`/pack-records/${r.id}/addenda`, body, { 'X-Client-Operation-Id': this.dialogOp });
      } catch (err) {
        this.dialogOp = operationId();
        throw err;
      }
      this.notice.set(signing ? this.ad4.signed : pk.detail.added);
    });
  }

  async reopen(r: PackRecord): Promise<void> {
    const reason = this.roReason().trim();
    this.dErr.set(reason.length < 3 ? { reason: pk.detail.reopenReasonRequired } : {});
    if (reason.length < 3) return;
    await this.dialogWrite('pack-reopen', async () => {
      await this.api.post(`/pack-records/${r.id}/reopen`, { reason });
      this.notice.set(pk.detail.reopened);
    });
  }

  async exportRecord(r: PackRecord): Promise<void> {
    this.exporting.set(true);
    await this.write(async () => {
      const x = await this.api.post<{ id: string }>('/exports', {
        kind: 'single_record', entityType: 'pack_record', entityId: r.id, from: null, to: null, formats: ['readable', 'electronic'], deliveredTo: null,
      });
      let ref = x?.id ?? '';
      try {
        ref = (await this.api.get<{ reference?: string }>(`/exports/${x.id}`))?.reference ?? ref;
      } catch {
        // the export exists; its reference is only for the notice
      }
      this.notice.set(fmt(pk.detail.exported, { ref }));
      this.exportNotice.set(true);
    }, false);
    this.exporting.set(false);
  }

  /** A write from the page (status, export): the server's sentence on refusal; the record reloaded after. */
  private async write(call: () => Promise<void>, reload = true): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.actionError.set(null);
    this.notice.set(null);
    this.caution.set(null);
    this.exportNotice.set(false);
    this.sealedAddendum.set(false);
    try {
      await call();
      if (reload && !this.record()) await this.load();
    } catch (x) {
      this.sealedAddendum.set(!!addendumPathOf(x)); // Run 15 R7 (FDA-42)
      this.actionError.set(messageOf(x, pk.detail.failed));
    } finally {
      this.busy.set(false);
    }
  }

  /** A dialog write (sign, addendum, reopen): the refusal stays in the dialog; success closes it and reloads the record. */
  private async dialogWrite(key: string, call: () => Promise<void>): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.dialogError.set(null);
    this.missing.set([]);
    this.notice.set(null);
    this.caution.set(null);
    this.exportNotice.set(false);
    try {
      await call();
      this.dirty.clear(key);
      this.password.set('');
      this.secondFactor.set('');
      this.asking.set(null);
      await this.load();
    } catch (x) {
      const ex = x as ApiError;
      // Run 9 R4-FIX2 K650 (b): the signing's operation id was already used for a different request (a retry with a changed body after an
      // answer that was not definitive): the first attempt may have been recorded, so the dialog closes, the record is read again (its slots
      // and signatures follow) and the person is told to check them
      if (key === 'pack-sign' && operationReused(ex)) {
        this.dirty.clear(key);
        this.password.set('');
        this.secondFactor.set('');
        this.asking.set(null);
        this.slotOpen.set(null);
        this.caution.set(sg.pack.reusedCheck);
        await this.load();
        return;
      }
      // Run 12 R3 (F503): the final signature names what is still empty: the dialog closes, each named field shows its message on the form
      // and the list names every item (fields and entry kinds needed at certify)
      const missing = key === 'pack-sign' ? certifyMissing(ex) : [];
      if (missing.length) {
        this.dirty.clear(key);
        this.password.set('');
        this.secondFactor.set('');
        this.asking.set(null);
        this.slotOpen.set(null);
        const fe: Record<string, string> = {};
        for (const m of missing) if (this.fields().some((f) => f.code === m)) fe[m] = this.ins.missingField;
        this.err.set({ ...this.err(), ...fe });
        this.missing.set(missing);
        this.actionError.set(messageOf(x, pk.detail.failed));
        return;
      }
      if (key === 'pack-addendum' && ex.kind === 'validation' && Object.keys(ex.fieldErrors()).length) this.dErr.set(ex.fieldErrors());
      // Run 9 R3-FIX2 Z3: a refused signing names its fields by the server's names; each message goes under the dialog field it names
      if (key === 'pack-sign' && ex.kind === 'validation') {
        const fe = signFieldErrors(ex);
        if (Object.keys(fe).length) this.dErr.set(fe);
      }
      // Run 15 R2 (C1): a named signing refusal shows the product's readable sentence; any other the server's
      // Run 15 R4 (D3, D5, D6): the addendum dialog runs the same ceremony, so its named refusals read the same; the policy gate lists its documents
      const named = key === 'pack-sign' || key === 'pack-addendum' ? codeOf(x) : null;
      this.dialogError.set((named && (rr2.codes[named] || rr3.codes[named] || rr4.codes[named])) || messageOf(x, pk.detail.failed));
      this.gateDocs.set(policyGateDocuments(x));
      if (key === 'pack-addendum') {
        // the credential is never kept after an answer
        this.password.set('');
        this.secondFactor.set('');
        if (named === 'addendum_signature_required') {
          this.adAsked.set(true);
          setTimeout(() => document.getElementById('pk-ad-password')?.focus());
        }
      }
      // Run 9 R3-FIX2 Z3: a 409 on a signing (the record or slot changed) reads the record again; the server's sentence stays shown
      if (key === 'pack-sign' && ex.status === 409) await this.load();
    } finally {
      this.busy.set(false);
    }
  }
}

/** Run 9 R3-FIX2 Z3: the server's field names of a signing refusal mapped to the dialog's fields (password, code, override, meaning). */
const SIGN_FIELDS: Record<string, string> = {
  password: 'password', credential: 'password', secondFactorCode: 'code', secondFactor: 'code', overrideReason: 'override', meaning: 'meaning',
};

function signFieldErrors(e: ApiError): Record<string, string> {
  const out: Record<string, string> = {};
  for (const [k, v] of Object.entries(e.fieldErrors())) if (SIGN_FIELDS[k] && !out[SIGN_FIELDS[k]]) out[SIGN_FIELDS[k]] = v;
  return out;
}
