import { StatusTracker, transferTracker } from '../../shell/wizard/status-tracker';
import { wiz } from '../../core/strings/wizard';
import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { MatDialog } from '@angular/material/dialog';
import { firstValueFrom } from 'rxjs';
import { Api, ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { en, fmt } from '../../core/i18n';
import { ast } from '../../core/strings/assets';
import { ConfirmData, ConfirmDialog, StateBanner } from '../../shell/ui';
import { FormErrors } from '../config/common';
import { Pager, when } from '../records/common';
import { AssetDetail, AssetLookups, TransferDetail, TransferPage, fieldErrorsOf, focusFirstError, orNull, sortQuery, transferTone } from './models';
import { AssetPicker, PickedAsset } from './picker';
import { SortHeader, SortState } from '../../shell/table/sort';
import { StatusBadge } from '../../shell/table/status-badge';
import { ListFoot } from '../../shell/table/list-foot';
import { EmptyState } from '../../shell/table/empty-state';
import { FilterChips } from '../../shell/table/filter-chips';
import { SavedFilters } from '../../shell/table/saved-filters';
import { MainAction } from '../../shell/table/main-action';
import { ExactPipe, FriendlyPipe } from '../../shell/when';
import { Saved } from '../../shell/feedback';

const STATES = ['requested', 'approved', 'rejected', 'completed', 'cancelled'];

function stateText(st: string): string {
  return ast.transfers.states[st] ?? st;
}

// ---------- scr-ast-transfer-list ----------

/** scr-ast-transfer-list (SCR-AST-010, AST-17): filters for status and site, and a one-click "awaiting my approval". */
@Component({
  selector: 'ww-transfer-list',
  imports: [FormsModule, RouterLink, StateBanner, Pager, SortHeader, StatusBadge, ListFoot, EmptyState, FilterChips, SavedFilters, MainAction, FriendlyPipe, ExactPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/assets">{{ ast.list.title }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }} @if (!canCreate && !canApprove) { <span class="ww-chip ww-chip--neutral">{{ c.readOnly }}</span> }</p>
        <p class="ww-hint">{{ s.roleNote }}</p></div>
      <ww-main-action [label]="s.request" link="/assets/transfers/new" [disabledReason]="canCreate ? '' : s.readOnlyWhy" />
    </div>
    <form class="ww-filters" role="search" [attr.aria-label]="s.filterLabel" (ngSubmit)="apply()">
      <div class="ww-field"><label for="tst">{{ s.status }} <span class="ww-req">{{ c.opt }}</span></label>
        <select class="ww-select" id="tst" name="tst" [(ngModel)]="status"><option value="">{{ c.any }}</option>
          @for (st of states; track st) { <option [value]="st">{{ stateLabel(st) }}</option> }</select></div>
      <div class="ww-field"><label for="tsi">{{ s.site }} <span class="ww-req">{{ c.opt }}</span></label>
        <select class="ww-select" id="tsi" name="tsi" [(ngModel)]="siteId"><option value="">{{ c.any }}</option>
          @for (x of sites(); track x.id) { <option [value]="x.id">{{ x.name }}</option> }</select></div>
      @if (canApprove) {
        <button type="button" class="ww-btn" [attr.aria-pressed]="awaitingMe" (click)="toggleAwaiting()">{{ awaitingLabel() }}</button>
      }
      <button class="ww-btn" type="submit">{{ c.apply }}</button>
      <ww-saved-filters listId="transfers" [current]="filtersAsRecord()" (apply)="applySaved($event)" />
    </form>
    <ww-filter-chips [chips]="chips()" (remove)="clearOne($any($event))" (clearAll)="clearAll()" />
    <ww-state [error]="error()" [what]="s.what" [whatData]="s.whatData" [unavailableTitle]="s.unavailableTitle" [unavailableBody]="s.unavailableBody" (retry)="load()" />
    @if (loading()) {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ s.loading }}</div></div>
    } @else if (page(); as p) {
      @if (!p.anyTransfers) {
        <ww-empty-state [title]="s.empty" [body]="s.emptyBody">
          @if (canCreate) { <a class="ww-btn ww-btn--primary" routerLink="/assets/transfers/new">{{ s.request }}</a> }</ww-empty-state>
      } @else if (p.items.length === 0) {
        <ww-empty-state [title]="s.noResults" [body]="s.noResultsBody"><button type="button" class="ww-btn" (click)="clearAll()">{{ c.clearAll }}</button></ww-empty-state>
      } @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
          <caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.reference }}</th><th scope="col">{{ s.asset }}</th><th scope="col">{{ s.from }}</th><th scope="col">{{ s.to }}</th><th scope="col">{{ s.requester }}</th>
            <th wwSort="status" [state]="sort" [label]="s.statusCol" (sorted)="apply()"></th><th wwSort="requestedAt" [state]="sort" [label]="s.requested" (sorted)="apply()"></th><th wwSort="effectiveAt" [state]="sort" [label]="s.completed" (sorted)="apply()"></th><th scope="col"><span class="ww-sr">{{ s.actions }}</span></th></tr></thead>
          <tbody>@for (r of p.items; track r.id) {
            <tr><td><a class="ww-rec" [routerLink]="['/assets/transfers', r.id]">{{ r.reference }}</a></td>
              <td><a class="ww-rec" [routerLink]="['/assets', r.assetId]">{{ r.assetLabel }}</a> @if (r.followedParent) { <span class="ww-hint">&nbsp;{{ s.followed }}</span> }</td>
              <td>{{ r.fromPath }}</td><td>{{ r.toPath }}</td><td>{{ r.requesterName }}</td>
              <td><ww-status-badge [label]="stateLabel(r.status)" [tone]="tone(r.status)" /></td>
              <td><time [attr.datetime]="r.requestedAt" [title]="r.requestedAt | exact">{{ r.requestedAt | friendly }}</time></td>
              <td>@if (r.status === 'completed' && r.effectiveAt) { <time [attr.datetime]="r.effectiveAt" [title]="r.effectiveAt | exact">{{ r.effectiveAt | friendly }}</time> } @else { {{ c.dash }} }</td>
              <td><div class="ww-rowact"><a class="ww-btn ww-btn-sm" [routerLink]="['/assets/transfers', r.id]" [attr.aria-label]="openLabel(r.reference)">{{ c.view }}</a></div></td></tr>
          }</tbody>
        </table></div>
        <ww-list-foot [shown]="p.items.length" [total]="p.total" [noun]="s.noun" [filtered]="chips().length > 0">
          <ww-pager [total]="p.total" [size]="pageSize" [page]="pageNo()" (pageChange)="go($event)" /></ww-list-foot>
      }
    }
  `,
})
export class TransferListPage implements OnInit {
  readonly ast = ast;
  readonly s = ast.transfers;
  readonly c = ast.common;
  readonly states = STATES;
  readonly pageSize = 25;
  readonly session = inject(Session);
  private readonly api = inject(Api);
  readonly canCreate = this.session.can('transfers.create');
  readonly canApprove = this.session.can('transfers.approve');
  readonly sites = computed(() => this.session.me()?.sites ?? []);
  readonly page = signal<TransferPage | null>(null);
  readonly loading = signal(true);
  readonly error = signal<ApiError | null>(null);
  readonly pageNo = signal(1);
  readonly applied = signal<{ status: string; siteId: string; awaitingMe: boolean }>({ status: '', siteId: '', awaitingMe: false });
  status = '';
  siteId = '';
  awaitingMe = false;

  stateLabel = stateText;
  tone = transferTone;
  /** UX1 rule 9.3: server sort (keys status, requestedAt, effectiveAt; contract E), newest request first by default. */
  readonly sort = new SortState('requestedAt', 'desc');
  openLabel = (ref: string) => fmt(ast.transfers.openNamed, { ref });
  filtersAsRecord = (): Record<string, string> => {
    const a = this.applied();
    const out: Record<string, string> = {};
    if (a.status) out['status'] = a.status;
    if (a.siteId) out['siteId'] = a.siteId;
    if (a.awaitingMe) out['awaitingMe'] = 'true';
    return out;
  };
  awaitingLabel = () => fmt(ast.transfers.awaiting, { count: this.page()?.awaitingMeCount ?? 0 });
  chips = () => {
    const a = this.applied();
    const out: { key: 'status' | 'siteId' | 'awaitingMe'; label: string }[] = [];
    if (a.status) out.push({ key: 'status', label: fmt(ast.transfers.chipStatus, { value: stateText(a.status) }) });
    if (a.siteId) out.push({ key: 'siteId', label: fmt(ast.transfers.chipSite, { value: this.sites().find((x) => x.id === a.siteId)?.name ?? '' }) });
    if (a.awaitingMe) out.push({ key: 'awaitingMe', label: ast.transfers.chipAwaiting });
    return out;
  };

  ngOnInit(): void {
    void this.load();
  }

  apply(): void {
    this.pageNo.set(1);
    void this.load();
  }

  applySaved(r: Record<string, string>): void {
    this.status = r['status'] ?? '';
    this.siteId = r['siteId'] ?? '';
    this.awaitingMe = this.canApprove && r['awaitingMe'] === 'true';
    this.apply();
  }

  toggleAwaiting(): void {
    this.awaitingMe = !this.awaitingMe;
    this.apply();
  }

  clearOne(key: 'status' | 'siteId' | 'awaitingMe'): void {
    if (key === 'awaitingMe') this.awaitingMe = false;
    else this[key] = '';
    this.apply();
  }

  clearAll(): void {
    this.status = '';
    this.siteId = '';
    this.awaitingMe = false;
    this.apply();
  }

  go(n: number): void {
    this.pageNo.set(n);
    void this.load();
  }

  async load(): Promise<void> {
    const snapshot = { status: this.status, siteId: this.siteId, awaitingMe: this.awaitingMe };
    this.loading.set(true);
    this.error.set(null);
    try {
      this.page.set(await this.api.get<TransferPage>('/transfers', {
        status: snapshot.status || null, siteId: snapshot.siteId || null, awaitingMe: snapshot.awaitingMe ? true : null, page: this.pageNo(), pageSize: this.pageSize,
        ...sortQuery(this.sort, 'requestedAt', 'desc'),
      }));
      this.applied.set(snapshot);
    } catch (x) {
      this.page.set(null);
      this.error.set(x as ApiError);
    } finally {
      this.loading.set(false);
    }
  }
}

// ---------- scr-ast-transfer-add ----------

export interface TransferDraft {
  toLocationId: string;
  reasonValueId: string;
  reasonText: string;
  childrenFollow: boolean;
}

export function validateTransfer(assetId: string | null, d: TransferDraft, currentLocationId: string | null): Record<string, string> {
  const e: Record<string, string> = {};
  if (!assetId) e['assetId'] = ast.transferAdd.assetRequired;
  if (!d.toLocationId) e['toLocationId'] = ast.transferAdd.toRequired;
  else if (currentLocationId && d.toLocationId === currentLocationId) e['toLocationId'] = ast.transferAdd.sameLocation;
  if (!d.reasonValueId) e['reasonValueId'] = ast.transferAdd.reasonRequired;
  return e;
}

/** scr-ast-transfer-add (SCR-AST-011): a request; the asset does not move until approved and completed. */
@Component({
  selector: 'ww-transfer-add',
  imports: [FormsModule, RouterLink, StateBanner, AssetPicker, MainAction],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/assets">{{ ast.list.title }}</a></li><li><a routerLink="/assets/transfers">{{ ast.transfers.title }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      @if (!canCreate) { <ww-main-action [label]="s.save" [disabledReason]="ast.transfers.readOnlyWhy" /> }
      @else { <div class="ww-mainaction"><button class="ww-btn ww-btn--primary" type="submit" form="transfer-form" [disabled]="busy() || !lookups()">{{ s.save }}</button></div> }
    </div>
    @if (!canCreate) {
      <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ s.deniedTitle }}</h2><p>{{ s.deniedBody }}</p></div></div>
    }
    @if (form.summary()) {
      <div class="ww-banner ww-banner--error" role="alert" id="sum-h" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
        <div><h2>{{ form.summary() }}</h2><p>{{ summaryText() }}</p></div></div>
    }
    @if (conflict(); as cf) {
      <div class="ww-banner ww-banner--error" role="alert" id="conflict-h" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
        <div><h2>{{ s.conflictTitle }}</h2><p>{{ cf.detail }}</p>
          @if (cf.openId) { <div class="ww-actions"><a class="ww-btn" [routerLink]="['/assets/transfers', cf.openId]">{{ openExisting(cf.openRef) }}</a></div> }</div></div>
    }
    <ww-state [error]="actionError()" [what]="s.what" [retryable]="false" />
    @let e = form.err();
    @if (loadError()) {
      <ww-state [error]="loadError()" [what]="s.what" [whatData]="ast.list.whatData" (retry)="ngOnInit()" />
    } @else if (lookups(); as l) {
      <form class="ww-form ww-form--wide" id="transfer-form" (submit)="$event.preventDefault(); save()" novalidate>
        <ww-asset-picker idPrefix="tasset" [label]="s.asset" [required]="true" [selected]="asset()" [error]="e['assetId']" [disabled]="!canCreate" (picked)="pick($event)" />
        @if (asset()?.locationPath) { <p class="ww-hint">{{ currentText() }}</p> }
        <div class="ww-field" [class.is-invalid]="e['toLocationId']"><label for="tto">{{ s.toLocation }} <span class="ww-req">{{ c.req }}</span></label>
          <select class="ww-select" id="tto" name="tto" [(ngModel)]="d.toLocationId" [disabled]="!canCreate" [attr.aria-invalid]="!!e['toLocationId']" aria-describedby="tto-h tto-e">
            <option value="">{{ s.chooseLocation }}</option>
            @for (x of l.locations; track x.id) { @if (x.open) { <option [value]="x.id">{{ x.path }}</option> } }
          </select>
          <span class="ww-hint" id="tto-h">{{ s.crossSiteHint }}</span>
          @if (e['toLocationId']) { <span class="ww-error" id="tto-e">{{ e['toLocationId'] }}</span> }</div>
        @if (crossSite()) { <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span><p>{{ crossSiteText() }}</p></div> }
        <div class="ww-field" [class.is-invalid]="e['reasonValueId']"><label for="trs">{{ s.reason }} <span class="ww-req">{{ c.req }}</span></label>
          <select class="ww-select" id="trs" name="trs" [(ngModel)]="d.reasonValueId" [disabled]="!canCreate" [attr.aria-invalid]="!!e['reasonValueId']" aria-describedby="trs-h trs-e">
            <option value="">{{ s.chooseReason }}</option>
            @for (x of l.transferReasons; track x.id) { @if (x.active) { <option [value]="x.id">{{ x.label }}</option> } }
          </select>
          <span class="ww-hint" id="trs-h">{{ s.reasonHint }}</span>
          @if (e['reasonValueId']) { <span class="ww-error" id="trs-e">{{ e['reasonValueId'] }}</span> }</div>
        <div class="ww-field" [class.is-invalid]="e['reasonText']"><label for="trt">{{ s.reasonText }} <span class="ww-req">{{ c.opt }}</span></label>
          <textarea class="ww-textarea" id="trt" name="trt" maxlength="1000" [(ngModel)]="d.reasonText" [disabled]="!canCreate" aria-describedby="trt-e"></textarea>
          @if (e['reasonText']) { <span class="ww-error" id="trt-e">{{ e['reasonText'] }}</span> }</div>
        <div class="ww-check"><input type="checkbox" id="tcf" name="tcf" [(ngModel)]="d.childrenFollow" [disabled]="!canCreate" aria-describedby="tcf-h" /><label for="tcf">{{ s.childrenFollow }}</label></div>
        <span class="ww-hint" id="tcf-h">{{ s.childrenHint }}</span>
        <p class="ww-hint">{{ s.locationNote }}</p>
        @if (busy()) { <div role="status" class="ww-card"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ s.saving }}</div></div> }
        <div class="ww-formfoot"><a class="ww-btn" routerLink="/assets/transfers">{{ c.cancel }}</a></div>
      </form>
    } @else {
      <div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading" role="status">{{ ast.add.loadingForm }}</div>
    }
  `,
})
export class TransferAddPage implements OnInit {
  readonly ast = ast;
  readonly s = ast.transferAdd;
  readonly c = ast.common;
  readonly session = inject(Session);
  private readonly api = inject(Api);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly saved = inject(Saved);
  readonly canCreate = this.session.can('transfers.create');
  readonly lookups = signal<AssetLookups | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  readonly conflict = signal<{ detail: string; openId: string | null; openRef: string } | null>(null);
  readonly busy = signal(false);
  readonly asset = signal<PickedAsset | null>(null);
  readonly form = new FormErrors();
  d: TransferDraft = { toLocationId: '', reasonValueId: '', reasonText: '', childrenFollow: true };

