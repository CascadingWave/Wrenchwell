import { Injectable, inject } from '@angular/core';
import { DirtyTracker } from './dirty';
import { Toast } from './toast';

/**
 * Feedback after a save (UX1; UI Standard v2 rule 9.10): every form's successful save calls saved("Asset CWP-01 saved.").
 * The toast is announced; the page is no longer dirty. Undo is passed only for an action that can be reversed exactly.
 */
@Injectable({ providedIn: 'root' })
export class Saved {
  private readonly toast = inject(Toast);
  private readonly dirty = inject(DirtyTracker);

  saved(message: string, undo?: () => void | Promise<void>): void {
    this.dirty.saved(); // review M2: only the saved form, the page stays dirty while another form is
    if (undo) this.toast.show(message, undo);
    else this.toast.show(message);
  }
}
