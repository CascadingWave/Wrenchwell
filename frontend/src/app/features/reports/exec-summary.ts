import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, inject, signal } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { OpApi } from '../work-orders/op-api';
import { PeopleSearch } from './people-search';
import { OpAttempt, REPORTS_FORMS, detailOf, fieldErrors, formatValue, linkParts } from './reports-models';
import { ExecSendResult, ExecSummary, ExecTile } from './reports-r4';
import { rpt } from './reports-strings';
import { rpt4 } from './reports-strings-r4';

/**
 * scr-rpt-exec-summary "Monthly executive summary" print view (/reports/exec-summary?month=YYYY-MM; RPT-21-AC1/AC2/AC3/AC5). GET
 * /reports/executive-summary: the title, scope, as-of, tiles and note are the server's (month-end snapshot rows only, never recomputed here);
 * a restricted or missing tile shows the server's notice, never a number. Print is the browser's print (the page chrome carries ww-noprint);
 * no PDF. "Record the send" (only when the server says canSend) posts POST /reports/exec-summary/send { month, recipientIds } with an
 * operation id: one delivery row per recipient, an in-app notice and a queued email with a link (never an attachment).
 */
@Component({
  selector: 'ww-rpt-exec-summary',
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.rpt-tiles{list-style:none;margin:0;padding:0;display:grid;gap:var(--ww-s3);grid-template-columns:repeat(auto-fill,minmax(min(100%,14rem),1fr))}
    .rpt-tile{min-width:0;overflow-wrap:anywhere}.rpt-val{font-size:1.75rem;font-weight:600;margin:var(--ww-s1) 0}
    .rpt-form{max-width:640px;min-width:0}fieldset{border:0;padding:0;margin:0 0 var(--ww-s3);min-width:0}
    .rpt-checks{list-style:none;margin:0;padding:0;display:grid;gap:var(--ww-s1);max-height:16rem;overflow:auto}`],
  template: `
    <nav class="ww-crumbs" [attr.aria-label]="c.breadcrumb"><ol><li>{{ c.reports }}&ngsp;</li><li><a routerLink="/reports/dashboards">{{ s.dashboards }}</a>&ngsp;</li>
      <li aria-current="page">{{ s.crumb }}</li></ol></nav>
    @if (error(); as e) {
      <h1 id="page-h" tabindex="-1">{{ s.whatData }}</h1>
      <ww-state [error]="e" [what]="s.what" [whatData]="s.whatData" (retry)="load()" />
    } @else if (view(); as v) {
      <div class="ww-pagehead">
        <div><h1 id="page-h" tabindex="-1">{{ v.title }}</h1><p class="ww-sub">{{ v.scopeLabel }}. {{ v.asOfText }}</p></div>
        <div class="ww-actions ww-noprint">
          <button type="button" class="ww-btn ww-btn--primary" (click)="print()">{{ s.print }}</button>
          @if (v.canSend) { <button type="button" class="ww-btn" (click)="openSend()">{{ s.send }}</button> }
        </div>
      </div>
      <p class="ww-hint ww-noprint">{{ s.printHint }}</p>
      @if (sending()) {
        <section class="ww-card ww-noprint" aria-labelledby="ex-send-h">
          <h2 id="ex-send-h">{{ sendTitle(v) }}</h2>
          <p class="ww-hint">{{ s.sendIntro }}</p>
          <form class="ww-form rpt-form" [attr.data-ww-form]="f.execSend" novalidate (submit)="$event.preventDefault(); send(v)">
            @if (sendFailure(); as fl) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ fl }}</p></div></div> }
            <fieldset [attr.aria-describedby]="whoErr() ? 'ex-who-e' : null">
              <legend>{{ s.recipients }} <span class="ww-req">{{ c.req }}</span></legend>
              <div class="ww-field"><label for="ex-who-q">{{ c.findPerson }}</label>
                <input #exwhoq id="ex-who-q" class="ww-input" type="search" autocomplete="off" [value]="pick.term()" (input)="pick.typed(exwhoq.value)"
                  (keydown.enter)="$event.preventDefault()" aria-describedby="ex-who-qh" />
                <span class="ww-hint" id="ex-who-qh">{{ c.findPersonHint }}</span></div>
              <ul class="rpt-checks">
                @for (p of pick.shown(); track p.id) { <li><label><input type="checkbox" name="recipients" [checked]="who().has(p.id)" (change)="flip(p.id)"> {{ p.name }}</label></li> }
              </ul>
              @if (whoErr(); as we) { <span class="ww-error" id="ex-who-e">{{ we }}</span> }
            </fieldset>
            <div class="ww-formfoot">
              <button type="button" class="ww-btn" (click)="closeSend()">{{ c.cancel }}</button>
              <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.sendSubmit }}</button>
            </div>
          </form>
        </section>
      }
      @if (result(); as rs) {
        <section class="ww-card ww-noprint" role="status" aria-labelledby="ex-res-h"><h2 id="ex-res-h">{{ sentText(rs) }}</h2>
          <ul>@for (x of rs.recipients; track x.userId) { <li>{{ nameOf(x.userId) }}: {{ s.result[x.status] ?? x.status }}</li> }</ul></section>
      }
      <ul class="rpt-tiles">
        @for (t of v.tiles; track t.code) {
          <li><article class="ww-card rpt-tile" [attr.aria-label]="t.name">
            <h2>{{ t.name }}</h2>
            @if (shown(t)) { <p class="rpt-val">{{ value(t) }}</p> @if (t.definitionVersion) { <p class="ww-hint">{{ version(t.definitionVersion) }}</p> } }
            @else { <p class="ww-hint">{{ t.notice ?? c.notAvailable }}</p> }
            @if (t.siteName) { <p class="ww-hint">{{ t.siteName }}</p> }
            @if (linkOf(t); as l) { <a class="ww-noprint" [routerLink]="l.path" [queryParams]="l.query">{{ t.name }}</a> }
          </article></li>
        }
      </ul>
      <p class="ww-hint">{{ v.note }}</p>
    } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class ExecSummaryPage implements OnInit {
  readonly c = rpt.common;
  readonly s = rpt4.exec;
  readonly f = REPORTS_FORMS;
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly toast = inject(Toast);
  private readonly route = inject(ActivatedRoute);
  private readonly dirty = inject(DirtyTracker);
  private readonly attempt = new OpAttempt();

  readonly view = signal<ExecSummary | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly sending = signal(false);
  readonly who = signal(new Set<string>());
  /** Run 17 R4 (F1934): the send recipients search every person (GET /reports/people?q=); chosen people stay chosen. */
  readonly pick = new PeopleSearch(this.api, this.who);
  // orchestrator R3-R5 gate item 4: no search fires after the page is gone
  private readonly stopPick = inject(DestroyRef).onDestroy(() => this.pick.cancel());
  readonly whoErr = signal<string | null>(null);
  readonly sendFailure = signal<string | null>(null);
  readonly result = signal<ExecSendResult | null>(null);
  readonly busy = signal(false);

  shown = (t: ExecTile) => !t.restricted && typeof t.value === 'number';
  value = (t: ExecTile) => formatValue(t.value as number, t.unit);
  version = (n: number) => fmt(this.s.definition, { n });
  linkOf = (t: ExecTile) => (t.restricted ? null : linkParts(t.link));
  sendTitle = (v: ExecSummary) => fmt(this.s.sendTitle, { month: v.month });
  sentText = (r: ExecSendResult) => fmt(this.s.sent, { n: r.recipients.length });
  nameOf = (id: string) => this.pick.nameOf(id);

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      this.view.set(await this.api.get<ExecSummary>('/reports/executive-summary', { month: this.route.snapshot.queryParamMap.get('month') }));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.view.set(null);
      this.error.set(x);
    }
  }

  print(): void {
    window.print();
  }

  openSend(): void {
    this.result.set(null);
    this.sendFailure.set(null);
    this.whoErr.set(null);
    this.sending.set(true);
    this.pick.cancel(); // item 4: the form opens afresh
    if (!this.pick.loaded() || this.pick.term()) {
      this.pick.reset();
      void this.pick.load();
    }
  }

  closeSend(): void {
    this.pick.cancel(); // item 4: a typed search does not fire after the form closed
    this.dirty.clear(this.f.execSend);
    this.sending.set(false);
    this.who.set(new Set());
  }

  flip(id: string): void {
    const next = new Set(this.who());
    if (next.has(id)) next.delete(id);
    else next.add(id);
    this.who.set(next);
    this.whoErr.set(null);
  }

  async send(v: ExecSummary): Promise<void> {
    if (this.busy()) return;
    if (!this.who().size) {
      this.whoErr.set(this.s.recipientsRequired);
      return;
    }
    const body = { month: v.month, recipientIds: [...this.who()] };
    this.busy.set(true);
    this.sendFailure.set(null);
    try {
      const r = await this.op.post<ExecSendResult>('/reports/exec-summary/send', body, this.attempt.op(body));
      this.attempt.done();
      this.closeSend();
      this.result.set(r);
      this.toast.show(this.sentText(r));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      const fe = fieldErrors(x);
      const who = fe['recipientIds'] ?? fe['recipients'];
      if (who) this.whoErr.set(who);
      else this.sendFailure.set(detailOf(x, this.c.failed));
    } finally {
      this.busy.set(false);
    }
  }
}
