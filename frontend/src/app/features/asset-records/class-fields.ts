import { ChangeDetectionStrategy, Component, OnInit, inject, input, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { rec } from '../../core/strings/asset-records';
import { StateBanner } from '../../shell/ui';
import { FormErrors, routeError } from '../config/common';
import { AssetClassFieldValue, AssetClassFieldsView, ClassFieldDefinition, fieldInputs, validateFields } from './models';
import { Saved } from '../../shell/feedback';

type FieldLike = Pick<ClassFieldDefinition, 'definitionId' | 'label' | 'dataKind' | 'choices' | 'required' | 'helpText'>;

/** One control per class field, typed by its data kind; values are text keyed by definition id (AST-09 S2). */
@Component({
  selector: 'ww-class-field-inputs',
  imports: [FormsModule],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="ww-grid2">
      @for (f of fields(); track f.definitionId) {
        @let key = 'customFields.' + f.definitionId;
        @let id = idPrefix() + '-' + f.definitionId;
        <div class="ww-field" [class.is-invalid]="errors()[key]">
          <label [for]="id">{{ f.label }} <span class="ww-req">{{ f.required ? c.req : c.opt }}</span></label>
          @switch (f.dataKind) {
            @case ('choice') {
              <select class="ww-select" [id]="id" [name]="id" [(ngModel)]="values()[f.definitionId]" [disabled]="disabled()" [attr.aria-invalid]="!!errors()[key]" [attr.aria-describedby]="id + '-h ' + id + '-e'">
                <option value="">{{ s.choose }}</option>
                @for (ch of f.choices ?? []; track ch) { <option [value]="ch">{{ ch }}</option> }
              </select>
            }
            @case ('boolean') {
              <select class="ww-select" [id]="id" [name]="id" [(ngModel)]="values()[f.definitionId]" [disabled]="disabled()" [attr.aria-invalid]="!!errors()[key]" [attr.aria-describedby]="id + '-h ' + id + '-e'">
                <option value="">{{ s.choose }}</option><option value="true">{{ s.yes }}</option><option value="false">{{ s.no }}</option>
              </select>
            }
            @case ('date') {
              <input class="ww-input" type="date" [id]="id" [name]="id" [(ngModel)]="values()[f.definitionId]" [disabled]="disabled()" [attr.aria-invalid]="!!errors()[key]" [attr.aria-describedby]="id + '-h ' + id + '-e'" />
            }
            @case ('number') {
              <input class="ww-input" type="text" inputmode="decimal" [id]="id" [name]="id" [(ngModel)]="values()[f.definitionId]" [disabled]="disabled()" [attr.aria-invalid]="!!errors()[key]" [attr.aria-describedby]="id + '-h ' + id + '-e'" />
            }
            @default {
              <input class="ww-input" type="text" maxlength="2000" [id]="id" [name]="id" [(ngModel)]="values()[f.definitionId]" [disabled]="disabled()" [attr.aria-invalid]="!!errors()[key]" [attr.aria-describedby]="id + '-h ' + id + '-e'" />
            }
          }
          @if (f.helpText) { <span class="ww-hint" [id]="id + '-h'">{{ f.helpText }}</span> }
          @if (errors()[key]) { <span class="ww-error" [id]="id + '-e'">{{ errors()[key] }}</span> }
        </div>
      }
    </div>
  `,
})
export class ClassFieldInputs {
  readonly s = rec.fields;
  readonly c = rec.common;
  readonly idPrefix = input('cf');
  readonly fields = input<FieldLike[]>([]);
  /** Mutated in place by the controls: definition id -> text value. */
  readonly values = input<Record<string, string>>({});
  readonly errors = input<Record<string, string>>({});
  readonly disabled = input(false);
}

/**
 * Class fields on scr-ast-asset-detail (AST-09 S2): the asset class's default fields with the asset's values, editable
 * with asset edit permission on a live asset, saved with one audit event. A required field cannot be blanked.
 */
@Component({
  selector: 'ww-asset-class-fields',
  imports: [StateBanner, ClassFieldInputs],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="ww-card" id="t-classfields">
      <h2 id="t-classfields-h" tabindex="-1">{{ s.title }}</h2>
      <ww-state [error]="actionError()" [what]="s.what" [retryable]="false" />
      @if (loadError()) {
        <ww-state [error]="loadError()" [what]="s.what" [whatData]="s.whatData" [unavailableTitle]="s.unavailableTitle" [unavailableBody]="s.unavailableBody" (retry)="load()" />
      } @else if (view(); as v) {
        @if (!v.fields.length) { <p class="ww-muted">{{ s.empty }}</p> }
        @else if (v.canEdit) {
          <p class="ww-hint">{{ fmt(s.fromClass, { cls: className() }) }} {{ s.noClear }}</p>
          @if (form.summary()) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ form.summary() }}</h2><p>{{ c.fixBelow }}</p></div></div> }
          <form data-ww-form="class-fields-save" class="ww-form ww-form--wide" (submit)="$event.preventDefault(); save(v)" novalidate [attr.aria-label]="s.title">
            <ww-class-field-inputs idPrefix="acf" [fields]="v.fields" [values]="values" [errors]="form.err()" [disabled]="busy()" />
            <div class="ww-formfoot"><button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ s.save }}</button></div>
          </form>
        } @else {
          <dl class="ww-kv">@for (f of v.fields; track f.definitionId) { <dt>{{ f.label }}</dt><dd>{{ shown(f) }}</dd> }</dl>
          @if (v.readOnlyReason) { <p class="ww-hint">{{ v.readOnlyReason }}</p> }
        }
      } @else {
        <div class="ww-loading" role="status">{{ s.loading }}</div>
      }
    </div>
  `,
})
export class AssetClassFields implements OnInit {
  readonly s = rec.fields;
  readonly c = rec.common;
  readonly fmt = fmt;
  private readonly api = inject(Api);
  readonly assetId = input.required<string>();
  readonly className = input('');
  readonly view = signal<AssetClassFieldsView | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  readonly busy = signal(false);
  readonly form = new FormErrors();
  private readonly saved = inject(Saved);
  values: Record<string, string> = {};

  shown = (f: AssetClassFieldValue) => (f.value === null ? rec.common.dash : f.dataKind === 'boolean' ? (f.value === 'true' ? rec.common.yes : rec.common.no) : f.value);

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    try {
      this.fill(await this.api.get<AssetClassFieldsView>(`/assets/${this.assetId()}/custom-fields`));
    } catch (x) {
      this.loadError.set(x as ApiError);
    }
  }

  private fill(v: AssetClassFieldsView): void {
    this.values = Object.fromEntries(v.fields.map((f) => [f.definitionId, f.value ?? '']));
    this.view.set(v);
  }

  async save(v: AssetClassFieldsView): Promise<void> {
    this.actionError.set(null);
    if (this.form.set(validateFields(v.fields, this.values, true))) return;
    this.busy.set(true);
    try {
      this.fill(await this.api.put<AssetClassFieldsView>(`/assets/${this.assetId()}/custom-fields`, { fields: fieldInputs(v.fields, this.values) }));
      this.saved.saved(rec.fields.saved); // UX1 rule 9.10: the toast replaces the Run 1 inline banner
    } catch (x) {
      routeError(x, this.form, this.actionError);
    } finally {
      this.busy.set(false);
    }
  }
}
