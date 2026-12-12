import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { MatDialog } from '@angular/material/dialog';
import { Api, ApiError, Page } from '../../core/api';
import { Session } from '../../core/session';
import { en, fmt } from '../../core/i18n';
import { idn } from '../../core/strings/identity';
import { StateBanner } from '../../shell/ui';
import { SortHeader, SortState } from '../../shell/table/sort';
import { ListFoot } from '../../shell/table/list-foot';
import { EmptyState } from '../../shell/table/empty-state';
import { FilterChip, FilterChips } from '../../shell/table/filter-chips';
import { SavedFilters } from '../../shell/table/saved-filters';
import { MainAction } from '../../shell/table/main-action';
import { ExactPipe, FriendlyPipe } from '../../shell/when';
import { Saved } from '../../shell/feedback';
import { RoleListItem, UserListItem } from '../admin/users';
import { day, when } from '../records/common';
import { ConflictBanner, ErrorSummary, IdnChip, IpRangesPanel, confirmWith } from './common';
import { SiteOption, TeamDetail, TeamListItem, TeamMember, TeamRole, focusSoon } from './models';
import { TeamGrantWarning, grantWarningText, teamGrantWarnings } from '../regulated-records/rr-models-r4'; // Run 16 R5 (FX16-42)
import { rr4 } from '../../core/strings/regulated-records-r4';

