import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { MatDialog } from '@angular/material/dialog';
import { firstValueFrom } from 'rxjs';
import { Api, ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { en, fmt } from '../../core/i18n';
import { cfg } from '../../core/strings/config';
import { ConfirmData, ConfirmDialog, StateBanner } from '../../shell/ui';
import { SortHeader, SortState } from '../../shell/table/sort';
import { ListFoot } from '../../shell/table/list-foot';
import { EmptyState } from '../../shell/table/empty-state';
import { FilterChip, FilterChips } from '../../shell/table/filter-chips';
import { SavedFilters } from '../../shell/table/saved-filters';
import { MainAction } from '../../shell/table/main-action';
import { StatusBadge } from '../../shell/table/status-badge';
import { Saved } from '../../shell/feedback';
import { DirtyTracker } from '../../shell/dirty';
import { Pager, slice, whenIn } from '../records/common';
import { CalendarException, CalendarView, FormErrors, PatternDay, SiteRow, SiteView, orNull, routeError, siteName, zoneAbbr } from './common';

// ---------- site form ----------

export interface SiteDraft {
  name: string;
  shortCode: string;
  addressLine1: string;
  addressLine2: string;
  city: string;
  region: string;
  postalCode: string;
  country: string;
  coordinates: string;
  timeZone: string;
  contactName: string;
  contactDetails: string;
}

export function emptySite(): SiteDraft {
  return { name: '', shortCode: '', addressLine1: '', addressLine2: '', city: '', region: '', postalCode: '', country: 'US', coordinates: '', timeZone: '', contactName: '', contactDetails: '' };
}

export function siteDraft(s: SiteView): SiteDraft {
  return {
    name: s.name, shortCode: s.shortCode ?? '', addressLine1: s.addressLine1 ?? '', addressLine2: s.addressLine2 ?? '', city: s.city ?? '', region: s.region ?? '',
    postalCode: s.postalCode ?? '', country: s.country ?? '', coordinates: s.latitude !== null && s.longitude !== null ? `${s.latitude}, ${s.longitude}` : '',
    timeZone: s.timeZone, contactName: s.contactName ?? '', contactDetails: s.contactDetails ?? '',
  };
}

/** "latitude, longitude" as two numbers; null when blank; undefined when not valid. */
export function parseCoordinates(value: string): { latitude: number; longitude: number } | null | undefined {
  const v = value.trim();
  if (!v) return null;
  const m = /^(-?\d+(?:\.\d+)?)\s*[, ]\s*(-?\d+(?:\.\d+)?)$/.exec(v);
  if (!m) return undefined;
  const latitude = Number(m[1]);
  const longitude = Number(m[2]);
  return Math.abs(latitude) <= 90 && Math.abs(longitude) <= 180 ? { latitude, longitude } : undefined;
}

export function validateSite(d: SiteDraft): Record<string, string> {
  const e: Record<string, string> = {};
  if (!d.name.trim()) e['name'] = cfg.siteForm.nameRequired;
  else if (d.name.trim().length > 200) e['name'] = fmt(cfg.common.tooLong, { max: 200 });
  if (d.shortCode.trim().length > 40) e['shortCode'] = fmt(cfg.common.tooLong, { max: 40 });
  if (!d.addressLine1.trim()) e['addressLine1'] = cfg.siteForm.line1Required;
  if (!d.city.trim()) e['city'] = cfg.siteForm.cityRequired;
  if (!/^[A-Za-z]{2}$/.test(d.country.trim())) e['country'] = cfg.siteForm.countryInvalid;
  if (parseCoordinates(d.coordinates) === undefined) e['coordinates'] = cfg.siteForm.coordinatesInvalid;
  if (!d.timeZone) e['timeZone'] = cfg.siteForm.zoneRequired;
  return e;
}

export function siteBody(d: SiteDraft): Record<string, unknown> {
  const c = parseCoordinates(d.coordinates) ?? null;
  return {
    name: d.name.trim(), shortCode: orNull(d.shortCode), addressLine1: d.addressLine1.trim(), addressLine2: orNull(d.addressLine2), city: d.city.trim(),
    region: orNull(d.region), postalCode: orNull(d.postalCode), country: d.country.trim().toUpperCase(), timeZone: d.timeZone,
    contactName: orNull(d.contactName), contactDetails: orNull(d.contactDetails), latitude: c?.latitude ?? null, longitude: c?.longitude ?? null,
  };
}

/** Server keys that are shown at the coordinates box. */
function fieldErrorsOf(x: Record<string, string>): Record<string, string> {
  const out = { ...x };
  const coord = out['latitude'] ?? out['longitude'];
  if (coord && !out['coordinates']) out['coordinates'] = coord;
  return out;
}

/**
 * The site fields (add and overview share them). Values are edited in place on the draft object. Review fix round 1 F7: on edit
 * (<code>zoneSiteId</code> set) the time zone is read-only and links to the site time-zone screen (lazy route /sites/:siteId/time-zone), where a
 * change needs a reason; the form sends the zone unchanged, which the server accepts as no change.
 */
@Component({
  selector: 'ww-site-fields',
  imports: [FormsModule, RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @let d = draft();
    @let e = errors();
    <div class="ww-grid2">
      <div class="ww-field" [class.is-invalid]="e['name']"><label for="sn">{{ s.name }} <span class="ww-req">{{ req }}</span></label>
        <input class="ww-input" id="sn" type="text" maxlength="200" [(ngModel)]="d.name" [ngModelOptions]="{ standalone: true }" [disabled]="disabled()" [attr.aria-invalid]="!!e['name']" aria-describedby="sn-e" />
        @if (e['name']) { <span class="ww-error" id="sn-e">{{ e['name'] }}</span> }</div>
      <div class="ww-field" [class.is-invalid]="e['shortCode']"><label for="ss">{{ s.shortCode }} <span class="ww-req">{{ opt }}</span></label>
        <input class="ww-input" id="ss" type="text" maxlength="40" [(ngModel)]="d.shortCode" [ngModelOptions]="{ standalone: true }" [disabled]="disabled()" aria-describedby="ss-h ss-e" />
        <span class="ww-hint" id="ss-h">{{ s.shortCodeHint }}</span>
        @if (e['shortCode']) { <span class="ww-error" id="ss-e">{{ e['shortCode'] }}</span> }</div>
    </div>
    <fieldset class="ww-fieldset"><legend>{{ s.address }}</legend>
      <div class="ww-grid2">
        <div class="ww-field" [class.is-invalid]="e['addressLine1']"><label for="sa1">{{ s.line1 }} <span class="ww-req">{{ req }}</span></label>
          <input class="ww-input" id="sa1" type="text" autocomplete="address-line1" [(ngModel)]="d.addressLine1" [ngModelOptions]="{ standalone: true }" [disabled]="disabled()" [attr.aria-invalid]="!!e['addressLine1']" aria-describedby="sa1-e" />
          @if (e['addressLine1']) { <span class="ww-error" id="sa1-e">{{ e['addressLine1'] }}</span> }</div>
        <div class="ww-field" [class.is-invalid]="e['addressLine2']"><label for="sa2">{{ s.line2 }} <span class="ww-req">{{ opt }}</span></label>
          <input class="ww-input" id="sa2" type="text" autocomplete="address-line2" [(ngModel)]="d.addressLine2" [ngModelOptions]="{ standalone: true }" [disabled]="disabled()" aria-describedby="sa2-e" />
          @if (e['addressLine2']) { <span class="ww-error" id="sa2-e">{{ e['addressLine2'] }}</span> }</div>
        <div class="ww-field" [class.is-invalid]="e['city']"><label for="sci">{{ s.city }} <span class="ww-req">{{ req }}</span></label>
          <input class="ww-input" id="sci" type="text" autocomplete="address-level2" [(ngModel)]="d.city" [ngModelOptions]="{ standalone: true }" [disabled]="disabled()" [attr.aria-invalid]="!!e['city']" aria-describedby="sci-e" />
          @if (e['city']) { <span class="ww-error" id="sci-e">{{ e['city'] }}</span> }</div>
        <div class="ww-field" [class.is-invalid]="e['region']"><label for="sr">{{ s.region }} <span class="ww-req">{{ opt }}</span></label>
          <input class="ww-input" id="sr" type="text" autocomplete="address-level1" [(ngModel)]="d.region" [ngModelOptions]="{ standalone: true }" [disabled]="disabled()" aria-describedby="sr-e" />
          @if (e['region']) { <span class="ww-error" id="sr-e">{{ e['region'] }}</span> }</div>
        <div class="ww-field" [class.is-invalid]="e['postalCode']"><label for="sp">{{ s.postal }} <span class="ww-req">{{ opt }}</span></label>
          <input class="ww-input" id="sp" type="text" autocomplete="postal-code" [(ngModel)]="d.postalCode" [ngModelOptions]="{ standalone: true }" [disabled]="disabled()" aria-describedby="sp-e" />
          @if (e['postalCode']) { <span class="ww-error" id="sp-e">{{ e['postalCode'] }}</span> }</div>
        <div class="ww-field" [class.is-invalid]="e['country']"><label for="sco">{{ s.country }} <span class="ww-req">{{ req }}</span></label>
          <input class="ww-input" id="sco" type="text" maxlength="2" autocomplete="country" [(ngModel)]="d.country" [ngModelOptions]="{ standalone: true }" [disabled]="disabled()" [attr.aria-invalid]="!!e['country']" aria-describedby="sco-h sco-e" />
          <span class="ww-hint" id="sco-h">{{ s.countryHint }}</span>
          @if (e['country']) { <span class="ww-error" id="sco-e">{{ e['country'] }}</span> }</div>
      </div>
    </fieldset>
    <div class="ww-grid2">
      <div class="ww-field" [class.is-invalid]="e['coordinates']"><label for="sc">{{ s.coordinates }} <span class="ww-req">{{ opt }}</span></label>
        <input class="ww-input" id="sc" type="text" [(ngModel)]="d.coordinates" [ngModelOptions]="{ standalone: true }" [disabled]="disabled()" [attr.aria-invalid]="!!e['coordinates']" aria-describedby="sc-h sc-e" />
        <span class="ww-hint" id="sc-h">{{ s.coordinatesHint }}</span>
        @if (e['coordinates']) { <span class="ww-error" id="sc-e">{{ e['coordinates'] }}</span> }</div>
      @if (zoneSiteId(); as siteId) {
        <div class="ww-field" [class.is-invalid]="e['timeZone']"><label for="tz">{{ s.timeZone }}</label>
          <input class="ww-input" id="tz" type="text" readonly [value]="d.timeZone" aria-describedby="tz-h tz-e" />
          <span class="ww-hint" id="tz-h">{{ s.zoneOnEdit }} <a [routerLink]="['/sites', siteId, 'time-zone']" data-testid="zone-change-link">{{ s.zoneChangeLink }}</a></span>
          @if (e['timeZone']) { <span class="ww-error" id="tz-e">{{ e['timeZone'] }}</span> }</div>
      } @else {
        <div class="ww-field" [class.is-invalid]="e['timeZone']"><label for="tz">{{ s.timeZone }} <span class="ww-req">{{ req }}</span></label>
          <select class="ww-select" id="tz" [(ngModel)]="d.timeZone" [ngModelOptions]="{ standalone: true }" [disabled]="disabled()" [attr.aria-invalid]="!!e['timeZone']" aria-describedby="tz-e">
            <option value="">{{ s.chooseZone }}</option>
            @for (z of zones(); track z) { <option [value]="z">{{ z }}</option> }
          </select>
          @if (e['timeZone']) { <span class="ww-error" id="tz-e">{{ e['timeZone'] }}</span> }</div>
      }
      <div class="ww-field" [class.is-invalid]="e['contactName']"><label for="cn">{{ s.contactName }} <span class="ww-req">{{ opt }}</span></label>
        <input class="ww-input" id="cn" type="text" [(ngModel)]="d.contactName" [ngModelOptions]="{ standalone: true }" [disabled]="disabled()" aria-describedby="cn-e" />
        @if (e['contactName']) { <span class="ww-error" id="cn-e">{{ e['contactName'] }}</span> }</div>
      <div class="ww-field" [class.is-invalid]="e['contactDetails']"><label for="cd">{{ s.contactDetails }} <span class="ww-req">{{ opt }}</span></label>
        <input class="ww-input" id="cd" type="text" [(ngModel)]="d.contactDetails" [ngModelOptions]="{ standalone: true }" [disabled]="disabled()" aria-describedby="cd-e" />
        @if (e['contactDetails']) { <span class="ww-error" id="cd-e">{{ e['contactDetails'] }}</span> }</div>
    </div>
  `,
})
export class SiteFields {
  readonly s = cfg.siteForm;
  readonly req = en.common.required;
  readonly opt = en.common.optional;
  readonly draft = input.required<SiteDraft>();
  readonly errors = input<Record<string, string>>({});
  readonly disabled = input(false);
  readonly zones = input<string[]>([]);
  /** F7: the id of the site being edited; when set the zone is read-only with a link to its time-zone screen. */
  readonly zoneSiteId = input<string | null>(null);
}

// ---------- scr-plt-site-list ----------

/** scr-plt-site-list (SCR-PLT-001): sites in the user's scope; closed, never deleted. */
@Component({
  selector: 'ww-site-list',
  imports: [FormsModule, RouterLink, StateBanner, Pager, StatusBadge, SortHeader, ListFoot, EmptyState, FilterChips, SavedFilters, MainAction],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/admin/sites">{{ c.nav.admin }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1>{{ s.title }}</h1><p class="ww-sub">{{ s.intro }} @if (!canCreate && !canClose) { <span class="ww-chip ww-chip--neutral">{{ readOnly }}</span> }</p></div>
      <ww-main-action [label]="s.add" link="/admin/sites/new" [disabledReason]="canCreate ? '' : u.sitesReadOnly" />
    </div>
    <ww-state [error]="actionError()" [what]="s.what" (retry)="load()" />
    <ww-state [error]="error()" [what]="s.what" [whatData]="s.whatData" [unavailableTitle]="s.unavailableTitle" [unavailableBody]="s.unavailableBody" (retry)="load()" />
    @if (!error()) {
      <form class="ww-filters" role="search" [attr.aria-label]="s.filterLabel" (ngSubmit)="apply()">
        <div class="ww-field ww-search"><label for="q">{{ s.search }} <span class="ww-req">{{ opt }}</span></label><input class="ww-input" id="q" name="q" type="search" [(ngModel)]="search" /></div>
        <div class="ww-field"><label for="st">{{ s.status }}</label>
          <select class="ww-select" id="st" name="st" [(ngModel)]="status"><option value="active">{{ s.open }}</option><option value="closed">{{ s.closed }}</option><option value="">{{ s.any }}</option></select></div>
        <button class="ww-btn" type="submit">{{ applyLabel }}</button>
        <ww-saved-filters listId="sites" [current]="applied()" (apply)="applySaved($event)" />
      </form>
      <ww-filter-chips [chips]="chips()" (remove)="removeChip($event)" (clearAll)="clear()" />
    }
    @if (loading()) {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ loadingText }}</div></div>
    } @else if (sites(); as all) {
      @if (all.length === 0 && !filtered()) {
        @if (canCreate) {
          <ww-empty-state [title]="s.empty" [body]="s.emptyBody"><a class="ww-btn ww-btn--primary" routerLink="/admin/sites/new">{{ s.add }}</a></ww-empty-state>
        } @else {
          <ww-empty-state [title]="s.noScope" [body]="s.noScopeBody" />
        }
      } @else if (all.length === 0) {
        <ww-empty-state [title]="s.noResults" [body]="s.noResultsBody"><button type="button" class="ww-btn" (click)="clear()">{{ clearLabel }}</button></ww-empty-state>
      } @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
          <caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th wwSort="name" [state]="sort" [label]="s.name"></th><th wwSort="address" [state]="sort" [label]="s.address"></th><th wwSort="timeZone" [state]="sort" [label]="s.timeZone"></th><th wwSort="status" [state]="sort" [label]="s.status"></th><th scope="col">{{ s.actions }}</th></tr></thead>
          <tbody>@for (r of pageRows(); track r.id) {
            <tr><td><a class="ww-rec" [routerLink]="['/admin/sites', r.id]">{{ label(r) }}</a></td><td>{{ address(r) }}</td><td>{{ r.timeZone }}</td>
              <td><ww-status-badge [label]="r.status === 'active' ? s.open : s.closed" [tone]="r.status === 'active' ? 'success' : 'neutral'" /></td>
              <td class="ww-rowact"><a class="ww-btn ww-btn-sm" [routerLink]="['/admin/sites', r.id]" [attr.aria-label]="openLabel(r)">{{ s.openSite }}</a>
                @if (canClose) {
                  @if (r.status === 'active') { <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" (click)="setOpen(r, false)">{{ s.close }}</button> }
                  @else { <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" (click)="setOpen(r, true)">{{ s.reopen }}</button> }
                }</td></tr>
          }</tbody>
        </table></div>
        <ww-list-foot [shown]="pageRows().length" [total]="all.length" [noun]="u.nouns['sites']" [filtered]="filtered()" [showZone]="false">
          <ww-pager [total]="all.length" [(page)]="pageNo" />
        </ww-list-foot>
      }
    }
  `,
})
export class SiteListPage implements OnInit {
  readonly c = cfg;
  readonly s = cfg.sites;
  readonly opt = en.common.optional;
  readonly applyLabel = en.common.apply;
  readonly clearLabel = en.common.clear;
  readonly readOnly = en.common.readOnly;
  readonly loadingText = fmt(cfg.common.loadingWhat, { what: cfg.sites.title.toLowerCase() });
  readonly session = inject(Session);
  private readonly api = inject(Api);
  private readonly dialog = inject(MatDialog);
  readonly canCreate = this.session.can('sites.create');
  readonly canClose = this.session.can('sites.close');
  readonly sites = signal<SiteRow[] | null>(null);
  readonly loading = signal(true);
  readonly busy = signal(false);
  readonly error = signal<ApiError | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  private readonly saved = inject(Saved);
  readonly filtered = signal(false);
  readonly pageNo = signal(1);
  readonly u = cfg.ux;
  readonly sort = new SortState('name');
  /** Sorted before paging, so the order survives paging (rule 9.3). */
  readonly pageRows = computed(() => slice(this.sort.apply(this.sites() ?? [], {
    name: (r) => siteName(r), address: (r) => this.address(r), timeZone: (r) => r.timeZone, status: (r) => (r.status === 'active' ? cfg.sites.open : cfg.sites.closed),
  }), this.pageNo()));
  readonly applied = signal<Record<string, string>>({ search: '', status: 'active' });
  readonly chips = computed<FilterChip[]>(() => {
    const a = this.applied();
    const c: FilterChip[] = [];
    if (a['search']) c.push({ key: 'search', label: fmt(cfg.ux.chip, { label: cfg.sites.search, value: a['search'] }) });
    if (a['status'] !== 'active') c.push({ key: 'status', label: fmt(cfg.ux.chip, { label: cfg.sites.status, value: a['status'] === 'closed' ? cfg.sites.closed : cfg.sites.any }) });
    return c;
  });
  search = '';
  status = 'active';
  label = siteName;
  address = (r: SiteRow) => (r.addressLine1 ? fmt(cfg.sites.addressText, { line1: r.addressLine1, city: r.city ?? '' }) : r.city ?? cfg.common.dash);
  openLabel = (r: SiteRow) => `${cfg.sites.openSite}: ${siteName(r)}`;

  ngOnInit(): void {
    void this.load();
  }

  apply(): void {
    this.filtered.set(!!this.search.trim() || this.status !== 'active');
    this.applied.set({ search: this.search.trim(), status: this.status });
    this.pageNo.set(1);
    void this.load();
  }

  clear(): void {
    this.search = '';
    this.status = 'active';
    this.apply();
  }

  applySaved(f: Record<string, string>): void {
    this.search = f['search'] ?? '';
    this.status = f['status'] ?? 'active';
    this.apply();
  }

  /** Removing the status chip returns to the default (open sites). */
  removeChip(key: string): void {
    if (key === 'search') this.search = '';
    if (key === 'status') this.status = 'active';
    this.apply();
  }

  async load(): Promise<void> {
    this.loading.set(true);
    this.error.set(null);
    try {
      const a = this.applied();
      this.sites.set(await this.api.get<SiteRow[]>('/sites', { status: a['status'], search: a['search'] }));
    } catch (x) {
      this.error.set(x as ApiError);
      this.sites.set(null);
    } finally {
      this.loading.set(false);
    }
  }

  async setOpen(r: SiteRow, open: boolean): Promise<void> {
    const name = siteName(r);
    const data: ConfirmData = {
      title: fmt(open ? cfg.sites.reopenTitle : cfg.sites.closeTitle, { site: name }), body: open ? cfg.sites.reopenBody : cfg.sites.closeBody,
      records: [name], confirmLabel: open ? cfg.sites.reopen : cfg.sites.close, danger: !open, reasonLabel: cfg.common.reasonForChange,
    };
    const reason = await firstValueFrom(this.dialog.open(ConfirmDialog, { data, width: '520px' }).afterClosed());
    if (typeof reason !== 'string' || !reason.trim()) return;
    this.busy.set(true);
    this.actionError.set(null);
    try {
      const site = await this.api.get<SiteView>(`/sites/${r.id}`);
      await this.api.post(`/sites/${r.id}/${open ? 'reopen' : 'close'}`, { reason: reason.trim(), rowVersion: site.rowVersion });
      this.saved.saved(open ? cfg.sites.reopenedNotice : cfg.sites.closedNotice);
      await this.load();
    } catch (x) {
      this.actionError.set(x as ApiError);
    } finally {
      this.busy.set(false);
    }
  }
}

// ---------- scr-plt-site-add ----------

/** scr-plt-site-add (SCR-PLT-002): creates the site and its root location node. */
@Component({
  selector: 'ww-site-add',
  imports: [RouterLink, StateBanner, SiteFields],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/admin/sites">{{ c.nav.admin }}</a></li><li><a routerLink="/admin/sites">{{ c.sites.title }}</a></li><li aria-current="page">{{ s.addTitle }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1>{{ s.addTitle }}</h1><p class="ww-sub">{{ s.addIntro }}</p></div></div>
    @if (form.summary()) {
      <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
        <div><h2>{{ duplicate() ? s.duplicateTitle : form.summary() }}</h2><p>{{ duplicate() ? s.duplicateBody : c.common.fixBelow }}</p></div></div>
    }
    <ww-state [error]="actionError()" [what]="s.what" [retryable]="false" />
    <form data-ww-form="sites-save" class="ww-form ww-form--wide" (submit)="$event.preventDefault(); save()" novalidate>
      <ww-site-fields [draft]="draft" [errors]="form.err()" [zones]="zones()" />
      @if (busy()) { <div role="status" class="ww-card"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ s.saving }}</div></div> }
      <div class="ww-formfoot"><button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ s.save }}</button><a class="ww-btn" routerLink="/admin/sites">{{ c.common.cancel }}</a></div>
    </form>
  `,
})
export class SiteAddPage implements OnInit {
  readonly c = cfg;
  readonly s = cfg.siteForm;
  private readonly api = inject(Api);
  private readonly router = inject(Router);
  private readonly saved = inject(Saved);
  readonly zones = signal<string[]>([]);
  readonly busy = signal(false);
  readonly actionError = signal<ApiError | null>(null);
  readonly duplicate = signal(false);
  readonly form = new FormErrors();
  draft = emptySite();

  async ngOnInit(): Promise<void> {
    try {
      this.zones.set(await this.api.get<string[]>('/time-zones'));
    } catch (x) {
      this.actionError.set(x as ApiError);
    }
  }

  async save(): Promise<void> {
    this.duplicate.set(false);
    if (this.form.set(validateSite(this.draft))) {
      setTimeout(() => document.querySelector<HTMLElement>('.ww-field.is-invalid input, .ww-field.is-invalid select')?.focus());
      return;
    }
    this.busy.set(true);
    this.actionError.set(null);
    try {
      const r = await this.api.post<{ id: string }>('/sites', siteBody(this.draft));
      this.saved.saved(fmt(cfg.ux.siteSaved, { name: this.draft.name.trim() }));
      await this.router.navigate(['/admin/sites', r.id]);
    } catch (x) {
      if (x instanceof ApiError && x.kind === 'validation') {
        const errs = fieldErrorsOf(x.fieldErrors());
        this.form.set(errs);
        this.duplicate.set(Object.keys(errs).length === 1 && !!errs['name'] && /exists/i.test(errs['name']));
      } else routeError(x, this.form, this.actionError);
    } finally {
      this.busy.set(false);
    }
  }
}

// ---------- business calendar ----------

export interface DayDraft {
  weekday: number;
  working: boolean;
  start: string;
  end: string;
}

export function dayDrafts(pattern: PatternDay[]): DayDraft[] {
  return [0, 1, 2, 3, 4, 5, 6].map((w) => {
    const p = pattern.find((x) => x.weekday === w);
    return { weekday: w, working: !!p, start: p?.start ?? '', end: p?.end ?? '' };
  });
}

/** PLT-39 AC5: a working day needs both times and its end must be after its start. Keys are day{weekday}. */
export function validatePattern(days: DayDraft[]): Record<string, string> {
  const e: Record<string, string> = {};
  for (const d of days) {
    if (!d.working) continue;
    if (!d.start || !d.end) e[`day${d.weekday}`] = cfg.calendar.timesRequired;
    else if (d.end <= d.start) e[`day${d.weekday}`] = cfg.calendar.endAfterStart;
  }
  return e;
}

/** The pattern as table text, consecutive days with the same hours grouped (for example Mon-Fri 06:00-14:30). */
export function patternSummary(pattern: PatternDay[]): string[] {
  const sorted = [...pattern].sort((a, b) => a.weekday - b.weekday);
  const groups: { from: number; to: number; start: string; end: string }[] = [];
  for (const p of sorted) {
    const last = groups[groups.length - 1];
    if (last && last.to === p.weekday - 1 && last.start === p.start && last.end === p.end) last.to = p.weekday;
    else groups.push({ from: p.weekday, to: p.weekday, start: p.start, end: p.end });
  }
  const short = cfg.calendar.shortDays;
  return groups.map((g) => fmt(cfg.calendar.patternEntry, { days: g.from === g.to ? short[g.from] : `${short[g.from]}-${short[g.to]}`, start: g.start, end: g.end }));
}

export function exceptionEntry(x: CalendarException): string {
  let entry = x.kind === 'extra_working_day'
    ? fmt(cfg.calendar.extraEntry, { date: x.date, start: x.start ?? '', end: x.end ?? '' })
    : x.start && x.end ? fmt(cfg.calendar.closedHoursEntry, { date: x.date, start: x.start, end: x.end }) : fmt(cfg.calendar.closedEntry, { date: x.date });
  if (x.repeatsYearly) entry = fmt(cfg.calendar.yearly, { entry });
  return x.note ? fmt(cfg.calendar.withNote, { entry, note: x.note }) : entry;
}

export interface ExceptionDraft {
  date: string;
  kind: 'closed' | 'extra_working_day';
  start: string;
  end: string;
  repeatsYearly: boolean;
  note: string;
}

export function validateException(d: ExceptionDraft): Record<string, string> {
  const e: Record<string, string> = {};
  if (!d.date) e['date'] = cfg.calendar.dateRequired;
  const needTimes = d.kind === 'extra_working_day' || !!d.start || !!d.end;
  if (needTimes && (!d.start || !d.end)) e['end'] = cfg.calendar.timesRequired;
  else if (needTimes && d.end <= d.start) e['end'] = cfg.calendar.endAfterStart;
  return e;
}

const EMPTY_EXCEPTION: ExceptionDraft = { date: '', kind: 'closed', start: '', end: '', repeatsYearly: false, note: '' };

// ---------- scr-plt-site-detail ----------

export type SiteTab = 'overview' | 'calendar' | 'packs' | 'locations';

/** scr-plt-site-detail (SCR-PLT-003): overview, business calendar, links to pack switches and the location tree. */
@Component({
  selector: 'ww-site-detail',
  imports: [FormsModule, RouterLink, StateBanner, SiteFields, StatusBadge],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/admin/sites">{{ c.nav.admin }}</a></li><li><a routerLink="/admin/sites">{{ c.sites.title }}</a></li><li aria-current="page">{{ site()?.name ?? c.sites.title }}</li></ol></nav>
    @if (loadError(); as e) {
      @if (e.kind === 'not-found') {
        <div class="ww-empty"><h2>{{ notFound }}</h2><p>{{ s.notFoundBody }}</p><a class="ww-btn" routerLink="/admin/sites">{{ c.common.backToList }}</a></div>
      } @else {
        <ww-state [error]="e" [what]="s.what" [whatData]="s.whatData" [unavailableTitle]="s.unavailableTitle" [unavailableBody]="c.sites.unavailableBody" (retry)="load()" />
      }
    } @else if (site(); as v) {
      <div class="ww-pagehead">
        <div><h1>{{ title(v) }}</h1><p class="ww-sub">{{ s.intro }} @if (!canEdit) { <span class="ww-chip ww-chip--neutral">{{ readOnly }}</span> }</p></div>
      </div>
      @if (v.status === 'closed') {
        <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span><div><h2>{{ s.closedTitle }}</h2><p>{{ s.closedBody }}</p></div></div>
      } @else if (!canEdit) {
        <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span><div><h2>{{ c.common.readOnlyTitle }}</h2><p>{{ s.readOnlyBody }}</p></div></div>
      }
      @if (form.summary()) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ form.summary() }}</h2><p>{{ c.common.fixBelow }}</p></div></div> }
      <ww-state [error]="actionError()" [what]="s.what" (retry)="load()" />
      <nav class="ww-tabs" [attr.aria-label]="s.tabs">
        @for (t of tabs; track t.key) {
          <a [routerLink]="['/admin/sites', v.id]" [queryParams]="t.key === 'overview' ? {} : { tab: t.key }" [attr.aria-current]="tab() === t.key ? 'page' : null">{{ t.label }}</a>
        }
      </nav>
      @switch (tab()) {
        @case ('overview') {
          <form class="ww-form ww-form--wide" (submit)="$event.preventDefault(); save(v)" novalidate data-ww-form="site-overview">
            <ww-site-fields [draft]="draft" [errors]="form.err()" [zones]="zones()" [disabled]="locked()" [zoneSiteId]="v.id" />
            <p>{{ s.statusLabel }} <ww-status-badge [label]="v.status === 'active' ? c.sites.open : c.sites.closed" [tone]="v.status === 'active' ? 'success' : 'neutral'" />
              <span data-testid="zone-line">{{ zoneLine(v) }}</span></p>
            @if (v.updatedAt) { <p class="ww-asof" data-testid="updated-line">{{ updatedLine(v) }}</p> }
            @if (canEdit && v.status === 'active') { <div class="ww-formfoot"><button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ c.common.save }}</button><a class="ww-btn" routerLink="/admin/sites">{{ c.common.cancel }}</a></div> }
          </form>
          @if (canClose) {
            <p>@if (v.status === 'active') { <button type="button" class="ww-btn ww-btn--danger" [disabled]="busy()" (click)="setOpen(v, false)">{{ c.sites.close }}</button> }
              @else { <button type="button" class="ww-btn" [disabled]="busy()" (click)="setOpen(v, true)">{{ c.sites.reopen }}</button> }</p>
          }
        }
        @case ('calendar') {
          <ww-state [error]="calError()" [what]="s.what" [whatData]="k.whatData" [unavailableTitle]="k.unavailableTitle" (retry)="loadCalendar()" />
          @if (calendar(); as cal) {
            @if (canEditCalendar()) {
              <p class="ww-actions"><button type="button" class="ww-btn" (click)="openPattern(cal)">{{ k.setPattern }}</button><button type="button" class="ww-btn" (click)="openException(null)">{{ k.addException }}</button></p>
            }
            <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
              <caption class="ww-sr">{{ k.caption }}</caption>
              <thead><tr><th scope="col">{{ k.entry }}</th><th scope="col">{{ k.kind }}</th><th scope="col">{{ k.entered }}</th><th scope="col">{{ k.state }}</th>@if (canEditCalendar()) { <th scope="col">{{ k.actions }}</th> }</tr></thead>
              <tbody>
                @for (line of patternLines(cal); track line) {
                  <tr><td>{{ line }}</td><td>{{ k.kindPattern }}</td><td>{{ cal.effectiveFrom ?? c.common.dash }}</td><td><ww-status-badge [label]="k.current" tone="success" /></td>@if (canEditCalendar()) { <td></td> }</tr>
                } @empty {
                  <tr><td>{{ k.noPattern }}</td><td>{{ k.kindPattern }}</td><td>{{ c.common.dash }}</td><td>{{ c.common.dash }}</td>@if (canEditCalendar()) { <td></td> }</tr>
                }
                @for (x of cal.exceptions; track x.id) {
                  <tr><td>{{ entry(x) }}</td><td>{{ k.kindException }}</td><td>{{ entered(x, cal) }}</td>
                    <td><ww-status-badge [label]="stateLabel(x.state)" [tone]="x.state === 'current' ? 'success' : 'neutral'" /></td>
                    @if (canEditCalendar()) {
                      <td class="ww-rowact">@if (x.state === 'current') {
                        <button type="button" class="ww-btn ww-btn-sm" (click)="openException(x)">{{ k.change }}</button>
                        <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" (click)="withdraw(x)">{{ k.withdraw }}</button> }</td>
                    }</tr>
                }
              </tbody>
            </table></div>
            <p class="ww-hint">{{ k.changeHint }}</p>
            @if (showPattern()) {
              <form class="ww-form ww-form--wide" (submit)="$event.preventDefault(); savePattern()" novalidate data-ww-form="site-pattern">
                <h2 id="pat-h" tabindex="-1">{{ k.patternTitle }}</h2>
                <p class="ww-hint">{{ k.patternIntro }}</p>
                @for (d of days; track d.weekday) {
                  <fieldset class="ww-fieldset" [class.is-invalid]="e()['day' + d.weekday]"><legend>{{ weekday(d.weekday) }}</legend>
                    <div class="ww-check"><input type="checkbox" [id]="'w' + d.weekday" [name]="'w' + d.weekday" [(ngModel)]="d.working" [ngModelOptions]="{ standalone: true }" /><label [for]="'w' + d.weekday">{{ workingLabel(d.weekday) }}</label></div>
                    @if (d.working) {
                      <div class="ww-grid2">
                        <div class="ww-field"><label [for]="'ws' + d.weekday">{{ startLabel(d.weekday) }}</label>
                          <input class="ww-input" type="time" [id]="'ws' + d.weekday" [(ngModel)]="d.start" [ngModelOptions]="{ standalone: true }" [attr.aria-describedby]="'we' + d.weekday + '-e'" /></div>
                        <div class="ww-field" [class.is-invalid]="e()['day' + d.weekday]"><label [for]="'we' + d.weekday">{{ endLabel(d.weekday) }}</label>
                          <input class="ww-input" type="time" [id]="'we' + d.weekday" [(ngModel)]="d.end" [ngModelOptions]="{ standalone: true }" [attr.aria-invalid]="!!e()['day' + d.weekday]" [attr.aria-describedby]="'we' + d.weekday + '-e'" />
                          @if (e()['day' + d.weekday]) { <span class="ww-error" [id]="'we' + d.weekday + '-e'">{{ e()['day' + d.weekday] }}</span> }</div>
                      </div>
                    }
                  </fieldset>
                }
                <div class="ww-field"><label for="pnote">{{ c.common.note }} <span class="ww-req">{{ opt }}</span></label><textarea class="ww-textarea" id="pnote" maxlength="1000" [(ngModel)]="note" [ngModelOptions]="{ standalone: true }"></textarea></div>
                <div class="ww-formfoot"><button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ k.savePattern }}</button><button class="ww-btn" type="button" (click)="closeForms()">{{ c.common.cancel }}</button></div>
              </form>
            }
            @if (showException()) {
              <form class="ww-form ww-form--wide" (submit)="$event.preventDefault(); saveException()" novalidate data-ww-form="site-exception">
                <h2 id="ex-h" tabindex="-1">{{ changing() ? changeTitle() : k.exceptionTitle }}</h2>
                <div class="ww-grid2">
                  <div class="ww-field" [class.is-invalid]="e()['date']"><label for="xd">{{ k.date }} <span class="ww-req">{{ req }}</span></label>
                    <input class="ww-input" id="xd" type="date" [(ngModel)]="ex.date" [ngModelOptions]="{ standalone: true }" [attr.aria-invalid]="!!e()['date']" aria-describedby="xd-e" />
                    @if (e()['date']) { <span class="ww-error" id="xd-e">{{ e()['date'] }}</span> }</div>
                  <div class="ww-field"><label for="xk">{{ k.exKind }}</label>
                    <select class="ww-select" id="xk" [(ngModel)]="ex.kind" [ngModelOptions]="{ standalone: true }"><option value="closed">{{ k.closedDay }}</option><option value="extra_working_day">{{ k.extraDay }}</option></select></div>
                  <div class="ww-field" [class.is-invalid]="e()['start']"><label for="xs">{{ k.exStart }} <span class="ww-req">{{ ex.kind === 'extra_working_day' ? req : opt }}</span></label>
                    <input class="ww-input" id="xs" type="time" [(ngModel)]="ex.start" [ngModelOptions]="{ standalone: true }" aria-describedby="xt-h xs-e" />
                    @if (e()['start']) { <span class="ww-error" id="xs-e">{{ e()['start'] }}</span> }</div>
                  <div class="ww-field" [class.is-invalid]="e()['end']"><label for="xe">{{ k.exEnd }} <span class="ww-req">{{ ex.kind === 'extra_working_day' ? req : opt }}</span></label>
                    <input class="ww-input" id="xe" type="time" [(ngModel)]="ex.end" [ngModelOptions]="{ standalone: true }" [attr.aria-invalid]="!!e()['end']" aria-describedby="xt-h xe-e" />
                    @if (e()['end']) { <span class="ww-error" id="xe-e">{{ e()['end'] }}</span> }</div>
                </div>
                <p class="ww-hint" id="xt-h">{{ k.exTimesHint }}</p>
                <div class="ww-check"><input type="checkbox" id="xr" [(ngModel)]="ex.repeatsYearly" [ngModelOptions]="{ standalone: true }" /><label for="xr">{{ k.repeats }}</label></div>
                <div class="ww-field"><label for="xn">{{ c.common.note }} <span class="ww-req">{{ opt }}</span></label><textarea class="ww-textarea" id="xn" maxlength="1000" [(ngModel)]="ex.note" [ngModelOptions]="{ standalone: true }"></textarea></div>
                <div class="ww-formfoot"><button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ k.saveException }}</button><button class="ww-btn" type="button" (click)="closeForms()">{{ c.common.cancel }}</button></div>
              </form>
            }
          } @else if (!calError()) {
            <div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading" role="status">{{ loadingText }}</div>
          }
        }
        @case ('packs') {
          <p>{{ s.packsBody }}</p><p><a class="ww-btn" routerLink="/admin/packs">{{ s.openPacks }}</a></p>
        }
        @case ('locations') {
          <p>{{ s.locationsBody }}</p>
          <p><button type="button" class="ww-btn" disabled aria-disabled="true" aria-describedby="loc-why">{{ s.openLocations }}</button><span class="ww-btn-why" id="loc-why">{{ s.locationsWhy }}</span></p>
        }
      }
    } @else {
      <div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading" role="status">{{ loadingText }}</div>
    }
  `,
})
export class SiteDetailPage implements OnInit {
  readonly c = cfg;
  readonly s = cfg.siteDetail;
  readonly k = cfg.calendar;
  readonly req = en.common.required;
  readonly opt = en.common.optional;
  readonly readOnly = en.common.readOnly;
  readonly notFound = en.common.notFound;
  readonly loadingText = en.common.loading;
  readonly tabs: { key: SiteTab; label: string }[] = [
    { key: 'overview', label: cfg.siteDetail.tabOverview }, { key: 'calendar', label: cfg.siteDetail.tabCalendar },
    { key: 'packs', label: cfg.siteDetail.tabPacks }, { key: 'locations', label: cfg.siteDetail.tabLocations },
  ];
  readonly session = inject(Session);
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly dialog = inject(MatDialog);
  readonly canEdit = this.session.can('sites.edit');
  readonly canClose = this.session.can('sites.close');
  readonly tab = signal<SiteTab>('overview');
  readonly site = signal<SiteView | null>(null);
  readonly zones = signal<string[]>([]);
  readonly loadError = signal<ApiError | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  private readonly saved = inject(Saved);
  private readonly dirty = inject(DirtyTracker); // review M2: the calendar editors forget their own unsaved state when reset
  readonly busy = signal(false);
  readonly form = new FormErrors();
  readonly e = this.form.err;
  readonly calendar = signal<CalendarView | null>(null);
  readonly calError = signal<ApiError | null>(null);
  readonly showPattern = signal(false);
  readonly showException = signal(false);
  readonly changing = signal<CalendarException | null>(null);
  readonly locked = computed(() => !this.canEdit || this.site()?.status === 'closed');
  readonly canEditCalendar = computed(() => this.canEdit && this.site()?.status === 'active');
  id = '';
  draft = emptySite();
  days: DayDraft[] = dayDrafts([]);
  ex: ExceptionDraft = { ...EMPTY_EXCEPTION };
  note = '';

