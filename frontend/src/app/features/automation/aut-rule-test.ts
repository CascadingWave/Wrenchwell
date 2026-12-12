import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { StateBanner } from '../../shell/ui';
import { AutPaused, AutState } from './aut-common';
import { AUT_TEST_FORM, AutDryRun, AutPastEvent, AutRule, at, detailOf, errorsOf, itemsOf, reasonWord } from './aut-models';
import { aut } from './aut-strings';

interface WoOption { id: string; number: string; title: string }

/**
 * scr-aut-rule-test (/admin/automation/rules/:id/test; PLT-58 AC3, K139): a dry run of the rule's CURRENT version against a work order (typed
 * number or title, chosen from the matches) or a recent past event of the rule's kind (GET /automation/events, K144). POST
 * /automation/rules/{id}/test { sample { subjectType, subjectId } } or { eventAuditId }; the answer is shown as "Dry run: nothing was changed",
 * would run or would not run with the reason in words, each condition matched or not, and the actions that would run. Nothing else is
 * written. The form is not an edit (data-ww-nodirty).
 */
@Component({
  selector: 'ww-aut-rule-test',
  imports: [RouterLink, StateBanner, AutPaused, AutState],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    .aut-opts{list-style:none;margin:4px 0 0;padding:0;border:1px solid var(--ww-border);border-radius:6px;max-height:240px;overflow:auto}
    .aut-opts li{padding:6px 10px;cursor:pointer}
    .aut-opts li[aria-selected="true"],.aut-opts li:hover,.aut-opts li:focus{background:var(--ww-chip-info-bg)}
    .aut-radios{border:0;padding:0;margin:0 0 var(--ww-s3)}
    .aut-radios legend{font-weight:600;margin-bottom:4px}
    .aut-radios label{display:inline-flex;gap:6px;align-items:center;margin-right:var(--ww-s4)}
    .aut-res ul,.aut-res ol{margin:0 0 var(--ww-s3)}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.admin }}</li><li><a routerLink="/admin/automation">{{ c.automation }}</a></li><li aria-current="page">{{ s.crumb }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      <div class="ww-mainaction"><a class="ww-btn" [routerLink]="['/admin/automation/rules', id]">{{ s.back }}</a></div></div>
    <ww-aut-paused />
    @if (loadError(); as e) {
      @if (e.kind === 'denied') {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ f.deniedTitle }}</h2><p>{{ f.deniedBody }}</p></div></div>
      } @else { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    } @else if (rule(); as r) {
      <form class="ww-form" [attr.data-ww-form]="formKey" data-ww-nodirty [attr.aria-label]="s.formLabel" (submit)="$event.preventDefault(); run()" novalidate>
        <div class="ww-field"><span class="ww-label">{{ s.rule }}</span>
          <p><strong>{{ r.code }} {{ r.name }}</strong> <ww-aut-state [state]="r.state" /> <span class="ww-hint">{{ versionText(r) }}</span></p></div>
        <fieldset class="aut-radios"><legend>{{ s.against }}</legend>
          <label><input type="radio" name="aut-mode" value="record" [checked]="mode() === 'record'" (change)="setMode('record')"> {{ s.record }}</label>
          <label><input type="radio" name="aut-mode" value="event" [checked]="mode() === 'event'" (change)="setMode('event')"> {{ s.pastEvent }}</label>
        </fieldset>
        @if (mode() === 'record') {
          <div class="ww-field" [class.is-invalid]="!!recordError()"><label for="aut-rec">{{ s.sampleRecord }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="aut-rec" type="text" autocomplete="off" role="combobox" aria-autocomplete="list" aria-controls="aut-rec-opts"
              [attr.aria-expanded]="options().length > 0" [value]="query()" (input)="search($any($event.target).value)"
              [attr.aria-describedby]="'aut-rec-h' + (recordError() ? ' aut-rec-e' : '')" [attr.aria-invalid]="recordError() ? 'true' : null">
            <span class="ww-hint" id="aut-rec-h">{{ s.recordHint }}</span>
            @if (options().length) {
              <ul class="aut-opts" id="aut-rec-opts" role="listbox" [attr.aria-label]="s.matches">
                @for (o of options(); track o.id) {
                  <li role="option" tabindex="0" [attr.aria-selected]="picked()?.id === o.id" (click)="pick(o)" (keydown.enter)="$event.preventDefault(); pick(o)">{{ o.number }} {{ o.title }}</li>
                }
              </ul>
            } @else if (searched() && !picked()) { <p class="ww-muted">{{ s.noMatches }}</p> }
            @if (recordError(); as e) { <span class="ww-error" id="aut-rec-e">{{ e }}</span> }</div>
        } @else {
          <div class="ww-field" [class.is-invalid]="!!eventError()"><label for="aut-ev">{{ s.event }} <span class="ww-req">{{ c.req }}</span></label>
            <select class="ww-select" id="aut-ev" (change)="eventId.set($any($event.target).value)"
              [attr.aria-invalid]="eventError() ? 'true' : null" [attr.aria-describedby]="eventError() ? 'aut-ev-e' : null">
              <option value="" [selected]="!eventId()">{{ s.chooseEvent }}</option>
              @for (ev of events(); track ev.id) { <option [value]="ev.id" [selected]="ev.id === eventId()">{{ ev.label }}</option> }
            </select>
            @if (eventsLoaded() && !events().length) { <p class="ww-muted">{{ s.noEvents }}</p> }
            @if (eventError(); as e) { <span class="ww-error" id="aut-ev-e">{{ e }}</span> }</div>
        }
        @if (failure(); as fl) {
          <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ s.failed }}</h2><p>{{ fl }}</p></div></div>
        }
        <div class="ww-formfoot">
          <a class="ww-btn" [routerLink]="['/admin/automation/rules', id]">{{ c.cancel }}</a>
          <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy() || !canTest" [attr.aria-describedby]="canTest ? null : 'aut-test-why'">{{ s.run }}</button>
        </div>
        @if (!canTest) { <p class="ww-hint" id="aut-test-why">{{ s.testWhy }}</p> }
      </form>
      @if (result(); as res) {
        <section class="ww-card aut-res" aria-labelledby="aut-res-h" role="status">
          <h2 id="aut-res-h">{{ s.resultTitle }}</h2>
          <p>{{ s.resultBody }}</p>
          <p><strong>{{ res.wouldFire ? s.wouldRun : wouldNot(res) }}</strong></p>
          <h3>{{ s.conditions }}</h3>
          @if (res.conditions?.length) {
            <ul>@for (cd of res.conditions; track $index) {
              <li>{{ cd.label }}: <span class="ww-chip" [class.ww-chip--success]="cd.matched" [class.ww-chip--danger]="!cd.matched">{{ cd.matched ? s.matched : s.notMatched }}</span></li>
            }</ul>
          } @else { <p class="ww-muted">{{ s.noConditions }}</p> }
          <h3>{{ s.actions }}</h3>
          @if (res.actions?.length) {
            <ol>@for (a of res.actions; track $index) { <li>{{ a.description || a.label || a.kind }}</li> }</ol>
          } @else { <p class="ww-muted">{{ s.noActions }}</p> }
        </section>
      }
    } @else {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ s.loadingRule }}</div></div>
    }
  `,
})
export class AutRuleTest implements OnInit {
  readonly s = aut.test;
  readonly f = aut.form;
  readonly c = aut.common;
  readonly formKey = AUT_TEST_FORM;
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly title = inject(Title);
  private readonly route = inject(ActivatedRoute);
  readonly canTest = this.session.can('automation.edit');
  readonly id = this.route.snapshot.paramMap.get('id') ?? '';

  readonly rule = signal<AutRule | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly mode = signal<'record' | 'event'>('record');
  readonly query = signal('');
  readonly options = signal<WoOption[]>([]);
  readonly searched = signal(false);
  readonly picked = signal<WoOption | null>(null);
  readonly events = signal<AutPastEvent[]>([]);
  readonly eventsLoaded = signal(false);
  readonly eventId = signal('');
  readonly recordError = signal<string | null>(null);
  readonly eventError = signal<string | null>(null);
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  readonly result = signal<AutDryRun | null>(null);
  private seq = 0;
  private readonly zone = this.session.me()?.organization.defaultTimeZone ?? 'UTC';

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    void this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    try {
      this.rule.set(await this.api.get<AutRule>(`/automation/rules/${this.id}`));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.loadError.set(x);
    }
  }

  setMode(m: 'record' | 'event'): void {
    this.mode.set(m);
    this.result.set(null);
    if (m === 'event' && !this.eventsLoaded()) void this.loadEvents();
  }

  /** K144: GET /automation/events?ruleId&limit answers recent audit events the rule's event matches. */
  private async loadEvents(): Promise<void> {
    try {
      const body = await this.api.get<unknown>('/automation/events', { ruleId: this.id, triggerEvent: this.rule()?.triggerEvent, limit: 25 });
      this.events.set(itemsOf<Record<string, unknown>>(body).map((e) => this.eventOf(e)).filter((e): e is AutPastEvent => !!e));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.events.set([]);
    } finally {
      this.eventsLoaded.set(true);
    }
  }

  private eventOf(e: Record<string, unknown>): AutPastEvent | null {
    const id = (e['eventAuditId'] ?? e['auditId'] ?? e['id']) as string | undefined;
    if (!id) return null;
    const when = (e['occurredAt'] ?? e['at']) as string | undefined;
    const what = (e['label'] ?? e['actionLabel'] ?? e['eventLabel'] ?? e['action']) as string | undefined;
    const subject = (e['subjectLabel'] ?? e['entityLabel'] ?? e['subjectNumber']) as string | undefined;
    const zone = (e['siteTzId'] as string | undefined) ?? this.zone;
    return { id, label: [when ? at(when, zone) : '', what ?? '', subject ?? ''].filter(Boolean).join(' - ') || id };
  }

  async search(text: string): Promise<void> {
    this.query.set(text);
    this.picked.set(null);
    this.recordError.set(null);
    const q = text.trim();
    const n = ++this.seq;
    if (q.length < 2) {
      this.options.set([]);
      this.searched.set(false);
      return;
    }
    try {
      const body = await this.api.get<unknown>('/work-orders', { q, pageSize: 10, siteId: this.session.siteId() || null });
      if (n !== this.seq) return;
      this.options.set(itemsOf<WoOption>(body).map((w) => ({ id: w.id, number: w.number, title: w.title })));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (n === this.seq) this.options.set([]);
    } finally {
      if (n === this.seq) this.searched.set(true);
    }
  }

  pick(o: WoOption): void {
    this.picked.set(o);
    this.query.set(`${o.number} ${o.title}`);
    this.options.set([]);
    this.recordError.set(null);
  }

  /** K139: POST /automation/rules/{id}/test; only the dry run row is written by the server. */
  async run(): Promise<void> {
    if (this.busy() || !this.canTest) return;
    this.failure.set(null);
    let body: Record<string, unknown>;
    if (this.mode() === 'record') {
      const typed = this.query().trim().split(/\s+/)[0]?.toUpperCase() ?? '';
      const o = this.picked() ?? this.options().find((x) => x.number.toUpperCase() === typed) ?? null;
      if (!o) {
        this.recordError.set(this.s.errRecord);
        setTimeout(() => document.getElementById('aut-rec')?.focus());
        return;
      }
      this.picked.set(o);
      body = { sample: { subjectType: 'work_order', subjectId: o.id } };
    } else {
      if (!this.eventId()) {
        this.eventError.set(this.s.errEvent);
        setTimeout(() => document.getElementById('aut-ev')?.focus());
        return;
      }
      this.eventError.set(null);
      body = { eventAuditId: this.eventId() };
    }
    this.busy.set(true);
    this.result.set(null);
    try {
      const res = await this.api.post<AutDryRun>(`/automation/rules/${this.id}/test`, body);
      this.result.set({ ...res, wouldFire: res?.wouldFire === true });
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const fe = Object.values(errorsOf(x));
      this.failure.set(fe.length ? fe.join(' ') : detailOf(x, this.s.failed));
    } finally {
      this.busy.set(false);
    }
  }

  wouldNot = (r: AutDryRun) => fmt(this.s.wouldNotRun, { reason: (reasonWord(r.reasonCode) || aut.reasons['conditions_false']).toLowerCase() });
  versionText = (r: AutRule) => `${fmt(this.f.current, { n: r.currentVersion })}, ${r.enabledVersion ? fmt(this.f.running, { n: r.enabledVersion }) : this.f.notRunning}`;
}