/** scr-idn-team-list (PLT-18): server-side paging, search and status filter; a retired team stays listed under its filter. */
@Component({
  selector: 'ww-team-list',
  imports: [FormsModule, RouterLink, StateBanner, IdnChip, SortHeader, ListFoot, EmptyState, FilterChips, SavedFilters, MainAction],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ s.nav.admin }}</li><li aria-current="page">{{ t.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1>{{ t.title }}</h1><p class="ww-sub">{{ t.intro }}</p></div>
      <ww-main-action [label]="t.add" link="/admin/teams/new" [disabledReason]="session.can('teams.create') ? '' : u.teamsReadOnly" />
    </div>
    @if (!session.can('teams.edit')) { <p><span class="ww-chip ww-chip--neutral">{{ s.common.readOnly }}</span></p> }
    <form class="ww-filters" role="search" [attr.aria-label]="t.filterLabel" (ngSubmit)="apply()">
      <div class="ww-field ww-search"><label for="tm-q">{{ s.common.search }} <span class="ww-req">{{ s.common.optional }}</span></label>
        <input id="tm-q" name="q" class="ww-input" type="search" [(ngModel)]="search" /></div>
      <div class="ww-field"><label for="tm-st">{{ t.statusFilter }} <span class="ww-req">{{ s.common.optional }}</span></label>
        <select id="tm-st" name="st" class="ww-select" [(ngModel)]="status">
          <option value="">{{ s.common.any }}</option><option value="active">{{ t.statusActive }}</option><option value="retired">{{ t.statusRetired }}</option>
        </select></div>
      <button type="submit" class="ww-btn">{{ s.common.apply }}</button>
      <ww-saved-filters listId="teams" [current]="applied()" (apply)="applySaved($event)" />
    </form>
    <ww-filter-chips [chips]="chips()" (remove)="removeChip($event)" (clearAll)="clear()" />
    <ww-state [error]="error()" [what]="t.what" [whatData]="t.whatData" (retry)="load()" />
    <ww-state [error]="actionError()" what="change" [retryable]="false" />
    @if (loading()) {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ t.loading }}</div></div>
    } @else if (page(); as p) {
      @if (p.total === 0 && !filtered()) {
        <ww-empty-state [title]="t.empty" [body]="t.emptyBody">
          @if (session.can('teams.create')) { <a class="ww-btn ww-btn--primary" routerLink="/admin/teams/new">{{ t.add }}</a> }</ww-empty-state>
      } @else if (p.total === 0) {
        <ww-empty-state [title]="t.noResults" [body]="t.noResultsBody"><button type="button" class="ww-btn" (click)="clear()">{{ s.common.clear }}</button></ww-empty-state>
      } @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
          <caption class="ww-sr">{{ t.title }}</caption>
          <thead><tr><th wwSort="name" [state]="sort" [label]="t.name" (sorted)="reload()"></th><th scope="col">{{ t.site }}</th><th scope="col" class="ww-r">{{ t.members }}</th><th wwSort="status" [state]="sort" [label]="s.common.status" (sorted)="reload()"></th><th scope="col">{{ s.common.actions }}</th></tr></thead>
          <tbody>
            @for (tm of p.items; track tm.id) {
              <tr>
                <td><a class="ww-rec" [routerLink]="['/admin/teams', tm.id]">{{ tm.name }}</a></td>
                <td>{{ tm.siteName ?? c.dash }}</td>
                <td class="ww-r">{{ tm.members }}</td>
                <td><ww-idn-chip [status]="tm.status" [label]="tm.status === 'active' ? t.statusActive : t.statusRetired" /></td>
                <td><div class="ww-rowact">
                  <a class="ww-btn" [routerLink]="['/admin/teams', tm.id]" [attr.aria-label]="t.open + ': ' + tm.name">{{ t.open }}</a>
                  @if (tm.status === 'active' && session.can('teams.administer')) {
                    <button type="button" class="ww-btn" (click)="retire(tm)" [attr.aria-label]="t.retire + ': ' + tm.name">{{ t.retire }}</button>
                  }
                </div></td>
              </tr>
            }
          </tbody>
        </table></div>
        <ww-list-foot [shown]="p.items.length" [total]="p.total" [noun]="u.nouns['teams']" [filtered]="filtered()" [showZone]="false">
          <div class="ww-paginator">
            <span>{{ range() }}</span>
            <button type="button" class="ww-btn ww-btn-sm" [disabled]="pageNo() <= 1" (click)="go(-1)">{{ s.common.previous }}</button>
            <button type="button" class="ww-btn ww-btn-sm" [disabled]="pageNo() * size >= p.total" (click)="go(1)">{{ s.common.next }}</button>
          </div>
        </ww-list-foot>
      }
    }
  `,
})
export class TeamListPage implements OnInit {
  readonly s = en;
  readonly t = idn.teams;
  readonly c = idn.common;
  readonly session = inject(Session);
  private readonly api = inject(Api);
  private readonly dialog = inject(MatDialog);
  readonly page = signal<Page<TeamListItem> | null>(null);
  readonly loading = signal(true);
  readonly error = signal<ApiError | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  readonly pageNo = signal(1);
  readonly filtered = signal(false);
  readonly size = 25;
  readonly u = idn.ux;
  readonly sort = new SortState('name');
  readonly applied = signal<Record<string, string>>({ search: '', status: '' });
  readonly chips = computed<FilterChip[]>(() => {
    const a = this.applied();
    const c: FilterChip[] = [];
    if (a['search']) c.push({ key: 'search', label: fmt(idn.ux.chip, { label: idn.ux.search, value: a['search'] }) });
    if (a['status']) c.push({ key: 'status', label: fmt(idn.ux.chip, { label: idn.ux.status, value: a['status'] === 'active' ? idn.teams.statusActive : idn.teams.statusRetired }) });
    return c;
  });
  search = '';
  status = '';

  readonly range = computed(() => {
    const p = this.page();
    if (!p) return '';
    const from = (this.pageNo() - 1) * this.size + 1;
    return fmt(en.common.of, { from, to: Math.min(from + p.items.length - 1, p.total), total: p.total });
  });

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.loading.set(true);
    this.error.set(null);
    try {
      const a = this.applied();
      this.page.set(await this.api.get<Page<TeamListItem>>('/teams', { page: this.pageNo(), pageSize: this.size, search: a['search'], status: a['status'], ...this.sort.query() }));
    } catch (e) {
      this.error.set(e as ApiError);
      this.page.set(null);
    } finally {
      this.loading.set(false);
    }
  }

  apply(): void {
    this.filtered.set(!!(this.search.trim() || this.status));
    this.applied.set({ search: this.search.trim(), status: this.status });
    this.pageNo.set(1);
    void this.load();
  }

  clear(): void {
    this.search = '';
    this.status = '';
    this.apply();
  }

  /** A new sort starts again at page 1; the order is the server's, so it survives paging (rule 9.3). */
  reload(): void {
    this.pageNo.set(1);
    void this.load();
  }

  applySaved(f: Record<string, string>): void {
    this.search = f['search'] ?? '';
    this.status = f['status'] ?? '';
    this.apply();
  }

  removeChip(key: string): void {
    if (key === 'search') this.search = '';
    if (key === 'status') this.status = '';
    this.apply();
  }

  go(delta: number): void {
    this.pageNo.update((n) => n + delta);
    void this.load();
  }

  async retire(tm: TeamListItem): Promise<void> {
    const reason = await confirmWith(this.dialog, { title: fmt(idn.teams.retireTitle, { name: tm.name }), body: idn.teams.retireBody, records: [tm.name], confirmLabel: idn.teams.retire, danger: true, reasonLabel: en.common.reason });
    if (typeof reason !== 'string') return;
    this.actionError.set(null);
    try {
      await this.api.post(`/teams/${tm.id}/retire`, { reason });
      await this.load();
    } catch (e) {
      this.actionError.set(e as ApiError);
    }
  }
}

/**
 * scr-idn-team-form: add and edit share this form. The edit state carries members, the team roles (modelled on the
 * role-assignment section of the user detail screen; members gain them only while members) and the IP allow-list.
 */
@Component({
  selector: 'ww-team-form',
  imports: [FormsModule, RouterLink, StateBanner, IdnChip, ErrorSummary, ConflictBanner, IpRangesPanel, FriendlyPipe, ExactPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ s.nav.admin }}</li><li><a routerLink="/admin/teams">{{ t.title }}</a></li><li aria-current="page">{{ team()?.name ?? t.add }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1>{{ team()?.name ?? t.add }}</h1></div>
      @if (team(); as tm) {
        @if (tm.status === 'active' && session.can('teams.administer')) { <div class="ww-actions"><button type="button" class="ww-btn ww-btn--danger" (click)="retire(tm)">{{ t.retire }}</button></div> }
      }
    </div>
    @if (notFound()) {
      <div class="ww-empty"><h2>{{ s.common.notFound }}</h2><a class="ww-btn" routerLink="/admin/teams">{{ t.back }}</a></div>
    } @else {
      <ww-state [error]="error()" [what]="t.whatOne" [whatData]="t.whatData" (retry)="load()" />
      @if (conflict()) { <ww-idn-conflict [what]="t.whatOne" (reload)="reload()" (overwrite)="save(true)" /> }
      @if (locked() && team(); as tm) {
        <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span>
          <div><h2>{{ retiredTitle(tm) }}</h2><p>{{ t.retiredBody }}</p></div></div>
      }
      <ww-idn-summary [errors]="err()" summaryId="tm-summary" />
      @if (ready()) {
        <form data-ww-form="teams-save" class="ww-form" (ngSubmit)="save(false)" novalidate>
          <div class="ww-field" [class.is-invalid]="err()['name']">
            <label for="tm-name">{{ t.name }} <span class="ww-req">{{ s.common.required }}</span></label>
            <input id="tm-name" name="name" class="ww-input" maxlength="100" [(ngModel)]="name" [readonly]="!canEdit()"
              [attr.aria-invalid]="!!err()['name']" [attr.aria-describedby]="err()['name'] ? 'tm-name-e' : null" />
            @if (err()['name']) { <span class="ww-error" id="tm-name-e">{{ err()['name'] }}</span> }
          </div>
          <div class="ww-field" [class.is-invalid]="err()['description']">
            <label for="tm-desc">{{ t.description }} <span class="ww-req">{{ s.common.optional }}</span></label>
            <textarea id="tm-desc" name="desc" class="ww-textarea" maxlength="500" [(ngModel)]="description" [readonly]="!canEdit()"
              [attr.aria-invalid]="!!err()['description']" [attr.aria-describedby]="err()['description'] ? 'tm-desc-e' : null"></textarea>
            @if (err()['description']) { <span class="ww-error" id="tm-desc-e">{{ err()['description'] }}</span> }
          </div>
          <div class="ww-field" [class.is-invalid]="err()['siteId']">
            <label for="tm-site">{{ t.site }} <span class="ww-req">{{ s.common.required }}</span></label>
            <select id="tm-site" name="site" class="ww-select" [(ngModel)]="siteId" [disabled]="!canEdit()"
              [attr.aria-invalid]="!!err()['siteId']" [attr.aria-describedby]="err()['siteId'] ? 'tm-site-e' : null">
              <option value="">{{ t.chooseSite }}</option>
              @for (st of sites(); track st.id) { <option [value]="st.id">{{ siteText(st) }}</option> }
            </select>
            @if (err()['siteId']) { <span class="ww-error" id="tm-site-e">{{ err()['siteId'] }}</span> }
          </div>
          @if (team(); as tm) {
            <dl class="ww-kv"><dt>{{ s.common.status }}</dt><dd><ww-idn-chip [status]="tm.status" [label]="tm.status === 'active' ? t.statusActive : t.statusRetired" /></dd>
              <dt>{{ c.version }}</dt><dd>{{ versionText(tm) }}</dd></dl>
          }
          <div class="ww-formfoot">
            @if (canEdit()) { <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ busy() ? c.saving : t.save }}</button> }
            <a class="ww-btn" routerLink="/admin/teams">{{ s.common.cancel }}</a>
          </div>
        </form>

        @if (team(); as tm) {
          <section class="ww-card" aria-labelledby="tm-members-h">
            <h2 id="tm-members-h">{{ t.membersCaption }}</h2>
            <ww-state [error]="memberError()" what="change" [retryable]="false" />
            <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
              <caption class="ww-sr">{{ t.membersCaption }}</caption>
              <thead><tr><th scope="col">{{ t.member }}</th><th scope="col">{{ t.joinedOn }}</th><th scope="col">{{ t.leftOn }}</th><th scope="col">{{ s.common.actions }}</th></tr></thead>
              <tbody>
                @for (m of tm.members; track m.id) {
                  <tr><td>{{ m.fullName }}</td><td>{{ day(m.joinedOn) }}</td><td>{{ m.leftOn ? day(m.leftOn) : c.dash }}</td>
                    <td>@if (m.leftOn) { {{ t.left }} } @else if (canMembers()) {
                      <button type="button" class="ww-btn ww-btn-sm" (click)="removeMember(tm, m)" [attr.aria-label]="t.removeMember + ': ' + m.fullName">{{ t.removeMember }}</button>
                    }</td></tr>
                } @empty { <tr><td colspan="4">{{ t.noMembers }}</td></tr> }
              </tbody>
            </table></div>
            @if (canMembers()) {
              <form data-ww-form="teams-add-member" class="ww-inline-form" (ngSubmit)="addMember(tm)" novalidate>
                <div class="ww-field" [class.is-invalid]="memberErr()">
                  <label for="tm-add-member">{{ t.addMemberLabel }} <span class="ww-req">{{ s.common.required }}</span></label>
                  <select id="tm-add-member" name="member" class="ww-select" [(ngModel)]="memberId" [attr.aria-invalid]="!!memberErr()" [attr.aria-describedby]="memberErr() ? 'tm-add-member-e' : null">
                    <option value="">{{ t.chooseMember }}</option>
                    @for (u of candidates(); track u.id) { <option [value]="u.id">{{ u.fullName }}</option> }
                  </select>
                  @if (memberErr()) { <span class="ww-error" id="tm-add-member-e">{{ memberErr() }}</span> }
                </div>
                <button type="submit" class="ww-btn">{{ t.addMember }}</button>
              </form>
            }
            @if (memberWarns().length) {
              <!-- Run 16 R5 (FX16-42): the join answer's training warning; the person joined all the same -->
              <div class="ww-banner ww-banner--warning" role="status" data-testid="team-member-warnings"><span class="ww-banner-ico" aria-hidden="true">!</span>
                <div><h3>{{ r4g.title }}</h3><p>{{ r4g.memberIntro }}</p>
                  <ul>@for (w of memberWarns(); track $index) { <li [attr.data-code]="w.code" [attr.data-user]="w.userId">{{ w.name }}: {{ warnText(w) }}</li> }</ul>
                  <p class="ww-hint">{{ r4g.teamHint }}</p></div></div>
            }
          </section>

          <section class="ww-card" aria-labelledby="tm-roles-h">
            <h2 id="tm-roles-h">{{ t.rolesTitle }}</h2>
            <ww-state [error]="roleError()" what="change" [retryable]="false" />
            <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
              <caption class="ww-sr">{{ t.rolesCaption }}</caption>
              <thead><tr><th scope="col">{{ t.role }}</th><th scope="col">{{ c.sites }}</th><th scope="col">{{ t.from }}</th><th scope="col">{{ t.grantReason }}</th><th scope="col">{{ s.common.actions }}</th></tr></thead>
              <tbody>
                @for (g of tm.roles; track g.id) {
                  <tr><td>{{ g.roleName }}</td><td>{{ siteNames(g) }}</td><td><time [attr.datetime]="g.effectiveFrom" [title]="g.effectiveFrom | exact">{{ g.effectiveFrom | friendly }}</time></td><td>{{ g.grantReason }}</td>
                    <td>@if (canRoles()) { <button type="button" class="ww-btn ww-btn-sm" (click)="revokeRole(tm, g)" [attr.aria-label]="t.revokeRole + ': ' + g.roleName">{{ t.revokeRole }}</button> }</td></tr>
                } @empty { <tr><td colspan="5">{{ t.noRoles }}</td></tr> }
              </tbody>
            </table></div>
            <p class="ww-hint">{{ t.rolesHint }}</p>
            @if (canRoles()) {
              <form data-ww-form="teams-assign-role" class="ww-form" (ngSubmit)="assignRole(tm)" novalidate>
                <div class="ww-field" [class.is-invalid]="roleErr()['roleId']">
                  <label for="tm-role">{{ t.role }} <span class="ww-req">{{ s.common.required }}</span></label>
                  <select id="tm-role" name="role" class="ww-select" [(ngModel)]="roleId" [attr.aria-invalid]="!!roleErr()['roleId']" [attr.aria-describedby]="roleErr()['roleId'] ? 'tm-role-e' : null">
                    <option value="">{{ t.chooseRole }}</option>
                    @for (r of roles(); track r.id) { <option [value]="r.id">{{ r.name }}</option> }
                  </select>
                  @if (roleErr()['roleId']) { <span class="ww-error" id="tm-role-e">{{ roleErr()['roleId'] }}</span> }
                </div>
                <fieldset class="ww-fieldset" [class.is-invalid]="roleErr()['siteIds']" [attr.aria-describedby]="roleErr()['siteIds'] ? 'tm-role-sites-e' : null">
                  <legend>{{ t.siteScope }} <span class="ww-req">{{ s.common.required }}</span></legend>
                  <div class="ww-check"><input type="checkbox" id="tm-role-all" name="roleAll" [(ngModel)]="roleAllSites" /><label for="tm-role-all">{{ c.allSites }}</label></div>
                  @if (!roleAllSites) {
                    @for (st of sites(); track st.id) {
                      <div class="ww-check"><input type="checkbox" [id]="'tm-role-site-' + st.id" [name]="'tm-role-site-' + st.id" [checked]="roleSites().has(st.id)" (change)="flipSite(st.id)" />
                        <label [for]="'tm-role-site-' + st.id">{{ siteText(st) }}</label></div>
                    }
                  }
                  @if (roleErr()['siteIds']) { <span class="ww-error" id="tm-role-sites-e">{{ roleErr()['siteIds'] }}</span> }
                </fieldset>
                <div class="ww-field" [class.is-invalid]="roleErr()['reason']">
                  <label for="tm-role-reason">{{ c.reason }} <span class="ww-req">{{ s.common.required }}</span></label>
                  <input id="tm-role-reason" name="roleReason" class="ww-input" maxlength="500" [(ngModel)]="roleReason" [attr.aria-invalid]="!!roleErr()['reason']" [attr.aria-describedby]="roleErr()['reason'] ? 'tm-role-reason-e' : null" />
                  @if (roleErr()['reason']) { <span class="ww-error" id="tm-role-reason-e">{{ roleErr()['reason'] }}</span> }
                </div>
                <div class="ww-actions"><button type="submit" class="ww-btn">{{ t.assignRole }}</button></div>
              </form>
            }
            @if (grantWarns().length) {
              <!-- Run 16 R5 (FX16-42): the team grant answer's training warnings, one per member; the role is granted all the same -->
              <div class="ww-banner ww-banner--warning" role="status" data-testid="team-grant-warnings"><span class="ww-banner-ico" aria-hidden="true">!</span>
                <div><h3>{{ r4g.title }}</h3><p>{{ r4g.teamIntro }}</p>
                  <ul>@for (w of grantWarns(); track $index) { <li [attr.data-code]="w.code" [attr.data-user]="w.userId">{{ w.name }}: {{ warnText(w) }}</li> }</ul>
                  @if (grantMore() > 0) { <p data-testid="team-grant-warnings-more">{{ moreText(grantMore()) }}</p> }
                  <p class="ww-hint">{{ r4g.teamHint }}</p></div></div>
            }
          </section>

          <section class="ww-card" aria-labelledby="tm-ip-h">
            <h2 id="tm-ip-h">{{ ip.title }}</h2>
            <ww-idn-ip-ranges [ranges]="tm.ipRanges" [addPath]="'/teams/' + tm.id + '/ip-ranges'" [canEdit]="session.can('users.administer')" [locked]="locked()"
              [hint]="ip.teamHint" idPrefix="tm-ip" (changed)="load()" />
          </section>
        }
      } @else if (!error()) {
        <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ t.loadingOne }}</div></div>
      }
    }
  `,
})
export class TeamFormPage implements OnInit {
  readonly s = en;
  readonly t = idn.teams;
  readonly c = idn.common;
  readonly ip = idn.ip;
  readonly session = inject(Session);
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly dialog = inject(MatDialog);
  readonly team = signal<TeamDetail | null>(null);
  readonly sites = signal<SiteOption[]>([]);
  readonly people = signal<{ id: string; fullName: string }[]>([]);
  readonly roles = signal<RoleListItem[]>([]);
  readonly ready = signal(false);
  readonly notFound = signal(false);
  readonly error = signal<ApiError | null>(null);
  readonly conflict = signal(false);
  readonly err = signal<Record<string, string>>({});
  readonly busy = signal(false);
  private readonly saved = inject(Saved);
  readonly memberError = signal<ApiError | null>(null);
  readonly memberErr = signal<string | null>(null);
  readonly roleError = signal<ApiError | null>(null);
  readonly roleErr = signal<Record<string, string>>({});
  readonly roleSites = signal(new Set<string>());
  readonly when = when;
  readonly day = day;
  name = '';
  description = '';
  siteId = '';
  memberId = '';
  roleId = '';
  roleAllSites = true;
  roleReason = '';
  private id: string | null = null;
  private sitesLoaded = false;
  private choicesLoaded = false;

