import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { MAT_DIALOG_DATA, MatDialog, MatDialogModule, MatDialogRef } from '@angular/material/dialog';
import { firstValueFrom } from 'rxjs';

/** One part check warning of a refused movement (422 warning_reason_required, T7). */
export interface PartCheckWarning { checkId: string; message: string; partId?: string; targetKind?: string; targetId?: string }

/** The warnings of a 422 warning_reason_required refusal; null for any other failure. */
export function partCheckWarnings(x: unknown): PartCheckWarning[] | null {
  const e = x as { status?: number; body?: unknown; problem?: { code?: string } | null };
  if (e?.status !== 422) return null;
  const b = (e.body && typeof e.body === 'object' ? e.body : {}) as Record<string, unknown>;
  const code = (b['code'] as string | undefined) ?? e.problem?.code;
  if (code !== 'warning_reason_required') return null;
  return Array.isArray(b['warnings']) ? (b['warnings'] as PartCheckWarning[]) : [];
}

/**
 * Run 9 R6 (PEN-46, AM-18): the dialog of a part check warning: the warning sentences as the server gave them and a reason of 3+ characters.
 * Closes with the reason, or with nothing on Cancel (the movement is then not posted).
 */
@Component({
  selector: 'ww-part-check-warning',
  imports: [MatDialogModule],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <h2 mat-dialog-title>Part check warning</h2>
    <mat-dialog-content>
      <form class="ww-form" data-ww-form="part-check-warning" id="pcw-form" (submit)="$event.preventDefault(); go()" novalidate>
        <ul>@for (w of data; track $index) { <li>{{ w.message }}</li> }</ul>
        <p class="ww-hint">The movement can go ahead with a reason; the warning and the reason are kept with it.</p>
        <div class="ww-field" [class.is-invalid]="!!error()"><label for="pcw-reason">Reason <span class="ww-req">Required</span></label>
          <textarea class="ww-textarea" id="pcw-reason" name="pcw-reason" maxlength="500" [value]="reason()" (input)="reason.set($any($event.target).value)"
            [attr.aria-invalid]="!!error()" aria-describedby="pcw-reason-e"></textarea>
          @if (error()) { <span class="ww-error" id="pcw-reason-e">{{ error() }}</span> }</div>
      </form>
    </mat-dialog-content>
    <mat-dialog-actions align="end">
      <button type="button" class="ww-btn" mat-dialog-close>Cancel</button>
      <button type="submit" form="pcw-form" class="ww-btn ww-btn--primary">Continue with reason</button>
    </mat-dialog-actions>
  `,
})
export class PartCheckWarningDialog {
  readonly data = inject<PartCheckWarning[]>(MAT_DIALOG_DATA);
  private readonly ref = inject(MatDialogRef<PartCheckWarningDialog, string>);
  readonly reason = signal('');
  readonly error = signal<string | null>(null);

  go(): void {
    const r = this.reason().trim();
    if (r.length < 3) {
      this.error.set('Give a reason of at least 3 characters.');
      return;
    }
    this.ref.close(r);
  }
}

/**
 * Sends a movement once without a warning reason; when the server answers warning_reason_required, asks the reason in the dialog and sends
 * again with it (a new body, so a new client operation id at the call site). Cancel rethrows the refusal, so the screen shows it as before.
 */
export async function withWarningReason<T>(dialog: MatDialog, send: (warningReason: string | null) => Promise<T>): Promise<T> {
  try {
    return await send(null);
  } catch (x) {
    const warnings = partCheckWarnings(x);
    if (!warnings) throw x;
    const reason = await firstValueFrom(dialog.open(PartCheckWarningDialog, { data: warnings, width: '520px', autoFocus: 'first-tabbable', restoreFocus: true }).afterClosed());
    if (!reason) throw x;
    return await send(reason as string);
  }
}
