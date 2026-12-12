import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { MAT_DIALOG_DATA, MatDialog, MatDialogModule, MatDialogRef } from '@angular/material/dialog';
import { firstValueFrom } from 'rxjs';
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
import { UserListItem } from '../admin/users';
import { when } from '../records/common';
import { ConflictBanner, ErrorSummary, IdnChip, confirmWith } from './common';
import { ApiKeyCreated, ServiceAccountDetail, ServiceAccountListItem, focusSoon, keyExpiryError, scopeLabel, scopesText, todayIn } from './models';

/** scr-idn-svcacct-list (PLT-20): server-side paging, search and status filter; owner-deactivated accounts shown as stopped. */
@Component({
  selector: 'ww-svcacct-list',
  imports: [FormsModule, RouterLink, StateBanner, IdnChip, SortHeader, ListFoot, EmptyState, FilterChips, SavedFilters, MainAction],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ s.nav.admin }}</li><li aria-current="page">{{ t.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1>{{ t.title }}</h1><p class="ww-sub">{{ t.intro }}</p></div>
      <ww-main-action [label]="t.add" link="/admin/service-accounts/new" [disabledReason]="session.can('service_accounts.create') ? '' : u.saReadOnly" />
    </div>
    @if (!session.can('service_accounts.edit')) { <p><span class="ww-chip ww-chip--neutral">{{ s.common.readOnly }}</span></p> }
    <form class="ww-filters" role="search" [attr.aria-label]="t.filterLabel" (ngSubmit)="apply()">
      <div class="ww-field ww-search"><label for="sa-q">{{ s.common.search }} <span class="ww-req">{{ s.common.optional }}</span></label>
        <input id="sa-q" name="q" class="ww-input" type="search" [(ngModel)]="search" /></div>
      <div class="ww-field"><label for="sa-st">{{ t.statusFilter }} <span class="ww-req">{{ s.common.optional }}</span></label>
        <select id="sa-st" name="st" class="ww-select" [(ngModel)]="status">
          <option value="">{{ s.common.any }}</option><option value="active">{{ t.statusActive }}</option><option value="disabled">{{ t.statusDisabled }}</option>
        </select></div>
      <button type="submit" class="ww-btn">{{ s.common.apply }}</button>
      <ww-saved-filters listId="service-accounts" [current]="applied()" (apply)="applySaved($event)" />
    </form>
    <ww-filter-chips [chips]="chips()" (remove)="removeChip($event)" (clearAll)="clear()" />
    <ww-state [error]="error()" [what]="t.what" [whatData]="t.whatData" (retry)="load()" />
    <ww-state [error]="actionError()" what="change" [retryable]="false" />
    @if (loading()) {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ t.loading }}</div></div>
    } @else if (page(); as p) {
      @if (p.total === 0 && !filtered()) {
        <ww-empty-state [title]="t.empty" [body]="t.emptyBody">
          @if (session.can('service_accounts.create')) { <a class="ww-btn ww-btn--primary" routerLink="/admin/service-accounts/new">{{ t.add }}</a> }</ww-empty-state>
      } @else if (p.total === 0) {
        <ww-empty-state [title]="t.noResults" [body]="t.noResultsBody"><button type="button" class="ww-btn" (click)="clear()">{{ s.common.clear }}</button></ww-empty-state>
      } @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
          <caption class="ww-sr">{{ t.title }}</caption>
          <thead><tr><th wwSort="name" [state]="sort" [label]="t.name" (sorted)="reload()"></th><th scope="col">{{ t.owner }}</th><th wwSort="status" [state]="sort" [label]="s.common.status" (sorted)="reload()"></th><th scope="col">{{ t.scopes }}</th><th scope="col" class="ww-r">{{ t.activeKeys }}</th><th scope="col">{{ s.common.actions }}</th></tr></thead>
          <tbody>
            @for (a of p.items; track a.id) {
              <tr>
                <td><a class="ww-rec" [routerLink]="['/admin/service-accounts', a.id]">{{ a.name }}</a></td>
                <td>{{ a.ownerActive ? a.ownerName : ownerGone(a.ownerName) }}</td>
                <td>@if (!a.ownerActive) { <ww-idn-chip status="stopped" [label]="t.stopped" /> } @else { <ww-idn-chip [status]="a.status" [label]="a.status === 'active' ? t.statusActive : t.statusDisabled" /> }</td>
                <td>{{ scopes(a.scopes) }}</td>
                <td class="ww-r">{{ a.activeKeys }}</td>
                <td><div class="ww-rowact">
                  <a class="ww-btn" [routerLink]="['/admin/service-accounts', a.id]" [attr.aria-label]="t.open + ': ' + a.name">{{ t.open }}</a>
                  @if (a.status === 'active' && a.ownerActive && session.can('service_accounts.administer')) {
                    <button type="button" class="ww-btn" (click)="disable(a)" [attr.aria-label]="t.disable + ': ' + a.name">{{ t.disable }}</button>
                  }
                </div></td>
              </tr>
            }
          </tbody>
        </table></div>
        <ww-list-foot [shown]="p.items.length" [total]="p.total" [noun]="u.nouns['sa']" [filtered]="filtered()" [showZone]="false">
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
export class ServiceAccountListPage implements OnInit {
  readonly s = en;
  readonly t = idn.sa;
  readonly session = inject(Session);
  private readonly api = inject(Api);
  private readonly dialog = inject(MatDialog);
  readonly page = signal<Page<ServiceAccountListItem> | null>(null);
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
    if (a['status']) c.push({ key: 'status', label: fmt(idn.ux.chip, { label: idn.ux.status, value: a['status'] === 'active' ? idn.sa.statusActive : idn.sa.statusDisabled }) });
    return c;
  });
  search = '';
  status = '';

  readonly scopes = scopesText;
  ownerGone = (name: string) => fmt(idn.sa.ownerDeactivated, { name });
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
      this.page.set(await this.api.get<Page<ServiceAccountListItem>>('/service-accounts', { page: this.pageNo(), pageSize: this.size, search: a['search'], status: a['status'], ...this.sort.query() }));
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

  async disable(a: ServiceAccountListItem): Promise<void> {
    const reason = await confirmWith(this.dialog, { title: fmt(idn.sa.disableTitle, { name: a.name }), body: idn.sa.disableBody, records: [a.name], confirmLabel: idn.sa.disable, danger: true, reasonLabel: en.common.reason });
    if (typeof reason !== 'string') return;
    this.actionError.set(null);
    try {
      await this.api.post(`/service-accounts/${a.id}/disable`, { reason });
      await this.load();
    } catch (e) {
      this.actionError.set(e as ApiError);
    }
  }
}