  readonly locked = computed(() => this.team()?.status === 'retired');
  readonly canEdit = computed(() => !this.locked() && this.session.can(this.team() ? 'teams.edit' : 'teams.create'));
  readonly canMembers = computed(() => !this.locked() && this.session.can('teams.edit'));
  readonly canRoles = computed(() => !this.locked() && this.session.can('users.administer'));
  readonly candidates = computed(() => {
    const current = new Set((this.team()?.members ?? []).filter((m) => !m.leftOn).map((m) => m.userId));
    return this.people().filter((p) => !current.has(p.id));
  });

  retiredTitle = (tm: TeamDetail) => fmt(idn.teams.retiredTitle, { name: tm.name });
  versionText = (tm: TeamDetail) => fmt(idn.common.versionValue, { v: tm.rowVersion });
  siteText = (st: SiteOption) => (st.shortCode ? `${st.name} (${st.shortCode})` : st.name);
  siteNames = (g: TeamRole) => (g.allSites ? idn.common.allSites : g.siteIds.map((id) => this.sites().find((s) => s.id === id)?.name ?? id).join(', '));

  ngOnInit(): void {
    this.id = this.route.snapshot.paramMap.get('id');
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    this.notFound.set(false);
    try {
      if (!this.sitesLoaded) {
        try {
          this.sites.set(await this.api.get<SiteOption[]>('/sites', { status: 'active' }));
        } catch (e) {
          // without sites.view the principal's own sites are the choices
          if ((e as ApiError).status !== 403) throw e;
          this.sites.set(this.session.me()?.sites ?? []);
        }
        this.sitesLoaded = true;
      }
      if (this.id) {
        const tm = await this.api.get<TeamDetail>(`/teams/${this.id}`);
        this.team.set(tm);
        this.name = tm.name;
        this.description = tm.description ?? '';
        this.siteId = tm.siteId ?? '';
        if (!this.choicesLoaded) {
          if (this.session.can('users.view')) {
            const page = await this.api.get<Page<UserListItem>>('/users', { pageSize: 100, status: 'active' });
            this.people.set(page.items.map((u) => ({ id: u.id, fullName: u.fullName })));
          }
          if (this.session.can('users.administer') && this.session.can('roles.view')) {
            this.roles.set(await this.api.get<RoleListItem[]>('/roles', { status: 'active' }));
          }
          this.choicesLoaded = true;
        }
      }
      this.ready.set(true);
    } catch (e) {
      const ex = e as ApiError;
      if (ex.status === 404) this.notFound.set(true);
      else this.error.set(ex);
    }
  }

