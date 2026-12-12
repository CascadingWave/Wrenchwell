import { ChangeDetectionStrategy, ChangeDetectorRef, Component, OnInit, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { MatDialog } from '@angular/material/dialog';
import { firstValueFrom } from 'rxjs';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { wo } from '../../core/strings/work-orders';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { ConfirmData, ConfirmDialog, StateBanner } from '../../shell/ui';
import { StatusBadge } from '../../shell/table/status-badge';
import { ListFoot } from '../../shell/table/list-foot';
import { MainAction } from '../../shell/table/main-action';
import { CreateAttempt } from './client-id';
import { WoDialog } from './dialog';
import { WOM_REASON_FORM, WOM_STATUS_FORM } from './form-keys';
import { w6 } from '../../core/strings/work-orders-r6a';
import { WoFailureCodes } from './wo-failure-codes';
import { ReasonKind, STATUS_CODES, WorkOrderReasonView, WorkOrderStatusView, problemCode, problemDetail, problemField, statusText } from './models';

type Tab = ReasonKind | 'statuses' | 'failures';
const TABS: Tab[] = ['hold', 'cancel', 'decline', 'statuses', 'failures'];

/**
 * scr-wom-status-reasons (/admin/work-order-reasons; WOM-04, WOM-05): tabs Hold, Cancel and Decline reasons and Statuses.
 * Reasons: add (form wom-reason) and retire (confirmed; retired values stay on history; the system reason "other" cannot be
 * retired and the server's sentence is shown). Statuses: hide or show and relabel (form wom-status); hiding a status an
 * enabled feature needs is refused by the server with the reason, shown as an alert. Changes need work_orders.administer.
 * R6a WOM-20 (F97): the Failure lists tab (list, add, retire; no delete) is its own component.
 */
@Component({
  selector: 'ww-wo-reasons',
  imports: [RouterLink, StateBanner, StatusBadge, ListFoot, MainAction, WoDialog, WoFailureCodes],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'ww-wo' },
  styles: [`
    .ww-wo-tabs{display:flex;flex-wrap:wrap;border-bottom:1px solid var(--ww-border);margin-bottom:var(--ww-s4)}
    .ww-wo-tabs button{all:unset;box-sizing:border-box;display:inline-flex;align-items:center;min-height:44px;padding:0 var(--ww-s4);color:var(--ww-ink);cursor:pointer;border-bottom:3px solid transparent}
    .ww-wo-tabs button[aria-selected="true"]{color:var(--ww-brand-dark);font-weight:600;border-bottom-color:var(--ww-brand-dark)}
    .ww-wo-tabs button:focus-visible{outline:2px solid var(--ww-focus);outline-offset:-2px}
    .ww-wo-rowacts{display:flex;flex-wrap:wrap;gap:var(--ww-s2)}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/work-orders">{{ wo.list.title }}</a></li><li aria-current="page">{{ s.crumb }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      @if (tab() !== 'failures') { <ww-main-action [label]="s.add" [disabledReason]="canAdmin ? '' : c.readOnlyWhy" (act)="openAdd()" /> }
    </div>
    <ww-state [error]="actionError()" [what]="s.what" (retry)="reload()" />
    @if (blocked(); as b) {
      <div class="ww-banner ww-banner--error" role="alert" id="blocked-h" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
        <div><h2>{{ b.title }}</h2><p>{{ b.body }}</p></div></div>
    }
    <div class="ww-wo-tabs" role="tablist" [attr.aria-label]="s.tabs">
      @for (t of tabs; track t) {
        <button type="button" role="tab" [id]="'tab-' + t" aria-controls="panel" [attr.aria-selected]="tab() === t" [attr.tabindex]="tab() === t ? 0 : -1"
          (click)="choose(t)" (keydown)="tabKey($event)">{{ tabLabel(t) }}</button>
      }
    </div>
    <div id="panel" role="tabpanel" [attr.aria-labelledby]="'tab-' + tab()">
      @if (tab() === 'failures') {
        <ww-wo-failure-codes />
      } @else if (loadError(); as e) {
        <ww-state [error]="e" [what]="s.what" (retry)="reload()" />
      } @else if (tab() === 'statuses') {
        @if (statuses(); as list) {
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.statusesCaption }}</caption>
            <thead><tr><th scope="col">{{ s.statusLabel }}</th><th scope="col">{{ s.code }}</th><th scope="col">{{ s.statusCol }}</th><th scope="col">{{ s.actions }}</th></tr></thead>
            <tbody>@for (st of list; track st.status) {
              <tr><td>{{ st.label }}</td><td><code>{{ st.status }}</code></td>
                <td><ww-status-badge [label]="st.hidden ? s.hidden : s.visible" [tone]="st.hidden ? 'neutral' : 'success'" />
                  @if (st.neededBy) { <span class="ww-hint">{{ needed(st) }}</span> }</td>
                <td>@if (canAdmin) {
                  <div class="ww-wo-rowacts">
                    <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="toggleName(st)" [disabled]="busy()"
                      (click)="toggleHidden(st)">{{ st.hidden ? s.show : s.hide }}</button>
                    <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="renameName(st)" (click)="openRelabel(st)">{{ s.rename }}</button>
                  </div>
                }</td></tr>
            }</tbody></table></div>
          <ww-list-foot [shown]="list.length" [total]="list.length" [noun]="s.statusesCaption.toLowerCase()" [showZone]="false" />
        } @else {
          <div class="ww-loading" role="status">{{ s.loading }}</div>
        }
      } @else {
        @if (reasons(); as list) {
          @if (!list.length) {
            <div class="ww-empty"><h2>{{ s.empty }}</h2><p>{{ s.emptyBody }}</p></div>
          } @else {
            <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ tabLabel(tab()) }}</caption>
              <thead><tr><th scope="col">{{ s.reason }}</th><th scope="col">{{ s.statusCol }}</th><th scope="col">{{ s.actions }}</th></tr></thead>
              <tbody>@for (r of list; track r.valueId) {
                <tr><td>{{ r.label }}@if (r.systemDefined) { <span class="ww-hint"> ({{ s.system }})</span> }</td>
                  <td><ww-status-badge [label]="r.active ? c.active : c.retired" [tone]="r.active ? 'success' : 'neutral'" /></td>
                  <td>@if (canAdmin && r.active) {
                    <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="retireName(r)" [disabled]="busy()" (click)="retire(r)">{{ s.retire }}</button>
                  }</td></tr>
              }</tbody></table></div>
            <ww-list-foot [shown]="list.length" [total]="list.length" [noun]="s.noun" [showZone]="false" />
            <p class="ww-hint">{{ s.retiredNote }}</p>
          }
        } @else {
          <div class="ww-loading" role="status">{{ s.loading }}</div>
        }
      }
    </div>

    @if (adding()) {
      <ww-wo-dialog [heading]="addTitle()" (dismissed)="closeAdd()">
        <form class="ww-form" [attr.data-ww-form]="reasonKey" [attr.aria-label]="s.formLabel" (submit)="$event.preventDefault(); saveReason()" novalidate>
          <div class="ww-field" [class.is-invalid]="errors()['label']"><label for="rs-n">{{ s.label }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="rs-n" name="rs-n" type="text" maxlength="200" [value]="label()" (input)="label.set($any($event.target).value); attempt.reset()"
              [attr.aria-invalid]="!!errors()['label']" aria-describedby="rs-n-e" />
            @if (errors()['label']) { <span class="ww-error" id="rs-n-e">{{ errors()['label'] }}</span> }</div>
          @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ f }}</p></div></div> }
          <div class="ww-dialog-actions">
            <button type="button" class="ww-btn" (click)="closeAdd()">{{ c.cancel }}</button>
            <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.add }}</button>
          </div>
        </form>
      </ww-wo-dialog>
    }
    @if (relabelling(); as st) {
      <ww-wo-dialog [heading]="relabelTitle(st)" (dismissed)="closeRelabel()">
        <form class="ww-form" [attr.data-ww-form]="statusKey" (submit)="$event.preventDefault(); saveRelabel(st)" novalidate>
          <div class="ww-field" [class.is-invalid]="errors()['label']"><label for="st-l">{{ s.relabelLabel }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="st-l" name="st-l" type="text" maxlength="60" [value]="label()" (input)="label.set($any($event.target).value)"
              [attr.aria-invalid]="!!errors()['label']" aria-describedby="st-l-h st-l-e" />
            <span class="ww-hint" id="st-l-h">{{ relabelHint(st) }}</span>
            @if (errors()['label']) { <span class="ww-error" id="st-l-e">{{ errors()['label'] }}</span> }</div>
          @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ f }}</p></div></div> }
          <div class="ww-dialog-actions">
            <button type="button" class="ww-btn" (click)="closeRelabel()">{{ c.cancel }}</button>
            <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ c.save }}</button>
          </div>
        </form>
      </ww-wo-dialog>
    }
  `,
})
export class WorkOrderReasonsPage implements OnInit {
  readonly wo = wo;
  readonly s = wo.reasons;
  readonly c = wo.common;
  readonly tabs = TABS;
  readonly reasonKey = WOM_REASON_FORM;
  readonly statusKey = WOM_STATUS_FORM;
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  private readonly dialog = inject(MatDialog);
  private readonly cdr = inject(ChangeDetectorRef);
  readonly canAdmin = this.session.can('work_orders.administer');
  readonly attempt = new CreateAttempt();

  readonly tab = signal<Tab>('hold');
  readonly reasons = signal<WorkOrderReasonView[] | null>(null);
  readonly statuses = signal<WorkOrderStatusView[] | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  readonly blocked = signal<{ title: string; body: string } | null>(null);
  readonly busy = signal(false);
  readonly adding = signal(false);
  readonly relabelling = signal<WorkOrderStatusView | null>(null);
  readonly label = signal('');
  readonly errors = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  /** The list a new reason goes to: the open reason tab (Hold when the Statuses tab is open). */
  readonly addKind = computed<ReasonKind>(() => (this.tab() === 'statuses' || this.tab() === 'failures' ? 'hold' : (this.tab() as ReasonKind)));

  tabLabel = (t: Tab) => ({ hold: this.s.tabHold, cancel: this.s.tabCancel, decline: this.s.tabDecline, statuses: this.s.tabStatuses, failures: w6.failures.tab })[t];
  needed = (st: WorkOrderStatusView) => fmt(this.s.neededBy, { reason: st.neededBy ?? '' });
  toggleName = (st: WorkOrderStatusView) => fmt(st.hidden ? this.s.showNamed : this.s.hideNamed, { name: st.label });
  renameName = (st: WorkOrderStatusView) => fmt(this.s.renameNamed, { name: st.label });
  retireName = (r: WorkOrderReasonView) => fmt(this.s.retireNamed, { name: r.label });
  relabelTitle = (st: WorkOrderStatusView) => fmt(this.s.relabelTitle, { name: st.label });
  relabelHint = (st: WorkOrderStatusView) => fmt(this.s.relabelHint, { code: st.status });
  addTitle = () => fmt(this.s.addTitle, { list: { hold: 'hold', cancel: 'cancel', decline: 'decline' }[this.addKind()] });

  ngOnInit(): void {
    void this.reload();
  }

  choose(t: Tab): void {
    if (t === this.tab()) return;
    this.tab.set(t);
    this.blocked.set(null);
    void this.reload();
  }

  /** Arrow keys move between the tabs (tabs pattern). */
  tabKey(e: KeyboardEvent): void {
    const i = TABS.indexOf(this.tab());
    let next = i;
    if (e.key === 'ArrowRight') next = (i + 1) % TABS.length;
    else if (e.key === 'ArrowLeft') next = (i + TABS.length - 1) % TABS.length;
    else if (e.key === 'Home') next = 0;
    else if (e.key === 'End') next = TABS.length - 1;
    else return;
    e.preventDefault();
    this.choose(TABS[next]);
    setTimeout(() => document.getElementById(`tab-${TABS[next]}`)?.focus());
  }

  async reload(): Promise<void> {
    this.loadError.set(null);
    this.actionError.set(null);
    const t = this.tab();
    if (t === 'failures') return;
    try {
      if (t === 'statuses') {
        const list = await this.api.get<WorkOrderStatusView[]>('/work-orders/settings/statuses');
        const order = new Map<string, number>(STATUS_CODES.map((c, i) => [c, i]));
        this.statuses.set([...list].sort((a, b) => (order.get(a.status) ?? 99) - (order.get(b.status) ?? 99)).map((x) => ({ ...x, label: statusText(x.status, x.label) })));
      } else {
        this.reasons.set(null);
        const list = await this.api.get<WorkOrderReasonView[]>('/work-orders/settings/reasons', { kind: t });
        if (this.tab() === t) this.reasons.set(list);
      }
    } catch (x) {
      this.loadError.set(x as ApiError);
    }
  }

  // ---------------------------------------------------------------------------------------------- reasons

  openAdd(): void {
    this.label.set('');
    this.errors.set({});
    this.failure.set(null);
    this.attempt.reset();
    this.adding.set(true);
    this.cdr.detectChanges();
  }

  closeAdd(): void {
    this.dirty.clear(this.reasonKey);
    this.adding.set(false);
  }

  async saveReason(): Promise<void> {
    if (this.busy()) return;
    const label = this.label().trim();
    if (!label) {
      this.errors.set({ label: this.s.labelRequired });
      return;
    }
    if (label.length > 200) {
      this.errors.set({ label: fmt(this.c.tooLong, { max: 200 }) });
      return;
    }
    this.errors.set({});
    this.busy.set(true);
    this.failure.set(null);
    const kind = this.addKind();
    try {
      const r = await this.api.post<WorkOrderReasonView>('/work-orders/settings/reasons', { kind, label }, this.attempt.headers());
      this.attempt.reset();
      this.closeAdd();
      this.toast.show(fmt(this.s.saved, { name: r.label }));
      if (this.tab() !== kind) this.tab.set(kind);
      await this.reload();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const f = x.fieldErrors();
      if (f['label']) this.errors.set({ label: f['label'] });
      else this.failure.set(problemDetail(x) || this.c.notSavedBody);
    } finally {
      this.busy.set(false);
    }
  }

  async retire(r: WorkOrderReasonView): Promise<void> {
    const data: ConfirmData = { title: fmt(this.s.retireTitle, { name: r.label }), body: this.s.retireBody, records: [r.label], confirmLabel: this.s.retireConfirm, danger: true };
    const ok = await firstValueFrom(this.dialog.open(ConfirmDialog, { data, width: '520px' }).afterClosed());
    if (!ok) return;
    this.busy.set(true);
    this.blocked.set(null);
    this.actionError.set(null);
    try {
      await this.api.post(`/work-orders/settings/reasons/${r.valueId}/retire`, {});
      this.toast.show(fmt(this.s.retiredDone, { name: r.label }));
      await this.reload();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      // reason_system: the system reason "other" cannot be retired; the server says so
      if (x.status === 409 || x.status === 422) this.showBlocked(this.s.refusedTitle, problemDetail(x));
      else this.actionError.set(x);
    } finally {
      this.busy.set(false);
    }
  }

  // ---------------------------------------------------------------------------------------------- statuses

  async toggleHidden(st: WorkOrderStatusView): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.blocked.set(null);
    this.actionError.set(null);
    try {
      await this.api.put<WorkOrderStatusView>(`/work-orders/settings/statuses/${st.status}`, { hidden: !st.hidden, rowVersion: st.rowVersion });
      this.toast.show(fmt(st.hidden ? this.s.shownDone : this.s.hiddenDone, { name: st.label }));
      await this.reload();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (problemCode(x) === 'status_needed') {
        // the server's reason, as given (WOM-04 AC4)
        this.showBlocked(this.s.blockedTitle, problemField<string>(x, 'reason') ?? problemDetail(x));
      } else if (x.status === 409) this.showBlocked(this.s.refusedTitle, problemDetail(x));
      else this.actionError.set(x);
    } finally {
      this.busy.set(false);
    }
  }

  openRelabel(st: WorkOrderStatusView): void {
    this.label.set(st.label);
    this.errors.set({});
    this.failure.set(null);
    this.relabelling.set(st);
    this.cdr.detectChanges();
  }

  closeRelabel(): void {
    this.dirty.clear(this.statusKey);
    this.relabelling.set(null);
  }

  async saveRelabel(st: WorkOrderStatusView): Promise<void> {
    if (this.busy()) return;
    const label = this.label().trim();
    if (!label) {
      this.errors.set({ label: this.s.labelRequired });
      return;
    }
    if (label.length > 60) {
      this.errors.set({ label: fmt(this.c.tooLong, { max: 60 }) });
      return;
    }
    this.busy.set(true);
    this.failure.set(null);
    try {
      const saved = await this.api.put<WorkOrderStatusView>(`/work-orders/settings/statuses/${st.status}`, { label, rowVersion: st.rowVersion });
      this.closeRelabel();
      this.toast.show(fmt(this.s.relabelDone, { name: saved.label }));
      await this.reload();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const f = x.fieldErrors();
      if (f['label']) this.errors.set({ label: f['label'] });
      else if (x.status === 412) {
        this.closeRelabel();
        this.actionError.set(x);
      } else this.failure.set(problemDetail(x) || this.c.notSavedBody);
    } finally {
      this.busy.set(false);
    }
  }

  private showBlocked(title: string, body: string): void {
    this.blocked.set({ title, body });
    setTimeout(() => document.getElementById('blocked-h')?.focus());
  }
}
