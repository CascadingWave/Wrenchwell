import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Icon } from '../icons';

let seq = 0;

/**
 * A page's main action in its one fixed place, top right of the page head (UX1; rule 9.4). When the role cannot use it,
 * it is shown disabled with the reason beside it (lock icon and a sentence), linked by aria-describedby.
 */
@Component({
  selector: 'ww-main-action',
  imports: [RouterLink, Icon],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'ww-mainaction' },
  template: `
    @if (disabledReason()) {
      <button type="button" class="ww-btn ww-btn--primary" disabled [attr.aria-describedby]="whyId">{{ label() }}</button>
      <span class="ww-mainaction-why" [id]="whyId"><ww-icon name="lock" cls="ww-ico--sm" />{{ disabledReason() }}</span>
    } @else if (link()) {
      <a class="ww-btn ww-btn--primary" [routerLink]="link()">{{ label() }}</a>
    } @else {
      <button type="button" class="ww-btn ww-btn--primary" (click)="act.emit()">{{ label() }}</button>
    }
  `,
})
export class MainAction {
  readonly label = input.required<string>();
  readonly link = input<string | null>(null);
  readonly disabledReason = input('');
  readonly act = output<void>();
  readonly whyId = `ww-why-${++seq}`;
}