  async reload(): Promise<void> {
    this.conflict.set(false);
    this.err.set({});
    await this.load();
  }

  async save(overwrite: boolean): Promise<void> {
    const e: Record<string, string> = {};
    if (!this.name.trim()) e['name'] = idn.teams.nameRequired;
    if (!this.siteId) e['siteId'] = idn.teams.siteRequired;
    this.err.set(e);
    if (Object.keys(e).length) {
      focusSoon('tm-summary');
      return;
    }
    this.busy.set(true);
    this.error.set(null);
    try {
      let rowVersion = this.team()?.rowVersion ?? null;
      if (overwrite && this.id) rowVersion = (await this.api.get<TeamDetail>(`/teams/${this.id}`)).rowVersion;
      const body = { name: this.name.trim(), description: this.description.trim() || null, siteId: this.siteId, rowVersion };
      this.conflict.set(false);
      if (this.id) {
        await this.api.put(`/teams/${this.id}`, body);
        this.saved.saved(fmt(idn.ux.teamSaved, { name: body.name }));
        await this.load();
      } else {
        const r = await this.api.post<{ id: string }>('/teams', body);
        this.saved.saved(fmt(idn.ux.teamSaved, { name: body.name }));
        await this.router.navigate(['/admin/teams', r.id]);
      }
    } catch (x) {
      const ex = x as ApiError;
      if (ex.status === 412) {
        this.conflict.set(true);
        focusSoon('ww-conflict');
      } else if (ex.kind === 'validation') {
        this.err.set(ex.fieldErrors());
        focusSoon('tm-summary');
      } else this.error.set(ex);
    } finally {
      this.busy.set(false);
    }
  }

