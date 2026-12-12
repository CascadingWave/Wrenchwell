import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { OpApi } from '../work-orders/op-api';
import { OpAttempt, REPORTS_FORMS, detailOf, fieldErrors, formatDate, formatWhen } from './reports-models';
import { ServiceAccountItem, WebhookEventType, WebhookPull, WebhookSecretShown, WebhookSubscription, itemsOf } from './reports-r4';
import { rpt } from './reports-strings';
import { rpt4 } from './reports-strings-r4';

type Ask = 'pause' | 'revoke' | 'rotate';

/**
 * scr-wh-subscriptions "Webhooks and events" (/reports/webhooks; PLT-30-AC1..AC6, C-09). Pull only: the product never calls the address
 * (push is not enabled); a tool collects signed events with GET /api/v1/events?after= and its service account key. GET /webhooks (never the
 * secret: the last four characters only), GET /webhooks/event-types (the server's labels), GET /service-accounts (who pulls). Create (POST
 * /webhooks) and Rotate secret show the secret ONCE in a panel that forgets it on "I have saved it"; Pause asks a reason, Resume posts at
 * once, Revoke is confirmed (final). Every write carries the row version and an operation id. The pull log of a subscription (GET
 * /webhooks/{id}/deliveries) lists served and acknowledged ranges, times and counts, never a payload. Managing needs reports.administer and
 * service_accounts.administer (the server checks both).
 */
