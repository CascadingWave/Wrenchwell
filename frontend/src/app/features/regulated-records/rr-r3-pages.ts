import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { rr3 } from '../../core/strings/regulated-records-r3';
import { Saved } from '../../shell/feedback';
import { StateBanner } from '../../shell/ui';
import { ExactPipe } from '../../shell/when';
import { OpApi } from '../work-orders/op-api';
import { list, obj, opId, pick, refusalText, str } from './rr-models';
import { RrExternalSigners } from './rr-r4-pages'; // Run 15 R4 (REC-52)
import {
  CHECK_RESULTS, CredentialCheck, SIGNATURES_REPORT, SIGNATURE_STATUSES, SignatureRow, SigningLock, UUID, inspectionSetBody, lockRecordLink, normalizeCheck,
  normalizeLock, normalizeSignatureRow, rowsOf,
} from './rr-models-r3';

const L = rr3.locks;
const unlockQuery = (l: SigningLock) => ({ targetUserId: l.userId, kind: 'signing_unlock' });

/**
 * Run 15 R3 (REC-33, E4): /regulated-records/signing-locks (users.administer). The open signing locks (who, the record of the Nth failed
 * attempt, when, how many failures) and the cleared ones; an open lock is cleared only through a signing unlock credential request, so the
 * row links the request form prefilled with the person and the kind. Read only.
 */
@Component({
  selector: 'ww-rr-signing-locks',
  imports: [RouterLink, StateBanner, ExactPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`:host{display:block;min-width:0}td{overflow-wrap:anywhere}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/regulated-records/settings">{{ s.crumb }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="sl-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
    @if (rows(); as list) {
      @if (list.length) {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.person }}</th><th scope="col">{{ s.record }}</th><th scope="col">{{ s.lockedAt }}</th><th scope="col">{{ s.failures }}</th>
            <th scope="col">{{ s.state }}</th><th scope="col"><span class="ww-sr">{{ s.view }}</span></th></tr></thead>
          <tbody>@for (l of list; track l.id) {
            <tr [attr.data-lock]="l.id"><td>{{ l.userName ?? l.userId }}</td>
              <td>@if (link(l); as to) { <a [routerLink]="to">{{ l.recordLabel ?? l.recordType }}</a> } @else { {{ l.recordLabel ?? l.recordType ?? s.dash }} }</td>
              <td>@if (l.lockedAt) { <time [attr.datetime]="l.lockedAt">{{ l.lockedAt | exact }}</time> } @else { {{ s.dash }} }</td>
              <td>{{ l.failures ?? s.dash }}</td>
              <td><span [class]="'ww-chip ' + (l.open ? 'ww-chip--warning' : 'ww-chip--neutral')">{{ l.open ? s.open : s.cleared }}</span></td>
              <td><div class="ww-rowact"><a class="ww-btn ww-btn-sm" [routerLink]="['/regulated-records/signing-locks', l.id]" [attr.aria-label]="s.view + ': ' + (l.userName ?? l.userId)">{{ s.view }}</a>
                @if (l.open) { <a class="ww-btn ww-btn-sm" routerLink="/regulated-records/credential-requests" [queryParams]="unlock(l)">{{ s.clear }}</a> }</div></td></tr>
          }</tbody></table></div>
      } @else { <p class="ww-empty">{{ s.none }}</p> }
    } @else if (!error()) { <div class="ww-loading" role="status">{{ s.loading }}</div> }
  `,
})
export class SigningLocksPage implements OnInit {
  readonly s = L;
  link = lockRecordLink;
  unlock = unlockQuery;
  private readonly api = inject(Api);
  readonly rows = signal<SigningLock[] | null>(null);
  readonly error = signal<ApiError | null>(null);

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      const all = list(await this.api.get<unknown>('/signing-locks')).map(normalizeLock).filter((l) => l.id !== '');
      this.rows.set([...all.filter((l) => l.open), ...all.filter((l) => !l.open)]);
    } catch (x) {
      this.rows.set(null);
      this.error.set(x instanceof ApiError ? x : null);
      if (!(x instanceof ApiError)) throw x;
    }
  }
}

