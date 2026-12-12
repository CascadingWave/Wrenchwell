import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { rr2 } from '../../core/strings/regulated-records-r2';
import { DirtyTracker } from '../../shell/dirty';
import { Saved } from '../../shell/feedback';
import { StateBanner } from '../../shell/ui';
import { rr3 } from '../../core/strings/regulated-records-r3';
import { fmt } from '../../core/i18n';
import { CREDENTIAL_KINDS, CredentialRequest, REQUEST_STATUSES, list, normalizeRequest, obj, opId, pick, refusalText, str } from './rr-models';
import { SigningLock, normalizeLock } from './rr-models-r3';

const s = rr2.requests;
const s3 = rr3.requests;
const day = (iso: string | null) => (iso ? iso.slice(0, 10) : s.dash);
const kindText = (k: string) => s.kinds[k] ?? s3.kinds[k] ?? k;
const statusText = (st: string) => s.statuses[st] ?? st;
const statusChip = (st: string) => (st === 'pending' ? 'ww-chip--warning' : st === 'applied' ? 'ww-chip--success' : 'ww-chip--neutral');
const validReason = (r: string) => r.length >= 3 && r.length <= 1000;

/**
 * Run 15 R2 (F1602, C2; REC-20): /regulated-records/credential-requests (users.administer). The requests with their person, kind, status,
 * whether the person holds a signing right, whether one administrator applied it alone, and when a pending request expires; a filter by
 * status; the create form (person, kind password_recall or second_factor_reset, reason), prefilled from ?targetUserId=&kind= (the user
 * page's link). The signed-in person is not offered as the target (the server refuses credential_self_target too). Refusals show as a
 * readable banner (request_already_pending, credential_self_target and the others of C2).
 * Run 15 R3 (E3): the kinds factor_deauthorize (a factor of the person is picked, sent as targetFactorId; the person's factors come from
 * GET /users/{id}, and when they cannot be listed the factor id is typed), recovery_codes_void and signing_unlock (an open lock of GET
 * /signing-locks is picked and names the person; prefilled from the signing locks screen's ?targetUserId=&kind=signing_unlock).
 */
