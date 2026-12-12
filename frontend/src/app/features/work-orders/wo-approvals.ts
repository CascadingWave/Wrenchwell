import { ChangeDetectionStrategy, ChangeDetectorRef, Component, OnInit, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { wo } from '../../core/strings/work-orders';
import { wo3 } from '../../core/strings/work-orders-r3b';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { StatusBadge } from '../../shell/table/status-badge';
import { WoDialog } from './dialog';
import { WOM_APPROVAL_DECISION_FORM } from './form-keys';
import { LookupValue, OTHER_REASON_CODE, REASON_TEXT_MAX, WorkOrderLookups, WorkOrderView, orNull, problemCode, problemDetail } from './models';
import { ApprovalQueueItem, ApprovalTab, approvalOrderId, itemsOf, money, requesterName, rowEstimate, waitingText, whyText } from './models-r3b';

type Decision = 'approve' | 'decline';

/**
 * scr-wom-approval (/work-orders/approvals; WOM-34; contract F49, F51): the Pending and Lapsed lists (GET
 * /work-orders/approvals?tab=), one row per order with its number, title, requester, why approval is needed (the server's
 * snapshot), the estimate in USD and how long it has waited. Decide opens a dialog (form wom-approval-decision): Approve,
 * or Decline with a reason from the decline list ("Give a reason to decline" otherwise). The approver's own order cannot
 * be decided here (the server refuses with approve_own_order; the row says why). Cancel and Esc clear the form's key.
 * Readable with work_orders.view; deciding needs work_orders.approve (or a delegation the server counts).
 */
@Component({
  selector: 'ww-wo-approvals',
  imports: [RouterLink, StateBanner, StatusBadge, WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'ww-wo' },
  styles: [`
    :host{display:block;min-width:0}
    .ww-ap-tabs{display:flex;flex-wrap:wrap;border-bottom:1px solid var(--ww-border);margin:var(--ww-s4) 0}
    .ww-ap-tabs button{all:unset;box-sizing:border-box;display:inline-flex;align-items:center;min-height:44px;padding:0 var(--ww-s4);color:var(--ww-ink);cursor:pointer;border-bottom:3px solid transparent}
    .ww-ap-tabs button[aria-selected="true"]{color:var(--ww-brand-dark);font-weight:600;border-bottom-color:var(--ww-brand-dark)}
    .ww-ap-tabs button:focus-visible{outline:2px solid var(--ww-focus);outline-offset:-2px}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/work-orders">{{ listTitle }}</a></li><li aria-current="page">{{ s.crumb }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    @if (!canApprove) {
      <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span>
        <div><h2>{{ s.deniedTitle }}</h2><p>{{ s.deniedBody }}</p></div></div>
    } @else {
    <div class="ww-ap-tabs" role="tablist" [attr.aria-label]="s.tabs">
      <button type="button" role="tab" id="ap-tab-pending" aria-controls="ap-panel" [attr.aria-selected]="tab() === 'pending'" [attr.tabindex]="tab() === 'pending' ? 0 : -1"
        (click)="open('pending')" (keydown)="tabKey($event)">{{ s.tabPending }}</button>
      <button type="button" role="tab" id="ap-tab-lapsed" aria-controls="ap-panel" [attr.aria-selected]="tab() === 'lapsed'" [attr.tabindex]="tab() === 'lapsed' ? 0 : -1"
        (click)="open('lapsed')" (keydown)="tabKey($event)">{{ s.tabLapsed }}</button>
    </div>
    <div id="ap-panel" role="tabpanel" [attr.aria-labelledby]="'ap-tab-' + tab()">
      @if (loadError(); as e) {
        <ww-state [error]="e" [what]="s.what" (retry)="load()" />
      } @else if (rows(); as list) {
        @if (list.length) {
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
            <caption class="ww-sr">{{ tab() === 'pending' ? s.caption : s.captionLapsed }}</caption>
            <thead><tr><th scope="col">{{ s.number }}</th><th scope="col">{{ s.titleCol }}</th><th scope="col">{{ s.requestedBy }}</th><th scope="col">{{ s.why }}</th>
              <th scope="col" class="ww-r">{{ s.estimate }}</th><th scope="col">{{ s.waiting }}</th><th scope="col"><span class="ww-sr">{{ s.actions }}</span></th></tr></thead>
            <tbody>@for (r of list; track orderId(r)) {
              <tr><td><a class="ww-rec" [routerLink]="['/work-orders', orderId(r)]">{{ r.number }}</a></td>
                <td>{{ r.title }} @if (r.safetyFlag) { <ww-status-badge [label]="s.safety" tone="warning" /> }</td>
                <td>{{ requester(r) }}</td><td>{{ why(r) }}</td><td class="ww-r">{{ estimate(r) }}</td><td>{{ waiting(r) }}</td>
                <td>@if (own(r)) { <span class="ww-hint">{{ s.own }}</span> }
                  @else if (canApprove) { <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="decideName(r)" [disabled]="busy()" (click)="decide(r)">{{ s.decide }}</button> }</td></tr>
            }</tbody>
          </table><div class="ww-listfoot"><span>{{ countText() }}</span></div></div>
        } @else {
          <div class="ww-empty"><h2>{{ tab() === 'pending' ? s.empty : s.emptyLapsed }}</h2><p>{{ tab() === 'pending' ? s.emptyBody : s.emptyLapsedBody }}</p></div>
        }
      } @else {
        <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ s.loading }}</div></div>
      }
    </div>
    }

    @if (current(); as r) {
      <ww-wo-dialog [heading]="dialogTitle(r)" [intro]="dialogIntro(r)" (dismissed)="close()">
        <form class="ww-form" [attr.data-ww-form]="formKey" [attr.aria-label]="s.formLabel" (submit)="$event.preventDefault(); confirm(r)" novalidate>
          <fieldset class="ww-field"><legend>{{ s.decision }} <span class="ww-req">{{ c.req }}</span></legend>
            <div class="ww-radio"><input type="radio" id="ad-approve" name="ad" value="approve" [checked]="decision() === 'approve'" (change)="choose('approve')" /><label for="ad-approve">{{ s.approve }}</label></div>
            <div class="ww-radio"><input type="radio" id="ad-decline" name="ad" value="decline" [checked]="decision() === 'decline'" (change)="choose('decline')" /><label for="ad-decline">{{ s.decline }}</label></div>
          </fieldset>
          @if (decision() === 'decline') {
            <div class="ww-field" [class.is-invalid]="errors()['reason']"><label for="ad-r">{{ s.reason }} <span class="ww-req">{{ c.req }}</span></label>
              <select class="ww-select" id="ad-r" name="ad-r" (change)="reasonId.set($any($event.target).value)" [attr.aria-invalid]="!!errors()['reason']" aria-describedby="ad-r-e">
                <option value="" [selected]="!reasonId()">{{ s.chooseReason }}</option>
                @for (x of reasons(); track x.valueId) { <option [value]="x.valueId" [selected]="x.valueId === reasonId()">{{ x.label }}</option> }
              </select>
              @if (errors()['reason']) { <span class="ww-error" id="ad-r-e">{{ errors()['reason'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="errors()['text']"><label for="ad-t">{{ s.reasonText }} <span class="ww-req">{{ otherChosen() ? c.req : c.opt }}</span></label>
              <textarea class="ww-textarea" id="ad-t" name="ad-t" rows="3" [attr.maxlength]="textMax" [value]="reasonText()" (input)="reasonText.set($any($event.target).value)"
                [attr.aria-invalid]="!!errors()['text']" aria-describedby="ad-t-h ad-t-e"></textarea>
              <span class="ww-hint" id="ad-t-h">{{ s.reasonTextHint }}</span>
              @if (errors()['text']) { <span class="ww-error" id="ad-t-e">{{ errors()['text'] }}</span> }</div>
          }
          @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ f }}</p></div></div> }
          <div class="ww-dialog-actions">
            <button type="button" class="ww-btn" (click)="close()">{{ c.cancel }}</button>
            <button type="submit" class="ww-btn" [class.ww-btn--primary]="decision() === 'approve'" [class.ww-btn--danger]="decision() === 'decline'" [disabled]="busy()">{{ decision() === 'approve' ? s.approve : s.decline }}</button>
          </div>
        </form>
      </ww-wo-dialog>
    }
  `,
})
export class WorkOrderApprovalsPage implements OnInit {
  readonly s = wo3.approvals;
  readonly c = wo.common;
  readonly listTitle = wo.list.title;
  readonly formKey = WOM_APPROVAL_DECISION_FORM;
  readonly textMax = REASON_TEXT_MAX;
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  private readonly cdr = inject(ChangeDetectorRef);
  readonly canApprove = this.session.can('work_orders.approve');

  readonly tab = signal<ApprovalTab>('pending');
  readonly rows = signal<ApprovalQueueItem[] | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly busy = signal(false);
  readonly current = signal<ApprovalQueueItem | null>(null);
  readonly decision = signal<Decision>('approve');
  readonly reasons = signal<LookupValue[]>([]);
  readonly reasonId = signal('');
  readonly reasonText = signal('');
  readonly errors = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  private seq = 0;

  readonly otherChosen = computed(() => this.reasons().find((r) => r.valueId === this.reasonId())?.code === OTHER_REASON_CODE);
  readonly countText = computed(() => {
    const n = this.rows()?.length ?? 0;
    return n === 1 ? this.s.countOne : fmt(this.s.count, { count: n });
  });

  orderId = approvalOrderId;
  requester = requesterName;
  why = whyText;
  estimate = (r: ApprovalQueueItem) => money(rowEstimate(r));
  waiting = (r: ApprovalQueueItem) => waitingText(r.requestedAt);
  decideName = (r: ApprovalQueueItem) => fmt(this.s.decideName, { number: r.number });
  dialogTitle = (r: ApprovalQueueItem) => fmt(this.s.dialog, { number: r.number });
  dialogIntro = (r: ApprovalQueueItem) =>
    rowEstimate(r) === null ? fmt(this.s.dialogIntroNoCost, { title: r.title }) : fmt(this.s.dialogIntro, { title: r.title, estimate: money(rowEstimate(r)) });

  /** The approver's own order (spec 6.3 separation): the server's flag, else the requester id against the signed-in user. */
  own(r: ApprovalQueueItem): boolean {
    if (r.ownOrder !== undefined && r.ownOrder !== null) return r.ownOrder;
    const me = this.session.me()?.user.id;
    const by = r.requestedByUserId ?? r.createdByUserId ?? null;
    return !!me && !!by && by === me;
  }

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    const n = ++this.seq;
    this.loadError.set(null);
    this.rows.set(null);
    if (!this.canApprove) {
      this.rows.set([]);
      return;
    }
    try {
      // Pending holds every round still waiting (first, re-approval, after the fact); Lapsed the overdue after-the-fact ones
      const tabs = this.tab() === 'pending' ? ['pending', 'reapproval', 'after_fact'] : ['lapsed'];
      const pages = await Promise.all(tabs.map((tab) => this.api.get<unknown>('/work-orders/approvals', { tab })));
      if (n === this.seq) this.rows.set(pages.flatMap((p) => itemsOf<ApprovalQueueItem>(p)));
    } catch (x) {
      if (n === this.seq) this.loadError.set(x as ApiError);
    }
  }

  open(t: ApprovalTab): void {
    if (this.tab() === t) return;
    this.tab.set(t);
    void this.load();
  }

  tabKey(e: KeyboardEvent): void {
    if (!['ArrowRight', 'ArrowLeft', 'Home', 'End'].includes(e.key)) return;
    e.preventDefault();
    const target: ApprovalTab = e.key === 'Home' ? 'pending' : e.key === 'End' ? 'lapsed' : this.tab() === 'pending' ? 'lapsed' : 'pending';
    this.open(target);
    setTimeout(() => document.getElementById(`ap-tab-${target}`)?.focus());
  }

  decide(r: ApprovalQueueItem): void {
    this.decision.set('approve');
    this.reasonId.set('');
    this.reasonText.set('');
    this.errors.set({});
    this.failure.set(null);
    this.current.set(r);
    // drawn in this same turn, so the dialog is on screen as soon as the click returns
    this.cdr.detectChanges();
  }

  choose(d: Decision): void {
    this.decision.set(d);
    this.errors.set({});
    this.failure.set(null);
    if (d === 'decline' && !this.reasons().length) void this.loadReasons();
  }

  private async loadReasons(): Promise<void> {
    try {
      this.reasons.set((await this.api.get<WorkOrderLookups>('/work-orders/lookups')).declineReasons ?? []);
    } catch {
      this.reasons.set([]);
    }
  }

  close(): void {
    this.dirty.clear(this.formKey);
    this.current.set(null);
    this.errors.set({});
    this.failure.set(null);
  }

  async confirm(r: ApprovalQueueItem): Promise<void> {
    if (this.busy()) return;
    const decline = this.decision() === 'decline';
    if (decline) {
      const e: Record<string, string> = {};
      const text = this.reasonText().trim();
      if (!this.reasonId()) e['reason'] = this.s.giveReason;
      else if (this.otherChosen() && !text) e['text'] = this.s.otherRequired;
      if (text.length > REASON_TEXT_MAX) e['text'] = fmt(this.c.tooLong, { max: REASON_TEXT_MAX });
      this.errors.set(e);
      if (Object.keys(e).length) {
        setTimeout(() => document.getElementById(e['reason'] ? 'ad-r' : 'ad-t')?.focus());
        return;
      }
    }
    this.busy.set(true);
    this.failure.set(null);
    const id = approvalOrderId(r);
    try {
      // the row version is read fresh so a decision never rides on a stale list
      const v = await this.api.get<WorkOrderView>(`/work-orders/${id}`);
      if (decline) {
        await this.api.post(`/work-orders/${id}/approval/decline`, { reasonId: this.reasonId(), reasonText: orNull(this.reasonText()), rowVersion: v.rowVersion });
      } else {
        await this.api.post(`/work-orders/${id}/approval/approve`, { rowVersion: v.rowVersion });
      }
      this.close();
      this.toast.show(fmt(decline ? this.s.declined : this.s.approved, { number: r.number }));
      this.rows.update((list) => (list ?? []).filter((x) => approvalOrderId(x) !== id));
      setTimeout(() => document.getElementById('page-h')?.focus());
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const f = x.status === 422 ? x.fieldErrors() : {};
      if (f['reasonId'] || f['reasonText']) {
        this.errors.set({ ...(f['reasonId'] ? { reason: f['reasonId'] } : {}), ...(f['reasonText'] ? { text: f['reasonText'] } : {}) });
      } else if (problemCode(x) === 'reason_required') {
        this.errors.set({ reason: problemDetail(x) || this.s.giveReason });
      } else {
        // approve_own_order, a decided round, a conflict: the server's sentence
        this.failure.set(problemDetail(x) || this.s.notSaved);
      }
    } finally {
      this.busy.set(false);
    }
  }
}
