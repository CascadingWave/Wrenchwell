import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, input, output, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { OpApi } from '../work-orders/op-api';
import { PeopleSearch } from './people-search';
import { ReportsAccess } from './reports-access';
import { OpAttempt, REPORTS_FORMS, detailOf, fieldErrors, formatWhen, linkParts } from './reports-models';
import { DashboardListItem, SavedReport } from './reports-r3';
import { ReportDelivery, ReportSchedule, frequencyText, itemsOf, localWhen, recipientsText, stateText } from './reports-r4';
import { rpt } from './reports-strings';
import { rpt4 } from './reports-strings-r4';

type Act = 'pause' | 'resume' | 'retire';

/** POST /reports/schedules/{id}/{pause|resume|retire} { reason, rowVersion } with X-Client-Operation-Id (never a DELETE: K327). */
async function postAction(op: OpApi, attempt: OpAttempt, s: ReportSchedule, kind: Act, reason: string | null): Promise<ReportSchedule> {
  const body = { reason, rowVersion: s.rowVersion };
  return op.post<ReportSchedule>(`/reports/schedules/${encodeURIComponent(s.id)}/${kind}`, body, attempt.op({ id: s.id, kind, ...body }));
}

/** Who may pause, resume or retire (the server refuses on its own: owner or reports.administer). */
function canChange(session: Session): boolean {
  return session.can('reports.create') || session.can('reports.edit') || session.can('reports.administer');
}

