import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { RouterLink, RouterLinkActive } from '@angular/router';
import { Session } from '../../core/session';
import { prm } from '../../core/strings/prm';

/**
 * Run 12 R2d (F536): the links between the permit screens (the shell menu keeps its one Permits item), each shown by the verb its route
 * needs. Ordinary links in a nav landmark, the current one marked aria-current.
 */
@Component({
  selector: 'ww-permit-nav',
  imports: [RouterLink, RouterLinkActive],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.pn{display:flex;flex-wrap:wrap;gap:var(--ww-s2) var(--ww-s4);list-style:none;margin:0 0 var(--ww-s3);padding:0}.pn a[aria-current=page]{font-weight:600}`],
  template: `
    <nav [attr.aria-label]="s.label"><ul class="pn">
      @for (l of links; track l.route) {
        <li><a [routerLink]="l.route" routerLinkActive #a="routerLinkActive" [routerLinkActiveOptions]="{ exact: true }" [attr.aria-current]="a.isActive ? 'page' : null">{{ l.label }}</a></li>
      }
    </ul></nav>
  `,
})
export class PermitNav {
  readonly s = prm.nav;
  private readonly session = inject(Session);
  readonly links = [
    { route: '/permits', label: prm.nav.board, verb: 'work_orders.view' },
    { route: '/permits/new', label: prm.nav.create, verb: 'work_orders.view' },
    { route: '/permits/review', label: prm.nav.review, verb: 'reports.view' },
  ].filter((l) => this.session.can(l.verb));
}
