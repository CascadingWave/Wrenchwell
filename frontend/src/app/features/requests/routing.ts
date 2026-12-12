import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { MatDialog } from '@angular/material/dialog';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { rq2 } from '../../core/strings/requests-r2b';
import { DirtyTracker } from '../../shell/dirty';
import { Saved } from '../../shell/feedback';
import { ConfirmDialog, StateBanner } from '../../shell/ui';
import { StatusBadge } from '../../shell/table/status-badge';
import { activeTeams } from './categories';
import { WRQ_ROUTING_RULE_FORM, WRQ_SITE_QUEUE_FORM } from './form-keys';
import { RequestLookups, messageOf } from './models';
import { CategoryView, RoutingRuleView, SiteQueueView, TeamOption, listOf } from './models-r2b';

interface RuleDraft {
  categoryId: string;
  locationId: string;
  teamId: string;
}

/**
 * Request routing (/admin/requests/routing; WRQ-10 AC1-AC4, F34; the mockups do not draw it, the R2b contract places it
 * here). Per site: the default queue (the team that receives requests no rule matches; the enable precondition of a
 * public link) and the routing rules (category, place and its sub-places, team). The most specific active rule wins; a
 * change applies only to requests sent after it (the server never re-routes). Rules are retired, never removed. The
 * page's words avoid Cancel, Hold, Delete and Save (contract): "Set default queue", "Add rule", "Close", "Retire rule".
 */
