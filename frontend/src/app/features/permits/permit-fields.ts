import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import { prm } from '../../core/strings/prm';
import { PERMIT_TEXT_MAX, PermitField, inputType } from './permit-models';

/**
 * Run 12 R2d (SAF-47; spec R2 section 6): the inputs of a permit's fields, one labelled control per field in schema order (text, number,
 * date, datetime in the site's time, choice and person as selects), each refused field showing its own message under its own input
 * (aria-invalid, aria-describedby). Read-only draws the values as a definition list. Used by scr-prm-new, scr-prm-detail and the cancel dialog.
 */
@Component({
  selector: 'ww-permit-fields',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (readonly()) {
      <dl class="ww-kv">
        @for (f of fields(); track f.key) { <dt>{{ f.label }}</dt><dd [attr.data-ww-permit-value]="f.key">{{ shown(f) }}</dd> }
      </dl>
    } @else {
      @for (f of fields(); track f.key) {
        <div class="ww-field" [class.is-invalid]="!!errors()[f.key]">
          <label [for]="prefix() + f.key">{{ f.label }} @if (f.required) { <span class="ww-req">{{ c.req }}</span> }</label>
          @if (f.type === 'choice' || f.type === 'person') {
            <select class="ww-select" [id]="prefix() + f.key" [name]="prefix() + f.key" [attr.data-ww-permit-field]="f.key" [attr.aria-invalid]="errors()[f.key] ? 'true' : 'false'"
              [attr.aria-describedby]="errors()[f.key] ? prefix() + f.key + '-e' : null" (change)="changed.emit({ key: f.key, value: $any($event.target).value })">
              <option value="" [selected]="!values()[f.key]">{{ c.choose }}</option>
              @if (f.type === 'choice') {
                @for (o of f.choices ?? []; track o) { <option [value]="o" [selected]="values()[f.key] === o">{{ o }}</option> }
              } @else {
                @for (p of people(); track p.id) { <option [value]="p.id" [selected]="values()[f.key] === p.id">{{ p.name }}</option> }
              }
            </select>
          } @else {
            <input class="ww-input" [id]="prefix() + f.key" [name]="prefix() + f.key" [type]="type(f)" [attr.data-ww-permit-field]="f.key"
              [attr.maxlength]="f.type === 'text' ? textMax : null" [value]="values()[f.key] ?? ''" [attr.aria-invalid]="errors()[f.key] ? 'true' : 'false'"
              [attr.aria-describedby]="errors()[f.key] ? prefix() + f.key + '-e' : null" (input)="changed.emit({ key: f.key, value: $any($event.target).value })" />
          }
          @if (errors()[f.key]) { <span class="ww-error" [id]="prefix() + f.key + '-e'">{{ errors()[f.key] }}</span> }
        </div>
      }
    }
  `,
})
export class PermitFields {
  readonly c = prm.common;
  readonly textMax = PERMIT_TEXT_MAX;
  readonly fields = input.required<PermitField[]>();
  /** Form text per field key. */
  readonly values = input<Record<string, string>>({});
  readonly errors = input<Record<string, string>>({});
  readonly prefix = input('pf-');
  readonly readonly = input(false);
  readonly people = input<{ id: string; name: string }[]>([]);
  readonly changed = output<{ key: string; value: string }>();
  type = (f: PermitField) => inputType(f.type);

  shown(f: PermitField): string {
    const v = this.values()[f.key] ?? '';
    if (!v) return this.c.dash;
    if (f.type === 'person') return this.people().find((p) => p.id === v)?.name ?? v;
    return f.type === 'datetime' ? v.replace('T', ' ') : v;
  }
}
