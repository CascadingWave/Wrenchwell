import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import { fmt } from '../../core/i18n';
import { refR2 } from '../../core/strings/refrigerant';
import { PostedCalculation } from './refrigerant-models';

/** The words of a calculation state and reason (the code itself when the strings do not name it). */
export const calcStateText = (state: string | null | undefined): string => (state ? (refR2.calc.states[state] ?? state.replace(/_/g, ' ')) : refR2.calc.none);
export const calcReasonText = (reason: string | null | undefined): string => (reason ? (refR2.calc.reasons[reason] ?? reason.replace(/_/g, ' ')) : '');
/** The rate as text ("12.5 %"), or '' when the run has none. */
export const rateText = (rate: string | null | undefined): string => (rate === null || rate === undefined || rate === '' ? '' : fmt(refR2.calc.ratePercent, { rate }));

/**
 * Run 14 R2 (REF-12 to REF-16; spec R2 section 8): the result strip of a posted addition: the state, the reason, the rate as text, and the
 * link to the transaction detail that shows the calculation read (steps, inputs, parameter set and run chain). "not calculated yet" when no
 * calculation ran (the method is not chosen, the parameters are not approved, or the person may not run calculations).
 */
@Component({
  selector: 'ww-ref-calc-strip',
  imports: [RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <dl class="ww-kv"><dt>{{ s.title }}</dt>
      <dd data-testid="ref-calculation">@if (calc(); as k) { {{ stateText() }}@if (reasonText()) { ({{ reasonText() }}) }@if (rate()) { &middot; {{ s.rate }} {{ rate() }} } } @else { {{ s.none }} }</dd>
    </dl>
    @if (!calc()) { <p class="ww-hint">{{ s.noneHint }}</p> }
    @if (calc() && transactionId()) { <a [routerLink]="['/refrigerant/transactions', transactionId()]" data-testid="ref-calc-open">{{ s.open }}</a> }
  `,
})
export class CalcStrip {
  readonly calc = input<PostedCalculation | null | undefined>(null);
  readonly transactionId = input<string | null>(null);
  readonly s = refR2.calc;
  readonly stateText = computed(() => calcStateText(this.calc()?.state));
  readonly reasonText = computed(() => calcReasonText(this.calc()?.stateReason));
  readonly rate = computed(() => rateText(this.calc()?.ratePercent));
}
