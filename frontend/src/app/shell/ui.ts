import { Component, ChangeDetectionStrategy, OnDestroy, OnInit, inject, input, output, signal } from '@angular/core';
import { MAT_DIALOG_DATA, MatDialogModule, MatDialogRef } from '@angular/material/dialog';
import { ApiError } from '../core/api';
import { en, fmt } from '../core/i18n';

/**
 * Inline state for a failed action or load (Standards Guide C6, ui-spec section 5): error, unavailable, denied,
 * conflict and not-found, each specific, never a generic banner.
 */
/**
 * C-14 (scr-plt-limit-notice): the shared "too many requests" notice. Says how long to wait with a live countdown
 * (announced politely, role status) and holds its retry button until the wait is over; it never re-sends by itself.
 */
@Component({
  selector: 'ww-rate-limit-notice',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="ww-banner ww-banner--stale" role="status" aria-live="polite">
      <span class="ww-banner-ico" aria-hidden="true">&#9203;</span>
      <div><h2>{{ s.common.rateLimitedTitle }}</h2>
        <p>{{ left() > 0 ? text() : s.common.rateLimitedReady }}</p>
        @if (retryable()) { <div class="ww-actions"><button type="button" class="ww-btn" [disabled]="left() > 0" (click)="retry.emit()">{{ s.common.retry }}</button></div> }</div>
    </div>
  `,
})
export class RateLimitNotice implements OnInit, OnDestroy {
  readonly s = en;
  readonly seconds = input(60);
  readonly retryable = input(true);
  readonly retry = output<void>();
  readonly left = signal(0);
  private timer: ReturnType<typeof setInterval> | null = null;

  ngOnInit(): void {
    this.left.set(Math.max(0, this.seconds()));
    this.timer = setInterval(() => {
      const next = this.left() - 1;
      this.left.set(Math.max(0, next));
      if (next <= 0) this.stop();
    }, 1000);
  }

  ngOnDestroy(): void {
    this.stop();
  }

  text(): string {
    return fmt(en.common.rateLimited, { seconds: this.seconds() });
  }

  private stop(): void {
    if (this.timer !== null) clearInterval(this.timer);
    this.timer = null;
  }
}

@Component({
  selector: 'ww-state',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RateLimitNotice],
  template: `
    @if (error(); as e) {
      @switch (e.kind) {
        @case ('unavailable') {
          <div class="ww-banner ww-banner--unavailable" role="alert">
            <span class="ww-banner-ico" aria-hidden="true">&#9888;</span>
            <div><h2>{{ unavailableTitle() || s.common.unavailableTitle.replace('{what}', whatData()) }}</h2><p>{{ unavailableBody() || s.common.unavailableBody }}</p>
              @if (retryable()) { <div class="ww-actions"><button type="button" class="ww-btn" (click)="retry.emit()">{{ s.common.retry }}</button></div> }</div>
          </div>
        }
        @case ('denied') {
          <div class="ww-banner ww-banner--error" role="alert">
            <span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
            <div><h2>{{ s.common.deniedTitle }}</h2><p>{{ e.problem?.detail }}</p></div>
          </div>
        }
        @case ('rate-limited') {
          <ww-rate-limit-notice [seconds]="e.retryAfterSeconds" [retryable]="retryable()" (retry)="retry.emit()" />
        }
        @case ('not-found') {
          <div class="ww-empty"><h2>{{ s.common.notFound }}</h2></div>
        }
        @case ('conflict') {
          <div class="ww-banner ww-banner--error" role="alert">
            <span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
            <div><h2>{{ e.status === 412 ? s.common.conflictTitle : e.problem?.title }}</h2><p>{{ e.status === 412 ? s.common.conflictBody : e.problem?.detail }}</p>
              @if (retryable()) { <div class="ww-actions"><button type="button" class="ww-btn" (click)="retry.emit()">{{ s.common.reload }}</button></div> }</div>
          </div>
        }
        @default {
          <div class="ww-banner ww-banner--error" role="alert">
            <span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
            <div><h2>{{ e.kind === 'validation' ? fixText(e) : s.common.errorTitle.replace('{what}', what()) }}</h2>
              <p>{{ e.kind === 'validation' ? '' : e.problem?.detail ?? '' }} {{ s.common.nothingChanged }}
                @if (e.problem?.traceId) { {{ reference(e) }} }</p>
              @if (retryable() && e.kind !== 'validation') { <div class="ww-actions"><button type="button" class="ww-btn" (click)="retry.emit()">{{ s.common.retry }}</button></div> }</div>
          </div>
        }
      }
    }
  `,
})
export class StateBanner {
  readonly s = en;
  readonly error = input<ApiError | null>(null);
  readonly what = input('page');
  readonly whatData = input('This');
  readonly retryable = input(true);
  /** Screen-specific unavailable wording from the mockup (optional; the generic text is used otherwise). */
  readonly unavailableTitle = input('');
  readonly unavailableBody = input('');
  readonly retry = output<void>();

  fixText(e: ApiError): string {
    return fmt(en.common.fixProblems, { count: Object.keys(e.problem?.errors ?? {}).length || 1 });
  }

  reference(e: ApiError): string {
    return fmt(en.common.reference, { ref: (e.problem?.traceId ?? '').slice(-8).toUpperCase() });
  }
}

export interface ConfirmData {
  title: string;
  body: string;
  /** Tier 3 (C3): the affected records by name, shown as a list. */
  records?: string[];
  confirmLabel: string;
  danger?: boolean;
  /** When set, a reason is required and returned. */
  reasonLabel?: string;
}

/** The one reusable confirm-action dialog (Standards Guide C3). Returns the reason, true, or undefined on cancel. */
@Component({
  selector: 'ww-confirm',
  imports: [MatDialogModule],
  template: `
    <h2 mat-dialog-title>{{ data.title }}</h2>
    <mat-dialog-content>
      <p>{{ data.body }}</p>
      @if (data.records?.length) {
        <ul>@for (r of data.records; track r) { <li>{{ r }}</li> }</ul>
      }
      @if (data.reasonLabel) {
        <div class="ww-field" [class.is-invalid]="tried() && !reason().trim()">
          <label for="ww-confirm-reason">{{ data.reasonLabel }} <span class="ww-req">(required)</span></label>
          <textarea id="ww-confirm-reason" class="ww-textarea" [value]="reason()" (input)="reason.set($any($event.target).value)" maxlength="500"></textarea>
          @if (tried() && !reason().trim()) { <span class="ww-error">Give a reason.</span> }
        </div>
      }
    </mat-dialog-content>
    <mat-dialog-actions align="end">
      <button type="button" class="ww-btn" mat-dialog-close>Cancel</button>
      <button type="button" class="ww-btn" [class.ww-btn--danger]="data.danger" [class.ww-btn--primary]="!data.danger" (click)="ok()">{{ data.confirmLabel }}</button>
    </mat-dialog-actions>
  `,
})
export class ConfirmDialog {
  readonly data = inject<ConfirmData>(MAT_DIALOG_DATA);
  private readonly ref = inject(MatDialogRef<ConfirmDialog>);
  readonly reason = signal('');
  readonly tried = signal(false);

  ok(): void {
    this.tried.set(true);
    if (this.data.reasonLabel && !this.reason().trim()) return;
    this.ref.close(this.data.reasonLabel ? this.reason().trim() : true);
  }
}

/** Status chip: icon plus label plus colour, never colour alone. */
@Component({
  selector: 'ww-status',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<span class="ww-chip" [class]="'ww-chip ww-chip--' + tone()">{{ label() }}</span>`,
})
export class StatusChip {
  readonly status = input.required<string>();
  readonly tone = () => ({ active: 'success', invited: 'info', deactivated: 'neutral', retired: 'neutral', suspended: 'warning' })[this.status()] ?? 'neutral';
  readonly label = () => this.status().charAt(0).toUpperCase() + this.status().slice(1);
}
