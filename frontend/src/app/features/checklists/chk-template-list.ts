import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { chk } from '../../core/strings/checklists';
import { StateBanner } from '../../shell/ui';
import { StatusBadge, Tone } from '../../shell/table/status-badge';
import { MainAction } from '../../shell/table/main-action';
import { CHK_TEMPLATE_FILTER_FORM } from './form-keys';
import { TemplateListItem, browserZone, itemsOf, zonedTime } from './models';
import { ChkWorkOrderTemplates } from './chk-wo-templates';
import { ChkPermitTemplates } from './chk-permit-templates';

type Tab = 'checklists' | 'wot' | 'permits';
const TABS: readonly Tab[] = ['checklists', 'wot', 'permits'];

/**
 * scr-chk-template-list (/checklists/templates; WOM-13, WOM-01, spec 13): tabs Checklists, Work order templates and Permits
 * (contract R4a). Checklists: search and status filter (server: q, status), name, kind, version (with an open draft),
 * steps, status, updated; the row opens the editor. Add template opens a new draft (checklists.create). The other two tabs
 * load only when opened (the permit list needs checklists.administer to change).
 */
@Component({
  selector: 'ww-chk-template-list',
  imports: [RouterLink, StateBanner, StatusBadge, MainAction, ChkWorkOrderTemplates, ChkPermitTemplates],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    :host{display:block;min-width:0}
    .ww-chk-tabs{display:flex;flex-wrap:wrap;border-bottom:1px solid var(--ww-border);margin-bottom:var(--ww-s4)}
    .ww-chk-tabs button{all:unset;box-sizing:border-box;display:inline-flex;align-items:center;min-height:44px;padding:0 var(--ww-s4);color:var(--ww-ink);cursor:pointer;border-bottom:3px solid transparent}
    .ww-chk-tabs button[aria-selected="true"]{color:var(--ww-brand-dark);font-weight:600;border-bottom-color:var(--ww-brand-dark)}
    .ww-chk-tabs button:focus-visible{outline:2px solid var(--ww-focus);outline-offset:-2px}
    td{overflow-wrap:anywhere}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/work-orders">{{ s.crumbWo }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      <ww-main-action [label]="s.add" [link]="canCreate ? '/checklists/templates/new' : null" [disabledReason]="canCreate ? '' : s.addWhy" />
    </div>
    @if (!canCreate && !canEdit) { <p><span class="ww-chip ww-chip--info">{{ s.readOnly }}</span></p> }
    @if (canAdminister) { <p><a class="ww-rec" routerLink="/checklists/limit-sets">Limit sets</a></p> }
    <div class="ww-chk-tabs" role="tablist" [attr.aria-label]="s.tabs">
      @for (t of tabs; track t) {
        <button type="button" role="tab" [id]="'chk-tab-' + t" aria-controls="chk-panel" [attr.aria-selected]="tab() === t" [attr.tabindex]="tab() === t ? 0 : -1"
          (click)="choose(t)" (keydown)="tabKey($event)">{{ tabLabel(t) }}</button>
      }
    </div>
    <div id="chk-panel" role="tabpanel" [attr.aria-labelledby]="'chk-tab-' + tab()">
      @if (tab() === 'checklists') {
        <form class="ww-filters" role="search" [attr.data-ww-form]="filterKey" [attr.aria-label]="s.filterLabel" (submit)="$event.preventDefault(); apply()">
          <div class="ww-field ww-search"><label for="chq">{{ s.search }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" id="chq" name="chq" type="search" maxlength="200" [value]="q()" (input)="q.set($any($event.target).value)" /></div>
          <div class="ww-field"><label for="chs">{{ s.status }} <span class="ww-req">{{ c.opt }}</span></label>
            <select class="ww-select" id="chs" name="chs" (change)="status.set($any($event.target).value)">
              <option value="" [selected]="!status()">{{ s.any }}</option>
              <option value="draft" [selected]="status() === 'draft'">{{ s.statusDraft }}</option>
              <option value="published" [selected]="status() === 'published'">{{ s.statusPublished }}</option>
              <option value="withdrawn" [selected]="status() === 'withdrawn'">{{ s.statusWithdrawn }}</option>
            </select></div>
          <button class="ww-btn" type="submit">{{ s.apply }}</button>
        </form>
        @if (loadError(); as e) {
          @if (e.kind === 'denied') {
            <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
              <div><h2>{{ s.deniedTitle }}</h2><p>{{ s.deniedBody }}</p></div></div>
          } @else { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
        } @else if (loading()) {
          <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ s.loading }}</div></div>
        } @else if (!rows().length) {
          @if (filtered()) {
            <div class="ww-empty"><h2>{{ s.noResults }}</h2><p>{{ s.noResultsBody }}</p>
              <div class="ww-actions ww-empty-actions"><button type="button" class="ww-btn" (click)="clear()">{{ s.clear }}</button></div></div>
          } @else {
            <div class="ww-empty"><h2>{{ s.empty }}</h2><p>{{ s.emptyBody }}</p>
              @if (canCreate) { <div class="ww-actions ww-empty-actions"><a class="ww-btn ww-btn--primary" routerLink="/checklists/templates/new">{{ s.add }}</a></div> }</div>
          }
        } @else {
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
            <thead><tr><th scope="col">{{ s.name }}</th><th scope="col">{{ s.kind }}</th><th scope="col">{{ s.version }}</th><th scope="col">{{ s.attached }}</th>
              <th scope="col">{{ s.statusCol }}</th><th scope="col">{{ s.lastPublished }}</th><th scope="col"><span class="ww-sr">{{ c.actions }}</span></th></tr></thead>
            <tbody>@for (r of rows(); track r.id) {
              <tr><td><a class="ww-rec" [routerLink]="['/checklists/templates', r.id]">{{ r.name }}</a></td><td>{{ kindText(r.kind) }}</td><td>{{ versionText(r) }}</td>
                <td>{{ attachedText(r) }}</td><td><ww-status-badge [label]="statusText(r)" [tone]="statusTone(r)" /></td><td>{{ time(r.lastPublishedAt) }}</td>
                <td><a class="ww-btn ww-btn-sm" [routerLink]="['/checklists/templates', r.id]" [attr.aria-label]="openName(r)">{{ actionText(r) }}</a></td></tr>
            }</tbody></table></div>
          <p class="ww-hint">{{ countText() }} {{ zoneText }}</p>
        }
      } @else if (tab() === 'wot') {
        <ww-chk-wo-templates />
      } @else {
        <ww-chk-permit-templates />
      }
    </div>
  `,
})
export class ChecklistTemplateListPage implements OnInit {
  readonly s = chk.list;
  readonly c = chk.common;
  readonly tabs = TABS;
  readonly filterKey = CHK_TEMPLATE_FILTER_FORM;
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  readonly canCreate = this.session.can('checklists.create');
  readonly canEdit = this.session.can('checklists.edit');
  /** Run 9 R6 (PEN-44): the limit sets page (checklists.administer), reached from here (no menu item: the initial bundle has no room). */
  readonly canAdminister = this.session.can('checklists.administer');
  private readonly zone = browserZone();
  readonly zoneText = fmt(chk.common.zone, { zone: this.zone });

  readonly tab = signal<Tab>('checklists');
  readonly q = signal('');
  readonly status = signal('');
  readonly applied = signal<{ q: string; status: string }>({ q: '', status: '' });
  readonly rows = signal<TemplateListItem[]>([]);
  readonly loading = signal(true);
  readonly loadError = signal<ApiError | null>(null);
  readonly filtered = computed(() => !!this.applied().q || !!this.applied().status);

  tabLabel = (t: Tab) => ({ checklists: this.s.tabChecklists, wot: this.s.tabWot, permits: this.s.tabPermits })[t];
  kindText = (k: string) => chk.kind[k] ?? k;
  time = (iso: string | null | undefined) => zonedTime(iso, this.zone).slice(0, 10);
  openName = (r: TemplateListItem) => fmt(this.s.openName, { name: r.name });
  countText = () => fmt(this.s.count, { n: this.rows().length });
  attachedText = (r: TemplateListItem) => (r.attachments?.length ? r.attachments.map((x) => x.targetLabel ?? x.targetName ?? '').filter((x) => !!x).join(', ') : this.c.dash);

  ngOnInit(): void {
    const t = this.route.snapshot.queryParamMap.get('tab');
    if (t === 'wot' || t === 'permits') this.tab.set(t);
    void this.load();
  }

  versionText(r: TemplateListItem): string {
    if (r.currentVersionNo && r.hasDraft) return fmt(this.s.versionWithDraft, { v: r.currentVersionNo });
    return r.currentVersionNo ? fmt(this.s.versionOnly, { v: r.currentVersionNo }) : r.hasDraft ? this.s.statusDraft : this.c.dash;
  }

  private state(r: TemplateListItem): 'withdrawn' | 'draft' | 'published' {
    if (r.status === 'withdrawn') return 'withdrawn';
    return r.currentVersionNo ? 'published' : 'draft';
  }

  statusText(r: TemplateListItem): string {
    return { withdrawn: this.s.statusWithdrawn, draft: this.s.statusDraft, published: this.s.statusPublished }[this.state(r)];
  }

  statusTone(r: TemplateListItem): Tone {
    return ({ withdrawn: 'neutral', draft: 'warning', published: 'success' } as const)[this.state(r)];
  }

  actionText(r: TemplateListItem): string {
    if (!this.canEdit || r.status === 'withdrawn') return this.s.view;
    return r.hasDraft ? this.s.editDraft : this.s.newVersion;
  }

  choose(t: Tab): void {
    if (t === this.tab()) return;
    this.tab.set(t);
    void this.router.navigate([], { queryParams: { tab: t === 'checklists' ? null : t }, replaceUrl: true });
    if (t === 'checklists') void this.load();
  }

  /** Arrow keys move between the tabs (tabs pattern). */
  tabKey(e: KeyboardEvent): void {
    const i = TABS.indexOf(this.tab());
    let next = i;
    if (e.key === 'ArrowRight') next = (i + 1) % TABS.length;
    else if (e.key === 'ArrowLeft') next = (i + TABS.length - 1) % TABS.length;
    else if (e.key === 'Home') next = 0;
    else if (e.key === 'End') next = TABS.length - 1;
    else return;
    e.preventDefault();
    this.choose(TABS[next]);
    setTimeout(() => document.getElementById(`chk-tab-${TABS[next]}`)?.focus());
  }

  apply(): void {
    this.applied.set({ q: this.q().trim(), status: this.status() });
    void this.load();
  }

  clear(): void {
    this.q.set('');
    this.status.set('');
    this.apply();
  }

  async load(): Promise<void> {
    this.loading.set(true);
    this.loadError.set(null);
    try {
      const a = this.applied();
      // the server filters on the template status (active, withdrawn); Draft and Published are the shown state, filtered here
      const body = await this.api.get<unknown>('/checklists/templates', { q: a.q || null, status: a.status === 'withdrawn' ? 'withdrawn' : null, pageSize: 200 });
      const all = itemsOf<TemplateListItem>(body).filter((r) => !a.status || this.state(r) === a.status);
      this.rows.set([...all].sort((x, y) => x.name.localeCompare(y.name)));
    } catch (x) {
      this.loadError.set(x as ApiError);
    } finally {
      this.loading.set(false);
    }
  }
}