  title = (v: SiteView) => fmt(cfg.siteDetail.title, { name: siteName(v) });
  zoneLine = (v: SiteView) => fmt(cfg.siteDetail.zoneLine, { zone: v.timeZone, abbr: zoneAbbr(v.timeZone) });
  updatedLine = (v: SiteView) => fmt(cfg.siteDetail.updated, { time: whenIn(v.updatedAt, v.timeZone) });
  patternLines = (cal: CalendarView) => patternSummary(cal.pattern);
  entry = exceptionEntry;
  entered = (x: CalendarException, cal: CalendarView) => whenIn(x.enteredAt, cal.timeZone);
  stateLabel = (st: string) => (st === 'current' ? cfg.calendar.current : st === 'superseded' ? cfg.calendar.superseded : cfg.calendar.withdrawn);
  weekday = (w: number) => cfg.calendar.weekdays[w];
  workingLabel = (w: number) => fmt(cfg.calendar.working, { day: cfg.calendar.weekdays[w] });
  startLabel = (w: number) => fmt(cfg.calendar.start, { day: cfg.calendar.weekdays[w] });
  endLabel = (w: number) => fmt(cfg.calendar.end, { day: cfg.calendar.weekdays[w] });
  changeTitle = () => fmt(cfg.calendar.changeTitle, { date: this.changing()?.date ?? '' });