@Component({
  selector: 'ww-rpt-webhooks',
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.rpt-form{max-width:640px;min-width:0}.rpt-form .ww-input,.rpt-form .ww-select,.rpt-form .ww-textarea{width:100%;max-width:100%;box-sizing:border-box}
    fieldset{border:0;padding:0;margin:0 0 var(--ww-s3);min-width:0}.rpt-checks{list-style:none;margin:0;padding:0;display:grid;gap:var(--ww-s1)}
    td{overflow-wrap:anywhere}.rpt-acts{display:flex;flex-wrap:wrap;gap:var(--ww-s2)}.rpt-secret{overflow-wrap:anywhere;font-size:1.05rem}`],
  template: `
    <nav class="ww-crumbs" [attr.aria-label]="c.breadcrumb"><ol><li>{{ c.reports }}&ngsp;</li><li><a routerLink="/reports/api">{{ r.api.title }}</a>&ngsp;</li>
      <li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      <div class="ww-actions">
        <a class="ww-btn" routerLink="/reports/api">{{ s.apiDocs }}</a>
        @if (canManage()) { @if (!formOpen()) { <button type="button" class="ww-btn ww-btn--primary" (click)="openForm()">{{ s.add }}</button> } }
        @else { <span><button type="button" class="ww-btn ww-btn--primary" disabled aria-describedby="wh-new-why">{{ s.add }}</button>
          <span class="ww-hint" id="wh-new-why"><span aria-hidden="true">&#128274;</span> {{ s.manageWhy }}</span></span> }
      </div>
    </div>
    <div class="ww-banner ww-banner--locked" role="note"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span>
      <div><h2>{{ s.pullTitle }}</h2><p>{{ s.pullBody }}</p></div></div>
    @if (secret(); as sec) {
      <section class="ww-card" role="dialog" aria-modal="false" aria-labelledby="wh-sec-h">
        <h2 id="wh-sec-h" tabindex="-1">{{ secretTitle(sec) }}</h2>
        <p>{{ s.secretBody }}</p>
        <p><code class="rpt-secret">{{ sec.secret }}</code></p>
        <div class="ww-formfoot">
          <button type="button" class="ww-btn" (click)="copy(sec.secret)">{{ s.copy }}</button>
          <button type="button" class="ww-btn ww-btn--primary" (click)="forget()">{{ s.saved }}</button>
        </div>
      </section>
    }
    @if (formOpen()) {
      <section class="ww-card" aria-labelledby="wh-form-h">
        <h2 id="wh-form-h">{{ s.formTitle }}</h2>
        <form class="ww-form rpt-form" [attr.data-ww-form]="f.webhook" novalidate (submit)="$event.preventDefault(); create()">
          @if (failure(); as fl) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ fl }}</p></div></div> }
          @let e = errs();
          <div class="ww-field" [class.is-invalid]="!!e['name']"><label for="wh-name">{{ s.fName }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="wh-name" name="name" maxlength="120" [value]="name()" (input)="name.set($any($event.target).value); drop('name')"
              [attr.aria-invalid]="e['name'] ? 'true' : null" [attr.aria-describedby]="e['name'] ? 'wh-name-e' : null">
            @if (e['name']) { <span class="ww-error" id="wh-name-e">{{ e['name'] }}</span> }</div>
          <fieldset [attr.aria-describedby]="e['eventTypes'] ? 'wh-ev-e' : null">
            <legend>{{ s.fEvents }} <span class="ww-req">{{ c.req }}</span></legend>
            <ul class="rpt-checks">
              @for (t of types(); track t.code) {
                <li><label><input type="checkbox" name="eventTypes" [value]="t.code" [checked]="events().has(t.code)" (change)="flip(t.code)"> {{ t.label }}</label></li>
              }
            </ul>
            @if (e['eventTypes']) { <span class="ww-error" id="wh-ev-e">{{ e['eventTypes'] }}</span> }
          </fieldset>
          <div class="ww-field" [class.is-invalid]="!!e['targetUrl']"><label for="wh-url">{{ s.fAddress }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="wh-url" type="url" name="targetUrl" maxlength="500" [value]="url()" (input)="url.set($any($event.target).value); drop('targetUrl')"
              [attr.aria-invalid]="e['targetUrl'] ? 'true' : null" [attr.aria-describedby]="e['targetUrl'] ? 'wh-url-e wh-url-h' : 'wh-url-h'">
            <span class="ww-hint" id="wh-url-h">{{ s.fAddressHint }}</span>
            @if (e['targetUrl']) { <span class="ww-error" id="wh-url-e">{{ e['targetUrl'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="!!e['serviceAccountId']"><label for="wh-sa">{{ s.fAccount }} <span class="ww-req">{{ c.req }}</span></label>
            <select class="ww-select" id="wh-sa" name="serviceAccountId" (change)="account.set($any($event.target).value); drop('serviceAccountId')"
              [attr.aria-invalid]="e['serviceAccountId'] ? 'true' : null" [attr.aria-describedby]="e['serviceAccountId'] ? 'wh-sa-e' : null">
              <option value="" [selected]="!account()">{{ s.chooseAccount }}</option>
              @for (a of accounts(); track a.id) { <option [value]="a.id" [selected]="account() === a.id">{{ a.name }}</option> }
            </select>
            @if (e['serviceAccountId']) { <span class="ww-error" id="wh-sa-e">{{ e['serviceAccountId'] }}</span> }</div>
          <div class="ww-formfoot">
            <button type="button" class="ww-btn" (click)="cancel()">{{ c.cancel }}</button>
            <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.create }}</button>
          </div>
        </form>
      </section>
    }
    @if (error(); as er) { <ww-state [error]="er" [what]="s.what" [whatData]="s.whatData" (retry)="load()" /> }
    @else if (list(); as l) {
      @if (!l.length) { <div class="ww-empty"><h2>{{ s.empty }}</h2><p>{{ s.emptyBody }}</p></div> }
      @else {
        <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.name }}</th><th scope="col">{{ s.events }}</th><th scope="col">{{ s.address }}</th><th scope="col">{{ s.pulledBy }}</th>
            <th scope="col">{{ s.state }}</th><th scope="col">{{ s.secret }}</th><th scope="col">{{ s.lastPull }}</th><th scope="col">{{ s.actions }}</th></tr></thead>
          <tbody>
            @for (x of l; track x.id) {
              <tr>
                <td class="ww-rec">{{ x.name }}&ngsp;</td>
                <td>{{ labels(x.eventTypes) }}&ngsp;</td>
                <td>{{ x.targetUrl ?? c.none }}&ngsp;</td>
                <td>{{ accountText(x) }}&ngsp;</td>
                <td><span [class]="'ww-status ww-status--' + (x.derivedState === 'active' ? 'success' : 'neutral')">{{ stateText(x) }}</span>&ngsp;</td>
                <td>{{ x.secretLast4 ? secretText(x) : s.none }}&ngsp;</td>
                <td>{{ x.lastPollAt ? when(x.lastPollAt) : c.none }}&ngsp;</td>
                <td><span class="rpt-acts">
                  <button type="button" class="ww-btn ww-btn-sm" (click)="openLog(x)">{{ s.log }}</button>
                  @if (canManage() && x.state !== 'revoked') {
                    @if (x.state === 'paused') { <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" (click)="resume(x)">{{ s.resume }}</button> }
                    @else { <button type="button" class="ww-btn ww-btn-sm" (click)="ask('pause', x)">{{ s.pause }}</button> }
                    <button type="button" class="ww-btn ww-btn-sm" (click)="ask('rotate', x)">{{ s.rotate }}</button>
                    <button type="button" class="ww-btn ww-btn-sm" (click)="ask('revoke', x)">{{ s.revoke }}</button>
                  }
                </span></td>
              </tr>
            }
          </tbody></table></div>
        <p class="ww-listfoot">{{ count(l.length) }}</p>
        <p class="ww-hint">{{ s.signed }}</p>
      }
    } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
    @if (log(); as lg) {
      <section class="ww-card" aria-labelledby="wh-log-h">
        <h2 id="wh-log-h" tabindex="-1">{{ logTitle(lg.sub) }}</h2>
        <p class="ww-hint">{{ s.logIntro }}</p>
        <form class="ww-filters" role="search" [attr.aria-label]="s.logFilters" (submit)="$event.preventDefault()">
          <div class="ww-field"><label for="wh-log-o">{{ s.logOutcome2 }} <span class="ww-req">{{ c.opt }}</span></label>
            <select class="ww-select" id="wh-log-o" name="outcome" (change)="filterLog($any($event.target).value)">
              <option value="" [selected]="!lg.outcome">{{ s.anyOutcome }}</option>
              @for (k of outcomes; track k) { <option [value]="k" [selected]="lg.outcome === k">{{ s.outcomes[k] }}</option> }
            </select></div>
        </form>
        @if (lg.error; as le) { <ww-state [error]="le" [what]="s.log" (retry)="readLog()" /> }
        @else if (lg.rows; as rows) {
          @if (!rows.length) { <p class="ww-hint">{{ s.logEmpty }}</p> }
          @else {
            <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ s.logCaption }}</caption>
              <thead><tr><th scope="col">{{ s.logAt }}</th><th scope="col">{{ s.logOutcome }}</th><th scope="col">{{ s.logRange }}</th>
                <th scope="col" class="ww-r">{{ s.logEvents }}</th><th scope="col">{{ s.logReason }}</th></tr></thead>
              <tbody>
                @for (p of rows; track p.id) {
                  <tr><td>{{ when(p.at) }}&ngsp;</td><td>{{ s.outcomes[p.outcome] ?? p.outcome }}&ngsp;</td><td>{{ rangeText(p) }}&ngsp;</td>
                    <td class="ww-r">{{ p.eventCount }}&ngsp;</td><td>{{ p.reason ?? c.none }}&ngsp;</td></tr>
                }
              </tbody></table></div>
          }
        } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
        <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="log.set(null)">{{ s.logClose }}</button></div>
      </section>
    }
    @if (acting(); as a) {
      <section class="ww-card" role="dialog" aria-modal="false" aria-labelledby="wh-act-h">
        <h2 id="wh-act-h" tabindex="-1">{{ actTitle(a.kind, a.sub) }}</h2>
        <p>{{ s.confirmBody[a.kind] }}</p>
        @if (actFailure(); as fl) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ fl }}</p></div></div> }
        @if (a.kind !== 'rotate') {
          <div class="ww-field rpt-form" [class.is-invalid]="!!actErr()"><label for="wh-act-r">{{ s.reason }} <span class="ww-req">{{ a.kind === 'revoke' ? c.req : c.opt }}</span></label>
            <textarea class="ww-textarea" id="wh-act-r" name="reason" rows="2" maxlength="500" [value]="actReason()" (input)="actReason.set($any($event.target).value); actErr.set(null)"
              [attr.aria-invalid]="actErr() ? 'true' : null" [attr.aria-describedby]="actErr() ? 'wh-act-e' : null"></textarea>
            @if (actErr(); as ae) { <span class="ww-error" id="wh-act-e">{{ ae }}</span> }</div>
        }
        <div class="ww-formfoot">
          <button type="button" class="ww-btn" (click)="acting.set(null)">{{ s.keep }}</button>
          <button type="button" [class]="'ww-btn ' + (a.kind === 'revoke' ? 'ww-btn--danger' : 'ww-btn--primary')" [disabled]="busy()" (click)="act(a.kind, a.sub)">{{ s.confirm[a.kind] }}</button>
        </div>
      </section>
    }
  `,
})
export class WebhooksPage implements OnInit {
  readonly c = rpt.common;
  readonly r = rpt4;
  readonly s = rpt4.webhooks;
  readonly f = REPORTS_FORMS;
  readonly outcomes = Object.keys(rpt4.webhooks.outcomes);
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly toast = inject(Toast);
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  private readonly attempt = new OpAttempt();
  private readonly actAttempt = new OpAttempt();

  readonly list = signal<WebhookSubscription[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly types = signal<WebhookEventType[]>([]);
  readonly accounts = signal<ServiceAccountItem[]>([]);
  readonly formOpen = signal(false);
  readonly name = signal('');
  readonly url = signal('');
  readonly account = signal('');
  readonly events = signal(new Set<string>());
  readonly errs = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  /** The secret of the last create or rotate, shown once; forgotten on acknowledgement (never stored anywhere else). */
  readonly secret = signal<{ secret: string; name: string } | null>(null);
  readonly acting = signal<{ kind: Ask; sub: WebhookSubscription } | null>(null);
  readonly actReason = signal('');
  readonly actErr = signal<string | null>(null);
  readonly actFailure = signal<string | null>(null);
  readonly log = signal<{ sub: WebhookSubscription; outcome: string; rows: WebhookPull[] | null; error: ApiError | null } | null>(null);
  readonly canManage = computed(() => this.session.can('reports.administer') && this.session.can('service_accounts.administer'));
  private readonly zone = computed(() => this.session.me()?.organization?.defaultTimeZone ?? 'UTC');

  when = (iso: string) => formatWhen(iso, this.zone());
  created = (iso: string) => formatDate(iso, this.zone());
  count = (n: number) => fmt(this.s.count, { n });
  labels = (codes: string[]) => codes.map((k) => this.types().find((t) => t.code === k)?.label ?? k).join('; ');
  accountText = (x: WebhookSubscription) => fmt(this.s.account, { name: x.serviceAccountName ?? x.serviceAccountId });
  stateText = (x: WebhookSubscription) => {
    const w = this.s.states[x.derivedState] ?? this.s.states[x.state] ?? x.state;
    return x.state === 'paused' && x.pausedReason ? `${w}: ${x.pausedReason}` : w;
  };
  secretText = (x: WebhookSubscription) => fmt(this.s.secretEnds, { last4: x.secretLast4, v: x.secretVersion });
  secretTitle = (x: { name: string }) => fmt(this.s.secretTitle, { name: x.name });
  actTitle = (k: Ask, x: WebhookSubscription) => fmt(this.s.confirmTitle[k], { name: x.name });
  logTitle = (x: WebhookSubscription) => fmt(this.s.logTitle, { name: x.name });
  rangeText = (p: WebhookPull) => (p.fromSeq !== null && p.toSeq !== null ? fmt(this.s.seqRange, { from: p.fromSeq, to: p.toSeq }) : p.eventSeq !== null ? String(p.eventSeq) : this.c.none);

  ngOnInit(): void {
    void this.load();
    this.api.get<unknown>('/webhooks/event-types').then((t) => this.types.set(itemsOf<WebhookEventType>(t)), () => this.types.set([]));
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      this.list.set(itemsOf<WebhookSubscription>(await this.api.get<unknown>('/webhooks')));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.list.set(null);
      this.error.set(x);
    }
  }

  openForm(): void {
    this.name.set('');
    this.url.set('');
    this.account.set('');
    this.events.set(new Set());
    this.errs.set({});
    this.failure.set(null);
    this.formOpen.set(true);
    if (!this.accounts().length) {
      this.api.get<unknown>('/service-accounts', { pageSize: 100 }).then(
        (p) => this.accounts.set(itemsOf<ServiceAccountItem>(p).filter((a) => a.status === 'active')), () => this.accounts.set([]));
    }
    setTimeout(() => document.getElementById('wh-name')?.focus());
  }

  cancel(): void {
    this.dirty.clear(this.f.webhook);
    this.formOpen.set(false);
  }

  flip(code: string): void {
    const next = new Set(this.events());
    if (next.has(code)) next.delete(code);
    else next.add(code);
    this.events.set(next);
    this.drop('eventTypes');
  }

  drop(key: string): void {
    if (!(key in this.errs())) return;
    const next = { ...this.errs() };
    delete next[key];
    this.errs.set(next);
  }

  async create(): Promise<void> {
    if (this.busy()) return;
    const errs: Record<string, string> = {};
    const name = this.name().trim();
    const url = this.url().trim();
    if (!name) errs['name'] = this.s.nameRequired;
    if (!this.events().size) errs['eventTypes'] = this.s.eventsRequired;
    if (!url) errs['targetUrl'] = this.s.addressRequired;
    if (!this.account()) errs['serviceAccountId'] = this.s.accountRequired;
    this.failure.set(null);
    if (Object.keys(errs).length) {
      this.errs.set(errs);
      return;
    }
    // the secret is made by the server, never sent from the browser
    const body = { name, serviceAccountId: this.account(), eventTypes: this.types().map((t) => t.code).filter((k) => this.events().has(k)), targetUrl: url };
    this.busy.set(true);
    try {
      const r = await this.op.post<WebhookSecretShown>('/webhooks', body, this.attempt.op(body));
      this.attempt.done();
      this.dirty.clear(this.f.webhook);
      this.formOpen.set(false);
      this.secret.set({ secret: r.secret, name: r.subscription?.name ?? name });
      this.toast.show(fmt(this.s.created, { name: r.subscription?.name ?? name }));
      await this.load();
      setTimeout(() => document.getElementById('wh-sec-h')?.focus());
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      const known = new Set(['name', 'eventTypes', 'targetUrl', 'serviceAccountId']);
      const fe = fieldErrors(x);
      this.errs.set(Object.fromEntries(Object.entries(fe).filter(([k]) => known.has(k))));
      if (!Object.keys(fe).length || Object.keys(fe).some((k) => !known.has(k))) this.failure.set(detailOf(x, x.status === 412 ? this.c.conflict : this.c.failed));
    } finally {
      this.busy.set(false);
    }
  }

  async copy(v: string): Promise<void> {
    try {
      await navigator.clipboard?.writeText(v);
      this.toast.show(this.s.copied);
    } catch {
      // the secret stays on screen to copy by hand
    }
  }

  forget(): void {
    this.secret.set(null);
  }

  ask(kind: Ask, sub: WebhookSubscription): void {
    this.actReason.set('');
    this.actErr.set(null);
    this.actFailure.set(null);
    this.acting.set({ kind, sub });
    setTimeout(() => document.getElementById(kind === 'rotate' ? 'wh-act-h' : 'wh-act-r')?.focus());
  }

  async resume(x: WebhookSubscription): Promise<void> {
    await this.post('resume', x, { reason: null, rowVersion: x.rowVersion });
  }

  async act(kind: Ask, x: WebhookSubscription): Promise<void> {
    const reason = this.actReason().trim();
    if (kind === 'revoke' && !reason) {
      this.actErr.set(this.s.reasonRequired);
      return;
    }
    await this.post(kind, x, kind === 'rotate' ? { rowVersion: x.rowVersion } : { reason: reason || null, rowVersion: x.rowVersion });
  }

  private async post(kind: Ask | 'resume', x: WebhookSubscription, body: Record<string, unknown>): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.actFailure.set(null);
    const path = `/webhooks/${encodeURIComponent(x.id)}/${kind === 'rotate' ? 'rotate-secret' : kind}`;
    try {
      const r = await this.op.post<WebhookSubscription | WebhookSecretShown>(path, body, this.actAttempt.op({ id: x.id, kind, ...body }));
      this.actAttempt.done();
      this.acting.set(null);
      const shown = 'secret' in (r ?? {}) ? (r as WebhookSecretShown) : null;
      const v = shown ? shown.subscription : (r as WebhookSubscription);
      if (v?.id) this.list.update((l) => (l ?? []).map((y) => (y.id === v.id ? v : y)));
      if (shown) {
        this.secret.set({ secret: shown.secret, name: v?.name ?? x.name });
        setTimeout(() => document.getElementById('wh-sec-h')?.focus());
      }
      this.toast.show(fmt(this.s.done[kind], { name: x.name }));
    } catch (e) {
      if (!(e instanceof ApiError)) throw e;
      this.actAttempt.done(e);
      const fe = fieldErrors(e);
      if (fe['reason'] && this.acting()) this.actErr.set(fe['reason']);
      else if (this.acting()) this.actFailure.set(detailOf(e, e.status === 409 || e.status === 412 ? this.c.conflict : this.c.failed));
      else this.failure.set(detailOf(e, this.c.failed));
    } finally {
      this.busy.set(false);
    }
  }

  openLog(x: WebhookSubscription): void {
    this.log.set({ sub: x, outcome: '', rows: null, error: null });
    void this.readLog();
    setTimeout(() => document.getElementById('wh-log-h')?.focus());
  }

  filterLog(outcome: string): void {
    const l = this.log();
    if (!l) return;
    this.log.set({ ...l, outcome, rows: null, error: null });
    void this.readLog();
  }

  async readLog(): Promise<void> {
    const l = this.log();
    if (!l) return;
    try {
      const rows = itemsOf<WebhookPull>(await this.api.get<unknown>(`/webhooks/${encodeURIComponent(l.sub.id)}/deliveries`, { outcome: l.outcome || null }));
      if (this.log()?.sub.id === l.sub.id && this.log()?.outcome === l.outcome) this.log.set({ ...l, rows, error: null });
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (this.log()?.sub.id === l.sub.id) this.log.set({ ...l, rows: null, error: x });
    }
  }
}
