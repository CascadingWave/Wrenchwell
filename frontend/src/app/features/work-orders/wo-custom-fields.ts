import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import { fmt } from '../../core/i18n';
import { wo2 } from '../../core/strings/work-orders-r2b';
import { LookupCustomField, WorkOrderCustomValue } from './models';

/** Entered custom field values keyed by definition id, as typed (boolean 'true' / 'false' / ''). */
export type CustomDraft = Record<string, string>;

/** Is the field required at this point (create: on the add form; start: before the start transition)? */
export function requiredNow(f: LookupCustomField, point: 'create' | 'start'): boolean {
  return f.requiredAt === 'create' || (point === 'start' && f.requiredAt === 'start');
}

/** Client checks (the server repeats them): required at this point, number, date and choice. Keys are definition ids. */
export function validateCustom(fields: readonly LookupCustomField[], values: CustomDraft, point: 'create' | 'start'): Record<string, string> {
  const e: Record<string, string> = {};
  for (const f of fields) {
    const v = (values[f.id] ?? '').trim();
    if (!v) {
      if (requiredNow(f, point)) e[f.id] = wo2.fields.required;
      continue;
    }
    if (f.dataKind === 'number' && !Number.isFinite(Number(v))) e[f.id] = wo2.fields.numberInvalid;
    else if (f.dataKind === 'date' && !/^\d{4}-\d{2}-\d{2}$/.test(v)) e[f.id] = wo2.fields.dateInvalid;
  }
  return e;
}

/**
 * The customValues JSON keyed by definition id: number as a JSON number, boolean as true/false, text, choice and date as
 * strings. Unanswered fields are left out, or sent as null when keepEmpty (an edit that clears a stored value).
 */
export function customValuesOf(fields: readonly LookupCustomField[], values: CustomDraft, keepEmpty = false): Record<string, unknown> {
  const out: Record<string, unknown> = {};
  for (const f of fields) {
    const v = (values[f.id] ?? '').trim();
    if (!v) {
      if (keepEmpty && f.id in values) out[f.id] = null;
      continue;
    }
    out[f.id] = f.dataKind === 'number' ? Number(v) : f.dataKind === 'boolean' ? v === 'true' : v;
  }
  return out;
}

/** The stored values as a draft. */
export function draftOf(stored: readonly WorkOrderCustomValue[] | null | undefined): CustomDraft {
  const d: CustomDraft = {};
  for (const s of stored ?? []) d[s.definitionId] = s.value === null || s.value === undefined ? '' : String(s.value);
  return d;
}

/** A stored value as words. */
export function valueText(s: WorkOrderCustomValue): string {
  if (s.value === null || s.value === undefined || s.value === '') return wo2.fields.empty;
  if (typeof s.value === 'boolean') return s.value ? wo2.fields.yes : wo2.fields.no;
  if (s.dataKind === 'boolean') return s.value === 'true' ? wo2.fields.yes : wo2.fields.no;
  if (typeof s.value === 'number') return s.value.toLocaleString('en-US', { maximumFractionDigits: 6 });
  return String(s.value);
}

/** Field errors of a 422/409 answer mapped to definition ids: customValues.<id>, the bare id, or a "missing" list of ids or labels. */
export function customErrorsOf(fields: readonly LookupCustomField[], fieldErrors: Record<string, string>, missing: unknown): Record<string, string> {
  const e: Record<string, string> = {};
  const byId = new Map(fields.map((f) => [f.id.toLowerCase(), f.id]));
  const byLabel = new Map(fields.map((f) => [f.label.toLowerCase(), f.id]));
  for (const [k, msg] of Object.entries(fieldErrors)) {
    const m = /([0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})/i.exec(k);
    const id = m ? byId.get(m[1].toLowerCase()) : undefined;
    if (id) e[id] = msg;
  }
  if (Array.isArray(missing)) {
    for (const x of missing) {
      const key = typeof x === 'string' ? x : (x as { definitionId?: string; id?: string; label?: string } | null)?.definitionId ?? (x as { id?: string })?.id ?? (x as { label?: string })?.label;
      if (typeof key !== 'string') continue;
      const id = byId.get(key.toLowerCase()) ?? byLabel.get(key.toLowerCase());
      if (id && !e[id]) e[id] = wo2.fields.required;
    }
  }
  return e;
}

