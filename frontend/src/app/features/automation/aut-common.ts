import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input, output, signal } from '@angular/core';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { Toast } from '../../shell/toast';
import { WoDialog } from '../work-orders/dialog';
import { AutEngine, detailOf, errorsOf, outcomeLook, outcomeWord, pausedLines, stateLook, stateWord } from './aut-models';
import { aut } from './aut-strings';

/** PLT-61 AC1: "Automation is paused" on every automation screen while the kill switch is on (who, when, why; events dropped). */
@Component({
  selector: 'ww-aut-paused',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (engine.state()?.paused) {
      <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10074;&#10074;</span>
        <div><h2>{{ s.title }}</h2>@for (l of lines(); track $index) { <p>{{ l }}</p> }</div></div>
    }
  `,
})
export class AutPaused implements OnInit {
  readonly s = aut.paused;
  readonly engine = inject(AutEngine);
  private readonly session = inject(Session);
  readonly lines = computed(() => {
    const e = this.engine.state();
    return e ? pausedLines(e, this.session.me()?.organization.defaultTimeZone ?? 'UTC') : [];
  });

  ngOnInit(): void {
    void this.engine.load();
  }
}

/** A rule state word with its icon (scr-aut-rule-list chips). */
@Component({
  selector: 'ww-aut-state',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<span [class]="'ww-status ww-status--' + look().tone"><svg class="ww-ico" aria-hidden="true" focusable="false"><use [attr.href]="'#i-' + look().icon"></use></svg>{{ word() }}</span>`,
})
export class AutState {
  readonly state = input.required<string>();
  readonly look = computed(() => stateLook(this.state()));
  readonly word = computed(() => stateWord(this.state()));
}

/** A run outcome word with its icon (scr-aut-run-log). */
@Component({
  selector: 'ww-aut-outcome',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<span [class]="'ww-status ww-status--' + look().tone"><svg class="ww-ico" aria-hidden="true" focusable="false"><use [attr.href]="'#i-' + look().icon"></use></svg>{{ word() }}</span>`,
})
export class AutOutcome {
  readonly outcome = input.required<string>();
  readonly look = computed(() => outcomeLook(this.outcome()));
  readonly word = computed(() => outcomeWord(this.outcome()));
}

export type AutVerb = 'enable' | 'disable' | 'retire';

/**
 * Enable, Disable or Retire one rule (PLT-59; K141 POST /automation/rules/{id}/{verb} { rowVersion, reason }): a dialog naming the rule, the
 * reason (required to disable or retire, optional to enable), then the POST. Emits done after a 2xx.
 */
@Component({
  selector: 'ww-aut-transition',
  imports: [WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <ww-wo-dialog [heading]="heading()" [intro]="intro()" (dismissed)="closed.emit()">
      <form class="ww-form" data-ww-nodirty (submit)="$event.preventDefault(); go()" novalidate>
        <div class="ww-field" [class.is-invalid]="!!error()"><label for="aut-tr-reason">{{ s.reason }} <span class="ww-req">{{ needsReason() ? c.req : c.opt }}</span></label>
          <textarea class="ww-textarea" id="aut-tr-reason" rows="3" maxlength="500" [value]="reason()" (input)="reason.set($any($event.target).value)"
            [attr.aria-invalid]="error() ? 'true' : null" [attr.aria-describedby]="error() ? 'aut-tr-reason-e' : null"></textarea>
          @if (error(); as e) { <span class="ww-error" id="aut-tr-reason-e">{{ e }}</span> }</div>
        @if (failure(); as f) {
          <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ s.failed }}</h2><p>{{ f }}</p></div></div>
        }
        <div class="ww-formfoot">
          <button type="button" class="ww-btn" (click)="closed.emit()">{{ c.cancel }}</button>
          <button type="submit" class="ww-btn" [class.ww-btn--primary]="verb() === 'enable'" [class.ww-btn--danger]="verb() !== 'enable'" [disabled]="busy()">{{ confirm() }}</button>
        </div>
      </form>
    </ww-wo-dialog>
  `,
})
export class AutTransition {
  readonly s = aut.transition;
  readonly c = aut.common;
  private readonly api = inject(Api);
  private readonly toast = inject(Toast);
  readonly rule = input.required<{ id: string; code: string; name: string; rowVersion: number; currentVersion?: number; enabledVersion?: number | null; state?: string }>();
  readonly verb = input.required<AutVerb>();
  readonly done = output<void>();
  readonly closed = output<void>();
  readonly reason = signal('');
  readonly error = signal<string | null>(null);
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);

  readonly needsReason = computed(() => this.verb() !== 'enable');
  readonly heading = computed(() => fmt(this.verb() === 'enable' ? this.s.enableTitle : this.verb() === 'disable' ? this.s.disableTitle : this.s.retireTitle,
    { code: `${this.rule().code} ${this.rule().name}` }));
  readonly intro = computed(() => {
    const r = this.rule();
    if (this.verb() === 'enable')
      return r.state === 'enabled' && r.enabledVersion && r.currentVersion && r.currentVersion !== r.enabledVersion
        ? fmt(this.s.enableVersionIntro, { version: r.currentVersion, running: r.enabledVersion }) : this.s.enableIntro;
    return this.verb() === 'disable' ? this.s.disableIntro : this.s.retireIntro;
  });
  readonly confirm = computed(() => (this.verb() === 'enable' ? this.s.enable : this.verb() === 'disable' ? this.s.disable : this.s.retire));

  async go(): Promise<void> {
    if (this.busy()) return;
    const reason = this.reason().trim();
    if (this.needsReason() && !reason) {
      this.error.set(this.s.reasonRequired);
      setTimeout(() => document.getElementById('aut-tr-reason')?.focus());
      return;
    }
    this.error.set(null);
    this.failure.set(null);
    this.busy.set(true);
    try {
      const r = this.rule();
      await this.api.post<unknown>(`/automation/rules/${r.id}/${this.verb()}`, { rowVersion: r.rowVersion, reason: reason || null });
      const done = this.verb() === 'enable' ? this.s.enabled : this.verb() === 'disable' ? this.s.disabled : this.s.retired;
      this.toast.show(fmt(done, { code: r.code }));
      this.done.emit();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const fe = errorsOf(x);
      if (fe['reason']) this.error.set(fe['reason']);
      else this.failure.set(detailOf(x, this.s.failed));
    } finally {
      this.busy.set(false);
    }
  }
}