  summaryText = () => Object.values(this.form.err()).join(' ');
  openExisting = (ref: string) => fmt(ast.transferAdd.openExisting, { ref });
  currentText = () => fmt(ast.transferAdd.current, { path: this.asset()?.locationPath ?? '' });
  private siteOf = (locationId: string | undefined) => this.lookups()?.locations.find((x) => x.id === locationId)?.siteId ?? null;
  private siteName = (siteId: string | null) => this.lookups()?.sites.find((x) => x.id === siteId)?.label ?? '';
  crossSite = () => {
    const from = this.siteOf(this.asset()?.locationId);
    const to = this.siteOf(this.d.toLocationId);
    return !!from && !!to && from !== to;
  };
  crossSiteText = () => fmt(ast.transferAdd.crossSite, { from: this.siteName(this.siteOf(this.asset()?.locationId)), to: this.siteName(this.siteOf(this.d.toLocationId)) });

  async ngOnInit(): Promise<void> {
    this.loadError.set(null);
    try {
      this.lookups.set(await this.api.get<AssetLookups>('/assets/lookups'));
    } catch (x) {
      this.loadError.set(x as ApiError);
      return;
    }
    const assetId = this.route.snapshot.queryParamMap.get('assetId');
    if (assetId) {
      try {
        const a = await this.api.get<AssetDetail>(`/assets/${assetId}`);
        this.asset.set({ id: a.id, label: `${a.tag} ${a.name}`, locationId: a.locationId, locationPath: a.locationPath });
      } catch (x) {
        this.actionError.set(x as ApiError);
      }
    }
  }

