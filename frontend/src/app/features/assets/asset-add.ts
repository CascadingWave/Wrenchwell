import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { ast } from '../../core/strings/assets';
import { StateBanner } from '../../shell/ui';
import { FormErrors } from '../config/common';
import {
  AssetLookups, AssetWarning, CreatedAsset, amountOrBlank, fieldErrorsOf, focusFirstError, orNull, unacknowledgedCodes, uuidv7,
} from './models';
import { AssetPicker, PickedAsset } from './picker';
import { MainAction } from '../../shell/table/main-action';
import { Saved } from '../../shell/feedback';
// R5c class fields start
import { ClassFieldInputs } from '../asset-records/class-fields';
import { ClassFieldDefinition, fieldInputs, validateFields } from '../asset-records/models';
import { rec } from '../../core/strings/asset-records';
// R5c class fields end
// Run 13 R1 (FLT-12, FLT-13): the class rules of a pack class (required markers, conditional attribute fields, per-field server errors)
import { PackConfig, VehicleValues, attributeCodes, attributesBody, isRequired, readPackConfig, validateVehicle } from '../fleet/fleet-models';
import { VehicleFields } from '../fleet/vehicle-parts';
import { flt } from '../../core/strings/fleet';

export interface AssetDraft {
  name: string;
  classId: string;
  locationId: string;
  tag: string;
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
  catchAll: boolean;
}

export function emptyAsset(): AssetDraft {
  return {
    name: '', classId: '', locationId: '', tag: '', description: '', manufacturer: '', model: '', serialNumber: '', criticalityLevelId: '', safetyCritical: false,
    installDate: '', purchaseDate: '', purchaseCost: '', replacementValue: '', supplierName: '', catchAll: false,
  };
}

/** Client checks before any call; the server repeats every one of them. Quick create needs no tag. */
export function validateAsset(d: AssetDraft, quick: boolean): Record<string, string> {
  const e: Record<string, string> = {};
  if (!d.name.trim()) e['name'] = ast.add.nameRequired;
  else if (d.name.trim().length > 200) e['name'] = fmt(ast.common.tooLong, { max: 200 });
  if (!d.classId) e['classId'] = ast.add.classRequired;
  if (!d.locationId) e['locationId'] = ast.add.locationRequired;
  if (!quick && !d.tag.trim()) e['tag'] = ast.add.tagRequired;
  else if (d.tag.trim().length > 100) e['tag'] = fmt(ast.common.tooLong, { max: 100 });
  if (!quick) {
    if (Number.isNaN(amountOrBlank(d.purchaseCost))) e['purchaseCost'] = ast.common.money;
    if (Number.isNaN(amountOrBlank(d.replacementValue))) e['replacementValue'] = ast.common.money;
  }
  return e;
}

export function createBody(d: AssetDraft, id: string, parentAssetId: string | null, quick: boolean, acknowledged: string[]): Record<string, unknown> {
  if (quick) {
    return {
      id, name: d.name.trim(), classId: d.classId || null, locationId: d.locationId || null, parentAssetId: null, tag: orNull(d.tag), description: null,
      manufacturer: null, model: null, serialNumber: null, criticalityLevelId: null, safetyCritical: false, installDate: null, purchaseDate: null,
      purchaseCost: null, replacementValue: null, supplierName: null, catchAll: false, quickCreate: true, acknowledgedWarnings: acknowledged,
      clientTime: new Date().toISOString(), deviceId: null,
    };
  }
  return {
    id, name: d.name.trim(), classId: d.classId || null, locationId: d.locationId || null, parentAssetId, tag: orNull(d.tag), description: orNull(d.description),
    manufacturer: orNull(d.manufacturer), model: orNull(d.model), serialNumber: orNull(d.serialNumber), criticalityLevelId: d.criticalityLevelId || null,
    safetyCritical: d.safetyCritical, installDate: d.installDate || null, purchaseDate: d.purchaseDate || null, purchaseCost: amountOrBlank(d.purchaseCost),
    replacementValue: amountOrBlank(d.replacementValue), supplierName: orNull(d.supplierName), catchAll: d.catchAll, quickCreate: false,
    acknowledgedWarnings: acknowledged, clientTime: new Date().toISOString(), deviceId: null,
  };
}

