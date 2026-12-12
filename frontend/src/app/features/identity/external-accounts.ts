import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { StateBanner } from '../../shell/ui';
import { WoDialog } from '../work-orders/dialog';
import { ExternalAccount, OperationIds, Ref, TypeRef, listOf, recordTypes, refs, sentence } from './r4-models';
import { r4 } from './r4-strings';

const EMAIL = /^[^\s@]+@[^\s@]+\.[^\s@]+$/;
const statusText = (s: string) => r4.ext.statuses[s] ?? s;

/** Site and record type names of an account (the view's own names first, then the session's sites and the pack record types). */
class AccountNames {
  readonly types = signal<TypeRef[]>([]);
  constructor(api: Api, private readonly session: Session) {
    void recordTypes(api).then((l) => this.types.set(l));
  }
  sites(a: ExternalAccount): string {
    if (a.siteNames?.length) return a.siteNames.join(', ');
    const mine = this.session.me()?.sites ?? [];
    return (a.siteIds ?? []).map((id) => mine.find((s) => s.id === id)?.name ?? id).join(', ') || r4.common.dash;
  }
  recordTypes(a: ExternalAccount): string {
    return (a.recordTypeCodes ?? []).map((c) => this.types().find((t) => t.code === c)?.name ?? c).join(', ') || r4.common.dash;
  }
}

/**
 * scr-idn-external-list (/admin/identity/external-accounts; PEN-33, K526, users.view): the external_read accounts with their sites, record
 * types, expiry and status. "New external account" needs users.administer.
 */
@Component({
  selector: 'ww-external-list',
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/admin/users">{{ c.crumb }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1>{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      <div class="ww-mainaction">
        @if (canAdminister) { <a class="ww-btn ww-btn--primary" routerLink="/admin/identity/external-accounts/new">{{ s.newAccount }}</a> }
        @else { <button type="button" class="ww-btn" disabled aria-describedby="ext-new-why">{{ s.newAccount }}</button><span class="ww-mainaction-why" id="ext-new-why">{{ s.newWhy }}</span> }
      </div>
    </div>
    <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
    @if (rows(); as list) {
      @if (list.length === 0) { <div class="ww-empty"><h2>{{ s.none }}</h2><p>{{ s.noneBody }}</p></div> }
      @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.name }}</th><th scope="col">{{ s.email }}</th><th scope="col">{{ s.sites }}</th><th scope="col">{{ s.recordTypes }}</th>
            <th scope="col">{{ s.expiresOn }}</th><th scope="col">{{ s.status }}</th></tr></thead>
          <tbody>@for (a of list; track a.id) {
            <tr><td><a [routerLink]="['/admin/identity/external-accounts', a.id]">{{ a.name }}</a></td><td>{{ a.email }}</td><td>{{ names.sites(a) }}</td>
              <td>{{ names.recordTypes(a) }}</td><td>{{ a.expiresOn ?? c.dash }}</td><td>{{ status(a.status) }}</td></tr>
          }</tbody></table></div>
      }
    } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class ExternalListPage implements OnInit {
  readonly s = r4.ext;
  readonly c = r4.common;
  private readonly api = inject(Api);
  private readonly ops = new OperationIds(); // Run 9 R4: X-Client-Operation-Id per submit
  private readonly session = inject(Session);
  readonly canAdminister = this.session.can('users.administer');
  readonly names = new AccountNames(this.api, this.session);
  readonly rows = signal<ExternalAccount[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  status = statusText;

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      this.rows.set(listOf<ExternalAccount>(await this.api.get<unknown>('/external-accounts')));
    } catch (e) {
      this.error.set(e as ApiError);
    }
  }
}

/**
 * scr-idn-external-detail (/admin/identity/external-accounts/new needs users.administer; /:id needs users.view; PEN-33-AC1/AC2/AC4): the new
 * form (name, email, a view-only role, sites, record types, the record date range, the expiry date); the account, its extension history,
 * Extend (new expiry, reason; an expired account comes back) and End now (the user deactivate route, a reason). The lifetime limit and the
 * view-only check are the server's (rules as data): its sentence is shown.
 */
