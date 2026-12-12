import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { ActivatedRoute, RouterLink, RouterLinkActive } from '@angular/router';
import { Session } from '../../core/session';
import { HEALTHCARE_NOTICE, hcf } from '../../core/strings/healthcare';
import { PackNoticeComponent } from '../safety/pack-notice';

/**
 * Run 13b R1 (HCF-06; F1520): the links between the Healthcare screens (the shell menu keeps its one Healthcare item), each shown by the verb
 * its route needs. The reports open in the existing compliance report viewer and the records in the existing pack record pages (no new
 * list or detail screen: intake 3b reuses the list and detail patterns).
 */
@Component({
  selector: 'ww-hcf-nav',
  imports: [RouterLink, RouterLinkActive],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.hn{display:flex;flex-wrap:wrap;gap:var(--ww-s2) var(--ww-s4);list-style:none;margin:0 0 var(--ww-s3);padding:0}
    .hn a[aria-current=page]{font-weight:600}`],
  template: `
    <nav [attr.aria-label]="s.label"><ul class="hn">
      @for (l of links; track l.route) {
        <li><a [routerLink]="l.route" routerLinkActive [routerLinkActiveOptions]="{ exact: true }" #a="routerLinkActive" [attr.aria-current]="a.isActive ? 'page' : null">{{ l.label }}</a></li>
      }
    </ul></nav>
  `,
})
export class HealthcareNav {
  readonly s = hcf.nav;
  private readonly session = inject(Session);
  readonly links = [
    { route: '/healthcare/notice', label: hcf.nav.notice, verb: 'pack_records.view' },
    { route: '/healthcare/impairments', label: hcf.imp.navBoard, verb: 'healthcare.view' }, // Run 13b R2
    { route: '/healthcare/impairments/history', label: hcf.imp.navHistory, verb: 'healthcare.view' },
    { route: '/healthcare/doors', label: hcf.doors.nav, verb: 'assets.edit' }, // Run 13b R3 (HCF-33)
    { route: '/reports/compliance/hcf_code_editions', label: hcf.nav.editions, verb: 'reports.view' },
    { route: '/reports/compliance/hcf_waivers', label: hcf.nav.waivers, verb: 'reports.view' },
    { route: '/reports/compliance/hcf_emergency_supply', label: hcf.nav.supply, verb: 'reports.view' },
    { route: '/reports/compliance/hcf_life_safety_unflagged', label: hcf.nav.unflagged, verb: 'reports.view' },
    { route: '/records/pack/hcf_outside_party_test', label: hcf.nav.outside, verb: 'pack_records.view' },
    { route: '/records/pack', label: hcf.nav.records, verb: 'pack_records.view' },
  ].filter((l) => this.session.can(l.verb));
}

/**
 * Run 13b R1 (HCF-06-AC3, AC4): /healthcare/notice (pack_records.view). The applicability notice in force at the chosen site through the
 * shared ww-pack-notice (statements, "Not read", "This switch turns on"); a newer notice version shows with its prompt and never blocks.
 */
@Component({
  selector: 'ww-hcf-notice',
  imports: [PackNoticeComponent, HealthcareNav],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    <ww-hcf-nav />
    <p class="ww-hint" data-testid="hcf-no-frequency">{{ s.frequencies }}</p>
    <ww-pack-notice [noticeCode]="code" />
  `,
})
export class HealthcareNoticePage {
  readonly s = hcf.notice;
  readonly c = hcf.common;
  private readonly route = inject(ActivatedRoute);
  readonly code: string = (this.route.snapshot.data['noticeCode'] as string | undefined) ?? HEALTHCARE_NOTICE;
}
