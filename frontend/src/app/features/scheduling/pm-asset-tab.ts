import { ChangeDetectionStrategy, Component, OnInit, inject, input, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { StatusBadge } from '../../shell/table/status-badge';
import { StateBanner } from '../../shell/ui';
import { AssetPmItem, oneZone, stateText, stateTone } from './pm-models';
import { pm } from './strings';

/**
 * The "PM" section of the asset detail (PM spec 10.1; Run 4 R2b): the PM schedules with an instance on this asset from
 * GET /scheduling/assets/{id}/pm, with the PM number (linking to scr-pm-detail), name, state, next due and latest allowed, each date with
 * the site zone label. The asset detail renders it, and asks for it, only for a person holding scheduling.view (SECTION_NEEDS).
 */
@Component({
  selector: 'ww-asset-pm',
  imports: [RouterLink, StatusBadge, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="ww-card" id="t-pm">
      <h2 id="t-pm-h" tabindex="-1">{{ s.title }}</h2>
      @if (error(); as e) { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
      @else if (items(); as list) {
        @if (list.length) {
          @let zone = zoneOf(list);
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
            <thead><tr><th scope="col">{{ s.pm }}</th><th scope="col">{{ s.name }}</th><th scope="col">{{ s.state }}</th>
              <th scope="col">{{ zone ? zoned(s.nextDueZone, zone) : s.nextDue }}</th><th scope="col">{{ zone ? zoned(s.latestZone, zone) : s.latest }}</th></tr></thead>
            <tbody>@for (x of list; track x.instanceId) {
              <tr><td><a class="ww-rec" [routerLink]="['/scheduling/pm', x.pmScheduleId]">{{ x.number }}</a></td>
                <td>{{ x.name }} @if (x.regulated) { <span class="ww-chip ww-chip--warning">{{ s.regulated }}</span> }</td>
                <td><ww-status-badge [label]="stateText(x.state)" [tone]="tone(x.state)" /></td>
                <td>{{ dated(x.nextDue, x, zone) }}</td><td>{{ dated(x.latestAllowed, x, zone) }}</td></tr>
            }</tbody></table></div>
        } @else { <p class="ww-muted">{{ s.empty }}</p> }
      } @else { <p class="ww-loading" role="status">{{ s.loading }}</p> }
    </div>
  `,
})
export class AssetPmTab implements OnInit {
  readonly s = pm.asset;
  readonly assetId = input.required<string>();
  private readonly api = inject(Api);
  readonly items = signal<AssetPmItem[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  stateText = stateText;
  tone = stateTone;
  zoneOf = (list: AssetPmItem[]) => oneZone(list.map((x) => x.siteTzId));
  zoned = (t: string, zone: string) => fmt(t, { zone });
  dated = (d: string | null, x: AssetPmItem, zone: string | null) => (d ? (zone ? d : `${d} ${x.siteTzId}`) : pm.common.dash);

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      const r = await this.api.get<{ items: AssetPmItem[] }>(`/scheduling/assets/${this.assetId()}/pm`);
      this.items.set(r.items ?? []);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.error.set(x);
    }
  }
}