  async retire(tm: TeamDetail): Promise<void> {
    const reason = await confirmWith(this.dialog, { title: fmt(idn.teams.retireTitle, { name: tm.name }), body: idn.teams.retireBody, records: [tm.name], confirmLabel: idn.teams.retire, danger: true, reasonLabel: en.common.reason });
    if (typeof reason !== 'string') return;
    this.memberError.set(null);
    try {
      await this.api.post(`/teams/${tm.id}/retire`, { reason });
      await this.load();
    } catch (e) {
      this.memberError.set(e as ApiError);
    }
  }

  // Run 16 R5 (FX16-42): the advisory training warnings of the last team grant and the last join (kept across the reload of the team)
  readonly grantWarns = signal<TeamGrantWarning[]>([]);
  readonly grantMore = signal(0);
  readonly memberWarns = signal<TeamGrantWarning[]>([]);
  readonly r4g = rr4.grant;
  warnText = grantWarningText;
  moreText(n: number): string {
    return fmt(rr4.grant.more, { n });
  }

  async addMember(tm: TeamDetail): Promise<void> {
    this.memberError.set(null);
    if (!this.memberId) {
      this.memberErr.set(idn.teams.memberRequired);
      focusSoon('tm-add-member');
      return;
    }
    this.memberErr.set(null);
    const person = this.people().find((p) => p.id === this.memberId)?.fullName ?? '';
    try {
      this.memberWarns.set([]);
      const answer = await this.api.post<unknown>(`/teams/${tm.id}/members`, { userId: this.memberId });
      this.memberWarns.set(teamGrantWarnings(answer).items);
      this.memberId = '';
      this.saved.saved(fmt(idn.teams.memberAdded, { person }));
      await this.load();
    } catch (e) {
      const ex = e as ApiError;
      if (ex.kind === 'validation') {
        this.memberErr.set(ex.fieldErrors()['userId'] ?? Object.values(ex.fieldErrors())[0] ?? ex.message);
        focusSoon('tm-add-member');
      } else this.memberError.set(ex);
    }
  }

