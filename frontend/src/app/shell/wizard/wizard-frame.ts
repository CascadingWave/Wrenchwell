import { ChangeDetectionStrategy, Component, ElementRef, effect, inject, input, output, signal, untracked } from '@angular/core';
import { fmt } from '../../core/i18n';
import { wiz } from '../../core/strings/wizard';
import { AppDialog } from '../app-dialog';
import { Icon } from '../icons';
import { StepIndicator, WizardStep } from './step-indicator';

let frameSeq = 0;

/**
 * The shared wizard frame (UX1; UI Standard v2 section 10): step indicator, error summary, the projected step body and the
 * action bar Cancel, Back, primary (10.3). Next is the caller's: it validates the current step only and sets errors.
 * Cancel asks in the app dialog when anything was entered (dirty), Esc is Cancel; a disabled primary shows its reason
 * beside it (9.4). On a step change, focus moves to the step heading #wz-step-h and "Step n of N: label" is announced.
 * Each step's route belongs to the caller (10.7).
 */
@Component({
  selector: 'ww-wizard-frame',
  imports: [StepIndicator, Icon],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'wz-frame', '(keydown)': 'onKey($event)' },
  template: `
    <ww-step-indicator [steps]="steps()" [listLabel]="stepsLabel()" (stepSelect)="stepSelect.emit($event)" />
    <p class="ww-sr wz-live" aria-live="polite">{{ announce() }}</p>
    @if (errors().length) {
      <div class="wz-errsum" role="alert" tabindex="-1" #errsum>
        <h3><ww-icon name="alert" />{{ w.errorsTitle }}</h3>
        <ul>@for (e of errors(); track $index) { <li>{{ e }}</li> }</ul>
      </div>
    }
    <ng-content />
    <div class="wz-bar">
      <button type="button" class="ww-btn" (click)="cancel()">{{ w.cancel }}</button>
      <div class="wz-bar-end">
        @if (current() > 1 && backAllowed()) {
          <button type="button" class="ww-btn" (click)="back.emit()">{{ w.back }}</button>
        }
        <span class="wz-primary-wrap">
          <button type="button" class="ww-btn ww-btn--primary" [disabled]="!!primaryDisabledReason() || busy()"
            [attr.aria-describedby]="primaryDisabledReason() ? whyId : null" (click)="next.emit()">{{ primaryLabel() }}</button>
          @if (primaryDisabledReason()) {
            <span class="wz-why" [id]="whyId"><ww-icon name="lock" /><span>{{ primaryDisabledReason() }}</span></span>
          }
        </span>
      </div>
    </div>
  `,
})
export class WizardFrame {
  readonly w = wiz;
  private readonly dialog = inject(AppDialog);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);

  readonly steps = input.required<WizardStep[]>();
  readonly current = input.required<number>();
  readonly primaryLabel = input<string>(wiz.next);
  readonly dirty = input(false);
  readonly recordName = input('');
  readonly backAllowed = input(true);
  readonly primaryDisabledReason = input('');
  readonly errors = input<string[]>([]);
  readonly busy = input(false);
  /** The step list's accessible name (A3), for example "Import steps". */
  readonly stepsLabel = input('');
  /** The flow keeps a server draft: Cancel also offers Save draft and leave (Standard 10.3, 10.4). */
  readonly draftable = input(false);

  readonly next = output<void>();
  readonly back = output<void>();
  readonly cancelled = output<void>();
  /** Save draft and leave was chosen (draftable flows). */
  readonly keptDraft = output<void>();
  readonly stepSelect = output<number>();

  readonly whyId = `wz-why-${++frameSeq}`;
  readonly announce = signal('');
  private asking = false;
  private lastStep = 0;

  constructor() {
    effect(() => {
      const n = this.current();
      this.steps();
      untracked(() => {
        const first = this.lastStep === 0;
        this.lastStep = n;
        if (first) return;
        this.arrive();
      });
    });
    effect(() => {
      if (this.errors().length) setTimeout(() => this.host.nativeElement.querySelector<HTMLElement>('.wz-errsum')?.focus());
    });
  }

  /**
   * Announces "Step n of N: label" and moves focus to the step heading (rule 10.2). Runs on every step change; a page that
   * re-creates its frame for each step (a step per route) calls it once the new step is shown.
   */
  arrive(): void {
    const n = this.current();
    this.announce.set(fmt(wiz.stepOf, { n, total: this.steps().length, label: this.steps()[n - 1]?.label ?? '' }));
    setTimeout(() => this.host.nativeElement.querySelector<HTMLElement>('#wz-step-h')?.focus());
  }

  async cancel(): Promise<void> {
    // a server draft exists (draftable): always ask, so Cancel never discards a draft without the person choosing it
    if (!this.dirty() && !this.draftable()) {
      this.cancelled.emit();
      return;
    }
    if (this.asking) return;
    this.asking = true;
    try {
      const name = this.recordName() || undefined;
      const choice = this.draftable() ? await this.dialog.confirmLeave(name, { draft: true }) : await this.dialog.confirmLeave(name);
      if (choice === 'discard') this.cancelled.emit();
      else if (choice === 'draft') this.keptDraft.emit();
    } finally {
      this.asking = false;
    }
  }

  onKey(e: KeyboardEvent): void {
    if (e.key !== 'Escape' || e.defaultPrevented) return;
    e.preventDefault();
    void this.cancel();
  }
}
