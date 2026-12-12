import { ChangeDetectionStrategy, ChangeDetectorRef, Component, computed, effect, inject, input, output, signal, untracked } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { tec } from '../../core/strings/technician';
import { w6b } from '../../core/strings/work-orders-r6b';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { CreateAttempt, isRetryableFailure } from './client-id';
import { WoDialog } from './dialog';
import { WOM_CORRECTION_DECLINE_FORM, WOM_FOLLOW_UP_FORM } from './form-keys';
import { WorkOrderView, problemDetail, siteTime, statusText } from './models';
import { itemsOf } from './models-r5a';
import {
  ADDENDA_HEADING, AddendumView, CorrectionRequestView, FollowUpItem, ReopenContext, RetentionView, addendumLine, followUpBody,
  reopenContext, reopenNow, retentionLabel, sealedOf, targetKindText, windowText,
} from './models-r6b';
import { OpApi } from './op-api';

/** Statuses after which a follow-up may be created (Closeout spec 10.2). */
const FOLLOW_UP_PARENTS = ['completed', 'closed'];

/**
 * The detail's after-the-seal panel (scr-wom-detail Closed state; contract F105-F112, rulings F115-F117): on a Closed order the locked
 * banner "Closed and locked" with Add addendum (work_orders.correct) and Reopen with the days left (work_orders.reopen; absent for a
 * sealed regulated record, which says "Regulated records take addenda only"); the retention banner (records.view); the Addenda list,
 * each labelled "Addendum"; the correction requests with the requested and original values side by side (F115), File addendum and
 * Decline; and the Follow-ups list by query and Create follow-up (Completed or Closed parents, work_orders.create). None of these is
 * inside the sealed record (WOM-64 AC4). Comments added after closing show once, in the detail's shared comment thread, which labels
 * each "After close" (Run 3 R7b, F137: the separate read-only card here repeated them; the print view keeps its own card). A section the caller may not read (403) is left out; other failures say so with Try again.
 */