  ngOnInit(): void {
    this.route.queryParamMap.subscribe((q) => {
      const t = q.get('tab') as SiteTab | null;
      this.tab.set(t && this.tabs.some((x) => x.key === t) ? t : 'overview');
      this.form.clear();
      if (this.tab() === 'calendar' && !this.calendar() && this.site()) void this.loadCalendar();
    });
    // the same component serves every site: a different :id loads that site
    this.route.paramMap.subscribe((p) => {
      this.id = p.get('id') ?? '';
      this.site.set(null);
      this.calendar.set(null);
      this.closeForms();
      void this.load();
    });
    void this.api.get<string[]>('/time-zones').then((z) => this.zones.set(z), () => undefined);
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    this.actionError.set(null);
    try {
      const v = await this.api.get<SiteView>(`/sites/${this.id}`);
      this.fill(v);
      if (this.tab() === 'calendar' && !this.calendar()) await this.loadCalendar();
    } catch (x) {
      this.loadError.set(x as ApiError);
    }
  }

  private fill(v: SiteView): void {
    this.site.set(v);
    this.draft = siteDraft(v);
    // the site's own zone is always in the list, even before the zone list arrives
    if (!this.zones().includes(v.timeZone)) this.zones.update((z) => [v.timeZone, ...z.filter((x) => x !== v.timeZone)]);
  }