@Component({
  selector: 'ww-credential-requests',
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`:host{display:block;min-width:0}.cr-form textarea{width:100%;box-sizing:border-box}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/admin/users">{{ s.crumbAdmin }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="cr-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    <section class="ww-card" aria-labelledby="cr-new-h">
      <h2 id="cr-new-h">{{ s.create }}</h2>
      <form class="ww-form cr-form" data-ww-form="credential-request-create" [attr.aria-label]="s.create" novalidate (submit)="$event.preventDefault(); create()">
        @if (createError(); as m) { <div class="ww-banner ww-banner--error" role="alert" data-testid="request-refused"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ m }}</p></div> }
        <div class="ww-field" [class.is-invalid]="!!errs()['target']"><label for="cr-target">{{ s.target }} <span class="ww-req">{{ s.req }}</span></label>
          <select class="ww-select" id="cr-target" name="targetUserId" [attr.aria-invalid]="errs()['target'] ? 'true' : null" [attr.aria-describedby]="errs()['target'] ? 'cr-target-e' : null"
            (change)="pickTarget($any($event.target).value)">
            <option value="" [selected]="!target()">{{ s.chooseTarget }}</option>
            @for (p of people(); track p.id) { <option [value]="p.id" [selected]="target() === p.id">{{ p.name }}</option> }
          </select>
          @if (errs()['target']) { <span class="ww-error" id="cr-target-e">{{ errs()['target'] }}</span> }</div>
        <div class="ww-field" [class.is-invalid]="!!errs()['kind']"><label for="cr-kind">{{ s.kind }} <span class="ww-req">{{ s.req }}</span></label>
          <select class="ww-select" id="cr-kind" name="kind" [attr.aria-invalid]="errs()['kind'] ? 'true' : null" aria-describedby="cr-kind-h" (change)="pickKind($any($event.target).value)">
            <option value="" [selected]="!kind()"></option>
            @for (k of kinds; track k) { <option [value]="k" [selected]="kind() === k">{{ kindText(k) }}</option> }
          </select>
          <span class="ww-hint" id="cr-kind-h">{{ kindHint() }}</span>
          @if (errs()['kind']) { <span class="ww-error">{{ errs()['kind'] }}</span> }</div>
        @if (kind() === 'factor_deauthorize' && target()) {
          @if (factors(); as fs) {
            <div class="ww-field" [class.is-invalid]="!!errs()['factor']"><label for="cr-factor">{{ s3.factor }} <span class="ww-req">{{ s.req }}</span></label>
              <select class="ww-select" id="cr-factor" name="targetFactorId" [attr.aria-invalid]="errs()['factor'] ? 'true' : null"
                [attr.aria-describedby]="errs()['factor'] ? 'cr-factor-e' : null" (change)="factor.set($any($event.target).value)">
                <option value="" [selected]="!factor()">{{ s3.chooseFactor }}</option>
                @for (f of fs; track f.id) { <option [value]="f.id" [selected]="factor() === f.id">{{ f.label }}</option> }
              </select>
              @if (errs()['factor']) { <span class="ww-error" id="cr-factor-e">{{ errs()['factor'] }}</span> }</div>
          } @else {
            <div class="ww-field" [class.is-invalid]="!!errs()['factor']"><label for="cr-factor">{{ s3.factorId }} <span class="ww-req">{{ s.req }}</span></label>
              <input class="ww-input" id="cr-factor" name="targetFactorId" type="text" maxlength="64" [value]="factor()" [attr.aria-invalid]="errs()['factor'] ? 'true' : null"
                [attr.aria-describedby]="errs()['factor'] ? 'cr-factor-h cr-factor-e' : 'cr-factor-h'" (input)="factor.set($any($event.target).value)" />
              <span class="ww-hint" id="cr-factor-h">{{ s3.factorIdHint }}</span>
              @if (errs()['factor']) { <span class="ww-error" id="cr-factor-e">{{ errs()['factor'] }}</span> }</div>
          }
        }
        @if (kind() === 'signing_unlock') {
          <div class="ww-field" [class.is-invalid]="!!errs()['lock']"><label for="cr-lock">{{ s3.lock }} <span class="ww-req">{{ s.req }}</span></label>
            <select class="ww-select" id="cr-lock" name="signingLock" [attr.aria-invalid]="errs()['lock'] ? 'true' : null"
              [attr.aria-describedby]="errs()['lock'] ? 'cr-lock-e' : null" (change)="pickLock($any($event.target).value)">
              <option value="" [selected]="!lock()">{{ locks().length ? s3.chooseLock : s3.noLocks }}</option>
              @for (l of locks(); track l.id) { <option [value]="l.id" [selected]="lock() === l.id">{{ lockLine(l) }}</option> }
            </select>
            @if (errs()['lock']) { <span class="ww-error" id="cr-lock-e">{{ errs()['lock'] }}</span> }</div>
        }
        <div class="ww-field" [class.is-invalid]="!!errs()['reason']"><label for="cr-reason">{{ s.reason }} <span class="ww-req">{{ s.req }}</span></label>
          <textarea class="ww-input" id="cr-reason" name="reason" rows="2" maxlength="1000" [value]="reason()" [attr.aria-invalid]="errs()['reason'] ? 'true' : null"
            aria-describedby="cr-reason-h" (input)="reason.set($any($event.target).value)"></textarea>
          <span class="ww-hint" id="cr-reason-h">{{ s.reasonHint }}</span>
          @if (errs()['reason']) { <span class="ww-error">{{ errs()['reason'] }}</span> }</div>
        <div class="ww-actions"><button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ s.submit }}</button></div>
      </form>
    </section>
    <form class="ww-filters" role="search" [attr.aria-label]="s.status" (submit)="$event.preventDefault(); load()">
      <div class="ww-field"><label for="cr-st">{{ s.status }}</label>
        <select class="ww-select" id="cr-st" name="status" (change)="status.set($any($event.target).value)">
          <option value="" [selected]="!status()">{{ s.any }}</option>
          @for (k of statuses; track k) { <option [value]="k" [selected]="status() === k">{{ statusText(k) }}</option> }
        </select></div>
      <button type="submit" class="ww-btn">{{ s.apply }}</button>
    </form>
    <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
    @if (rows(); as list) {
      @if (list.length) {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.person }}</th><th scope="col">{{ s.kind }}</th><th scope="col">{{ s.status }}</th><th scope="col">{{ s.signer }}</th>
            <th scope="col">{{ s.requestedBy }}</th><th scope="col">{{ s.expires }}</th><th scope="col"><span class="ww-sr">{{ s.open }}</span></th></tr></thead>
          <tbody>@for (r of list; track r.id) {
            <tr [attr.data-request]="r.id"><td>{{ r.targetName ?? r.targetUserId }}</td><td>{{ kindText(r.kind) }}</td>
              <td><span [class]="'ww-chip ' + chip(r.status)">{{ statusText(r.status) }}</span>
                @if (r.singleAdministrator) { <span class="ww-chip ww-chip--warning">{{ s.singleChip }}</span> }</td>
              <td>{{ r.targetIsSigner ? s.yes : s.no }}</td><td>{{ r.requestedByName ?? s.dash }}</td><td>{{ day(r.expiresAt) }}</td>
              <td><a [routerLink]="['/regulated-records/credential-requests', r.id]" [attr.aria-label]="s.open + ': ' + (r.targetName ?? r.targetUserId)">{{ s.open }}</a></td></tr>
          }</tbody></table></div>
      } @else { <p class="ww-empty">{{ s.none }}</p> }
    } @else if (!error()) { <div class="ww-loading" role="status">{{ s.loading }}</div> }
  `,
})
export class CredentialRequestListPage implements OnInit {
  readonly s = s;
  readonly s3 = s3;
  readonly kinds = CREDENTIAL_KINDS;
  readonly statuses = REQUEST_STATUSES;
  kindText = kindText;
  statusText = statusText;
  chip = statusChip;
  day = day;
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly dirty = inject(DirtyTracker);
  private readonly saved = inject(Saved);
  readonly rows = signal<CredentialRequest[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly status = signal('');
  readonly users = signal<{ id: string; name: string }[]>([]);
  readonly people = computed(() => this.users().filter((p) => p.id !== this.session.me()?.user?.id));
  readonly target = signal('');
  readonly kind = signal('');
  readonly reason = signal('');
  readonly errs = signal<Record<string, string>>({});
  readonly createError = signal<string | null>(null);
  readonly busy = signal(false);
  readonly kindHint = computed(() => s.kindHints[this.kind()] ?? s3.kindHints[this.kind()] ?? s.reasonHint);
  /** Run 15 R3 (E3): the person's factors (null: they could not be listed, the id is typed), the chosen one, the open locks and the chosen one. */
  readonly factors = signal<{ id: string; label: string }[] | null>(null);
  readonly factor = signal('');
  readonly locks = signal<SigningLock[]>([]);
  readonly lock = signal('');
  lockLine = (l: SigningLock) => fmt(s3.lockLine, { name: l.userName ?? l.userId, at: day(l.lockedAt), failures: l.failures ?? s.dash });

  ngOnInit(): void {
    const q = this.route.snapshot.queryParamMap;
    this.target.set(q.get('targetUserId') ?? '');
    const k = q.get('kind') ?? '';
    this.kind.set((CREDENTIAL_KINDS as readonly string[]).includes(k) ? k : '');
    void this.loadPeople();
    void this.load();
    void this.loadForKind();
  }

  pickTarget(id: string): void {
    this.target.set(id);
    this.factor.set('');
    if (this.lock() && this.locks().find((l) => l.id === this.lock())?.userId !== id) this.lock.set('');
    void this.loadForKind();
  }

  pickKind(k: string): void {
    this.kind.set(k);
    void this.loadForKind();
  }

  /** An open lock names the person whose signing it turned off. */
  pickLock(id: string): void {
    this.lock.set(id);
    const l = this.locks().find((x) => x.id === id);
    if (l) this.target.set(l.userId);
  }

  /** Run 15 R3 (E3): reads what the chosen kind needs (the person's factors, or the open signing locks). */
  private async loadForKind(): Promise<void> {
    if (this.kind() === 'factor_deauthorize' && this.target()) {
      const who = this.target();
      this.factors.set([]);
      try {
        const u = obj(await this.api.get<unknown>(`/users/${encodeURIComponent(who)}`));
        const raw = pick(u, 'factors', 'mfaFactors', 'mfa_factors', 'secondFactors', 'second_factors');
        if (this.target() !== who) return;
        this.factors.set(Array.isArray(raw) ? raw.map((x) => {
          const f = obj(x) ?? {};
          const id = str(pick(f, 'id', 'factorId', 'factor_id')) ?? '';
          return { id, label: str(pick(f, 'label', 'name')) ?? str(pick(f, 'kind', 'type')) ?? id };
        }).filter((f) => f.id !== '') : null);
      } catch {
        if (this.target() === who) this.factors.set(null);
      }
    }
    if (this.kind() === 'signing_unlock') {
      try {
        const open = list(await this.api.get<unknown>('/signing-locks')).map(normalizeLock).filter((l) => l.id !== '' && l.open);
        this.locks.set(open);
        if (!this.lock()) {
          const mine = open.filter((l) => l.userId === this.target());
          if (mine.length === 1) this.lock.set(mine[0].id);
        }
      } catch {
        this.locks.set([]);
      }
    }
  }

  async loadPeople(): Promise<void> {
    try {
      const b = await this.api.get<unknown>('/users', { status: 'active', page: 1, pageSize: 100 });
      this.users.set(list(b).map((x) => {
        const u = obj(x) ?? {};
        return { id: str(pick(u, 'id')) ?? '', name: str(pick(u, 'fullName', 'name')) ?? str(pick(u, 'email')) ?? '' };
      }).filter((u) => u.id !== ''));
    } catch {
      this.users.set([]);
    }
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      this.rows.set(list(await this.api.get<unknown>('/credential-requests', { status: this.status() || null })).map(normalizeRequest).filter((r) => r.id !== ''));
    } catch (x) {
      this.rows.set(null);
      this.error.set(x instanceof ApiError ? x : null);
      if (!(x instanceof ApiError)) throw x;
    }
  }