  pick(a: PickedAsset | null): void {
    this.asset.set(a);
    this.conflict.set(null);
  }

  async save(): Promise<void> {
    this.actionError.set(null);
    this.conflict.set(null);
    const a = this.asset();
    if (this.form.set(validateTransfer(a?.id ?? null, this.d, a?.locationId ?? null))) {
      focusFirstError('sum-h');
      return;
    }
    this.busy.set(true);
    try {
      const created = await this.api.post<{ id: string; reference: string }>('/transfers', {
        assetId: a!.id, toLocationId: this.d.toLocationId, reasonValueId: this.d.reasonValueId, reasonText: orNull(this.d.reasonText), childrenFollow: this.d.childrenFollow,
      });
      this.saved.saved(fmt(ast.transferAdd.savedToast, { ref: created.reference }));
      await this.router.navigate(['/assets/transfers', created.id]);
    } catch (x) {
      const fields = fieldErrorsOf(x);
      if (fields) {
        this.form.set(fields);
        focusFirstError('sum-h');
      } else if (x instanceof ApiError && x.status === 409) {
        let open: { id: string; reference: string } | undefined;
        try {
          const list = await this.api.get<TransferPage>('/transfers', { assetId: a!.id, page: 1, pageSize: 10 });
          open = list.items.find((t) => t.status === 'requested' || t.status === 'approved');
        } catch {
          open = undefined;
        }
        this.conflict.set({ detail: x.problem?.detail ?? '', openId: open?.id ?? null, openRef: open?.reference ?? '' });
        setTimeout(() => document.getElementById('conflict-h')?.focus());
      } else if (x instanceof ApiError) this.actionError.set(x);
      else throw x;
    } finally {
      this.busy.set(false);
    }
  }
}

