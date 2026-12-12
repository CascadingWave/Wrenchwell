import { ChangeDetectionStrategy, Component, computed, input, output, signal } from '@angular/core';
import { fmt } from '../../core/i18n';
import { wiz } from '../../core/strings/wizard';
import { Icon, IconName } from '../icons';

export type StepState = 'done' | 'current' | 'upcoming' | 'attention' | 'skipped';

export interface WizardStep {
  label: string;
  state: StepState;
}

/** The icon and CSS class of each step state (Standard 10.2: state is never colour alone; word + icon). */
export const STEP_ICONS: Record<string, IconName> = {
  done: 'check', current: 'dot', upcoming: 'circle', attention: 'alert', skipped: 'dash',
  rejected: 'x', cancelled: 'ban', withdrawn: 'ban', suspended: 'pause',
};

export const STEP_CLASSES: Record<string, string> = {
  done: 'is-done', current: 'is-current', upcoming: 'is-upcoming', attention: 'is-attention', skipped: 'is-notneeded',
  rejected: 'is-stopped', cancelled: 'is-stopped', withdrawn: 'is-stopped', suspended: 'is-attention',
};

/**
 * Wizard step indicator (UX1; UI Standard v2 rule 10.2): number, label, state word and icon per step; aria-current="step"
 * on the current step; done steps are buttons that go back to that step, other steps are not clickable. On a phone it
 * collapses to "Step 2 of 5: label" with an expandable list.
 */
@Component({
  selector: 'ww-step-indicator',
  imports: [Icon],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="wz-steps" [class.is-open]="open()" [attr.aria-label]="heading() || w.steps">
      <div class="wz-phoneline">
        <button type="button" [attr.aria-expanded]="open()" aria-controls="wz-steplist" (click)="open.set(!open())">
          <span class="wz-steps-phone">{{ phoneText() }}</span>
          <span class="ww-sr">{{ w.showSteps }}</span>
          <ww-icon name="chev" />
        </button>
      </div>
      <ol class="wz-steps wz-steplist" id="wz-steplist" [attr.aria-label]="listLabel() || w.steps">
        @for (s of steps(); track $index) {
          <li class="wz-step" [class]="'wz-step ' + cls(s.state)" [attr.aria-current]="$index === currentIndex() && (s.state === 'current' || s.state === 'attention') ? 'step' : null">
            @if (s.state === 'done') {
              <button type="button" class="wz-step-in" [attr.aria-label]="goText($index, s.label)" (click)="stepSelect.emit($index)">
                <span class="wz-ico"><ww-icon [name]="icon(s.state)" /></span>
                <span class="wz-line1"><span class="wz-num">{{ $index + 1 }}</span><span class="wz-label">{{ s.label }}</span></span>
                <span class="wz-word">{{ word(s.state) }}</span>
              </button>
            } @else {
              <div class="wz-step-in">
                <span class="wz-ico"><ww-icon [name]="icon(s.state)" /></span>
                <span class="wz-line1"><span class="wz-num">{{ $index + 1 }}</span><span class="wz-label">{{ s.label }}</span></span>
                <span class="wz-word">{{ word(s.state) }}</span>
              </div>
            }
          </li>
        }
      </ol>
    </nav>
  `,
})
export class StepIndicator {
  readonly w = wiz;
  readonly steps = input.required<WizardStep[]>();
  readonly heading = input('');
  /** The step list's accessible name (A3), for example "Import steps"; default "Steps". */
  readonly listLabel = input('');
  readonly stepSelect = output<number>();
  readonly open = signal(false);

  readonly currentIndex = computed(() => {
    const i = this.steps().findIndex((s) => s.state === 'current' || s.state === 'attention');
    return i < 0 ? this.steps().length - 1 : i;
  });

  readonly phoneText = computed(() => {
    const i = this.currentIndex();
    return fmt(wiz.stepOf, { n: i + 1, total: this.steps().length, label: this.steps()[i]?.label ?? '' });
  });

  icon(state: string): IconName {
    return STEP_ICONS[state] ?? 'circle';
  }

  cls(state: string): string {
    return STEP_CLASSES[state] ?? 'is-upcoming';
  }

  word(state: string): string {
    return wiz.states[state] ?? state;
  }

  goText(i: number, label: string): string {
    return `${fmt(wiz.goTo, { n: i + 1, label })}, ${wiz.states['done']}`;
  }
}
