import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { en, fmt } from '../../core/i18n';
import { cfg } from '../../core/strings/config';
import { StateBanner } from '../../shell/ui';
import { SortHeader, SortState } from '../../shell/table/sort';
import { ListFoot } from '../../shell/table/list-foot';
import { EmptyState } from '../../shell/table/empty-state';
import { StatusBadge } from '../../shell/table/status-badge';
import { Saved } from '../../shell/feedback';
import { DirtyTracker } from '../../shell/dirty';
import { CustomFieldView, FormErrors, routeError, text } from './common';

export const FIELD_KINDS = ['text', 'number', 'date', 'boolean', 'choice'] as const;
/** R2b WOM-40: work orders added (the server widened applies_to in M029). */
export const FIELD_TARGETS = ['asset', 'location_node', 'work_order'] as const;

export interface FieldDraft {
  appliesTo: CustomFieldView['appliesTo'];
  label: string;
  dataKind: CustomFieldView['dataKind'];
  choices: string;
  required: boolean;
  helpText: string;
  sortOrder: string;
}

export function validateField(d: FieldDraft): Record<string, string> {
  const e: Record<string, string> = {};
  if (!d.label.trim()) e['label'] = cfg.fields.labelRequired;
  if (d.dataKind === 'choice' && !choiceList(d.choices).length) e['choices'] = cfg.fields.choicesRequired;
  if (d.sortOrder.trim() && !/^-?\d+$/.test(d.sortOrder.trim())) e['sortOrder'] = cfg.fields.orderInvalid;
  return e;
}

export function choiceList(value: string): string[] {
  return value.split(/\r?\n/).map((x) => x.trim()).filter((x) => !!x);
}

const EMPTY: FieldDraft = { appliesTo: 'asset', label: '', dataKind: 'text', choices: '', required: false, helpText: '', sortOrder: '' };

