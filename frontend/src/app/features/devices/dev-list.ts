import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { StateBanner } from '../../shell/ui';
import { ExactPipe, FriendlyPipe } from '../../shell/when';
import { DeviceRow, deviceNameOf, platformWord, statusTone, statusWord } from './dev-models';

/**
 * scr-dev-list (/admin/devices; MR8-21-AC1, MOB-23, PLT-62): every registered native device with its user, platform, app version, last sync,
 * unsynced count and state ("Stale" when the server says so). The State filter asks the server (GET /devices?status); the server has no
 * search parameter, so Search and Platform act on the loaded page (K8-62(7)). The device name opens its page; revoke and wipe are there.
 */
@Component({
  selector: 'ww-dev-list',
  imports: [RouterLink, StateBanner, FriendlyPipe, ExactPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li aria-current="page">Devices</li></ol></nav>
    <div class="ww-pagehead"><div><h1>Devices</h1><p class="ww-sub">Every registered native device with its user, app version, last sync and unsynced count.</p></div></div>
    <form class="ww-filters" role="search" aria-label="Filter devices" (submit)="$event.preventDefault(); apply()">
      <div class="ww-field"><label for="dev-q">Search</label>
        <input class="ww-input" id="dev-q" type="search" placeholder="Device or user" [value]="q()" (input)="q.set($any($event.target).value)"></div>
      <div class="ww-field"><label for="dev-p">Platform</label>
        <select class="ww-select" id="dev-p" (change)="platform.set($any($event.target).value)">
          <option value="" [selected]="!platform()">All</option><option value="android" [selected]="platform() === 'android'">Android</option><option value="ios" [selected]="platform() === 'ios'">iOS</option>
        </select></div>
      <div class="ww-field"><label for="dev-st">State</label>
        <select class="ww-select" id="dev-st" (change)="state.set($any($event.target).value)">
          <option value="" [selected]="!state()">All</option>
          @for (k of states; track k) { <option [value]="k" [selected]="state() === k">{{ word(k) }}</option> }
        </select></div>
      <button class="ww-btn" type="submit">Apply filters</button>
    </form>
    @if (error(); as e) {
      <ww-state [error]="e" what="device list" whatData="Devices" unavailableTitle="Devices are unavailable"
        unavailableBody="The service did not respond. Counts are not shown because they cannot be confirmed." (retry)="load()" />
    } @else if (rows(); as list) {
      @if (shown().length) {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">Registered devices</caption>
          <thead><tr><th scope="col">Device</th><th scope="col">User</th><th scope="col">Platform</th><th scope="col">App version</th><th scope="col">Last sync</th>
            <th scope="col" class="ww-num">Unsynced</th><th scope="col">State</th><th scope="col"><span class="ww-sr">Actions</span></th></tr></thead>
          <tbody>@for (r of shown(); track r.id) {
            <tr><th scope="row">@if (r.kind === 'native') { <a class="ww-rec" [routerLink]="['/admin/devices', r.id]">{{ name(r) }}</a> } @else { {{ name(r) }} }</th>
              <td>{{ r.userName }}</td><td>{{ platformText(r.platform) }}</td><td>{{ r.appVersion ?? '-' }}</td>
              <td>@if (r.lastSyncAt) { <time [attr.datetime]="r.lastSyncAt" [title]="r.lastSyncAt | exact">{{ r.lastSyncAt | friendly }}</time> } @else { - }</td>
              <td class="ww-num"> {{ r.unsyncedCount ?? '-' }}</td>
              <td><span [class]="'ww-chip ww-chip--' + tone(r.status)">{{ word(r.status) }}</span>
                @if (r.stale) { <span class="ww-chip ww-chip--warning"> Stale </span> }</td>
              <td>@if (r.kind === 'native') { <a class="ww-btn ww-btn-sm" [routerLink]="['/admin/devices', r.id]" [attr.aria-label]="'Open ' + name(r)">Open</a> }</td></tr>
          }</tbody></table>
          <div class="ww-listfoot"><span role="status">{{ shown().length }} of {{ list.length }} devices</span><span>Revoke and wipe are on the device page</span></div></div>
      } @else if (list.length) {
        <div class="ww-empty"><h2>No devices match</h2><p>Clear the filters or search for another device or user.</p>
          <div class="ww-actions" style="justify-content:center"><button class="ww-btn" type="button" (click)="clear()">Clear filters</button></div></div>
      } @else {
        <div class="ww-empty"><h2>No devices registered yet</h2><p>A device appears here after its user signs in to the Wrenchwell app for the first time.</p></div>
      }
    } @else {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">Loading devices</div></div>
    }
  `,
})
export class DevList implements OnInit {
  private readonly api = inject(Api);
  readonly states = ['active', 'revoked', 'wipe_requested', 'wiped'];
  readonly q = signal('');
  readonly platform = signal('');
  readonly state = signal('');
  /** The filters applied (Apply filters), so typing does not refilter the table under the person. */
  private readonly appliedQ = signal('');
  private readonly appliedPlatform = signal('');
  private loadedState = '';
  readonly rows = signal<DeviceRow[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly word = statusWord;
  readonly tone = statusTone;
  readonly name = deviceNameOf;
  readonly platformText = platformWord;

  readonly shown = computed(() => {
    const q = this.appliedQ().trim().toLowerCase();
    const p = this.appliedPlatform();
    return (this.rows() ?? []).filter((r) => (!p || r.platform === p) && (!q || `${r.deviceName ?? ''} ${r.userName}`.toLowerCase().includes(q)));
  });

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    this.loadedState = this.state();
    try {
      // the registry lists native devices (scr-dev-list); browser sessions have no device page (GET /devices/{id} 404s them)
      const page = await this.api.get<{ items: DeviceRow[]; total: number }>('/devices', { kind: 'native', status: this.loadedState || null, pageSize: 200 });
      this.rows.set(page.items);
    } catch (e) {
      this.rows.set(null);
      this.error.set(e as ApiError);
    }
  }

  apply(): void {
    this.appliedQ.set(this.q());
    this.appliedPlatform.set(this.platform());
    if (this.state() !== this.loadedState || this.error()) void this.load();
  }

  clear(): void {
    this.q.set('');
    this.platform.set('');
    this.state.set('');
    this.apply();
  }
}