/**
 * The work order custom fields as form controls (WOM-40 AC2, AC5: scr-wom-add and the detail's edit form). Labels are
 * associated, a number field opens the decimal keyboard, errors are announced through aria-describedby, and a field the
 * type needs later says when ("Needed before work starts"). The host form's (input)/(change) handlers see every change.
 */
@Component({
  selector: 'ww-wo-custom-fields',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (fields().length) {
      <fieldset class="ww-fieldset" [attr.aria-describedby]="prefix() + '-h'"><legend>{{ t.title }}</legend>
        <p class="ww-hint" [id]="prefix() + '-h'">{{ t.hint }}</p>
        @for (f of fields(); track f.id; let i = $index) {
          @let id = prefix() + '-' + i;
          @let err = errors()[f.id];
          @let req = required(f);
          @let note = later(f);
          @let described = [f.helpText ? id + '-h' : '', note ? id + '-n' : '', err ? id + '-e' : ''].join(' ').trim();
          <div class="ww-field" [class.is-invalid]="err"><label [for]="id">{{ f.label }} <span class="ww-req">{{ req ? c.req : c.opt }}</span></label>
            @switch (f.dataKind) {
              @case ('choice') {
                <select class="ww-select" [id]="id" [name]="id" (change)="set(f.id, $any($event.target).value)" [attr.aria-invalid]="err ? 'true' : null" [attr.aria-describedby]="described || null">
                  <option value="" [selected]="!values()[f.id]">{{ t.choose }}</option>
                  @if (values()[f.id] && !(f.choices ?? []).includes(values()[f.id])) { <option [value]="values()[f.id]" selected>{{ notOffered(values()[f.id]) }}</option> }
                  @for (ch of f.choices ?? []; track ch) { <option [value]="ch" [selected]="ch === values()[f.id]">{{ ch }}</option> }
                </select>
              }
              @case ('boolean') {
                <select class="ww-select" [id]="id" [name]="id" (change)="set(f.id, $any($event.target).value)" [attr.aria-invalid]="err ? 'true' : null" [attr.aria-describedby]="described || null">
                  <option value="" [selected]="!values()[f.id]">{{ t.choose }}</option>
                  <option value="true" [selected]="values()[f.id] === 'true'">{{ t.yes }}</option>
                  <option value="false" [selected]="values()[f.id] === 'false'">{{ t.no }}</option>
                </select>
              }
              @default {
                <input class="ww-input" [id]="id" [name]="id" autocomplete="off"
                  [attr.type]="f.dataKind === 'number' ? 'number' : f.dataKind === 'date' ? 'date' : 'text'"
                  [attr.inputmode]="f.dataKind === 'number' ? 'decimal' : null" [attr.step]="f.dataKind === 'number' ? 'any' : null"
                  [attr.maxlength]="f.dataKind === 'text' ? 500 : null" [value]="values()[f.id] ?? ''"
                  (input)="set(f.id, $any($event.target).value)" (change)="set(f.id, $any($event.target).value)"
                  [attr.aria-invalid]="err ? 'true' : null" [attr.aria-describedby]="described || null" />
              }
            }
            @if (f.helpText) { <span class="ww-hint" [id]="id + '-h'">{{ f.helpText }}</span> }
            @if (note) { <span class="ww-hint" [id]="id + '-n'">{{ note }}</span> }
            @if (err) { <span class="ww-error" [id]="id + '-e'">{{ err }}</span> }
          </div>
        }
      </fieldset>
    }
  `,
})
export class WoCustomFields {
  readonly t = wo2.fields;
  readonly c = { req: '(required)', opt: '(optional)' };
  readonly fields = input.required<readonly LookupCustomField[]>();
  readonly values = input.required<CustomDraft>();
  readonly errors = input<Record<string, string>>({});
  readonly prefix = input('wcf');
  /** The point the form is at: create (the add form) or start (an edit before work starts). */
  readonly point = input<'create' | 'start'>('create');
  readonly value = output<{ id: string; value: string }>();

  required = (f: LookupCustomField) => requiredNow(f, this.point());
  later = (f: LookupCustomField) => (this.required(f) ? '' : f.requiredAt === 'start' ? this.t.atStart : f.requiredAt === 'closeout' ? this.t.atCloseout : '');
  notOffered = (v: string) => fmt(this.t.notOffered, { value: v });

  set(id: string, value: string): void {
    this.value.emit({ id, value });
  }
}