export interface ApiKeyDialogData {
  accountName: string;
  created: ApiKeyCreated;
}

/**
 * Shows a new API key once (PLT-20 AC4). The value lives only in this dialog: it is cleared from the dialog data when
 * the dialog closes, never written to a signal of the page, storage or a URL. Closing needs the acknowledgement.
 */
@Component({
  selector: 'ww-api-key-dialog',
  imports: [MatDialogModule],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <h2 mat-dialog-title>{{ title }}</h2>
    <mat-dialog-content>
      <p>{{ t.dlgBody }}</p>
      <div class="ww-card"><label class="ww-sr" for="ww-new-key">{{ t.dlgKeyLabel }}</label>
        <input id="ww-new-key" class="ww-input ww-mono" readonly [value]="key()" (focus)="$any($event.target).select()" /></div>
      <p class="ww-hint">{{ meta }}</p>
      <p role="status" aria-live="polite">{{ copyState() }}</p>
    </mat-dialog-content>
    <mat-dialog-actions align="end">
      <button type="button" class="ww-btn" (click)="copy()">{{ t.copy }}</button>
      <button type="button" class="ww-btn ww-btn--primary" (click)="done()">{{ t.ack }}</button>
    </mat-dialog-actions>
  `,
})
export class ApiKeyDialog {
  readonly t = idn.sa;
  private readonly data = inject<ApiKeyDialogData>(MAT_DIALOG_DATA);
  private readonly ref = inject(MatDialogRef<ApiKeyDialog>);
  readonly key = signal(this.data.created.key);
  readonly copyState = signal('');
  readonly title = fmt(idn.sa.dlgTitle, { name: this.data.accountName });
  readonly meta = fmt(idn.sa.dlgMeta, { expiry: when(this.data.created.expiresAt), scopes: scopesText(this.data.created.scopes) });

  async copy(): Promise<void> {
    try {
      await navigator.clipboard.writeText(this.key());
      this.copyState.set(idn.sa.copied);
    } catch {
      this.copyState.set(idn.sa.copyFailed);
      document.getElementById('ww-new-key')?.focus();
    }
  }

  done(): void {
    this.key.set('');
    this.data.created.key = '';
    this.ref.close(true);
  }
}

/** scr-idn-svcacct-form: add and edit share this form; the edit state has the API key section (PLT-20). */
@Component({
  selector: 'ww-svcacct-form',
  imports: [FormsModule, RouterLink, StateBanner, IdnChip, ErrorSummary, ConflictBanner, FriendlyPipe, ExactPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ s.nav.admin }}</li><li><a routerLink="/admin/service-accounts">{{ t.title }}</a></li><li aria-current="page">{{ account()?.name ?? t.add }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1>{{ account()?.name ?? t.add }}</h1><p class="ww-sub">{{ t.headerNote }}</p></div>
      @if (account(); as a) {
        @if (session.can('service_accounts.administer')) {
          <div class="ww-actions">
            @if (a.status === 'active') { <button type="button" class="ww-btn ww-btn--danger" (click)="setStatus(a, 'disable')">{{ t.disable }}</button> }
            @else { <button type="button" class="ww-btn" (click)="setStatus(a, 'enable')">{{ t.enable }}</button> }
          </div>
        }
      }
    </div>
    @if (notFound()) {
      <div class="ww-empty"><h2>{{ s.common.notFound }}</h2><a class="ww-btn" routerLink="/admin/service-accounts">{{ backText }}</a></div>
    } @else {
      <ww-state [error]="error()" [what]="t.whatOne" [whatData]="t.whatData" (retry)="load()" />
      @if (conflict()) { <ww-idn-conflict [what]="t.whatOne" (reload)="reload()" (overwrite)="save(true)" /> }
      @if (account(); as a) {
        @if (!a.ownerActive) {
          <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span>
            <div><h2>{{ stoppedTitle(a) }}</h2><p>{{ stoppedBody(a) }}</p></div></div>
        } @else if (a.status === 'disabled') {
          <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span>
            <div><h2>{{ disabledTitle(a) }}</h2><p>{{ t.disabledBody }}</p></div></div>
        }
      }
      <ww-idn-summary [errors]="err()" summaryId="sa-summary" />
      @if (ready()) {
        <form data-ww-form="service-accounts-save" class="ww-form" (ngSubmit)="save(false)" novalidate>
          <div class="ww-field" [class.is-invalid]="err()['name']">
            <label for="sa-name">{{ t.name }} <span class="ww-req">{{ s.common.required }}</span></label>
            <input id="sa-name" name="name" class="ww-input" maxlength="120" [(ngModel)]="name" [readonly]="fieldsLocked()"
              [attr.aria-invalid]="!!err()['name']" [attr.aria-describedby]="err()['name'] ? 'sa-name-e' : null" />
            @if (err()['name']) { <span class="ww-error" id="sa-name-e">{{ err()['name'] }}</span> }
          </div>
          <div class="ww-field" [class.is-invalid]="err()['purpose']">
            <label for="sa-purpose">{{ t.purpose }} <span class="ww-req">{{ s.common.required }}</span></label>
            <textarea id="sa-purpose" name="purpose" class="ww-textarea" maxlength="500" [(ngModel)]="purpose" [readonly]="fieldsLocked()"
              [attr.aria-invalid]="!!err()['purpose']" [attr.aria-describedby]="err()['purpose'] ? 'sa-purpose-e' : null"></textarea>
            @if (err()['purpose']) { <span class="ww-error" id="sa-purpose-e">{{ err()['purpose'] }}</span> }
          </div>
          <div class="ww-field" [class.is-invalid]="err()['ownerUserId']">
            <label for="sa-owner">{{ t.owner }} <span class="ww-req">{{ s.common.required }}</span></label>
            <select id="sa-owner" name="owner" class="ww-select" [(ngModel)]="ownerUserId" [disabled]="!canSave()"
              [attr.aria-invalid]="!!err()['ownerUserId']" [attr.aria-describedby]="err()['ownerUserId'] ? 'sa-owner-e' : null">
              <option value="">{{ chooseOwner }}</option>
              @for (u of owners(); track u.id) { <option [value]="u.id">{{ u.fullName }}</option> }
            </select>
            @if (err()['ownerUserId']) { <span class="ww-error" id="sa-owner-e">{{ err()['ownerUserId'] }}</span> }
          </div>
          <fieldset class="ww-fieldset" [class.is-invalid]="err()['scopes']" [attr.aria-describedby]="'sa-scopes-h' + (err()['scopes'] ? ' sa-scopes-e' : '')">
            <legend>{{ t.scopesLegend }} <span class="ww-req">{{ s.common.required }}</span></legend>
            <span class="ww-hint" id="sa-scopes-h">{{ t.scopesHint }}</span>
            @for (sc of available(); track sc) {
              <div class="ww-check"><input type="checkbox" [id]="'sa-sc-' + sc" [name]="'sa-sc-' + sc" [checked]="picked().has(sc)" [disabled]="fieldsLocked()" (change)="flip(sc)" />
                <label [for]="'sa-sc-' + sc">{{ label(sc) }}</label></div>
            }
            @if (err()['scopes']) { <span class="ww-error" id="sa-scopes-e">{{ err()['scopes'] }}</span> }
          </fieldset>
          @if (account(); as a) {
            <dl class="ww-kv"><dt>{{ s.common.status }}</dt><dd><ww-idn-chip [status]="a.ownerActive ? a.status : 'stopped'" [label]="statusLabel(a)" /></dd>
              <dt>{{ c.version }}</dt><dd>{{ versionText(a) }}</dd></dl>
          }
          <div class="ww-formfoot">
            @if (canSave()) { <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ busy() ? c.saving : t.save }}</button> }
            <a class="ww-btn" routerLink="/admin/service-accounts">{{ s.common.cancel }}</a>
          </div>
        </form>

        @if (account(); as a) {
          <section class="ww-card" aria-labelledby="sa-keys-h">
            <h2 id="sa-keys-h">{{ t.keysTitle }}</h2>
            <ww-state [error]="keyError()" what="change" [retryable]="false" />
            <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
              <caption class="ww-sr">{{ t.keysCaption }}</caption>
              <thead><tr><th scope="col">{{ t.keyPrefix }}</th><th scope="col">{{ t.keyLabel }}</th><th scope="col">{{ t.keyScope }}</th><th scope="col">{{ t.created }}</th>
                <th scope="col">{{ t.expiry }}</th><th scope="col">{{ t.lastUsed }}</th><th scope="col">{{ s.common.status }}</th><th scope="col">{{ s.common.actions }}</th></tr></thead>
              <tbody>
                @for (k of a.keys; track k.id) {
                  <tr><td class="ww-mono">{{ k.keyPrefix }}</td><td>{{ k.label || c.dash }}</td><td>{{ scopes(k.scopes) }}</td><td><time [attr.datetime]="k.issuedAt" [title]="k.issuedAt | exact">{{ k.issuedAt | friendly }}</time></td>
                    <td>{{ when(k.expiresAt) }}</td><td>@if (k.lastUsedAt) { <time [attr.datetime]="k.lastUsedAt" [title]="k.lastUsedAt | exact">{{ k.lastUsedAt | friendly }}</time> } @else { {{ t.never }} }</td>
                    <td><ww-idn-chip [status]="k.status" [label]="t.keyStatus[k.status] ?? k.status" /></td>
                    <td>@if (k.status === 'active' && session.can('service_accounts.administer')) {
                      <button type="button" class="ww-btn ww-btn--danger ww-btn-sm" (click)="revokeKey(a, k.id, k.keyPrefix)" [attr.aria-label]="t.revokeKey + ' ' + k.keyPrefix">{{ t.revokeKey }}</button>
                    } @else { {{ c.dash }} }</td></tr>
                } @empty { <tr><td colspan="8">{{ t.noKeys }}</td></tr> }
              </tbody>
            </table></div>
            @if (session.can('service_accounts.administer')) {
              @if (a.status === 'active' && a.ownerActive) {
                <form data-ww-form="service-accounts-create-key" class="ww-form" (ngSubmit)="createKey(a)" novalidate>
                  <h3>{{ t.newKeyTitle }}</h3>
                  <div class="ww-field">
                    <label for="key-label">{{ t.newKeyLabel }} <span class="ww-req">{{ s.common.optional }}</span></label>
                    <input id="key-label" name="keyLabel" class="ww-input" maxlength="100" [(ngModel)]="keyLabel" />
                  </div>
                  <fieldset class="ww-fieldset" [class.is-invalid]="keyErr()['scopes']" [attr.aria-describedby]="'key-scopes-h' + (keyErr()['scopes'] ? ' key-scopes-e' : '')">
                    <legend>{{ t.newKeyScopes }} <span class="ww-req">{{ s.common.required }}</span></legend>
                    <span class="ww-hint" id="key-scopes-h">{{ t.newKeyScopesHint }}</span>
                    @for (sc of a.scopes; track sc) {
                      <div class="ww-check"><input type="checkbox" [id]="'key-sc-' + sc" [name]="'key-sc-' + sc" [checked]="keyScopes().has(sc)" (change)="flipKey(sc)" />
                        <label [for]="'key-sc-' + sc">{{ label(sc) }}</label></div>
                    }
                    @if (keyErr()['scopes']) { <span class="ww-error" id="key-scopes-e">{{ keyErr()['scopes'] }}</span> }
                  </fieldset>
                  <div class="ww-field" [class.is-invalid]="keyErr()['expiresOn']">
                    <label for="key-expiry">{{ t.newKeyExpiry }} <span class="ww-req">{{ s.common.required }}</span></label>
                    <input id="key-expiry" name="keyExpiry" class="ww-input" type="date" [(ngModel)]="keyExpiry"
                      [attr.aria-invalid]="!!keyErr()['expiresOn']" [attr.aria-describedby]="'key-expiry-h' + (keyErr()['expiresOn'] ? ' key-expiry-e' : '')" />
                    <span class="ww-hint" id="key-expiry-h">{{ maxText(a) }}</span>
                    @if (keyErr()['expiresOn']) { <span class="ww-error" id="key-expiry-e">{{ keyErr()['expiresOn'] }}</span> }
                  </div>
                  <div class="ww-actions"><button type="submit" class="ww-btn" [disabled]="keyBusy()">{{ keyBusy() ? t.creatingKey : t.createKey }}</button></div>
                </form>
              } @else {
                <p class="ww-btn-why">{{ t.keyLockedHint }}</p>
              }
            }
            <p class="ww-hint">{{ t.keyOnceHint }} {{ t.headerNote }}</p>
          </section>
        }
      } @else if (!error()) {
        <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ t.loadingOne }}</div></div>
      }
    }
  `,
})
export class ServiceAccountFormPage implements OnInit {
  readonly s = en;
  readonly t = idn.sa;
  readonly c = idn.common;
  readonly session = inject(Session);
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly dialog = inject(MatDialog);
  readonly account = signal<ServiceAccountDetail | null>(null);
  readonly owners = signal<{ id: string; fullName: string }[]>([]);
  readonly available = signal<string[]>([]);
  readonly picked = signal(new Set<string>());
  readonly ready = signal(false);
  readonly notFound = signal(false);
  readonly error = signal<ApiError | null>(null);
  readonly conflict = signal(false);
  readonly err = signal<Record<string, string>>({});
  readonly busy = signal(false);
  private readonly saved = inject(Saved);
  readonly keyErr = signal<Record<string, string>>({});
  readonly keyError = signal<ApiError | null>(null);
  readonly keyBusy = signal(false);
  readonly keyScopes = signal(new Set<string>());
  readonly when = when;
  readonly scopes = scopesText;
  readonly label = scopeLabel;
  readonly chooseOwner = idn.sa.chooseOwner;
  readonly backText = idn.sa.back;
  name = '';
  purpose = '';
  ownerUserId = '';
  keyLabel = '';
  keyExpiry = '';
  private id: string | null = null;

