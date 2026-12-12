import { ChangeDetectionStrategy, Component, OnInit, computed, effect, inject, signal, untracked } from '@angular/core';
import { ActivatedRoute, RouterLink, RouterLinkActive } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { flt } from '../../core/strings/fleet';
import { flt4 } from '../../core/strings/fleet-r4';
import { operationId } from '../pack-records/pack-models';
import { StateBanner } from '../../shell/ui';
import { EmptyState } from '../../shell/table/empty-state';
import { StatusBadge } from '../../shell/table/status-badge';
import { statusText, statusTone } from '../assets/models';
import { PackNoticeComponent } from '../safety/pack-notice';
import { FleetVehicleRow, itemsOf, ownershipLabel } from './fleet-models';

/** The Fleet notice code (data of the Fleet pack; the route's data.noticeCode names the same code). */
export const FLEET_NOTICE = 'fleet_applicability';

/**
 * Run 13 R1 (FLT-08; spec R1 section 6): the links between the Fleet screens (the shell menu keeps its one Fleet item), each shown by the
 * verb its route needs. Ordinary links in a nav landmark, the current one marked aria-current.
 */
@Component({
  selector: 'ww-fleet-nav',
  imports: [RouterLink, RouterLinkActive],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.fn{display:flex;flex-wrap:wrap;gap:var(--ww-s2) var(--ww-s4);list-style:none;margin:0 0 var(--ww-s3);padding:0}
    .fn a[aria-current=page]{font-weight:600}`],
  template: `
    <nav [attr.aria-label]="s.label"><ul class="fn">
      @for (l of links; track l.route) {
        <li><a [routerLink]="l.route" routerLinkActive [routerLinkActiveOptions]="{ exact: true }" #a="routerLinkActive" [attr.aria-current]="a.isActive ? 'page' : null">{{ l.label }}</a></li>
      }
    </ul></nav>
  `,
})
export class FleetNav {
  readonly s = flt.nav;
  private readonly session = inject(Session);
  readonly links = [
    { route: '/fleet/vehicles', label: flt.nav.vehicles, verb: 'fleet.view' },
    { route: '/fleet/notice', label: flt.nav.notice, verb: 'assets.view' },
    // Run 13 R2 (spec R2 section 6): the DVIR screens, each shown by the verb its route needs
    { route: '/fleet/dvir/mine', label: flt.nav.mine, verb: 'checklists.execute' },
    { route: '/fleet/dvir', label: flt.nav.reports, verb: 'pack_records.view' },
    { route: '/fleet/settings', label: flt.nav.settings, verb: 'fleet.view' },
    // Run 13 R4 (FLT-51, FLT-52): the board and the files in retention (reports.view)
    { route: '/fleet/board', label: flt4.nav.board, verb: 'reports.view' },
    { route: '/fleet/files-in-retention', label: flt4.nav.files, verb: 'reports.view' },
  ].filter((l) => this.session.can(l.verb));
}

/** A content version of GET /packs/content as the notice page reads it (Run 13 R1: contentStatus, unverifiedReason). */
interface ContentVersionStatus { status: string; contentStatus?: string | null; unverifiedReason?: string | null; effectiveFrom?: string | null }
interface PackContentStatus { code: string; versions: ContentVersionStatus[] }

/** The content version in force (status active, else the latest by effective date) of a pack in a /packs/content answer. */
export function inForceVersion(list: PackContentStatus[], packCode: string): ContentVersionStatus | null {
  const p = list.find((x) => x.code === packCode);
  if (!p?.versions?.length) return null;
  return p.versions.find((v) => v.status === 'active') ?? [...p.versions].sort((a, b) => (b.effectiveFrom ?? '').localeCompare(a.effectiveFrom ?? ''))[0];
}

/**
 * Run 13 R1 (FLT-08 AC3, FLT-09 AC4; spec R1 section 6): scr-flt-notice (/fleet/notice, assets.view). The Fleet applicability notice in force
 * at the chosen site, through the shared ww-pack-notice (route data.noticeCode), and an "Unverified" chip with its reason while the content in
 * force is unverified (GET /packs/content, read when the person holds configuration.view; the notice answer carries no status, G-R1-2).
 */
@Component({
  selector: 'ww-fleet-notice',
  imports: [PackNoticeComponent, FleetNav],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}
      @if (unverified()) { <span class="ww-chip ww-chip--neutral" data-testid="content-unverified">{{ c.unverified }}</span> }</p></div></div>
    <ww-fleet-nav />
    @if (unverified(); as u) { <p class="ww-hint" data-testid="content-unverified-reason">{{ u }}</p> }
    <ww-pack-notice [noticeCode]="code" />
  `,
})
export class FleetNoticePage implements OnInit {
  readonly s = flt.notice;
  readonly c = flt.common;
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly route = inject(ActivatedRoute);
  readonly code: string = (this.route.snapshot.data['noticeCode'] as string | undefined) ?? FLEET_NOTICE;
  /** The unverified line, or null when the content in force is verified or its status is not readable here. */
  readonly unverified = signal<string | null>(null);

  ngOnInit(): void {
    if (!this.session.can('configuration.view')) return;
    void this.api.get<PackContentStatus[]>('/packs/content').then(
      (list) => {
        const v = inForceVersion(Array.isArray(list) ? list : [], 'fleet');
        if (v?.contentStatus !== 'unverified') return;
        this.unverified.set(v.unverifiedReason ? fmt(flt.notice.unverifiedLine, { reason: v.unverifiedReason }) : flt.notice.unverifiedPlain);
      },
      () => undefined,
    );
  }
}