  async create(): Promise<void> {
    if (this.busy()) return;
    const e: Record<string, string> = {};
    const reason = this.reason().trim();
    if (!this.target()) e['target'] = s.targetRequired;
    if (!this.kind()) e['kind'] = s.kindRequired;
    if (!validReason(reason)) e['reason'] = s.reasonRequired;
    if (this.kind() === 'factor_deauthorize' && this.target() && !this.factor().trim()) e['factor'] = s3.factorRequired;
    if (this.kind() === 'signing_unlock' && !this.lock()) e['lock'] = s3.lockRequired;
    this.errs.set(e);
    this.createError.set(null);
    if (Object.keys(e).length) return;
    this.busy.set(true);
    try {
      const body: Record<string, unknown> = { targetUserId: this.target(), kind: this.kind(), reason };
      if (this.kind() === 'factor_deauthorize') body['targetFactorId'] = this.factor().trim();
      const r = normalizeRequest(await this.api.post<unknown>('/credential-requests', body, { 'X-Client-Operation-Id': opId() }));
      this.dirty.clear('credential-request-create');
      this.reason.set('');
      this.saved.saved(r.status === 'applied' ? (r.singleAdministrator ? s.appliedSingle : s.appliedNow) : s.created);
      if (r.id) await this.router.navigate(['/regulated-records/credential-requests', r.id]);
      else await this.load();
    } catch (x) {
      this.createError.set(refusalText(x, s.failed));
    } finally {
      this.busy.set(false);
    }
  }
}

