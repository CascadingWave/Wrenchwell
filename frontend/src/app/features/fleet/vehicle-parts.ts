import { ChangeDetectionStrategy, Component, OnInit, computed, effect, inject, input, output, signal, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { MAT_DIALOG_DATA, MatDialog, MatDialogModule, MatDialogRef } from '@angular/material/dialog';
import { firstValueFrom } from 'rxjs';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { ast } from '../../core/strings/assets';
import { flt } from '../../core/strings/fleet';
import { Saved } from '../../shell/feedback';
import { StateBanner } from '../../shell/ui';
import { AssetDetail, amountOrBlank, orNull, todayIn } from '../assets/models';
import {
  ATTRIBUTE_KINDS, AttributeRow, CoupledUnit, DisposalBlocker, PackConfig, PackConfigAnswer, ReasonOption, VehicleValues, applies, attributeLabel,
  disposalBlockers, isRequired, isShown, itemsOf, onDemandMeters, ownershipCodes, ownershipLabel, readDisposalReasons, reasonError,
} from './fleet-models';

/**
 * Run 13 R1 (FLT-12, FLT-13; spec R1 section 6): the attribute inputs a pack class asks for on the asset form (year, marked, company number,
 * ownership, owner), each with its required marker and its server error key, and the conditional ones (company number when marked, owner
 * when the ownership is not carrier owned) shown only while their rule applies. The values object is the caller's; each change is reported.
 */
@Component({
  selector: 'ww-vehicle-fields',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <fieldset class="ww-field" data-testid="vehicle-fields"><legend>{{ legendText() }}</legend><p class="ww-hint">{{ s.hint }}</p>
      <div class="ww-grid2">
        @for (code of shownCodes(); track code) {
          @let k = kindOf(code);
          @let key = keyOf(code);
          @if (k.kind === 'bool') {
            <div class="ww-check"><input type="checkbox" [id]="idPrefix() + '-' + code" [name]="idPrefix() + '-' + code" [checked]="values()[code] === 'true'" [disabled]="disabled()"
              (change)="set(code, $any($event.target).checked ? 'true' : 'false')" /><label [for]="idPrefix() + '-' + code">{{ label(code) }}</label></div>
          } @else {
            <div class="ww-field" [class.is-invalid]="!!errors()[key]">
              <label [for]="idPrefix() + '-' + code">{{ label(code) }} <span class="ww-req">{{ required(code) ? c.req : c.opt }}</span></label>
              @if (k.kind === 'choice') {
                <select class="ww-select" [id]="idPrefix() + '-' + code" [name]="idPrefix() + '-' + code" [disabled]="disabled()" [attr.aria-invalid]="!!errors()[key]"
                  [attr.aria-describedby]="idPrefix() + '-' + code + '-e'" (change)="set(code, $any($event.target).value)">
                  <option value="" [selected]="!values()[code]">{{ s.chooseOwnership }}</option>
                  @for (o of k.choices ?? []; track o) { <option [value]="o" [selected]="values()[code] === o">{{ choiceLabel(o) }}</option> }
                </select>
              } @else {
                <input class="ww-input" [id]="idPrefix() + '-' + code" [name]="idPrefix() + '-' + code" [type]="k.kind === 'integer' ? 'number' : 'text'"
                  [attr.inputmode]="k.kind === 'integer' ? 'numeric' : null" maxlength="200" [value]="values()[code] ?? ''" [disabled]="disabled()"
                  [attr.aria-invalid]="!!errors()[key]" [attr.aria-describedby]="idPrefix() + '-' + code + '-e'" (input)="set(code, $any($event.target).value)" />
              }
              @if (errors()[key]) { <span class="ww-error" [id]="idPrefix() + '-' + code + '-e'">{{ errors()[key] }}</span> }
            </div>
          }
        }
      </div>
      @if (note()) { <p class="ww-hint">{{ note() }}</p> }
    </fieldset>
  `,
})
export class VehicleFields {
  readonly config = input.required<PackConfig>();

  /** Run 14 R1 (H5 finding): the group is named by the class's record noun ("Refrigerant appliance record"); the Fleet wording is the fallback. */
  protected readonly legendText = computed(() => {
    const noun = this.config().record_noun?.trim();
    return noun ? `${noun.charAt(0).toUpperCase()}${noun.slice(1)} record` : this.s.legend;
  });
  /** The attribute codes this form edits (all of the class on create; identification only on an edit). */
  readonly codes = input.required<string[]>();
  /** code -> value (strings; a bool is 'true' or 'false'); changed in place. */
  readonly values = input.required<Record<string, string>>();
  /** The core values the conditions may read (manufacturer, model, serial_number). */
  readonly core = input<Record<string, string>>({});
  readonly errors = input<Record<string, string>>({});
  readonly disabled = input(false);
  readonly idPrefix = input('vf');
  readonly note = input('');
  readonly changed = output<string>();
  readonly s = flt.form;
  readonly c = flt.common;
  private readonly tick = signal(0);

  readonly shownCodes = computed(() => {
    this.tick();
    const v = this.vv();
    return this.codes().filter((code) => isShown(this.config(), code, v));
  });

  private vv(): VehicleValues {
    return { core: this.core(), attrs: this.values() };
  }

  kindOf = (code: string) => ATTRIBUTE_KINDS[code] ?? { kind: 'text' as const };
  label = (code: string) => attributeLabel(this.config(), code);
  choiceLabel = (o: string) => ownershipLabel(o);
  keyOf = (code: string) => (this.config().required_fields ?? []).find((r) => r.field === `attribute:${code}`)?.error_key ?? code;
  required = (code: string) => {
    this.tick();
    return isRequired(this.config(), `attribute:${code}`, this.vv());
  };

  set(code: string, value: string): void {
    this.values()[code] = value;
    this.tick.update((n) => n + 1);
    this.changed.emit(code);
  }
}

/** The data of the ownership change dialog. */
export interface OwnershipDialogData { asset: AssetDetail; config: PackConfig; current: Record<string, string> }

/**
 * Run 13 R1 (FLT-13; spec R1 section 6): "Change ownership" on the vehicle record. The ownership and the owner change together from a typed
 * effective date (POST /assets/{id}/attributes/batch, all or none); a correction of the recorded value needs a reason. 422 errors show at
 * their fields; other refusals (403 person only or the class verb, 409 one value per date) as a banner.
 */
@Component({
  selector: 'ww-fleet-ownership-dialog',
  imports: [MatDialogModule, StateBanner, VehicleFields],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <h2 mat-dialog-title>{{ title }}</h2>
    <form data-ww-form="fleet-ownership" (submit)="$event.preventDefault(); save()" novalidate>
      <mat-dialog-content>
        <p>{{ s.intro }}</p>
        <ww-state [error]="failure()" [what]="'change'" [retryable]="false" />
        <div class="ww-field" [class.is-invalid]="!!e()['effectiveFrom']"><label for="fo-from">{{ s.effectiveFrom }} <span class="ww-req">{{ c.req }}</span></label>
          <input class="ww-input" id="fo-from" name="fo-from" type="date" [value]="from()" (input)="from.set($any($event.target).value)" (change)="from.set($any($event.target).value)"
            [attr.aria-invalid]="!!e()['effectiveFrom']" aria-describedby="fo-from-e" />
          @if (e()['effectiveFrom']) { <span class="ww-error" id="fo-from-e">{{ e()['effectiveFrom'] }}</span> }</div>
        <ww-vehicle-fields idPrefix="fo" [config]="data.config" [codes]="codes" [values]="values" [errors]="e()" (changed)="tick.set(tick() + 1)" />
        <fieldset class="ww-fieldset"><legend>{{ s.editKind }}</legend>
          <div class="ww-radio"><input type="radio" id="fo-k-changed" name="fo-kind" value="changed" [checked]="kind() === 'changed'" (change)="kind.set('changed')" /><label for="fo-k-changed">{{ s.changed }}</label></div>
          <div class="ww-radio"><input type="radio" id="fo-k-correction" name="fo-kind" value="correction" [checked]="kind() === 'correction'" (change)="kind.set('correction')" /><label for="fo-k-correction">{{ s.correction }}</label></div>
        </fieldset>
        <div class="ww-field" [class.is-invalid]="!!e()['reason']"><label for="fo-reason">{{ s.reason }} <span class="ww-req">{{ kind() === 'correction' ? c.req : c.opt }}</span></label>
          <textarea class="ww-textarea" id="fo-reason" name="fo-reason" maxlength="500" [value]="reason()" (input)="reason.set($any($event.target).value)" aria-describedby="fo-reason-h fo-reason-e"></textarea>
          <span class="ww-hint" id="fo-reason-h">{{ s.reasonHint }}</span>
          @if (e()['reason']) { <span class="ww-error" id="fo-reason-e">{{ e()['reason'] }}</span> }</div>
        @if (busy()) { <div role="status" class="ww-loading">{{ c.saving }}</div> }
      </mat-dialog-content>
      <mat-dialog-actions align="end">
        <button type="button" class="ww-btn" mat-dialog-close>{{ c.cancel }}</button>
        <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.confirm }}</button>
      </mat-dialog-actions>
    </form>
  `,
})
export class FleetOwnershipDialog {
  readonly data = inject<OwnershipDialogData>(MAT_DIALOG_DATA);
  private readonly ref = inject(MatDialogRef<FleetOwnershipDialog>);
  private readonly api = inject(Api);
  readonly s = flt.ownershipDialog;
  readonly c = flt.common;
  readonly title = fmt(flt.ownershipDialog.title, { asset: `${this.data.asset.tag} ${this.data.asset.name}` });
  readonly codes = ownershipCodes(this.data.config);
  readonly values: Record<string, string> = Object.fromEntries(this.codes.map((c) => [c, this.data.current[c] ?? '']));
  readonly from = signal(todayIn(this.data.asset.siteTimeZone));
  readonly kind = signal<'changed' | 'correction'>('changed');
  readonly reason = signal('');
  readonly e = signal<Record<string, string>>({});
  readonly failure = signal<ApiError | null>(null);
  readonly busy = signal(false);
  readonly tick = signal(0);

  /** The batch body: every shown ownership field from the date (a hidden conditional field is not sent). */
  body(): Record<string, unknown> {
    const v: VehicleValues = { core: {}, attrs: this.values };
    return {
      effectiveFrom: this.from(), editKind: this.kind(), reason: this.reason().trim() || null,
      items: this.codes.filter((c) => isShown(this.data.config, c, v)).map((c) => ({ code: c, value: (this.values[c] ?? '').trim() })),
    };
  }

  validate(): Record<string, string> {
    const e: Record<string, string> = {};
    if (!this.from()) e['effectiveFrom'] = this.s.dateRequired;
    const v: VehicleValues = { core: {}, attrs: this.values };
    for (const r of this.data.config.required_fields ?? []) {
      const code = r.field.startsWith('attribute:') ? r.field.slice(10) : null;
      if (!code || !this.codes.includes(code) || !applies(r, v)) continue;
      if (!(this.values[code] ?? '').trim()) e[r.error_key ?? code] = r.message ?? r.label;
    }
    if (this.codes.some((c) => (ATTRIBUTE_KINDS[c]?.kind === 'choice') && !(this.values[c] ?? '').trim())) {
      const c = this.codes.find((x) => ATTRIBUTE_KINDS[x]?.kind === 'choice')!;
      e[c] ??= this.s.ownershipRequired;
    }
    if (this.kind() === 'correction' || this.reason().trim()) {
      const r = reasonError(this.reason());
      if (r) e['reason'] = r;
    }
    return e;
  }

  async save(): Promise<void> {
    this.failure.set(null);
    const e = this.validate();
    this.e.set(e);
    if (Object.keys(e).length) return;
    this.busy.set(true);
    try {
      const r = await this.api.post<unknown>(`/assets/${this.data.asset.id}/attributes/batch`, this.body());
      this.ref.close(r ?? true);
    } catch (x) {
      if (x instanceof ApiError && x.kind === 'validation' && Object.keys(x.problem?.errors ?? {}).length) this.e.set(x.fieldErrors());
      else this.failure.set(x as ApiError);
    } finally {
      this.busy.set(false);
    }
  }
}

/** The data of the pack class dispose dialog. */
export interface FleetDisposeData { asset: AssetDetail; answer: PackConfigAnswer }

/**
 * Run 13 R1 (FLT-17; spec R1 3.3 and 6): the dispose dialog of an asset whose class has pack rules. The reason comes from the class's own
 * disposal reason list. A 409 disposal_blocked lists the open items; a clock or an out-of-service episode takes a recorded decision with a
 * reason of 10 to 500 characters (POST /assets/{id}/disposal-decisions, fleet.approve); a hold is lifted on its own record. After a decision
 * the person disposes again; the server runs every guard again.
 */
@Component({
  selector: 'ww-fleet-dispose-dialog',
  imports: [MatDialogModule, StateBanner, RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <h2 mat-dialog-title>{{ title }}</h2>
    <form data-ww-form="fleet-dispose" (submit)="$event.preventDefault(); dispose()" novalidate>
      <mat-dialog-content>
        <p>{{ s.intro }}</p>
        <ww-state [error]="failure()" [what]="'change'" [retryable]="false" />
        @if (blockers(); as list) {
          <div class="ww-banner ww-banner--error" role="alert" data-testid="disposal-blockers" tabindex="-1" id="fd-blockers"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
            <div><h3>{{ s.blockersTitle }}</h3><p>{{ s.blockersIntro }}</p>
              <ul>@for (b of list; track b.kind + b.id) {
                <li [attr.data-blocker]="b.kind"><b>{{ kindLabel(b.kind) }}</b>: {{ b.label }}
                  @if (decided().includes(b.id)) { <span class="ww-chip ww-chip--neutral">{{ s.decided }}</span> }
                  @else if (!b.acceptsDecision) { <span class="ww-hint">{{ s.liftFirst }}</span> @if (b.kind === 'hold') { <a routerLink="/holds" mat-dialog-close>{{ kindLabel('hold') }}</a> } }
                  @else if (!canDecide) { <span class="ww-hint">{{ s.decideNeeds }}</span> }
                  @else if (deciding()?.id === b.id) {
                    <div class="ww-field" [class.is-invalid]="!!decisionError()"><label [for]="'fd-dr-' + b.id">{{ s.decisionReason }} <span class="ww-req">{{ c.req }}</span></label>
                      <textarea class="ww-textarea" [id]="'fd-dr-' + b.id" [name]="'fd-dr-' + b.id" maxlength="500" [value]="decisionReason()" (input)="decisionReason.set($any($event.target).value)"
                        [attr.aria-describedby]="'fd-dr-' + b.id + '-h fd-dr-' + b.id + '-e'"></textarea>
                      <span class="ww-hint" [id]="'fd-dr-' + b.id + '-h'">{{ s.decisionHint }}</span>
                      @if (decisionError()) { <span class="ww-error" [id]="'fd-dr-' + b.id + '-e'">{{ decisionError() }}</span> }</div>
                    <button type="button" class="ww-btn ww-btn-sm ww-btn--primary" [disabled]="busy()" (click)="decide(b)">{{ s.decisionSave }}</button>
                  } @else {
                    <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" (click)="startDecision(b)">{{ s.decide }}</button>
                  }
                </li>
              }</ul></div></div>
        }
        <div class="ww-field" [class.is-invalid]="!!e()['disposalDate']"><label for="fd-date">{{ a.disposalDate }} <span class="ww-req">{{ c.req }}</span></label>
          <input class="ww-input" id="fd-date" name="fd-date" type="date" [value]="date()" (input)="date.set($any($event.target).value)" (change)="date.set($any($event.target).value)" aria-describedby="fd-date-e" />
          @if (e()['disposalDate']) { <span class="ww-error" id="fd-date-e">{{ e()['disposalDate'] }}</span> }</div>
        <div class="ww-field" [class.is-invalid]="!!e()['disposalMethod']"><label for="fd-method">{{ a.disposalMethod }} <span class="ww-req">{{ c.opt }}</span></label>
          <input class="ww-input" id="fd-method" name="fd-method" type="text" maxlength="100" [value]="method()" (input)="method.set($any($event.target).value)" aria-describedby="fd-method-e" />
          @if (e()['disposalMethod']) { <span class="ww-error" id="fd-method-e">{{ e()['disposalMethod'] }}</span> }</div>
        <div class="ww-field" [class.is-invalid]="!!e()['disposalValue']"><label for="fd-value">{{ a.disposalValue }} <span class="ww-req">{{ c.opt }}</span></label>
          <input class="ww-input" id="fd-value" name="fd-value" type="text" maxlength="20" inputmode="decimal" [value]="value()" (input)="value.set($any($event.target).value)" aria-describedby="fd-value-e" />
          @if (e()['disposalValue']) { <span class="ww-error" id="fd-value-e">{{ e()['disposalValue'] }}</span> }</div>
        <div class="ww-field" [class.is-invalid]="!!e()['reasonValueId']"><label for="fd-reason">{{ a.reason }} <span class="ww-req">{{ c.req }}</span></label>
          <select class="ww-select" id="fd-reason" name="fd-reason" (change)="reasonId.set($any($event.target).value)" [attr.aria-invalid]="!!e()['reasonValueId']" aria-describedby="fd-reason-h fd-reason-e">
            <option value="" [selected]="!reasonId()">{{ a.chooseReason }}</option>
            @for (o of reasons() ?? []; track o.id) { <option [value]="o.id" [selected]="reasonId() === o.id">{{ o.label }}</option> }
          </select>
          @if (reasons() === null && loaded()) { <span class="ww-hint" id="fd-reason-h">{{ s.listUnreadable }}</span> }
          @if (e()['reasonValueId']) { <span class="ww-error" id="fd-reason-e">{{ e()['reasonValueId'] }}</span> }</div>
        <div class="ww-field" [class.is-invalid]="!!e()['reasonText']"><label for="fd-text">{{ a.reasonText }} <span class="ww-req">{{ c.opt }}</span></label>
          <textarea class="ww-textarea" id="fd-text" name="fd-text" maxlength="1000" [value]="text()" (input)="text.set($any($event.target).value)" aria-describedby="fd-text-e"></textarea>
          @if (e()['reasonText']) { <span class="ww-error" id="fd-text-e">{{ e()['reasonText'] }}</span> }</div>
        @if (busy()) { <div role="status" class="ww-loading">{{ c.saving }}</div> }
      </mat-dialog-content>
      <mat-dialog-actions align="end">
        <button type="button" class="ww-btn" mat-dialog-close>{{ c.cancel }}</button>
        <button type="submit" class="ww-btn ww-btn--danger" [disabled]="busy()">{{ a.disposeConfirm }}</button>
      </mat-dialog-actions>
    </form>
  `,
})
export class FleetDisposeDialog implements OnInit {
  readonly data = inject<FleetDisposeData>(MAT_DIALOG_DATA);
  private readonly ref = inject(MatDialogRef<FleetDisposeDialog>);
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  readonly s = flt.dispose;
  readonly a = ast.dlg;
  readonly c = flt.common;
  readonly title = fmt(flt.dispose.title, { asset: `${this.data.asset.tag} ${this.data.asset.name}` });
  readonly canDecide = this.session.can('fleet.approve');
  readonly reasons = signal<ReasonOption[] | null>(null);
  readonly loaded = signal(false);
  readonly date = signal(todayIn(this.data.asset.siteTimeZone));
  readonly method = signal('');
  readonly value = signal('');
  readonly reasonId = signal('');
  readonly text = signal('');
  readonly e = signal<Record<string, string>>({});
  readonly failure = signal<ApiError | null>(null);
  readonly busy = signal(false);
  readonly blockers = signal<DisposalBlocker[] | null>(null);
  readonly deciding = signal<DisposalBlocker | null>(null);
  readonly decisionReason = signal('');
  readonly decisionError = signal<string | null>(null);
  readonly decided = signal<string[]>([]);

  kindLabel = (k: string) => flt.dispose.kinds[k] ?? k.replace(/_/g, ' ');

  async ngOnInit(): Promise<void> {
    this.reasons.set(await readDisposalReasons(this.api, this.data.answer, this.session.can('configuration.view')));
    this.loaded.set(true);
  }

  validate(): Record<string, string> {
    const e: Record<string, string> = {};
    if (!this.date()) e['disposalDate'] = ast.dlg.disposalDateRequired;
    if (Number.isNaN(amountOrBlank(this.value()))) e['disposalValue'] = ast.common.money;
    if (!this.reasonId()) e['reasonValueId'] = ast.dlg.disposeReasonRequired;
    return e;
  }

  body(): Record<string, unknown> {
    return {
      disposalDate: this.date(), disposalMethod: orNull(this.method()), disposalValue: amountOrBlank(this.value()), reasonValueId: this.reasonId() || null,
      reasonText: orNull(this.text()), rowVersion: this.data.asset.rowVersion,
    };
  }

  async dispose(): Promise<void> {
    this.failure.set(null);
    const e = this.validate();
    this.e.set(e);
    if (Object.keys(e).length) return;
    this.busy.set(true);
    try {
      const r = await this.api.post<AssetDetail>(`/assets/${this.data.asset.id}/dispose`, this.body());
      this.ref.close(r ?? true);
    } catch (x) {
      const list = disposalBlockers(x);
      if (list) {
        this.blockers.set(list);
        this.decided.set([]);
        setTimeout(() => document.getElementById('fd-blockers')?.focus());
      } else if (x instanceof ApiError && x.kind === 'validation' && Object.keys(x.problem?.errors ?? {}).length) this.e.set(x.fieldErrors());
      else this.failure.set(x as ApiError);
    } finally {
      this.busy.set(false);
    }
  }

  startDecision(b: DisposalBlocker): void {
    this.deciding.set(b);
    this.decisionReason.set('');
    this.decisionError.set(null);
  }

  async decide(b: DisposalBlocker): Promise<void> {
    const err = reasonError(this.decisionReason());
    this.decisionError.set(err);
    if (err) return;
    this.busy.set(true);
    this.failure.set(null);
    try {
      await this.api.post(`/assets/${this.data.asset.id}/disposal-decisions`, {
        blockerKind: b.kind, blockerId: b.id, decision: 'closed_with_reason', reason: this.decisionReason().trim(),
      });
      this.decided.update((d) => [...d, b.id]);
      this.deciding.set(null);
    } catch (x) {
      if (x instanceof ApiError && x.kind === 'validation') this.decisionError.set(x.fieldErrors()['reason'] ?? x.message);
      else this.failure.set(x as ApiError);
    } finally {
      this.busy.set(false);
    }
  }
}

/**
 * Run 13 R1 (FLT-13, FLT-14, FLT-15; spec R1 section 6): the vehicle record card on the asset record of a pack class: the ownership and owner
 * in force with "Change ownership" (assets.edit and the class verb), the units coupled today (GET /assets/{id}/couplings?on=, site date) and
 * "Add <meter> meter" for each on-demand class meter (POST /assets/{id}/class-meters/{code}). The other attributes are edited in the
 * overview form; the history stays on the Attributes section.
 */
@Component({
  selector: 'ww-vehicle-record',
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section class="ww-card" id="t-vehicle" aria-labelledby="t-vehicle-h" data-testid="vehicle-record">
      <h2 id="t-vehicle-h" tabindex="-1">{{ s.title }}</h2>
      <p class="ww-sub">{{ s.intro }}</p>
      <dl class="ww-kv">
        @for (code of ownCodes(); track code) {
          <dt>{{ label(code) }}</dt><dd [attr.data-attr]="code">{{ shown(code) }}</dd>
        }
      </dl>
      @if (ownCodes().length) {
        @if (canChangeOwnership()) { <div class="ww-actions"><button type="button" class="ww-btn" (click)="changeOwnership()">{{ s.changeOwnership }}</button></div> }
        @else { <p class="ww-hint">{{ s.ownershipWhy }}</p> }
      }
      <h3>{{ coupledTitle() }}</h3>
      @if (couplingsFailed()) { <p class="ww-error" role="alert">{{ s.loadFailed }}</p> }
      @else if (units(); as list) {
        @if (list.length) {
          <ul data-testid="coupled-today">@for (u of list; track u.assetId) {
            <li><a class="ww-rec" [routerLink]="['/assets', u.assetId]">{{ u.tag }}</a> {{ sinceText(u) }} @if (u.changeoverDay) { <span class="ww-chip ww-chip--neutral">{{ s.changeover }}</span> }</li>
          }</ul>
        } @else { <p class="ww-muted">{{ s.noCoupled }}</p> }
      }
      @if (canAddMeter() && meters().length) {
        <div class="ww-actions">@for (m of meters(); track m.code) {
          <button type="button" class="ww-btn" [disabled]="busy()" (click)="addMeter(m.code, m.name)">{{ addLabel(m.name) }}</button>
        }</div>
      }
      <ww-state [error]="failure()" [what]="'change'" [retryable]="false" />
    </section>
  `,
})
export class VehicleRecordCard {
  readonly asset = input.required<AssetDetail>();
  readonly config = input.required<PackConfig>();
  /** The attribute rows in force (GET /assets/{id}/attributes), read by the asset record. */
  readonly rows = input<AttributeRow[]>([]);
  /** The asset's own edit permission and assets.edit (the class verb is asked of the session). */
  readonly editable = input(false);
  /** Run 13 R1: bumped by the asset page when the couplings card starts or ends a coupling. */
  readonly couplingsVersion = input(0);
  /** The asset after a change made here (a meter added), or null after an ownership change (the caller reads again). */
  readonly changed = output<AssetDetail | null>();
  readonly s = flt.record;
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly dialog = inject(MatDialog);
  private readonly saved = inject(Saved);
  readonly units = signal<CoupledUnit[] | null>(null);
  readonly couplingsFailed = signal(false);
  readonly busy = signal(false);
  readonly failure = signal<ApiError | null>(null);
  readonly today = computed(() => todayIn(this.asset().siteTimeZone));
  readonly ownCodes = computed(() => ownershipCodes(this.config()));
  readonly meters = computed(() => onDemandMeters(this.config()));
  readonly canAddMeter = computed(() => this.editable());
  readonly canChangeOwnership = computed(() => {
    const verb = this.config().action_verbs?.edit_identification;
    return this.editable() && (!verb || this.session.can(verb));
  });

  constructor() {
    effect(() => {
      const id = this.asset().id;
      const on = this.today();
      this.couplingsVersion(); // a coupling started or ended on the couplings card reloads the units coupled today
      untracked(() => void this.loadUnits(id, on));
    });
  }

  label = (code: string) => attributeLabel(this.config(), code);
  shown = (code: string) => {
    const v = this.rows().find((r) => r.code === code)?.value ?? null;
    return ATTRIBUTE_KINDS[code]?.kind === 'choice' ? ownershipLabel(v) : v || flt.common.dash;
  };
  coupledTitle = () => fmt(flt.record.coupledToday, { date: this.today() });
  sinceText = (u: CoupledUnit) => fmt(flt.record.since, { date: u.startedOn }) + (u.endedOn ? ` ${fmt(flt.record.until, { date: u.endedOn })}` : '');
  addLabel = (name: string) => fmt(flt.record.addMeter, { name: name.toLowerCase() });

  async loadUnits(id: string, on: string): Promise<void> {
    try {
      const b = await this.api.get<{ units?: CoupledUnit[] }>(`/assets/${id}/couplings`, { on });
      this.units.set(Array.isArray(b?.units) ? b.units : []);
      this.couplingsFailed.set(false);
    } catch {
      this.couplingsFailed.set(true);
    }
  }

  async changeOwnership(): Promise<void> {
    const current = Object.fromEntries(this.rows().map((r) => [r.code, r.value ?? '']));
    const data: OwnershipDialogData = { asset: this.asset(), config: this.config(), current };
    const r = await firstValueFrom(this.dialog.open(FleetOwnershipDialog, { data, width: '560px', autoFocus: 'first-tabbable', restoreFocus: true }).afterClosed());
    if (!r) return;
    this.saved.saved(flt.ownershipDialog.saved);
    this.changed.emit(null);
  }

  async addMeter(code: string, name: string): Promise<void> {
    this.busy.set(true);
    this.failure.set(null);
    try {
      const a = await this.api.post<AssetDetail>(`/assets/${this.asset().id}/class-meters/${encodeURIComponent(code)}`);
      this.saved.saved(fmt(flt.record.meterAdded, { name }));
      this.changed.emit(a && typeof a === 'object' && 'id' in a ? a : null);
    } catch (x) {
      this.failure.set(x as ApiError);
    } finally {
      this.busy.set(false);
    }
  }
}

/** Run 13 R1: the items list of a GET /assets/{id}/attributes answer. */
export const attributeRows = (b: unknown) => itemsOf<AttributeRow>(b);