/** The confirmation of Pause and Retire (a reason; required to retire). Rendered after the page content, so its button is the last one. */
@Component({
  selector: 'ww-rpt-schedule-act',
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.ww-textarea{width:100%;max-width:100%;box-sizing:border-box}`],
  template: `
    <section class="ww-card" role="dialog" aria-modal="false" aria-labelledby="sa-h">
      <h2 id="sa-h" tabindex="-1">{{ title() }}</h2>
      <p>{{ s.confirmBody[kind()] }}</p>
      @if (failure(); as fl) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ fl }}</p></div></div> }
      <div class="ww-field" [class.is-invalid]="!!err()"><label for="sa-reason">{{ s.reason }} <span class="ww-req">{{ kind() === 'retire' ? c.req : c.opt }}</span></label>
        <textarea class="ww-textarea" id="sa-reason" name="reason" rows="2" maxlength="500" [value]="reason()" (input)="reason.set($any($event.target).value); err.set(null)"
          [attr.aria-invalid]="err() ? 'true' : null" [attr.aria-describedby]="err() ? 'sa-reason-e' : null"></textarea>
        @if (err(); as e) { <span class="ww-error" id="sa-reason-e">{{ e }}</span> }</div>
      <div class="ww-formfoot">
        <button type="button" class="ww-btn" (click)="closed.emit()">{{ s.keep }}</button>
        <button type="button" class="ww-btn ww-btn--primary" [disabled]="busy()" (click)="go()">{{ s.confirm[kind()] }}</button>
      </div>
    </section>
  `,
})
export class ScheduleActionDialog {
  readonly s = rpt4.schedules;
  readonly c = rpt.common;
  readonly schedule = input.required<ReportSchedule>();
  readonly kind = input.required<'pause' | 'retire'>();
  readonly done = output<ReportSchedule>();
  readonly closed = output<void>();
  private readonly op = inject(OpApi);
  private readonly attempt = new OpAttempt();
  readonly reason = signal('');
  readonly err = signal<string | null>(null);
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  readonly title = computed(() => fmt(this.s.confirmTitle[this.kind()], { name: this.schedule().name }));

  constructor() {
    setTimeout(() => document.getElementById('sa-reason')?.focus());
  }

  async go(): Promise<void> {
    if (this.busy()) return;
    const reason = this.reason().trim();
    if (this.kind() === 'retire' && !reason) {
      this.err.set(this.s.reasonRetireRequired);
      return;
    }
    this.busy.set(true);
    this.failure.set(null);
    try {
      const v = await postAction(this.op, this.attempt, this.schedule(), this.kind(), reason || null);
      this.attempt.done();
      this.done.emit(v);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      const fe = fieldErrors(x);
      if (fe['reason']) this.err.set(fe['reason']);
      else this.failure.set(detailOf(x, x.status === 412 || x.status === 409 ? this.c.conflict : this.c.failed));
    } finally {
      this.busy.set(false);
    }
  }
}

/**
 * scr-rpt-schedules "Report schedules" (/reports/schedules; RPT-03-AC1/AC4/AC8, RPT-21). GET /reports/schedules (own schedules; all with
 * reports.administer): frequency, the server's next run (organization zone), recipients (users), format, state and the server's skipped text.
 * Pause and Retire ask first (a reason; required to retire), Resume posts at once (missed runs are not made up); every action posts the row
 * version with an operation id and the row shows the server's answer. No edit and no delete route (K327).
 */
@Component({
  selector: 'ww-rpt-schedules',
  imports: [RouterLink, StateBanner, ScheduleActionDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`td{overflow-wrap:anywhere}.rpt-acts{display:flex;flex-wrap:wrap;gap:var(--ww-s2)}`],
  template: `
    <nav class="ww-crumbs" [attr.aria-label]="c.breadcrumb"><ol><li>{{ c.reports }}&ngsp;</li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      <div class="ww-actions">
        <a class="ww-btn" routerLink="/reports/schedules/deliveries">{{ s.log }}</a>
        @if (canCreate()) { <a class="ww-btn ww-btn--primary" routerLink="/reports/schedules/new">{{ s.add }}</a> }
        @else { <span><button type="button" class="ww-btn ww-btn--primary" disabled aria-describedby="sch-new-why">{{ s.add }}</button>
          <span class="ww-hint" id="sch-new-why"><span aria-hidden="true">&#128274;</span> {{ s.createWhy }}</span></span> }
      </div>
    </div>
    <div class="ww-banner ww-banner--locked" role="note"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span>
      <div><h2>{{ s.how }}</h2><p>{{ r.deliveryNote }} {{ r.emailNote }}</p></div></div>
    <p class="ww-asof">{{ zoneText() }}</p>
    @if (error(); as e) { <ww-state [error]="e" [what]="s.what" [whatData]="s.whatData" (retry)="load()" /> }
    @else if (list(); as l) {
      @if (!l.length) {
        <div class="ww-empty"><h2>{{ s.empty }}</h2><p>{{ s.emptyBody }}</p>
          @if (canCreate()) { <a class="ww-btn ww-btn--primary" routerLink="/reports/schedules/new">{{ s.add }}</a> }
          @else { <button type="button" class="ww-btn ww-btn--primary" disabled aria-describedby="sch-new-why">{{ s.add }}</button> }</div>
      } @else {
        <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.name }}</th><th scope="col">{{ s.report }}</th><th scope="col">{{ s.frequency }}</th><th scope="col">{{ s.nextRun }}</th>
            <th scope="col">{{ s.recipients }}</th><th scope="col">{{ s.format }}</th><th scope="col">{{ s.state }}</th><th scope="col">{{ s.last }}</th>
            @if (changer()) { <th scope="col">{{ s.actions }}</th> }</tr></thead>
          <tbody>
            @for (x of l; track x.id) {
              <tr>
                <td><a class="ww-rec" [routerLink]="['/reports/schedules', x.id]">{{ x.name }}</a>&ngsp;</td>
                <td>{{ r.kinds[x.kind] ?? x.kind }}&ngsp;</td>
                <td>{{ freq(x) }}&ngsp;</td>
                <td>{{ x.nextRunLocal ? local(x.nextRunLocal) : s.noNext }}&ngsp;</td>
                <td>{{ users(x.recipients.length) }}&ngsp;</td>
                <td>{{ r.formats[x.format] ?? x.format }}&ngsp;</td>
                <td><span [class]="'ww-status ww-status--' + (x.state === 'active' ? 'success' : 'neutral')">{{ state(x) }}</span>&ngsp;</td>
                <td>{{ x.skippedText ?? (x.lastRunAt ? lastRun(x.lastRunAt) : s.never) }}&ngsp;</td>
                @if (changer()) {
                  <td><span class="rpt-acts">
                    @if (x.state === 'active') { <button type="button" class="ww-btn ww-btn-sm" (click)="ask('pause', x)">{{ s.pause }}</button> }
                    @if (x.state === 'paused') { <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" (click)="resume(x)">{{ s.resume }}</button> }
                    @if (x.state !== 'retired') { <button type="button" class="ww-btn ww-btn-sm" (click)="ask('retire', x)">{{ s.retire }}</button> }
                  </span></td>
                }
              </tr>
            }
          </tbody></table></div>
        <p class="ww-listfoot">{{ count(l.length) }}</p>
      }
    } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
    @if (failure(); as fl) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ fl }}</p></div></div> }
    @if (acting(); as a) { <ww-rpt-schedule-act [schedule]="a.s" [kind]="a.kind" (closed)="acting.set(null)" (done)="applied($event, a.kind)" /> }
  `,
})
export class SchedulesPage implements OnInit {
  readonly c = rpt.common;
  readonly r = rpt4;
  readonly s = rpt4.schedules;
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly toast = inject(Toast);
  private readonly session = inject(Session);
  private readonly access = inject(ReportsAccess);
  private readonly attempt = new OpAttempt();

  readonly list = signal<ReportSchedule[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  readonly acting = signal<{ kind: 'pause' | 'retire'; s: ReportSchedule } | null>(null);
  readonly canCreate = computed(() => {
    const v = this.access.view();
    return typeof v?.create === 'boolean' ? v.create && this.session.can('reports.create') : this.session.can('reports.create');
  });
  readonly changer = computed(() => canChange(this.session));
  readonly zoneText = computed(() => fmt(this.r.zone, { zone: this.session.me()?.organization?.defaultTimeZone ?? 'UTC' }));

  freq = frequencyText;
  local = localWhen;
  users = recipientsText;
  state = stateText;
  count = (n: number) => fmt(this.s.count, { n });
  lastRun = (iso: string) => fmt(this.s.lastRun, { when: formatWhen(iso, this.session.me()?.organization?.defaultTimeZone ?? 'UTC') });

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      this.list.set(itemsOf<ReportSchedule>(await this.api.get<unknown>('/reports/schedules')));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.list.set(null);
      this.error.set(x);
    }
  }

  ask(kind: 'pause' | 'retire', s: ReportSchedule): void {
    this.failure.set(null);
    this.acting.set({ kind, s });
  }

  async resume(s: ReportSchedule): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.failure.set(null);
    try {
      const v = await postAction(this.op, this.attempt, s, 'resume', null);
      this.attempt.done();
      this.applied(v, 'resume');
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      this.failure.set(detailOf(x, this.c.failed));
    } finally {
      this.busy.set(false);
    }
  }

  /** The server's answer replaces the row (no re-read: the answer is the truth after the action). */
  applied(v: ReportSchedule, kind: Act): void {
    this.acting.set(null);
    this.list.update((l) => (l ?? []).map((x) => (x.id === v.id ? v : x)));
    this.toast.show(fmt(this.s.done[kind], { name: v.name }));
  }
}

/**
 * scr-rpt-schedule-form "New report schedule" (/reports/schedules/new; RPT-03-AC1/AC4/AC9, RPT-21). The source is one of the caller's saved
 * reports (GET /reports/saved) or a dashboard (GET /reports/dashboards: an executive summary schedule); recipients are USERS only, from GET
 * /reports/people (never an address field); the form is a CSV file or a print view link (no PDF). POST /reports/schedules with an operation
 * id; the server's refusals show at their field (recipients at the Recipients group). Cancel clears the form's key.
 */
@Component({
  selector: 'ww-rpt-schedule-form',
  imports: [RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.rpt-form{max-width:640px;min-width:0}.rpt-form .ww-input,.rpt-form .ww-select{width:100%;max-width:100%;box-sizing:border-box}
    fieldset{border:0;padding:0;margin:0 0 var(--ww-s3);min-width:0}.rpt-checks{list-style:none;margin:0;padding:0;display:grid;gap:var(--ww-s1);max-height:16rem;overflow:auto}`],
  template: `
    <nav class="ww-crumbs" [attr.aria-label]="c.breadcrumb"><ol><li>{{ c.reports }}&ngsp;</li><li><a routerLink="/reports/schedules">{{ r.schedules.title }}</a>&ngsp;</li>
      <li aria-current="page">{{ r.schedules.add }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    <form class="ww-form rpt-form" [attr.data-ww-form]="f.schedule" novalidate (submit)="$event.preventDefault(); save()">
      @if (failure(); as fl) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ fl }}</p></div></div> }
      @let e = errs();
      @if (summary()) { <div class="ww-errsum" role="alert" tabindex="-1" id="sf-sum"><p>{{ s.fix }}</p></div> }
      <div class="ww-field" [class.is-invalid]="!!e['name']"><label for="sf-name">{{ s.name }} <span class="ww-req">{{ c.req }}</span></label>
        <input class="ww-input" id="sf-name" name="name" maxlength="120" [value]="name()" (input)="name.set($any($event.target).value); drop('name')"
          [attr.aria-invalid]="e['name'] ? 'true' : null" [attr.aria-describedby]="e['name'] ? 'sf-name-e' : null">
        @if (e['name']) { <span class="ww-error" id="sf-name-e">{{ e['name'] }}</span> }</div>
      <div class="ww-field" [class.is-invalid]="!!e['source']"><label for="sf-src">{{ s.source }} <span class="ww-req">{{ c.req }}</span></label>
        <select class="ww-select" id="sf-src" name="source" (change)="source.set($any($event.target).value); drop('source')"
          [attr.aria-invalid]="e['source'] ? 'true' : null" [attr.aria-describedby]="e['source'] ? 'sf-src-e' : 'sf-src-h'">
          <option value="" [selected]="!source()">{{ s.chooseSource }}</option>
          @for (x of saved(); track x.id) { <option [value]="'saved:' + x.id" [selected]="source() === 'saved:' + x.id">{{ x.name }} {{ s.savedSuffix }}</option> }
          @for (x of dashboards(); track x.id) { <option [value]="'dash:' + x.id" [selected]="source() === 'dash:' + x.id">{{ x.name }} {{ s.dashSuffix }}</option> }
        </select>
        <span class="ww-hint" id="sf-src-h">{{ s.sourceHint }}</span>
        @if (e['source']) { <span class="ww-error" id="sf-src-e">{{ e['source'] }}</span> }</div>
      <div class="ww-field" [class.is-invalid]="!!e['frequency']"><label for="sf-often">{{ s.often }} <span class="ww-req">{{ c.req }}</span></label>
        <select class="ww-select" id="sf-often" name="frequency" (change)="often.set($any($event.target).value); drop('frequency'); drop('day')"
          [attr.aria-invalid]="e['frequency'] ? 'true' : null" [attr.aria-describedby]="e['frequency'] ? 'sf-often-e' : null">
          <option value="" [selected]="!often()">{{ c.choiceRequired }}</option>
          @for (k of frequencies; track k) { <option [value]="k" [selected]="often() === k">{{ r.freq[k] }}</option> }
        </select>
        @if (e['frequency']) { <span class="ww-error" id="sf-often-e">{{ e['frequency'] }}</span> }</div>
      @if (often() === 'weekly') {
        <div class="ww-field" [class.is-invalid]="!!e['day']"><label for="sf-day">{{ s.day }} <span class="ww-req">{{ s.dayWeekly }}</span></label>
          <select class="ww-select" id="sf-day" name="dayOfWeek" (change)="dow.set($any($event.target).value); drop('day')"
            [attr.aria-invalid]="e['day'] ? 'true' : null" [attr.aria-describedby]="e['day'] ? 'sf-day-e' : null">
            <option value="" [selected]="!dow()">{{ c.choiceRequired }}</option>
            @for (d of r.days; track d; let i = $index) { <option [value]="'' + (i + 1)" [selected]="dow() === '' + (i + 1)">{{ d }}</option> }
          </select>
          @if (e['day']) { <span class="ww-error" id="sf-day-e">{{ e['day'] }}</span> }</div>
      }
      @if (often() === 'monthly') {
        <div class="ww-field" [class.is-invalid]="!!e['day']"><label for="sf-dom">{{ s.dayOfMonth }} <span class="ww-req">{{ c.req }}</span></label>
          <select class="ww-select" id="sf-dom" name="dayOfMonth" [disabled]="lastDay()" (change)="dom.set($any($event.target).value); drop('day')"
            [attr.aria-invalid]="e['day'] ? 'true' : null" [attr.aria-describedby]="e['day'] ? 'sf-day-e' : null">
            <option value="" [selected]="!dom()">{{ c.choiceRequired }}</option>
            @for (d of monthDays; track d) { <option [value]="'' + d" [selected]="dom() === '' + d">{{ d }}</option> }
          </select>
          <label class="ww-check"><input type="checkbox" name="lastDay" [checked]="lastDay()" (change)="lastDay.set($any($event.target).checked); drop('day')"> {{ s.lastDay }}</label>
          @if (e['day']) { <span class="ww-error" id="sf-day-e">{{ e['day'] }}</span> }</div>
      }
      <div class="ww-field" [class.is-invalid]="!!e['time']"><label for="sf-time">{{ timeLabel() }} <span class="ww-req">{{ c.req }}</span></label>
        <input class="ww-input" id="sf-time" type="time" name="timeOfDay" [value]="time()" (input)="time.set($any($event.target).value); drop('time')" (change)="time.set($any($event.target).value)"
          [attr.aria-invalid]="e['time'] ? 'true' : null" [attr.aria-describedby]="e['time'] ? 'sf-time-e' : 'sf-time-h'">
        <span class="ww-hint" id="sf-time-h">{{ s.timeHint }}</span>
        @if (e['time']) { <span class="ww-error" id="sf-time-e">{{ e['time'] }}</span> }</div>
      <fieldset id="sf-who" [attr.aria-describedby]="e['recipients'] ? 'sf-who-e' : 'sf-who-h'" [class.is-invalid]="!!e['recipients']">
        <legend>{{ s.recipients }} <span class="ww-req">{{ c.req }}</span></legend>
        <span class="ww-hint" id="sf-who-h">{{ s.recipientsHint }}</span>
        <div class="ww-field"><label for="sf-who-q">{{ c.findPerson }}</label>
          <input #sfwhoq id="sf-who-q" class="ww-input" type="search" autocomplete="off" [value]="pick.term()" (input)="pick.typed(sfwhoq.value)"
            (keydown.enter)="$event.preventDefault()" aria-describedby="sf-who-qh" />
          <span class="ww-hint" id="sf-who-qh">{{ c.findPersonHint }}</span></div>
        @if (!pick.shown().length) { <p class="ww-hint">{{ s.noPeople }}</p> }
        <ul class="rpt-checks">
          @for (p of pick.shown(); track p.id) {
            <li><label><input type="checkbox" name="recipients" [value]="p.id" [checked]="who().has(p.id)" (change)="flip(p.id)"> {{ p.name }}</label></li>
          }
        </ul>
        @if (e['recipients']) { <span class="ww-error" id="sf-who-e">{{ e['recipients'] }}</span> }
      </fieldset>
      <fieldset [attr.aria-describedby]="e['format'] ? 'sf-fmt-e' : 'sf-fmt-h'">
        <legend>{{ s.form }} <span class="ww-req">{{ c.req }}</span></legend>
        <label><input type="radio" name="format" value="csv" [checked]="format() === 'csv'" (change)="format.set('csv'); drop('format')"> {{ s.csv }}</label>
        <label><input type="radio" name="format" value="print_link" [checked]="format() === 'print_link'" (change)="format.set('print_link'); drop('format')"> {{ s.print }}</label>
        <span class="ww-hint" id="sf-fmt-h">{{ s.formHint }}</span>
        @if (e['format']) { <span class="ww-error" id="sf-fmt-e">{{ e['format'] }}</span> }
      </fieldset>
      <p class="ww-hint">{{ r.deliveryNote }}</p>
      <p class="ww-hint">{{ r.emailNote }}</p>
      <div class="ww-formfoot">
        <button type="button" class="ww-btn" (click)="cancel()">{{ c.cancel }}</button>
        <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.save }}</button>
      </div>
    </form>
  `,
})
export class ScheduleFormPage implements OnInit {
  readonly c = rpt.common;
  readonly r = rpt4;
  readonly s = rpt4.form;
  readonly f = REPORTS_FORMS;
  readonly frequencies = ['daily', 'weekly', 'monthly'];
  readonly monthDays = Array.from({ length: 28 }, (_, i) => i + 1);
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly toast = inject(Toast);
  private readonly router = inject(Router);
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  private readonly attempt = new OpAttempt();