  /** Fields other than the owner are disabled when the account is stopped (owner deactivated), disabled, or the user cannot edit. */
  readonly fieldsLocked = computed(() => {
    const a = this.account();
    if (!a) return !this.session.can('service_accounts.create');
    return !a.ownerActive || a.status === 'disabled' || !this.session.can('service_accounts.edit');
  });
  /** A stopped account can still be saved, to choose a new owner (mockup locked state). */
  readonly canSave = computed(() => {
    const a = this.account();
    if (!a) return this.session.can('service_accounts.create');
    return a.status === 'active' && this.session.can('service_accounts.edit');
  });

  stoppedTitle = (a: ServiceAccountDetail) => fmt(idn.sa.stoppedTitle, { name: a.name });
  stoppedBody = (a: ServiceAccountDetail) => fmt(idn.sa.stoppedBody, { owner: a.ownerName });
  disabledTitle = (a: ServiceAccountDetail) => fmt(idn.sa.disabledTitle, { name: a.name });
  statusLabel = (a: ServiceAccountDetail) => (!a.ownerActive ? idn.sa.stopped : a.status === 'active' ? idn.sa.statusActive : idn.sa.statusDisabled);
  versionText = (a: ServiceAccountDetail) => fmt(idn.common.versionValue, { v: a.rowVersion });
  maxText = (a: ServiceAccountDetail) => fmt(idn.sa.newKeyExpiryHint, { days: a.maxKeyLifetimeDays });