/** ref-plt-custom-fields (REF-PLT-005). */
@Component({
  selector: 'ww-custom-fields',
  imports: [FormsModule, RouterLink, StateBanner, SortHeader, ListFoot, EmptyState, StatusBadge],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/admin/settings">{{ c.nav.admin }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1>{{ s.title }}</h1><p class="ww-sub">{{ s.intro }} @if (!canEdit) { <span class="ww-chip ww-chip--neutral">{{ readOnly }}</span> }</p></div></div>
    <p class="ww-hint">{{ s.regulatoryHint }}</p>
    @if (form.summary()) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ form.summary() }}</h2><p>{{ c.common.fixBelow }}</p></div></div> }
    <ww-state [error]="actionError()" [what]="s.what" (retry)="load()" />
    @if (loadError()) {
      <ww-state [error]="loadError()" [what]="s.what" [whatData]="s.whatData" [unavailableTitle]="s.unavailableTitle" (retry)="load()" />
    } @else if (fields(); as list) {
      @if (list.length === 0) {
        <ww-empty-state [title]="s.empty" [body]="s.emptyBody">
          @if (canEdit) { <button type="button" class="ww-btn ww-btn--primary" (click)="focusAdd()">{{ s.add }}</button> }</ww-empty-state>
      } @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
          <caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th wwSort="label" [state]="sort" [label]="s.label"></th><th wwSort="appliesTo" [state]="sort" [label]="s.appliesTo"></th><th wwSort="dataKind" [state]="sort" [label]="s.dataKind"></th><th wwSort="required" [state]="sort" [label]="s.required"></th><th wwSort="order" [state]="sort" [label]="s.order"></th><th wwSort="hasValues" [state]="sort" [label]="s.hasValues"></th><th wwSort="active" [state]="sort" [label]="s.active"></th>@if (canEdit) { <th scope="col">{{ s.actions }}</th> }</tr></thead>
          <tbody>@for (f of sorted(); track f.id) {
            <tr><td>{{ f.label }}</td><td>{{ target(f.appliesTo) }}</td><td>{{ kind(f.dataKind) }}</td><td>{{ f.required ? c.common.yes : c.common.no }}</td><td>{{ f.sortOrder }}</td><td>{{ f.hasValues ? c.common.yes : c.common.no }}</td>
              <td><ww-status-badge [label]="f.active ? c.common.active : c.common.inactive" [tone]="f.active ? 'success' : 'neutral'" /></td>
              @if (canEdit) {
                <td class="ww-rowact"><button type="button" class="ww-btn ww-btn-sm" (click)="edit(f)">{{ c.common.edit }}</button>
                  <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" (click)="setActive(f, !f.active)">{{ f.active ? s.deactivate : s.reactivate }}</button></td>
              }</tr>
          }</tbody>
        </table></div>
        <ww-list-foot [shown]="list.length" [total]="list.length" [noun]="u.nouns['fields']" [showZone]="false" />
      }
      @if (canEdit) {
        <form data-ww-form="custom-fields-save" class="ww-form ww-form--wide" (ngSubmit)="save()" novalidate>
          <h2>{{ editing() ? editTitle() : s.addTitle }}</h2>
          <div class="ww-grid2">
            <div class="ww-field"><label for="fa">{{ s.appliesTo }} <span class="ww-req">{{ req }}</span></label>
              <select class="ww-select" id="fa" name="fa" [(ngModel)]="draft.appliesTo">@for (t of targets; track t) { <option [value]="t">{{ target(t) }}</option> }</select></div>
            <div class="ww-field" [class.is-invalid]="e()['label']"><label for="fl">{{ s.label }} <span class="ww-req">{{ req }}</span></label>
              <input class="ww-input" id="fl" name="fl" type="text" maxlength="200" [(ngModel)]="draft.label" aria-describedby="fl-e" />
              @if (e()['label']) { <span class="ww-error" id="fl-e">{{ e()['label'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e()['dataKind']"><label for="fk">{{ s.dataKind }} <span class="ww-req">{{ req }}</span></label>
              <select class="ww-select" id="fk" name="fk" [(ngModel)]="draft.dataKind" [disabled]="kindLocked()" aria-describedby="fk-why fk-e">@for (k of kinds; track k) { <option [value]="k">{{ kind(k) }}</option> }</select>
              @if (kindLocked()) { <span class="ww-btn-why" id="fk-why">{{ s.kindLocked }}</span> }
              @if (e()['dataKind']) { <span class="ww-error" id="fk-e">{{ e()['dataKind'] }}</span> }</div>
            @if (draft.dataKind === 'choice') {
              <div class="ww-field" [class.is-invalid]="e()['choices']"><label for="fc">{{ s.choices }} <span class="ww-req">{{ req }}</span></label>
                <textarea class="ww-textarea" id="fc" name="fc" [(ngModel)]="draft.choices" aria-describedby="fc-h fc-e"></textarea><span class="ww-hint" id="fc-h">{{ s.choicesHint }}</span>
                @if (e()['choices']) { <span class="ww-error" id="fc-e">{{ e()['choices'] }}</span> }</div>
            }
            <div class="ww-field"><label for="fh">{{ s.helpText }} <span class="ww-req">{{ opt }}</span></label><input class="ww-input" id="fh" name="fh" type="text" maxlength="500" [(ngModel)]="draft.helpText" /></div>
            <div class="ww-field" [class.is-invalid]="e()['sortOrder']"><label for="fo">{{ s.order }} <span class="ww-req">{{ opt }}</span></label>
              <input class="ww-input" id="fo" name="fo" type="text" inputmode="numeric" [(ngModel)]="draft.sortOrder" aria-describedby="fo-e" />
              @if (e()['sortOrder']) { <span class="ww-error" id="fo-e">{{ e()['sortOrder'] }}</span> }</div>
          </div>
          <div class="ww-check"><input type="checkbox" id="fr" name="fr" [(ngModel)]="draft.required" /><label for="fr">{{ s.requiredField }}</label></div>
          <div class="ww-field"><label for="fn">{{ c.common.note }} <span class="ww-req">{{ opt }}</span></label>
            <textarea class="ww-textarea" id="fn" name="fn" maxlength="1000" [(ngModel)]="note" aria-describedby="fn-h"></textarea><span class="ww-hint" id="fn-h">{{ c.common.noteHint }}</span></div>
          <div class="ww-formfoot">
            <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ editing() ? c.common.save : s.add }}</button>
            @if (editing()) { <button class="ww-btn" type="button" (click)="reset()">{{ c.common.cancel }}</button> }
          </div>
        </form>
      }
    } @else {
      <div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading" role="status">{{ loading }}</div>
    }
  `,
})
export class CustomFieldsPage implements OnInit {
  readonly c = cfg;
  readonly s = cfg.fields;
  readonly kinds = FIELD_KINDS;
  readonly targets = FIELD_TARGETS;
  readonly req = en.common.required;
  readonly opt = en.common.optional;
  readonly readOnly = en.common.readOnly;
  readonly loading = fmt(cfg.common.loadingWhat, { what: cfg.fields.what });
  readonly session = inject(Session);
  private readonly api = inject(Api);
  readonly canEdit = this.session.can('configuration.edit');
  readonly fields = signal<CustomFieldView[] | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  private readonly saved = inject(Saved);
  private readonly dirty = inject(DirtyTracker);
  readonly busy = signal(false);
  readonly u = cfg.ux;
  readonly sort = new SortState('label');
  readonly sorted = computed(() => this.sort.apply(this.fields() ?? [], {
    label: (f) => f.label, appliesTo: (f) => this.target(f.appliesTo), dataKind: (f) => this.kind(f.dataKind), required: (f) => f.required,
    order: (f) => f.sortOrder, hasValues: (f) => f.hasValues, active: (f) => f.active,
  }));
  readonly editing = signal<CustomFieldView | null>(null);
  readonly form = new FormErrors();
  readonly e = this.form.err;
  draft: FieldDraft = { ...EMPTY };
  note = '';
  target = (t: string) => cfg.fields.targets[t] ?? t;
  kind = (k: string) => cfg.fields.kinds[k] ?? k;
  kindLocked = () => !!this.editing()?.hasValues;
  editTitle = () => fmt(cfg.fields.editTitle, { label: this.editing()?.label ?? '' });

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    try {
      this.fields.set(await this.api.get<CustomFieldView[]>('/config/custom-fields'));
    } catch (x) {
      this.loadError.set(x as ApiError);
    }
  }

  edit(f: CustomFieldView): void {
    this.editing.set(f);
    this.draft = { appliesTo: f.appliesTo, label: f.label, dataKind: f.dataKind, choices: (f.choices ?? []).join('\n'), required: f.required, helpText: f.helpText ?? '', sortOrder: text(f.sortOrder) };
    this.form.clear();
    setTimeout(() => document.getElementById('fl')?.focus());
  }

  /** Cancel or a save empties the form, so nothing typed is left unsaved. */
  reset(): void {
    this.editing.set(null);
    this.draft = { ...EMPTY };
    this.form.clear();
    this.dirty.saved(); // review M2: only the form just used
  }

  focusAdd(): void {
    document.getElementById('fl')?.focus();
  }

  private async run(call: () => Promise<unknown>, label: string): Promise<void> {
    this.busy.set(true);
    this.actionError.set(null);
    try {
      await call();
      this.note = '';
      this.reset();
      this.saved.saved(fmt(cfg.ux.fieldSaved, { label }));
      this.fields.set(await this.api.get<CustomFieldView[]>('/config/custom-fields'));
    } catch (x) {
      routeError(x, this.form, this.actionError);
    } finally {
      this.busy.set(false);
    }
  }

  async save(): Promise<void> {
    if (this.form.set(validateField(this.draft))) return;
    const d = this.draft;
    const ed = this.editing();
    const body = {
      appliesTo: d.appliesTo, assetClassId: ed?.assetClassId ?? null, label: d.label.trim(), dataKind: ed?.hasValues ? ed.dataKind : d.dataKind,
      choices: d.dataKind === 'choice' ? choiceList(d.choices) : null, required: d.required, helpText: d.helpText.trim() || null,
      sortOrder: d.sortOrder.trim() ? Number(d.sortOrder.trim()) : null, rowVersion: ed?.rowVersion ?? null, note: this.note.trim() || null,
    };
    await this.run(() => (ed ? this.api.put(`/config/custom-fields/${ed.id}`, body) : this.api.post('/config/custom-fields', body)), body.label);
  }

  async setActive(f: CustomFieldView, active: boolean): Promise<void> {
    await this.run(() => this.api.post(`/config/custom-fields/${f.id}/${active ? 'reactivate' : 'deactivate'}`, { note: this.note.trim() || null }), f.label);
  }
}
