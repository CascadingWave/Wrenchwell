import { ChangeDetectionStrategy, Component, input } from '@angular/core';

/**
 * The skip link of every shell (UX1 accessibility walk A1): it moves focus to the page's main content on the current
 * page. A plain href="#main" would route to /#main because of the base href, so the click is handled here and never
 * navigates. It stays a link (href kept) so it is announced and activated like one.
 */
@Component({
  selector: 'ww-skip-link',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<a class="ww-skip" href="#main" (click)="skip($event)">{{ label() }}</a>`,
})
export class SkipLink {
  readonly label = input.required<string>();

  skip(e: Event): void {
    e.preventDefault();
    const main = document.getElementById('main');
    if (!main) return;
    if (!main.hasAttribute('tabindex')) main.setAttribute('tabindex', '-1');
    main.focus();
  }
}

/**
 * After a route change inside the app (A2): focus the new page's h1 (made focusable with tabindex -1), so the next Tab
 * starts in the page; falls back to main when the page has no h1 yet. Not used on the first load, where focus stays at
 * the top of the document and the first Tab reaches the skip link.
 */
export function focusPageHeading(attempt = 0, start: Element | null = typeof document === 'undefined' ? null : document.activeElement): void {
  if (typeof document === 'undefined') return;
  // the person (or the page) moved focus since the route change, for example to a menu group button: leave it there
  const now = document.activeElement;
  if (now !== start && now !== document.body && now !== null) return;
  const h1 = document.querySelector<HTMLElement>('main h1');
  if (!h1 && attempt < 10) {
    setTimeout(() => focusPageHeading(attempt + 1, start), 100);
    return;
  }
  const target = h1 ?? document.getElementById('main');
  if (!target) return;
  // a page that already moved focus inside itself (for example a wizard step heading, or its own h1) keeps it
  const active = document.activeElement as HTMLElement | null;
  const main = document.getElementById('main');
  if (active && main && active !== main && main.contains(active)) return;
  if (!target.hasAttribute('tabindex')) target.setAttribute('tabindex', '-1');
  target.focus({ preventScroll: true });
}
