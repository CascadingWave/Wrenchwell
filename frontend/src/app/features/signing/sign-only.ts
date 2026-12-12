import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { sg } from '../../core/strings/signing';
import { DirtyTracker } from '../../shell/dirty';
import { StateBanner } from '../../shell/ui';
import { localInZone, zonedToMs } from '../assets/models';
import { when } from '../records/common';
import { WoDialog } from '../work-orders/dialog';
import { SignOnlyAccount, SlotRule, TypeRef, listOf, sentence, siteZone } from './sig-models';
import { signingRefusalText } from '../regulated-records/rr-models'; // Run 15 R4 (REC-52, D5): external_signer_part11_refused at account creation

const STATUS: Record<string, string> = { active: sg.signOnly.active, expired: sg.signOnly.expired, deactivated: sg.signOnly.deactivated };
const statusText = (s: string) => STATUS[s] ?? s;
const EMAIL = /^[^\s@]+@[^\s@]+\.[^\s@]+$/;

/** The record types and slot rules the account screens name a slot by (pack_records.view; read only when the person holds it). */
class SlotNames {
  readonly types = signal<TypeRef[]>([]);
  readonly rules = signal<SlotRule[]>([]);
  constructor(private readonly api: Api, can: boolean) {
    if (!can) return;
    void this.api.get<unknown>('/pack-records/types').then((b) => this.types.set(listOf<TypeRef>(b).map((t) => ({ code: t.code, name: t.name }))), () => undefined);
    void this.api.get<unknown>('/signing/slot-rules').then((b) => this.rules.set(listOf<SlotRule>(b)), () => undefined);
  }
  type(a: Pick<SignOnlyAccount, 'recordTypeCode' | 'recordTypeName'>): string {
    return a.recordTypeName ?? this.types().find((t) => t.code === a.recordTypeCode)?.name ?? a.recordTypeCode ?? sg.common.dash;
  }
  slot(a: Pick<SignOnlyAccount, 'recordTypeCode' | 'slotNo' | 'slotLabel'>): string {
    if (a.slotNo === null || a.slotNo === undefined) return sg.common.dash;
    const label = a.slotLabel ?? this.rules().find((r) => r.recordTypeCode === a.recordTypeCode && r.slotNo === a.slotNo)?.label;
    return label ? `${fmt(sg.common.slotN, { n: a.slotNo })} - ${label}` : fmt(sg.common.slotN, { n: a.slotNo });
  }
}

/**
 * scr-sign-only-list (/admin/people/sign-only; PEN-25, K526, users.view): name, email, status, record type, slot and expiry (site zone).
 * "New sign-only account" needs users.administer.
 */
@Component({
  selector: 'ww-sign-only-list',
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/admin/users">{{ s.crumb }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1>{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      <div class="ww-mainaction">
        @if (canAdminister) { <a class="ww-btn ww-btn--primary" routerLink="/admin/people/sign-only/new">{{ s.newAccount }}</a> }
        @else { <button type="button" class="ww-btn" disabled aria-describedby="so-new-why">{{ s.newAccount }}</button><span class="ww-mainaction-why" id="so-new-why">{{ s.newWhy }}</span> }
      </div>
    </div>
    <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
    @if (rows(); as list) {
      @if (list.length === 0) { <div class="ww-empty"><h2>{{ s.none }}</h2><p>{{ s.noneBody }}</p></div> }
      @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.name }}</th><th scope="col">{{ s.email }}</th><th scope="col">{{ s.status }}</th><th scope="col">{{ s.type }}</th>
            <th scope="col">{{ s.slot }}</th><th scope="col">{{ s.expires }}</th></tr></thead>
          <tbody>@for (a of list; track a.id) {
            <tr><td><a [routerLink]="['/admin/people/sign-only', a.id]">{{ a.name }}</a></td><td>{{ a.email }}</td><td>{{ status(a.status) }}</td><td>{{ names.type(a) }}</td>
              <td>{{ names.slot(a) }}</td><td><time [attr.datetime]="a.expiresAt">{{ whenOf(a.expiresAt) }}</time></td></tr>
          }</tbody></table></div>
      }
    } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class SignOnlyListPage implements OnInit {
  readonly s = sg.signOnly;
  readonly c = sg.common;
  private readonly api = inject(Api);
  readonly session = inject(Session);
  readonly canAdminister = this.session.can('users.administer');
  readonly names = new SlotNames(this.api, this.session.can('pack_records.view'));
  readonly rows = signal<SignOnlyAccount[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  status = statusText;
  whenOf = (v: string) => when(v);

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      this.rows.set(listOf<SignOnlyAccount>(await this.api.get<unknown>('/sign-only-accounts')));
    } catch (e) {
      this.error.set(e as ApiError);
    }
  }
}