  async loadCalendar(): Promise<void> {
    this.calError.set(null);
    try {
      this.calendar.set(await this.api.get<CalendarView>(`/sites/${this.id}/calendar`));
    } catch (x) {
      this.calError.set(x as ApiError);
    }
  }

  async save(v: SiteView): Promise<void> {
    if (this.form.set(validateSite(this.draft))) return;
    this.busy.set(true);
    this.actionError.set(null);
    try {
      this.fill(await this.api.put<SiteView>(`/sites/${v.id}`, { ...siteBody(this.draft), rowVersion: v.rowVersion }));
      this.saved.saved(fmt(cfg.ux.siteSaved, { name: this.draft.name.trim() || v.name }));
    } catch (x) {
      if (x instanceof ApiError && x.kind === 'validation') this.form.set(fieldErrorsOf(x.fieldErrors()));
      else routeError(x, this.form, this.actionError);
    } finally {
      this.busy.set(false);
    }
  }

  async setOpen(v: SiteView, open: boolean): Promise<void> {
    const name = siteName(v);
    const data: ConfirmData = {
      title: fmt(open ? cfg.sites.reopenTitle : cfg.sites.closeTitle, { site: name }), body: open ? cfg.sites.reopenBody : cfg.sites.closeBody,
      records: [name], confirmLabel: open ? cfg.sites.reopen : cfg.sites.close, danger: !open, reasonLabel: cfg.common.reasonForChange,
    };
    const reason = await firstValueFrom(this.dialog.open(ConfirmDialog, { data, width: '520px' }).afterClosed());
    if (typeof reason !== 'string' || !reason.trim()) return;
    this.busy.set(true);
    this.actionError.set(null);
    try {
      await this.api.post(`/sites/${v.id}/${open ? 'reopen' : 'close'}`, { reason: reason.trim(), rowVersion: v.rowVersion });
      await this.load();
      this.saved.saved(open ? cfg.sites.reopenedNotice : cfg.sites.closedNotice);
    } catch (x) {
      this.actionError.set(x as ApiError);
    } finally {
      this.busy.set(false);
    }
  }

