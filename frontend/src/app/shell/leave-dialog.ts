import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { MAT_DIALOG_DATA, MatDialogModule } from '@angular/material/dialog';
import { fmt } from '../core/i18n';
import { shl } from '../core/strings/shell';

import type { LeaveChoice } from './app-dialog';

export type { LeaveChoice };

/** "Leave this page?" (UI Standard v2 rule 9.10): the app's own dialog, never the browser confirm. */
@Component({
  selector: 'ww-leave-dialog',
  imports: [MatDialogModule],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <h2 mat-dialog-title>{{ title }}</h2>
    <mat-dialog-content><p id="ww-leave-body">{{ data.draft ? s.bodyDraft : body }}</p></mat-dialog-content>
    <mat-dialog-actions align="end">
      <button type="button" class="ww-btn ww-btn--primary" [mat-dialog-close]="'keep'" cdkFocusInitial>{{ s.keep }}</button>
      @if (data.draft) { <button type="button" class="ww-btn" [mat-dialog-close]="'draft'">{{ s.draft }}</button> }
      <button type="button" class="ww-btn ww-btn--danger" [mat-dialog-close]="'discard'">{{ s.discard }}</button>
    </mat-dialog-actions>
  `,
})
export class LeaveDialog {
  readonly s = shl.leave;
  readonly data = inject<{ recordName?: string; draft?: boolean }>(MAT_DIALOG_DATA);
  readonly title = this.data.recordName ? fmt(shl.leave.titleNamed, { record: this.data.recordName }) : shl.leave.title;
  readonly body = shl.leave.body;
}

