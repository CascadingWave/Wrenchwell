import { ChangeDetectionStrategy, Component, computed, effect, inject, input, signal, untracked } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { food } from '../../core/strings/food';
import { WoDialog } from '../work-orders/dialog';
import { CLIENT_OPERATION_HEADER, CreateAttempt, isRetryableFailure, uuidv7 } from '../work-orders/client-id';
import {
  BySourceItem, FoodRecordAnswer, SourceOffer, foodR7Text, layoutOffers, offerButton, reclassifyErrors, reclassifyTarget, typeName,
} from './food-r7-models';

export * from './food-r7-models';

/** The route of a pack record (the generic pack record screens render the three R7 types from their layouts). */
export const recordRoute = (code: string, id: string) => ['/records/pack', code, id];

/** The refusal text of a write: the R7 code in words, else the server's sentence, else the fallback. */
function refusalText(x: unknown, fallback: string, notSaved: string): string {
  if (x instanceof ApiError && isRetryableFailure(x)) return notSaved;
  return foodR7Text(x) ?? (x as ApiError)?.problem?.detail ?? fallback;
}

/**
 * Run 15 R7 (FDA-41; spec 4.7): the offers of a source (a failed or skipped work order step, an approved calibration record, a pack record whose
 * layout lists draft_offers) as buttons. A button opens a confirm naming the record type; only "Create the draft" calls
 * POST /pack-records/draft-from (X-Client-Operation-Id, kept for a retry after no answer), then the new record opens. Never automatic.
 * Below: "Records opened from this" (GET /pack-records/by-source?kind=&id=).
 */
@Component({
  selector: 'ww-food-source-offers',
  imports: [RouterLink, WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`:host{display:block;min-width:0}.fo-list{margin:var(--ww-s2) 0 0;padding-left:1.2em}.fo-list li{overflow-wrap:anywhere}`],
  template: `
    @if (canCreate && offers().length) {
      <div class="ww-actions" role="group" [attr.aria-label]="o.title">
        @for (x of offers(); track x.recordTypeCode) {
          <button type="button" class="ww-btn" [attr.data-offer]="x.recordTypeCode" [disabled]="busy()" (click)="ask(x)">{{ button(x) }}</button>
        }
      </div>
    }
    @if (error(); as e) { <p class="ww-error" role="alert">{{ e }}</p> }
    @if (canView && (items().length || offers().length)) {
      <div data-testid="records-opened-from">
        <p class="ww-hint"><strong>{{ o.opened }}</strong></p>
        @if (items().length) {
          <ul class="fo-list">@for (r of items(); track r.id) { <li><a [routerLink]="route(r.recordTypeCode, r.id)">{{ line(r) }}</a></li> }</ul>
        } @else { <p class="ww-hint">{{ o.none }}</p> }
      </div>
    }
    @if (asking(); as x) {
      <ww-wo-dialog [heading]="title(x)" [intro]="intro(x)" (dismissed)="cancel()">
        @if (dialogError(); as e) { <p class="ww-error" role="alert">{{ e }}</p> }
        <div class="ww-formfoot">
          <button type="button" class="ww-btn ww-btn--primary" [disabled]="busy()" (click)="create(x)">{{ busy() ? o.creating : o.confirm }}</button>
          <button type="button" class="ww-btn" (click)="cancel()">{{ o.cancel }}</button>
        </div>
      </ww-wo-dialog>
    }
  `,
})
export class FoodSourceOffers {
  /** step | calibration | pack_record */
  readonly sourceKind = input.required<string>();
  readonly sourceId = input.required<string>();
  readonly offers = input<SourceOffer[]>([]);
  readonly o = food.r7.offers;
  private readonly api = inject(Api);
  private readonly router = inject(Router);
  private readonly session = inject(Session);
  readonly canCreate = this.session.can('pack_records.create');
  readonly canView = this.session.can('pack_records.view');
  readonly items = signal<BySourceItem[]>([]);
  readonly asking = signal<SourceOffer | null>(null);
  readonly busy = signal(false);
  readonly error = signal<string | null>(null);
  readonly dialogError = signal<string | null>(null);
  private readonly attempt = new CreateAttempt();
  private clientKey = uuidv7();
  private seq = 0;

