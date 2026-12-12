import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { StateBanner } from '../../shell/ui';
import { StatusBadge } from '../../shell/table/status-badge';
import { whenIn } from '../records/common';
import { listOf } from '../identity/r4-models';
import { HOLD_TEXT, holdAge, holdStateText, holdTone } from './asset-holds';
import { statusText, statusTone } from './models';

export interface HoldListRow {
  id: string;
  state: string;
  targetKind: string;
  targetId: string;
  targetLabel?: string | null;
  siteId?: string;
  reasonLabel: string;
  reasonNote?: string | null;
  startedAt?: string | null;
  restoredAt?: string | null;
  clearedAt?: string | null;
  countsAsDowntime?: boolean;
  ageMinutes?: number | null;
}

export interface IdleAssetRow {
  assetId: string;
  shortCode?: string;
  tag: string;
  name: string;
  status: string;
  siteId?: string;
  idleSince: string | null;
  idleDays: number | null;
  mothballReviewOn?: string | null;
}

const T = {
  holds: 'Holds', holdsIntro: 'Open and recent holds on assets and locations. A hold does not change the asset status.', assets: 'Assets',
  state: 'State', allStates: 'All states', site: 'Site', allSites: 'All sites', filter: 'Filter holds', caption: 'Holds',
  target: 'Held', reason: 'Reason', stateCol: 'State', started: 'Started', age: 'Age', none: 'No holds match.', noneBody: 'Change the filter to see other holds.',
  loading: 'Loading holds...', what: 'holds', dash: '-', location: 'Location',
  idle: 'Idle assets', idleIntro: 'Assets on standby or mothballed, with the date they went idle and the days since.', idleCaption: 'Idle assets',
  asset: 'Asset', status: 'Status', since: 'Idle since', days: 'Days idle', review: 'Mothball review due', allStatuses: 'Standby and mothballed',
  idleNone: 'No idle assets.', idleNoneBody: 'Assets on standby or mothballed are listed here.', idleLoading: 'Loading idle assets...', idleWhat: 'idle assets',
  daysValue: '{n} days', oneDay: '1 day',
};

/**
 * Run 9 R5 (PEN-37-AC4; D17): scr-ast-holds (/holds, assets.view). The holds of the person's sites with a State filter (GET /holds?state=)
 * and a Site filter; each row names the held asset or location, the reason, the state and the age the server computed.
 */
