import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import { ParamField, humanize } from './reports-models';
import { rpt } from './reports-strings';

/**
 * Run 6 R1b: the parameter fields of a KPI draft (scr-kpi-version and scr-kpi-settings), one per declared parameter, labelled from
 * reports-strings. Lives inside the caller's form, so typing marks that form dirty; a server error shows at its field ("p.<name>").
 */
@Component({
  selector: 'ww-rpt-param-fields',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @for (f of fields(); track f.name) {
      @let id = prefix() + '-' + f.name;
      @let err = errors()['p.' + f.name];
      @if (f.kind === 'bool') {
        <div class="ww-field" [class.is-invalid]="!!err">
          <label class="ww-check" [for]="id"><input type="checkbox" [id]="id" [name]="f.name" [checked]="texts()[f.name] === 'true'"
            [attr.aria-describedby]="err ? id + '-e' : null" (change)="changed.emit({ name: f.name, text: String($any($event.target).checked) })"> {{ f.label }}</label>
          @if (err) { <span class="ww-error" [id]="id + '-e'">{{ err }}</span> }
        </div>
      } @else {
        <div class="ww-field" [class.is-invalid]="!!err">
          <label [for]="id">{{ f.label }} @if (f.nullable) { <span class="ww-req">{{ c.opt }}</span> }</label>
          @if (f.kind === 'choice' && f.choices) {
            <select class="ww-select" [id]="id" [name]="f.name" [value]="texts()[f.name]" [attr.aria-invalid]="err ? 'true' : null"
              [attr.aria-describedby]="describedBy(id, f, err)" (change)="changed.emit({ name: f.name, text: $any($event.target).value })">
              @for (ch of f.choices; track ch) { <option [value]="ch" [selected]="ch === texts()[f.name]">{{ word(ch) }}</option> }
            </select>
          } @else {
            <input class="ww-input" [id]="id" [name]="f.name" [type]="f.kind === 'int' || f.kind === 'decimal' ? 'number' : 'text'"
              [attr.step]="f.kind === 'int' ? 1 : f.kind === 'decimal' ? 'any' : null" [attr.min]="f.min" [attr.max]="f.max" [value]="texts()[f.name]"
              [attr.aria-invalid]="err ? 'true' : null" [attr.aria-describedby]="describedBy(id, f, err)"
              (input)="changed.emit({ name: f.name, text: $any($event.target).value })">
          }
          @if (f.hint) { <span class="ww-hint" [id]="id + '-h'">{{ f.hint }}</span> }
          @if (err) { <span class="ww-error" [id]="id + '-e'">{{ err }}</span> }
        </div>
      }
    }
  `,
})
export class ParamFields {
  readonly c = rpt.common;
  readonly String = String;
  readonly fields = input<ParamField[]>([]);
  readonly texts = input<Record<string, string>>({});
  readonly errors = input<Record<string, string>>({});
  readonly prefix = input('rpt-p');
  readonly changed = output<{ name: string; text: string }>();

  word = (v: string) => humanize(v);

  describedBy(id: string, f: ParamField, err: string | undefined): string | null {
    const ids = [f.hint ? `${id}-h` : '', err ? `${id}-e` : ''].filter(Boolean);
    return ids.length ? ids.join(' ') : null;
  }
}