/**
 * scr-ast-asset-add (SCR-AST-007): full form, or the quick-create form for a role without edit. On save the duplicate
 * and naming checks run first (POST /assets/check); warnings are shown at their fields and must be acknowledged, then
 * the create is sent with the acknowledged codes. The client id (UUIDv7) is generated once and reused on retries.
 */
@Component({
  selector: 'ww-asset-add',
  imports: [FormsModule, RouterLink, StateBanner, AssetPicker, ClassFieldInputs, MainAction, VehicleFields],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/assets">{{ ast.list.title }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      @if (lookups() && !lookups()!.canCreate) { <ww-main-action [label]="s.save" [disabledReason]="ast.list.readOnlyWhy" /> }
      @else { <div class="ww-mainaction"><button class="ww-btn ww-btn--primary" type="submit" form="asset-form" [disabled]="busy() || !lookups()">{{ s.save }}</button></div> }
    </div>
    @if (loadError()) {
      <ww-state [error]="loadError()" [what]="s.what" [whatData]="ast.list.whatData" [unavailableTitle]="ast.list.unavailableTitle" [unavailableBody]="ast.list.unavailableBody" (retry)="ngOnInit()" />
    } @else if (lookups(); as l) {
      @if (!l.canCreate) {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ s.deniedTitle }}</h2><p>{{ s.deniedBody }}</p></div></div>
      }
      @if (quick()) {
        <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span>
          <div><h2>{{ s.quickTitle }}</h2><p>{{ s.quickBody }}</p></div></div>
      }
      @if (warnings().length) {
        <div class="ww-banner ww-banner--hold" role="alert" id="dup-h" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#9873;</span>
          <div><h2>{{ s.duplicateTitle }}</h2><p>{{ s.duplicateBody }}</p>
            <ul>@for (w of warnings(); track w.code) { <li>{{ w.message }}</li> }</ul></div></div>
      } @else if (form.summary()) {
        <div class="ww-banner ww-banner--error" role="alert" id="sum-h" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ form.summary() }}</h2><p>{{ summaryText() }}</p></div></div>
      }
      <ww-state [error]="actionError()" [what]="s.what" [retryable]="false" />
      @let e = form.err();
      @let d = draft;
      <form class="ww-form ww-form--wide" id="asset-form" (submit)="$event.preventDefault(); save()" novalidate>
        <div class="ww-grid2">
          <div class="ww-field" [class.is-invalid]="e['name'] || warnAt('name')"><label for="an">{{ s.name }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="an" name="an" type="text" maxlength="200" [(ngModel)]="d.name" (ngModelChange)="changed()" [disabled]="!l.canCreate" [attr.aria-invalid]="!!e['name']" aria-describedby="an-h an-e an-w" />
            @if (conventionText()) { <span class="ww-hint" id="an-h">{{ conventionText() }}</span> }
            @if (e['name']) { <span class="ww-error" id="an-e">{{ e['name'] }}</span> }
            @if (warnAt('name'); as w) { <span class="ww-error" id="an-w">{{ w }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="e['classId']"><label for="ac">{{ s.class }} <span class="ww-req">{{ c.req }}</span></label>
            <select class="ww-select" id="ac" name="ac" [(ngModel)]="d.classId" (ngModelChange)="changed()" [disabled]="!l.canCreate" [attr.aria-invalid]="!!e['classId']" aria-describedby="ac-h ac-e">
              <option value="">{{ s.chooseClass }}</option>
              @for (x of l.classes; track x.id) { @if (x.active) { <option [value]="x.id">{{ x.label }}</option> } }
            </select>
            <span class="ww-hint" id="ac-h">{{ quick() ? s.classDeviation : s.classHint }}</span>
            @if (e['classId']) { <span class="ww-error" id="ac-e">{{ e['classId'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="e['locationId']"><label for="al">{{ s.location }} <span class="ww-req">{{ c.req }}</span></label>
            <select class="ww-select" id="al" name="al" [(ngModel)]="d.locationId" (ngModelChange)="changed()" [disabled]="!l.canCreate" [attr.aria-invalid]="!!e['locationId']" aria-describedby="al-e">
              <option value="">{{ s.chooseLocation }}</option>
              @for (x of l.locations; track x.id) { @if (x.open) { <option [value]="x.id">{{ x.path }}</option> } }
            </select>
            @if (e['locationId']) { <span class="ww-error" id="al-e">{{ e['locationId'] }}</span> }</div>
          @if (quick()) {
            <div class="ww-field"><label for="aph">{{ s.photo }} <span class="ww-req">{{ c.opt }}</span></label>
              <input class="ww-input" id="aph" name="aph" type="file" disabled aria-describedby="aph-h" />
              <span class="ww-hint" id="aph-h">{{ s.photoNote }}</span></div>
          } @else {
            <ww-asset-picker idPrefix="ap" [label]="s.parent" [selected]="parent()" [error]="e['parentAssetId'] || warnAt('parentAssetId')" [disabled]="!l.canCreate" (picked)="parent.set($event); changed()" />
            <div class="ww-field" [class.is-invalid]="e['tag']"><label for="at">{{ s.tag }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input" id="at" name="at" type="text" maxlength="100" [(ngModel)]="d.tag" [disabled]="!l.canCreate" [attr.aria-invalid]="!!e['tag']" aria-describedby="at-h at-e" />
              <span class="ww-hint" id="at-h">{{ s.tagHint }}</span>
              @if (e['tag']) { <span class="ww-error" id="at-e">{{ e['tag'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['manufacturer']"><label for="amf">{{ s.manufacturer }} <span class="ww-req">{{ coreReq('manufacturer') ? c.req : c.opt }}</span></label>
              <input class="ww-input" id="amf" name="amf" type="text" maxlength="150" [(ngModel)]="d.manufacturer" (ngModelChange)="changed()" [disabled]="!l.canCreate" aria-describedby="amf-e" />
              @if (e['manufacturer']) { <span class="ww-error" id="amf-e">{{ e['manufacturer'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['model']"><label for="amd">{{ s.model }} <span class="ww-req">{{ coreReq('model') ? c.req : c.opt }}</span></label>
              <input class="ww-input" id="amd" name="amd" type="text" maxlength="150" [(ngModel)]="d.model" [disabled]="!l.canCreate" aria-describedby="amd-e" />
              @if (e['model']) { <span class="ww-error" id="amd-e">{{ e['model'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['serialNumber'] || warnAt('serialNumber')"><label for="asn">{{ s.serial }} <span class="ww-req">{{ coreReq('serial_number') ? c.req : c.opt }}</span></label>
              <input class="ww-input" id="asn" name="asn" type="text" maxlength="150" [(ngModel)]="d.serialNumber" (ngModelChange)="changed()" [disabled]="!l.canCreate" aria-describedby="asn-e asn-w" />
              @if (e['serialNumber']) { <span class="ww-error" id="asn-e">{{ e['serialNumber'] }}</span> }
              @if (warnAt('serialNumber'); as w) { <span class="ww-error" id="asn-w">{{ w }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['criticalityLevelId']"><label for="acr">{{ s.criticality }} <span class="ww-req">{{ c.opt }}</span></label>
              <select class="ww-select" id="acr" name="acr" [(ngModel)]="d.criticalityLevelId" [disabled]="!l.canCreate" aria-describedby="acr-h acr-e">
                <option value="">{{ s.chooseCriticality }}</option>
                @for (x of l.criticalityLevels; track x.id) { @if (x.active) { <option [value]="x.id">{{ x.label }}</option> } }
              </select>
              @if (consequence()) { <span class="ww-hint" id="acr-h">{{ consequence() }}</span> }
              @if (e['criticalityLevelId']) { <span class="ww-error" id="acr-e">{{ e['criticalityLevelId'] }}</span> }</div>
            <div class="ww-check"><input type="checkbox" id="asc" name="asc" [(ngModel)]="d.safetyCritical" [disabled]="!l.canCreate" /><label for="asc">{{ s.safety }}</label></div>
            <div class="ww-field" [class.is-invalid]="e['installDate']"><label for="aid">{{ s.install }} <span class="ww-req">{{ c.opt }}</span></label>
              <input class="ww-input" id="aid" name="aid" type="date" [(ngModel)]="d.installDate" (ngModelChange)="changed()" [disabled]="!l.canCreate" aria-describedby="aid-e" />
              @if (e['installDate']) { <span class="ww-error" id="aid-e">{{ e['installDate'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['purchaseDate'] || warnAt('purchaseDate')"><label for="apd">{{ s.purchase }} <span class="ww-req">{{ c.opt }}</span></label>
              <input class="ww-input" id="apd" name="apd" type="date" [(ngModel)]="d.purchaseDate" (ngModelChange)="changed()" [disabled]="!l.canCreate" aria-describedby="apd-e apd-w" />
              @if (e['purchaseDate']) { <span class="ww-error" id="apd-e">{{ e['purchaseDate'] }}</span> }
              @if (warnAt('purchaseDate'); as w) { <span class="ww-error" id="apd-w">{{ w }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['purchaseCost']"><label for="apc">{{ s.cost }} <span class="ww-req">{{ c.opt }}</span></label>
              <input class="ww-input" id="apc" name="apc" type="text" inputmode="decimal" [(ngModel)]="d.purchaseCost" [disabled]="!l.canCreate" aria-describedby="apc-h apc-e" />
              <span class="ww-hint" id="apc-h">{{ s.costHint }}</span>
              @if (e['purchaseCost']) { <span class="ww-error" id="apc-e">{{ e['purchaseCost'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['replacementValue']"><label for="arv">{{ s.replacement }} <span class="ww-req">{{ c.opt }}</span></label>
              <input class="ww-input" id="arv" name="arv" type="text" inputmode="decimal" [(ngModel)]="d.replacementValue" [disabled]="!l.canCreate" aria-describedby="arv-e" />
              @if (e['replacementValue']) { <span class="ww-error" id="arv-e">{{ e['replacementValue'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['supplierName']"><label for="asu">{{ s.supplier }} <span class="ww-req">{{ c.opt }}</span></label>
              <input class="ww-input" id="asu" name="asu" type="text" maxlength="200" [(ngModel)]="d.supplierName" [disabled]="!l.canCreate" aria-describedby="asu-e" />
              @if (e['supplierName']) { <span class="ww-error" id="asu-e">{{ e['supplierName'] }}</span> }</div>
          }
        </div>
        @if (!quick()) {
          <div class="ww-field" [class.is-invalid]="e['description']"><label for="ads">{{ s.description }} <span class="ww-req">{{ c.opt }}</span></label>
            <textarea class="ww-textarea" id="ads" name="ads" maxlength="4000" [(ngModel)]="d.description" [disabled]="!l.canCreate" aria-describedby="ads-e"></textarea>
            @if (e['description']) { <span class="ww-error" id="ads-e">{{ e['description'] }}</span> }</div>
          <!-- R5c class fields start -->
          @if (classFields().length) {
            <fieldset class="ww-field"><legend>{{ rf.addTitle }}</legend><p class="ww-hint">{{ rf.addHint }}</p>
              <ww-class-field-inputs idPrefix="acf" [fields]="classFields()" [values]="classValues" [errors]="e" [disabled]="!l.canCreate" /></fieldset>
          }
          <!-- R5c class fields end -->
          <!-- Run 13 R1 (FLT-12, FLT-13): the attribute fields of a pack class, sent as attributes -->
          @if (packConfig(); as pc) {
            <ww-vehicle-fields idPrefix="avf" [config]="pc" [codes]="vehicleCodes()" [values]="vehicleValues" [core]="coreValues()" [errors]="e" [disabled]="!l.canCreate" (changed)="vehicleTick.set(vehicleTick() + 1)" />
          }
          @if (l.canAdminister) {
            <div class="ww-check"><input type="checkbox" id="aca" name="aca" [(ngModel)]="d.catchAll" aria-describedby="aca-h" /><label for="aca">{{ s.catchAll }}</label></div>
            <span class="ww-hint" id="aca-h">{{ s.catchAllHint }}</span>
          } @else {
            <div class="ww-check"><input type="checkbox" id="aca" name="aca" disabled aria-describedby="aca-why" /><label for="aca">{{ s.catchAll }}</label></div>
            <span class="ww-btn-why" id="aca-why">{{ s.catchAllWhy }}</span>
          }
        }
        @if (warnings().length) {
          <div class="ww-field" [class.is-invalid]="ackMissing()">
            <div class="ww-check"><input type="checkbox" id="aack" name="aack" [(ngModel)]="acknowledged" aria-describedby="aack-e" /><label for="aack">{{ s.acknowledge }}</label></div>
            @if (ackMissing()) { <span class="ww-error" id="aack-e">{{ s.acknowledgeRequired }}</span> }
          </div>
        }
        @if (busy()) { <div role="status" class="ww-card"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ s.saving }}</div></div> }
        <div class="ww-formfoot"><a class="ww-btn" routerLink="/assets">{{ c.cancel }}</a></div>
      </form>
    } @else {
      <div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading" role="status">{{ s.loadingForm }}</div>
    }
  `,
})
export class AssetAddPage implements OnInit {
  readonly ast = ast;
  readonly s = ast.add;
  readonly c = ast.common;
  private readonly api = inject(Api);
  private readonly router = inject(Router);
  private readonly saved = inject(Saved);
  readonly lookups = signal<AssetLookups | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  readonly busy = signal(false);
  readonly warnings = signal<AssetWarning[]>([]);
  readonly ackMissing = signal(false);
  readonly parent = signal<PickedAsset | null>(null);
  readonly classId = signal('');
  readonly form = new FormErrors();
  readonly quick = computed(() => !!this.lookups() && this.lookups()!.canCreate && !this.lookups()!.canEdit);
  draft = emptyAsset();
  acknowledged = false;
  // R5c class fields start: the chosen class's default fields, pre-filled and editable (AST-09 S2)
  readonly rf = rec.fields;
  readonly classFields = signal<ClassFieldDefinition[]>([]);
  classValues: Record<string, string> = {};
  private fieldsFor = '';

  async loadClassFields(): Promise<void> {
    const classId = this.draft.classId;
    this.fieldsFor = classId;
    if (!classId) {
      this.classFields.set([]);
      return;
    }
    try {
      const defs = await this.api.get<ClassFieldDefinition[]>('/assets/class-fields', { classId });
      if (this.fieldsFor !== classId) return;
      this.classValues = Object.fromEntries(defs.map((f) => [f.definitionId, f.defaultValue ?? '']));
      this.classFields.set(defs);
    } catch {
      this.classFields.set([]); // the server still applies the class defaults on save
    }
  }
  // R5c class fields end
  // Run 13 R1 (FLT-12, FLT-13): the pack rules of the chosen class (GET /asset-classes/{id}/pack-config; null for a core class)
  readonly packConfig = signal<PackConfig | null>(null);
  readonly vehicleCodes = computed(() => attributeCodes(this.packConfig()));
  readonly vehicleTick = signal(0);
  vehicleValues: Record<string, string> = {};
  private configFor = '';

  coreValues(): Record<string, string> {
    return { manufacturer: this.draft.manufacturer, model: this.draft.model, serial_number: this.draft.serialNumber };
  }

  private vehicle(): VehicleValues {
    return { core: this.coreValues(), attrs: this.vehicleValues };
  }

  coreReq = (field: string) => {
    this.vehicleTick();
    return isRequired(this.packConfig(), field, this.vehicle());
  };

  async loadPackConfig(): Promise<void> {
    const classId = this.draft.classId;
    this.configFor = classId;
    const answer = await readPackConfig(this.api, classId);
    if (this.configFor !== classId) return;
    this.vehicleValues = {};
    this.packConfig.set(answer?.packConfig ?? null);
  }
  /** Generated on the first save attempt and reused on every retry, so a repeated create is idempotent. */
  private clientId: string | null = null;

  summaryText = () => {
    const msgs = Object.values(this.form.err());
    return msgs.length ? msgs.join(' ') : ast.common.fixBelow;
  };
  warnAt = (field: string) => this.warnings().find((w) => w.field === field)?.message ?? null;
  conventionText = () => {
    const cls = this.lookups()?.classes.find((x) => x.id === this.draft.classId);
    return cls?.detail ? fmt(ast.add.convention, { value: cls.detail }) : '';
  };
  consequence = () => {
    const lvl = this.lookups()?.criticalityLevels.find((x) => x.id === this.draft.criticalityLevelId);
    return lvl?.detail ? fmt(ast.add.consequence, { level: lvl.label, text: lvl.detail }) : '';
  };

  async ngOnInit(): Promise<void> {
    this.loadError.set(null);
    try {
      this.lookups.set(await this.api.get<AssetLookups>('/assets/lookups'));
    } catch (x) {
      this.loadError.set(x as ApiError);
    }
  }

  /** A change to a field the checks look at makes earlier warnings stale; they are checked again on save. */
  changed(): void {
    this.classId.set(this.draft.classId);
    if (this.draft.classId !== this.fieldsFor) void this.loadClassFields(); // R5c
    if (this.draft.classId !== this.configFor) void this.loadPackConfig(); // Run 13 R1
    this.vehicleTick.set(this.vehicleTick() + 1);
    if (this.warnings().length) {
      this.warnings.set([]);
      this.acknowledged = false;
      this.ackMissing.set(false);
    }
  }

  async save(): Promise<void> {
    const quick = this.quick();
    this.actionError.set(null);
    this.ackMissing.set(false);
    // Run 13 R1 (FLT-12): a pack class needs the full record (quick create is refused) and every applicable class field
    const pc = this.packConfig();
    const vehicleErrors: Record<string, string> = pc ? (quick ? { classId: flt.form.quickRefused } : validateVehicle(pc, this.vehicle())) : {};
    if (this.form.set({ ...validateAsset(this.draft, quick), ...(quick ? {} : validateFields(this.classFields(), this.classValues, true)), ...vehicleErrors })) {
      focusFirstError('sum-h');
      return;
    }
    this.clientId ??= uuidv7();
    const parentId = quick ? null : this.parent()?.id ?? null;
    this.busy.set(true);
    try {
      let codes: string[] = [];
      if (this.warnings().length) {
        if (!this.acknowledged) {
          this.ackMissing.set(true);
          focusFirstError();
          return;
        }
        codes = this.warnings().map((w) => w.code);
      } else {
        const check = await this.api.post<{ warnings: AssetWarning[] }>('/assets/check', createBody(this.draft, this.clientId, parentId, quick, []));
        if (check.warnings.length) {
          this.showWarnings(check.warnings);
          return;
        }
      }
      const body = { ...createBody(this.draft, this.clientId, parentId, quick, codes), ...(quick ? {} : { customFields: fieldInputs(this.classFields(), this.classValues) }), // R5c
        ...(pc && !quick ? { attributes: attributesBody(pc, this.vehicleCodes(), this.vehicle()) } : {}) }; // Run 13 R1 (FLT-12, FLT-13)
      const created = await this.api.post<CreatedAsset>('/assets', body);
      this.saved.saved(fmt(ast.add.savedToast, { tag: this.draft.tag.trim() || this.draft.name.trim() || created.shortCode }));
      await this.router.navigate(['/assets', created.id]);
    } catch (x) {
      if (unacknowledgedCodes(x).length) {
        // the server found warnings the check did not (the data changed in between): fetch them with their fields
        try {
          const check = await this.api.post<{ warnings: AssetWarning[] }>('/assets/check', createBody(this.draft, this.clientId, parentId, quick, []));
          this.showWarnings(check.warnings);
        } catch (y) {
          this.actionError.set(y as ApiError);
        }
        return;
      }
      const fields = fieldErrorsOf(x);
      if (fields) {
        this.form.set(fields);
        focusFirstError('sum-h');
      } else if (x instanceof ApiError) {
        this.actionError.set(x);
      } else throw x;
    } finally {
      this.busy.set(false);
    }
  }

  private showWarnings(w: AssetWarning[]): void {
    this.form.clear();
    this.acknowledged = false;
    this.warnings.set(w);
    setTimeout(() => document.getElementById('dup-h')?.focus());
  }
}
