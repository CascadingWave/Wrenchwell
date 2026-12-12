import { ChangeDetectionStrategy, ChangeDetectorRef, Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { tec } from '../../core/strings/technician';
import { w5 } from '../../core/strings/work-orders-r5a';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { localInZone } from '../assets/models';
import { CreateAttempt, isRetryableFailure } from './client-id';
import { WoDialog } from './dialog';
import { WOM_DOWNTIME_FORM } from './form-keys';
import { WorkOrderAssetLine, WorkOrderView, problemCode, problemDetail, siteInstant, siteTime } from './models';
import { AssetDowntime, AssetLineR5a, DowntimeInterval, ListOption, itemsOf, mergedHours, optionsOf } from './models-r5a';
import { recordCalibrationLink, returnCalibrationRefusal } from '../parts/cal-r6';
import { OpApi } from './op-api';

type Pending = { kind: 'down' | 'up'; line: WorkOrderAssetLine };

/** Statuses in which the technician records downtime on scr-wom-execute. */
const RECORDABLE = ['in_progress', 'on_hold'];

/**
 * The Downtime section (WOM-19; WorkOrders spec 7.5, D14; contract F69, F75): per asset on the order, "Asset is down" (reason
 * from the Out-of-service reason list, start defaulting to now) and "Back in service" (end defaulting to now). Each writes an
 * asset status event with source work_order through the server; the view shows the server's merged intervals, so an hour
 * is never counted twice (the total is the merged span). Read only on scr-wom-detail.
 */
@Component({
  selector: 'ww-wo-downtime',
  imports: [WoDialog, RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    :host{display:block;min-width:0}
    p,li,h3{overflow-wrap:anywhere}
    .ww-chip{white-space:normal;max-width:100%;overflow-wrap:anywhere}
    .ww-r5-asset{border-top:1px solid var(--ww-border);padding:var(--ww-s2) 0;min-width:0}
    .ww-r5-asset h3{font-size:1rem;margin:0 0 var(--ww-s1)}
    .ww-r5-asset p{margin:0 0 var(--ww-s1)}
    .ww-r5-k{color:var(--ww-mid)}
    .ww-r5-asset ul{margin:0 0 var(--ww-s2);padding-left:var(--ww-s4)}
    .ww-actions{flex-wrap:wrap}
  `],
  template: `
    <section class="ww-card" aria-labelledby="dt-h">
      <h2 id="dt-h">{{ s.title }}</h2>
      <p class="ww-hint">{{ s.intro }}</p>
      @if (failed()) {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><p>{{ s.loadFailed }}</p><div class="ww-actions"><button type="button" class="ww-btn" (click)="load()">{{ c.tryAgain }}</button></div></div></div>
      } @else if (!lines().length) {
        <p class="ww-muted">{{ s.noAssets }}</p>
      } @else if (rows(); as list) {
        @for (r of list; track r.line.lineId) {
          <div class="ww-r5-asset">
            <h3 [id]="'dt-a-' + r.line.lineId">{{ assetName(r.line) }}</h3>
            <p><span [class]="'ww-chip ' + (r.open ? 'ww-chip--warning' : 'ww-chip--neutral')">{{ r.open ? s.downNow : s.running }}</span>
              @if (r.intervals.length) { {{ total(r.intervals) }} }</p>
            @if (r.intervals.length) {
              <ul>@for (i of r.intervals; track $index) { <li>{{ intervalText(i) }}@if (sourceText(i); as st) { <span class="ww-hint"> ({{ st }})</span> }</li> }</ul>
            } @else { <p class="ww-muted">{{ s.none }}</p> }
            @if (canRecord()) {
              <div class="ww-actions">
                @if (r.open) { <button type="button" class="ww-btn ww-btn--primary" [attr.aria-describedby]="'dt-a-' + r.line.lineId" (click)="open('up', r.line)">{{ s.up }}</button> }
                @else { <button type="button" class="ww-btn" [attr.aria-describedby]="'dt-a-' + r.line.lineId" (click)="open('down', r.line)">{{ s.down }}</button> }
              </div>
            }
          </div>
        }
      } @else {
        <div role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ c.loading }}</div></div>
      }

      @if (pending(); as p) {
        <ww-wo-dialog [heading]="p.kind === 'down' ? s.downTitle : s.upTitle" (dismissed)="close()">
          <form class="ww-form" [attr.data-ww-form]="key" (submit)="$event.preventDefault(); save(p)" novalidate>
            @if (failure(); as f) { <p class="ww-error" role="alert">{{ f }}</p>
              @if (calLink(); as l) { <p><a [routerLink]="l.route" [queryParams]="l.queryParams" data-testid="dt-calibration-link">{{ l.label }}</a></p> } }
            <p><span class="ww-r5-k">{{ s.asset }}:</span> {{ assetName(p.line) }}</p>
            @if (p.kind === 'down') {
              <div class="ww-field" [class.is-invalid]="!!errors()['reasonId']"><label for="dt-r">{{ s.reason }} <span class="ww-req">{{ c.req }}</span></label>
                <select class="ww-select" id="dt-r" name="dt-r" (change)="reasonId.set($any($event.target).value)" aria-describedby="dt-r-e" [attr.aria-invalid]="!!errors()['reasonId']">
                  <option value="" [selected]="!reasonId()">{{ choose }}</option>
                  @for (o of reasons(); track o.id) { <option [value]="o.id" [selected]="o.id === reasonId()">{{ o.label }}</option> }
                </select>
                @if (errors()['reasonId']) { <span class="ww-error" id="dt-r-e">{{ errors()['reasonId'] }}</span> }
                @if (reasonsLoaded() && !reasons().length) { <span class="ww-hint">{{ s.noReasons }}</span> }</div>
            }
            <div class="ww-field" [class.is-invalid]="!!errors()['occurredAt']"><label for="dt-t">{{ p.kind === 'down' ? s.start : s.end }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input" id="dt-t" name="dt-t" type="datetime-local" [value]="at()" (input)="setAt($any($event.target).value)" (change)="setAt($any($event.target).value)"
                aria-describedby="dt-t-h dt-t-e" [attr.aria-invalid]="!!errors()['occurredAt']" />
              <span class="ww-hint" id="dt-t-h">{{ timeHint() }}</span>
              @if (errors()['occurredAt']) { <span class="ww-error" id="dt-t-e">{{ errors()['occurredAt'] }}</span> }</div>
            @if (lateAsked()) {
              <div class="ww-field" [class.is-invalid]="!!errors()['lateReason']"><label for="dt-l">{{ s.late }} <span class="ww-req">{{ c.req }}</span></label>
                <textarea class="ww-input ww-textarea" id="dt-l" name="dt-l" rows="2" maxlength="500" [value]="late()" (input)="late.set($any($event.target).value)"
                  aria-describedby="dt-l-e" [attr.aria-invalid]="!!errors()['lateReason']"></textarea>
                @if (errors()['lateReason']) { <span class="ww-error" id="dt-l-e">{{ errors()['lateReason'] }}</span> }</div>
            }
            <div class="ww-dialog-actions"><button type="button" class="ww-btn" (click)="close()">{{ c.cancel }}</button>
              <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.save }}</button></div>
          </form>
        </ww-wo-dialog>
      }
    </section>
  `,
})
export class WoDowntime {
  readonly view = input.required<WorkOrderView>();
  readonly mode = input<'execute' | 'detail'>('execute');

  readonly s = w5.down;
  readonly c = tec.common;
  readonly choose = tec.steps.choose;
  readonly key = WOM_DOWNTIME_FORM;
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  private readonly cdr = inject(ChangeDetectorRef);

  readonly data = signal<AssetDowntime[] | null>(null);
  readonly failed = signal(false);
  readonly busy = signal(false);
  readonly pending = signal<Pending | null>(null);
  readonly reasons = signal<ListOption[]>([]);
  readonly reasonsLoaded = signal(false);
  readonly reasonId = signal('');
  readonly at = signal('');
  private readonly atTouched = signal(false);
  readonly late = signal('');
  readonly lateAsked = signal(false);
  readonly errors = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  /** Run 15 R6 (FDA-28): the link to record a calibration when the end of downtime is refused for an instrument out of calibration. */
  readonly calLink = signal<{ label: string; route: string[]; queryParams: Record<string, string> } | null>(null);
  private readonly attempt = new CreateAttempt();

  readonly zone = computed(() => this.view().siteTimeZone || 'UTC');
  readonly lines = computed(() => (this.view().assets as AssetLineR5a[]).filter((a) => !a.removed && !a.removedAt));
  readonly canRecord = computed(() => this.mode() === 'execute' && RECORDABLE.includes(this.view().status));
  readonly rows = computed(() => {
    const d = this.data();
    if (!d) return null;
    return this.lines().map((line) => {
      const intervals = d.find((x) => x.assetId === line.assetId)?.intervals ?? [];
      return { line, intervals, open: intervals.some((i) => !i.endedAt) };
    });
  });

  /** The order and its version as one value: a reload of the same version does not read the section again. */
  private readonly loadKey = computed(() => `${this.view().id}|${this.view().rowVersion}`);

  constructor() {
    effect(() => {
      this.loadKey();
      untracked(() => void this.load());
    });
  }

  async load(): Promise<void> {
    try {
      const body = await this.api.get<unknown>(`/work-orders/${this.view().id}/downtime`);
      this.data.set(itemsOf<AssetDowntime>(body, 'assets'));
      const fromView = optionsOf((body as Record<string, unknown> | null)?.['reasons']);
      if (fromView.length) {
        this.reasons.set(fromView);
        this.reasonsLoaded.set(true);
      }
      this.failed.set(false);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (!this.data()) this.failed.set(true);
    }
  }

  assetName = (a: WorkOrderAssetLine) => `${a.tag || a.shortCode} ${a.name}`.trim();
  total = (list: DowntimeInterval[]) => fmt(this.s.total, { h: mergedHours(list, new Date()).toFixed(1) });
  timeHint = () => fmt(this.s.timeHint, { zone: this.zone() });

  intervalText(i: DowntimeInterval): string {
    const from = siteTime(i.startedAt, this.zone());
    return i.endedAt ? fmt(this.s.interval, { from, to: siteTime(i.endedAt, this.zone()) }) : fmt(this.s.open, { from });
  }

  sourceText(i: DowntimeInterval): string {
    return (i.sources ?? []).map((x) => this.s.sources[x] ?? x).join(', ');
  }

  /** The Out-of-service reason list: from the work order lookups when the server sends it there, else the asset lookups. */
  private async loadReasons(): Promise<void> {
    if (this.reasons().length) return;
    let opts: ListOption[] = [];
    try {
      const lk = await this.api.get<Record<string, unknown>>('/work-orders/lookups');
      opts = optionsOf(lk['outOfServiceReasons'] ?? lk['downtimeReasons']);
    } catch {
      opts = [];
    }
    if (!opts.length) {
      try {
        opts = optionsOf((await this.api.get<Record<string, unknown>>('/assets/lookups'))['outOfServiceReasons']);
      } catch {
        opts = [];
      }
    }
    this.reasons.set(opts);
    this.reasonsLoaded.set(true);
  }

  open(kind: 'down' | 'up', line: WorkOrderAssetLine): void {
    this.reasonId.set('');
    this.at.set(localInZone(Date.now(), this.zone()));
    this.atTouched.set(false);
    this.late.set('');
    this.lateAsked.set(false);
    this.errors.set({});
    this.failure.set(null);
    this.attempt.reset();
    this.pending.set({ kind, line });
    this.cdr.detectChanges();
    if (kind === 'down') void this.loadReasons();
  }

  close(): void {
    this.dirty.clear(this.key);
    this.pending.set(null);
  }

  setAt(v: string): void {
    this.at.set(v);
    this.atTouched.set(true);
    this.attempt.reset();
  }

  async save(p: Pending): Promise<void> {
    if (this.busy()) return;
    const e: Record<string, string> = {};
    if (p.kind === 'down' && !this.reasonId()) e['reasonId'] = this.s.reasonRequired;
    const instant = this.atTouched() ? siteInstant(this.at(), this.zone()) : null;
    if (this.atTouched() && !instant) e['occurredAt'] = this.s.timeRequired;
    else if (instant && Date.parse(instant) > Date.now() + 60_000) e['occurredAt'] = this.s.timeFuture;
    if (this.lateAsked() && !this.late().trim()) e['lateReason'] = tec.common.reasonRequired;
    this.errors.set(e);
    if (Object.keys(e).length) return;
    this.busy.set(true);
    this.failure.set(null);
    this.calLink.set(null);
    try {
      await this.op.post(`/work-orders/${this.view().id}/downtime`, {
        assetId: p.line.assetId, down: p.kind === 'down', occurredAt: instant, reasonId: p.kind === 'down' ? this.reasonId() : null, lateReason: this.late().trim() || null,
      }, this.attempt.current());
      this.attempt.reset();
      this.close();
      this.toast.show(this.s.saved);
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (!isRetryableFailure(x)) this.attempt.reset();
      const fe = x.fieldErrors();
      if (fe['lateReason']) this.lateAsked.set(true);
      const known = ['reasonId', 'occurredAt', 'lateReason'].filter((k) => fe[k]);
      this.errors.set(Object.fromEntries(known.map((k) => [k, fe[k]])));
      const cal = returnCalibrationRefusal(x, p.line.assetId);
      if (cal) {
        this.failure.set(cal.text);
        this.calLink.set(recordCalibrationLink(p.line.assetId));
      } else if (!known.length) {
        this.failure.set(isRetryableFailure(x) ? this.c.notSaved : x.status === 403 ? this.c.denied : problemCode(x) === 'use_addendum' ? w5.time.closed : problemDetail(x) || this.c.refused);
      }
    } finally {
      this.busy.set(false);
    }
  }
}