  ngOnInit(): void {
    this.id = this.route.snapshot.paramMap.get('id');
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    this.notFound.set(false);
    try {
      const people = await this.api.get<Page<UserListItem>>('/users', { pageSize: 100, status: 'active' });
      const owners = people.items.map((u) => ({ id: u.id, fullName: u.fullName }));
      if (this.id) {
        const a = await this.api.get<ServiceAccountDetail>(`/service-accounts/${this.id}`);
        this.account.set(a);
        this.available.set(a.availableScopes);
        this.name = a.name;
        this.purpose = a.purpose ?? '';
        this.ownerUserId = a.ownerActive ? a.ownerUserId : '';
        this.picked.set(new Set(a.scopes));
        this.keyScopes.set(new Set(a.scopes));
      } else {
        this.available.set(await this.api.get<string[]>('/service-accounts/scopes'));
        this.ownerUserId = this.session.me()?.user.id ?? '';
      }
      this.owners.set(owners);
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

  flip(sc: string): void {
    const next = new Set(this.picked());
    if (next.has(sc)) next.delete(sc);
    else next.add(sc);
    this.picked.set(next);
  }

  flipKey(sc: string): void {
    const next = new Set(this.keyScopes());
    if (next.has(sc)) next.delete(sc);
    else next.add(sc);
    this.keyScopes.set(next);
  }

  async save(overwrite: boolean): Promise<void> {
    const e: Record<string, string> = {};
    if (!this.name.trim()) e['name'] = idn.sa.nameRequired;
    if (!this.purpose.trim()) e['purpose'] = idn.sa.purposeRequired;
    if (!this.ownerUserId) e['ownerUserId'] = idn.sa.ownerRequired;
    if (this.picked().size === 0) e['scopes'] = idn.sa.scopeRequired;
    this.err.set(e);
    if (Object.keys(e).length) {
      focusSoon('sa-summary');
      return;
    }
    this.busy.set(true);
    this.error.set(null);
    try {
      let rowVersion = this.account()?.rowVersion ?? null;
      if (overwrite && this.id) rowVersion = (await this.api.get<ServiceAccountDetail>(`/service-accounts/${this.id}`)).rowVersion;
      const body = { name: this.name.trim(), purpose: this.purpose.trim(), ownerUserId: this.ownerUserId, scopes: [...this.picked()], rowVersion };
      this.conflict.set(false);
      if (this.id) {
        await this.api.put(`/service-accounts/${this.id}`, body);
        this.saved.saved(fmt(idn.ux.saSaved, { name: body.name }));
        await this.load();
      } else {
        const r = await this.api.post<{ id: string }>('/service-accounts', body);
        this.saved.saved(fmt(idn.ux.saSaved, { name: body.name }));
        await this.router.navigate(['/admin/service-accounts', r.id]);
      }
    } catch (x) {
      this.handle(x as ApiError);
    } finally {
      this.busy.set(false);
    }
  }

  private handle(ex: ApiError): void {
    if (ex.status === 412) {
      this.conflict.set(true);
      focusSoon('ww-conflict');
    } else if (ex.kind === 'validation') {
      this.err.set(ex.fieldErrors());
      focusSoon('sa-summary');
    } else {
      this.error.set(ex);
    }
  }

  async setStatus(a: ServiceAccountDetail, action: 'disable' | 'enable'): Promise<void> {
    const disable = action === 'disable';
    const reason = await confirmWith(this.dialog, {
      title: fmt(disable ? idn.sa.disableTitle : idn.sa.enableTitle, { name: a.name }), body: disable ? idn.sa.disableBody : idn.sa.enableBody,
      records: [a.name], confirmLabel: disable ? idn.sa.disable : idn.sa.enable, danger: disable, reasonLabel: en.common.reason,
    });
    if (typeof reason !== 'string') return;
    this.keyError.set(null);
    try {
      await this.api.post(`/service-accounts/${a.id}/${action}`, { reason });
      await this.load();
    } catch (e) {
      this.keyError.set(e as ApiError);
    }
  }

  async createKey(a: ServiceAccountDetail): Promise<void> {
    const today = todayIn(this.session.me()?.organization.defaultTimeZone ?? 'UTC');
    const e: Record<string, string> = {};
    const expiry = keyExpiryError(this.keyExpiry, today, a.maxKeyLifetimeDays);
    if (expiry) e['expiresOn'] = expiry;
    if (this.keyScopes().size === 0) e['scopes'] = idn.sa.keyScopeRequired;
    this.keyErr.set(e);
    this.keyError.set(null);
    if (Object.keys(e).length) {
      focusSoon(e['scopes'] ? `key-sc-${a.scopes[0]}` : 'key-expiry');
      return;
    }
    this.keyBusy.set(true);
    let created: ApiKeyCreated | null = null;
    try {
      created = await this.api.post<ApiKeyCreated>(`/service-accounts/${a.id}/keys`, { label: this.keyLabel.trim() || null, scopes: [...this.keyScopes()], expiresOn: this.keyExpiry });
    } catch (x) {
      const ex = x as ApiError;
      if (ex.kind === 'validation') this.keyErr.set(ex.fieldErrors());
      else this.keyError.set(ex);
    } finally {
      this.keyBusy.set(false);
    }
    if (!created) return;
    const data: ApiKeyDialogData = { accountName: a.name, created };
    created = null;
    await firstValueFrom(this.dialog.open(ApiKeyDialog, { data, width: '560px', disableClose: true }).afterClosed());
    // the value never outlives the dialog
    data.created.key = '';
    this.keyLabel = '';
    this.keyExpiry = '';
    this.saved.saved(fmt(idn.ux.keyCreated, { name: a.name }));
    await this.load();
  }

  async revokeKey(a: ServiceAccountDetail, keyId: string, prefix: string): Promise<void> {
    const reason = await confirmWith(this.dialog, {
      title: fmt(idn.sa.revokeKeyTitle, { prefix, name: a.name }), body: idn.sa.revokeKeyBody, records: [`${a.name}: ${prefix}`],
      confirmLabel: idn.sa.revokeKey, danger: true, reasonLabel: en.common.reason,
    });
    if (typeof reason !== 'string') return;
    this.keyError.set(null);
    try {
      await this.api.post(`/service-accounts/${a.id}/keys/${keyId}/revoke`, { reason });
      await this.load();
    } catch (e) {
      this.keyError.set(e as ApiError);
    }
  }
}