  readonly saved = signal<SavedReport[]>([]);
  readonly dashboards = signal<DashboardListItem[]>([]);
  readonly name = signal('');
  readonly source = signal('');
  readonly often = signal('');
  readonly dow = signal('');
  readonly dom = signal('');
  readonly lastDay = signal(false);
  readonly time = signal('');
  readonly format = signal<'csv' | 'print_link'>('csv');
  readonly who = signal(new Set<string>());
  /** Run 17 R4 (F1934): the recipients picker searches every person (GET /reports/people?q=); chosen people stay chosen. */
  readonly pick = new PeopleSearch(this.api, this.who);
  // orchestrator R3-R5 gate item 4: no search fires after the form page is gone
  private readonly stopPick = inject(DestroyRef).onDestroy(() => this.pick.cancel());
  readonly errs = signal<Record<string, string>>({});
  readonly summary = signal(false);
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  readonly timeLabel = computed(() => fmt(this.s.time, { zone: this.session.me()?.organization?.defaultTimeZone ?? 'UTC' }));

  ngOnInit(): void {
    this.api.get<unknown>('/reports/saved').then((l) => this.saved.set(itemsOf<SavedReport>(l).filter((x) => x.state === 'active')), () => this.saved.set([]));
    this.api.get<unknown>('/reports/dashboards').then((l) => this.dashboards.set(itemsOf<DashboardListItem>(l).filter((x) => x.state !== 'retired')), () => this.dashboards.set([]));
    void this.pick.load();
  }