  openPattern(cal: CalendarView): void {
    this.days = dayDrafts(cal.pattern);
    this.note = '';
    this.showException.set(false);
    this.dirty.clear('site-exception'); // the exception editor is reset by design when the pattern editor opens
    this.showPattern.set(true);
    this.form.clear();
    setTimeout(() => document.getElementById('pat-h')?.focus());
  }

  openException(x: CalendarException | null): void {
    this.changing.set(x);
    this.ex = x ? { date: x.date, kind: x.kind, start: x.start ?? '', end: x.end ?? '', repeatsYearly: x.repeatsYearly, note: '' } : { ...EMPTY_EXCEPTION };
    this.showPattern.set(false);
    this.dirty.clear('site-pattern'); // the pattern editor is reset by design when the exception editor opens
    this.showException.set(true);
    this.form.clear();
    setTimeout(() => document.getElementById('ex-h')?.focus());
  }

  closeForms(): void {
    this.showPattern.set(false);
    this.showException.set(false);
    this.dirty.clear('site-pattern');
    this.dirty.clear('site-exception');
    this.changing.set(null);
    this.form.clear();
  }

  private async calendarCall(call: () => Promise<CalendarView>, done: string): Promise<void> {
    this.busy.set(true);
    this.actionError.set(null);
    try {
      this.calendar.set(await call());
      this.closeForms();
      this.saved.saved(done);
    } catch (x) {
      routeError(x, this.form, this.actionError);
    } finally {
      this.busy.set(false);
    }
  }