// ---------- scr-ast-transfer-detail ----------

/** scr-ast-transfer-detail (SCR-AST-012): approve, reject, complete or cancel; a completed transfer is never edited. */
@Component({
  selector: 'ww-transfer-detail',
  imports: [RouterLink, StateBanner, StatusTracker],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/assets">{{ ast.list.title }}</a></li><li><a routerLink="/assets/transfers">{{ ast.transfers.title }}</a></li>
      <li aria-current="page">{{ transfer()?.reference ?? ast.transfers.title }}</li></ol></nav>
    @if (loadError(); as le) {
      @if (le.kind === 'not-found') {
        <div class="ww-empty"><h1 id="page-h" tabindex="-1">{{ notFound }}</h1><p>{{ c.notFoundBody }}</p><a class="ww-btn" routerLink="/assets/transfers">{{ s.backToList }}</a></div>
      } @else {
        <h1 id="page-h" tabindex="-1">{{ ast.transfers.title }}</h1>
        <ww-state [error]="le" [what]="s.what" [whatData]="s.whatData" [unavailableTitle]="s.unavailableTitle" [unavailableBody]="s.unavailableBody" (retry)="load()" />
      }
    } @else if (transfer(); as t) {
      <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ title(t) }}</h1><p class="ww-sub">{{ s.intro }}
        @if (!canAct) { <span class="ww-chip ww-chip--neutral">{{ c.readOnly }}</span> }</p></div></div>
      <!-- UX1 Standard 10.8: read-only status tracker (Requested, Approved, Completed; Rejected or Cancelled on step 2) -->
      <ww-status-tracker [steps]="tracker(t.status)" [caption]="trackerCaption" />
      @if (t.status === 'completed') {
        <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span>
          <div><h2>{{ s.lockedTitle }}</h2><p>{{ s.lockedBody }}</p>
            @if (canCreate) { <div class="ww-actions"><a class="ww-btn" routerLink="/assets/transfers/new" [queryParams]="{ assetId: t.asset.id }">{{ s.correcting }}</a></div> }</div></div>
      } @else if (t.status === 'rejected' || t.status === 'cancelled') {
        <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span>
          <div><h2>{{ closedTitle(t) }}</h2><p>{{ s.closedBody }}</p></div></div>
      }
      @if (notice()) { <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ notice() }}</p></div> }
      <ww-state [error]="actionError()" [what]="s.what" (retry)="load()" />
      <div class="ww-card"><h2>{{ s.card }}</h2>
        <dl class="ww-kv">
          <dt>{{ s.reference }}</dt><dd>{{ t.reference }}</dd>
          <dt>{{ s.asset }}</dt><dd><a class="ww-rec" [routerLink]="['/assets', t.asset.id]">{{ t.asset.tag }} {{ t.asset.name }}</a></dd>
          <dt>{{ s.from }}</dt><dd>{{ t.fromPath }}</dd>
          <dt>{{ s.to }}</dt><dd data-testid="to-path">{{ t.toPath }}</dd>
          <dt>{{ s.crossSite }}</dt><dd>{{ t.crossSite ? c.yes : c.no }}</dd>
          <dt>{{ s.reason }}</dt><dd>{{ t.reason }}</dd>
          <dt>{{ s.children }}</dt><dd>{{ childrenText(t) }}</dd>
          <dt>{{ s.requester }}</dt><dd>{{ t.requesterName }}</dd>
          <dt>{{ s.requested }}</dt><dd>{{ at(t.requestedAt) }}</dd>
          <dt>{{ s.status }}</dt><dd><span class="ww-chip" [class]="'ww-chip ww-chip--' + tone(t.status)" data-testid="transfer-status">{{ stateLabel(t.status) }}</span></dd>
          <dt>{{ s.decided }}</dt><dd>{{ decidedText(t) }}</dd>
          <dt>{{ s.completed }}</dt><dd>{{ t.status === 'completed' ? at(t.effectiveAt) : c.dash }}</dd>
          <dt>{{ s.version }}</dt><dd><span class="ww-num">{{ t.rowVersion }}</span></dd>
        </dl>
      </div>
      @let open = t.status === 'requested' || t.status === 'approved';
      <div class="ww-actions">
        <span><button class="ww-btn ww-btn--primary" type="button" [disabled]="busy() || !open || !t.canApprove" [attr.aria-describedby]="approveWhy(t) ? 'why-approve' : null" (click)="decide(t, 'approve')">{{ s.approve }}</button>
          @if (approveWhy(t); as why) { <span class="ww-btn-why" id="why-approve">{{ why }}</span> }</span>
        <span><button class="ww-btn" type="button" [disabled]="busy() || !open || !t.canApprove" (click)="decide(t, 'reject')">{{ s.reject }}</button></span>
        <span><button class="ww-btn" type="button" [disabled]="busy() || !t.canComplete" [attr.aria-describedby]="completeWhy(t) ? 'why-complete' : null" (click)="decide(t, 'complete')">{{ s.complete }}</button>
          @if (completeWhy(t); as why) { <span class="ww-btn-why" id="why-complete">{{ why }}</span> }</span>
        <span><button class="ww-btn" type="button" [disabled]="busy() || !t.canCancel" (click)="decide(t, 'cancel')">{{ s.cancel }}</button></span>
      </div>
      <div class="ww-card"><h3>{{ s.history }}</h3>
        <ol class="ww-timeline">
          @for (h of t.history; track $index) {
            <li><time [attr.datetime]="h.at">{{ at(h.at) }}</time><span class="ww-ev">{{ h.action }}</span> {{ byText(h.byName) }} @if (h.reason) { <span class="ww-muted">({{ h.reason }})</span> }</li>
          }
        </ol>
      </div>
    } @else {
      <div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading" role="status">{{ s.loading }}</div>
    }
  `,
})
export class TransferDetailPage implements OnInit {
  readonly tracker = transferTracker;
  readonly trackerCaption = wiz.transferCaption;
  readonly ast = ast;
  readonly s = ast.transferDetail;
  readonly c = ast.common;
  readonly notFound = en.common.notFound;
  readonly session = inject(Session);
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly dialog = inject(MatDialog);
  readonly canCreate = this.session.can('transfers.create');
  readonly canAct = this.session.can('transfers.approve') || this.session.can('transfers.create');
  readonly transfer = signal<TransferDetail | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  readonly notice = signal<string | null>(null);
  readonly busy = signal(false);
  id = '';

  stateLabel = stateText;
  tone = transferTone;
  at = (v: string | null) => when(v);
  title = (t: TransferDetail) => fmt(ast.transferDetail.title, { ref: t.reference });
  closedTitle = (t: TransferDetail) => fmt(ast.transferDetail.closedTitle, { status: stateText(t.status).toLowerCase() });
  byText = (name: string) => fmt(ast.timeline.by, { name });
  decidedText = (t: TransferDetail) => (t.approverName ? fmt(ast.transferDetail.decidedValue, { name: t.approverName, time: when(t.decidedAt) }) : ast.common.dash);
  childrenText = (t: TransferDetail) => {
    if (!t.childrenFollow) return ast.common.no;
    if (!t.children.length) return ast.transferDetail.childrenYesNone;
    return fmt(ast.transferDetail.childrenYes, { count: t.children.length, list: t.children.map((c) => `${c.tag} ${c.name}`).join(', ') });
  };
  approveWhy = (t: TransferDetail): string | null => {
    if (t.status === 'completed') return ast.transferDetail.lockedWhy;
    if (t.status === 'rejected' || t.status === 'cancelled') return fmt(ast.transferDetail.closedWhy, { status: stateText(t.status).toLowerCase() });
    if (t.status === 'requested' && !t.canApprove) return t.approveUnavailableReason;
    return null;
  };
  completeWhy = (t: TransferDetail): string | null => (t.status === 'requested' && this.session.can('transfers.approve') ? ast.transferDetail.completeWhy : null);

  ngOnInit(): void {
    this.route.paramMap.subscribe((p) => {
      this.id = p.get('id') ?? '';
      this.transfer.set(null);
      this.notice.set(null);
      void this.load();
    });
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    this.actionError.set(null);
    try {
      this.transfer.set(await this.api.get<TransferDetail>(`/transfers/${this.id}`));
    } catch (x) {
      this.loadError.set(x as ApiError);
    }
    setTimeout(() => document.getElementById('page-h')?.focus());
  }

  async decide(t: TransferDetail, action: 'approve' | 'reject' | 'complete' | 'cancel'): Promise<void> {
    const s = ast.transferDetail;
    const ref = t.reference;
    const data: ConfirmData = {
      approve: { title: fmt(s.approveTitle, { ref }), body: s.approveBody, confirmLabel: s.approve },
      reject: { title: fmt(s.rejectTitle, { ref }), body: s.rejectBody, confirmLabel: s.reject, danger: true, reasonLabel: s.rejectReason },
      complete: { title: fmt(s.completeTitle, { ref }), body: fmt(s.completeBody, { to: t.toPath, children: t.childrenFollow && t.children.length ? s.completeChildren : '' }), confirmLabel: s.complete },
      cancel: { title: fmt(s.cancelTitle, { ref }), body: s.cancelBody, confirmLabel: s.cancelConfirm, danger: true },
    }[action];
    data.records = [`${t.reference}: ${t.asset.tag} ${t.asset.name}`];
    const answer = await firstValueFrom(this.dialog.open(ConfirmDialog, { data, width: '520px' }).afterClosed());
    if (!answer) return;
    this.busy.set(true);
    this.actionError.set(null);
    this.notice.set(null);
    try {
      const reason = typeof answer === 'string' ? answer : null;
      const next = await this.api.post<TransferDetail>(`/transfers/${t.id}/${action}`, { reason, rowVersion: t.rowVersion });
      this.transfer.set(next);
      this.notice.set({ approve: s.approved, reject: s.rejected, complete: fmt(s.completedDone, { to: next.toPath }), cancel: s.cancelled }[action]);
    } catch (x) {
      this.actionError.set(x as ApiError);
    } finally {
      this.busy.set(false);
    }
  }
}

