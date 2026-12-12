import { ChangeDetectionStrategy, Component, Injectable, inject, signal } from '@angular/core';
import { shl } from '../core/strings/shell';
import { Icon } from './icons';

export interface ToastMessage {
  id: number;
  text: string;
  undo?: () => void | Promise<void>;
}

/**
 * Feedback after a save (UX1; UI Standard v2 rule 9.10): one toast at a time, announced politely (role="status"),
 * about 4 seconds, 9 seconds when it offers Undo. Undo is only ever passed for a reversible action; an irreversible one
 * is confirmed before it happens instead.
 */
@Injectable({ providedIn: 'root' })
export class Toast {
  static readonly Plain = 4000;
  static readonly WithUndo = 9000;
  readonly current = signal<ToastMessage | null>(null);
  private seq = 0;
  private timer: ReturnType<typeof setTimeout> | null = null;

  show(text: string, undo?: () => void | Promise<void>): void {
    const msg: ToastMessage = { id: ++this.seq, text, undo };
    this.current.set(msg);
    if (this.timer) clearTimeout(this.timer);
    this.timer = setTimeout(() => this.dismiss(msg.id), undo ? Toast.WithUndo : Toast.Plain);
  }

  dismiss(id?: number): void {
    const c = this.current();
    if (!c || (id !== undefined && c.id !== id)) return;
    if (this.timer) clearTimeout(this.timer);
    this.timer = null;
    this.current.set(null);
  }

  async undo(): Promise<void> {
    const c = this.current();
    if (!c?.undo) return;
    const action = c.undo;
    this.dismiss(c.id);
    await action();
  }
}

/** The one toast region of the shell (bottom of the page). */
@Component({
  selector: 'ww-toast-host',
  imports: [Icon],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="ww-toastregion" role="status" aria-live="polite">
      @if (toast.current(); as t) {
        <div class="ww-toast">
          <span>{{ t.text }}</span>
          @if (t.undo) {
            <button type="button" class="ww-toast-undo" (click)="toast.undo()"><ww-icon name="undo" />{{ s.undo }}</button>
          }
          <button type="button" class="ww-toast-x" [attr.aria-label]="s.dismiss" (click)="toast.dismiss(t.id)"><ww-icon name="close" /></button>
        </div>
      }
    </div>
  `,
})
export class ToastHost {
  readonly s = shl.toast;
  readonly toast = inject(Toast);
}