@Component({
  selector: 'ww-wo-sealed',
  imports: [RouterLink, WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    :host{display:block;min-width:0}
    p,li,dd,dt,h2{overflow-wrap:anywhere}
    .ww-sl-list{list-style:none;margin:0;padding:0}
    .ww-sl-list>li{border-top:1px solid var(--ww-border);padding:var(--ww-s2) 0;min-width:0}
    .ww-sl-list>li:first-child{border-top:0}
    .ww-sl-list p{margin:var(--ww-s1) 0 0}
    .ww-sl-pair{display:grid;grid-template-columns:repeat(auto-fit,minmax(120px,1fr));gap:var(--ww-s2);margin:var(--ww-s1) 0 0}
    .ww-sl-pair div{min-width:0}
    .ww-sl-pair dt{font-weight:600}
    .ww-sl-pair dd{margin:0}
    .ww-actions{flex-wrap:wrap}
    .ww-chip{white-space:normal;max-width:100%}
  `],
  template: `
    @let v = view();
    @if (closed()) {
      <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span>
        <div><h2>{{ lockedTitle() }}</h2><p>{{ s.sealed.body }}</p>
          <div class="ww-actions">
            @if (canCorrect) { <button type="button" class="ww-btn" (click)="go('addendum')">{{ s.sealed.addAddendum }}</button> }
            @if (reopen()?.mode === 'allowed') { <button type="button" class="ww-btn" aria-describedby="sl-ro-why" (click)="go('reopen')">{{ s.sealed.reopen }}</button> }
            <a class="ww-btn" [routerLink]="['/work-orders', v.id, 'print']">{{ s.sealed.print }}</a>
          </div>
          @if (reopenLine(); as l) { <p class="ww-hint" id="sl-ro-why">{{ l }}</p> }</div></div>
    }
    @if (retention(); as r) {
      <div class="ww-banner" [class.ww-banner--hold]="retentionText() === s.retentionHeld" [class.ww-banner--info]="retentionText() !== s.retentionHeld" role="status">
        <span class="ww-banner-ico" aria-hidden="true">&#9432;</span>
        <div><p><strong>{{ r.label || retentionText() }}</strong></p>
          <p>@if (r.recordTypeName || r.recordType) { {{ recordTypeLine(r) }} } {{ r.retentionPeriod ? periodLine(r) : s.retention.noPeriod }}
            {{ r.legalHold ? s.retention.hold : s.retention.noHold }} {{ s.retention.noDelete }}</p></div></div>
    }
    @if (parent(); as p) {
      <p class="ww-sub">{{ s.followUps.parent }} <a [routerLink]="['/work-orders', p.id]">{{ p.number || p.id }}</a></p>
    }

    @if (closed() || addenda().length) {
      <section class="ww-card" aria-labelledby="sl-ad-h">
        <h2 id="sl-ad-h">{{ addendaHeading }}</h2>
        @if (addendaFailed()) {
          <p class="ww-error" role="alert">{{ s.addenda.loadFailed }} <button type="button" class="ww-btn ww-btn-sm" (click)="load()">{{ c.tryAgain }}</button></p>
        } @else if (addenda().length) {
          <ol class="ww-sl-list">
            @for (a of addenda(); track a.id) {
              <li><p>{{ line(a) }}</p>
                @if (a.costImpactNote) { <p class="ww-hint">{{ costLine(a) }}</p> }
                @if (a.attachments?.length) { <p class="ww-hint">{{ filesLine(a) }}</p> }</li>
            }
          </ol>
        } @else { <p class="ww-muted">{{ s.addenda.none }}</p> }
      </section>
    }

    @if (requestsShown()) {
      <section class="ww-card" aria-labelledby="sl-cr-h">
        <h2 id="sl-cr-h">{{ s.requests.title }}</h2>
        @if (requestsFailed()) {
          <p class="ww-error" role="alert">{{ s.requests.loadFailed }} <button type="button" class="ww-btn ww-btn-sm" (click)="load()">{{ c.tryAgain }}</button></p>
        } @else if (requests().length) {
          <ul class="ww-sl-list">
            @for (r of requests(); track r.id) {
              <li>
                <p><span class="ww-chip" [class.ww-chip--warning]="r.status === 'requested'" [class.ww-chip--neutral]="r.status !== 'requested'">{{ statusOf(r) }}</span>
                  {{ askedLine(r) }}</p>
                <p [id]="'sl-cr-' + r.id">{{ reasonLine(r) }} @if (r.targetKind) { <span class="ww-hint">{{ targetLine(r) }}</span> }</p>
                @if (r.valuesHidden) { <p class="ww-muted">{{ s.requests.hidden }}</p> }
                @else if (r.requestedValue || r.originalValue) {
                  <dl class="ww-sl-pair"><div><dt>{{ s.requests.requested }}</dt><dd>{{ r.requestedValue || c.dash }}</dd></div>
                    <div><dt>{{ s.requests.original }}</dt><dd>{{ r.originalValue || c.dash }}</dd></div></dl>
                }
                @if (r.status === 'declined' && r.declineReason) { <p class="ww-hint">{{ declinedLine(r) }}</p> }
                @if (r.status === 'requested' && canCorrect) {
                  <div class="ww-actions">
                    <button type="button" class="ww-btn" [attr.aria-describedby]="'sl-cr-' + r.id" (click)="fileRequest(r)">{{ s.requests.file }}</button>
                    <button type="button" class="ww-btn" [attr.aria-describedby]="'sl-cr-' + r.id" (click)="openDecline(r)">{{ s.requests.decline }}</button>
                  </div>
                }
              </li>
            }
          </ul>
        } @else { <p class="ww-muted">{{ s.requests.none }}</p> }
      </section>
    }

    @if (followUpsShown()) {
      <section class="ww-card" aria-labelledby="sl-fu-h">
        <h2 id="sl-fu-h">{{ s.followUps.title }}</h2>
        @if (canFollowUp()) { <div class="ww-actions"><button type="button" class="ww-btn" (click)="openFollowUp()">{{ s.followUps.create }}</button></div> }
        @if (followUpsFailed()) {
          <p class="ww-error" role="alert">{{ s.followUps.loadFailed }} <button type="button" class="ww-btn ww-btn-sm" (click)="load()">{{ c.tryAgain }}</button></p>
        } @else if (followUps().length) {
          <ul class="ww-sl-list">
            @for (f of followUps(); track f.id) {
              <li><a [routerLink]="['/work-orders', f.id]">{{ f.number }} {{ f.title }}</a> @if (f.status) { <span class="ww-hint">{{ statusName(f) }}</span> }</li>
            }
          </ul>
        } @else { <p class="ww-muted">{{ s.followUps.none }}</p> }
      </section>
    }

    @if (declining(); as r) {
      <ww-wo-dialog [heading]="s.requests.declineTitle" [intro]="s.requests.declineIntro" (dismissed)="closeDecline()">
        <form class="ww-form" [attr.data-ww-form]="declineKey" (submit)="$event.preventDefault(); decline(r)" novalidate>
          @if (dlgFailure(); as f) { <p class="ww-error" role="alert">{{ f }}</p> }
          <div class="ww-field" [class.is-invalid]="!!dlgError()"><label for="sl-dr">{{ s.requests.declineReason }} <span class="ww-req">{{ c.req }}</span></label>
            <textarea class="ww-input ww-textarea" id="sl-dr" name="sl-dr" rows="3" maxlength="1000" [value]="declineReason()" (input)="declineReason.set($any($event.target).value)"
              [attr.aria-invalid]="!!dlgError()" aria-describedby="sl-dr-e"></textarea>
            @if (dlgError(); as e) { <span class="ww-error" id="sl-dr-e">{{ e }}</span> }</div>
          <div class="ww-dialog-actions"><button type="button" class="ww-btn" (click)="closeDecline()">{{ c.cancel }}</button>
            <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.requests.declineSave }}</button></div>
        </form>
      </ww-wo-dialog>
    }

    @if (followUpOpen()) {
      <ww-wo-dialog [heading]="s.followUps.createTitle" [intro]="s.followUps.createIntro" (dismissed)="closeFollowUp()">
        <form class="ww-form" [attr.data-ww-form]="followUpKey" (submit)="$event.preventDefault(); createFollowUp()" novalidate>
          @if (dlgFailure(); as f) { <p class="ww-error" role="alert">{{ f }}</p> }
          <div class="ww-field"><label for="sl-ft">{{ s.followUps.titleLabel }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" id="sl-ft" name="sl-ft" type="text" maxlength="200" [value]="fuTitle()" (input)="fuTitle.set($any($event.target).value); fuAttempt.reset()" aria-describedby="sl-ft-h" />
            <span class="ww-hint" id="sl-ft-h">{{ titleHint() }}</span></div>
          <div class="ww-field"><label for="sl-fd">{{ s.followUps.description }} <span class="ww-req">{{ c.opt }}</span></label>
            <textarea class="ww-input ww-textarea" id="sl-fd" name="sl-fd" rows="3" maxlength="4000" [value]="fuDescription()" (input)="fuDescription.set($any($event.target).value); fuAttempt.reset()"></textarea></div>
          <div class="ww-field"><label for="sl-fp">{{ s.followUps.priority }} <span class="ww-req">{{ c.opt }}</span></label>
            <select class="ww-select" id="sl-fp" name="sl-fp" (change)="fuPriority.set($any($event.target).value); fuAttempt.reset()">
              <option value="" [selected]="!fuPriority()">{{ s.followUps.samePriority }}</option>
              @for (p of priorities(); track p.valueId) { <option [value]="p.valueId" [selected]="p.valueId === fuPriority()">{{ p.label }}</option> }
            </select></div>
          <div class="ww-dialog-actions"><button type="button" class="ww-btn" (click)="closeFollowUp()">{{ c.cancel }}</button>
            <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.followUps.save }}</button></div>
        </form>
      </ww-wo-dialog>
    }
  `,
})
export class WoSealed {
  readonly view = input.required<WorkOrderView>();
  /** Bumped by the detail when something on the page asked for a correction (the time row's Ask for a fix). */
  readonly tick = input(0);
  readonly changed = output<void>();

  readonly s = w6b;
  readonly c = tec.common;
  readonly addendaHeading = ADDENDA_HEADING;
  readonly declineKey = WOM_CORRECTION_DECLINE_FORM;
  readonly followUpKey = WOM_FOLLOW_UP_FORM;
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly session = inject(Session);
  private readonly router = inject(Router);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  private readonly cdr = inject(ChangeDetectorRef);

  readonly canCorrect = this.session.can('work_orders.correct');
  private readonly canReopen = this.session.can('work_orders.reopen');
  private readonly canCreate = this.session.can('work_orders.create');
  private readonly canRecords = this.session.can('records.view');

  readonly addenda = signal<AddendumView[]>([]);
  readonly addendaFailed = signal(false);
  readonly requests = signal<CorrectionRequestView[]>([]);
  readonly requestsFailed = signal(false);
  private readonly requestsDenied = signal(false);
  readonly followUps = signal<FollowUpItem[]>([]);
  readonly followUpsFailed = signal(false);
  private readonly followUpsDenied = signal(false);
  readonly retention = signal<RetentionView | null>(null);
  private readonly ctx = signal<ReopenContext | null>(null);
  readonly parent = signal<{ id: string; number: string | null } | null>(null);
  readonly busy = signal(false);

  readonly declining = signal<CorrectionRequestView | null>(null);
  readonly declineReason = signal('');
  readonly dlgError = signal<string | null>(null);
  readonly dlgFailure = signal<string | null>(null);
  readonly followUpOpen = signal(false);
  readonly fuTitle = signal('');
  readonly fuDescription = signal('');
  readonly fuPriority = signal('');
  readonly fuAttempt = new CreateAttempt();
  readonly priorities = signal<{ valueId: string; label: string; rank: number }[]>([]);

  readonly closed = computed(() => this.view().status === 'closed');
  readonly requestsShown = computed(() => !this.requestsDenied() && (this.closed() || this.requests().length > 0));
  readonly followUpsShown = computed(() => !this.followUpsDenied() && (FOLLOW_UP_PARENTS.includes(this.view().status) || this.followUps().length > 0));
  readonly canFollowUp = computed(() => this.canCreate && FOLLOW_UP_PARENTS.includes(this.view().status));
  readonly retentionText = computed(() => retentionLabel(this.retention()));
  readonly reopen = computed(() => {
    const x = this.ctx();
    if (!x || !this.closed()) return null;
    return reopenNow('closed', x, this.canReopen, new Date());
  });
  readonly reopenLine = computed(() => {
    const r = this.reopen();
    if (!r) return '';
    if (r.mode === 'regulated') return this.s.sealed.regulated;
    if (r.mode === 'expired' && r.lastAllowed) return fmt(this.s.sealed.expired, { date: r.lastAllowed });
    if (r.mode === 'allowed') return windowText(r.daysLeft, r.lastAllowed, { allowed: this.s.sealed.daysLeft, allowedOne: this.s.sealed.dayLeft, allowedLast: this.s.sealed.lastDay });
    return '';
  });
  readonly lockedTitle = computed(() => fmt(this.s.sealed.title, { number: this.view().number }));
  readonly titleHint = computed(() => fmt(this.s.followUps.titleHint, { title: this.view().title }));

  private readonly loadKey = computed(() => `${this.view().id}|${this.view().rowVersion}|${this.view().status}|${this.tick()}`);

  constructor() {
    effect(() => {
      this.loadKey();
      untracked(() => void this.load());
    });
  }

  line = (a: AddendumView) => addendumLine(a);
  costLine = (a: AddendumView) => fmt(this.s.line.cost, { note: a.costImpactNote ?? '' });
  filesLine = (a: AddendumView) => {
    const names = (a.attachments ?? []).map((f) => f.fileName).filter(Boolean).join(', ');
    return `${fmt(this.s.line.files, { n: a.attachments?.length ?? 0 })}${names ? ': ' + names : ''}.`;
  };
  when = (iso: string | null | undefined) => siteTime(iso ?? null, this.view().siteTimeZone);
  statusOf = (r: CorrectionRequestView) => this.s.requests.status[r.status] ?? r.status;
  askedLine = (r: CorrectionRequestView) => fmt(this.s.requests.requestedBy, { who: r.requestedByName ?? '', date: this.when(r.recordedAt ?? r.createdAt) });
  reasonLine = (r: CorrectionRequestView) => fmt(this.s.requests.reason, { reason: r.reason });
  targetLine = (r: CorrectionRequestView) => fmt(this.s.requests.target, { what: targetKindText(r.targetKind) });
  declinedLine = (r: CorrectionRequestView) => fmt(this.s.requests.declined, { reason: r.declineReason ?? '' });
  statusName = (f: FollowUpItem) => statusText(f.status ?? '', f.statusLabel);
  recordTypeLine = (r: RetentionView) => fmt(this.s.retention.recordType, { type: r.recordTypeName || r.recordType || '' });
  periodLine = (r: RetentionView) => fmt(this.s.retention.period, { period: r.retentionPeriod ?? '' });

  async load(): Promise<void> {
    const v = this.view();
    const base = `/work-orders/${v.id}`;
    const s = sealedOf(v);
    this.parent.set(s.parentWorkOrderId ? { id: s.parentWorkOrderId, number: s.parentWorkOrderNumber } : null);
    const tasks: Promise<unknown>[] = [
      this.api.get<unknown>(`${base}/addenda`).then((b) => { this.addenda.set(itemsOf<AddendumView>(b).sort((x, y) => x.seq - y.seq)); this.addendaFailed.set(false); },
        (x) => { this.addendaFailed.set(this.closed() && !(x instanceof ApiError && x.status === 403)); }),
      this.api.get<unknown>(`${base}/correction-requests`).then((b) => { this.requests.set(itemsOf<CorrectionRequestView>(b)); this.requestsFailed.set(false); },
        (x) => { const denied = x instanceof ApiError && x.status === 403; this.requestsDenied.set(denied); this.requestsFailed.set(!denied && this.closed()); }),
      this.api.get<unknown>(`${base}/follow-ups`).then((b) => { this.followUps.set(itemsOf<FollowUpItem>(b)); this.followUpsFailed.set(false); },
        (x) => { const denied = x instanceof ApiError && x.status === 403; this.followUpsDenied.set(denied); this.followUpsFailed.set(!denied && FOLLOW_UP_PARENTS.includes(v.status)); }),
    ];
    if (this.canRecords) tasks.push(this.api.get<RetentionView>(`${base}/retention`).then((r) => this.retention.set(r), () => this.retention.set(null)));
    if (v.status === 'closed') {
      tasks.push(reopenContext(this.api, v, this.session.can('work_orders.administer')).then((x) => this.ctx.set(x), () => this.ctx.set(null)));
    } else {
      this.ctx.set(null);
    }
    await Promise.all(tasks);
  }

  go(mode: 'addendum' | 'reopen'): void {
    void this.router.navigate(['/work-orders', this.view().id, mode]);
  }

  /** File addendum: the addendum mode with the request (the request's values fill the form; F107). */
  fileRequest(r: CorrectionRequestView): void {
    void this.router.navigate(['/work-orders', this.view().id, 'addendum'], { queryParams: { request: r.id } });
  }

  // ------------------------------------------------------------------------------------------ Decline (SL4)

  openDecline(r: CorrectionRequestView): void {
    this.declineReason.set('');
    this.dlgError.set(null);
    this.dlgFailure.set(null);
    this.declining.set(r);
    this.cdr.detectChanges();
  }

  closeDecline(): void {
    this.dirty.clear(this.declineKey);
    this.declineReason.set('');
    this.declining.set(null);
  }

  async decline(r: CorrectionRequestView): Promise<void> {
    if (this.busy()) return;
    const reason = this.declineReason().trim();
    if (!reason) {
      this.dlgError.set(this.s.requests.reasonRequired);
      return;
    }
    this.busy.set(true);
    try {
      await this.api.post(`/work-orders/${this.view().id}/correction-requests/${r.id}/decline`, { reason });
      this.closeDecline();
      this.toast.show(this.s.requests.declinedDone);
      await this.load();
      this.changed.emit();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const fe = x.fieldErrors();
      if (fe['reason']) this.dlgError.set(fe['reason']);
      else this.dlgFailure.set(isRetryableFailure(x) ? this.s.notSent : problemDetail(x) || this.c.refused);
    } finally {
      this.busy.set(false);
    }
  }

  // ------------------------------------------------------------------------------------------ Create follow-up (WOM-32, F109)

  openFollowUp(): void {
    this.fuTitle.set('');
    this.fuDescription.set('');
    this.fuPriority.set('');
    this.fuAttempt.reset();
    this.dlgFailure.set(null);
    this.followUpOpen.set(true);
    this.cdr.detectChanges();
    if (!this.priorities().length) {
      this.api.get<{ priorities?: { valueId: string; label: string; rank: number }[] }>('/work-orders/lookups').then(
        (l) => this.priorities.set([...(l.priorities ?? [])].sort((a, b) => a.rank - b.rank)), () => this.priorities.set([]));
    }
  }

  closeFollowUp(): void {
    this.dirty.clear(this.followUpKey);
    this.fuTitle.set('');
    this.fuDescription.set('');
    this.fuPriority.set('');
    this.followUpOpen.set(false);
  }

  async createFollowUp(): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.dlgFailure.set(null);
    const id = this.fuAttempt.current();
    try {
      const child = await this.op.post<FollowUpItem>(`/work-orders/${this.view().id}/follow-ups`, followUpBody(id, this.fuTitle(), this.fuDescription(), this.fuPriority() || null), id);
      this.fuAttempt.reset();
      this.closeFollowUp();
      this.toast.show(fmt(this.s.followUps.created, { number: child?.number ?? '' }));
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (!isRetryableFailure(x)) this.fuAttempt.reset();
      this.dlgFailure.set(isRetryableFailure(x) ? this.s.notCreated : problemDetail(x) || this.c.refused);
    } finally {
      this.busy.set(false);
    }
  }
}

