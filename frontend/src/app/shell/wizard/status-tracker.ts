import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { wiz } from '../../core/strings/wizard';
import { Icon, IconName } from '../icons';
import { STEP_CLASSES, STEP_ICONS } from './step-indicator';

export type TrackerState = 'done' | 'current' | 'upcoming' | 'skipped' | 'rejected' | 'cancelled' | 'withdrawn' | 'suspended';

export interface TrackerStep {
  label: string;
  state: TrackerState;
  /** A screen-specific word in place of the standard state word. */
  stateWord?: string;
  /** Optional "when and who" line under the label. */
  when?: string;
}

const STOPPED: TrackerState[] = ['rejected', 'cancelled', 'withdrawn', 'suspended'];

/** Transfer request and approval (Standard 10.9, P5): Requested, Approved, Completed; Rejected or Cancelled on step 2. */
export function transferTracker(status: 'requested' | 'approved' | 'completed' | 'rejected' | 'cancelled' | string): TrackerStep[] {
  const t = wiz.transfer;
  const states: Record<string, TrackerState[]> = {
    requested: ['done', 'current', 'upcoming'],
    approved: ['done', 'done', 'current'],
    completed: ['done', 'done', 'done'],
    rejected: ['done', 'rejected', 'skipped'],
    cancelled: ['done', 'cancelled', 'skipped'],
  };
  const s = states[status] ?? states['requested'];
  return [t.requested, t.approved, t.completed].map((label, i) => ({ label, state: s[i] }));
}

/**
 * Purge policy (Standard 10.9, P8): Draft and preview, Approved (by someone other than the creator), Executed; the stored
 * statuses Suspended and Withdrawn show as state words; Executed comes from the purge run record, not a stored status.
 */
export function purgeTracker(status: 'draft' | 'approved' | 'suspended' | 'withdrawn' | string, executed: boolean): TrackerStep[] {
  const p = wiz.purge;
  let s: TrackerState[];
  if (status === 'approved') s = executed ? ['done', 'done', 'done'] : ['done', 'current', 'upcoming'];
  else if (status === 'suspended') s = ['done', 'suspended', 'upcoming'];
  else if (status === 'withdrawn') s = ['done', 'withdrawn', 'skipped'];
  else s = ['current', 'upcoming', 'upcoming'];
  return [p.draft, p.approved, p.executed].map((label, i) => ({ label, state: s[i] }));
}

/**
 * Read-only status tracker (UX1; UI Standard v2 rule 10.8) for records moved by different people at different times:
 * the same visual as the step indicator, no navigation; actions stay on the record. The current state (or the step
 * where the record was rejected, cancelled, withdrawn or suspended; the last step when all are done) carries
 * aria-current="step".
 */
@Component({
  selector: 'ww-status-tracker',
  imports: [Icon],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="wz-trackerbox">
      @if (caption()) { <p class="wz-tracker-cap">{{ caption() }}</p> }
      <ol class="wz-tracker wz-steplist" [attr.aria-label]="caption() || w.progress">
        @for (s of steps(); track $index) {
          <li [class]="'wz-step ' + cls(s.state)" [attr.aria-current]="$index === currentIndex() ? 'step' : null">
            <div class="wz-step-in">
              <span class="wz-ico"><ww-icon [name]="icon(s.state)" /></span>
              <span class="wz-line1"><span class="wz-num">{{ $index + 1 }}</span><span class="wz-label">{{ s.label }}</span></span>
              <span class="wz-word">{{ s.stateWord || word(s.state) }}</span>
              @if (s.when) { <span class="wz-when">{{ s.when }}</span> }
            </div>
          </li>
        }
      </ol>
    </div>
  `,
})
export class StatusTracker {
  readonly w = wiz;
  readonly steps = input.required<TrackerStep[]>();
  readonly caption = input('');

  readonly currentIndex = computed(() => {
    const steps = this.steps();
    const i = steps.findIndex((s) => s.state === 'current' || STOPPED.includes(s.state));
    if (i >= 0) return i;
    let last = -1;
    steps.forEach((s, idx) => {
      if (s.state === 'done') last = idx;
    });
    return last;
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
}
