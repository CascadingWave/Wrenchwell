import { ChangeDetectionStrategy, Component, input } from '@angular/core';

/** An empty or no-results state with its next step (UX1; rule 9.3): title, one sentence, the actions projected. */
@Component({
  selector: 'ww-empty-state',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="ww-empty">
      <h2>{{ title() }}</h2>
      @if (body()) { <p>{{ body() }}</p> }
      <div class="ww-actions ww-empty-actions"><ng-content /></div>
    </div>
  `,
})
export class EmptyState {
  readonly title = input.required<string>();
  readonly body = input('');
}
