import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { RouterLink, RouterLinkActive } from '@angular/router';
import { Session } from '../../core/session';
import { saf } from '../../core/strings/safety';

/**
 * Run 12 R1e (F536, F632): the links between the Safety screens (the shell menu keeps its one Safety item, F536), each shown by the verb its
 * route needs. Ordinary links in a nav landmark, the current one marked aria-current.
 */
@Component({
  selector: 'ww-safety-nav',
  imports: [RouterLink, RouterLinkActive],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.sn{display:flex;flex-wrap:wrap;gap:var(--ww-s2) var(--ww-s4);list-style:none;margin:0 0 var(--ww-s3);padding:0}
    .sn a[aria-current=page]{font-weight:600}`],
  template: `
    <nav [attr.aria-label]="s.label"><ul class="sn">
      @for (l of links; track l.route) {
        <li><a [routerLink]="l.route" routerLinkActive #a="routerLinkActive" [attr.aria-current]="a.isActive ? 'page' : null">{{ l.label }}</a></li>
      }
    </ul></nav>
  `,
})
export class SafetyNav {
  readonly s = saf.nav;
  private readonly session = inject(Session);
  readonly links = [
    { route: '/safety/procedures', label: saf.nav.procedures, verb: 'documents.view' },
    { route: '/safety/no-procedure', label: saf.nav.noProcedure, verb: 'assets.view' },
    { route: '/safety/retraining', label: saf.nav.retraining, verb: 'qualifications.view' },
    { route: '/safety/authorization-warnings', label: saf.nav.warnings, verb: 'qualifications.view' },
    { route: '/safety/lockout', label: saf.nav.lockout, verb: 'pack_records.view' },
    { route: '/safety/inspections', label: saf.nav.inspections, verb: 'reports.view' }, // Run 12 R3 (F727, F744): sub-nav only
    // Run 12 R6 (F514, F727, F1009): the incident log and the safety and compliance page (redirects of the lazy safety tree), sub-nav only
    { route: '/safety/incidents', label: saf.nav.incidents, verb: 'pack_records.view' },
    { route: '/safety/dashboard', label: saf.nav.compliancePage, verb: 'reports.view' },
  ].filter((l) => this.session.can(l.verb));
}