  async removeMember(tm: TeamDetail, m: TeamMember): Promise<void> {
    const ok = await confirmWith(this.dialog, {
      title: fmt(idn.teams.removeTitle, { person: m.fullName, team: tm.name }), body: fmt(idn.teams.removeBody, { person: m.fullName }),
      records: [m.fullName], confirmLabel: idn.teams.removeMember, danger: true,
    });
    if (ok !== true) return;
    this.memberError.set(null);
    try {
      await this.api.post(`/teams/${tm.id}/members/${m.id}/remove`);
      this.saved.saved(fmt(idn.teams.memberRemoved, { person: m.fullName }));
      await this.load();
    } catch (e) {
      this.memberError.set(e as ApiError);
    }
  }

  flipSite(id: string): void {
    const next = new Set(this.roleSites());
    if (next.has(id)) next.delete(id);
    else next.add(id);
    this.roleSites.set(next);
  }

  async assignRole(tm: TeamDetail): Promise<void> {
    const e: Record<string, string> = {};
    if (!this.roleId) e['roleId'] = idn.teams.roleRequired;
    if (!this.roleAllSites && this.roleSites().size === 0) e['siteIds'] = idn.teams.sitesRequired;
    if (!this.roleReason.trim()) e['reason'] = idn.teams.grantReasonRequired;
    this.roleErr.set(e);
    this.roleError.set(null);
    if (Object.keys(e).length) {
      focusSoon(e['roleId'] ? 'tm-role' : e['siteIds'] ? 'tm-role-all' : 'tm-role-reason');
      return;
    }
    const role = this.roles().find((r) => r.id === this.roleId)?.name ?? '';
    try {
      this.grantWarns.set([]);
      this.grantMore.set(0);
      const answer = await this.api.post<unknown>(`/teams/${tm.id}/roles`, { roleId: this.roleId, allSites: this.roleAllSites, siteIds: this.roleAllSites ? [] : [...this.roleSites()], reason: this.roleReason.trim() });
      this.roleId = '';
      this.roleReason = '';
      this.roleAllSites = true;
      this.roleSites.set(new Set());
      const warned = teamGrantWarnings(answer);
      this.grantWarns.set(warned.items);
      this.grantMore.set(warned.more);
      this.saved.saved(fmt(idn.ux.roleGranted, { role, team: tm.name }));
      await this.load();
    } catch (x) {
      const ex = x as ApiError;
      if (ex.kind === 'validation') this.roleErr.set(ex.fieldErrors());
      else this.roleError.set(ex);
    }
  }

  async revokeRole(tm: TeamDetail, g: TeamRole): Promise<void> {
    const reason = await confirmWith(this.dialog, {
      title: fmt(idn.teams.revokeRoleTitle, { role: g.roleName, team: tm.name }), body: idn.teams.revokeRoleBody, records: [`${tm.name}: ${g.roleName}`],
      confirmLabel: idn.teams.revokeRole, danger: true, reasonLabel: en.common.reason,
    });
    if (typeof reason !== 'string') return;
    this.roleError.set(null);
    try {
      await this.api.post(`/teams/${tm.id}/roles/${g.id}/revoke`, { reason });
      await this.load();
    } catch (e) {
      this.roleError.set(e as ApiError);
    }
  }
}