  flip(id: string): void {
    const next = new Set(this.who());
    if (next.has(id)) next.delete(id);
    else next.add(id);
    this.who.set(next);
    this.drop('recipients');
  }

  drop(key: string): void {
    if (!(key in this.errs())) return;
    const next = { ...this.errs() };
    delete next[key];
    this.errs.set(next);
  }

  cancel(): void {
    this.dirty.clear(this.f.schedule);
    void this.router.navigate(['/reports/schedules']);
  }

  async save(): Promise<void> {
    if (this.busy()) return;
    const errs: Record<string, string> = {};
    const name = this.name().trim();
    if (!name) errs['name'] = this.s.nameRequired;
    const [kind, id] = this.source().split(':');
    if (!id) errs['source'] = this.s.sourceRequired;
    const often = this.often();
    if (!often) errs['frequency'] = this.s.oftenRequired;
    if (often === 'weekly' && !this.dow()) errs['day'] = this.s.dayRequired;
    if (often === 'monthly' && !this.lastDay() && !this.dom()) errs['day'] = this.s.dayRequired;
    const time = this.time().trim();
    if (!/^([01]\d|2[0-3]):[0-5]\d$/.test(time)) errs['time'] = this.s.timeRequired;
    if (!this.who().size) errs['recipients'] = this.s.recipientsRequired;
    this.failure.set(null);
    if (Object.keys(errs).length) {
      this.errs.set(errs);
      this.summary.set(true);
      setTimeout(() => document.getElementById('sf-sum')?.focus());
      return;
    }
    this.summary.set(false);
    const body = {
      name, kind: kind === 'dash' ? 'executive_summary' : 'report_delivery', savedReportId: kind === 'saved' ? id : null, dashboardId: kind === 'dash' ? id : null,
      frequency: often, dayOfWeek: often === 'weekly' ? Number(this.dow()) : null, dayOfMonth: often === 'monthly' && !this.lastDay() ? Number(this.dom()) : null,
      lastDay: often === 'monthly' && this.lastDay(), timeOfDay: time, format: this.format(), recipients: [...this.who()],
    };
    this.busy.set(true);
    try {
      const v = await this.op.post<ReportSchedule>('/reports/schedules', body, this.attempt.op(body));
      this.attempt.done();
      this.dirty.clear(this.f.schedule);
      this.toast.show(fmt(this.s.saved, { name: v.name, when: v.nextRunLocal ? localWhen(v.nextRunLocal) : this.r.schedules.noNext }));
      await this.router.navigate(['/reports/schedules', v.id]);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      const map: Record<string, string> = { savedReportId: 'source', dashboardId: 'source', kind: 'source', dayOfWeek: 'day', dayOfMonth: 'day', lastDay: 'day', timeOfDay: 'time' };
      const known = new Set(['name', 'source', 'frequency', 'day', 'time', 'format', 'recipients']);
      const fe: Record<string, string> = {};
      for (const [k, m] of Object.entries(fieldErrors(x))) fe[map[k] ?? k] = m;
      this.errs.set(Object.fromEntries(Object.entries(fe).filter(([k]) => known.has(k))));
      if (!Object.keys(fe).length || Object.keys(fe).some((k) => !known.has(k))) this.failure.set(detailOf(x, x.status === 412 ? this.c.conflict : this.c.failed));
    } finally {
      this.busy.set(false);
    }
  }
}

