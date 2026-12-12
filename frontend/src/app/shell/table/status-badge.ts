import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { Icon, IconName } from '../icons';

export type Tone = 'success' | 'warning' | 'danger' | 'info' | 'neutral';

const ICONS: Record<Tone, IconName> = { success: 'check', warning: 'alert', danger: 'x', info: 'info', neutral: 'dash' };

/** A status badge (UX1; UI Standard v2 rule 9.3): icon plus word on the chip pair of its tone, never colour alone. */
@Component({
  selector: 'ww-status-badge',
  imports: [Icon],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<span [class]="'ww-status ww-status--' + tone()"><ww-icon [name]="icon()" cls="ww-ico--sm" />{{ label() }}</span>`,
})
export class StatusBadge {
  readonly label = input.required<string>();
  readonly tone = input<Tone>('neutral');
  readonly icon = computed(() => ICONS[this.tone()] ?? 'dash');
}
