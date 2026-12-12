import { Injectable, Injector, inject } from '@angular/core';
import { firstValueFrom } from 'rxjs';

/** keep = Keep editing; discard = Leave and discard; draft = Save draft and leave (flows with server drafts, Standard 10.3). */
export type LeaveChoice = 'keep' | 'discard' | 'draft';

/**
 * The app's dialogs used by the shell: unsaved changes on leaving (route change, sign-out) and wizard Cancel (rule 9.10,
 * Standard 10.3). The dialog and Material's overlay load on first use, so the shell's initial bundle stays small.
 */
@Injectable({ providedIn: 'root' })
export class AppDialog {
  private readonly injector = inject(Injector);

  /** Keep editing (also Esc or a click outside) or Leave and discard; the title names the record when given. */
  async confirmLeave(recordName?: string, opts: { draft?: boolean } = {}): Promise<LeaveChoice> {
    const [{ MatDialog }, { LeaveDialog }] = await Promise.all([import('@angular/material/dialog'), import('./leave-dialog')]);
    const ref = this.injector.get(MatDialog).open(LeaveDialog, { data: { recordName, draft: !!opts.draft }, role: 'alertdialog', ariaDescribedBy: 'ww-leave-body', autoFocus: 'first-tabbable', restoreFocus: true });
    const r = await firstValueFrom(ref.afterClosed());
    return r === 'discard' || (r === 'draft' && opts.draft) ? r : 'keep';
  }
}
