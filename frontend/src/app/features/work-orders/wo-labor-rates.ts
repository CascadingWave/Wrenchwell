import { ChangeDetectionStrategy, ChangeDetectorRef, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { tec } from '../../core/strings/technician';
import { w6b } from '../../core/strings/work-orders-r6b';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { WoDialog } from './dialog';
import { WOM_LABOR_RATE_FORM } from './form-keys';
import { problemDetail } from './models';
import { itemsOf } from './models-r5a';
import { usd } from './models-r6a';
import { LaborRateVersion, laborRateBody } from './models-r6b';

/**
 * The Labour rates tab of scr-wom-type-list (WOM-18 AC2; contract F111; no mockup, it follows the tab patterns of the screen): the
 * versions of the hourly rate per role with their effective dates, readable with work_orders.view_costs, and Add rate for
 * work_orders.administer. A change is always a new version (POST); nothing is edited or deleted, and a closed work order keeps the cost
 * frozen at its close. Which version is in force is marked from the effective dates.
 */
@Component({
  selector: 'ww-wo-labor-rates',
  imports: [StateBanner, WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`:host{display:block;min-width:0} td,th,p{overflow-wrap:anywhere}`],
  template: `
    <p class="ww-sub">{{ s.intro }}</p>
    @if (canAdmin) { <div class="ww-actions"><button type="button" class="ww-btn ww-btn--primary" (click)="openAdd()">{{ s.add }}</button></div> }
    @else { <p class="ww-hint">{{ s.readOnly }}</p> }
    @if (loadError(); as e) {
      @if (e.status === 403) { <p class="ww-muted">{{ s.denied }}</p> } @else { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    } @else if (rows(); as list) {
      @if (!list.length) {
        <div class="ww-empty"><h2>{{ s.empty }}</h2><p>{{ s.emptyBody }}</p></div>
      } @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.role }}</th><th scope="col" class="ww-r">{{ s.rate }}</th><th scope="col">{{ s.from }}</th><th scope="col">{{ s.state }}</th></tr></thead>
          <tbody>@for (r of list; track $index) {
            <tr><td>{{ r.roleName || roleName(r.roleId) }}</td><td class="ww-r ww-num">{{ money(r.ratePerHourUsd) }}</td><td>{{ r.effectiveFrom.slice(0, 10) }}</td><td>{{ stateOf(r) }}</td></tr>
          }</tbody></table></div>
      }
    } @else {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ s.loading }}</div></div>
    }

    @if (adding()) {
      <ww-wo-dialog [heading]="s.addTitle" [intro]="s.addIntro" (dismissed)="close()">
        @let e = errors();
        <form class="ww-form" [attr.data-ww-form]="formKey" (submit)="$event.preventDefault(); save()" novalidate>
          @if (failure(); as f) { <p class="ww-error" role="alert">{{ f }}</p> }
          <div class="ww-field" [class.is-invalid]="!!e['role']"><label for="lr-role">{{ s.role }} <span class="ww-req">{{ c.req }}</span></label>
            <select class="ww-select" id="lr-role" name="lr-role" (change)="roleId.set($any($event.target).value)" [attr.aria-invalid]="!!e['role']" [attr.aria-describedby]="e['role'] ? 'lr-role-e' : null">
              <option value="" [selected]="!roleId()">{{ s.chooseRole }}</option>
              @for (r of roles(); track r.id) { <option [value]="r.id" [selected]="r.id === roleId()">{{ r.name }}</option> }
            </select>
            @if (e['role']) { <span class="ww-error" id="lr-role-e">{{ e['role'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="!!e['rate']"><label for="lr-rate">{{ s.rate }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="lr-rate" name="lr-rate" type="text" inputmode="decimal" autocomplete="off" [value]="rate()" (input)="rate.set($any($event.target).value)"
              [attr.aria-invalid]="!!e['rate']" [attr.aria-describedby]="e['rate'] ? 'lr-rate-e' : null" />
            @if (e['rate']) { <span class="ww-error" id="lr-rate-e">{{ e['rate'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="!!e['from']"><label for="lr-from">{{ s.from }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="lr-from" name="lr-from" type="date" [value]="from()" (input)="from.set($any($event.target).value)" (change)="from.set($any($event.target).value)"
              [attr.aria-invalid]="!!e['from']" [attr.aria-describedby]="e['from'] ? 'lr-from-e' : null" />
            @if (e['from']) { <span class="ww-error" id="lr-from-e">{{ e['from'] }}</span> }</div>
          <div class="ww-dialog-actions"><button type="button" class="ww-btn" (click)="close()">{{ c.cancel }}</button>
            <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.save }}</button></div>
        </form>
      </ww-wo-dialog>
    }
  `,
})
export class WoLaborRates implements OnInit {
  readonly s = w6b.rates;
  readonly c = tec.common;
  readonly formKey = WOM_LABOR_RATE_FORM;
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  private readonly cdr = inject(ChangeDetectorRef);
  readonly canAdmin = this.session.can('work_orders.administer');

  readonly versions = signal<LaborRateVersion[] | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly roles = signal<{ id: string; name: string }[]>([]);
  readonly adding = signal(false);
  readonly roleId = signal('');
  readonly rate = signal('');
  readonly from = signal('');
  readonly errors = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  private readonly today = new Date().toISOString().slice(0, 10);

  /** By role, newest version first. */
  readonly rows = computed(() => {
    const v = this.versions();
    if (!v) return null;
    return [...v].sort((a, b) => (a.roleName ?? a.roleId).localeCompare(b.roleName ?? b.roleId) || b.effectiveFrom.localeCompare(a.effectiveFrom));
  });

  money = (n: number) => usd(n);
  roleName = (id: string) => this.roles().find((r) => r.id === id)?.name ?? id;

  /** Current = the newest version of the role on or before today; later ones are future, older ones earlier. */
  stateOf(r: LaborRateVersion): string {
    const from = r.effectiveFrom.slice(0, 10);
    if (from > this.today) return fmt(this.s.future, { date: from });
    const newest = (this.versions() ?? []).filter((x) => x.roleId === r.roleId && x.effectiveFrom.slice(0, 10) <= this.today)
      .reduce<string>((m, x) => (x.effectiveFrom > m ? x.effectiveFrom : m), '');
    return r.effectiveFrom === newest ? this.s.current : this.s.earlier;
  }

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    try {
      this.versions.set(itemsOf<LaborRateVersion>(await this.api.get<unknown>('/admin/labor-rates')));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.loadError.set(x);
    }
  }

  openAdd(): void {
    this.roleId.set('');
    this.rate.set('');
    this.from.set(this.today);
    this.errors.set({});
    this.failure.set(null);
    this.adding.set(true);
    this.cdr.detectChanges();
    if (!this.roles().length) {
      this.api.get<unknown>('/roles').then((b) => this.roles.set(itemsOf<{ id: string; name: string }>(b)), () => {
        // fallback: the roles that already have a rate
        const seen = new Map<string, string>();
        for (const v of this.versions() ?? []) seen.set(v.roleId, v.roleName ?? v.roleId);
        this.roles.set([...seen].map(([id, name]) => ({ id, name })));
      });
    }
  }

  close(): void {
    this.dirty.clear(this.formKey);
    this.roleId.set('');
    this.rate.set('');
    this.from.set('');
    this.adding.set(false);
  }

  async save(): Promise<void> {
    if (this.busy()) return;
    const body = laborRateBody(this.roleId(), this.rate(), this.from());
    const e: Record<string, string> = {};
    if (!body.roleId) e['role'] = this.s.roleRequired;
    if (body.ratePerHourUsd === null || body.ratePerHourUsd <= 0) e['rate'] = this.s.rateRequired;
    if (!body.effectiveFrom) e['from'] = this.s.fromRequired;
    this.errors.set(e);
    if (Object.keys(e).length) {
      setTimeout(() => document.getElementById(e['role'] ? 'lr-role' : e['rate'] ? 'lr-rate' : 'lr-from')?.focus());
      return;
    }
    this.busy.set(true);
    this.failure.set(null);
    try {
      await this.api.post('/admin/labor-rates', body);
      const role = this.roleName(body.roleId);
      this.close();
      this.toast.show(fmt(this.s.saved, { role, date: body.effectiveFrom }));
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const fe = x.fieldErrors();
      const mapped: Record<string, string> = {};
      if (fe['roleId']) mapped['role'] = fe['roleId'];
      if (fe['ratePerHourUsd']) mapped['rate'] = fe['ratePerHourUsd'];
      if (fe['effectiveFrom']) mapped['from'] = fe['effectiveFrom'];
      this.errors.set(mapped);
      if (!Object.keys(mapped).length) this.failure.set(problemDetail(x) || this.c.refused);
    } finally {
      this.busy.set(false);
    }
  }
}