/**
 * Run 15 R2 (F1602, C2): /regulated-records/credential-requests/:id (users.administer). The request; while pending: approve (another
 * administrator; the requester is refused second_administrator_required and the person named is refused too, the server decides), reject
 * with a reason, and withdraw with a reason (offered to the requester only). A refusal shows as a readable banner and the request is read again.
 */
@Component({
  selector: 'ww-credential-request',
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`:host{display:block;min-width:0}.cr-form input{width:100%;box-sizing:border-box}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/admin/users">{{ s.crumbAdmin }}</a></li>
      <li><a routerLink="/regulated-records/credential-requests">{{ s.title }}</a></li><li aria-current="page">{{ s.detail }}</li></ol></nav>
    <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
    @if (req(); as r) {
      <div class="ww-pagehead"><div><h1 id="crd-h" tabindex="-1">{{ kindText(r.kind) }}: {{ r.targetName ?? r.targetUserId }}</h1>
        <p class="ww-sub"><span [class]="'ww-chip ' + chip(r.status)">{{ statusText(r.status) }}</span>
          @if (r.singleAdministrator) { <span class="ww-chip ww-chip--warning">{{ s.singleChip }}</span> }</p></div></div>
      @if (actionError(); as m) { <div class="ww-banner ww-banner--error" role="alert" data-testid="request-refused"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ m }}</p></div> }
      <section class="ww-card" aria-labelledby="crd-d-h">
        <h2 id="crd-d-h">{{ s.detail }}</h2>
        <dl class="ww-kv">
          <dt>{{ s.person }}</dt><dd><a [routerLink]="['/admin/users', r.targetUserId]">{{ r.targetName ?? r.targetUserId }}</a></dd>
          <dt>{{ s.kind }}</dt><dd>{{ kindText(r.kind) }}</dd>
          <dt>{{ s.status }}</dt><dd>{{ statusText(r.status) }}</dd>
          <dt>{{ s.signer }}</dt><dd>{{ r.targetIsSigner ? s.yes : s.no }}</dd>
          <dt>{{ s.single }}</dt><dd>{{ r.singleAdministrator ? s.yes : s.no }}</dd>
          <dt>{{ s.requestReason }}</dt><dd>{{ r.reason ?? s.dash }}</dd>
          <dt>{{ s.requestedBy }}</dt><dd>{{ r.requestedByName ?? s.dash }}</dd>
          <dt>{{ s.requestedAt }}</dt><dd>{{ day(r.requestedAt) }}</dd>
          <dt>{{ s.expires }}</dt><dd>{{ day(r.expiresAt) }}</dd>
          @if (r.decidedAt || r.decidedByName) { <dt>{{ s.decidedBy }}</dt><dd>{{ r.decidedByName ?? s.dash }}</dd><dt>{{ s.decidedAt }}</dt><dd>{{ day(r.decidedAt) }}</dd> }
          @if (r.decisionReason) { <dt>{{ s.decision }}</dt><dd>{{ r.decisionReason }}</dd> }
        </dl>
        @if (r.status === 'pending') {
          <div class="ww-actions">
            <button type="button" class="ww-btn ww-btn--primary" [disabled]="busy()" (click)="approve(r)">{{ s.approve }}</button>
            @if (!isRequester(r)) { <button type="button" class="ww-btn" [disabled]="busy()" (click)="openReason('reject')">{{ s.reject }}</button> }<!-- Run 16 R3 (FX16-1): the requester withdraws -->
            @if (isRequester(r)) { <button type="button" class="ww-btn" [disabled]="busy()" (click)="openReason('withdraw')">{{ s.withdraw }}</button> }
          </div>
          @if (asking(); as a) {
            <form class="ww-form cr-form" [attr.data-ww-form]="'credential-request-' + a" [attr.aria-label]="a === 'reject' ? s.reject : s.withdraw" novalidate
              (submit)="$event.preventDefault(); decide(r, a)">
              <div class="ww-field" [class.is-invalid]="!!reasonErr()"><label for="crd-reason">{{ a === 'reject' ? s.rejectReason : s.withdrawReason }} <span class="ww-req">{{ s.req }}</span></label>
                <input class="ww-input" id="crd-reason" name="reason" type="text" maxlength="1000" [value]="reason()" [attr.aria-invalid]="reasonErr() ? 'true' : null"
                  [attr.aria-describedby]="reasonErr() ? 'crd-reason-e' : null" (input)="reason.set($any($event.target).value)" />
                @if (reasonErr()) { <span class="ww-error" id="crd-reason-e">{{ reasonErr() }}</span> }</div>
              <div class="ww-actions"><button type="button" class="ww-btn" (click)="asking.set(null)">{{ s.cancel }}</button>
                <button type="submit" class="ww-btn ww-btn--danger" [disabled]="busy()">{{ a === 'reject' ? s.reject : s.withdraw }}</button></div>
            </form>
          }
        }
      </section>
      <p><a routerLink="/regulated-records/credential-requests">{{ s.back }}</a></p>
    } @else if (!error()) { <div class="ww-loading" role="status">{{ s.loading }}</div> }
  `,
})
export class CredentialRequestDetailPage implements OnInit {
  readonly s = s;
  kindText = kindText;
  statusText = statusText;
  chip = statusChip;
  day = day;
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly route = inject(ActivatedRoute);
  private readonly dirty = inject(DirtyTracker);
  private readonly saved = inject(Saved);
  readonly req = signal<CredentialRequest | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly actionError = signal<string | null>(null);
  readonly asking = signal<'reject' | 'withdraw' | null>(null);
  readonly reason = signal('');
  readonly reasonErr = signal<string | null>(null);
  readonly busy = signal(false);
  private id = '';
  isRequester = (r: CredentialRequest) => !!r.requestedBy && r.requestedBy === this.session.me()?.user?.id;

