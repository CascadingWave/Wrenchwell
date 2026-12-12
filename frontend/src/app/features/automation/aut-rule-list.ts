import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { WoDialog } from '../work-orders/dialog';
import { AutPaused, AutState, AutTransition, AutVerb } from './aut-common';
import { AUT_PAUSE_FORM, AutEngine, AutFlash, AutRule, AutRuleRow, AutTemplate, at, detailOf, errorsOf, itemsOf, outcomeWord } from './aut-models';
import { aut } from './aut-strings';
import { r5 } from '../../core/strings/records-r5';

/**
 * scr-aut-rule-list (/admin/automation; PLT-55 AC1, PLT-59, PLT-61; K142): the rules with code, name, event, sites, state word with icon and
 * the last run; Start from a template (the six starter templates; a template creates a disabled draft and opens it); the kill switch (Pause
 * all rules / Resume all rules with a reason, aut-pause; automation.administer, else disabled with the reason) and the paused banner.
 * Enable and Disable per row with automation.enable. No delete control (rules are retired, never deleted).
 */
@Component({
  selector: 'ww-aut-rule-list',
  imports: [RouterLink, StateBanner, WoDialog, AutPaused, AutState, AutTransition],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    .aut-why{display:flex;gap:4px;align-items:center;font-size:13px;color:var(--ww-mid);margin:4px 0 0}
    .aut-tpls{list-style:none;padding:0;margin:0;display:grid;gap:var(--ww-s3);grid-template-columns:repeat(auto-fill,minmax(260px,1fr))}
    .aut-tpls li{border:1px solid var(--ww-border);border-radius:6px;padding:var(--ww-s3);display:flex;flex-direction:column;gap:var(--ww-s2)}
    .aut-tpls li p{margin:0}
    .aut-head-actions{display:flex;flex-wrap:wrap;gap:var(--ww-s2);align-items:flex-start}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.admin }}</li><li>{{ c.automation }}</li><li aria-current="page">{{ s.crumb }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p><p class="ww-hint" data-testid="aut-rules-help">{{ r5.rulesHelp }}</p></div>
      <div class="ww-mainaction aut-head-actions">
        @if (canCreate) { <a class="ww-btn ww-btn--primary" routerLink="/admin/automation/rules/new">{{ s.newRule }}</a> }
        <a class="ww-btn" routerLink="/admin/automation/runs">{{ s.runLog }}</a>
        @if (engine.state(); as e) {
          @if (canAdminister) {
            <button type="button" class="ww-btn" (click)="openPause(!e.paused)">{{ e.paused ? s.resume : s.pause }}</button>
          } @else {
            <div><button type="button" class="ww-btn" disabled aria-describedby="aut-pause-why">{{ e.paused ? s.resume : s.pause }}</button>
              <p class="aut-why" id="aut-pause-why"><svg class="ww-ico" aria-hidden="true" focusable="false"><use href="#i-lock"></use></svg>{{ s.pauseWhy }}</p></div>
          }
        }
      </div>
    </div>
    <ww-aut-paused />
    @if (loadError(); as e) {
      @if (e.kind === 'denied') {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ s.deniedTitle }}</h2><p>{{ s.deniedBody }}</p></div></div>
      } @else { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    } @else if (rows(); as list) {
      <div class="ww-actions">
        <button type="button" class="ww-btn" [attr.aria-expanded]="showTemplates()" aria-controls="aut-tpl" (click)="showTemplates.set(!showTemplates())">{{ showTemplates() ? s.hideTemplates : s.templates }}</button>
      </div>
      @if (showTemplates()) {
        <section class="ww-card" id="aut-tpl" aria-labelledby="aut-tpl-h">
          <h2 id="aut-tpl-h">{{ s.templatesTitle }}</h2><p class="ww-hint">{{ s.templatesIntro }}</p>
          @if (!canCreate) { <p class="aut-why">{{ s.createWhy }}</p> }
          @if (tplFailure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ f }}</h2></div></div> }
          @if (templates().length) {
            <ul class="aut-tpls">@for (t of templates(); track t.code) {
              <li><strong>{{ t.name }}</strong>@if (t.description) { <p class="ww-hint">{{ t.description }}</p> }
                <div><button type="button" class="ww-btn ww-btn-sm ww-btn--primary" [disabled]="!canCreate || busy()" (click)="useTemplate(t)">{{ s.useTemplate }}</button></div></li>
            }</ul>
          } @else { <p class="ww-muted">{{ s.noTemplates }}</p> }
        </section>
      }
      @if (list.length) {
        <form class="ww-filters" role="search" [attr.aria-label]="s.filterForm" data-ww-nodirty (submit)="$event.preventDefault(); applyFilters()">
          <div class="ww-field"><label for="ar-q">{{ s.search }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" id="ar-q" type="search" [value]="draftQ()" (input)="draftQ.set($any($event.target).value)"></div>
          <div class="ww-field"><label for="ar-st">{{ s.state }} <span class="ww-req">{{ c.opt }}</span></label>
            <select class="ww-select" id="ar-st" (change)="draftState.set($any($event.target).value)">
              <option value="" [selected]="!draftState()">{{ s.all }}</option>
              @for (k of stateKeys; track k) { <option [value]="k" [selected]="draftState() === k">{{ stateText(k) }}</option> }
            </select></div>
          <div class="ww-field"><label for="ar-ev">{{ s.event }} <span class="ww-req">{{ c.opt }}</span></label>
            <select class="ww-select" id="ar-ev" (change)="draftEvent.set($any($event.target).value)">
              <option value="" [selected]="!draftEvent()">{{ s.all }}</option>
              @for (ev of eventOptions(); track ev.code) { <option [value]="ev.code" [selected]="draftEvent() === ev.code">{{ ev.label }}</option> }
            </select></div>
          <button class="ww-btn" type="submit">{{ s.apply }}</button>
        </form>
        @if (shown().length) {
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
            <thead><tr><th scope="col">{{ s.code }}</th><th scope="col">{{ s.name }}</th><th scope="col">{{ s.eventCol }}</th><th scope="col">{{ s.sites }}</th>
              <th scope="col">{{ s.stateCol }}</th><th scope="col">{{ s.lastRun }}</th><th scope="col">{{ s.actions }}</th></tr></thead>
            <tbody>@for (r of shown(); track r.id) {
              <tr><td> {{ r.code }}</td>
                <td> <a class="ww-rec" [routerLink]="['/admin/automation/rules', r.id]">{{ r.name }}</a></td>
                <td> {{ r.triggerEventLabel || eventLabel(r.triggerEvent) }}</td>
                <td> {{ sitesText(r) }}</td>
                <td> <ww-aut-state [state]="r.state" />@if (r.needsAttention) { <span class="ww-status ww-status--warning"><svg class="ww-ico" aria-hidden="true" focusable="false"><use href="#i-alert"></use></svg>{{ s.needsAttention }}</span> }</td>
                <td> {{ lastRunText(r) }}</td>
                <td> <a class="ww-btn ww-btn-sm" [routerLink]="['/admin/automation/rules', r.id]" [attr.aria-label]="editName(r)">{{ s.edit }}</a>
                  @if (canEnable && (r.state === 'draft' || r.state === 'disabled')) { <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="enableName(r)" (click)="ask(r, 'enable')">{{ s.enable }}</button> }
                  @if (canEnable && r.state === 'enabled') { <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="disableName(r)" (click)="ask(r, 'disable')">{{ s.disable }}</button> }</td></tr>
            }</tbody></table>
            <div class="ww-listfoot"><span role="status">{{ countText() }}</span><span>{{ zoneFoot() }}</span></div></div>
        } @else { <div class="ww-empty"><h2>{{ s.noMatch }}</h2></div> }
      } @else {
        <div class="ww-empty"><svg class="ww-ico ww-ico--lg" aria-hidden="true" focusable="false"><use href="#i-gear"></use></svg><h2>{{ s.empty }}</h2><p>{{ s.emptyBody }}</p>
          @if (canCreate) { <div class="ww-actions" style="justify-content:center"><a class="ww-btn ww-btn--primary" routerLink="/admin/automation/rules/new">{{ s.newRule }}</a></div> }</div>
      }
    } @else {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ s.loadingRules }}</div></div>
    }
    @if (pausing() !== null) {
      <ww-wo-dialog [heading]="pausing() ? s.pauseTitle : s.resumeTitle" [intro]="pausing() ? s.pauseIntro : s.resumeIntro" (dismissed)="closePause()">
        <form class="ww-form" [attr.data-ww-form]="pauseKey" (submit)="$event.preventDefault(); submitPause()" novalidate>
          <div class="ww-field" [class.is-invalid]="!!pauseError()"><label for="aut-pause-reason">{{ s.reason }} <span class="ww-req">{{ c.req }}</span></label>
            <textarea class="ww-textarea" id="aut-pause-reason" rows="3" maxlength="500" [value]="pauseReason()" (input)="pauseReason.set($any($event.target).value)"
              aria-describedby="aut-pause-reason-h aut-pause-reason-e" [attr.aria-invalid]="pauseError() ? 'true' : null"></textarea>
            <span class="ww-hint" id="aut-pause-reason-h">{{ s.reasonHint }}</span>
            @if (pauseError(); as pe) { <span class="ww-error" id="aut-pause-reason-e">{{ pe }}</span> }</div>
          @if (pauseFailure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ s.engineFailed }}</h2><p>{{ f }}</p></div></div> }
          <div class="ww-formfoot">
            <button type="button" class="ww-btn" (click)="closePause()">{{ c.cancel }}</button>
            <button type="submit" class="ww-btn" [class.ww-btn--danger]="pausing()" [class.ww-btn--primary]="!pausing()" [disabled]="busy()">{{ pausing() ? s.pause : s.resume }}</button>
          </div>
        </form>
      </ww-wo-dialog>
    }
    @if (asking(); as a) { <ww-aut-transition [rule]="a.rule" [verb]="a.verb" (closed)="asking.set(null)" (done)="asking.set(null); load()" /> }
  `,
})
export class AutRuleList implements OnInit {
  readonly s = aut.list;
  /** Run 13 R5 FLT-55: what a rule may and may not do. */
  readonly r5 = r5;
  readonly c = aut.common;
  readonly pauseKey = AUT_PAUSE_FORM;
  readonly stateKeys = ['draft', 'enabled', 'disabled', 'retired'];
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly router = inject(Router);
  private readonly toast = inject(Toast);
  private readonly dirty = inject(DirtyTracker);
  private readonly flash = inject(AutFlash);
  private readonly title = inject(Title);
  readonly engine = inject(AutEngine);
  readonly canCreate = this.session.can('automation.create');
  readonly canEnable = this.session.can('automation.enable');
  readonly canAdminister = this.session.can('automation.administer');

  readonly rows = signal<AutRuleRow[] | null>(null);
  readonly templates = signal<AutTemplate[]>([]);
  readonly showTemplates = signal(false);
  readonly loadError = signal<ApiError | null>(null);
  readonly tplFailure = signal<string | null>(null);
  readonly busy = signal(false);
  readonly draftQ = signal('');
  readonly draftState = signal('');
  readonly draftEvent = signal('');
  private readonly applied = signal({ q: '', state: '', event: '' });
  readonly pausing = signal<boolean | null>(null);
  readonly pauseReason = signal('');
  readonly pauseError = signal<string | null>(null);
  readonly pauseFailure = signal<string | null>(null);
  readonly asking = signal<{ rule: AutRuleRow; verb: AutVerb } | null>(null);
  private readonly zone = this.session.me()?.organization.defaultTimeZone ?? 'UTC';

  readonly eventOptions = computed(() => {
    const seen = new Map<string, string>();
    for (const r of this.rows() ?? []) if (!seen.has(r.triggerEvent)) seen.set(r.triggerEvent, r.triggerEventLabel || r.triggerEvent);
    return [...seen].map(([code, label]) => ({ code, label }));
  });

  readonly shown = computed(() => {
    const a = this.applied();
    const q = a.q.trim().toLowerCase();
    return (this.rows() ?? []).filter((r) => (!a.state || r.state === a.state) && (!a.event || r.triggerEvent === a.event)
      && (!q || `${r.code} ${r.name} ${r.description ?? ''}`.toLowerCase().includes(q)));
  });

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    void this.load();
    void this.loadTemplates();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    try {
      const body = await this.api.get<unknown>('/automation/rules', { pageSize: 200 });
      const list = itemsOf<AutRuleRow>(body);
      this.rows.set(list);
      if (!list.length) this.showTemplates.set(true);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.loadError.set(x);
    }
  }

  private async loadTemplates(): Promise<void> {
    try {
      this.templates.set(itemsOf<AutTemplate>(await this.api.get<unknown>('/automation/templates')));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.templates.set([]);
    }
  }

  /** PLT-55 AC1: POST /automation/rules { templateCode, params } makes a disabled draft; the new rule opens for review. */
  async useTemplate(t: AutTemplate): Promise<void> {
    if (!this.canCreate || this.busy()) return;
    this.busy.set(true);
    this.tplFailure.set(null);
    try {
      const siteId = this.session.siteId();
      const made = await this.api.post<AutRule>('/automation/rules', { templateCode: t.code, params: {}, siteIds: siteId ? [siteId] : null });
      this.toast.show(fmt(this.s.created, { code: made.code, name: made.name }));
      this.flash.set(made.id, 'created');
      await this.router.navigate(['/admin/automation/rules', made.id]);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const fe = Object.values(errorsOf(x));
      this.tplFailure.set(fe.length ? fe.join(' ') : detailOf(x, aut.form.saveFailed));
    } finally {
      this.busy.set(false);
    }
  }

  applyFilters(): void {
    this.applied.set({ q: this.draftQ(), state: this.draftState(), event: this.draftEvent() });
  }

  ask(rule: AutRuleRow, verb: AutVerb): void {
    if (this.canEnable) this.asking.set({ rule, verb });
  }

  openPause(pause: boolean): void {
    if (!this.canAdminister) return;
    this.pauseReason.set('');
    this.pauseError.set(null);
    this.pauseFailure.set(null);
    this.pausing.set(pause);
  }

  closePause(): void {
    this.dirty.clear(this.pauseKey);
    this.pausing.set(null);
  }

  /** PLT-61: POST /automation/engine { paused, reason }; a reason is required both ways. */
  async submitPause(): Promise<void> {
    const pause = this.pausing();
    if (pause === null || this.busy()) return;
    const reason = this.pauseReason().trim();
    if (!reason) {
      this.pauseError.set(pause ? this.s.pauseReasonRequired : this.s.resumeReasonRequired);
      setTimeout(() => document.getElementById('aut-pause-reason')?.focus());
      return;
    }
    this.pauseError.set(null);
    this.busy.set(true);
    try {
      await this.engine.setPaused(pause, reason);
      this.closePause();
      this.toast.show(pause ? this.s.pausedDone : this.s.resumedDone);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const fe = errorsOf(x);
      if (fe['reason']) this.pauseError.set(fe['reason']);
      else this.pauseFailure.set(detailOf(x, this.s.engineFailed));
    } finally {
      this.busy.set(false);
    }
  }

  stateText = (k: string) => aut.states[k] ?? k;
  eventLabel = (code: string) => code;
  sitesText = (r: AutRuleRow) => (r.siteIds === null || r.siteIds === undefined ? this.s.allSites : (r.siteNames?.length ? r.siteNames.join(', ') : this.siteNames(r.siteIds)));
  private siteNames(ids: string[]): string {
    const all = this.session.me()?.sites ?? [];
    return ids.map((id) => all.find((x) => x.id === id)?.name ?? this.c.dash).join(', ');
  }
  lastRunText = (r: AutRuleRow) => (r.lastRunOutcome ? `${outcomeWord(r.lastRunOutcome)}${r.lastRunAt ? ', ' + at(r.lastRunAt, this.zone) : ''}` : this.c.dash);
  editName = (r: AutRuleRow) => fmt(this.s.editName, { code: r.code });
  enableName = (r: AutRuleRow) => fmt(this.s.enableName, { code: r.code });
  disableName = (r: AutRuleRow) => fmt(this.s.disableName, { code: r.code });
  countText = () => (this.shown().length === 1 ? this.s.showingOne : fmt(this.s.showing, { n: this.shown().length, total: this.rows()?.length ?? 0 }));
  zoneFoot = () => fmt(this.c.zoneFoot, { zone: this.zone });
}