/**
 * The schedule at /reports/schedules/:id (scr-rpt-schedule-form, the existing schedule): what, when, the format and the recipients with the
 * server's live flag (a dropped recipient is marked with why and when). No edit route (K327): Pause, Resume and Retire only.
 */
@Component({
  selector: 'ww-rpt-schedule-view',
  imports: [RouterLink, StateBanner, ScheduleActionDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.rpt-acts{display:flex;flex-wrap:wrap;gap:var(--ww-s2)}dd{overflow-wrap:anywhere}`],
  template: `
    <nav class="ww-crumbs" [attr.aria-label]="c.breadcrumb"><ol><li>{{ c.reports }}&ngsp;</li><li><a routerLink="/reports/schedules">{{ r.schedules.title }}</a>&ngsp;</li>
      <li aria-current="page">{{ v.crumb }}</li></ol></nav>
    @if (error(); as e) { <ww-state [error]="e" [what]="v.what" (retry)="load()" /> }
    @else if (sch(); as x) {
      <div class="ww-pagehead">
        <div><h1 id="page-h" tabindex="-1">{{ x.name }}</h1><p class="ww-sub">{{ v.noEdit }}</p></div>
        @if (changer() && x.state !== 'retired') {
          <div class="ww-actions rpt-acts">
            @if (x.state === 'active') { <button type="button" class="ww-btn" (click)="acting.set('pause')">{{ r.schedules.confirm['pause'] }}</button> }
            @if (x.state === 'paused') { <button type="button" class="ww-btn" [disabled]="busy()" (click)="resume(x)">{{ r.schedules.resume }}</button> }
            <button type="button" class="ww-btn" (click)="acting.set('retire')">{{ r.schedules.confirm['retire'] }}</button>
          </div>
        }
      </div>
      @if (failure(); as fl) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ fl }}</p></div></div> }
      <section class="ww-card" [attr.aria-label]="x.name">
        <dl class="ww-dl">
          <div><dt>{{ v.kind }}</dt><dd>{{ r.kinds[x.kind] ?? x.kind }}</dd></div>
          <div><dt>{{ r.schedules.frequency }}</dt><dd>{{ freq(x) }}</dd></div>
          <div><dt>{{ r.schedules.nextRun }}</dt><dd>{{ x.nextRunLocal ? local(x.nextRunLocal) : r.schedules.noNext }}</dd></div>
          <div><dt>{{ r.schedules.format }}</dt><dd>{{ r.formats[x.format] ?? x.format }}</dd></div>
          <div><dt>{{ r.schedules.state }}</dt><dd>{{ state(x) }}</dd></div>
          <div><dt>{{ v.owner }}</dt><dd>{{ x.ownerName }}</dd></div>
          @if (x.skippedText) { <div><dt>{{ r.schedules.last }}</dt><dd>{{ x.skippedText }}</dd></div> }
          @if (x.retiredAt) { <div><dt>{{ r.states['retired'] }}</dt><dd>{{ retired(x) }}</dd></div> }
        </dl>
        <h2>{{ r.schedules.recipients }}</h2>
        <ul>
          @for (p of x.recipients; track p.userId) {
            <li>{{ p.name }}@if (!p.live) { <span class="ww-hint"> - {{ dropped(p.removedReason, p.removedAt) }}</span> }</li>
          }
        </ul>
      </section>
      <p class="ww-asof">{{ zoneText() }}</p>
      @if (acting(); as k) { <ww-rpt-schedule-act [schedule]="x" [kind]="k" (closed)="acting.set(null)" (done)="applied($event, k)" /> }
    } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class ScheduleViewPage implements OnInit {
  readonly c = rpt.common;
  readonly r = rpt4;
  readonly v = rpt4.view;
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly toast = inject(Toast);
  private readonly route = inject(ActivatedRoute);
  private readonly session = inject(Session);
  private readonly attempt = new OpAttempt();

  readonly sch = signal<ReportSchedule | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  readonly acting = signal<'pause' | 'retire' | null>(null);
  readonly changer = computed(() => canChange(this.session));
  private readonly zone = computed(() => this.session.me()?.organization?.defaultTimeZone ?? 'UTC');
  readonly zoneText = computed(() => fmt(this.r.zone, { zone: this.zone() }));

  freq = frequencyText;
  local = localWhen;
  state = stateText;
  retired = (x: ReportSchedule) => fmt(this.v.retiredOn, { when: formatWhen(x.retiredAt, this.zone()), reason: x.retiredReason ?? '' });
  dropped = (reason: string | null, at: string | null) =>
    fmt(this.v.removed, { reason: this.v.reasons[reason ?? 'removed'] ?? reason ?? this.v.reasons['removed'], when: at ? formatWhen(at, this.zone()) : '' });

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      this.sch.set(await this.api.get<ReportSchedule>(`/reports/schedules/${encodeURIComponent(this.route.snapshot.paramMap.get('id') ?? '')}`));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.error.set(x);
    }
  }

  async resume(s: ReportSchedule): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.failure.set(null);
    try {
      const v = await postAction(this.op, this.attempt, s, 'resume', null);
      this.attempt.done();
      this.applied(v, 'resume');
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      this.failure.set(detailOf(x, this.c.failed));
    } finally {
      this.busy.set(false);
    }
  }

  applied(v: ReportSchedule, kind: Act): void {
    this.acting.set(null);
    this.sch.set(v);
    this.toast.show(fmt(this.r.schedules.done[kind], { name: v.name }));
  }
}

