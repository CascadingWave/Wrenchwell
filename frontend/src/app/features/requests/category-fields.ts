import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import { rq2 } from '../../core/strings/requests-r2b';
import { AnswerDraft, CategoryField } from './models-r2b';

/**
 * The questions of the chosen category version on a request form (staff add, public form; WRQ-11 AC1, AC3). Each question
 * has a programmatically associated label (a yes/no question is a fieldset named by its legend), its error is announced
 * through aria-describedby, and a number question opens the decimal keyboard. The host form's own (input)/(change)
 * handlers see every change (the events bubble), so the unsaved-changes tracker and the restore draft work as for any
 * field. Values are kept by the host as strings (AnswerDraft) and converted at submit (customValuesOf).
 */
@Component({
  selector: 'ww-rq-category-fields',
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    :host { display: block; }
    .ww-cf-yn { display: flex; flex-wrap: wrap; gap: var(--ww-s4); }
    .ww-cf-yn .ww-radio label, .ww-cf .ww-check label { min-height: 44px; display: inline-flex; align-items: center; }
  `],
  template: `
    @for (f of fields(); track f.key; let i = $index) {
      @let id = prefix() + '-' + i;
      @let err = errors()[f.key];
      @switch (f.type) {
        @case ('yesno') {
          <fieldset class="ww-field ww-cf" [class.is-invalid]="err" [attr.aria-describedby]="err ? id + '-e' : null">
            <legend>{{ f.label }} <span class="ww-req">{{ f.required ? s.req : s.opt }}</span></legend>
            <div class="ww-cf-yn">
              <div class="ww-radio"><input type="radio" [id]="id + '-y'" [name]="'cf-' + f.key" value="yes" [checked]="answers()[f.key] === 'yes'"
                [attr.aria-invalid]="err ? 'true' : null" (change)="set(f.key, 'yes')" /><label [for]="id + '-y'">{{ t.yes }}</label></div>
              <div class="ww-radio"><input type="radio" [id]="id + '-n'" [name]="'cf-' + f.key" value="no" [checked]="answers()[f.key] === 'no'"
                [attr.aria-invalid]="err ? 'true' : null" (change)="set(f.key, 'no')" /><label [for]="id + '-n'">{{ t.no }}</label></div>
            </div>
            @if (err) { <span class="ww-error" [id]="id + '-e'">{{ err }}</span> }
          </fieldset>
        }
        @case ('checkbox') {
          <div class="ww-field ww-cf" [class.is-invalid]="err"><div class="ww-check">
            <input type="checkbox" [id]="id" [name]="'cf-' + f.key" [checked]="answers()[f.key] === 'true'" (change)="set(f.key, $any($event.target).checked ? 'true' : '')"
              [attr.aria-invalid]="err ? 'true' : null" [attr.aria-describedby]="err ? id + '-e' : null" />
            <label [for]="id">{{ f.label }} <span class="ww-req">{{ f.required ? s.req : s.opt }}</span></label></div>
            @if (err) { <span class="ww-error" [id]="id + '-e'">{{ err }}</span> }</div>
        }
        @case ('pick') {
          <div class="ww-field ww-cf" [class.is-invalid]="err"><label [for]="id">{{ f.label }} <span class="ww-req">{{ f.required ? s.req : s.opt }}</span></label>
            <select class="ww-select" [id]="id" [name]="'cf-' + f.key" (change)="set(f.key, $any($event.target).value)"
              [attr.aria-invalid]="err ? 'true' : null" [attr.aria-describedby]="err ? id + '-e' : null">
              <option value="" [selected]="!answers()[f.key]">{{ t.choose }}</option>
              @for (o of f.options; track o) { <option [value]="o" [selected]="answers()[f.key] === o">{{ o }}</option> }
            </select>
            @if (err) { <span class="ww-error" [id]="id + '-e'">{{ err }}</span> }</div>
        }
        @default {
          <div class="ww-field ww-cf" [class.is-invalid]="err"><label [for]="id">{{ f.label }} <span class="ww-req">{{ f.required ? s.req : s.opt }}</span></label>
            <input class="ww-input" [id]="id" [name]="'cf-' + f.key" autocomplete="off"
              [attr.type]="f.type === 'number' ? 'number' : f.type === 'date' ? 'date' : 'text'"
              [attr.inputmode]="f.type === 'number' ? 'decimal' : null" [attr.step]="f.type === 'number' ? 'any' : null"
              [attr.maxlength]="f.type === 'text' ? 500 : null"
              [value]="answers()[f.key] ?? ''" (input)="set(f.key, $any($event.target).value)" (change)="set(f.key, $any($event.target).value)"
              [attr.aria-invalid]="err ? 'true' : null" [attr.aria-describedby]="err ? id + '-e' : null" />
            @if (err) { <span class="ww-error" [id]="id + '-e'">{{ err }}</span> }</div>
        }
      }
    }
  `,
})
export class CategoryFields {
  readonly s = rq2.common;
  readonly t = rq2.fields;
  readonly fields = input.required<readonly CategoryField[]>();
  readonly answers = input.required<AnswerDraft>();
  readonly errors = input<Record<string, string>>({});
  /** Element id prefix (unique per form). */
  readonly prefix = input('cf');
  readonly answer = output<{ key: string; value: string }>();

  set(key: string, value: string): void {
    this.answer.emit({ key, value });
  }
}
