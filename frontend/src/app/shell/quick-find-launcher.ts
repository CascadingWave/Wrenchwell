import { Injectable, Injector, inject } from '@angular/core';
import { shl } from '../core/strings/shell';

/**
 * Opens quick find from the top-bar box or Ctrl K / Cmd K (rule 9.2), one dialog at a time. The dialog and Material's
 * overlay are loaded on first use, so the shell's initial bundle stays within its budget.
 */
@Injectable({ providedIn: 'root' })
export class QuickFindLauncher {
  private readonly injector = inject(Injector);
  private opening = false;
  private openRef: { close(): void } | null = null;

  async open(): Promise<void> {
    if (this.opening || this.openRef) return;
    this.opening = true;
    try {
      const [{ MatDialog }, { QuickFind }] = await Promise.all([import('@angular/material/dialog'), import('./quick-find')]);
      const ref = this.injector.get(MatDialog).open(QuickFind, {
        width: 'min(640px, 96vw)', position: { top: '10vh' }, autoFocus: 'first-tabbable', restoreFocus: true, ariaLabel: shl.find.title, panelClass: 'ww-qf-panel',
      });
      this.openRef = ref;
      ref.afterClosed().subscribe(() => (this.openRef = null));
    } finally {
      this.opening = false;
    }
  }
}