  ngOnInit(): void {
    this.id = this.route.snapshot.paramMap.get('id') ?? '';
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      this.req.set(normalizeRequest(await this.api.get<unknown>(`/credential-requests/${encodeURIComponent(this.id)}`)));
    } catch (x) {
      this.req.set(null);
      this.error.set(x instanceof ApiError ? x : null);
      if (!(x instanceof ApiError)) throw x;
    }
  }

  openReason(a: 'reject' | 'withdraw'): void {
    this.asking.set(a);
    this.reason.set('');
    this.reasonErr.set(null);
    setTimeout(() => document.getElementById('crd-reason')?.focus());
  }

  async approve(r: CredentialRequest): Promise<void> {
    await this.post(r, 'approve', {}, s.approved);
  }

  async decide(r: CredentialRequest, a: 'reject' | 'withdraw'): Promise<void> {
    const reason = this.reason().trim();
    if (!validReason(reason)) {
      this.reasonErr.set(s.reasonRequired);
      return;
    }
    this.reasonErr.set(null);
    if (await this.post(r, a, { reason }, a === 'reject' ? s.rejected : s.withdrawn)) {
      this.dirty.clear('credential-request-' + a);
      this.asking.set(null);
      this.reason.set('');
    }
  }

  private async post(r: CredentialRequest, action: string, body: Record<string, unknown>, done: string): Promise<boolean> {
    if (this.busy()) return false;
    this.busy.set(true);
    this.actionError.set(null);
    try {
      await this.api.post(`/credential-requests/${encodeURIComponent(r.id)}/${action}`, body, { 'X-Client-Operation-Id': opId() });
      this.saved.saved(done);
      await this.load();
      return true;
    } catch (x) {
      this.actionError.set(refusalText(x, s.failed));
      if (x instanceof ApiError && x.status === 409) void this.load();
      return false;
    } finally {
      this.busy.set(false);
    }
  }
}