/** Run 15 R3 (E4): /regulated-records/signing-locks/:id (users.administer): one lock (GET /signing-locks/{id}); another organization's id is not found. */
@Component({
  selector: 'ww-rr-signing-lock',
  imports: [RouterLink, StateBanner, ExactPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/regulated-records/settings">{{ s.crumb }}</a></li>
      <li><a routerLink="/regulated-records/signing-locks">{{ s.title }}</a></li><li aria-current="page">{{ s.detail }}</li></ol></nav>
    <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
    @if (lock(); as l) {
      <div class="ww-pagehead"><div><h1 id="sld-h" tabindex="-1">{{ s.detail }}: {{ l.userName ?? l.userId }}</h1>
        <p class="ww-sub"><span [class]="'ww-chip ' + (l.open ? 'ww-chip--warning' : 'ww-chip--neutral')">{{ l.open ? s.open : s.cleared }}</span></p></div></div>
      <section class="ww-card" aria-labelledby="sld-d-h">
        <h2 id="sld-d-h">{{ s.detail }}</h2>
        <dl class="ww-kv">
          <dt>{{ s.person }}</dt><dd><a [routerLink]="['/admin/users', l.userId]">{{ l.userName ?? l.userId }}</a></dd>
          <dt>{{ s.record }}</dt><dd>@if (link(l); as to) { <a [routerLink]="to">{{ l.recordLabel ?? l.recordType }}</a> } @else { {{ l.recordLabel ?? l.recordType ?? s.dash }} }</dd>
          <dt>{{ s.lockedAt }}</dt><dd>@if (l.lockedAt) { <time [attr.datetime]="l.lockedAt">{{ l.lockedAt | exact }}</time> } @else { {{ s.dash }} }</dd>
          <dt>{{ s.failures }}</dt><dd>{{ l.failures ?? s.dash }}</dd>
          <dt>{{ s.window }}</dt><dd>{{ l.windowMinutes ?? s.dash }}</dd>
          @if (!l.open) {
            <dt>{{ s.clearedAt }}</dt><dd>@if (l.clearedAt) { <time [attr.datetime]="l.clearedAt">{{ l.clearedAt | exact }}</time> }</dd>
            <dt>{{ s.clearedBy }}</dt><dd>@if (l.clearedByRequestId) { <a [routerLink]="['/regulated-records/credential-requests', l.clearedByRequestId]">{{ l.clearedByRequestId }}</a> } @else { {{ s.dash }} }</dd>
          }
        </dl>
        @if (l.open) { <div class="ww-actions"><a class="ww-btn ww-btn--primary" routerLink="/regulated-records/credential-requests" [queryParams]="unlock(l)">{{ s.clear }}</a></div> }
      </section>
      <p><a routerLink="/regulated-records/signing-locks">{{ s.back }}</a></p>
    } @else if (!error()) { <div class="ww-loading" role="status">{{ s.what }}</div> }
  `,
})
export class SigningLockDetailPage implements OnInit {
  readonly s = L;
  link = lockRecordLink;
  unlock = unlockQuery;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  readonly lock = signal<SigningLock | null>(null);
  readonly error = signal<ApiError | null>(null);

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      this.lock.set(normalizeLock(await this.api.get<unknown>(`/signing-locks/${encodeURIComponent(this.route.snapshot.paramMap.get('id') ?? '')}`)));
    } catch (x) {
      this.lock.set(null);
      this.error.set(x instanceof ApiError ? x : null);
      if (!(x instanceof ApiError)) throw x;
    }
  }
}

const C = rr3.checks;

/**
 * Run 15 R3 (REC-34, E5): /regulated-records/credential-checks (users.administer): GET /credential-checks?result= (with no result the server
 * lists the failed, lapsed and not testable people). Read only; a person completes their own check under My account.
 */
@Component({
  selector: 'ww-rr-credential-checks',
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/regulated-records/settings">{{ L.crumb }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="cc-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    <form class="ww-filters" role="search" [attr.aria-label]="s.result" (submit)="$event.preventDefault(); load()">
      <div class="ww-field"><label for="cc-r">{{ s.result }}</label>
        <select class="ww-select" id="cc-r" name="result" (change)="result.set($any($event.target).value)">
          <option value="" [selected]="!result()">{{ s.any }}</option>
          @for (k of results; track k) { <option [value]="k" [selected]="result() === k">{{ s.results[k] }}</option> }
        </select></div>
      <button type="submit" class="ww-btn">{{ s.apply }}</button>
    </form>
    <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
    @if (rows(); as list) {
      @if (list.length) {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.person }}</th><th scope="col">{{ s.result }}</th><th scope="col">{{ s.reason }}</th><th scope="col">{{ s.dueOn }}</th></tr></thead>
          <tbody>@for (c of list; track c.id) {
            <tr [attr.data-check]="c.id">
              <td>@if (c.userId) { <a [routerLink]="['/admin/users', c.userId]">{{ c.userName ?? c.userId }}</a> } @else { {{ c.userName ?? s.dash }} }</td>
              <td><span [class]="'ww-chip ' + chip(c.result)">{{ s.results[c.result] ?? c.result }}</span></td>
              <td>{{ c.reasonCode ? (s.reasons[c.reasonCode] ?? c.reasonCode) : s.dash }}</td><td>{{ c.dueOn ?? s.dash }}</td></tr>
          }</tbody></table></div>
      } @else { <p class="ww-empty">{{ s.none }}</p> }
    } @else if (!error()) { <div class="ww-loading" role="status">{{ s.loading }}</div> }
  `,
})
export class CredentialChecksPage implements OnInit {
  readonly s = C;
  readonly L = L;
  readonly results = CHECK_RESULTS;
  private readonly api = inject(Api);
  readonly result = signal('');
  readonly rows = signal<CredentialCheck[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  chip = (r: string) => (r === 'passed' ? 'ww-chip--success' : r === 'pending' || r === 'not_testable' ? 'ww-chip--neutral' : 'ww-chip--warning');

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      this.rows.set(list(await this.api.get<unknown>('/credential-checks', { result: this.result() || null })).map(normalizeCheck).filter((c): c is CredentialCheck => !!c));
    } catch (x) {
      this.rows.set(null);
      this.error.set(x instanceof ApiError ? x : null);
      if (!(x instanceof ApiError)) throw x;
    }
  }
}