  async savePattern(): Promise<void> {
    if (this.form.set(validatePattern(this.days))) return;
    const days = this.days.filter((d) => d.working).map((d) => ({ weekday: d.weekday, start: d.start, end: d.end }));
    await this.calendarCall(() => this.api.put<CalendarView>(`/sites/${this.id}/calendar/pattern`, { days, effectiveFrom: null, note: this.note.trim() || null }), cfg.calendar.savedPattern);
  }

  async saveException(): Promise<void> {
    if (this.form.set(validateException(this.ex))) return;
    const d = this.ex;
    const body = { date: d.date, kind: d.kind, start: d.start || null, end: d.end || null, repeatsYearly: d.repeatsYearly, note: d.note.trim() || null };
    const ch = this.changing();
    await this.calendarCall(() => (ch
      ? this.api.put<CalendarView>(`/sites/${this.id}/calendar/exceptions/${ch.id}`, body)
      : this.api.post<CalendarView>(`/sites/${this.id}/calendar/exceptions`, body)), cfg.calendar.savedException);
  }

  async withdraw(x: CalendarException): Promise<void> {
    const data: ConfirmData = {
      title: fmt(cfg.calendar.withdrawTitle, { date: x.date }), body: cfg.calendar.withdrawBody, records: [exceptionEntry(x)],
      confirmLabel: cfg.calendar.withdraw, danger: true, reasonLabel: cfg.calendar.withdrawNote,
    };
    const note = await firstValueFrom(this.dialog.open(ConfirmDialog, { data, width: '520px' }).afterClosed());
    if (typeof note !== 'string' || !note.trim()) return;
    await this.calendarCall(() => this.api.post<CalendarView>(`/sites/${this.id}/calendar/exceptions/${x.id}/withdraw`, { note: note.trim() }), cfg.calendar.withdrawnNotice);
  }
}