  constructor() {
    effect(() => {
      const kind = this.sourceKind();
      const id = this.sourceId();
      untracked(() => void this.load(kind, id));
    });
  }

  button = offerButton;
  route = recordRoute;
  title = (x: SourceOffer) => fmt(this.o.confirmTitle, { type: typeName(x.recordTypeCode, x.label) });
  intro = (x: SourceOffer) => fmt(this.o.confirmIntro, { type: typeName(x.recordTypeCode, x.label) });
  line = (r: BySourceItem) => fmt(this.o.line, { title: r.title, type: typeName(r.recordTypeCode, r.recordTypeName), status: r.status });

  async load(kind = this.sourceKind(), id = this.sourceId()): Promise<void> {
    if (!this.canView || !id) return;
    const mine = ++this.seq;
    try {
      const b = await this.api.get<{ items?: BySourceItem[] } | BySourceItem[]>('/pack-records/by-source', { kind, id });
      if (mine === this.seq) this.items.set(Array.isArray(b) ? b : (b?.items ?? []));
    } catch {
      if (mine === this.seq) this.items.set([]); // the list is a convenience; the offers stay
    }
  }

  ask(x: SourceOffer): void {
    this.dialogError.set(null);
    this.error.set(null);
    if (this.asking()?.recordTypeCode !== x.recordTypeCode) {
      this.attempt.reset();
      this.clientKey = uuidv7();
    }
    this.asking.set(x);
  }

  cancel(): void {
    this.asking.set(null);
    this.dialogError.set(null);
  }

  /** The confirmed create: one operation id per attempt (kept after no answer, so the retry gives the same record). */
  async create(x: SourceOffer): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.dialogError.set(null);
    const body = { sourceKind: this.sourceKind(), sourceId: this.sourceId(), recordTypeCode: x.recordTypeCode, clientRecordKey: this.clientKey };
    try {
      const r = await this.api.post<FoodRecordAnswer>('/pack-records/draft-from', body, { [CLIENT_OPERATION_HEADER]: this.attempt.current() });
      this.attempt.reset();
      this.clientKey = uuidv7();
      this.asking.set(null);
      await this.router.navigate(recordRoute(r.recordTypeCode || x.recordTypeCode, r.id));
    } catch (e) {
      if (!(e instanceof ApiError)) throw e;
      if (!isRetryableFailure(e)) this.attempt.reset();
      const m = refusalText(e, this.o.failed, this.o.notSaved);
      this.dialogError.set(m);
      if (e.status === 422 || e.status === 409) {
        this.asking.set(null);
        this.error.set(m);
      }
    } finally {
      this.busy.set(false);
    }
  }
}

/** The record of the pack record detail as this panel reads it. */
export interface PanelRecord {
  id: string; recordTypeCode: string; recordTypeName?: string; status: string; closedAt?: string | null; fields?: Record<string, unknown>; layout?: unknown; ownerView?: boolean | null;
}

/**
 * Run 15 R7 (FDA-40, FDA-41; spec 4.7, 4.9): the Food part of the pack record detail. For a correction or a corrective action, "Reclassify"
 * (food.reclassify; a reason of 10 to 1000 characters; POST /pack-records/{id}/reclassify with X-Client-Operation-Id and clientOperationKey),
 * then the new record opens. The layout's draft offers (a records review with a finding, a broken part) as confirm-only buttons, and the
 * records opened from this record.
 */