const R = rr3.review;

/**
 * Run 15 R3 (REC-35, E6): /regulated-records/access-review (users.administer). The due state (GET /access-reviews/due) and the start action:
 * POST /access-reviews with an operation id answers the access_review pack record (a replay or a second administrator gets the same one),
 * which opens for the snapshot, the changes made and the signature. The product only reminds; a person starts and signs the review.
 */
@Component({
  selector: 'ww-rr-access-review',
  imports: [RouterLink, StateBanner, ExactPipe, RrExternalSigners],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/regulated-records/settings">{{ s.crumb }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="ar-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
    @if (due(); as d) {
      <section class="ww-card" aria-labelledby="ar-d-h" data-testid="review-due">
        <h2 id="ar-d-h">{{ s.state }}</h2>
        @if (d.state === 'not_set') { <p>{{ s.notSet }}</p> }
        <dl class="ww-kv">
          <dt>{{ s.state }}</dt><dd><span [class]="'ww-chip ' + (d.state === 'overdue' ? 'ww-chip--danger' : d.state === 'due' ? 'ww-chip--warning' : 'ww-chip--neutral')">{{ s.states[d.state] ?? d.state }}</span></dd>
          <dt>{{ s.dueOn }}</dt><dd>{{ d.dueOn ?? s.dash }}</dd>
          <dt>{{ s.lastClosed }}</dt><dd>@if (d.lastClosedAt) { <time [attr.datetime]="d.lastClosedAt">{{ d.lastClosedAt | exact }}</time> } @else { {{ s.dash }} }</dd>
        </dl>
        @if (failure(); as m) { <div class="ww-banner ww-banner--error" role="alert" data-testid="review-refused"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ m }}</p></div> }
        <div class="ww-actions"><button type="button" class="ww-btn ww-btn--primary" [disabled]="busy()" (click)="start()">{{ s.start }}</button></div>
      </section>
    } @else if (!error()) { <div class="ww-loading" role="status">{{ s.loading }}</div> }
    <!-- Run 15 R4 (REC-52, PD14): the sign-only external signers the review covers -->
    <ww-rr-external-signers />
  `,
})
export class AccessReviewPage implements OnInit {
  readonly s = R;
  private readonly api = inject(Api);
  private readonly router = inject(Router);
  private readonly saved = inject(Saved);
  readonly due = signal<{ dueOn: string | null; state: string; lastClosedAt: string | null } | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  private op = opId();

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      const b = obj(await this.api.get<unknown>('/access-reviews/due'));
      this.due.set({ dueOn: str(pick(b, 'dueOn', 'due_on')), state: str(pick(b, 'state')) ?? 'not_set', lastClosedAt: str(pick(b, 'lastClosedAt', 'last_closed_at')) });
    } catch (x) {
      this.due.set(null);
      this.error.set(x instanceof ApiError ? x : null);
      if (!(x instanceof ApiError)) throw x;
    }
  }

  async start(): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.failure.set(null);
    try {
      const id = str(pick(obj(await this.api.post<unknown>('/access-reviews', {}, { 'X-Client-Operation-Id': this.op })), 'id', 'recordId', 'record_id'));
      this.op = opId();
      this.saved.saved(R.started);
      if (id) await this.router.navigate(['/records/pack', 'access_review', id]);
      else await this.load();
    } catch (x) {
      if (!(x instanceof ApiError) || x.status >= 400) this.op = opId();
      this.failure.set(refusalText(x, R.failed));
    } finally {
      this.busy.set(false);
    }
  }
}

const S = rr3.search;

/**
 * Run 15 R3 (REC-40, E10): /regulated-records/signatures (reports.view). The pack_signatures rows of the signed-record report (GET
 * /reports/regulated_records.signatures_by_signer/rows) by printed name, signer user id, meaning, record type, status (valid or content
 * changed after signing) and date range; each row opens its record. "Copy these records" (records.export) posts the same filter as an
 * inspection copy request (E7) and points to the packets list.
 */
@Component({
  selector: 'ww-rr-signature-search',
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`:host{display:block;min-width:0}td{overflow-wrap:anywhere}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/regulated-records/settings">{{ s.crumb }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="ss-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    <form class="ww-filters" role="search" [attr.aria-label]="s.title" novalidate (submit)="$event.preventDefault(); search()">
      <div class="ww-field"><label for="ss-n">{{ s.name }}</label>
        <input class="ww-input" id="ss-n" name="signerName" type="search" maxlength="200" [value]="name()" (input)="name.set($any($event.target).value)" /></div>
      <div class="ww-field" [class.is-invalid]="!!errs()['user']"><label for="ss-u">{{ s.userId }}</label>
        <input class="ww-input" id="ss-u" name="signerUserId" type="text" maxlength="36" [value]="userId()" [attr.aria-invalid]="errs()['user'] ? 'true' : null"
          [attr.aria-describedby]="errs()['user'] ? 'ss-u-e' : null" (input)="userId.set($any($event.target).value)" />
        @if (errs()['user']) { <span class="ww-error" id="ss-u-e">{{ errs()['user'] }}</span> }</div>
      <div class="ww-field"><label for="ss-m">{{ s.meaning }}</label>
        <input class="ww-input" id="ss-m" name="meaning" type="text" maxlength="100" [value]="meaning()" (input)="meaning.set($any($event.target).value)" /></div>
      <div class="ww-field"><label for="ss-t">{{ s.recordType }}</label>
        <select class="ww-select" id="ss-t" name="recordType" (change)="recordType.set($any($event.target).value)">
          <option value="" [selected]="!recordType()">{{ s.any }}</option>
          @for (t of types(); track t.code) { <option [value]="t.code" [selected]="recordType() === t.code">{{ t.name }}</option> }
        </select></div>
      <div class="ww-field"><label for="ss-s">{{ s.status }}</label>
        <select class="ww-select" id="ss-s" name="status" (change)="status.set($any($event.target).value)">
          <option value="" [selected]="!status()">{{ s.any }}</option>
          @for (k of statuses; track k) { <option [value]="k" [selected]="status() === k">{{ st[k] }}</option> }
        </select></div>
      <div class="ww-field"><label for="ss-f">{{ s.from }}</label>
        <input class="ww-input" id="ss-f" name="from" type="date" [value]="from()" (input)="from.set($any($event.target).value)" (change)="from.set($any($event.target).value)" /></div>
      <div class="ww-field" [class.is-invalid]="!!errs()['to']"><label for="ss-to">{{ s.to }}</label>
        <input class="ww-input" id="ss-to" name="to" type="date" [value]="to()" [attr.aria-invalid]="errs()['to'] ? 'true' : null" [attr.aria-describedby]="errs()['to'] ? 'ss-to-e' : null"
          (input)="to.set($any($event.target).value)" (change)="to.set($any($event.target).value)" />
        @if (errs()['to']) { <span class="ww-error" id="ss-to-e">{{ errs()['to'] }}</span> }</div>
      <button type="submit" class="ww-btn">{{ s.apply }}</button>
    </form>
    <ww-state [error]="error()" [what]="s.what" (retry)="search()" />
    @if (loading()) { <div class="ww-loading" role="status">{{ s.loading }}</div> }
    @if (rows(); as list) {
      @if (list.length) {
        @if (canExport) {
          <div class="ww-actions">
            <button type="button" class="ww-btn ww-btn--primary" [disabled]="busy()" (click)="copy()">{{ s.copy }}</button>
          </div>
        }
        @if (copyNote(); as m) { <p class="ww-hint" role="status">{{ m }} <a routerLink="/reports/packets">{{ s.openPackets }}</a></p> }
        @if (copyError(); as m) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ m }}</p></div> }
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.record }}</th><th scope="col">{{ s.signer }}</th><th scope="col">{{ s.meaning }}</th><th scope="col">{{ s.signedAt }}</th>
            <th scope="col">{{ s.status }}</th></tr></thead>
          <tbody>@for (r of list; track r.signatureId) {
            <tr [attr.data-signature]="r.signatureId">
              <td>@if (r.recordType && r.recordId) { <a [routerLink]="['/records/pack', r.recordType, r.recordId]">{{ r.title ?? r.recordId }}</a> } @else { {{ r.title ?? r.recordId }} }</td>
              <td>{{ r.signerName ?? r.signerUserId ?? s.dash }}</td><td>{{ r.meaning ?? s.dash }}</td><td>{{ r.signedAt ?? s.dash }}</td>
              <td><span [class]="'ww-chip ' + (r.status === 'valid' ? 'ww-chip--success' : 'ww-chip--warning')">{{ r.status ? (st[r.status] ?? r.status) : s.dash }}</span></td></tr>
          }</tbody></table></div>
      } @else { <p class="ww-empty">{{ s.none }}</p> }
    }
  `,
})
export class SignatureSearchPage implements OnInit {
  readonly s = S;
  readonly st = rr3.statuses;
  readonly statuses = SIGNATURE_STATUSES;
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  readonly canExport = inject(Session).can('records.export');
  readonly types = signal<{ code: string; name: string }[]>([]);
  readonly name = signal('');
  readonly userId = signal('');
  readonly meaning = signal('');
  readonly recordType = signal('');
  readonly status = signal('');
  readonly from = signal('');
  readonly to = signal('');
  readonly errs = signal<Record<string, string>>({});
  readonly rows = signal<SignatureRow[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly loading = signal(false);
  readonly busy = signal(false);
  readonly copyNote = signal<string | null>(null);
  readonly copyError = signal<string | null>(null);
  /** The filter of the rows on screen (the copy posts exactly this). */
  private searched: { name: string; userId: string; meaning: string; recordType: string; status: string; from: string; to: string } | null = null;
  private copyOp = opId();

  ngOnInit(): void {
    this.api.get<unknown>('/pack-records/types').then(
      (b) => this.types.set(list(b).map((x) => {
        const t = obj(x) ?? {};
        return { code: str(pick(t, 'code')) ?? '', name: str(pick(t, 'name')) ?? str(pick(t, 'code')) ?? '' };
      }).filter((t) => t.code !== '')),
      () => this.types.set([]),
    );
  }

  async search(): Promise<void> {
    const e: Record<string, string> = {};
    const uid = this.userId().trim();
    if (uid && !UUID.test(uid)) e['user'] = S.idInvalid;
    if (this.from() && this.to() && this.to() < this.from()) e['to'] = S.dateOrder;
    this.errs.set(e);
    if (Object.keys(e).length) return;
    const f = { name: this.name().trim(), userId: uid, meaning: this.meaning().trim(), recordType: this.recordType(), status: this.status(), from: this.from(), to: this.to() };
    this.loading.set(true);
    this.error.set(null);
    this.copyNote.set(null);
    this.copyError.set(null);
    try {
      const b = await this.api.get<unknown>(`/reports/${SIGNATURES_REPORT}/rows`, {
        from: f.from || null, to: f.to || null, signerUserId: f.userId || null, signerName: f.name || null, status: f.status || null,
        meaning: f.meaning || null, recordType: f.recordType || null,
      });
      this.rows.set(rowsOf(b).map(normalizeSignatureRow).filter((r) => r.signatureId !== ''));
      this.searched = f;
      this.copyOp = opId();
    } catch (x) {
      this.rows.set(null);
      this.searched = null;
      this.error.set(x instanceof ApiError ? x : null);
      if (!(x instanceof ApiError)) throw x;
    } finally {
      this.loading.set(false);
    }
  }

  /** "Copy these records": the inspection set request with the filter of the rows shown (both dates needed: the set is bounded). */
  async copy(): Promise<void> {
    const f = this.searched;
    if (!f || this.busy()) return;
    this.copyNote.set(null);
    this.copyError.set(null);
    if (!f.from || !f.to) {
      this.copyError.set(S.copyNeedsDates);
      return;
    }
    const types = f.recordType ? [f.recordType] : [...new Set((this.rows() ?? []).map((r) => r.recordType).filter((t): t is string => !!t))];
    const body = inspectionSetBody({ recordTypeCodes: types, from: f.from, to: f.to, signerUserId: f.userId, meaning: f.meaning, status: f.status, siteId: '' }, ['readable', 'electronic']);
    this.busy.set(true);
    try {
      await this.op.post('/exports', body, this.copyOp);
      this.copyOp = opId();
      this.copyNote.set(fmt(S.copied, {}));
    } catch (x) {
      this.copyError.set(refusalText(x, S.failed));
      if (!(x instanceof ApiError) || x.status > 0) this.copyOp = opId();
    } finally {
      this.busy.set(false);
    }
  }
}
