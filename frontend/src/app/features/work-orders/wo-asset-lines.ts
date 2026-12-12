import { ChangeDetectionStrategy, ChangeDetectorRef, Component, computed, inject, input, output, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { tec } from '../../core/strings/technician';
import { wo } from '../../core/strings/work-orders';
import { w5 } from '../../core/strings/work-orders-r5a';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { CreateAttempt, isRetryableFailure } from './client-id';
import { WoDialog } from './dialog';
import { WOM_ASSET_OUTCOME_FORM, WOM_ASSET_REMOVE_FORM, WO_STOP_SKIP_FORM } from './form-keys';
import { WorkOrderView, problemCode, problemDetail, siteInstant, siteTime } from './models';
import { AssetLineR5a, OUTCOMES, Outcome, outcomeBody } from './models-r5a';
import { OpApi } from './op-api';
import { w4 } from './strings-run4';
import { PackFlagChips } from '../assets/pack-flag-chips'; // Run 15 R5 (FDA-05)

/** Statuses in which the technician records outcomes on scr-wom-execute. */
const RECORDABLE = ['in_progress', 'on_hold'];
/** Statuses in which an asset line may still be removed (an open order; WOM-08 AC3). */
const REMOVABLE = ['draft', 'pending_approval', 'approved', 'planned', 'scheduled', 'in_progress', 'on_hold'];

/**
 * The asset lines of an order with their R5a fields (WOM-12, WOM-08 AC3; Closeout spec 8; contract F72). On scr-wom-execute:
 * "Assets on this job" with Record outcome per line (done, not done, failed, not applicable; a failure has a time or an
 * explicit "not known", never blank). On scr-wom-detail: the existing Assets table (same heading, caption, columns and links)
 * plus the outcome and Remove with a reason for holders of work_orders.edit (refused while the line has steps, time or
 * downtime). The outcome is the technician's value (MOB-09): the office does not edit it here.
 * Run 4 R5b (PMS-24; Inspections spec 6.3, 10.1; K82, K88): on a route order (pmScheduleKind "route") each open stop line without an
 * outcome offers "Skip stop" (dialog wo-stop-skip, reason required, work_orders.execute; POST .../assets/{lineId}/skip) while the order is
 * open; a skipped line shows its reason beside the outcome.
 */
@Component({
  selector: 'ww-wo-asset-lines',
  imports: [RouterLink, WoDialog, PackFlagChips],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    :host{display:block;min-width:0}
    p,li,h3{overflow-wrap:anywhere}
    .ww-chip{white-space:normal;max-width:100%;overflow-wrap:anywhere}
    .ww-r5-list{list-style:none;margin:0;padding:0}
    .ww-r5-item{border-top:1px solid var(--ww-border);padding:var(--ww-s2) 0;min-width:0}
    .ww-r5-item p{margin:0 0 var(--ww-s1)}
    .ww-r5-out{display:flex;flex-wrap:wrap;gap:var(--ww-s2);border:0;padding:0;margin:0;min-width:0}
    .ww-r5-out .ww-radio{min-height:44px;display:flex;align-items:center}
    .ww-actions{flex-wrap:wrap}
  `],
  template: `
    @if (mode() === 'execute') {
      <section class="ww-card" aria-labelledby="al-h">
        <h2 id="al-h">{{ s.title }}</h2>
        @if (lines().length) {
          <ul class="ww-r5-list">
            @for (a of lines(); track a.lineId) {
              <li class="ww-r5-item">
                <p><strong>{{ assetName(a) }}</strong> <ww-pack-flag-chips [flags]="a.packFlags" /></p>
                <p><span class="ww-chip ww-chip--neutral">{{ s.outcome }}: {{ outcomeText(a) }}</span>@if (failureText(a); as ft) { <span class="ww-hint"> {{ ft }}</span> }</p>
                @if (a.notes) { <p>{{ a.notes }}</p> }
                @if (canRecord()) {
                  <div class="ww-actions"><button type="button" class="ww-btn" [attr.aria-label]="name(s.recordName, a)" (click)="openOutcome(a)">{{ s.record }}</button></div>
                }
              </li>
            }
          </ul>
        } @else { <p class="ww-muted">{{ w5.down.noAssets }}</p> }
        @if (note(); as n) { <p [class]="n.error ? 'ww-error' : 'ww-hint'" [attr.role]="n.error ? 'alert' : 'status'">{{ n.text }}</p> }
      </section>
    } @else {
      <div class="ww-card">
        <h2>{{ d.assets }}</h2>
        @if (lines().length) {
          <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ d.assets }}</caption>
            <thead><tr><th scope="col">{{ d.assetCol }}</th><th scope="col">{{ d.tagCol }}</th><th scope="col">{{ d.safetyCol }}</th><th scope="col">{{ s.outcome }}</th>
              @if (canRemove() || routeOpen()) { <th scope="col">{{ s.actions }}</th> }</tr></thead>
            <tbody>@for (a of lines(); track a.lineId) {
              <tr><td><a class="ww-rec" [routerLink]="['/assets', a.assetId]">{{ a.shortCode }} {{ a.name }}</a> <ww-pack-flag-chips [flags]="a.packFlags" /></td><td>{{ a.tag }}</td><td>{{ a.safetyCritical ? wc.yes : wc.no }}</td>
                <td>{{ outcomeText(a) }}@if (failureText(a); as ft) { <br /><span class="ww-hint">{{ ft }}</span> }
                  @if (a.skipReason) { <br /><span class="ww-hint">{{ skippedText(a) }}</span> }</td>
                @if (canRemove() || routeOpen()) { <td>
                  @if (canSkip(a)) { <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="name(k.skipName, a)" (click)="openSkip(a)">{{ k.skip }}</button> }
                  @if (canRemove()) { <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="name(s.removeName, a)" (click)="openRemove(a)">{{ s.remove }}</button> }</td> }</tr>
            }</tbody></table></div>
        } @else { <p class="ww-muted">{{ d.noAssets }}</p> }
        @if (note(); as n) { <p [class]="n.error ? 'ww-error' : 'ww-hint'" [attr.role]="n.error ? 'alert' : 'status'">{{ n.text }}</p> }
      </div>
    }

    @if (outcomeFor(); as a) {
      <ww-wo-dialog [heading]="s.dialogTitle" [intro]="assetName(a)" (dismissed)="closeOutcome()">
        <form class="ww-form" [attr.data-ww-form]="outcomeKey" (submit)="$event.preventDefault(); saveOutcome(a)" novalidate>
          @if (failure(); as f) { <p class="ww-error" role="alert">{{ f }}</p> }
          <fieldset class="ww-r5-out" [attr.aria-describedby]="errors()['outcome'] ? 'ao-o-e' : null">
            <legend>{{ s.outcome }} <span class="ww-req">{{ c.req }}</span></legend>
            @for (o of outcomes; track o) {
              <div class="ww-radio"><input type="radio" name="ao-o" [id]="'ao-o-' + o" [value]="o" [checked]="outcome() === o" (change)="setOutcome(o)" />
                <label [for]="'ao-o-' + o">{{ s.outcomes[o] }}</label></div>
            }
          </fieldset>
          @if (errors()['outcome']) { <p class="ww-error" id="ao-o-e">{{ errors()['outcome'] }}</p> }
          @if (outcome() === 'failed') {
            <div class="ww-field" [class.is-invalid]="!!errors()['failureOccurredAt']"><label for="ao-t">{{ s.failureAt }} <span class="ww-req">{{ unknown() ? c.opt : c.req }}</span></label>
              <input class="ww-input" id="ao-t" name="ao-t" type="datetime-local" [disabled]="unknown()" [value]="failureAt()" (input)="failureAt.set($any($event.target).value)"
                (change)="failureAt.set($any($event.target).value)" aria-describedby="ao-t-h ao-t-e" [attr.aria-invalid]="!!errors()['failureOccurredAt']" />
              <span class="ww-hint" id="ao-t-h">{{ zoneText() }}</span>
              @if (errors()['failureOccurredAt']) { <span class="ww-error" id="ao-t-e">{{ errors()['failureOccurredAt'] }}</span> }</div>
            <div class="ww-check"><input type="checkbox" id="ao-u" name="ao-u" [checked]="unknown()" (change)="unknown.set($any($event.target).checked)" />
              <label for="ao-u">{{ s.unknown }}</label></div>
          }
          <div class="ww-field"><label for="ao-n">{{ s.notes }} <span class="ww-req">{{ c.opt }}</span></label>
            <textarea class="ww-input ww-textarea" id="ao-n" name="ao-n" rows="3" maxlength="2000" [value]="notes()" (input)="notes.set($any($event.target).value)"></textarea></div>
          <div class="ww-dialog-actions"><button type="button" class="ww-btn" (click)="closeOutcome()">{{ c.cancel }}</button>
            <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.save }}</button></div>
        </form>
      </ww-wo-dialog>
    }

    @if (skipFor(); as a) {
      <ww-wo-dialog [heading]="k.title" [intro]="name(k.intro, a)" (dismissed)="closeSkip()">
        <form class="ww-form" [attr.data-ww-form]="skipKey" (submit)="$event.preventDefault(); saveSkip(a)" novalidate>
          @if (failure(); as f) { <p class="ww-error" role="alert">{{ f }}</p> }
          <div class="ww-field" [class.is-invalid]="!!errors()['reason']"><label for="sk-r">{{ k.reason }} <span class="ww-req">{{ c.req }}</span></label>
            <textarea class="ww-input ww-textarea" id="sk-r" name="sk-r" rows="3" maxlength="500" [value]="reason()" (input)="reason.set($any($event.target).value)"
              aria-describedby="sk-r-h sk-r-e" [attr.aria-invalid]="!!errors()['reason']"></textarea>
            <span class="ww-hint" id="sk-r-h">{{ k.reasonHint }}</span>
            @if (errors()['reason']) { <span class="ww-error" id="sk-r-e">{{ errors()['reason'] }}</span> }</div>
          <div class="ww-dialog-actions"><button type="button" class="ww-btn" (click)="closeSkip()">{{ c.cancel }}</button>
            <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ k.submit }}</button></div>
        </form>
      </ww-wo-dialog>
    }

    @if (removeFor(); as a) {
      <ww-wo-dialog [heading]="s.removeTitle" [intro]="s.removeIntro" (dismissed)="closeRemove()">
        <form class="ww-form" [attr.data-ww-form]="removeKey" (submit)="$event.preventDefault(); saveRemove(a)" novalidate>
          @if (failure(); as f) { <p class="ww-error" role="alert">{{ f }}</p> }
          <p><strong>{{ assetName(a) }}</strong></p>
          <div class="ww-field" [class.is-invalid]="!!errors()['reason']"><label for="ar-r">{{ s.reason }} <span class="ww-req">{{ c.req }}</span></label>
            <textarea class="ww-input ww-textarea" id="ar-r" name="ar-r" rows="3" maxlength="500" [value]="reason()" (input)="reason.set($any($event.target).value)"
              aria-describedby="ar-r-e" [attr.aria-invalid]="!!errors()['reason']"></textarea>
            @if (errors()['reason']) { <span class="ww-error" id="ar-r-e">{{ errors()['reason'] }}</span> }</div>
          <div class="ww-dialog-actions"><button type="button" class="ww-btn" (click)="closeRemove()">{{ c.cancel }}</button>
            <button type="submit" class="ww-btn ww-btn--danger" [disabled]="busy()">{{ s.removeSave }}</button></div>
        </form>
      </ww-wo-dialog>
    }
  `,
})
export class WoAssetLines {
  readonly view = input.required<WorkOrderView>();
  readonly mode = input<'execute' | 'detail'>('execute');
  /** An outcome or a removal was saved: the page reads the order again (line row versions, the derived safety flag). */
  readonly changed = output<void>();

  readonly s = w5.lines;
  readonly w5 = w5;
  readonly d = wo.detail;
  readonly wc = wo.common;
  readonly c = tec.common;
  readonly outcomes = OUTCOMES;
  readonly outcomeKey = WOM_ASSET_OUTCOME_FORM;
  readonly removeKey = WOM_ASSET_REMOVE_FORM;
  readonly skipKey = WO_STOP_SKIP_FORM;
  readonly k = w4.stops;
  private readonly op = inject(OpApi);
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  private readonly cdr = inject(ChangeDetectorRef);

  readonly busy = signal(false);
  readonly note = signal<{ text: string; error: boolean } | null>(null);
  readonly errors = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly outcomeFor = signal<AssetLineR5a | null>(null);
  readonly outcome = signal<Outcome | ''>('');
  readonly failureAt = signal('');
  readonly unknown = signal(false);
  readonly notes = signal('');
  readonly removeFor = signal<AssetLineR5a | null>(null);
  readonly skipFor = signal<AssetLineR5a | null>(null);
  readonly reason = signal('');
  private readonly attempt = new CreateAttempt();

  readonly zone = computed(() => this.view().siteTimeZone || 'UTC');
  readonly lines = computed(() => (this.view().assets as AssetLineR5a[]).filter((a) => !a.removed && !a.removedAt));
  readonly canRecord = computed(() => this.mode() === 'execute' && RECORDABLE.includes(this.view().status));
  readonly canRemove = computed(() => this.mode() === 'detail' && REMOVABLE.includes(this.view().status) && this.session.can('work_orders.edit'));
  /** A route order that is still open, seen by someone who may skip its stops (work_orders.execute; the server checks again). */
  readonly routeOpen = computed(() => this.mode() === 'detail' && this.view().pmScheduleKind === 'route' && REMOVABLE.includes(this.view().status)
    && this.session.can('work_orders.execute'));

  assetName = (a: AssetLineR5a) => `${a.tag || a.shortCode} ${a.name}`.trim();
  name = (pattern: string, a: AssetLineR5a) => fmt(pattern, { name: this.assetName(a) });
  /** A stop is offered for skipping until it has an outcome (a skipped stop is not_applicable with its reason). */
  canSkip = (a: AssetLineR5a) => this.routeOpen() && !a.outcome && !a.skipReason;
  skippedText = (a: AssetLineR5a) => fmt(this.k.skipped, { reason: a.skipReason ?? '' });
  outcomeText = (a: AssetLineR5a) => (a.outcome ? this.s.outcomes[a.outcome] ?? a.outcome : this.s.none);
  zoneText = () => fmt(this.c.zone, { zone: this.zone() });

  failureText(a: AssetLineR5a): string {
    if (a.outcome !== 'failed') return '';
    if (a.failureTimeUnknown) return this.s.failedUnknown;
    return a.failureOccurredAt ? fmt(this.s.failedAt, { time: siteTime(a.failureOccurredAt, this.zone()) }) : '';
  }

  private refusal(x: ApiError): string {
    if (isRetryableFailure(x)) return this.c.notSaved;
    const code = problemCode(x);
    if (code === 'asset_line_has_work') return this.s.hasWork;
    if (code === 'technician_owned') return this.s.technicianOwned;
    if (code === 'use_addendum') return w5.time.closed;
    if (x.status === 403) return this.c.denied;
    return problemDetail(x) || this.c.refused;
  }

  // ------------------------------------------------------------------------------------------ outcome (WOM-12)

  openOutcome(a: AssetLineR5a): void {
    this.outcome.set((a.outcome as Outcome) ?? '');
    this.failureAt.set(a.failureOccurredAt ? siteTime(a.failureOccurredAt, this.zone()).replace(' ', 'T') : '');
    this.unknown.set(!!a.failureTimeUnknown);
    this.notes.set(a.notes ?? '');
    this.errors.set({});
    this.failure.set(null);
    this.attempt.reset();
    this.outcomeFor.set(a);
    this.cdr.detectChanges();
  }

  closeOutcome(): void {
    this.dirty.clear(this.outcomeKey);
    this.outcomeFor.set(null);
  }

  setOutcome(o: Outcome): void {
    this.outcome.set(o);
    this.attempt.reset();
  }

  async saveOutcome(a: AssetLineR5a): Promise<void> {
    if (this.busy()) return;
    const e: Record<string, string> = {};
    const o = this.outcome();
    if (!o) e['outcome'] = this.s.outcomeRequired;
    const at = o === 'failed' && !this.unknown() ? siteInstant(this.failureAt(), this.zone()) : null;
    if (o === 'failed' && !this.unknown() && !at) e['failureOccurredAt'] = this.s.failureRequired;
    this.errors.set(e);
    if (Object.keys(e).length) return;
    const body = outcomeBody(o, at, o === 'failed' && this.unknown(), this.notes(), a.rowVersion ?? this.view().rowVersion);
    this.busy.set(true);
    this.failure.set(null);
    try {
      await this.op.put(`/work-orders/${this.view().id}/assets/${a.lineId}/outcome`, body, this.attempt.current());
      this.attempt.reset();
      this.closeOutcome();
      this.toast.show(fmt(this.s.saved, { name: this.assetName(a) }));
      this.changed.emit();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (!isRetryableFailure(x)) this.attempt.reset();
      const fe = x.fieldErrors();
      const known = ['outcome', 'failureOccurredAt'].filter((k) => fe[k]);
      this.errors.set(Object.fromEntries(known.map((k) => [k, fe[k]])));
      if (!known.length) this.failure.set(this.refusal(x));
      if (x.status === 412) this.changed.emit();
    } finally {
      this.busy.set(false);
    }
  }

  // ------------------------------------------------------------------------------------------ skip a route stop (PMS-24, K82)

  openSkip(a: AssetLineR5a): void {
    this.reason.set('');
    this.errors.set({});
    this.failure.set(null);
    this.attempt.reset();
    this.skipFor.set(a);
    this.cdr.detectChanges();
  }

  closeSkip(): void {
    this.dirty.clear(this.skipKey);
    this.skipFor.set(null);
  }

  async saveSkip(a: AssetLineR5a): Promise<void> {
    if (this.busy()) return;
    const reason = this.reason().trim();
    if (!reason) {
      this.errors.set({ reason: this.k.reasonRequired });
      setTimeout(() => document.getElementById('sk-r')?.focus());
      return;
    }
    this.errors.set({});
    this.busy.set(true);
    this.failure.set(null);
    try {
      await this.op.post(`/work-orders/${this.view().id}/assets/${a.lineId}/skip`, { reason }, this.attempt.current());
      this.attempt.reset();
      this.closeSkip();
      this.toast.show(fmt(this.k.done, { name: this.assetName(a) }));
      this.changed.emit();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (!isRetryableFailure(x)) this.attempt.reset();
      const fe = x.fieldErrors();
      if (fe['reason']) this.errors.set({ reason: fe['reason'] });
      else this.failure.set(this.refusal(x));
      if (x.status === 409) this.changed.emit();
    } finally {
      this.busy.set(false);
    }
  }

  // ------------------------------------------------------------------------------------------ remove (WOM-08 AC3)

  openRemove(a: AssetLineR5a): void {
    this.reason.set('');
    this.errors.set({});
    this.failure.set(null);
    this.attempt.reset();
    this.removeFor.set(a);
    this.cdr.detectChanges();
  }

  closeRemove(): void {
    this.dirty.clear(this.removeKey);
    this.removeFor.set(null);
  }

  async saveRemove(a: AssetLineR5a): Promise<void> {
    if (this.busy()) return;
    const reason = this.reason().trim();
    if (!reason) {
      this.errors.set({ reason: this.c.reasonRequired });
      return;
    }
    this.errors.set({});
    this.busy.set(true);
    this.failure.set(null);
    try {
      await this.op.post(`/work-orders/${this.view().id}/assets/${a.lineId}/remove`, { reason }, this.attempt.current());
      this.attempt.reset();
      this.closeRemove();
      this.toast.show(fmt(this.s.removed, { name: this.assetName(a) }));
      this.changed.emit();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (!isRetryableFailure(x)) this.attempt.reset();
      const fe = x.fieldErrors();
      if (fe['reason']) this.errors.set({ reason: fe['reason'] });
      else this.failure.set(this.refusal(x));
    } finally {
      this.busy.set(false);
    }
  }
}
