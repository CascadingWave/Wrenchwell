import { Component, inject } from '@angular/core';
import { Api } from '../core/api';
import { shl } from '../core/strings/shell';

/**
 * MOB-25 (Run 3 R7b, contract F135): the shell's connection banner. With no connection (navigator.onLine and the offline and
 * online events, or a call that got no answer at all: Api.down) it says "You are offline"; where a form of the page keeps the
 * draft (a form opted in to restore, form[wwRestore], which carries the longer text in data-ww-kept) it says the changes are kept
 * here and sent when the connection returns. Announced politely. No service worker: offline sync is 1b. Kept tiny on purpose:
 * the shell is in the initial bundle (the longer text is in the lazily loaded restore directive's strings).
 */
@Component({
  selector: 'ww-net',
  host: { '(window:offline)': 'api.down.set(true)', '(window:online)': 'api.down.set(false)' },
  template: `@if (api.down()) {<p role="status" class="ww-banner ww-banner--hold">{{ text() }}</p>}`,
})
export class ConnectionBanner {
  readonly api = inject(Api);

  constructor() {
    this.api.down.set(!navigator.onLine);
  }

  text(): string {
    return document.querySelector('form[data-ww-kept]')?.getAttribute('data-ww-kept') ?? shl.net.off;
  }
}
