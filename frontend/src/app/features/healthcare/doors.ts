import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { hcf } from '../../core/strings/healthcare';
import { AssetListItem, AssetLookups, AssetPage, uuidv7 } from '../assets/models';
import { HealthcareNav } from './healthcare-pages';

interface BulkItem { assetId: string; outcome: string; code?: string | null }

interface BulkResult { items: BulkItem[]; counts: { set: number; unchanged: number; refused: number; notFound: number } }

/**
 * Run 13b R3 (HR18, HCF-33): a person sets or clears one door flag on the doors they choose, with a reason (POST /assets/pack-flags/bulk,
 * one operation id per act). The flags are the licensee's own marking; the page never decides which door is which.
 */
@Component({
  selector: 'ww-hcf-doors',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [FormsModule, RouterLink, HealthcareNav],
  template: `
    <ww-hcf-nav />
    <h1>{{ s.title }}</h1>
    <p class="ww-hint">{{ s.intro }}</p>
    <p><a routerLink="/reports/hcf.door_exceptions">{{ s.report }}</a></p>
    @if (error()) { <p class="ww-banner ww-banner--error" role="alert">{{ error() }}</p> }
    @if (result(); as r) {
      <p class="ww-banner ww-banner--ok" role="status" data-testid="hcf-doors-result">{{ outcome(r) }}</p>
    }
    <form class="ww-form" data-ww-form="hcf-door-flags" (ngSubmit)="apply()">
      <label for="hd-flag">{{ s.flag }}</label>
      <select id="hd-flag" name="flag" [(ngModel)]="flag">
        <option value="hcf_door_corridor">{{ s.corridor }}</option>
        <option value="hcf_door_flammable_room">{{ s.flammable }}</option>
      </select>
      <label for="hd-mode">{{ s.mode }}</label>
      <select id="hd-mode" name="mode" [(ngModel)]="mode">
        <option value="set">{{ s.set }}</option>
        <option value="clear">{{ s.clear }}</option>
      </select>
      <fieldset>
        <legend>{{ s.doors }}</legend>
        @if (!doors().length) { <p class="ww-hint">{{ s.none }}</p> }
        @if (total() > doors().length) {
          <p class="ww-banner ww-banner--warn" role="status" data-testid="hcf-doors-truncated">{{ truncated() }}</p>
          <button class="ww-btn" type="button" (click)="more()" [disabled]="busy()">{{ s.more }}</button>
        }
        @for (d of doors(); track d.id) {
          <div class="ww-check"><input type="checkbox" [id]="'hd-' + d.id" [checked]="chosen().has(d.id)" (change)="toggle(d.id)" />
            <label [for]="'hd-' + d.id">{{ d.tag }} {{ d.name }} <span class="ww-hint">{{ d.locationPath }}</span></label></div>
        }
      </fieldset>
      <label for="hd-reason">{{ s.reason }}</label>
      <textarea id="hd-reason" name="reason" [(ngModel)]="reason" maxlength="1000" required></textarea>
      <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy() || !chosen().size">{{ s.apply }}</button>
    </form>
  `,
})
export class HealthcareDoorsPage implements OnInit {
  private readonly api = inject(Api);
  readonly s = hcf.doors;
  readonly doors = signal<AssetListItem[]>([]);
  readonly total = signal(0);
  readonly chosen = signal(new Set<string>());
  readonly busy = signal(false);
  readonly error = signal<string | null>(null);
  readonly result = signal<BulkResult | null>(null);
  flag = 'hcf_door_corridor';
  mode = 'set';
  reason = '';

  ngOnInit(): void {
    void this.api.get<AssetLookups>('/assets/lookups').then(async (l) => {
      const door = (l.classes ?? []).find((c) => c.label === 'Door');
      if (!door) return;
      this.classId = door.id;
      await this.load(1);
    }, () => this.error.set(this.s.loadFailed));
  }

  /** Review nit (FX3-9): the page lists the first 200 doors (the bulk cap); more are named, never silently left out. */
  truncated(): string {
    return this.s.truncated.replace('{shown}', String(this.doors().length)).replace('{total}', String(this.total()));
  }

  private classId: string | null = null;
  private page = 1;

  /** Review nit (FX4): the doors are paged 200 at a time; "Show more doors" appends the next page (the bulk cap stays 200 per act). */
  private async load(page: number): Promise<void> {
    if (!this.classId) return;
    const res = await this.api.get<AssetPage>('/assets', { classId: this.classId, page, pageSize: 200 });
    this.page = page;
    this.doors.set(page === 1 ? res.items ?? [] : [...this.doors(), ...(res.items ?? [])]);
    this.total.set(res.total ?? this.doors().length);
  }

  more(): void {
    void this.load(this.page + 1).catch(() => this.error.set(this.s.loadFailed));
  }

  toggle(id: string): void {
    const next = new Set(this.chosen());
    if (next.has(id)) next.delete(id);
    else next.add(id);
    this.chosen.set(next);
  }

  outcome(r: BulkResult): string {
    return this.s.outcome.replace('{set}', String(r.counts.set)).replace('{unchanged}', String(r.counts.unchanged))
      .replace('{refused}', String(r.counts.refused)).replace('{notFound}', String(r.counts.notFound));
  }

  apply(): void {
    this.error.set(null);
    this.busy.set(true);
    const body = { flagCode: this.flag, set: this.mode === 'set', assetIds: [...this.chosen()], reason: this.reason.trim() };
    void this.api.post<BulkResult>('/assets/pack-flags/bulk', body, { 'X-Client-Operation-Id': uuidv7() }).then(
      (r) => { this.result.set(r); this.busy.set(false); },
      (e: unknown) => { this.error.set(e instanceof ApiError ? e.message : this.s.failed); this.busy.set(false); },
    );
  }
}