const fileUrl = (id: string) => `/api/v1/reports/deliveries/${encodeURIComponent(id)}/file`;

/**
 * scr-rpt-deliveries "Delivery log" (/reports/schedules/deliveries; RPT-03-AC2/AC3/AC4, RPT-21-AC2, F-45). GET /reports/deliveries (own
 * schedules; all with reports.administer) or ?mine=true ("Delivered to me", the only view of a person who cannot make schedules); a Schedule
 * filter asks scheduleId. Rows are counted, never stored; email is queued, never claimed as sent. The recipient's own delivered CSV row
 * downloads the stored file (GET /reports/deliveries/{id}/file, the recipient only); other delivered rows of the caller open the delivery.
 */
@Component({
  selector: 'ww-rpt-deliveries',
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`td{overflow-wrap:anywhere}.rpt-tabs{display:flex;flex-wrap:wrap;gap:var(--ww-s2);margin-bottom:var(--ww-s3)}`],
  template: `
    <nav class="ww-crumbs" [attr.aria-label]="c.breadcrumb"><ol><li>{{ c.reports }}&ngsp;</li><li><a routerLink="/reports/schedules">{{ r.schedules.title }}</a>&ngsp;</li>
      <li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    @if (canLog()) {
      <div class="rpt-tabs" role="tablist" [attr.aria-label]="s.tabs">
        <button type="button" role="tab" class="ww-btn" [attr.aria-selected]="tab() === 'log'" [class.ww-btn--primary]="tab() === 'log'" (click)="show('log')">{{ s.tabLog }}</button>
        <button type="button" role="tab" class="ww-btn" [attr.aria-selected]="tab() === 'mine'" [class.ww-btn--primary]="tab() === 'mine'" (click)="show('mine')">{{ s.tabMine }}</button>
      </div>
    }
    <p class="ww-asof">{{ zoneText() }}</p>
    <form class="ww-filters" role="search" [attr.aria-label]="s.filters" (submit)="$event.preventDefault()">
      <div class="ww-field"><label for="dl-sch">{{ s.schedule }} <span class="ww-req">{{ c.opt }}</span></label>
        <select class="ww-select" id="dl-sch" name="scheduleId" (change)="pick($any($event.target).value)">
          <option value="" [selected]="!scheduleId()">{{ s.allSchedules }}</option>
          @for (x of schedules(); track x.id) { <option [value]="x.id" [selected]="scheduleId() === x.id">{{ x.name }}</option> }
        </select></div>
    </form>
    @if (error(); as e) { <ww-state [error]="e" [what]="s.what" [whatData]="s.whatData" (retry)="load()" /> }
    @else if (rows(); as l) {
      @if (!l.length) {
        <div class="ww-empty"><h2>{{ s.empty }}</h2><p>{{ s.emptyBody }}</p><a class="ww-btn" routerLink="/reports/schedules">{{ s.openSchedules }}</a></div>
      } @else {
        <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.when }}</th><th scope="col">{{ s.schedule }}</th><th scope="col">{{ s.recipient }}</th><th scope="col">{{ s.method }}</th>
            <th scope="col">{{ s.status }}</th><th scope="col" class="ww-r">{{ s.rows }}</th><th scope="col">{{ s.open }}</th></tr></thead>
          <tbody>
            @for (d of l; track d.id) {
              <tr>
                <td>{{ when(d.deliveredAt) }}&ngsp;</td>
                <td>{{ d.scheduleName ?? c.none }}&ngsp;</td>
                <td>{{ d.recipientName }}&ngsp;</td>
                <td>{{ d.method ? (s.methods[d.method] ?? d.method) : c.none }}&ngsp;</td>
                <td><span [class]="'ww-status ww-status--' + (d.status === 'delivered' ? 'success' : d.status === 'failed' ? 'danger' : 'neutral')">{{ s.statuses[d.status] ?? d.status }}</span>&ngsp;</td>
                <td class="ww-r">{{ d.rowCount ?? c.none }}&ngsp;</td>
                <td>
                  @if (mineDelivered(d)) {
                    @if (d.method === 'csv_file') { <a [href]="file(d.id)" download>{{ s.download }}</a> }
                    @else if (route(d); as l2) { <a [routerLink]="l2.path" [queryParams]="l2.query">{{ s.openDelivery }}</a> }
                  }
                </td>
              </tr>
            }
          </tbody></table></div>
        <p class="ww-listfoot">{{ count(l.length) }}</p>
      }
    } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
    <p class="ww-hint">{{ s.neverStored }}</p>
    <p class="ww-hint">{{ r.emailNote }} {{ s.queuedNote }}</p>
  `,
})
export class DeliveriesPage implements OnInit {
  readonly c = rpt.common;
  readonly r = rpt4;
  readonly s = rpt4.deliveries;
  private readonly api = inject(Api);
  private readonly session = inject(Session);

