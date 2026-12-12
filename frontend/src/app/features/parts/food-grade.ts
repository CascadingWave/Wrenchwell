import { ChangeDetectionStrategy, Component, inject, input, output, signal } from '@angular/core';
import { ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { food } from '../../core/strings/food';
import { uuidv7 } from '../assets/models';
import { WoDialog } from '../work-orders/dialog';
import { OpApi } from '../work-orders/op-api';
import { problemCode } from '../work-orders/models';
import { PartView } from './parts-models';

export const FOOD_GRADE_REASON_MIN = 3;
export const FOOD_GRADE_REASON_MAX = 500;

/** Run 15 R5 (FDA-09; spec 4.5): POST /parts/{id}/food-grade body (value null = not recorded). */
export function foodGradeBody(value: string, reason: string, rowVersion: number | null | undefined): { value: boolean | null; reason: string; rowVersion: number | null } {
  return { value: value === 'true' ? true : value === 'false' ? false : null, reason: (reason ?? '').trim(), rowVersion: rowVersion ?? null };
}

/** The reason rule of the dedicated route (3 to 500 characters, trimmed); the server repeats it. */
export function foodGradeErrors(reason: string | null | undefined): Record<string, string> {
  const r = (reason ?? '').trim();
  return r.length < FOOD_GRADE_REASON_MIN || r.length > FOOD_GRADE_REASON_MAX ? { reason: food.foodGrade.reasonRequired } : {};
}

/** Run 15 R5 (FDA-09): the readable text of 422 food_grade_protected (a changed food grade through the part edit), else null. */
export function foodGradeProblemText(x: unknown): string | null {
  return problemCode(x) === 'food_grade_protected' ? food.foodGrade.protectedText : null;
}

/** Run 15 R5 (FDA-09): the part save body; an edit leaves foodGrade out (the part edit never changes it), a create keeps it. */
export function partEditBody<T extends Record<string, unknown>>(body: T, editing: boolean): Partial<T> {
  if (!editing) return body;
  const { foodGrade: _dropped, ...rest } = body;
  return rest as Partial<T>;
}

/** The select value of a food grade ('' not recorded). */
export const foodGradeValue = (v: boolean | null | undefined) => (v === true ? 'true' : v === false ? 'false' : '');
/** The readable food grade. */
export const foodGradeText = (v: boolean | null | undefined) => (v === true ? food.foodGrade.yes : v === false ? food.foodGrade.no : food.foodGrade.notRecorded);

/**
 * Run 15 R5 (FDA-09; spec 4.5, 9.2): "Change food grade" on the part editor (inventory.edit). Value (yes, no, not recorded) and a reason of 3 to
 * 500 characters, posted to the dedicated route with the part's row version and X-Client-Operation-Id (a retry after a lost answer reuses it).
 * A stale row version (409) says someone else changed the part. The answer (the part) is emitted so the editor keeps the fresh row version.
 */
@Component({
  selector: 'ww-food-grade',
  imports: [WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.fg .ww-textarea,.fg .ww-select{width:100%;max-width:100%;box-sizing:border-box}`],
  template: `
    <button type="button" class="ww-btn" data-testid="food-grade-change" (click)="open()">{{ s.action }}</button>
    @if (opened()) {
      <ww-wo-dialog [heading]="title()" [intro]="s.intro" (dismissed)="close()">
        <form class="fg" data-ww-form="food-grade" (submit)="$event.preventDefault(); save()" novalidate>
          <p>{{ current() }}</p>
          <div class="ww-field"><label for="fg-v">{{ s.value }}</label>
            <select class="ww-select" id="fg-v" name="value" (change)="value.set($any($event.target).value)">
              <option value="" [selected]="value() === ''">{{ s.notRecorded }}</option>
              <option value="true" [selected]="value() === 'true'">{{ s.yes }}</option>
              <option value="false" [selected]="value() === 'false'">{{ s.no }}</option>
            </select></div>
          <div class="ww-field" [class.is-invalid]="!!err()['reason']"><label for="fg-r">{{ s.reason }} <span class="ww-req">(required)</span></label>
            <textarea class="ww-textarea" id="fg-r" name="reason" rows="3" maxlength="500" [value]="reason()" (input)="reason.set($any($event.target).value)"
              [attr.aria-invalid]="err()['reason'] ? true : null" [attr.aria-describedby]="err()['reason'] ? 'fg-r-e' : null"></textarea>
            @if (err()['reason']) { <span class="ww-error" id="fg-r-e">{{ err()['reason'] }}</span> }</div>
          @if (failure()) { <p class="ww-error" role="alert">{{ failure() }}</p> }
          <div class="ww-actions">
            <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ busy() ? s.saving : s.save }}</button>
            <button type="button" class="ww-btn" (click)="close()">Cancel</button></div>
        </form>
      </ww-wo-dialog>
    }
  `,
})
export class FoodGradeDialog {
  readonly part = input.required<PartView>();
  readonly changed = output<PartView>();
  readonly s = food.foodGrade;
  private readonly op = inject(OpApi);
  readonly opened = signal(false);
  readonly value = signal('');
  readonly reason = signal('');
  readonly err = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  private opId: string | null = null;
  title = () => fmt(food.foodGrade.title, { part: this.part().partNumber });
  current = () => fmt(food.foodGrade.current, { value: foodGradeText(this.part().foodGrade) });

  open(): void {
    this.value.set(foodGradeValue(this.part().foodGrade));
    this.reason.set('');
    this.err.set({});
    this.failure.set(null);
    this.opId = null;
    this.opened.set(true);
  }

  close(): void {
    this.opened.set(false);
  }

  async save(): Promise<void> {
    if (this.busy()) return;
    const e = foodGradeErrors(this.reason());
    this.err.set(e);
    this.failure.set(null);
    if (Object.keys(e).length) {
      setTimeout(() => document.getElementById('fg-r')?.focus());
      return;
    }
    this.busy.set(true);
    this.opId ??= uuidv7();
    try {
      const p = this.part();
      const saved = await this.op.post<PartView>(`/parts/${p.id}/food-grade`, foodGradeBody(this.value(), this.reason(), p.rowVersion), this.opId);
      this.opId = null;
      this.opened.set(false);
      this.changed.emit(saved);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (x.status > 0 && x.status < 500) this.opId = null;
      if (x.kind === 'validation' && x.fieldErrors()['reason']) this.err.set({ reason: x.fieldErrors()['reason'] });
      this.failure.set(x.status === 409 || x.status === 412 ? this.s.conflict : (foodGradeProblemText(x) ?? x.problem?.detail ?? this.s.failed));
    } finally {
      this.busy.set(false);
    }
  }
}
