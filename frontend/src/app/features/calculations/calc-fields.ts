import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import { calc } from '../../core/strings/calculations';
import { CalcField, DECIMAL, INTEGER, decimals, labelOf, numberLike } from './models';

/**
 * The declared fields of a calculation (inputs of a run, or parameters of a set) as form fields: a date is a date field, a yes/no value a
 * select, every number a TEXT field (inputmode decimal) so the value is sent exactly as typed (D3: decimals travel as strings; "1e3" is
 * refused at the field before anything is sent, PEN-08). The label is the field name in words ("quantity_added" -> "Quantity added").
 */
@Component({
  selector: 'ww-calc-fields',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @for (f of fields(); track f.name) {
      @let id = prefix() + '-' + f.name;
      @let err = errors()[f.name];
      <div class="ww-field" [class.is-invalid]="err"><label [for]="id">{{ label(f) }} <span class="ww-req">{{ f.required === false ? s.opt : s.req }}</span></label>
        @if (f.type === 'date') {
          <input class="ww-input" [id]="id" type="date" [value]="values()[f.name] ?? ''" (input)="changed.emit({ name: f.name, value: $any($event.target).value })"
            [attr.aria-invalid]="err ? 'true' : null" [attr.aria-describedby]="id + '-e'" />
        } @else if (f.type === 'bool') {
          <select class="ww-select" [id]="id" (change)="changed.emit({ name: f.name, value: $any($event.target).value })" [attr.aria-invalid]="err ? 'true' : null" [attr.aria-describedby]="id + '-e'">
            <option value="" [selected]="!values()[f.name]"></option>
            <option value="true" [selected]="values()[f.name] === 'true'">{{ r.yes }}</option>
            <option value="false" [selected]="values()[f.name] === 'false'">{{ r.no }}</option>
          </select>
        } @else if (f.name === 'rounding_mode') {
          <select class="ww-select" [id]="id" (change)="changed.emit({ name: f.name, value: $any($event.target).value })" [attr.aria-invalid]="err ? 'true' : null" [attr.aria-describedby]="id + '-e'">
            <option value="" [selected]="!values()[f.name]"></option>
            @for (m of modes; track m) { <option [value]="m" [selected]="values()[f.name] === m">{{ m }} ({{ modeText(m) }})</option> }
          </select>
        } @else {
          <input class="ww-input" [id]="id" type="text" [attr.inputmode]="numeric(f) ? 'decimal' : null" maxlength="60" autocomplete="off" [value]="values()[f.name] ?? ''"
            (input)="changed.emit({ name: f.name, value: $any($event.target).value })" [attr.aria-invalid]="err ? 'true' : null" [attr.aria-describedby]="id + '-e'" />
        }
        @if (err) { <span class="ww-error" [id]="id + '-e'">{{ err }}</span> }
      </div>
    }
  `,
})
export class CalcFields {
  readonly s = calc.common;
  readonly r = calc.run;
  readonly modes = Object.keys(calc.set.roundingModes);
  readonly fields = input.required<CalcField[]>();
  readonly values = input.required<Record<string, string>>();
  readonly errors = input<Record<string, string>>({});
  readonly prefix = input('cf');
  readonly changed = output<{ name: string; value: string }>();

  label = (f: CalcField) => (f.unit ? `${labelOf(f.name)} (${f.unit})` : labelOf(f.name));
  numeric = (f: CalcField) => f.type === 'decimal' || f.type === 'integer';
  modeText = (m: string) => calc.set.roundingModes[m] ?? m;
}

/** The form's own checks of declared fields (the server checks everything again). */
export function checkFields(fields: CalcField[], values: Record<string, string>, requiredText: string): Record<string, string> {
  const r = calc.run;
  const e: Record<string, string> = {};
  for (const f of fields) {
    const v = values[f.name] ?? '';
    if (!v.trim()) {
      if (f.required !== false) e[f.name] = requiredText.replace('{name}', labelOf(f.name));
      continue;
    }
    if (f.type === 'decimal') {
      if (!DECIMAL.test(v)) e[f.name] = f.scale !== null && f.scale !== undefined ? scaleText(f.scale) : r.decimal;
      else if (f.scale !== null && f.scale !== undefined && decimals(v) !== f.scale) e[f.name] = scaleText(f.scale);
    } else if (f.type === 'integer') {
      if (!INTEGER.test(v)) e[f.name] = r.integer;
    } else if (f.type === 'bool') {
      if (v !== 'true' && v !== 'false') e[f.name] = r.bool;
    } else if (f.type !== 'date' && f.type !== 'text' && numberLike(v)) {
      // a field of unknown type: a JSON-number-like value is never sent (it would read as a number, not the digits typed)
      e[f.name] = r.numberLike;
    }
  }
  return e;
}

function scaleText(n: number): string {
  const example = n > 0 ? `6.${'0'.repeat(n)}` : '6';
  return calc.run.decimalScale.replace('{n}', String(n)).replace('{example}', example);
}