  readonly canLog = computed(() => canChange(this.session));
  readonly tab = signal<'log' | 'mine'>('log');
  readonly scheduleId = signal('');
  readonly schedules = signal<ReportSchedule[]>([]);
  readonly rows = signal<ReportDelivery[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  private readonly zone = computed(() => this.session.me()?.organization?.defaultTimeZone ?? 'UTC');
  readonly zoneText = computed(() => fmt(this.r.timesZone, { zone: this.zone() }));
  private seq = 0;

  when = (iso: string) => formatWhen(iso, this.zone());
  count = (n: number) => fmt(this.s.count, { n });
  file = fileUrl;
  route = (d: ReportDelivery) => linkParts(d.link);
  mineDelivered = (d: ReportDelivery) => d.status === 'delivered' && d.recipientUserId === this.session.me()?.user?.id && (d.method === 'csv_file' || !!d.link);

  ngOnInit(): void {
    if (!this.canLog()) this.tab.set('mine');
    this.api.get<unknown>('/reports/schedules').then((l) => this.schedules.set(itemsOf<ReportSchedule>(l)), () => this.schedules.set([]));
    void this.load();
  }

  show(t: 'log' | 'mine'): void {
    if (this.tab() === t) return;
    this.tab.set(t);
    void this.load();
  }

  pick(id: string): void {
    this.scheduleId.set(id);
    void this.load();
  }

  async load(): Promise<void> {
    const n = ++this.seq;
    this.error.set(null);
    this.rows.set(null);
    try {
      const l = itemsOf<ReportDelivery>(await this.api.get<unknown>('/reports/deliveries', { scheduleId: this.scheduleId() || null, mine: this.tab() === 'mine' ? true : null }));
      if (n === this.seq) this.rows.set(l);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (n === this.seq) this.error.set(x);
    }
  }
}

/**
 * The delivery a message links to (/reports/schedules/deliveries/:id, the server's ReportingDeliveryLinks): the caller's own delivered row
 * (GET /reports/deliveries?mine=true) and its stored CSV (the file of the same run when the link is the in-app or email row).
 */
@Component({
  selector: 'ww-rpt-delivery',
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" [attr.aria-label]="c.breadcrumb"><ol><li>{{ c.reports }}&ngsp;</li><li><a routerLink="/reports/schedules/deliveries">{{ s.title }}</a>&ngsp;</li>
      <li aria-current="page">{{ s.one }}</li></ol></nav>
    @if (error(); as e) { <ww-state [error]="e" [what]="s.what" [whatData]="s.whatData" (retry)="load()" /> }
    @else if (loaded()) {
      @if (row(); as d) {
        <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ d.scheduleName ?? s.one }}</h1><p class="ww-sub">{{ when(d.deliveredAt) }}</p></div>
          @if (fileId(); as f) { <div class="ww-actions"><a class="ww-btn ww-btn--primary" [href]="file(f)" download>{{ s.download }}</a></div> }</div>
        <section class="ww-card" [attr.aria-label]="s.one">
          <dl class="ww-dl">
            <div><dt>{{ s.method }}</dt><dd>{{ d.method ? (s.methods[d.method] ?? d.method) : c.none }}</dd></div>
            <div><dt>{{ s.status }}</dt><dd>{{ s.statuses[d.status] ?? d.status }}</dd></div>
            <div><dt>{{ s.rows }}</dt><dd>{{ d.rowCount ?? c.none }}</dd></div>
          </dl>
          @if (fileId()) { <p class="ww-hint">{{ s.fileNote }}</p> }
        </section>
      } @else { <div class="ww-empty"><h1 id="page-h" tabindex="-1">{{ s.one }}</h1><p>{{ s.notFound }}</p><a class="ww-btn" routerLink="/reports/schedules/deliveries">{{ s.title }}</a></div> }
    } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class DeliveryPage implements OnInit {
  readonly c = rpt.common;
  readonly s = rpt4.deliveries;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly session = inject(Session);
  readonly mine = signal<ReportDelivery[]>([]);
  readonly loaded = signal(false);
  readonly error = signal<ApiError | null>(null);
  readonly row = computed(() => this.mine().find((d) => d.id === this.route.snapshot.paramMap.get('id') && d.status === 'delivered') ?? null);
  readonly fileId = computed(() => {
    const d = this.row();
    if (!d) return null;
    if (d.method === 'csv_file') return d.id;
    return this.mine().find((x) => x.runId === d.runId && x.method === 'csv_file' && x.status === 'delivered')?.id ?? null;
  });
  file = fileUrl;
  when = (iso: string) => formatWhen(iso, this.session.me()?.organization?.defaultTimeZone ?? 'UTC');

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      this.mine.set(itemsOf<ReportDelivery>(await this.api.get<unknown>('/reports/deliveries', { mine: true })));
      this.loaded.set(true);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.error.set(x);
    }
  }
}
