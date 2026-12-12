import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { Icon, IconName } from '../../shell/icons';

/** The server's RAG word with an icon (rule 9.3: never colour alone). The word is the server's ragText; the client never judges a value. */
@Component({
  selector: 'ww-rpt-rag',
  imports: [Icon],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<span [class]="'ww-status ww-status--' + look().tone"><ww-icon [name]="look().icon" />{{ text() }}</span>`,
})
export class RagStatus {
  readonly rag = input<string | null>(null);
  readonly text = input('');
  readonly look = computed<{ tone: string; icon: IconName }>(() => {
    const r = this.rag();
    return r === 'on' ? { tone: 'success', icon: 'check' } : r === 'near' ? { tone: 'warning', icon: 'alert' } : r === 'off' ? { tone: 'danger', icon: 'x' } : { tone: 'neutral', icon: 'dot' };
  });
}
