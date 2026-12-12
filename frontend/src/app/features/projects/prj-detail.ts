import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { WoDialog } from '../work-orders/dialog';
import {
  OPEN_STATUSES, PrjState, Project, ProjectMember, ProjectProgress, ProjectRollup, SEALED_STATUSES, WoCandidate, detailOf, fieldErrors, itemsOf, num, stateWord, usd,
} from './prj-models';
import { prj } from './prj-strings';

type Tab = 'orders' | 'cost' | 'progress';
type Ask = { kind: 'hold' | 'cancel' } | { kind: 'close' } | { kind: 'link' } | { kind: 'unlink'; order: ProjectMember };

/**
 * scr-prj-detail (/projects/:id; WOM-61, WOM-62, WOM-63; spec 7, 10; forks K151, K154): the header (code, name, state word with icon, owner,
 * sites, planned dates, progress, the partial-view note WITHOUT any hidden count), the actions (Activate and Edit with projects.edit; Put on
 * hold, Resume, Close project and Cancel project with projects.administer; each disabled with its reason when not allowed), and the tabs Orders
 * (members, Add work orders prj-link, Remove per row with a reason prompt for an order In progress, prj-unlink), Cost and time (the read-time
 * roll-up; money only with work_orders.view_costs, a sentence otherwise) and Progress (counts by status, overdue, the percent with its
 * formula). Close (prj-close) lists the open member orders and says it closes no work order; nothing is written to any work order here.
 */