/**
 * scr-sign-only-detail (/admin/people/sign-only/new needs users.administer; /admin/people/sign-only/:id needs users.view; PEN-25-AC1/AC3/AC4):
 * the new form (name, email, record type, slot, expiry in the site zone); the account's fields; Extend (new expiry, reason) and Deactivate
 * (reason) for an active account (users.administer). An expired or deactivated account is never reactivated.
 */
@Component({
  selector: 'ww-sign-only-detail',
  imports: [RouterLink, StateBanner, WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.so-acts{display:flex;flex-wrap:wrap;gap:var(--ww-s2)}.so-dialog .ww-input,.so-dialog .ww-textarea{width:100%;max-width:100%;box-sizing:border-box}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/admin/people/sign-only">{{ s.title }}</a></li>
      <li aria-current="page">{{ isNew ? s.newTitle : (account()?.name ?? '') }}</li></ol></nav>
    @if (isNew) {
      <div class="ww-pagehead"><div><h1>{{ s.newTitle }}</h1><p class="ww-sub">{{ s.newIntro }}</p></div></div>
      @if (created(); as a) {
        <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span>
          <div><p>{{ s.created }}</p>@if (a.acceptPath) { <p><code>{{ a.acceptPath }}</code></p> }
            <p><a class="ww-btn ww-btn-sm" [routerLink]="['/admin/people/sign-only', a.id]">{{ s.open }}</a></p></div></div>
      }
      <div class="ww-card">
        @if (formError(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ f }}</p></div> }
        <form data-ww-form="sign-only" class="ww-form" (submit)="$event.preventDefault(); create()" novalidate>
          <div class="ww-field" [class.is-invalid]="err()['name']"><label for="so-name">{{ s.name }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="so-name" name="name" type="text" maxlength="200" autocomplete="off" [value]="name()" (input)="name.set($any($event.target).value)" />
            @if (err()['name']) { <span class="ww-error">{{ err()['name'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="err()['email']"><label for="so-email">{{ s.email }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="so-email" name="email" type="email" maxlength="254" autocomplete="off" [value]="email()" (input)="email.set($any($event.target).value)" />
            @if (err()['email']) { <span class="ww-error">{{ err()['email'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="err()['type']"><label for="so-type">{{ s.type }} <span class="ww-req">{{ c.req }}</span></label>
            <select class="ww-select" id="so-type" name="recordTypeCode" (change)="type.set($any($event.target).value); slot.set('')">
              <option value="" [selected]="!type()">{{ s.chooseType }}</option>
              @for (t of names.types(); track t.code) { <option [value]="t.code" [selected]="type() === t.code">{{ t.name }}</option> }
            </select>@if (err()['type']) { <span class="ww-error">{{ err()['type'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="err()['slot']"><label for="so-slot">{{ s.slot }} <span class="ww-req">{{ c.req }}</span></label>
            <select class="ww-select" id="so-slot" name="slotNo" [attr.aria-describedby]="cap() ? 'so-slot-h' : null" (change)="slot.set($any($event.target).value)">
              <option value="" [selected]="!slot()">{{ s.chooseSlot }}</option>
              @for (r of slots(); track r.id) { <option [value]="r.slotNo" [selected]="slot() === '' + r.slotNo">{{ slotText(r) }}</option> }
            </select>@if (cap(); as d) { <span class="ww-hint" id="so-slot-h">{{ capHint(d) }}</span> }
            @if (err()['slot']) { <span class="ww-error">{{ err()['slot'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="err()['expires']"><label for="so-expires">{{ s.expires }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="so-expires" name="expiresAt" type="datetime-local" [value]="expires()" aria-describedby="so-expires-h" (input)="expires.set($any($event.target).value)" />
            <span class="ww-hint" id="so-expires-h">{{ zoneNote }}</span>
            @if (err()['expires']) { <span class="ww-error">{{ err()['expires'] }}</span> }</div>
          <div class="ww-formfoot"><button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ busy() ? c.saving : s.create }}</button></div>
        </form>
      </div>
    } @else {
      @if (loadError(); as e) { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
      @else if (account(); as a) {
        <div class="ww-pagehead">
          <div><h1>{{ a.name }}</h1><p class="ww-sub">{{ a.email }}</p></div>
          <div class="so-acts">
            @if (canAdminister && a.status === 'active') {
              <button type="button" class="ww-btn" (click)="ask('extend')">{{ s.extend }}</button>
              <button type="button" class="ww-btn" (click)="ask('deactivate')">{{ s.deactivate }}</button>
            }
          </div>
        </div>
        @if (notice(); as n) { <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ n }}</p></div> }
        @if (a.status !== 'active') { <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span><p>{{ s.closedNote }}</p></div> }
        <div class="ww-card"><dl class="ww-kv">
          <dt>{{ s.status }}</dt><dd>{{ status(a.status) }}</dd>
          <dt>{{ s.type }}</dt><dd>{{ names.type(a) }}</dd>
          <dt>{{ s.slot }}</dt><dd>{{ names.slot(a) }}</dd>
          <dt>{{ s.expires }}</dt><dd><time [attr.datetime]="a.expiresAt">{{ whenOf(a.expiresAt) }}</time></dd>
          <dt>{{ s.extended }}</dt><dd>{{ a.extendedCount }}</dd>
          @if (a.lastExtensionReason) { <dt>{{ s.lastReason }}</dt><dd>{{ a.lastExtensionReason }}</dd> }
          @if (a.deactivatedAt) { <dt>{{ s.deactivatedAt }}</dt><dd><time [attr.datetime]="a.deactivatedAt">{{ whenOf(a.deactivatedAt) }}</time></dd> }
          @if (a.deactivatedReason) { <dt>{{ s.deactivatedReason }}</dt><dd>{{ a.deactivatedReason }}</dd> }
        </dl></div>
        @switch (asking()) {
          @case ('extend') {
            <ww-wo-dialog [heading]="s.extendTitle" [intro]="s.extendIntro" (dismissed)="dismiss('sign-only-extend')">
              <form data-ww-form="sign-only-extend" class="ww-form so-dialog" (submit)="$event.preventDefault(); extend(a)" novalidate>
                @if (dialogError(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ f }}</p></div> }
                <div class="ww-field" [class.is-invalid]="err()['expires']"><label for="so-x-expires">{{ s.newExpiry }} <span class="ww-req">{{ c.req }}</span></label>
                  <input class="ww-input" id="so-x-expires" name="expiresAt" type="datetime-local" [value]="expires()" aria-describedby="so-x-expires-h" (input)="expires.set($any($event.target).value)" />
                  <span class="ww-hint" id="so-x-expires-h">{{ zoneNote }}</span>
                  @if (err()['expires']) { <span class="ww-error">{{ err()['expires'] }}</span> }</div>
                <div class="ww-field" [class.is-invalid]="err()['reason']"><label for="so-x-reason">{{ c.reason }} <span class="ww-req">{{ c.req }}</span></label>
                  <textarea class="ww-textarea" id="so-x-reason" name="reason" rows="3" maxlength="1000" [value]="reason()" (input)="reason.set($any($event.target).value)"></textarea>
                  @if (err()['reason']) { <span class="ww-error">{{ err()['reason'] }}</span> }</div>
                <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="dismiss('sign-only-extend')">{{ c.cancel }}</button>
                  <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.extend }}</button></div>
              </form>
            </ww-wo-dialog>
          }
          @case ('deactivate') {
            <ww-wo-dialog [heading]="s.deactivateTitle" [intro]="s.deactivateIntro" (dismissed)="dismiss('sign-only-deactivate')">
              <form data-ww-form="sign-only-deactivate" class="ww-form so-dialog" (submit)="$event.preventDefault(); deactivate(a)" novalidate>
                @if (dialogError(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ f }}</p></div> }
                <div class="ww-field" [class.is-invalid]="err()['reason']"><label for="so-d-reason">{{ c.reason }} <span class="ww-req">{{ c.req }}</span></label>
                  <textarea class="ww-textarea" id="so-d-reason" name="reason" rows="3" maxlength="1000" [value]="reason()" (input)="reason.set($any($event.target).value)"></textarea>
                  @if (err()['reason']) { <span class="ww-error">{{ err()['reason'] }}</span> }</div>
                <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="dismiss('sign-only-deactivate')">{{ c.cancel }}</button>
                  <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.deactivate }}</button></div>
              </form>
            </ww-wo-dialog>
          }
        }
      } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
    }
  `,
})
export class SignOnlyDetailPage implements OnInit {
  readonly s = sg.signOnly;
  readonly c = sg.common;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly destroyRef = inject(DestroyRef);
  private readonly dirty = inject(DirtyTracker);
  readonly session = inject(Session);
  readonly canAdminister = this.session.can('users.administer');
  // the new form always asks the types and slots (the API decides; an account is only made by users.administer holders)
  readonly names = new SlotNames(this.api, this.session.can('pack_records.view') || this.route.snapshot.paramMap.get('id') === 'new' || !this.route.snapshot.paramMap.get('id'));
  readonly zone = siteZone(this.session);
  readonly zoneNote = fmt(sg.signOnly.zoneNote, { zone: this.zone });
  isNew = false;
  private id = '';
  readonly account = signal<SignOnlyAccount | null>(null);
  readonly created = signal<SignOnlyAccount | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly formError = signal<string | null>(null);
  readonly dialogError = signal<string | null>(null);
  readonly notice = signal<string | null>(null);
  readonly busy = signal(false);
  readonly err = signal<Record<string, string>>({});
  readonly asking = signal<'extend' | 'deactivate' | null>(null);
  readonly name = signal('');
  readonly email = signal('');
  readonly type = signal('');
  readonly slot = signal('');
  readonly expires = signal('');
  readonly reason = signal('');
  /** The slots of the chosen record type (every type's slots, named by type, until one is chosen). */
  readonly slots = computed(() => {
    const all = [...this.names.rules()].sort((a, b) => a.recordTypeCode.localeCompare(b.recordTypeCode) || a.slotNo - b.slotNo);
    return this.type() ? all.filter((r) => r.recordTypeCode === this.type()) : all;
  });
  readonly cap = computed(() => (this.type() ? (this.slots().find((r) => String(r.slotNo) === this.slot())?.signOnlyMaxDays ?? null) : null));
  slotText = (r: SlotRule) => (this.type() ? `${r.slotNo} - ${r.label}` : `${r.slotNo} - ${r.label} (${this.names.type({ recordTypeCode: r.recordTypeCode, recordTypeName: r.recordTypeName })})`);
  capHint = (d: number) => fmt(sg.signOnly.capHint, { days: d });
  status = statusText;
  whenOf = (v: string) => when(v);

  ngOnInit(): void {
    const sub = this.route.paramMap.subscribe((p) => {
      const id = p.get('id');
      this.isNew = !id || id === 'new';
      this.id = id ?? '';
      if (!this.isNew) void this.load();
    });
    this.destroyRef.onDestroy(() => sub.unsubscribe());
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    try {
      this.account.set(await this.api.get<SignOnlyAccount>(`/sign-only-accounts/${this.id}`));
    } catch (e) {
      this.loadError.set(e as ApiError);
    }
  }

  private instant(local: string): string | null {
    const ms = zonedToMs(local, this.zone);
    return Number.isNaN(ms) ? null : new Date(ms).toISOString();
  }

  async create(): Promise<void> {
    const e: Record<string, string> = {};
    if (!this.name().trim()) e['name'] = this.s.nameRequired;
    if (!EMAIL.test(this.email().trim())) e['email'] = this.s.emailRequired;
    if (!this.type()) e['type'] = this.s.typeRequired;
    if (!this.slot()) e['slot'] = this.s.slotRequired;
    const at = this.instant(this.expires());
    if (!at) e['expires'] = this.s.expiresRequired;
    this.err.set(e);
    if (Object.keys(e).length || this.busy()) return;
    this.busy.set(true);
    this.formError.set(null);
    this.created.set(null);
    try {
      const made = await this.api.post<SignOnlyAccount>('/sign-only-accounts', {
        name: this.name().trim(), email: this.email().trim(), recordTypeCode: this.type(), slotNo: Number(this.slot()), expiresAt: at,
      });
      this.dirty.clear('sign-only');
      this.created.set(made);
      this.name.set('');
      this.email.set('');
      this.expires.set('');
    } catch (x) {
      this.formError.set(signingRefusalText(x) ?? sentence(x, this.c.failed));
    } finally {
      this.busy.set(false);
    }
  }

  ask(what: 'extend' | 'deactivate'): void {
    this.dialogError.set(null);
    this.err.set({});
    this.reason.set('');
    const a = this.account();
    this.expires.set(what === 'extend' && a ? localInZone(Date.parse(a.expiresAt), this.zone) : '');
    this.asking.set(what);
  }

  dismiss(key: string): void {
    this.dirty.clear(key);
    this.asking.set(null);
  }

  async extend(a: SignOnlyAccount): Promise<void> {
    const e: Record<string, string> = {};
    const at = this.instant(this.expires());
    if (!at) e['expires'] = this.s.expiresRequired;
    if (this.reason().trim().length < 3) e['reason'] = this.c.reasonRequired;
    this.err.set(e);
    if (Object.keys(e).length) return;
    await this.dialogWrite('sign-only-extend', () => this.api.post(`/sign-only-accounts/${a.id}/extend`, { expiresAt: at, reason: this.reason().trim() }), this.s.extendedNotice);
  }

  async deactivate(a: SignOnlyAccount): Promise<void> {
    const reason = this.reason().trim();
    this.err.set(reason.length < 3 ? { reason: this.c.reasonRequired } : {});
    if (reason.length < 3) return;
    await this.dialogWrite('sign-only-deactivate', () => this.api.post(`/sign-only-accounts/${a.id}/deactivate`, { reason }), this.s.deactivatedNotice);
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