@Component({
  selector: 'ww-external-detail',
  imports: [RouterLink, StateBanner, WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.ext-acts{display:flex;flex-wrap:wrap;gap:var(--ww-s2)}.ext-dialog .ww-input,.ext-dialog .ww-textarea{width:100%;max-width:100%;box-sizing:border-box}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/admin/identity/external-accounts">{{ s.title }}</a></li>
      <li aria-current="page">{{ isNew ? s.newTitle : (account()?.name ?? '') }}</li></ol></nav>
    @if (isNew) {
      <div class="ww-pagehead"><div><h1>{{ s.newTitle }}</h1><p class="ww-sub">{{ s.newIntro }}</p></div></div>
      @if (created(); as a) {
        <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span>
          <div><p>{{ s.created }}</p>@if (a.acceptPath) { <p><code>{{ a.acceptPath }}</code></p> }
            <p><a class="ww-btn ww-btn-sm" [routerLink]="['/admin/identity/external-accounts', a.id]">{{ s.open }}</a></p></div></div>
      }
      <div class="ww-card">
        @if (formError(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ f }}</p></div> }
        <form data-ww-form="external-account" class="ww-form" (submit)="$event.preventDefault(); create()" novalidate>
          <div class="ww-field" [class.is-invalid]="err()['name']"><label for="ext-name">{{ s.name }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="ext-name" name="name" type="text" maxlength="200" autocomplete="off" [value]="name()" (input)="name.set($any($event.target).value)" />
            @if (err()['name']) { <span class="ww-error">{{ err()['name'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="err()['email']"><label for="ext-email">{{ s.email }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="ext-email" name="email" type="email" maxlength="254" autocomplete="off" [value]="email()" (input)="email.set($any($event.target).value)" />
            @if (err()['email']) { <span class="ww-error">{{ err()['email'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="err()['role']"><label for="ext-role">{{ s.role }} <span class="ww-req">{{ c.req }}</span></label>
            <select class="ww-select" id="ext-role" name="roleId" (change)="role.set($any($event.target).value)">
              <option value="" [selected]="!role()">{{ s.chooseRole }}</option>
              @for (r of roles(); track r.id) { <option [value]="r.id" [selected]="role() === r.id">{{ r.name }}</option> }
            </select>@if (err()['role']) { <span class="ww-error">{{ err()['role'] }}</span> }</div>
          <fieldset class="ww-field" [class.is-invalid]="err()['sites']"><legend>{{ s.sites }} <span class="ww-req">{{ c.req }}</span></legend>
            @for (x of sites(); track x.id) {
              <div class="ww-check"><input type="checkbox" [id]="'ext-site-' + x.id" [value]="x.id" [checked]="siteIds().includes(x.id)" (change)="toggle(siteIds, x.id, $any($event.target).checked)" />
                <label [for]="'ext-site-' + x.id">{{ x.name }}</label></div>
            }
            @if (err()['sites']) { <span class="ww-error">{{ err()['sites'] }}</span> }</fieldset>
          <fieldset class="ww-field" [class.is-invalid]="err()['types']"><legend>{{ s.recordTypes }} <span class="ww-req">{{ c.req }}</span></legend>
            @for (t of names.types(); track t.code) {
              <div class="ww-check"><input type="checkbox" [id]="'ext-type-' + t.code" [value]="t.code" [checked]="typeCodes().includes(t.code)" (change)="toggle(typeCodes, t.code, $any($event.target).checked)" />
                <label [for]="'ext-type-' + t.code">{{ t.name }}</label></div>
            } @empty { <p class="ww-hint">{{ s.allTypes }}</p> }
            @if (err()['types']) { <span class="ww-error">{{ err()['types'] }}</span> }</fieldset>
          <div class="ww-field" [class.is-invalid]="err()['range']"><label for="ext-from">{{ s.recordsFrom }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" id="ext-from" name="dateFrom" type="date" [value]="from()" (input)="from.set($any($event.target).value)" /></div>
          <div class="ww-field" [class.is-invalid]="err()['range']"><label for="ext-to">{{ s.recordsTo }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" id="ext-to" name="dateTo" type="date" [value]="to()" (input)="to.set($any($event.target).value)" />
            @if (err()['range']) { <span class="ww-error">{{ err()['range'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="err()['expires']"><label for="ext-expires">{{ s.expiresOn }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="ext-expires" name="expiresOn" type="date" [value]="expires()" (input)="expires.set($any($event.target).value)" />
            @if (err()['expires']) { <span class="ww-error">{{ err()['expires'] }}</span> }</div>
          <div class="ww-formfoot"><button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ busy() ? c.saving : s.create }}</button></div>
        </form>
      </div>
    } @else {
      @if (loadError(); as e) { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
      @else if (account(); as a) {
        <div class="ww-pagehead">
          <div><h1>{{ a.name }}</h1><p class="ww-sub">{{ a.email }}</p></div>
          <div class="ext-acts">
            @if (canAdminister && (a.status === 'active' || a.status === 'expired')) { <button type="button" class="ww-btn" (click)="ask('extend')">{{ s.extend }}</button> }
            @if (canAdminister && a.status === 'active') { <button type="button" class="ww-btn ww-btn--danger" (click)="ask('end')">{{ s.endNow }}</button> }
          </div>
        </div>
        @if (notice(); as n) { <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ n }}</p></div> }
        @if (a.status === 'deactivated') { <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span><p>{{ s.closedNote }}</p></div> }
        <div class="ww-card"><dl class="ww-kv">
          <dt>{{ s.status }}</dt><dd>{{ status(a.status) }}</dd>
          <dt>{{ s.role }}</dt><dd>{{ a.roleName ?? c.dash }}</dd>
          <dt>{{ s.sites }}</dt><dd>{{ names.sites(a) }}</dd>
          <dt>{{ s.recordTypes }}</dt><dd>{{ names.recordTypes(a) }}</dd>
          <dt>{{ s.recordsFrom }}</dt><dd>{{ a.dateFrom ?? c.dash }}</dd>
          <dt>{{ s.recordsTo }}</dt><dd>{{ a.dateTo ?? c.dash }}</dd>
          <dt>{{ s.expiresOn }}</dt><dd>{{ a.expiresOn ?? c.dash }}</dd>
          <dt>{{ s.extensions }}</dt><dd>{{ a.extensionCount }}</dd>
          @if (a.lastExtensionReason) { <dt>{{ s.lastReason }}</dt><dd>{{ a.lastExtensionReason }}</dd> }
          @if (a.deactivatedAt) { <dt>{{ s.deactivatedAt }}</dt><dd>{{ a.deactivatedAt.slice(0, 10) }}</dd> }
          @if (a.deactivatedReason) { <dt>{{ s.deactivatedReason }}</dt><dd>{{ a.deactivatedReason }}</dd> }
        </dl></div>
        @if (a.extensions) {
          <section class="ww-card" aria-labelledby="ext-h-h"><h2 id="ext-h-h">{{ s.history }}</h2>
            @if (a.extensions.length) {
              <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ s.history }}</caption>
                <thead><tr><th scope="col">{{ s.at }}</th><th scope="col">{{ s.by }}</th><th scope="col">{{ s.from }}</th><th scope="col">{{ s.to }}</th><th scope="col">{{ c.reason }}</th></tr></thead>
                <tbody>@for (x of a.extensions; track $index) {
                  <tr><td><time [attr.datetime]="x.at">{{ x.at.slice(0, 10) }}</time></td><td>{{ x.byName ?? c.dash }}</td><td>{{ x.oldExpiresOn ?? c.dash }}</td>
                    <td>{{ x.newExpiresOn ?? c.dash }}</td><td>{{ x.reason ?? c.dash }}</td></tr>
                }</tbody></table></div>
            } @else { <p>{{ s.noHistory }}</p> }
          </section>
        }
        @switch (asking()) {
          @case ('extend') {
            <ww-wo-dialog [heading]="s.extendTitle" [intro]="s.extendIntro" (dismissed)="dismiss('external-extend')">
              <form data-ww-form="external-extend" class="ww-form ext-dialog" (submit)="$event.preventDefault(); extend(a)" novalidate>
                @if (dialogError(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ f }}</p></div> }
                <div class="ww-field" [class.is-invalid]="err()['expires']"><label for="ext-x-expires">{{ s.newExpiry }} <span class="ww-req">{{ c.req }}</span></label>
                  <input class="ww-input" id="ext-x-expires" name="newExpiresOn" type="date" [value]="expires()" (input)="expires.set($any($event.target).value)" />
                  @if (err()['expires']) { <span class="ww-error">{{ err()['expires'] }}</span> }</div>
                <div class="ww-field" [class.is-invalid]="err()['reason']"><label for="ext-x-reason">{{ c.reason }} <span class="ww-req">{{ c.req }}</span></label>
                  <textarea class="ww-textarea" id="ext-x-reason" name="reason" rows="3" maxlength="1000" [value]="reason()" (input)="reason.set($any($event.target).value)"></textarea>
                  @if (err()['reason']) { <span class="ww-error" role="alert">{{ err()['reason'] }}</span> }</div>
                <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="dismiss('external-extend')">{{ c.cancel }}</button>
                  <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.extend }}</button></div>
              </form>
            </ww-wo-dialog>
          }
          @case ('end') {
            <ww-wo-dialog [heading]="s.endTitle" [intro]="s.endIntro" (dismissed)="dismiss('external-end')">
              <form data-ww-form="external-end" class="ww-form ext-dialog" (submit)="$event.preventDefault(); end(a)" novalidate>
                @if (dialogError(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ f }}</p></div> }
                <div class="ww-field" [class.is-invalid]="err()['reason']"><label for="ext-e-reason">{{ c.reason }} <span class="ww-req">{{ c.req }}</span></label>
                  <textarea class="ww-textarea" id="ext-e-reason" name="reason" rows="3" maxlength="1000" [value]="reason()" (input)="reason.set($any($event.target).value)"></textarea>
                  @if (err()['reason']) { <span class="ww-error" role="alert">{{ err()['reason'] }}</span> }</div>
                <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="dismiss('external-end')">{{ c.cancel }}</button>
                  <button type="submit" class="ww-btn ww-btn--danger" [disabled]="busy()">{{ s.endNow }}</button></div>
              </form>
            </ww-wo-dialog>
          }
        }
      } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
    }
  `,
})
export class ExternalDetailPage implements OnInit {
  readonly s = r4.ext;
  readonly c = r4.common;
  private readonly api = inject(Api);
  private readonly ops = new OperationIds(); // Run 9 R4: X-Client-Operation-Id per submit
  private readonly route = inject(ActivatedRoute);
  private readonly destroyRef = inject(DestroyRef);
  private readonly dirty = inject(DirtyTracker);
  readonly session = inject(Session);
  readonly canAdminister = this.session.can('users.administer');
  readonly names = new AccountNames(this.api, this.session);
  isNew = false;
  private id = '';
  readonly account = signal<ExternalAccount | null>(null);
  readonly created = signal<ExternalAccount | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly formError = signal<string | null>(null);
  readonly dialogError = signal<string | null>(null);
  readonly notice = signal<string | null>(null);
  readonly busy = signal(false);
  readonly err = signal<Record<string, string>>({});
  readonly asking = signal<'extend' | 'end' | null>(null);
  readonly roles = signal<Ref[]>([]);
  /** The row version of the account's user (the deactivate route asks for it); read when End now is opened. */
  private readonly userRowVersion = signal<number | null>(null);
  readonly name = signal('');
  readonly email = signal('');
  readonly role = signal('');
  readonly siteIds = signal<string[]>([]);
  readonly typeCodes = signal<string[]>([]);
  readonly from = signal('');
  readonly to = signal('');
  readonly expires = signal('');
  readonly reason = signal('');
  readonly sites = computed(() => this.session.me()?.sites ?? []);
  status = statusText;

  ngOnInit(): void {
    const sub = this.route.paramMap.subscribe((p) => {
      const id = p.get('id');
      this.isNew = !id || id === 'new';
      this.id = id ?? '';
      if (this.isNew) void refs(this.api, '/roles', { status: 'active' }).then((l) => this.roles.set(l));
      else void this.load();
    });
    this.destroyRef.onDestroy(() => sub.unsubscribe());
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    try {
      this.account.set(await this.api.get<ExternalAccount>(`/external-accounts/${this.id}`));
    } catch (e) {
      this.loadError.set(e as ApiError);
    }
  }

  toggle(list: { update(fn: (v: string[]) => string[]): void }, value: string, on: boolean): void {
    list.update((l) => (on ? [...new Set([...l, value])] : l.filter((x) => x !== value)));
  }

  async create(): Promise<void> {
    const e: Record<string, string> = {};
    if (!this.name().trim()) e['name'] = this.s.nameRequired;
    if (!EMAIL.test(this.email().trim())) e['email'] = this.s.emailRequired;
    if (!this.role()) e['role'] = this.s.roleRequired;
    if (!this.siteIds().length) e['sites'] = this.s.sitesRequired;
    if (!this.typeCodes().length) e['types'] = this.s.typesRequired;
    if (this.from() && this.to() && this.to() < this.from()) e['range'] = this.s.rangeInvalid;
    if (!this.expires()) e['expires'] = this.s.expiresRequired;
    this.err.set(e);
    if (Object.keys(e).length || this.busy()) return;
    this.busy.set(true);
    this.formError.set(null);
    this.created.set(null);
    try {
      const made = await this.ops.run('external-account', (h) => this.api.post<ExternalAccount>('/external-accounts', {
        name: this.name().trim(), email: this.email().trim(), roleId: this.role(), siteIds: this.siteIds(), recordTypeCodes: this.typeCodes(),
        dateFrom: this.from() || null, dateTo: this.to() || null, expiresOn: this.expires(),
      }, h));
      this.dirty.clear('external-account');
      this.created.set(made);
    } catch (x) {
      this.formError.set(sentence(x, this.c.failed));
    } finally {
      this.busy.set(false);
    }
  }

  ask(what: 'extend' | 'end'): void {
    this.dialogError.set(null);
    this.err.set({});
    this.reason.set('');
    this.expires.set(what === 'extend' ? (this.account()?.expiresOn ?? '') : '');
    this.asking.set(what);
    const a = this.account();
    if (what === 'end' && a) {
      this.userRowVersion.set(a.userRowVersion ?? null);
      if (a.userRowVersion === undefined || a.userRowVersion === null) {
        void this.api.get<{ rowVersion: number }>(`/users/${a.userId}`).then((u) => this.userRowVersion.set(u?.rowVersion ?? null), () => undefined);
      }
    }
  }

  dismiss(key: string): void {
    this.dirty.clear(key);
    this.asking.set(null);
  }

  async extend(a: ExternalAccount): Promise<void> {
    const e: Record<string, string> = {};
    if (!this.expires()) e['expires'] = this.s.expiresRequired;
    if (this.reason().trim().length < 3) e['reason'] = this.c.reasonRequired;
    this.err.set(e);
    if (Object.keys(e).length) return;
    await this.dialogWrite('external-extend', () => this.ops.run('external-extend', (h) => this.api.post(`/external-accounts/${a.id}/extend`, { newExpiresOn: this.expires(), reason: this.reason().trim(), rowVersion: a.rowVersion }, h)),
      this.s.extended);
  }

  /** End now: the user deactivate route (K526: the account is a user of kind external_read); the server checks the row version. */
  async end(a: ExternalAccount): Promise<void> {
    const reason = this.reason().trim();
    this.err.set(reason.length < 3 ? { reason: this.c.reasonRequired } : {});
    if (reason.length < 3) return;
    await this.dialogWrite('external-end', () => this.api.post(`/users/${a.userId}/deactivate`, { reason, rowVersion: this.userRowVersion() }), this.s.ended);
  }

  private async dialogWrite(key: string, call: () => Promise<unknown>, done: string): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.dialogError.set(null);
    this.notice.set(null);
    try {
      await call();
      this.dirty.clear(key);
      this.asking.set(null);
      this.notice.set(done);
      await this.load();
    } catch (x) {
      this.dialogError.set(sentence(x, this.c.failed));
    } finally {
      this.busy.set(false);
    }
  }
}