@Component({
  selector: 'ww-prj-detail',
  imports: [RouterLink, StateBanner, WoDialog, PrjState],
  changeDetection: ChangeDetectionStrategy.OnPush,
  preserveWhitespaces: true, // the facts read 'Open 4', not 'Open4' (dt and dd are separate words)
  styles: [`
    .prj-tabs{display:flex;flex-wrap:wrap;border-bottom:1px solid var(--ww-border);margin:var(--ww-s4) 0}
    .prj-tabs button{background:none;border:0;border-bottom:3px solid transparent;min-height:44px;padding:0 var(--ww-s4);font:inherit;color:var(--ww-ink);cursor:pointer}
    .prj-tabs button[aria-selected="true"]{border-bottom-color:var(--ww-brand-dark);font-weight:600;color:var(--ww-brand-dark)}
    .prj-facts{display:grid;grid-template-columns:repeat(auto-fill,minmax(180px,1fr));gap:var(--ww-s3);margin:0 0 var(--ww-s3)}
    .prj-facts > div{margin:0}.prj-facts dt{font-size:13px;color:var(--ww-mid)}.prj-facts dd{margin:0;font-weight:600}
    .prj-actions{display:flex;flex-wrap:wrap;gap:var(--ww-s2);align-items:flex-start}
    .prj-why{font-size:13px;color:var(--ww-mid);margin:4px 0 0;max-width:360px}
    .prj-picks{list-style:none;padding:0;margin:0;max-height:300px;overflow:auto}
    .prj-bar{height:8px;background:var(--ww-chip-neutral-bg);border-radius:4px;overflow:hidden;max-width:320px}
    .prj-bar > span{display:block;height:100%;background:var(--ww-brand-strong)}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.workOrders }}</li><li><a routerLink="/projects">{{ c.projects }}</a></li><li aria-current="page">{{ project()?.code ?? '' }}</li></ol></nav>
    @if (loadError(); as e) {
      @if (e.kind === 'not-found') { <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ d.notFound }}</h1><p class="ww-sub">{{ d.notFoundBody }}</p></div></div> }
      @else { <ww-state [error]="e" [what]="d.what" (retry)="load()" /> }
    } @else if (project(); as p) {
      <div class="ww-pagehead">
        <div><h1 id="page-h" tabindex="-1">{{ p.name }}</h1>
          <p class="ww-sub"><span class="ww-mono">{{ p.code }}</span> <ww-prj-state [state]="p.state" /></p></div>
        <div class="prj-actions">
          @if (p.state === 'draft') {
            <div><button type="button" class="ww-btn ww-btn--primary" [disabled]="!canEdit || busy()" [attr.aria-describedby]="canEdit ? null : 'prj-edit-why'" (click)="transition('active')">{{ d.activate }}</button></div>
          }
          @if (p.state === 'on_hold') {
            <div><button type="button" class="ww-btn" [disabled]="!canAdminister || busy()" [attr.aria-describedby]="canAdminister ? null : 'prj-admin-why'" (click)="transition('active')">{{ d.resume }}</button></div>
          }
          @if (p.state === 'active') {
            <div><button type="button" class="ww-btn" [disabled]="!canAdminister" [attr.aria-describedby]="canAdminister ? null : 'prj-admin-why'" (click)="open({ kind: 'hold' })">{{ d.hold }}</button></div>
          }
          <div><button type="button" class="ww-btn" [disabled]="!closeAllowed()" [attr.aria-describedby]="closeAllowed() ? null : 'prj-close-why'"
            [attr.title]="closeAllowed() ? null : closeWhy()" (click)="open({ kind: 'close' })">{{ d.close }}</button>
            @if (!closeAllowed()) { <p class="prj-why" id="prj-close-why">{{ closeWhy() }}</p> }</div>
          @if (!sealed()) {
            <div><button type="button" class="ww-btn ww-btn--danger" [disabled]="!canAdminister" [attr.aria-describedby]="canAdminister ? null : 'prj-admin-why'" (click)="open({ kind: 'cancel' })">{{ d.cancelProject }}</button></div>
            @if (canEdit) { <div><a class="ww-btn" [routerLink]="['/projects', p.id, 'edit']">{{ d.edit }}</a></div> }
          }
          @if (!canAdminister && !sealed()) { <p class="prj-why" id="prj-admin-why">{{ d.adminWhy }}</p> }
          @if (!canEdit && p.state === 'draft') { <p class="prj-why" id="prj-edit-why">{{ d.editWhy }}</p> }
        </div>
      </div>
      @if (p.partialView) { <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">i</span><div><p>{{ d.partial }}</p></div></div> }
      @if (actionError(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ d.transitionFailed }}</h2><p>{{ f }}</p></div></div> }
      <dl class="prj-facts">
        <div><dt>{{ d.owner }}</dt> <dd>{{ p.ownerName }}@if (p.ownerActive === false) { <span class="ww-chip ww-chip--warning">{{ d.ownerInactive }}</span> }</dd></div>
        <div><dt>{{ d.sites }}</dt> <dd>{{ (p.siteNames ?? []).join(', ') }}</dd></div>
        <div><dt>{{ d.dates }}</dt> <dd>{{ dates(p) }}</dd></div>
        @if (p.plannedBudgetCost !== null && p.plannedBudgetCost !== undefined) { <div><dt>{{ d.budget }}</dt> <dd>{{ money(p.plannedBudgetCost) }}</dd></div> }
        @if (p.plannedHours !== null && p.plannedHours !== undefined) { <div><dt>{{ d.hours }}</dt> <dd>{{ hoursText(p.plannedHours) }}</dd></div> }
        @if (p.budgetRef) { <div><dt>{{ d.reference }}</dt> <dd>{{ p.budgetRef }}</dd></div> }
        <div><dt>{{ d.progressTitle }}</dt> <dd>@if (p.progressPercent === null || p.progressPercent === undefined) { {{ d.noProgress }} }
          @else { <span [attr.title]="d.formula">{{ fmtPct(p.progressPercent) }}</span><span class="prj-bar" aria-hidden="true"><span [style.width.%]="p.progressPercent"></span></span> }</dd></div>
      </dl>
      @if (p.state === 'on_hold' && p.holdReason) { <p class="ww-sub">{{ fmtText(d.holdReason, { reason: p.holdReason }) }}</p> }
      @if (p.state === 'cancelled' && p.cancelReason) { <p class="ww-sub">{{ fmtText(d.cancelReason, { reason: p.cancelReason }) }}</p> }
      @if (p.state === 'closed' && p.openOrdersAtClose) { <p class="ww-sub">{{ fmtText(d.closedOpen, { n: p.openOrdersAtClose }) }}</p> }

      <div class="prj-tabs" role="tablist" [attr.aria-label]="p.name">
        <button type="button" role="tab" id="prj-tab-orders" aria-controls="prj-panel" [attr.aria-selected]="tab() === 'orders'" (click)="go('orders')">{{ d.tabs.orders }}</button>
        <button type="button" role="tab" id="prj-tab-cost" aria-controls="prj-panel" [attr.aria-selected]="tab() === 'cost'" (click)="go('cost')">{{ d.tabs.cost }}</button>
        <button type="button" role="tab" id="prj-tab-progress" aria-controls="prj-panel" [attr.aria-selected]="tab() === 'progress'" (click)="go('progress')">{{ d.tabs.progress }}</button>
      </div>
      <div id="prj-panel" role="tabpanel" [attr.aria-labelledby]="'prj-tab-' + tab()">
        @switch (tab()) {
          @case ('orders') {
            <div class="ww-actions">
              <div><button type="button" class="ww-btn ww-btn--primary" [disabled]="!linkAllowed()" [attr.aria-describedby]="linkAllowed() ? null : 'prj-link-why'" (click)="open({ kind: 'link' })">{{ d.addOrders }}</button>
                @if (!linkAllowed()) { <p class="prj-why" id="prj-link-why">{{ linkWhy() }}</p> }</div>
            </div>
            @if ((p.orders ?? []).length) {
              <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ d.ordersCaption }}</caption>
                <thead><tr><th scope="col">{{ d.number }}</th><th scope="col">{{ d.titleCol }}</th><th scope="col">{{ d.asset }}</th><th scope="col">{{ d.status }}</th>
                  <th scope="col">{{ d.site }}</th><th scope="col">{{ d.due }}</th><th scope="col">{{ d.actions }}</th></tr></thead>
                <tbody>@for (o of grouped(); track o.id) {
                  <tr><td><a class="ww-rec ww-mono" [routerLink]="['/work-orders', o.id]">{{ o.number }}</a></td>
                    <td>{{ o.title }}@if (parentNumber(o); as pn) { <span class="ww-hint"> {{ fmtText(d.followUp, { number: pn }) }}</span> }</td>
                    <td>{{ o.assetName ?? c.dash }}</td>
                    <td>{{ o.statusLabel || o.status }}</td>
                    <td>{{ o.siteName }}</td>
                    <td>{{ o.dueDate ?? c.dash }}@if (o.overdue) { <span class="ww-status ww-status--danger"><svg class="ww-ico" aria-hidden="true" focusable="false"><use href="#i-alert"></use></svg>{{ d.overdue }}</span> }</td>
                    <td><button type="button" class="ww-btn ww-btn-sm" [disabled]="!unlinkAllowed(o)" [attr.aria-label]="fmtText(d.removeName, { number: o.number })"
                      [attr.aria-describedby]="unlinkAllowed(o) ? null : 'prj-link-why'" (click)="askUnlink(o)">{{ d.remove }}</button></td></tr>
                }</tbody></table></div>
            } @else { <div class="ww-empty"><h2>{{ d.noOrders }}</h2></div> }
          }
          @case ('cost') {
            <section class="ww-card" aria-labelledby="prj-cost-h"><h2 id="prj-cost-h">{{ d.costTitle }}</h2>
              @if (rollupError(); as re) { <ww-state [error]="re" [what]="d.what" (retry)="loadRollup()" /> }
              @else if (rollup(); as r) {
                <p class="ww-hint">{{ fmtText(d.asOf, { at: when(r.asOf) }) }}</p>
                @if (r.partialView) { <p class="ww-hint">{{ d.partial }}</p> }
                @if (!r.costsVisible) { <p>{{ d.noCosts }}</p> }
                <dl class="prj-facts">
                  @if (r.costsVisible) {
                    <div><dt>{{ d.totalCost }}</dt> <dd>{{ r.totalCost === null || r.totalCost === undefined ? d.rateMissing : money(r.totalCost) }}</dd></div>
                    <div><dt>{{ d.laborCost }}</dt> <dd>{{ r.laborCost === null || r.laborCost === undefined ? d.rateMissing : money(r.laborCost) }}</dd></div>
                    <div><dt>{{ d.otherCost }}</dt> <dd>{{ r.otherCost === null || r.otherCost === undefined ? c.dash : money(r.otherCost) }}</dd></div>
                    @if (r.plannedBudgetCost !== null && r.plannedBudgetCost !== undefined) { <div><dt>{{ d.plannedBudget }}</dt> <dd>{{ money(r.plannedBudgetCost) }}</dd></div> }
                  }
                  <div><dt>{{ d.laborHours }}</dt> <dd>{{ hoursText(r.laborHours) }}</dd></div>
                  @if (r.plannedHours !== null && r.plannedHours !== undefined) { <div><dt>{{ d.plannedHours }}</dt> <dd>{{ hoursText(r.plannedHours) }}</dd></div> }
                  <div><dt>{{ d.downtime }}</dt> <dd>{{ hoursText(r.downtimeHours) }}</dd></div>
                  <div><dt>{{ d.parts }}</dt> <dd>{{ r.partLineCount ?? 0 }}</dd></div>
                </dl>
                <p class="ww-hint">{{ d.partsNote }}</p>
                @if (r.rateMissing) { <p class="ww-chip ww-chip--warning">{{ d.rateMissingNote }}</p> }
              } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
            </section>
          }
          @case ('progress') {
            <section class="ww-card" aria-labelledby="prj-prog-h"><h2 id="prj-prog-h">{{ d.progressTitle }}</h2>
              @if (progressError(); as pe) { <ww-state [error]="pe" [what]="d.what" (retry)="loadProgress()" /> }
              @else if (progress(); as g) {
                @if (g.partialView) { <p class="ww-hint">{{ d.partial }}</p> }
                @if (!g.total) { <p>{{ d.noProgress }}</p> }
                @else {
                  <p><strong [attr.title]="d.formula">{{ g.percent === null || g.percent === undefined ? d.noProgress : d.percent + ': ' + fmtPct(g.percent) }}</strong></p>
                  <p class="ww-hint">{{ d.formula }}</p>
                  <dl class="prj-facts">
                    <div><dt>{{ d.total }}</dt> <dd>{{ g.total }}</dd></div>
                    <div><dt>{{ d.open }}</dt> <dd>{{ g.open }}</dd></div>
                    <div><dt>{{ d.completed }}</dt> <dd>{{ g.completed }}</dd></div>
                    <div><dt>{{ d.closed }}</dt> <dd>{{ g.closed }}</dd></div>
                    <div><dt>{{ d.cancelled }}</dt> <dd>{{ g.cancelled }}</dd></div>
                    <div><dt>{{ d.overdueCount }}</dt> <dd>{{ g.overdue }}</dd></div>
                  </dl>
                }
              } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
            </section>
          }
        }
      </div>

      @if (asking(); as a) {
        @switch (a.kind) {
          @case ('link') {
            <ww-wo-dialog [heading]="fmtText(d.linkTitle, { code: p.code })" [intro]="d.linkIntro" (dismissed)="dismiss('prj-link')">
              <form class="ww-form" data-ww-form="prj-link" (submit)="$event.preventDefault(); link()" novalidate>
                <div class="ww-field"><label for="prj-link-q">{{ d.linkSearch }} <span class="ww-req">{{ c.opt }}</span></label>
                  <input class="ww-input" id="prj-link-q" type="search" [value]="linkQ()" (input)="search($any($event.target).value)"></div>
                @if (candidates().length) {
                  <ul class="prj-picks" [attr.aria-label]="d.linkCaption">@for (w of candidates(); track w.id) {
                    <li><label class="ww-check" [for]="'prj-pick-' + w.id"><input type="checkbox" [id]="'prj-pick-' + w.id" [checked]="picked().includes(w.id)"
                      (change)="pick(w.id, $any($event.target).checked)"> {{ w.number }} {{ w.title }} ({{ w.statusLabel || w.status }}, {{ w.siteName }})</label></li>
                  }</ul>
                } @else { <p class="ww-muted">{{ d.linkNone }}</p> }
                @if (dialogError(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ d.linkFailed }}</h2><p>{{ f }}</p></div></div> }
                @if (refusals().length) {
                  <div class="ww-banner ww-banner--hold" role="alert"><span class="ww-banner-ico" aria-hidden="true">!</span><div><h2>{{ d.linkRefused }}</h2>
                    <ul>@for (r of refusals(); track $index) { <li>{{ r }}</li> }</ul></div></div>
                }
                <div class="ww-formfoot">
                  <button type="button" class="ww-btn" (click)="dismiss('prj-link')">{{ c.cancel }}</button>
                  <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ d.linkSubmit }}</button>
                </div>
              </form>
            </ww-wo-dialog>
          }
          @case ('unlink') {
            @if (a.kind === 'unlink') {
              <ww-wo-dialog [heading]="fmtText(d.unlinkTitle, { number: a.order.number, code: p.code })" [intro]="d.unlinkIntro" (dismissed)="dismiss('prj-unlink')">
                <form class="ww-form" data-ww-form="prj-unlink" (submit)="$event.preventDefault(); unlink(a.order)" novalidate>
                  <div class="ww-field" [class.is-invalid]="!!reasonError()"><label for="prj-unlink-reason">{{ d.reason }} <span class="ww-req">{{ c.req }}</span></label>
                    <textarea class="ww-textarea" id="prj-unlink-reason" rows="3" maxlength="200" [value]="reason()" (input)="reason.set($any($event.target).value)"
                      [attr.aria-invalid]="reasonError() ? 'true' : null" [attr.aria-describedby]="reasonError() ? 'prj-unlink-reason-e' : null"></textarea>
                    @if (reasonError(); as re) { <span class="ww-error" id="prj-unlink-reason-e">{{ re }}</span> }</div>
                  @if (dialogError(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ d.unlinkFailed }}</h2><p>{{ f }}</p></div></div> }
                  <div class="ww-formfoot">
                    <button type="button" class="ww-btn" (click)="dismiss('prj-unlink')">{{ c.cancel }}</button>
                    <button type="submit" class="ww-btn ww-btn--danger" [disabled]="busy()">{{ d.unlinkSubmit }}</button>
                  </div>
                </form>
              </ww-wo-dialog>
            }
          }
          @case ('close') {
            <ww-wo-dialog [heading]="fmtText(d.closeTitle, { code: p.code })" [intro]="d.closeRule" (dismissed)="dismiss('prj-close')">
              <form class="ww-form" data-ww-form="prj-close" (submit)="$event.preventDefault(); transition('closed')" novalidate>
                @if (openMembers().length) {
                  <p>{{ d.closeOpen }}</p>
                  <ul>@for (o of openMembers(); track o.id) { <li><span class="ww-mono">{{ o.number }}</span> {{ o.title }} ({{ o.statusLabel || o.status }})</li> }</ul>
                } @else { <p>{{ d.closeNone }}</p> }
                <p><strong>{{ d.closeRule }}</strong></p>
                <div class="ww-field"><label for="prj-close-reason">{{ d.reason }} <span class="ww-req">{{ c.opt }}</span></label>
                  <textarea class="ww-textarea" id="prj-close-reason" rows="2" maxlength="200" [value]="reason()" (input)="reason.set($any($event.target).value)"></textarea></div>
                @if (dialogError(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ d.closeFailed }}</h2><p>{{ f }}</p></div></div> }
                <div class="ww-formfoot">
                  <button type="button" class="ww-btn" (click)="dismiss('prj-close')">{{ d.keep }}</button>
                  <button type="submit" class="ww-btn ww-btn--danger" [disabled]="busy()">{{ d.closeSubmit }}</button>
                </div>
              </form>
            </ww-wo-dialog>
          }
          @default {
            <ww-wo-dialog [heading]="fmtText(a.kind === 'hold' ? d.holdTitle : d.cancelTitle, { code: p.code })" [intro]="a.kind === 'hold' ? d.holdIntro : d.cancelIntro"
              (dismissed)="dismiss('prj-' + a.kind)">
              <form class="ww-form" [attr.data-ww-form]="'prj-' + a.kind" (submit)="$event.preventDefault(); transition(a.kind === 'hold' ? 'on_hold' : 'cancelled')" novalidate>
                <div class="ww-field" [class.is-invalid]="!!reasonError()"><label for="prj-tr-reason">{{ d.reason }} <span class="ww-req">{{ c.req }}</span></label>
                  <textarea class="ww-textarea" id="prj-tr-reason" rows="3" maxlength="200" [value]="reason()" (input)="reason.set($any($event.target).value)"
                    [attr.aria-invalid]="reasonError() ? 'true' : null" [attr.aria-describedby]="reasonError() ? 'prj-tr-reason-e' : null"></textarea>
                  @if (reasonError(); as re) { <span class="ww-error" id="prj-tr-reason-e">{{ re }}</span> }</div>
                @if (dialogError(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ d.transitionFailed }}</h2><p>{{ f }}</p></div></div> }
                <div class="ww-formfoot">
                  <button type="button" class="ww-btn" (click)="dismiss('prj-' + a.kind)">{{ d.keep }}</button>
                  <button type="submit" class="ww-btn ww-btn--danger" [disabled]="busy()">{{ a.kind === 'hold' ? d.holdSubmit : d.cancelSubmit }}</button>
                </div>
              </form>
            </ww-wo-dialog>
          }
        }
      }
    } @else { <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ c.loading }}</div></div> }
  `,
})
export class PrjDetail implements OnInit {
  readonly d = prj.detail;
  readonly c = prj.common;
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly toast = inject(Toast);
  private readonly dirty = inject(DirtyTracker);
  private readonly title = inject(Title);
  private readonly id = inject(ActivatedRoute).snapshot.paramMap.get('id') ?? '';
  readonly canEdit = this.session.can('projects.edit');
  readonly canAdminister = this.session.can('projects.administer');

  readonly project = signal<Project | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly actionError = signal<string | null>(null);
  readonly tab = signal<Tab>('orders');
  readonly rollup = signal<ProjectRollup | null>(null);
  readonly rollupError = signal<ApiError | null>(null);
  readonly progress = signal<ProjectProgress | null>(null);
  readonly progressError = signal<ApiError | null>(null);
  readonly asking = signal<Ask | null>(null);
  readonly busy = signal(false);
  readonly reason = signal('');
  readonly reasonError = signal<string | null>(null);
  readonly dialogError = signal<string | null>(null);
  readonly refusals = signal<string[]>([]);
  readonly linkQ = signal('');
  readonly candidates = signal<WoCandidate[]>([]);
  readonly picked = signal<string[]>([]);
  private searchSeq = 0;

  readonly sealed = computed(() => ['closed', 'cancelled'].includes(this.project()?.state ?? ''));
  readonly closeAllowed = computed(() => this.canAdminister && ['active', 'on_hold'].includes(this.project()?.state ?? ''));
  readonly closeWhy = computed(() => (!this.canAdminister ? this.d.adminWhy : this.sealed() ? fmt(this.d.sealedWhy, { state: stateWord(this.project()?.state ?? '') }) : this.d.closeWhy));
  readonly linkAllowed = computed(() => this.canEdit && ['draft', 'active'].includes(this.project()?.state ?? ''));
  readonly linkWhy = computed(() => {
    const st = this.project()?.state ?? '';
    if (!this.canEdit) return this.d.editWhy;
    if (st === 'on_hold') return this.d.holdWhy;
    return fmt(this.d.sealedWhy, { state: stateWord(st) });
  });
  readonly openMembers = computed(() => (this.project()?.orders ?? []).filter((o) => OPEN_STATUSES.includes(o.status)));
  /** Members grouped under their parent (follow-ups after the parent, spec 7.2), by number otherwise. */
  readonly grouped = computed(() => {
    const list = [...(this.project()?.orders ?? [])];
    const ids = new Set(list.map((o) => o.id));
    const roots = list.filter((o) => !o.parentWorkOrderId || !ids.has(o.parentWorkOrderId));
    const out: ProjectMember[] = [];
    for (const r of roots) {
      out.push(r);
      for (const ch of list.filter((o) => o.parentWorkOrderId === r.id)) out.push(ch);
    }
    for (const o of list) if (!out.includes(o)) out.push(o);
    return out;
  });

  ngOnInit(): void {
    this.title.setTitle(this.d.pageTitle);
    void this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    try {
      this.project.set(await this.api.get<Project>(`/projects/${this.id}`));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.loadError.set(x);
    }
  }

  async loadRollup(): Promise<void> {
    this.rollupError.set(null);
    try {
      this.rollup.set(await this.api.get<ProjectRollup>(`/projects/${this.id}/rollup`));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.rollupError.set(x);
    }
  }

  async loadProgress(): Promise<void> {
    this.progressError.set(null);
    try {
      this.progress.set(await this.api.get<ProjectProgress>(`/projects/${this.id}/progress`));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.progressError.set(x);
    }
  }

  go(t: Tab): void {
    this.tab.set(t);
    if (t === 'cost') void this.loadRollup();
    if (t === 'progress') void this.loadProgress();
  }

  open(a: Ask): void {
    this.reason.set('');
    this.reasonError.set(null);
    this.dialogError.set(null);
    this.refusals.set([]);
    this.actionError.set(null);
    if (a.kind === 'link') {
      this.picked.set([]);
      this.linkQ.set('');
      void this.search('');
    }
    this.asking.set(a);
  }

  dismiss(key: string): void {
    this.dirty.clear(key);
    this.asking.set(null);
  }

  private refreshFigures(): void {
    this.rollup.set(null);
    this.progress.set(null);
    if (this.tab() === 'cost') void this.loadRollup();
    if (this.tab() === 'progress') void this.loadProgress();
  }

  // ---------------------------------------------------------------- MB1 link (prj-link)

  async search(q: string): Promise<void> {
    this.linkQ.set(q);
    const seq = ++this.searchSeq;
    const p = this.project();
    try {
      const body = await this.api.get<unknown>('/work-orders', { q: q.trim() || null, pageSize: 25 });
      if (seq !== this.searchSeq) return;
      const members = new Set((p?.orders ?? []).map((o) => o.id));
      this.candidates.set(itemsOf<WoCandidate>(body).filter((w) => !members.has(w.id) && !w.projectId && !SEALED_STATUSES.includes(w.status)
        && (!p || p.siteIds.includes(w.siteId))));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (seq === this.searchSeq) this.candidates.set([]);
    }
  }

  pick(id: string, on: boolean): void {
    this.picked.set(on ? [...new Set([...this.picked(), id])] : this.picked().filter((x) => x !== id));
  }

  async link(): Promise<void> {
    const p = this.project();
    if (!p || this.busy()) return;
    if (!this.picked().length) {
      this.dialogError.set(this.d.linkChoose);
      return;
    }
    this.busy.set(true);
    this.dialogError.set(null);
    this.refusals.set([]);
    try {
      const res = await this.api.post<{ added?: string[]; refused?: { number?: string | null; message: string }[]; project?: Project }>(`/projects/${p.id}/orders`,
        { workOrderIds: this.picked() });
      if (res?.project) this.project.set(res.project);
      else await this.load();
      this.refreshFigures();
      const refused = res?.refused ?? [];
      this.dirty.clear('prj-link');
      if (refused.length) {
        this.refusals.set(refused.map((r) => r.message));
        this.picked.set([]);
        void this.search(this.linkQ());
      } else this.asking.set(null);
      if (res?.added?.length) this.toast.show(fmt(this.d.linkDone, { n: res.added.length, code: p.code }));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.dialogError.set(detailOf(x, this.d.linkFailed));
    } finally {
      this.busy.set(false);
    }
  }

  // ---------------------------------------------------------------- MB2 unlink (prj-unlink when In progress)

  unlinkAllowed(o: ProjectMember): boolean {
    return this.canEdit && !this.sealed() && !SEALED_STATUSES.includes(o.status);
  }

  askUnlink(o: ProjectMember): void {
    if (!this.unlinkAllowed(o)) return;
    if (o.status === 'in_progress') this.open({ kind: 'unlink', order: o });
    else void this.unlink(o);
  }

  async unlink(o: ProjectMember): Promise<void> {
    const p = this.project();
    if (!p || this.busy()) return;
    const reason = this.reason().trim();
    if (o.status === 'in_progress' && !reason) {
      this.reasonError.set(this.d.reasonRequired);
      return;
    }
    this.busy.set(true);
    this.dialogError.set(null);
    this.actionError.set(null);
    try {
      const res = await this.api.post<{ project?: Project }>(`/projects/${p.id}/orders/remove`, { workOrderIds: [o.id], reason: reason || null });
      if (res?.project) this.project.set(res.project);
      else await this.load();
      this.refreshFigures();
      this.dirty.clear('prj-unlink');
      this.asking.set(null);
      this.toast.show(fmt(this.d.unlinkDone, { number: o.number, code: p.code }));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const fe = fieldErrors(x);
      if (fe['reason']) this.reasonError.set(fe['reason']);
      else if (this.asking()) this.dialogError.set(detailOf(x, this.d.unlinkFailed));
      else this.actionError.set(detailOf(x, this.d.unlinkFailed));
    } finally {
      this.busy.set(false);
    }
  }

  // ---------------------------------------------------------------- PJ3-PJ7 transitions

  async transition(to: 'active' | 'on_hold' | 'closed' | 'cancelled'): Promise<void> {
    const p = this.project();
    if (!p || this.busy()) return;
    const reason = this.reason().trim();
    if ((to === 'on_hold' || to === 'cancelled') && !reason) {
      this.reasonError.set(this.d.reasonRequired);
      return;
    }
    this.busy.set(true);
    this.dialogError.set(null);
    this.actionError.set(null);
    try {
      const res = await this.api.post<{ project?: Project } & Partial<Project>>(`/projects/${p.id}/transition`, { to, reason: reason || null, rowVersion: p.rowVersion });
      const next = res?.project ?? (res?.id ? (res as Project) : null);
      if (next) this.project.set(next);
      else await this.load();
      this.refreshFigures();
      const key = this.asking() ? `prj-${this.asking()!.kind}` : '';
      if (key) this.dirty.clear(key);
      this.asking.set(null);
      this.toast.show(to === 'closed' ? fmt(this.d.closeDone, { code: p.code }) : fmt(this.d.done, { code: p.code, state: stateWord(this.project()?.state ?? to) }));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const fe = fieldErrors(x);
      const msg = x.status === 412 ? prj.form.conflict : detailOf(x, this.d.transitionFailed);
      if (fe['reason']) this.reasonError.set(fe['reason']);
      else if (this.asking()) this.dialogError.set(msg);
      else this.actionError.set(msg);
    } finally {
      this.busy.set(false);
    }
  }

  // ---------------------------------------------------------------- formatting

  fmtText = (t: string, v: Record<string, string | number | null | undefined>) => fmt(t, v);
  money = (n: number) => usd(n);
  hoursText = (n: number) => fmt(this.d.hoursUnit, { n: num(n) });
  fmtPct = (n: number) => `${n}%`;
  when = (iso: string) => {
    const zone = this.session.me()?.organization.defaultTimeZone ?? 'UTC';
    const t = new Date(iso);
    return Number.isNaN(t.getTime()) ? iso : `${t.toLocaleString('en-US', { dateStyle: 'medium', timeStyle: 'short', timeZone: zone })} (${zone})`;
  };
  dates = (p: Project) => (p.plannedStart || p.plannedEnd ? `${p.plannedStart ?? this.c.dash} to ${p.plannedEnd ?? this.c.dash}` : this.c.dash);
  parentNumber = (o: ProjectMember) => (o.parentWorkOrderId ? (this.project()?.orders ?? []).find((x) => x.id === o.parentWorkOrderId)?.number ?? null : null);
}
