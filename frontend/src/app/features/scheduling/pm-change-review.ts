import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StatusBadge } from '../../shell/table/status-badge';
import { StateBanner } from '../../shell/ui';
import { whenIn } from '../records/common';
import { PM_CHANGE_REVIEW_FORM } from './form-keys';
import { PmProposalView, attributeName, attributeValue, problemErrors, refusalOf, stateText, stateTone } from './pm-models';
import { pm } from './strings';

/**
 * scr-pm-change-review (/scheduling/pm/changes and /scheduling/pm/changes/:id; PMS-13, Functional Spec PM 10). The queue lists the
 * proposals in two sections, Waiting (proposed) and Decided; each row links to the review. The review shows the proposal (PM, proposer
 * with the time in the organization zone, reason, status), "What would change" side by side (Attribute / Current / Proposed, one row per
 * changed attribute from the server's snapshots) and the decision form pm-change-review: "Approve change", "Reject change" (the
 * Decision note is required to reject) and, for the proposer, "Withdraw proposal". The proposer sees Approve and Reject disabled with
 * "You proposed this change" (the server's 403 pm_separation_of_duties is the backstop, its message shown). A decided proposal is read
 * only and shows the decision.
 */
@Component({
  selector: 'ww-pm-change-review',
  imports: [RouterLink, StatusBadge, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li><a routerLink="/scheduling/pm">{{ c.list }}</a></li>
      @if (id()) { <li><a routerLink="/scheduling/pm/changes">{{ s.queueTitle }}</a></li><li aria-current="page">{{ proposal()?.pmNumber ?? s.title }}</li> }
      @else { <li aria-current="page">{{ s.queueTitle }}</li> }</ol></nav>
    @if (error(); as e) {
      <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ id() ? s.title : s.queueTitle }}</h1></div></div>
      @if (e.kind === 'denied') {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ s.deniedTitle }}</h2><p>{{ s.deniedBody }}</p></div></div>
      } @else { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    } @else if (!id()) {
      <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.queueTitle }}</h1><p class="ww-sub">{{ s.queueIntro }}</p></div></div>
      @if (list(); as all) {
        <div class="ww-card"><h2>{{ s.waiting }}</h2>
          @if (waiting().length) {
            <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.waiting }}</caption>
              <thead><tr><th scope="col">{{ s.pm }}</th><th scope="col">{{ s.proposedBy }}</th><th scope="col">{{ proposedHead() }}</th><th scope="col">{{ s.reason }}</th>
                <th scope="col">{{ s.changed }}</th></tr></thead>
              <tbody>@for (p of waiting(); track p.id) {
                <tr><td><a class="ww-rec" [routerLink]="['/scheduling/pm/changes', p.id]">{{ linkText(p) }}</a> {{ p.pmName }}</td><td>{{ p.proposedByName ?? c.dash }}</td>
                  <td>{{ at(p.proposedAt) }}</td><td>{{ p.reason }}</td><td>{{ changedText(p) }}</td></tr>
              }</tbody></table></div>
          } @else { <p class="ww-muted">{{ s.noWaiting }}</p> }
        </div>
        <div class="ww-card"><h2>{{ s.decided }}</h2>
          @if (decided().length) {
            <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.decided }}</caption>
              <thead><tr><th scope="col">{{ s.pm }}</th><th scope="col">{{ s.proposedBy }}</th><th scope="col">{{ s.state }}</th><th scope="col">{{ s.reason }}</th></tr></thead>
              <tbody>@for (p of decided(); track p.id) {
                <tr><td><a class="ww-rec" [routerLink]="['/scheduling/pm/changes', p.id]">{{ linkText(p) }}</a> {{ p.pmName }}</td><td>{{ p.proposedByName ?? c.dash }}</td>
                  <td><ww-status-badge [label]="stateText(p.state)" [tone]="tone(p.state)" /></td><td>{{ p.reason }}</td></tr>
              }</tbody></table></div>
          } @else { <p class="ww-muted">{{ s.noDecided }}</p> }
        </div>
        <span class="ww-sr" role="status">{{ all.length }}</span>
      } @else { <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ s.loading }}</div></div> }
    } @else if (proposal(); as p) {
      <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }} {{ p.pmNumber }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
      @if (failure(); as f) {
        <div class="ww-banner ww-banner--error" role="alert" id="cr-fail" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ s.failed }}</h2><p>{{ f }}</p></div></div>
      }
      @if (p.state !== 'proposed') {
        <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9650;</span>
          <div><h2>{{ decidedTitle(p) }}</h2>@if (p.decidedAt) { <p>{{ decidedBody(p) }}</p> }@if (p.decisionReason) { <p>{{ noteText(p.decisionReason) }}</p> }</div></div>
      }
      <div class="ww-card"><dl class="ww-kv">
        <dt>{{ s.proposal }}</dt><dd><a class="ww-rec" [routerLink]="['/scheduling/pm', p.pmScheduleId]">{{ p.pmNumber }}</a> {{ p.pmName }}</dd>
        <dt>{{ s.proposedBy }}</dt><dd>{{ p.proposedByName ?? c.dash }}, {{ at(p.proposedAt) }}</dd>
        <dt>{{ s.reason }}</dt><dd>{{ p.reason }}</dd>
        <dt>{{ s.state }}</dt><dd><ww-status-badge [label]="stateText(p.state)" [tone]="tone(p.state)" /></dd>
      </dl></div>
      <div class="ww-card"><h2>{{ s.whatChanges }}</h2>
        @if (rows().length) {
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
            <thead><tr><th scope="col">{{ s.attribute }}</th><th scope="col">{{ currentHead(p) }}</th><th scope="col">{{ s.proposedCol }}</th></tr></thead>
            <tbody>@for (r of rows(); track r.attr) { <tr><td>{{ r.name }}</td><td>{{ r.current }}</td><td><b>{{ r.proposed }}</b></td></tr> }</tbody></table>
            <div class="ww-listfoot"><span>{{ changedCount(rows().length) }}</span>@if (p.affectedOpenOrders) { <span>{{ affectedText(p.affectedOpenOrders) }}</span> }</div></div>
        } @else { <p class="ww-muted">{{ s.noChange }}</p> }
        <p class="ww-hint">{{ s.applyNote }}</p>
      </div>
      @if (p.state === 'proposed') {
        <form class="ww-form" [attr.data-ww-form]="formKey" [attr.aria-label]="s.formLabel" (submit)="$event.preventDefault(); decide(true)" novalidate>
          <div class="ww-field" [class.is-invalid]="noteError()"><label for="cr-reason">{{ s.note }} <span class="ww-req">{{ c.req }}</span></label>
            <textarea class="ww-textarea" id="cr-reason" rows="3" maxlength="500" [value]="note()" (input)="note.set($any($event.target).value)"
              [attr.aria-invalid]="noteError() ? 'true' : null" aria-describedby="cr-reason-h cr-reason-e"></textarea>
            <span class="ww-hint" id="cr-reason-h">{{ s.noteHint }}</span>
            @if (noteError(); as ne) { <span class="ww-error" id="cr-reason-e">{{ ne }}</span> }</div>
          @if (busy()) { <div role="status" class="ww-loading">{{ c.saving }}</div> }
          <div class="ww-formfoot">
            <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy() || !!decideWhy()" [attr.aria-describedby]="decideWhy() ? 'cr-why' : null">{{ s.approve }}</button>
            <button class="ww-btn ww-btn--danger" type="button" [disabled]="busy() || !!decideWhy()" [attr.aria-describedby]="decideWhy() ? 'cr-why' : null"
              (click)="decide(false)">{{ s.reject }}</button>
            @if (isMine()) { <button class="ww-btn" type="button" [disabled]="busy()" (click)="withdraw()">{{ s.withdraw }}</button> }
            <a class="ww-btn" [routerLink]="['/scheduling/pm', p.pmScheduleId]" (click)="clearKey()">{{ c.back }}</a>
            @if (decideWhy(); as why) { <span class="ww-btn-why" id="cr-why">{{ why }}</span> }
          </div>
        </form>
      }
    } @else {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ s.loading }}</div></div>
    }
  `,
})
export class PmChangeReview implements OnInit {
  readonly s = pm.review;
  readonly c = pm.common;
  readonly formKey = PM_CHANGE_REVIEW_FORM;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  private readonly title = inject(Title);

  readonly id = signal<string | null>(null);
  readonly list = signal<PmProposalView[] | null>(null);
  readonly proposal = signal<PmProposalView | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  readonly note = signal('');
  readonly noteError = signal<string | null>(null);

  readonly waiting = computed(() => (this.list() ?? []).filter((p) => p.state === 'proposed'));
  readonly decided = computed(() => (this.list() ?? []).filter((p) => p.state !== 'proposed'));
  readonly isMine = computed(() => !!this.proposal() && this.proposal()!.proposedBy === this.session.me()?.user.id);
  /** Why the caller cannot decide (the proposer, or no scheduling.approve); the server's refusal stays the backstop. */
  readonly decideWhy = computed(() => (this.isMine() ? this.s.ownWhy : !this.session.can('scheduling.approve') ? this.s.approveWhy : ''));
  readonly rows = computed(() => {
    const p = this.proposal();
    if (!p) return [];
    // hardMaxValue and hardMaxUnit read as one "Hard maximum" row (likewise the earliest allowed pair)
    const seen = new Set<string>();
    return p.changedAttributes.flatMap((attr) => {
      const name = attributeName(attr);
      if (seen.has(name)) return [];
      seen.add(name);
      return [{ attr, name, current: attributeValue(attr, p.current?.input), proposed: attributeValue(attr, p.proposed?.input) }];
    });
  });
  private readonly zone = () => this.session.me()?.organization.defaultTimeZone ?? 'UTC';
  stateText = stateText;
  tone = stateTone;
  /** An instant in the organization zone, with the zone named. */
  at = (iso: string) => `${whenIn(iso, this.zone())} (${this.zone()})`;
  proposedHead = () => `${this.s.proposedAt} (${this.zone()})`;
  linkText = (p: PmProposalView) => fmt(this.s.reviewLink, { number: p.pmNumber });
  changedText = (p: PmProposalView) => (p.changedAttributes.length ? [...new Set(p.changedAttributes.map(attributeName))].join(', ') : this.c.dash);
  currentHead = (p: PmProposalView) => fmt(this.s.current, { version: p.current?.version ?? p.baseVersion });
  changedCount = (n: number) => (n === 1 ? this.s.changedOne : fmt(this.s.changedCount, { count: n }));
  affectedText = (n: number) => fmt(this.s.affected, { count: n });
  decidedTitle = (p: PmProposalView) => fmt(this.s.decidedTitle, { state: stateText(p.state).toLowerCase() });
  decidedBody = (p: PmProposalView) => fmt(this.s.decidedBody, { state: stateText(p.state), name: p.decidedByName ?? this.c.dash, at: this.at(p.decidedAt ?? '') });
  noteText = (note: string) => fmt(this.s.decidedNote, { note });

  ngOnInit(): void {
    this.id.set(this.route.snapshot.paramMap.get('id'));
    this.title.setTitle(this.id() ? this.s.pageTitle : this.s.queuePageTitle);
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      const id = this.id();
      if (id) this.proposal.set(await this.api.get<PmProposalView>(`/scheduling/pm/proposals/${id}`));
      else this.list.set((await this.api.get<{ items: PmProposalView[] }>('/scheduling/pm/proposals')).items ?? []);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.error.set(x);
    }
  }

  async decide(approve: boolean): Promise<void> {
    const p = this.proposal();
    if (!p || this.busy() || this.decideWhy()) return;
    const reason = this.note().trim();
    if (!approve && !reason) {
      this.noteError.set(this.s.noteRequired);
      setTimeout(() => document.getElementById('cr-reason')?.focus());
      return;
    }
    this.noteError.set(null);
    await this.run(() => this.api.post<PmProposalView>(`/scheduling/pm/proposals/${p.id}/decide`, { approve, reason: reason || null }),
      fmt(approve ? this.s.approved : this.s.rejected, { number: p.pmNumber }));
  }

  async withdraw(): Promise<void> {
    const p = this.proposal();
    if (!p || this.busy()) return;
    await this.run(() => this.api.post<PmProposalView>(`/scheduling/pm/proposals/${p.id}/withdraw`, {}), fmt(this.s.withdrawn, { number: p.pmNumber }));
  }

  private async run(call: () => Promise<PmProposalView>, message: string): Promise<void> {
    this.busy.set(true);
    this.failure.set(null);
    try {
      const res = await call();
      this.proposal.set(res);
      this.clearKey();
      this.toast.show(message);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const fe = problemErrors(x);
      if (fe['reason']) {
        this.noteError.set(fe['reason']);
        return;
      }
      this.failure.set(refusalOf(x).detail || x.message);
      setTimeout(() => document.getElementById('cr-fail')?.focus());
    } finally {
      this.busy.set(false);
    }
  }

  clearKey(): void {
    this.dirty.clear(PM_CHANGE_REVIEW_FORM);
  }
}