@Component({
  selector: 'ww-request-routing',
  imports: [RouterLink, StateBanner, StatusBadge],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    :host { display: block; min-width: 0; }
    .ww-rq-row { display: flex; flex-wrap: wrap; gap: var(--ww-s3); align-items: flex-end; }
    .ww-rq-row .ww-field { flex: 1 1 200px; min-width: 0; }
    td { overflow-wrap: anywhere; }
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumbSettings }}</li><li><a routerLink="/admin/requests/categories">{{ c.crumbRequests }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    @if (loadError(); as e) {
      @if (e.kind === 'denied') {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ s.deniedTitle }}</h2><p>{{ s.deniedBody }}</p></div></div>
      } @else {
        <ww-state [error]="e" [what]="s.what" (retry)="load()" />
      }
    } @else if (loading()) {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ s.loading }}</div></div>
    } @else {
      @if (failure(); as f) {
        <div class="ww-banner ww-banner--error" role="alert" id="fail-h" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ s.errorTitle }}</h2><p>{{ f }}</p></div></div>
      }
      @if (sites().length > 1) {
        <div class="ww-field"><label for="rqr-site">{{ s.site }}</label>
          <select class="ww-select" id="rqr-site" aria-describedby="rqr-site-h" (change)="chooseSite($any($event.target).value)">
            @for (x of sites(); track x.id) { <option [value]="x.id" [selected]="x.id === siteId()">{{ x.name }}</option> }
          </select>
          <span class="ww-hint" id="rqr-site-h">{{ s.siteHint }}</span></div>
      }
      @if (!teams().length) { <p class="ww-hint">{{ s.noTeams }}</p> }

      <section class="ww-card" aria-labelledby="rqr-queue-h"><h2 id="rqr-queue-h">{{ s.queueTitle }}</h2>
        <form class="ww-form" [attr.data-ww-form]="queueKey" [attr.aria-label]="s.queueTitle" (submit)="$event.preventDefault(); setQueue()" novalidate>
          <div class="ww-rq-row">
            <div class="ww-field" [class.is-invalid]="queueError()"><label for="rqr-queue">{{ s.queue }}</label>
              <select class="ww-select" id="rqr-queue" name="teamId" (change)="queueTeam.set($any($event.target).value)"
                [attr.aria-invalid]="queueError() ? 'true' : null" [attr.aria-describedby]="queueError() ? 'rqr-queue-h rqr-queue-e' : 'rqr-queue-h'">
                <option value="" [selected]="!queueTeam()">{{ s.chooseTeam }}</option>
                @for (t of teamsForSite(); track t.id) { <option [value]="t.id" [selected]="t.id === queueTeam()">{{ t.name }}</option> }
              </select>
              @if (queueError()) { <span class="ww-error" id="rqr-queue-e">{{ queueError() }}</span> }</div>
            <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ s.setQueue }}</button>
          </div>
          <span class="ww-hint" id="rqr-queue-h">{{ queue()?.teamId ? s.queueHint : s.noQueue + ' ' + s.queueHint }}</span>
        </form>
      </section>

      <section class="ww-card" aria-labelledby="rqr-rules-h"><h2 id="rqr-rules-h">{{ s.rulesTitle }}</h2>
        <p class="ww-hint">{{ s.rulesHint }}</p>
        @if (siteRules().length) {
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
            <caption class="ww-sr">{{ s.caption }}</caption>
            <thead><tr><th scope="col">{{ s.colCategory }}</th><th scope="col">{{ s.colLocation }}</th><th scope="col">{{ s.colTeam }}</th><th scope="col">{{ s.colStatus }}</th>
              <th scope="col"><span class="ww-sr">{{ s.colActions }}</span></th></tr></thead>
            <tbody>@for (r of siteRules(); track r.id) {
              <tr><td>{{ categoryName(r) }}</td><td>{{ locationName(r) }}</td><td>{{ teamName(r) }}</td>
                <td><ww-status-badge [label]="statusOf(r)" [tone]="r.active && r.teamActive !== false ? 'success' : r.active ? 'warning' : 'neutral'" /></td>
                <td>@if (r.active) { <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" [attr.aria-label]="retireName(r)" (click)="retire(r)">{{ s.retireRule }}</button> }</td></tr>
            }</tbody>
          </table></div>
        } @else { <p>{{ s.noRules }}</p> }
        <div class="ww-actions"><button type="button" class="ww-btn" [attr.aria-expanded]="adding()" aria-controls="rqr-rule" (click)="openRule()">{{ s.addRule }}</button></div>
        @if (adding()) {
          @let e = ruleErrors();
          <form class="ww-form" id="rqr-rule" [attr.data-ww-form]="ruleKey" [attr.aria-label]="s.ruleTitle" (submit)="$event.preventDefault(); addRule()" novalidate>
            <h3>{{ s.ruleTitle }}</h3>
            @if (e['rule']) { <p class="ww-error" id="rqr-rule-e" role="alert">{{ e['rule'] }}</p> }
            <div class="ww-field"><label for="rqr-cat">{{ s.category }} <span class="ww-req">{{ c.opt }}</span></label>
              <select class="ww-select" id="rqr-cat" name="categoryId" (change)="setRule('categoryId', $any($event.target).value)">
                <option value="" [selected]="!rule().categoryId">{{ s.anyCategory }}</option>
                @for (k of activeCategories(); track k.id) { <option [value]="k.id" [selected]="k.id === rule().categoryId">{{ k.name }}</option> }
              </select></div>
            <div class="ww-field"><label for="rqr-loc">{{ s.location }} <span class="ww-req">{{ c.opt }}</span></label>
              <select class="ww-select" id="rqr-loc" name="locationId" aria-describedby="rqr-loc-h" (change)="setRule('locationId', $any($event.target).value)">
                <option value="" [selected]="!rule().locationId">{{ s.anyLocation }}</option>
                @for (l of siteLocations(); track l.id) { <option [value]="l.id" [selected]="l.id === rule().locationId">{{ l.label }}</option> }
              </select>
              <span class="ww-hint" id="rqr-loc-h">{{ s.locationHint }}</span></div>
            <div class="ww-field" [class.is-invalid]="e['team']"><label for="rqr-team">{{ s.team }} <span class="ww-req">{{ c.req }}</span></label>
              <select class="ww-select" id="rqr-team" name="teamId" (change)="setRule('teamId', $any($event.target).value)"
                [attr.aria-invalid]="e['team'] ? 'true' : null" [attr.aria-describedby]="e['team'] ? 'rqr-team-e' : null">
                <option value="" [selected]="!rule().teamId">{{ s.chooseTeam }}</option>
                @for (t of teamsForSite(); track t.id) { <option [value]="t.id" [selected]="t.id === rule().teamId">{{ t.name }}</option> }
              </select>
              @if (e['team']) { <span class="ww-error" id="rqr-team-e">{{ e['team'] }}</span> }</div>
            <div class="ww-formfoot">
              <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ s.addRule }}</button>
              <button class="ww-btn" type="button" (click)="closeRule()">{{ s.close }}</button>
            </div>
          </form>
        }
      </section>
    }
  `,
})
export class RequestRoutingPage implements OnInit {
  readonly s = rq2.routing;
  readonly c = rq2.common;
  readonly queueKey = WRQ_SITE_QUEUE_FORM;
  readonly ruleKey = WRQ_ROUTING_RULE_FORM;
  private readonly api = inject(Api);
  private readonly dirty = inject(DirtyTracker);
  private readonly saved = inject(Saved);
  private readonly dialog = inject(MatDialog);

  readonly loading = signal(true);
  readonly loadError = signal<ApiError | null>(null);
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  readonly sites = signal<{ id: string; name: string }[]>([]);
  readonly locations = signal<{ id: string; siteId: string; label: string }[]>([]);
  readonly categories = signal<CategoryView[]>([]);
  readonly teams = signal<TeamOption[]>([]);
  readonly rules = signal<RoutingRuleView[]>([]);
  readonly siteId = signal('');
  readonly queue = signal<SiteQueueView | null>(null);
  readonly queueTeam = signal('');
  readonly queueError = signal('');
  readonly adding = signal(false);
  readonly rule = signal<RuleDraft>({ categoryId: '', locationId: '', teamId: '' });
  readonly ruleErrors = signal<Record<string, string>>({});

  readonly site = computed(() => this.sites().find((x) => x.id === this.siteId()) ?? null);
  readonly siteLocations = computed(() => this.locations().filter((l) => l.siteId === this.siteId()));
  /** Every active team, the teams of this site first (the server checks that the team can serve the site). */
  readonly teamsForSite = computed(() => {
    const here = (t: TeamOption) => (t.siteId === this.siteId() ? 0 : t.siteId ? 2 : 1);
    return [...this.teams()].sort((a, b) => here(a) - here(b) || a.name.localeCompare(b.name));
  });
  readonly activeCategories = computed(() => this.categories().filter((k) => k.active));
  /** Active rules first, then retired ones. */
  readonly siteRules = computed(() => this.rules().filter((r) => r.siteId === this.siteId()).sort((a, b) => Number(b.active) - Number(a.active)));

  categoryName = (r: RoutingRuleView) => r.categoryName ?? (r.categoryId ? (this.categories().find((k) => k.id === r.categoryId)?.name ?? this.c.dash) : this.s.anyCategory);
  locationName = (r: RoutingRuleView) => r.locationLabel ?? (r.locationId ? (this.locations().find((l) => l.id === r.locationId)?.label ?? this.c.dash) : this.s.anyLocation);
  teamName = (r: RoutingRuleView) => r.teamName ?? this.teams().find((t) => t.id === r.teamId)?.name ?? this.c.dash;
  statusOf = (r: RoutingRuleView) => (!r.active ? this.s.retiredStatus : r.teamActive === false ? this.s.teamRetired : this.s.active);
  retireName = (r: RoutingRuleView) => fmt(this.s.retireRuleName, { category: this.categoryName(r), team: this.teamName(r) });

  ngOnInit(): void {
    void this.load();
  }

  /** Sites and places (GET /requests/lookups), categories, teams and rules; the first site is chosen. */
  async load(): Promise<void> {
    this.loading.set(true);
    this.loadError.set(null);
    try {
      const [lk, cats, teams, rules] = await Promise.all([
        this.api.get<RequestLookups>('/requests/lookups'),
        this.api.get<CategoryView[] | { items: CategoryView[] }>('/admin/requests/categories'),
        activeTeams(this.api),
        this.api.get<RoutingRuleView[] | { items: RoutingRuleView[] }>('/admin/requests/routing-rules'),
      ]);
      this.sites.set(lk.sites ?? []);
      this.locations.set(lk.locations ?? []);
      this.categories.set(listOf(cats).sort((a, b) => a.name.localeCompare(b.name)));
      this.teams.set(teams);
      this.rules.set(listOf(rules));
      if (!this.sites().some((x) => x.id === this.siteId())) this.siteId.set(this.defaultSite());
      await this.loadQueue();
    } catch (x) {
      this.loadError.set(x as ApiError);
    } finally {
      this.loading.set(false);
    }
  }

  /** The first site that has places to report at (the request forms offer the same first place), else the first site. */
  private defaultSite(): string {
    const first = this.locations()[0]?.siteId;
    return (first && this.sites().some((x) => x.id === first) ? first : this.sites()[0]?.id) ?? '';
  }

  private async loadQueue(): Promise<void> {
    const id = this.siteId();
    this.queueError.set('');
    if (!id) {
      this.queue.set(null);
      this.queueTeam.set('');
      return;
    }
    try {
      const q = await this.api.get<SiteQueueView>(`/admin/requests/site-queues/${encodeURIComponent(id)}`);
      this.queue.set(q);
      this.queueTeam.set(q?.teamId ?? '');
    } catch (x) {
      if (x instanceof ApiError && x.kind === 'not-found') {
        this.queue.set(null);
        this.queueTeam.set('');
      } else throw x;
    }
  }

  async chooseSite(id: string): Promise<void> {
    this.siteId.set(id);
    this.closeRule();
    this.dirty.clear(this.queueKey);
    try {
      await this.loadQueue();
    } catch (x) {
      this.failure.set(messageOf(x) || (x as ApiError).problem?.detail || this.s.errorTitle);
    }
  }

  async setQueue(): Promise<void> {
    if (this.busy()) return;
    this.failure.set(null);
    const teamId = this.queueTeam();
    if (!teamId) {
      this.queueError.set(this.s.queueRequired);
      setTimeout(() => document.getElementById('rqr-queue')?.focus());
      return;
    }
    this.queueError.set('');
    this.busy.set(true);
    try {
      const q = await this.api.put<SiteQueueView>(`/admin/requests/site-queues/${encodeURIComponent(this.siteId())}`, { teamId });
      this.queue.set(q ?? { teamId });
      this.saved.saved(fmt(this.s.queueSet, { site: this.site()?.name ?? '', team: this.teams().find((t) => t.id === teamId)?.name ?? '' }));
      this.dirty.clear(this.queueKey);
    } catch (x) {
      this.fail(x);
    } finally {
      this.busy.set(false);
    }
  }

  openRule(): void {
    if (this.adding()) {
      setTimeout(() => document.getElementById('rqr-cat')?.focus());
      return;
    }
    this.rule.set({ categoryId: '', locationId: '', teamId: '' });
    this.ruleErrors.set({});
    this.adding.set(true);
    setTimeout(() => document.getElementById('rqr-cat')?.focus());
  }

  /** Close discards the new rule's entries, so nothing is left unsaved and the leave prompt never fires. */
  closeRule(): void {
    this.dirty.clear(this.ruleKey);
    this.adding.set(false);
    this.ruleErrors.set({});
  }

  setRule<K extends keyof RuleDraft>(key: K, value: RuleDraft[K]): void {
    this.rule.update((r) => ({ ...r, [key]: value }));
  }

  async addRule(): Promise<void> {
    if (this.busy()) return;
    this.failure.set(null);
    const r = this.rule();
    const e: Record<string, string> = {};
    if (!r.categoryId && !r.locationId) e['rule'] = this.s.needOne;
    if (!r.teamId) e['team'] = this.s.teamRequired;
    this.ruleErrors.set(e);
    if (Object.keys(e).length) {
      setTimeout(() => document.getElementById(e['rule'] ? 'rqr-cat' : 'rqr-team')?.focus());
      return;
    }
    this.busy.set(true);
    try {
      await this.api.post<RoutingRuleView>('/admin/requests/routing-rules', { siteId: this.siteId(), categoryId: r.categoryId || null, locationId: r.locationId || null, teamId: r.teamId });
      const category = r.categoryId ? (this.categories().find((k) => k.id === r.categoryId)?.name ?? '') : this.s.anyCategory;
      this.saved.saved(fmt(this.s.ruleAdded, { category, team: this.teams().find((t) => t.id === r.teamId)?.name ?? '' }));
      this.closeRule();
      await this.reloadRules();
    } catch (x) {
      this.fail(x);
    } finally {
      this.busy.set(false);
    }
  }

  async retire(r: RoutingRuleView): Promise<void> {
    if (this.busy()) return;
    const ok = await firstValueFrom(this.dialog.open(ConfirmDialog, {
      data: { title: this.s.retireRule, body: this.s.rulesHint, records: [`${this.categoryName(r)} / ${this.locationName(r)} / ${this.teamName(r)}`], confirmLabel: this.s.retireRule, danger: true },
      width: '520px',
    }).afterClosed());
    if (!ok) return;
    this.busy.set(true);
    this.failure.set(null);
    try {
      await this.api.post(`/admin/requests/routing-rules/${encodeURIComponent(r.id)}/retire`, { rowVersion: r.rowVersion });
      this.saved.saved(this.s.ruleRetired);
      await this.reloadRules();
    } catch (x) {
      this.fail(x);
      if (x instanceof ApiError && x.kind === 'conflict') await this.reloadRules();
    } finally {
      this.busy.set(false);
    }
  }

  private async reloadRules(): Promise<void> {
    this.rules.set(listOf(await this.api.get<RoutingRuleView[] | { items: RoutingRuleView[] }>('/admin/requests/routing-rules')));
  }

  private fail(x: unknown): void {
    if (!(x instanceof ApiError)) throw x;
    const fe = x.fieldErrors();
    const team = fe['teamId'] ?? fe['TeamId'];
    if (this.adding() && team) {
      this.ruleErrors.set({ team });
      setTimeout(() => document.getElementById('rqr-team')?.focus());
      return;
    }
    this.failure.set(x.kind === 'conflict' ? this.s.conflict : messageOf(x) || x.problem?.detail || this.s.errorTitle);
    setTimeout(() => document.getElementById('fail-h')?.focus());
  }
}