@Component({
  selector: 'ww-food-record-panel',
  imports: [WoDialog, FoodSourceOffers],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`:host{display:block;min-width:0}.fr-dialog .ww-textarea{width:100%;max-width:100%;box-sizing:border-box}`],
  template: `
    @let r = record();
    <section class="ww-card" aria-labelledby="fr-h" data-testid="food-record-panel">
      <h2 id="fr-h">{{ o.title }}</h2>
      @if (target() && canReclassify) {
        <div class="ww-actions"><button type="button" class="ww-btn" (click)="askReclassify()">{{ rc.action }}</button></div>
      }
      @if (notice(); as n) { <p class="ww-error" role="alert">{{ n }}</p> }
      <ww-food-source-offers sourceKind="pack_record" [sourceId]="r.id" [offers]="offers()" />
    </section>
    @if (asking() && target(); as to) {
      <ww-wo-dialog [heading]="heading(to)" [intro]="intro(to)" (dismissed)="close()">
        <form class="ww-form fr-dialog" data-ww-form="food-reclassify" (submit)="$event.preventDefault(); reclassify(to)" novalidate>
          <div class="ww-field" [class.is-invalid]="!!err()"><label for="fr-reason">{{ rc.reason }} <span class="ww-req">{{ req }}</span></label>
            <textarea class="ww-textarea" id="fr-reason" name="reason" rows="3" maxlength="1000" [value]="reason()" (input)="reason.set($any($event.target).value)"
              [attr.aria-invalid]="err() ? 'true' : null" [attr.aria-describedby]="err() ? 'fr-reason-e fr-reason-h' : 'fr-reason-h'"></textarea>
            <span class="ww-hint" id="fr-reason-h">{{ rc.reasonHint }}</span>
            @if (err(); as e) { <span class="ww-error" id="fr-reason-e">{{ e }}</span> }</div>
          @if (dialogError(); as e) { <p class="ww-error" role="alert">{{ e }}</p> }
          <div class="ww-formfoot"><button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ busy() ? rc.saving : rc.save }}</button>
            <button type="button" class="ww-btn" (click)="close()">{{ rc.cancel }}</button></div>
        </form>
      </ww-wo-dialog>
    }
  `,
})
export class FoodRecordPanel {
  readonly record = input.required<PanelRecord>();
  readonly o = food.r7.offers;
  readonly rc = food.r7.reclassify;
  readonly req = food.common.req;
  private readonly api = inject(Api);
  private readonly router = inject(Router);
  readonly canReclassify = inject(Session).can('food.reclassify');
  readonly target = computed(() => (this.record().ownerView ? null : reclassifyTarget(this.record().recordTypeCode)));
  /** The layout's draft offers; a records review offers them only with the result "finding" (the server decides again). */
  readonly offers = computed<SourceOffer[]>(() => {
    const r = this.record();
    if (r.ownerView) return [];
    if (r.recordTypeCode === 'fda_record_review' && r.fields?.['result'] !== 'finding') return [];
    return layoutOffers(r.layout);
  });
  readonly asking = signal(false);
  readonly reason = signal('');
  readonly err = signal<string | null>(null);
  readonly dialogError = signal<string | null>(null);
  readonly notice = signal<string | null>(null);
  readonly busy = signal(false);
  private readonly attempt = new CreateAttempt();
  private key = uuidv7();

  heading = (to: string) => fmt(this.rc.title, { from: typeName(this.record().recordTypeCode, this.record().recordTypeName), to: typeName(to) });
  intro = (to: string) => fmt(this.rc.intro, { to: typeName(to).toLowerCase() });

  askReclassify(): void {
    this.reason.set('');
    this.err.set(null);
    this.dialogError.set(null);
    this.attempt.reset();
    this.key = uuidv7();
    this.asking.set(true);
  }

  close(): void {
    this.asking.set(false);
  }

  async reclassify(to: string): Promise<void> {
    const e = reclassifyErrors(this.reason());
    this.err.set(e['reason'] ?? null);
    if (e['reason']) {
      setTimeout(() => document.getElementById('fr-reason')?.focus());
      return;
    }
    if (this.busy()) return;
    this.busy.set(true);
    this.dialogError.set(null);
    const r = this.record();
    try {
      const a = await this.api.post<FoodRecordAnswer>(`/pack-records/${r.id}/reclassify`, { toRecordType: to, reason: this.reason().trim(), clientOperationKey: this.key },
        { [CLIENT_OPERATION_HEADER]: this.attempt.current() });
      this.asking.set(false);
      await this.router.navigate(recordRoute(a.recordTypeCode || to, a.id));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (!isRetryableFailure(x)) {
        this.attempt.reset();
        this.key = uuidv7();
      }
      this.dialogError.set(refusalText(x, this.rc.failed, this.rc.notSaved));
    } finally {
      this.busy.set(false);
    }
  }
}
