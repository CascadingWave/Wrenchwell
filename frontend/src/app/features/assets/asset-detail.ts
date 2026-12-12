import { RecentItems } from '../../shell/menu';
import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { MatDialog } from '@angular/material/dialog';
import { firstValueFrom } from 'rxjs';
import { Api, ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { s6 } from '../../core/strings/safety-r6';
import { en, fmt } from '../../core/i18n';
import { ast, astValueChecks } from '../../core/strings/assets';
import { cus } from '../../core/strings/custody';
import { StateBanner } from '../../shell/ui';
import { food } from '../../core/strings/food'; // Run 15 R5 (FDA-05): lazy strings
import { FormErrors } from '../config/common';
import { day, whenIn } from '../records/common';
import { ActionDialogData, AssetActionDialog, alteredDialog, clearFlagDialog, disposeDialog, flagDialog, rateDialog, reactivateDialog, retireDialog, statusDialog, tagDialog } from './dialogs';
import { AssetReadinessCard } from './asset-readiness-r12'; // Run 12 R4 (SAF-59, SAF-60, SAF-61): readiness, idle days, initial inspection pending
import { astR12 } from './assets-strings-r7'; // Run 12 R4 (lazy strings, F727)
import {
  AssetDetail, AssetLookups, PackFlagRow, amountOrBlank, dqTone, fieldErrorsOf, focusFirstError, money, orNull, statusText, statusTone, text, transferTone, unacknowledgedCodes,
} from './models';
import { AssetPicker, PickedAsset } from './picker';
import { AssetCustodyPanel } from './custody-panel';
import { siteDay } from './custody-models';
import { AssetMetersSection } from '../meters/meters-section'; // R5d meters
import { AssetPmTab } from '../scheduling/pm-asset-tab'; // Run 4 R2b PM tab
import { CalAsset, CalOverdue } from '../parts/cal-asset'; // Run 5 R4b calibration section (INV-30)
import { p4 } from '../parts/parts-r4-strings';
import { packetLink } from '../reports/packet-link';
// R5c sections start
import { AssetDocuments } from '../asset-records/documents';
import { AssetWarranties } from '../asset-records/warranties';
import { AssetPartsList } from '../asset-records/parts-list';
import { AssetCost } from '../asset-records/cost';
import { AssetClassFields } from '../asset-records/class-fields';
// R5c sections end
import { AssetLabelsSection } from '../labels/asset-labels'; // R5b labels
import { AssetAttributesSection } from './asset-attributes'; // Run 9 R2 attributes (PEN-17)
import { AssetHoldsCard } from './asset-holds'; // Run 9 R5 holds (PEN-37)
import { AssetCouplingsCard, AssetValidityCard, InstrumentReadingsCard } from './asset-r6-cards'; // Run 9 R6 (PEN-41, PEN-42, PEN-45)
import { AssetPackRecordLinks } from './asset-pack-records';
import { AppliancePacketButton, AppliancePressurePanel, ApplianceRetentionPanel } from '../refrigerant/appliance-r6'; // Run 14 R6 (REF-62, REF-64, REF-66) // Run 13 R3 close (F1281): New <pack record type> for the asset
import { pk } from '../../core/strings/pack-records';
import { SortHeader, SortState } from '../../shell/table/sort';
import { StatusBadge } from '../../shell/table/status-badge';
import { MainAction } from '../../shell/table/main-action';
import { FriendlyPipe } from '../../shell/when';
import { Saved } from '../../shell/feedback';
// Run 13 R1 (FLT-12, FLT-13, FLT-14, FLT-15, FLT-17, FLT-56): the pack class parts of the asset record (lazy fleet code and strings)
import {
  AttributeRow, PackConfigAnswer, VehicleValues, attributeCodes, attributesBody, isRequired, ownershipCodes, protectedChange, readPackConfig, reasonError,
  validateVehicle, valuesOf,
} from '../fleet/fleet-models';
import { FleetDisposeData, FleetDisposeDialog, VehicleFields, VehicleRecordCard, attributeRows } from '../fleet/vehicle-parts';
import { flt } from '../../core/strings/fleet';

export interface EditDraft {
  name: string;
  classId: string;
  description: string;
  manufacturer: string;
  model: string;
  serialNumber: string;
  criticalityLevelId: string;
  safetyCritical: boolean;
  installDate: string;
  purchaseDate: string;
  purchaseCost: string;
  replacementValue: string;
  supplierName: string;
}

export function editDraft(a: AssetDetail): EditDraft {
  return {
    name: a.name, classId: a.classId, description: a.description ?? '', manufacturer: a.manufacturer ?? '', model: a.model ?? '', serialNumber: a.serialNumber ?? '',
    criticalityLevelId: a.criticalityLevelId ?? '', safetyCritical: a.safetyCritical, installDate: a.installDate ?? '', purchaseDate: a.purchaseDate ?? '',
    purchaseCost: text(a.purchaseCost), replacementValue: text(a.replacementValue), supplierName: a.supplierName ?? '',
  };
}

export function validateEdit(d: EditDraft): Record<string, string> {
  const e: Record<string, string> = {};
  if (!d.name.trim()) e['name'] = ast.add.nameRequired;
  else if (d.name.trim().length > 200) e['name'] = fmt(ast.common.tooLong, { max: 200 });
  if (!d.classId) e['classId'] = ast.add.classRequired;
  if (Number.isNaN(amountOrBlank(d.purchaseCost))) e['purchaseCost'] = ast.common.money;
  if (Number.isNaN(amountOrBlank(d.replacementValue))) e['replacementValue'] = ast.common.money;
  return e;
}

/**
 * Run 5 R4b: the asset after a change made by a section that saves on its own (the Measuring instrument flag): the server's row version and
 * the instrument fields, everything else as the page holds it, so unsaved edits in the overview form are kept and the next Save is not stale.
 */
export function withServerVersion(current: AssetDetail, fresh: Pick<AssetDetail, 'rowVersion' | 'measuringInstrument' | 'calibrationStatus'>): AssetDetail {
  return { ...current, rowVersion: fresh.rowVersion, measuringInstrument: fresh.measuringInstrument, calibrationStatus: fresh.calibrationStatus };
}

export function updateBody(d: EditDraft, parentAssetId: string | null, markComplete: boolean, acknowledged: string[], rowVersion: number): Record<string, unknown> {
  return {
    name: d.name.trim(), classId: d.classId || null, parentAssetId, description: orNull(d.description), manufacturer: orNull(d.manufacturer), model: orNull(d.model),
    serialNumber: orNull(d.serialNumber), criticalityLevelId: d.criticalityLevelId || null, safetyCritical: d.safetyCritical, installDate: d.installDate || null,
    purchaseDate: d.purchaseDate || null, purchaseCost: amountOrBlank(d.purchaseCost), replacementValue: amountOrBlank(d.replacementValue),
    supplierName: orNull(d.supplierName), markComplete, acknowledgedWarnings: acknowledged, rowVersion,
  };
}

export interface Section {
  id: string;
  label: string;
}

/**
 * R6i (PLT-53, AST-24): sections whose data lives behind a permission other than assets.view. The page renders and
 * requests such a section only when the signed-in person holds that view permission, so a role that may not see it
 * (the operator/driver after a badge scan) gets no request, no 403 and no permission banner for it.
 */
/** Run 5 R4b: the label of the Calibration section (the strings of that section live with the calibration screens, a lazy chunk). */
const calSection = p4.asset.section;

export const SECTION_NEEDS: Readonly<Record<string, string>> = {
  't-documents': 'documents.view',
  't-meters': 'meters.view',
  't-labels': 'labels.view',
  't-pm': 'scheduling.view', // Run 4 R2b: the PM schedules of the asset (PM spec 10.1)
  't-calibration': 'inventory.view', // Run 5 R4b: the measuring instrument flag and its calibration status (INV-30)
};

/** The section tabs the signed-in person may view (sections without an entry need only assets.view, held to see the page). */
export function visibleSections(all: readonly Section[], can: (permission: string) => boolean): Section[] {
  return all.filter((x) => !SECTION_NEEDS[x.id] || can(SECTION_NEEDS[x.id]));
}

/**
 * scr-ast-asset-detail (SCR-AST-008): the asset record. Sections of this release are live; sections of the next
 * release (documents, warranties, parts list, meters, labels) arrived in R5 as their own components.
 * Every action states why it is unavailable when the permissions say no. There is no delete anywhere.
 */
@Component({
  selector: 'ww-asset-detail',
  imports: [FormsModule, RouterLink, StateBanner, AssetPicker, AssetDocuments, AssetWarranties, AssetPartsList, AssetCost, AssetClassFields, AssetMetersSection, AssetPmTab, CalAsset, CalOverdue, AssetLabelsSection, AssetAttributesSection,
    AssetHoldsCard, AssetCouplingsCard, AssetValidityCard, AssetPackRecordLinks, InstrumentReadingsCard, AssetCustodyPanel, SortHeader, StatusBadge, MainAction, FriendlyPipe, AssetReadinessCard,
    VehicleFields, VehicleRecordCard, AppliancePacketButton, AppliancePressurePanel, ApplianceRetentionPanel],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/assets">{{ ast.list.title }}</a></li><li aria-current="page">{{ asset()?.shortCode ?? ast.list.title }}</li></ol></nav>
    @if (loadError(); as le) {
      @if (le.kind === 'not-found') {
        <div class="ww-empty"><h1 id="page-h" tabindex="-1">{{ notFound }}</h1><p>{{ c.notFoundBody }}</p><a class="ww-btn" routerLink="/assets">{{ c.backToAssets }}</a></div>
      } @else {
        <h1 id="page-h" tabindex="-1">{{ ast.list.title }}</h1>
        <ww-state [error]="le" [what]="s.what" [whatData]="s.whatData" [unavailableTitle]="s.unavailableTitle" [unavailableBody]="s.unavailableBody" (retry)="load()" />
      }
    } @else if (asset(); as a) {
      @let p = a.permissions;
      @let e = form.err();
      <div class="ww-pagehead">
        <div><h1 id="page-h" tabindex="-1">{{ a.tag }} {{ a.name }}</h1><p class="ww-sub">{{ subtitle(a) }}
          @if (!p.canEdit && !p.canChangeStatus) { <span class="ww-chip ww-chip--neutral">{{ c.readOnly }}</span> }</p></div>
        <div class="ww-actions"><a class="ww-btn" [routerLink]="['/assets', a.id, 'timeline']">{{ s.openTimeline }}</a>
          @if (a.canRequestPacket === true) { <a class="ww-btn" [routerLink]="packet.route" [queryParams]="packet.query('asset', a.id)">{{ packet.label }}</a> }
          <!-- Run 12 R6 (SAF-69, F531): the asset's safety packet (records.export at the asset's site and reports.export; the server decides the site) -->
          @if (canSafetyPacket) { <a class="ww-btn" [routerLink]="packet.route" [queryParams]="{ record: 'asset_safety:' + a.id }">{{ safetyPacketLabel }}</a> }
          <!-- Run 14 R6 (REF-66): the appliance packet of a class that declares appliance_file (the server decides the rights) -->
          @if (applianceFile()) { <ww-ref-appliance-packet [assetId]="a.id" /> }
          @if (p.canEdit) { <div class="ww-mainaction"><button class="ww-btn ww-btn--primary" type="button" [disabled]="locked()" [attr.aria-describedby]="flagSaving() ? 'ast-flag-saving' : null" (click)="save(a, false)">{{ s.save }}</button>
            @if (flagSaving()) { <p class="ww-hint" id="ast-flag-saving" role="status">{{ savingFlag }}</p> }</div> }
          @else { <ww-main-action [label]="s.save" [disabledReason]="saveWhy(a)" /> }</div>
      </div>

      @if (a.status === 'disposed') {
        <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span>
          <div><h2>{{ s.disposedTitle }}</h2><p>{{ disposedText(a) }}</p></div></div>
      } @else if (a.status === 'retired') {
        <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span>
          <div><h2>{{ s.retiredTitle }}</h2><p>{{ retiredText(a) }}</p>
            @if (p.canReactivate) { <div class="ww-actions"><button type="button" class="ww-btn" [disabled]="locked()" (click)="reactivate(a)">{{ s.reactivate }}</button></div> }</div></div>
      } @else if (a.status === 'out_of_service') {
        <div class="ww-banner ww-banner--unavailable" role="status" data-testid="oos-banner"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span>
          <div><h2>{{ s.oosTitle }}</h2><p>{{ oosText(a) }}</p></div></div>
      }
      @if (a.needsCompletion && a.status !== 'retired' && a.status !== 'disposed') {
        <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9873;</span>
          <div><h2>{{ s.needsTitle }}</h2><p>{{ s.needsBody }}</p>
            @if (p.canEdit) { <div class="ww-actions"><button type="button" class="ww-btn" [disabled]="locked()" (click)="save(a, true)">{{ s.complete }}</button></div> }</div></div>
      }
      @if (a.restriction.restricted && !a.restriction.userHoldsRole) {
        <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span>
          <div><h2>{{ s.restrictedTitle }}</h2><p>{{ p.readOnlyReason ?? restrictedText(a) }}</p></div></div>
      } @else if (p.readOnlyReason && a.status !== 'retired' && a.status !== 'disposed') {
        <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span>
          <div><h2>{{ s.readOnlyTitle }}</h2><p>{{ p.readOnlyReason }}</p></div></div>
      }
      @if (a.custody?.checkedOut) {
        <div class="ww-banner ww-banner--hold" role="status" data-testid="out-banner"><span class="ww-banner-ico" aria-hidden="true">&#9873;</span>
          <div><h2>{{ cu.banner.title }}</h2><p>{{ outText(a) }} @if (a.custody?.overdue) { <span class="ww-chip ww-chip--warning">{{ cu.banner.overdueMark }}</span> }</p></div></div>
      }
      @if (notice()) { <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ notice() }}</p></div> }
      @if (conflict()) {
        <div class="ww-banner ww-banner--error" role="alert" id="conflict-h" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ s.conflictTitle }}</h2><p>{{ conflictText(a) }}</p><div class="ww-actions"><button type="button" class="ww-btn" (click)="load()">{{ s.reload }}</button></div></div></div>
      }
      @if (warnCodes().length) {
        <div class="ww-banner ww-banner--hold" role="alert" id="warn-h" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#9873;</span>
          <div><h2>{{ s.warningsTitle }}</h2><p>{{ s.warningsBody }}</p>
            <div class="ww-check"><input type="checkbox" id="dack" [(ngModel)]="acknowledged" [ngModelOptions]="{ standalone: true }" /><label for="dack">{{ ast.add.acknowledge }}</label></div></div></div>
      } @else if (form.summary()) {
        <div class="ww-banner ww-banner--error" role="alert" id="sum-h" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ form.summary() }}</h2><p>{{ c.fixBelow }}</p></div></div>
      }
      <ww-state [error]="actionError()" [what]="s.what" [retryable]="false" />

      <nav class="ww-tabs" [attr.aria-label]="s.sections">
        @for (t of tabs(); track t.id) { <a [href]="'#' + t.id" [attr.aria-current]="active() === t.id ? 'page' : null" (click)="jump($event, t.id)">{{ t.label }}</a> }
      </nav>
      <div class="ww-actions" style="margin-bottom:16px">
        <span><button class="ww-btn" type="button" [disabled]="locked() || !p.canEdit" (click)="open(tag(a))">{{ s.changeTag }}</button></span>
        <span><button class="ww-btn" type="button" [disabled]="locked() || !p.canChangeStatus || !lookups()" (click)="open(status(a))">{{ s.changeStatus }}</button></span>
        @if (a.status !== 'retired' && a.status !== 'disposed') {
          <span><button class="ww-btn" type="button" data-testid="record-altered" [disabled]="locked() || !p.canEdit" (click)="open(altered(a))">{{ r12.altered.action }}</button></span>
        }
        @if (a.status === 'retired') {
          <span><button class="ww-btn" type="button" [disabled]="locked() || !p.canReactivate" (click)="reactivate(a)">{{ s.reactivate }}</button></span>
        } @else {
          <span><button class="ww-btn" type="button" [disabled]="locked() || !p.canRetire || !lookups() || isOut(a)" (click)="open(retire(a))">{{ s.retire }}</button></span>
        }
        <span><button class="ww-btn" type="button" [disabled]="locked() || !p.canDispose || !lookups() || isOut(a)" (click)="disposeAction(a)">{{ s.dispose }}</button></span>
        @if (p.canRequestTransfer && !isOut(a)) { <a class="ww-btn" routerLink="/assets/transfers/new" [queryParams]="{ assetId: a.id }">{{ s.requestTransfer }}</a> }
        @else { <span><button class="ww-btn" type="button" disabled>{{ s.requestTransfer }}</button></span> }
        <a class="ww-btn" [routerLink]="['/assets', a.id, 'timeline']">{{ s.openTimeline }}</a>
        @if (canExport) { <a class="ww-btn" routerLink="/records/exports/new" [queryParams]="{ entityType: 'asset', entityId: a.id }">{{ s.export }}</a> }
      </div>
      @if (isOut(a)) { <p class="ww-hint" data-testid="out-why">{{ outWhy(a) }}</p> }
      @if (a.measuringInstrument && a.calibrationStatus === 'overdue') { <ww-cal-overdue [assetId]="a.id" /> }
      @if (a.status === 'mothballed' && a.mothballReviewOn) { <p class="ww-hint" data-testid="mothball-review">{{ mothballText(a) }}</p> }

      <!-- Run 9 R5 holds (PEN-37, PEN-31-AC8): shown to everyone who sees the asset; the write actions need assets.edit -->
      <ww-asset-holds [assetId]="a.id" [holds]="a.holds ?? []" [reasons]="lookups()?.holdReasons ?? []" [zone]="a.siteTimeZone" [asOf]="a.asOf" (changed)="load()" />
      <!-- Run 12 R4 (SAF-59-AC3, SAF-60, SAF-61): initial inspection pending, idle days and the return-to-service readiness list (read from the server) -->
      <ww-asset-readiness [assetId]="a.id" [status]="a.status" [idleSince]="a.idleSince" [idleDays]="a.idleDays" [initialPending]="a.initialInspectionPending" [refresh]="a.rowVersion" />

      <!-- Overview -->
      <div class="ww-card" id="t-overview">
        <h2 id="t-overview-h" tabindex="-1">{{ s.overview }}</h2>
        <form data-ww-form="asset-detail-save" class="ww-form ww-form--wide" [attr.aria-label]="s.overview" (submit)="$event.preventDefault(); save(a, false)" novalidate>
          <div class="ww-grid2">
            <div class="ww-field"><label for="o-sid">{{ s.systemId }}</label>
              <input class="ww-input ww-mono" id="o-sid" type="text" [value]="a.id" readonly aria-describedby="o-sid-h" /><span class="ww-hint" id="o-sid-h">{{ s.systemIdHint }}</span></div>
            <div class="ww-field"><label for="o-short">{{ s.shortCode }}</label>
              <input class="ww-input" id="o-short" type="text" [value]="a.shortCode" readonly aria-describedby="o-short-h" data-testid="short-code" /><span class="ww-hint" id="o-short-h">{{ s.shortCodeHint }}</span></div>
            <div class="ww-field"><label for="o-tag">{{ ast.add.tag }}</label>
              <input class="ww-input" id="o-tag" type="text" [value]="a.tag" readonly aria-describedby="o-tag-h" data-testid="tag" /><span class="ww-hint" id="o-tag-h">{{ s.tagHint }}</span></div>
            <div class="ww-field" [class.is-invalid]="e['name'] || warnAt('name')"><label for="o-name">{{ ast.add.name }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input" id="o-name" name="o-name" type="text" maxlength="200" [(ngModel)]="d.name" [disabled]="!p.canEdit" [attr.aria-invalid]="!!e['name']" aria-describedby="o-name-e" />
              @if (e['name'] || warnAt('name')) { <span class="ww-error" id="o-name-e">{{ e['name'] || warnAt('name') }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['classId']"><label for="o-cls">{{ ast.add.class }} <span class="ww-req">{{ c.req }}</span></label>
              <select class="ww-select" id="o-cls" name="o-cls" [(ngModel)]="d.classId" [disabled]="!p.canEdit" aria-describedby="o-cls-h o-cls-e">
                @for (x of classOptions(a); track x.id) { <option [value]="x.id">{{ x.label }}</option> }
              </select>
              @if (convention(a)) { <span class="ww-hint" id="o-cls-h">{{ convention(a) }}</span> }
              @if (e['classId']) { <span class="ww-error" id="o-cls-e">{{ e['classId'] }}</span> }</div>
            <div class="ww-field"><label for="o-loc">{{ ast.add.location }}</label>
              <input class="ww-input" id="o-loc" type="text" [value]="a.locationPath" readonly aria-describedby="o-loc-h" data-testid="location" /><span class="ww-hint" id="o-loc-h">{{ s.locationHint }}</span></div>
            <div class="ww-field" [class.is-invalid]="e['manufacturer']"><label for="o-mfr">{{ ast.add.manufacturer }} <span class="ww-req">{{ coreReq('manufacturer') ? c.req : c.opt }}</span></label>
              <input class="ww-input" id="o-mfr" name="o-mfr" type="text" maxlength="150" [(ngModel)]="d.manufacturer" [disabled]="!p.canEdit" aria-describedby="o-mfr-e" />
              @if (e['manufacturer']) { <span class="ww-error" id="o-mfr-e">{{ e['manufacturer'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['model']"><label for="o-model">{{ ast.add.model }} <span class="ww-req">{{ coreReq('model') ? c.req : c.opt }}</span></label>
              <input class="ww-input" id="o-model" name="o-model" type="text" maxlength="150" [(ngModel)]="d.model" [disabled]="!p.canEdit" aria-describedby="o-model-e" />
              @if (e['model']) { <span class="ww-error" id="o-model-e">{{ e['model'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['serialNumber'] || warnAt('serialNumber')"><label for="o-serial">{{ ast.add.serial }} <span class="ww-req">{{ coreReq('serial_number') ? c.req : c.opt }}</span></label>
              <input class="ww-input" id="o-serial" name="o-serial" type="text" maxlength="150" [(ngModel)]="d.serialNumber" [disabled]="!p.canEdit" aria-describedby="o-serial-e" />
              @if (e['serialNumber'] || warnAt('serialNumber')) { <span class="ww-error" id="o-serial-e">{{ e['serialNumber'] || warnAt('serialNumber') }}</span> }</div>
          </div>
          <div class="ww-field" [class.is-invalid]="e['description']"><label for="o-desc">{{ ast.add.description }} <span class="ww-req">{{ c.opt }}</span></label>
            <textarea class="ww-textarea" id="o-desc" name="o-desc" maxlength="4000" [(ngModel)]="d.description" [disabled]="!p.canEdit" aria-describedby="o-desc-e"></textarea>
            @if (e['description']) { <span class="ww-error" id="o-desc-e">{{ e['description'] }}</span> }</div>
          <!-- Run 13 R1 (FLT-12, FLT-56): the identification attributes of a pack class and the reason of a protected field change -->
          @if (packCfg(); as pc) {
            <ww-vehicle-fields idPrefix="ovf" [config]="pc" [codes]="editCodes()" [values]="vehicleValues" [core]="coreValues()" [errors]="e" [disabled]="!p.canEdit"
              [note]="fl.form.ownershipNote" (changed)="vehicleTick.set(vehicleTick() + 1)" />
            @if (protectedNow(a)) {
              <div class="ww-field" [class.is-invalid]="e['reason']"><label for="o-preason">{{ fl.form.protectedReason }} <span class="ww-req">{{ c.req }}</span></label>
                <textarea class="ww-textarea" id="o-preason" name="o-preason" maxlength="500" [(ngModel)]="protectedReason" aria-describedby="o-preason-h o-preason-e"></textarea>
                <span class="ww-hint" id="o-preason-h">{{ fl.form.protectedHint }}</span>
                @if (e['reason']) { <span class="ww-error" id="o-preason-e">{{ e['reason'] }}</span> }</div>
            }
          }
          <p><b>{{ s.statusLine }}</b>&nbsp;<ww-status-badge data-testid="status" [label]="statusLabel(a.status)" [tone]="tone(a.status)" />
            &nbsp; <b>{{ s.versionLine }}</b>&nbsp;<span class="ww-num">{{ a.rowVersion }}</span></p>
          <p class="ww-asof">{{ updatedText(a) }}</p>
        </form>
        <h3>{{ s.tagHistory }}</h3>
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.tagHistory }}</caption>
          <thead><tr><th wwSort="tag" [state]="tagSort" [label]="s.tagCol"></th><th wwSort="from" [state]="tagSort" [label]="s.from"></th><th wwSort="to" [state]="tagSort" [label]="s.to"></th><th scope="col">{{ s.changeReason }}</th><th wwSort="by" [state]="tagSort" [label]="s.changedBy"></th></tr></thead>
          <tbody>@for (t of tagRows(a); track t.validFrom) {
            <tr><td>{{ t.tag }}</td><td><time [attr.datetime]="t.validFrom" [title]="when(t.validFrom, a)">{{ t.validFrom | friendly }}</time></td>
              <td>@if (t.validTo) { <time [attr.datetime]="t.validTo" [title]="when(t.validTo, a)">{{ t.validTo | friendly }}</time> } @else { {{ s.current }} }</td><td>{{ t.changeReason }}</td><td>{{ t.changedByName }}</td></tr>
          }</tbody></table></div>
      </div>

      <!-- R5c class fields start -->
      <ww-asset-class-fields [assetId]="a.id" [className]="a.className" />
      <!-- R5c class fields end -->

      <!-- Hierarchy -->
      <div class="ww-card" id="t-hierarchy">
        <h2 id="t-hierarchy-h" tabindex="-1">{{ s.hierarchy }}</h2>
        @if (p.canEdit) {
          <ww-asset-picker idPrefix="o-parent" [label]="s.parent" [selected]="parent()" [excludeId]="a.id" [error]="e['parentAssetId'] || warnAt('parentAssetId')" (picked)="parent.set($event)" />
        } @else {
          <dl class="ww-kv"><dt>{{ s.parent }}</dt><dd>@if (a.parent; as par) { <a class="ww-rec" [routerLink]="['/assets', par.id]">{{ par.tag }} {{ par.name }}</a> } @else { {{ s.noParent }} }</dd></dl>
        }
        <dl class="ww-kv"><dt>{{ s.children }}</dt>
          <dd>@for (ch of a.children; track ch.id) { <a class="ww-rec" [routerLink]="['/assets', ch.id]">{{ ch.tag }} {{ ch.name }}</a> ({{ statusLabel(ch.status) }})<br /> } @empty { {{ s.noChildren }} }</dd></dl>
        <p class="ww-hint">{{ s.retireNote }}</p>
      </div>

      <!-- Run 9 R6 (PEN-41, PEN-42): couplings (write actions with assets.edit) and the derived valid-through dates (read only, D30) -->
      <ww-asset-couplings [assetId]="a.id" [zone]="a.siteTimeZone" [editable]="p.canEdit && session.can('assets.edit')" (changed)="couplingsVersion.update((v) => v + 1)" />
      <ww-asset-validity [assetId]="a.id" />
      <!-- Run 13 R1 (FLT-13, FLT-14, FLT-15): ownership with its effective date, the units coupled today, the on-demand class meters -->
      @if (packCfg(); as pc) {
        <ww-vehicle-record [asset]="a" [config]="pc" [rows]="vehicleRows()" [couplingsVersion]="couplingsVersion()" [editable]="p.canEdit && session.can('assets.edit')" (changed)="vehicleChanged($event)" />
      }
      <!-- Run 13 R3 close (F1281, R3-Q2): the pack record types started from an asset of the class (pack_config.asset_record_types), New <type> with ?assetId= -->
      <!-- Run 14 R6 (REF-64, REF-62): the appliance retention and pressure class panels (class pack_config.appliance_file) -->
      @if (applianceFile()) {
        <ww-ref-retention-panel [assetId]="a.id" />
        <ww-ref-pressure-panel [flags]="a.packFlags" />
      }
      @if (packCfg()?.asset_record_types?.length) {
        <ww-asset-pack-records [assetId]="a.id" [siteId]="a.siteId" [codes]="packCfg()?.asset_record_types" />
      }

      <!-- Status history -->
      <div class="ww-card" id="t-statushistory">
        <h2 id="t-statushistory-h" tabindex="-1">{{ s.statusHistory }}</h2>
        <p class="ww-hint">{{ zoneNote(a) }}</p>
        @if (a.statusHistory.length) {
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.events }}</caption>
            <thead><tr><th wwSort="status" [state]="eventSort" [label]="s.statusCol"></th><th wwSort="fromStatus" [state]="eventSort" [label]="s.fromStatus"></th><th scope="col">{{ s.reasonCol }}</th><th wwSort="effective" [state]="eventSort" [label]="s.effective"></th><th wwSort="recorded" [state]="eventSort" [label]="s.recorded"></th><th wwSort="by" [state]="eventSort" [label]="s.by"></th></tr></thead>
            <tbody>@for (ev of eventRows(a); track ev.id) {
              <tr><td><ww-status-badge [label]="statusLabel(ev.toStatus)" [tone]="tone(ev.toStatus)" /></td><td>{{ statusLabel(ev.fromStatus) }}</td>
                <td>{{ ev.reason ?? c.dash }} @if (ev.backdateReason) { <span class="ww-hint">{{ backdated(ev.backdateReason) }}</span> }</td>
                <td><time [attr.datetime]="ev.effectiveAt" [title]="when(ev.effectiveAt, a)">{{ ev.effectiveAt | friendly }}</time></td>
                <td><time [attr.datetime]="ev.recordedAt" [title]="when(ev.recordedAt, a)">{{ ev.recordedAt | friendly }}</time></td><td>{{ ev.byName }}</td></tr>
            }</tbody></table></div>
        } @else { <p class="ww-muted">{{ s.noEvents }}</p> }
        <h3>{{ s.downtimeCaption }}</h3>
        @if (a.downtime.length) {
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.downtimeCaption }}</caption>
            <thead><tr><th wwSort="start" [state]="downSort" [label]="s.start"></th><th wwSort="end" [state]="downSort" [label]="s.end"></th><th wwSort="hours" [state]="downSort" [label]="s.hours"></th><th scope="col">{{ s.reasonCol }}</th></tr></thead>
            <tbody>@for (dt of downRows(a); track dt.start) {
              <tr><td><time [attr.datetime]="dt.start" [title]="when(dt.start, a)">{{ dt.start | friendly }}</time></td>
                <td>@if (dt.end) { <time [attr.datetime]="dt.end" [title]="when(dt.end, a)">{{ dt.end | friendly }}</time> } @else { {{ s.stillOut }} }</td><td class="ww-num">{{ dt.hours ?? c.dash }}</td><td>{{ dt.reason ?? c.dash }}</td></tr>
            }</tbody></table></div>
          <p class="ww-hint">{{ totalText(a) }}</p>
        } @else { <p class="ww-muted">{{ s.noDowntime }}</p> }
      </div>

      <!-- Custody (Round E, AST-30): portable assets only, with custody.view -->
      @if (showCustody(a)) { <ww-asset-custody [assetId]="a.id" [available]="a.status === 'in_service' || a.status === 'standby'" /> }

      <!-- Flags and criticality -->
      <div class="ww-card" id="t-flagsandcriticality">
        <h2 id="t-flagsandcriticality-h" tabindex="-1">{{ s.flags }}</h2>
        @if (p.canEdit) {
          <div class="ww-grid2">
            <div class="ww-field" [class.is-invalid]="e['criticalityLevelId']"><label for="o-crit">{{ s.criticality }} <span class="ww-req">{{ c.opt }}</span></label>
              <select class="ww-select" id="o-crit" name="o-crit" [(ngModel)]="d.criticalityLevelId" [ngModelOptions]="{ standalone: true }" aria-describedby="o-crit-h o-crit-e">
                <option value="">{{ s.noCriticality }}</option>
                @for (x of lookups()?.criticalityLevels ?? []; track x.id) { @if (x.active || x.id === a.criticalityLevelId) { <option [value]="x.id">{{ x.label }}</option> } }
              </select>
              @if (consequenceOf(d.criticalityLevelId); as cq) { <span class="ww-hint" id="o-crit-h">{{ cq }}</span> }
              @if (e['criticalityLevelId']) { <span class="ww-error" id="o-crit-e">{{ e['criticalityLevelId'] }}</span> }</div>
            <div class="ww-check"><input type="checkbox" id="o-safety" [(ngModel)]="d.safetyCritical" [ngModelOptions]="{ standalone: true }" /><label for="o-safety">{{ s.safety }}</label></div>
          </div>
        } @else {
          <dl class="ww-kv"><dt>{{ s.criticality }}</dt><dd>{{ criticalityText(a) }}</dd><dt>{{ s.safety }}</dt><dd>{{ a.safetyCritical ? c.yes : c.no }}</dd></dl>
        }
        @if (a.valueCheckFindings?.length) {
          <section class="ww-banner ww-banner--warn" data-testid="value-check-findings" aria-labelledby="vc-title">
            <h3 id="vc-title">{{ vc.title }}</h3>
            <ul>@for (f of a.valueCheckFindings; track f.code) {
              <li><b>{{ f.label }}</b> <span class="ww-hint">{{ vc.recorded.replace('{value}', f.value).replace('{flags}', f.flagCodes.join(', ')) }}</span>
                @if (f.offer === 'create_work_order') { <a class="ww-btn" routerLink="/work-orders/new">{{ vc.offerWorkOrder }}</a> }</li>
            }</ul>
          </section>
        }
        <h3>{{ s.packFlags }}</h3>
        @if (a.packFlags.length) {
          <ul>@for (f of a.packFlags; track f.code) {
            <li><b>{{ f.name }}</b> - {{ f.meaning }}. <span class="ww-hint">{{ flagSetText(f, a) }} @if (f.note) { {{ flagNote(f) }} }</span>&nbsp;
              @if (p.canSetFlags) { <button type="button" class="ww-btn ww-btn-sm" [disabled]="locked()" [attr.aria-label]="clearFlagLabel(f)" (click)="clearFlag(a, f)">{{ s.clearFlag }}</button> }</li>
          }</ul>
        } @else { <p class="ww-muted">{{ s.noFlags }}</p> }
        @if (p.canSetFlags) {
          @if (flagChoices(a)) { <div class="ww-actions"><button type="button" class="ww-btn" [disabled]="locked()" (click)="open(flag(a))">{{ s.setFlag }}</button></div> }
          @else { <p class="ww-hint">{{ s.noFlagChoices }}</p> }
        }
      </div>

      <!-- Commercial -->
      <div class="ww-card" id="t-commercial">
        <h2 id="t-commercial-h" tabindex="-1">{{ s.commercial }}</h2>
        @if (p.canEdit) {
          <div class="ww-grid2">
            <div class="ww-field" [class.is-invalid]="e['installDate']"><label for="o-inst">{{ s.install }} <span class="ww-req">{{ c.opt }}</span></label>
              <input class="ww-input" id="o-inst" type="date" [(ngModel)]="d.installDate" [ngModelOptions]="{ standalone: true }" aria-describedby="o-inst-e" />
              @if (e['installDate']) { <span class="ww-error" id="o-inst-e">{{ e['installDate'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['purchaseDate'] || warnAt('purchaseDate')"><label for="o-pur">{{ s.purchase }} <span class="ww-req">{{ c.opt }}</span></label>
              <input class="ww-input" id="o-pur" type="date" [(ngModel)]="d.purchaseDate" [ngModelOptions]="{ standalone: true }" aria-describedby="o-pur-e" />
              @if (e['purchaseDate'] || warnAt('purchaseDate')) { <span class="ww-error" id="o-pur-e">{{ e['purchaseDate'] || warnAt('purchaseDate') }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['purchaseCost']"><label for="o-cost">{{ s.purchaseCost }} <span class="ww-req">{{ c.opt }}</span></label>
              <input class="ww-input" id="o-cost" type="text" inputmode="decimal" [(ngModel)]="d.purchaseCost" [ngModelOptions]="{ standalone: true }" aria-describedby="o-cost-h o-cost-e" />
              <span class="ww-hint" id="o-cost-h">{{ s.depreciation }}</span>
              @if (e['purchaseCost']) { <span class="ww-error" id="o-cost-e">{{ e['purchaseCost'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['replacementValue']"><label for="o-repl">{{ s.replacement }} <span class="ww-req">{{ c.opt }}</span></label>
              <input class="ww-input" id="o-repl" type="text" inputmode="decimal" [(ngModel)]="d.replacementValue" [ngModelOptions]="{ standalone: true }" aria-describedby="o-repl-e" />
              @if (e['replacementValue']) { <span class="ww-error" id="o-repl-e">{{ e['replacementValue'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['supplierName']"><label for="o-sup">{{ s.supplier }} <span class="ww-req">{{ c.opt }}</span></label>
              <input class="ww-input" id="o-sup" type="text" maxlength="200" [(ngModel)]="d.supplierName" [ngModelOptions]="{ standalone: true }" aria-describedby="o-sup-e" />
              @if (e['supplierName']) { <span class="ww-error" id="o-sup-e">{{ e['supplierName'] }}</span> }</div>
          </div>
        } @else {
          <dl class="ww-kv"><dt>{{ s.install }}</dt><dd>{{ dayOf(a.installDate) }}</dd><dt>{{ s.purchase }}</dt><dd>{{ dayOf(a.purchaseDate) }}</dd>
            <dt>{{ s.purchaseCost }}</dt><dd>{{ usd(a.purchaseCost) }}</dd><dt>{{ s.replacement }}</dt><dd>{{ usd(a.replacementValue) }}</dd>
            <dt>{{ s.supplier }}</dt><dd>{{ a.supplierName ?? c.dash }}</dd></dl>
          <p class="ww-hint">{{ s.depreciation }}</p>
        }
      </div>

      <!-- Run 9 R2 attributes (PEN-17): effective-dated values, changed on a date or corrected -->
      <ww-asset-attributes [assetId]="a.id" [canEdit]="p.canEdit && session.can('assets.edit')" />
      <!-- R5 sections (all sections of this record are now live) -->
      <!-- R5c documents start -->
      @if (shows('t-documents')) { <ww-asset-documents [assetId]="a.id" [zone]="a.siteTimeZone" /> }
      <!-- R5c documents end -->
      <!-- R5c warranties start -->
      <ww-asset-warranties [assetId]="a.id" />
      <!-- R5c warranties end -->
      <!-- R5c partslist start -->
      <ww-asset-parts-list [assetId]="a.id" />
      <!-- R5c partslist end -->
      <!-- R5d meters start -->
      @if (shows('t-meters')) { <ww-asset-meters [assetId]="a.id" /> }
      <!-- R5d meters end -->
      @if (shows('t-pm')) { <ww-asset-pm [assetId]="a.id" /> }
      <!-- Run 9 R6 (PEN-45-AC1): readings taken with a measuring instrument -->
      @if (a.measuringInstrument) { <ww-instrument-readings [assetId]="a.id" /> }
      @if (shows('t-calibration')) { <ww-cal-asset [assetId]="a.id" [instrument]="a.measuringInstrument" [calibrationStatus]="a.calibrationStatus" (changed)="refreshVersion()" (pending)="flagSaving.set($event)" /> }
      <!-- R5b labels start -->
      @if (shows('t-labels')) { <ww-asset-labels [assetId]="a.id" /> }
      <!-- R5b labels end -->

      <!-- Transfers -->
      <div class="ww-card" id="t-transfers">
        <h2 id="t-transfers-h" tabindex="-1">{{ s.transfers }}</h2>
        @if (a.transfers.length) {
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.transfersCaption }}</caption>
            <thead><tr><th wwSort="reference" [state]="transferSort" [label]="s.transferCol"></th><th wwSort="from" [state]="transferSort" [label]="s.from"></th><th wwSort="to" [state]="transferSort" [label]="s.to"></th><th wwSort="status" [state]="transferSort" [label]="s.statusCol"></th><th wwSort="requested" [state]="transferSort" [label]="ast.transfers.requested"></th></tr></thead>
            <tbody>@for (t of transferRows(a); track t.id) {
              <tr><td><a class="ww-rec" [routerLink]="['/assets/transfers', t.id]">{{ t.reference }}</a></td><td>{{ t.fromPath }}</td><td>{{ t.toPath }}</td>
                <td><ww-status-badge [label]="transferLabel(t.status)" [tone]="tTone(t.status)" /></td><td><time [attr.datetime]="t.requestedAt" [title]="when(t.requestedAt, a)">{{ t.requestedAt | friendly }}</time></td></tr>
            }</tbody></table></div>
        } @else { <p class="ww-muted">{{ s.noTransfers }}</p> }
        @if (p.canRequestTransfer) { <div class="ww-actions"><a class="ww-btn" routerLink="/assets/transfers/new" [queryParams]="{ assetId: a.id }">{{ s.requestTransfer }}</a></div> }
      </div>

      <!-- Cost (Run 13 R5 FX13-2: only when the body carries the money fields; the cost of ownership is then requested) -->
      @if (a.downtimeRate) {
      <div class="ww-card" id="t-cost">
        <h2 id="t-cost-h" tabindex="-1">{{ s.cost }}</h2>
        <!-- R5c cost start: cost of ownership computed by the API (AST-23); the rate and its history stay below -->
        <dl class="ww-kv"><dt>{{ s.rate }}</dt><dd data-testid="rate">{{ rateText(a) }}</dd></dl>
        <ww-asset-cost [assetId]="a.id" [refresh]="rateText(a) + '|' + a.downtimeRate.history.length + '|' + a.rowVersion" />
        <!-- R5c cost end -->
        @if (a.downtimeRate.history.length) {
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption>{{ s.rateHistory }}</caption>
            <thead><tr><th wwSort="rate" [state]="rateSort" [label]="s.rate"></th><th wwSort="from" [state]="rateSort" [label]="s.rateFrom"></th><th wwSort="to" [state]="rateSort" [label]="s.rateTo"></th><th scope="col">{{ s.rateNote }}</th><th wwSort="by" [state]="rateSort" [label]="s.by"></th></tr></thead>
            <tbody>@for (r of rateRows(a); track r.effectiveFrom) {
              <tr><td>{{ usd(r.ratePerHour) }}</td><td>{{ r.effectiveFrom }}</td><td>{{ r.effectiveTo ?? s.current }}</td><td>{{ r.note ?? c.dash }}</td><td>{{ r.byName }}</td></tr>
            }</tbody></table></div>
        }
        @if (p.canSetRate) { <div class="ww-actions"><button type="button" class="ww-btn" [disabled]="locked()" (click)="open(rate(a))">{{ s.setRate }}</button></div> }
      </div>
      }

      <!-- Access -->
      <div class="ww-card" id="t-access">
        <h2 id="t-access-h" tabindex="-1">{{ s.access }}</h2>
        @if (a.restriction.restricted) {
          <p>{{ restrictedText(a) }} {{ a.restriction.userHoldsRole ? s.restrictedYou : s.restrictedNot }}</p>
          @if (a.restriction.reason) { <p class="ww-hint">{{ restrictionReason(a) }}</p> }
        } @else { <p>{{ s.notRestricted }}</p> }
        <p><a class="ww-rec" routerLink="/assets/restrictions">{{ s.manageRestrictions }}</a></p>
      </div>

      <!-- Data quality -->
      <div class="ww-card" id="t-dataquality">
        <h2 id="t-dataquality-h" tabindex="-1">{{ s.dataQuality }}</h2>
        @if (a.dataQuality.length) {
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.dqCaption }}</caption>
            <thead><tr><th wwSort="kind" [state]="dqSort" [label]="s.kind"></th><th wwSort="detected" [state]="dqSort" [label]="s.detected"></th><th wwSort="status" [state]="dqSort" [label]="s.statusCol"></th><th scope="col">{{ ast.dq.ackReason }}</th></tr></thead>
            <tbody>@for (q of dqRows(a); track q.id) {
              <tr><td>{{ dqKind(q.kind) }}</td><td><time [attr.datetime]="q.detectedAt" [title]="when(q.detectedAt, a)">{{ q.detectedAt | friendly }}</time></td><td><ww-status-badge [label]="dqState(q.status)" [tone]="qTone(q.status)" /></td><td>{{ q.statusReason ?? c.dash }}</td></tr>
            }</tbody></table></div>
        } @else { <p class="ww-muted">{{ s.noDq }}</p> }
        @if (canViewDq) { <p><a class="ww-rec" routerLink="/assets/data-quality">{{ s.openDq }}</a></p> }
      </div>
    } @else {
      <div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading" role="status">{{ s.loading }}</div>
    }
  `,
})
export class AssetDetailPage implements OnInit {
  readonly ast = ast;
  readonly s = ast.detail;
  readonly vc = astValueChecks; // Run 13b R3 (HCF-30)
  readonly packet = packetLink;
  readonly c = ast.common;
  readonly notFound = en.common.notFound;
  private readonly allSections: Section[] = [
    { id: 't-overview', label: ast.detail.overview }, { id: 't-hierarchy', label: ast.detail.hierarchy }, { id: 't-statushistory', label: ast.detail.statusHistory },
    { id: 't-flagsandcriticality', label: ast.detail.flags }, { id: 't-commercial', label: ast.detail.commercial }, { id: 't-attributes', label: pk.attrs.title }, { id: 't-documents', label: ast.detail.documents },
    { id: 't-warranties', label: ast.detail.warranties }, { id: 't-partslist', label: ast.detail.parts }, { id: 't-meters', label: ast.detail.meters }, { id: 't-pm', label: 'PM' }, { id: 't-calibration', label: calSection },
    { id: 't-transfers', label: ast.detail.transfers }, { id: 't-cost', label: ast.detail.cost }, { id: 't-labels', label: ast.detail.labels },
    { id: 't-access', label: ast.detail.access }, { id: 't-dataquality', label: ast.detail.dataQuality },
  ];
  readonly session = inject(Session);
  /** R6i: only the sections this person may view are offered, rendered and requested. */
  readonly sections: Section[] = visibleSections(this.allSections, (k) => this.session.can(k));
  /** Round E: the Custody tab follows the status history for a portable asset when the person may view custody. */
  readonly tabs = computed<Section[]>(() => {
    const a = this.asset();
    // Run 13 R5 FX13-2 (F1138, F1139): a body without the money fields (CostFields.Omit: no work order access at the site) has no Cost section
    const sections = a && !a.downtimeRate ? this.sections.filter((x) => x.id !== 't-cost') : this.sections;
    if (!a || !this.showCustody(a)) return sections;
    const at = sections.findIndex((x) => x.id === 't-statushistory');
    const tab = { id: 't-custody', label: cus.panel.tab };
    return at < 0 ? [...sections, tab] : [...sections.slice(0, at + 1), tab, ...sections.slice(at + 1)];
  });
  readonly cu = cus;
  showCustody = (a: AssetDetail) => !!a.isPortable && this.session.can('custody.view');
  /** The asset is checked out: retire, dispose and transfer are unavailable with the stated reason (spec 8, INV-29). */
  isOut = (a: AssetDetail) => !!a.custody?.checkedOut;
  outText = (a: AssetDetail) => {
    const c = a.custody;
    if (!c) return '';
    const since = siteDay(c.checkedOutAt, a.siteTimeZone);
    const due = siteDay(c.dueBackAt, a.siteTimeZone);
    return c.holderName ? fmt(cus.banner.out, { holder: c.holderName, since, due }) : fmt(cus.banner.outNoHolder, { since, due });
  };
  outWhy = (a: AssetDetail) => (a.custody?.holderName ? fmt(cus.banner.retireWhy, { holder: a.custody.holderName }) : cus.banner.retireWhyNoHolder);
  shows = (id: string) => this.sections.some((x) => x.id === id);
  private readonly api = inject(Api);
  private readonly recents = inject(RecentItems); // UX1
  private readonly route = inject(ActivatedRoute);
  private readonly dialog = inject(MatDialog);
  private readonly saved = inject(Saved);
  // UX1 rule 9.3: the section tables are loaded whole with the record, so they sort in the browser (Run 1 order until a header is chosen)
  readonly tagSort = new SortState('');
  readonly eventSort = new SortState('');
  readonly downSort = new SortState('');
  readonly transferSort = new SortState('');
  readonly rateSort = new SortState('');
  readonly dqSort = new SortState('');
  tagRows = (a: AssetDetail) => this.tagSort.apply(a.tagHistory, { tag: (t) => t.tag, from: (t) => t.validFrom, to: (t) => t.validTo, by: (t) => t.changedByName });
  eventRows = (a: AssetDetail) => this.eventSort.apply(a.statusHistory, {
    status: (e) => statusText(e.toStatus), fromStatus: (e) => statusText(e.fromStatus), effective: (e) => e.effectiveAt, recorded: (e) => e.recordedAt, by: (e) => e.byName,
  });
  downRows = (a: AssetDetail) => this.downSort.apply(a.downtime, { start: (d) => d.start, end: (d) => d.end, hours: (d) => d.hours });
  transferRows = (a: AssetDetail) => this.transferSort.apply(a.transfers, {
    reference: (t) => t.reference, from: (t) => t.fromPath, to: (t) => t.toPath, status: (t) => this.transferLabel(t.status), requested: (t) => t.requestedAt,
  });
  rateRows = (a: AssetDetail) => this.rateSort.apply(a.downtimeRate.history, { rate: (r) => r.ratePerHour, from: (r) => r.effectiveFrom, to: (r) => r.effectiveTo, by: (r) => r.byName });
  dqRows = (a: AssetDetail) => this.dqSort.apply(a.dataQuality, { kind: (q) => this.dqKind(q.kind), detected: (q) => q.detectedAt, status: (q) => this.dqState(q.status) });
  readonly canExport = this.session.can('records.export');
  readonly canSafetyPacket = this.session.can('records.export') && this.session.can('reports.export');
  readonly safetyPacketLabel = s6.packet.requestSafety;
  readonly canViewDq = this.session.can('data_quality.view');
  readonly asset = signal<AssetDetail | null>(null);
  readonly lookups = signal<AssetLookups | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  readonly conflict = signal(false);
  readonly notice = signal<string | null>(null);
  readonly busy = signal(false);
  /**
   * Run 5 R4b: the Measuring instrument flag is being saved and the fresh row version is not in yet (R4 E2E race): every control that writes the
   * asset is disabled meanwhile, so no Save goes out with a stale version (412).
   */
  readonly flagSaving = signal(false);
  readonly locked = computed(() => this.busy() || this.flagSaving());
  readonly savingFlag = p4.asset.savingFlag;
  readonly active = signal('t-overview');
  readonly parent = signal<PickedAsset | null>(null);
  readonly warnCodes = signal<string[]>([]);
  readonly warnFields = signal<Record<string, string>>({});
  readonly form = new FormErrors();
  id = '';
  d: EditDraft = editDraft({ name: '', classId: '' } as AssetDetail);
  acknowledged = false;
  private fragment: string | null = null;

  statusLabel = statusText;
  tone = statusTone;
  tTone = transferTone;
  qTone = dqTone;
  usd = money;
  dayOf = (v: string | null) => day(v);
  when = (v: string | null | undefined, a: AssetDetail) => whenIn(v, a.siteTimeZone);
  transferLabel = (st: string) => ast.transfers.states[st] ?? st;
  dqKind = (k: string) => ast.dq.kinds[k] ?? k;
  dqState = (st: string) => ast.dq.states[st] ?? st;
  /** UX1 rule 9.4: why Save is unavailable (the server's reason first; a retired or disposed record has nothing to save). */
  saveWhy = (a: AssetDetail) =>
    a.permissions.readOnlyReason ?? (a.status === 'retired' || a.status === 'disposed' ? ast.detail.saveWhy : ast.detail.readOnlyWhy);
  subtitle = (a: AssetDetail) => fmt(ast.detail.subtitle, { location: a.locationPath, class: a.className });
  zoneNote = (a: AssetDetail) => fmt(ast.common.zoneNote, { zone: a.siteTimeZone });
  backdated = (r: string) => fmt(ast.detail.backdated, { reason: r });
  /** Run 9 R5 (PEN-38): the review date of a mothballed asset (inline words: the shared string table is in the initial bundle). */
  mothballText = (a: AssetDetail) => `Mothballed; review due ${a.mothballReviewOn}${a.idleDays !== null && a.idleDays !== undefined ? ` (idle ${a.idleDays} days)` : ''}.`;
  totalText = (a: AssetDetail) => fmt(ast.detail.totalDowntime, { hours: a.totalDowntimeHours });
  retiredText = (a: AssetDetail) => fmt(ast.detail.retiredBody, { date: this.when(a.retiredAt, a), name: a.retiredByName ?? ast.common.dash, reason: a.retirementReason ?? ast.common.dash });
  disposedText = (a: AssetDetail) => fmt(ast.detail.disposedBody, { date: day(a.disposalDate), method: a.disposalMethod ? fmt(ast.detail.disposedMethod, { method: a.disposalMethod }) : '' });
  oosText = (a: AssetDetail) => fmt(ast.detail.oosBody, { reason: a.outOfServiceReason ?? ast.common.dash, since: this.when(a.outOfServiceSince, a) });
  restrictedText = (a: AssetDetail) => fmt(ast.detail.restricted, { roles: a.restriction.roleNames.join(', ') });
  restrictionReason = (a: AssetDetail) => fmt(ast.detail.restrictionReason, { reason: a.restriction.reason ?? '' });
  conflictText = (a: AssetDetail) => fmt(ast.detail.conflictBody, { code: a.shortCode });
  updatedText = (a: AssetDetail) => fmt(ast.detail.updatedLine, { created: this.when(a.createdAt, a), createdBy: a.createdByName, updated: this.when(a.updatedAt, a), updatedBy: a.updatedByName });
  criticalityText = (a: AssetDetail) => (a.criticalityLabel ? (a.criticalityConsequence ? fmt(ast.detail.criticalityValue, { label: a.criticalityLabel, consequence: a.criticalityConsequence }) : a.criticalityLabel) : ast.detail.noCriticality);
  flagSetText = (f: PackFlagRow, a: AssetDetail) => fmt(ast.detail.flagSet, { time: this.when(f.setAt, a), name: f.setByName });
  flagNote = (f: PackFlagRow) => fmt(ast.detail.flagNote, { note: f.note ?? '' });
  clearFlagLabel = (f: PackFlagRow) => fmt(ast.detail.clearFlagNamed, { flag: f.name });
  flagChoices = (a: AssetDetail) => a.availablePackFlags.some((f) => !a.packFlags.some((x) => x.code === f.code));
  warnAt = (field: string) => (this.warnCodes().length ? this.warnFields()[field] ?? null : null);
  rateText = (a: AssetDetail) => {
    const r = a.downtimeRate;
    if (r.effectiveRate === null) return ast.detail.noRate;
    return fmt(ast.detail.rateValue, { amount: money(r.effectiveRate), source: r.effectiveSource === 'class' ? ast.detail.rateSourceClass : ast.detail.rateSourceAsset });
  };
  classOptions = (a: AssetDetail) => {
    const all = this.lookups()?.classes ?? [];
    const list = all.filter((x) => x.active || x.id === a.classId);
    return list.some((x) => x.id === a.classId) ? list : [{ id: a.classId, label: a.className, active: true, detail: null }, ...list];
  };
  convention = (a: AssetDetail) => {
    const cls = this.lookups()?.classes.find((x) => x.id === this.d.classId);
    const value = cls ? cls.detail : this.d.classId === a.classId ? a.namingConvention : null;
    return value ? fmt(ast.add.convention, { value }) : '';
  };
  consequenceOf = (levelId: string) => {
    const lvl = this.lookups()?.criticalityLevels.find((x) => x.id === levelId);
    return lvl?.detail ? fmt(ast.add.consequence, { level: lvl.label, text: lvl.detail }) : '';
  };

  // dialog factories (bound to the loaded lookups)
  status = (a: AssetDetail) => statusDialog(a, this.lookups()!);
  tag = (a: AssetDetail) => tagDialog(a);
  retire = (a: AssetDetail) => retireDialog(a, this.lookups()!);
  dispose = (a: AssetDetail) => disposeDialog(a, this.lookups()!);

  // Run 13 R1 (FLT-12, FLT-13, FLT-17, FLT-56): the pack rules of the asset's class (null for a core class) and its attributes in force
  readonly fl = flt;
  readonly packAnswer = signal<PackConfigAnswer | null>(null);
  readonly packCfg = computed(() => this.packAnswer()?.packConfig ?? null);
  /** Run 14 R6 (spec 8.1): the class declares the appliance file (pack data; no pack code in the screen). */
  readonly applianceFile = computed(() => !!(this.packCfg() as Record<string, unknown> | null)?.['appliance_file']);
  readonly editCodes = computed(() => {
    const own = ownershipCodes(this.packCfg());
    return attributeCodes(this.packCfg()).filter((c) => !own.includes(c));
  });
  readonly vehicleRows = signal<AttributeRow[]>([]);
  readonly couplingsVersion = signal(0); // Run 13 R1: the couplings card changed (the vehicle record reloads its coupled units)
  readonly vehicleTick = signal(0);
  vehicleValues: Record<string, string> = {};
  private vehicleInitial: Record<string, string> = {};
  protectedReason = '';

  coreValues(): Record<string, string> {
    return { manufacturer: this.d.manufacturer, model: this.d.model, serial_number: this.d.serialNumber };
  }

  private vehicle(): VehicleValues {
    return { core: this.coreValues(), attrs: this.vehicleValues };
  }

  coreReq = (field: string) => {
    this.vehicleTick();
    return isRequired(this.packCfg(), field, this.vehicle());
  };

  protectedNow = (a: AssetDetail) => protectedChange(this.packCfg(), a, this.d);

  private async loadVehicle(a: AssetDetail): Promise<void> {
    const answer = await readPackConfig(this.api, a.classId);
    if (this.asset()?.id !== a.id) return;
    this.packAnswer.set(answer?.packConfig ? answer : null);
    if (!answer?.packConfig) {
      this.vehicleRows.set([]);
      return;
    }
    try {
      const rows = attributeRows(await this.api.get<unknown>(`/assets/${a.id}/attributes`));
      if (this.asset()?.id !== a.id) return;
      this.vehicleRows.set(rows);
      this.vehicleInitial = valuesOf(rows);
      this.vehicleValues = { ...this.vehicleInitial };
      this.vehicleTick.set(this.vehicleTick() + 1);
    } catch {
      this.vehicleRows.set([]); // the Attributes section says why; the save sends no attribute it did not read
    }
  }

  /** The record after a change of the vehicle card (a meter added), or a fresh read (an ownership change). */
  vehicleChanged(a: AssetDetail | null): void {
    if (a) this.fill(a);
    else void this.load();
  }

  /** Dispose: the pack class dialog (its reason list, blockers and decisions) for a pack class, the shared dialog otherwise. */
  async disposeAction(a: AssetDetail): Promise<void> {
    const answer = this.packAnswer();
    if (!answer?.packConfig) {
      void this.open(this.dispose(a));
      return;
    }
    this.notice.set(null);
    this.actionError.set(null);
    const data: FleetDisposeData = { asset: a, answer };
    const result = await firstValueFrom(this.dialog.open(FleetDisposeDialog, { data, width: '600px', autoFocus: 'first-tabbable', restoreFocus: true }).afterClosed());
    if (!result) return;
    if (typeof result === 'object' && 'permissions' in (result as object)) this.fill(result as AssetDetail);
    else await this.load();
    this.notice.set(ast.detail.disposed);
  }
  flag = (a: AssetDetail) => flagDialog(a);
  rate = (a: AssetDetail) => rateDialog(a);
  altered = (a: AssetDetail) => alteredDialog(a); // Run 12 R4 (SAF-59-AC3)
  readonly r12 = astR12;

  ngOnInit(): void {
    void this.api.get<AssetLookups>('/assets/lookups').then((l) => this.lookups.set(l), () => undefined);
    this.route.fragment.subscribe((f) => (this.fragment = f));
    this.route.paramMap.subscribe((p) => {
      this.id = p.get('id') ?? '';
      this.asset.set(null);
      this.notice.set(null);
      void this.load();
    });
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    this.actionError.set(null);
    this.conflict.set(false);
    this.warnCodes.set([]);
    this.form.clear();
    try {
      this.fill(await this.api.get<AssetDetail>(`/assets/${this.id}`));
      void this.recents.record('asset', this.id); // UX1 rule 9.7: recent items (stored only when the person may open it)
      const target = this.fragment && this.tabs().some((x) => x.id === this.fragment) ? this.fragment : null;
      setTimeout(() => (target ? this.focusSection(target) : document.getElementById('page-h')?.focus()));
    } catch (x) {
      this.loadError.set(x as ApiError);
      setTimeout(() => document.getElementById('page-h')?.focus());
    }
  }

  /** Reads the asset again through the open path's GET and takes its row version and instrument fields (withServerVersion); the draft stays. */
  async refreshVersion(): Promise<void> {
    const cur = this.asset();
    this.flagSaving.set(true);
    try {
      if (!cur) return;
      const fresh = await this.api.get<AssetDetail>(`/assets/${this.id}`);
      this.asset.set(withServerVersion(this.asset() ?? cur, fresh));
    } catch (x) {
      this.actionError.set(x as ApiError);
    } finally {
      this.flagSaving.set(false); // the lock ends once the fresh row version is in (or the read failed and says so)
    }
  }

  private fill(a: AssetDetail): void {
    this.asset.set(a);
    this.d = editDraft(a);
    this.protectedReason = '';
    void this.loadVehicle(a); // Run 13 R1
    this.parent.set(a.parent ? { id: a.parent.id, label: `${a.parent.tag} ${a.parent.name}` } : null);
    this.acknowledged = false;
  }

  jump(ev: Event, id: string): void {
    ev.preventDefault();
    this.focusSection(id);
  }

  private focusSection(id: string): void {
    this.active.set(id);
    const h = document.getElementById(`${id}-h`);
    h?.scrollIntoView?.({ block: 'start' });
    h?.focus({ preventScroll: true });
  }

  async save(a: AssetDetail, markComplete: boolean): Promise<void> {
    if (this.locked()) return; // Enter in the form while the instrument flag is saving: the Save waits for the fresh version
    this.notice.set(null);
    this.actionError.set(null);
    this.conflict.set(false);
    // Run 13 R1 (FLT-12, FLT-56): the class rules on the resulting values and the reason of a protected field change
    const pc = this.packCfg();
    const current = this.asset() ?? a;
    const isProtected = protectedChange(pc, current, this.d);
    const vehicleErrors: Record<string, string> = pc ? validateVehicle(pc, this.vehicle()) : {};
    const reasonWrong = isProtected ? reasonError(this.protectedReason) : null;
    if (reasonWrong) vehicleErrors['reason'] = reasonWrong;
    if (this.form.set({ ...validateEdit(this.d), ...vehicleErrors })) {
      focusFirstError('sum-h');
      return;
    }
    const codes = this.warnCodes().length && this.acknowledged ? this.warnCodes() : [];
    const changedAttrs = pc ? attributesBody(pc, this.editCodes(), this.vehicle(), this.vehicleInitial) : [];
    const extras = { ...(changedAttrs.length ? { attributes: changedAttrs } : {}), ...(isProtected ? { reason: this.protectedReason.trim() } : {}) };
    this.busy.set(true);
    try {
      this.fill(await this.api.put<AssetDetail>(`/assets/${a.id}`, { ...updateBody(this.d, this.parent()?.id ?? null, markComplete, codes, current.rowVersion), ...extras }));
      this.warnCodes.set([]);
      this.saved.saved(fmt(markComplete ? ast.detail.completedToast : ast.detail.savedToast, { tag: this.asset()?.tag ?? a.tag }));
    } catch (x) {
      const pending = unacknowledgedCodes(x);
      const fields = fieldErrorsOf(x);
      if (pending.length && fields) {
        // warnings the user has not acknowledged (AST-06): each message at its field, with the acknowledge box
        const { acknowledgedWarnings: _codes, ...messages } = fields;
        this.form.clear();
        this.warnCodes.set(pending);
        this.warnFields.set(messages);
        this.acknowledged = false;
        setTimeout(() => document.getElementById('warn-h')?.focus());
      } else if (fields) {
        this.form.set(fields);
        focusFirstError('sum-h');
      } else if (x instanceof ApiError && x.status === 412) {
        this.conflict.set(true);
        setTimeout(() => document.getElementById('conflict-h')?.focus());
      } else if (x instanceof ApiError) this.actionError.set(x);
      else throw x;
    } finally {
      this.busy.set(false);
    }
  }

  /** Opens an action dialog; on success the returned record replaces the page's copy. */
  async open(data: ActionDialogData): Promise<void> {
    this.notice.set(null);
    this.actionError.set(null);
    const result = await firstValueFrom(this.dialog.open(AssetActionDialog, { data, width: '560px', autoFocus: 'first-tabbable', restoreFocus: true }).afterClosed());
    if (!result) return;
    if (typeof result === 'object' && 'permissions' in (result as object)) this.fill(result as AssetDetail);
    else await this.load();
    this.notice.set(this.doneText(data));
  }

  private doneText(data: ActionDialogData): string {
    switch (data.confirm) {
      case ast.dlg.statusConfirm: return ast.detail.statusChanged;
      case ast.dlg.tagConfirm: return ast.detail.tagChanged;
      case ast.dlg.retireConfirm: return ast.detail.retired;
      case ast.dlg.reactivateConfirm: return ast.detail.reactivated;
      case ast.dlg.disposeConfirm: return ast.detail.disposed;
      case ast.dlg.flagConfirm: return ast.detail.flagSetDone;
      case food.flags.clearConfirm: return ast.detail.flagCleared; // Run 15 R5 (FDA-05)
      case astR12.altered.confirm: return astR12.altered.done; // Run 12 R4 (SAF-59-AC3)
      default: return ast.detail.rateSet;
    }
  }

  reactivate(a: AssetDetail): void {
    void this.open(reactivateDialog(a));
  }

  /** Run 15 R5 (FDA-05): clear with an optional note (required by a reason-required flag; the dialog shows the server's refusal at the note). */
  clearFlag(a: AssetDetail, f: PackFlagRow): void {
    void this.open(clearFlagDialog(a, f));
  }
}