@Component({
  selector: 'ww-holds-list',
  imports: [RouterLink, StateBanner, StatusBadge],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/assets">{{ t.assets }}</a></li><li aria-current="page">{{ t.holds }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ t.holds }}</h1><p class="ww-sub">{{ t.holdsIntro }}</p></div>
      <a class="ww-rec" routerLink="/assets/idle">{{ t.idle }}</a></div>
    <form class="ww-filters" role="search" [attr.aria-label]="t.filter" (submit)="$event.preventDefault()">
      <div class="ww-field"><label for="hl-state">{{ t.state }}</label>
        <select class="ww-select" id="hl-state" name="hl-state" [value]="state()" (change)="state.set($any($event.target).value); load()">
          <option value="">{{ t.allStates }}</option>
          @for (s of states; track s) { <option [value]="s">{{ stateText(s) }}</option> }
        </select></div>
      @if (sites.length > 1) {
        <div class="ww-field"><label for="hl-site">{{ t.site }}</label>
          <select class="ww-select" id="hl-site" name="hl-site" [value]="siteId()" (change)="siteId.set($any($event.target).value); load()">
            <option value="">{{ t.allSites }}</option>
            @for (s of sites; track s.id) { <option [value]="s.id">{{ s.name }}</option> }
          </select></div>
      }
    </form>
    <ww-state [error]="error()" [what]="t.what" (retry)="load()" />
    @if (rows(); as list) {
      @if (!list.length) { <div class="ww-empty"><h2>{{ t.none }}</h2><p>{{ t.noneBody }}</p></div> }
      @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ t.caption }}</caption>
          <thead><tr><th scope="col">{{ t.target }}</th><th scope="col">{{ t.reason }}</th><th scope="col">{{ t.stateCol }}</th><th scope="col">{{ t.started }}</th><th scope="col">{{ t.age }}</th></tr></thead>
          <tbody>@for (h of list; track h.id) {
            <tr><td>@if (h.targetKind === 'asset') { <a class="ww-rec" [routerLink]="['/assets', h.targetId]">{{ label(h) }}</a> } @else { <a class="ww-rec" [routerLink]="['/locations', h.targetId]">{{ label(h) }}</a> }</td>
              <td>{{ h.reasonLabel }}@if (h.reasonNote) { <span class="ww-hint"> {{ h.reasonNote }}</span> }</td>
              <td><ww-status-badge [label]="stateText(h.state)" [tone]="tone(h.state)" /></td>
              <td>{{ when(h.startedAt) }}</td><td class="ww-num">{{ age(h.ageMinutes) || t.dash }}</td></tr>
          }</tbody></table></div>
      }
    } @else if (!error()) { <div class="ww-loading" role="status">{{ t.loading }}</div> }
  `,
})
export class HoldsListPage implements OnInit {
  readonly t = T;
  readonly states = Object.keys(HOLD_TEXT.states);
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  readonly sites = this.session.me()?.sites ?? [];
  private readonly zone = this.session.me()?.organization?.defaultTimeZone ?? 'UTC';
  readonly state = signal('');
  readonly siteId = signal('');
  readonly rows = signal<HoldListRow[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  private seq = 0;

  stateText = holdStateText;
  tone = holdTone;
  age = holdAge;
  when = (v: string | null | undefined) => (v ? whenIn(v, this.zone) : T.dash);
  label = (h: HoldListRow) => h.targetLabel || (h.targetKind === 'asset' ? T.asset : T.location);

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    const n = ++this.seq;
    this.error.set(null);
    try {
      const body = await this.api.get<unknown>('/holds', { state: this.state(), siteId: this.siteId() });
      if (n === this.seq) this.rows.set(listOf<HoldListRow>(body));
    } catch (x) {
      if (n === this.seq) this.error.set(x as ApiError);
    }
  }
}

/**
 * Run 9 R5 (PEN-38-AC3): scr-ast-idle (/assets/idle, assets.view). The standby and mothballed assets of the person's sites (GET /assets/idle)
 * with the date each went idle, the whole days since and a mothballed asset's review date.
 */
@Component({
  selector: 'ww-idle-assets',
  imports: [RouterLink, StateBanner, StatusBadge],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/assets">{{ t.assets }}</a></li><li aria-current="page">{{ t.idle }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ t.idle }}</h1><p class="ww-sub">{{ t.idleIntro }}</p></div></div>
    <form class="ww-filters" role="search" [attr.aria-label]="t.idle" (submit)="$event.preventDefault()">
      <div class="ww-field"><label for="ia-status">{{ t.status }}</label>
        <select class="ww-select" id="ia-status" name="ia-status" [value]="status()" (change)="status.set($any($event.target).value); load()">
          <option value="">{{ t.allStatuses }}</option><option value="standby">{{ statusLabel('standby') }}</option><option value="mothballed">{{ statusLabel('mothballed') }}</option>
        </select></div>
      @if (sites.length > 1) {
        <div class="ww-field"><label for="ia-site">{{ t.site }}</label>
          <select class="ww-select" id="ia-site" name="ia-site" [value]="siteId()" (change)="siteId.set($any($event.target).value); load()">
            <option value="">{{ t.allSites }}</option>
            @for (s of sites; track s.id) { <option [value]="s.id">{{ s.name }}</option> }
          </select></div>
      }
    </form>
    <ww-state [error]="error()" [what]="t.idleWhat" (retry)="load()" />
    @if (rows(); as list) {
      @if (!list.length) { <div class="ww-empty"><h2>{{ t.idleNone }}</h2><p>{{ t.idleNoneBody }}</p></div> }
      @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ t.idleCaption }}</caption>
          <thead><tr><th scope="col">{{ t.asset }}</th><th scope="col">{{ t.status }}</th><th scope="col">{{ t.since }}</th><th scope="col">{{ t.days }}</th><th scope="col">{{ t.review }}</th></tr></thead>
          <tbody>@for (r of list; track r.assetId) {
            <tr><td><a class="ww-rec" [routerLink]="['/assets', r.assetId]">{{ r.tag }} {{ r.name }}</a></td>
              <td><ww-status-badge [label]="statusLabel(r.status)" [tone]="statusTone(r.status)" /></td>
              <td>{{ r.idleSince ?? t.dash }}</td><td class="ww-num">{{ days(r.idleDays) }}</td><td>{{ r.mothballReviewOn ?? t.dash }}</td></tr>
          }</tbody></table></div>
      }
    } @else if (!error()) { <div class="ww-loading" role="status">{{ t.idleLoading }}</div> }
  `,
})
export class IdleAssetsPage implements OnInit {
  readonly t = T;
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  readonly sites = this.session.me()?.sites ?? [];
  readonly status = signal('');
  readonly siteId = signal('');
  readonly rows = signal<IdleAssetRow[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  private seq = 0;

  statusLabel = statusText;
  statusTone = statusTone;
  days = (n: number | null | undefined) => (n === null || n === undefined ? T.dash : n === 1 ? T.oneDay : T.daysValue.replace('{n}', String(n)));

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    const n = ++this.seq;
    this.error.set(null);
    try {
      const body = await this.api.get<unknown>('/assets/idle', { status: this.status(), siteId: this.siteId() });
      if (n === this.seq) this.rows.set(listOf<IdleAssetRow>(body));
    } catch (x) {
      if (n === this.seq) this.error.set(x as ApiError);
    }
  }
}