/**
 * Run 13 R1 (FLT-12 to FLT-15; spec R1 section 6): scr-flt-vehicles (/fleet/vehicles, fleet.view). A thin list of the vehicles at the
 * person's fleet sites (or the chosen site): tag, company number, make, serial number, year, ownership, status, units coupled now and the last
 * odometer reading, each tag opening the asset record; a link to the applicability notice.
 */
@Component({
  selector: 'ww-fleet-vehicles',
  imports: [RouterLink, StateBanner, EmptyState, StatusBadge, FleetNav],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      <div class="ww-actions"><a class="ww-btn" routerLink="/fleet/notice">{{ s.noticeLink }}</a>
        @if (canAdd) { <a class="ww-btn ww-btn--primary" routerLink="/assets/new">{{ s.add }}</a> }</div></div>
    <ww-fleet-nav />
    <form role="search" class="ww-form" [attr.aria-label]="c.site" (submit)="$event.preventDefault()" novalidate>
      <div class="ww-field"><label for="fv-site">{{ c.site }}</label>
        <select class="ww-select" id="fv-site" name="siteId" (change)="siteId.set($any($event.target).value)">
          <option value="" [selected]="!siteId()">{{ c.allSites }}</option>
          @for (x of sites(); track x.id) { <option [value]="x.id" [selected]="siteId() === x.id">{{ x.name }}</option> }
        </select></div>
    </form>
    <ww-state [error]="error()" [what]="s.what" (retry)="load(siteId())" />
    @if (packetDone()) { <div class="ww-banner ww-banner--info" role="status">{{ p.requested }} <a routerLink="/reports/packets">{{ p.open }}</a></div> }
    @if (rows(); as list) {
      @if (!list.length) { <ww-empty-state [title]="s.empty" [body]="s.emptyBody" /> }
      @else {
        <p class="ww-hint" role="status">{{ countLine(list.length) }}</p>
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table" data-testid="fleet-vehicles"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.tag }}</th><th scope="col">{{ s.companyNumber }}</th><th scope="col">{{ s.make }}</th><th scope="col">{{ s.serial }}</th>
            <th scope="col">{{ s.year }}</th><th scope="col">{{ s.ownership }}</th><th scope="col">{{ s.status }}</th><th scope="col">{{ s.coupled }}</th><th scope="col">{{ s.odometer }}</th>
            @if (canPacket) { <th scope="col"><span class="ww-sr">{{ p.action }}</span></th> }</tr></thead>
          <tbody>@for (r of list; track r.id) {
            <tr [attr.data-vehicle]="r.tag"><td><a class="ww-rec" [routerLink]="['/assets', r.id]">{{ r.tag }}</a></td><td>{{ attr(r, 'fleet_company_number') }}</td>
              <td>{{ r.manufacturer ?? c.dash }}</td><td>{{ r.serialNumber ?? c.dash }}</td><td class="ww-num">{{ attr(r, 'fleet_year') }}</td>
              <td>{{ owner(r) }}</td><td><ww-status-badge [label]="statusLabel(r.status)" [tone]="tone(r.status)" /></td>
              <td class="ww-num">{{ r.coupledNow.length }}</td><td class="ww-num">{{ odometer(r) }}</td>
              @if (canPacket) { <td><button type="button" class="ww-btn" [attr.aria-label]="packetLabel(r.tag)" [disabled]="requesting() === r.id" (click)="requestPacket(r.id)">{{ requesting() === r.id ? p.requesting : p.action }}</button></td> }</tr>
          }</tbody></table></div>
      }
    } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class FleetVehiclesPage {
  readonly s = flt.vehicles;
  readonly c = flt.common;
  readonly session = inject(Session);
  private readonly api = inject(Api);
  readonly canAdd = this.session.can('assets.create');
  readonly sites = computed(() => this.session.me()?.sites ?? []);
  readonly siteId = signal(this.session.siteId() || '');
  readonly rows = signal<FleetVehicleRow[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  // Run 13 R4 (FLT-50; spec R4 section 6): the vehicle file packet (records.export at the vehicle's site and reports.export; the server decides)
  readonly p = flt4.packet;
  readonly canPacket = this.session.can('records.export') && this.session.can('reports.export');
  readonly requesting = signal<string | null>(null);
  readonly packetDone = signal(false);
  packetLabel = (tag: string) => fmt(flt4.packet.label, { tag });
  statusLabel = statusText;
  tone = statusTone;
  countLine = (n: number) => fmt(flt.vehicles.count, { n });
  attr = (r: FleetVehicleRow, code: string) => r.attributes?.[code] || flt.common.dash;
  owner = (r: FleetVehicleRow) => ownershipLabel(r.attributes?.['fleet_ownership']);
  odometer = (r: FleetVehicleRow) => {
    const v = r.latestReadings?.['odometer'];
    return v === null || v === undefined ? flt.common.dash : v.toLocaleString('en-US');
  };

  constructor() {
    effect(() => {
      const site = this.siteId();
      untracked(() => void this.load(site));
    });
  }

  async requestPacket(vehicleId: string): Promise<void> {
    this.requesting.set(vehicleId);
    this.packetDone.set(false);
    this.error.set(null);
    try {
      await this.api.post('/exports', { kind: 'record_packet', entityType: 'vehicle', entityId: vehicleId, formats: ['readable', 'electronic'], deliveredTo: null, cover: true,
        includeTamperCheck: true }, { 'X-Client-Operation-Id': operationId() });
      this.packetDone.set(true);
    } catch (x) {
      this.error.set(x as ApiError);
    } finally {
      this.requesting.set(null);
    }
  }

  async load(site: string): Promise<void> {
    this.error.set(null);
    this.rows.set(null);
    try {
      this.rows.set(itemsOf<FleetVehicleRow>(await this.api.get<unknown>('/fleet/vehicles', site ? { siteId: site } : undefined)));
    } catch (x) {
      this.error.set(x as ApiError);
    }
  }
}
