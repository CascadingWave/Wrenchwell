import { ChangeDetectionStrategy, Component, computed, effect, inject, input, output, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { saf } from '../../core/strings/safety';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StatusBadge } from '../../shell/table/status-badge';
import { WoDialog } from '../work-orders/dialog';
import { PackLayout, itemsOf, keepsOperation, labelOf, messageOf, operationId } from './pack-models';
import { PackEntry } from './pack-panels';

// Run 12 R3 (SAF-27, SAF-31; spec R3 sections 5 and 6; F744): the periodic inspection panels of the generic pack record detail. Shown by the
// layout (an entry kind named deviation) and by the record's own answer (the eligible inspectors read answers 200 only for a record that has
// them, 404 otherwise: F750, no record type named in this generic code); every write is the server's to decide (person-only gate,
// site, the approve right to accept), each refused field under its own control.

/** The entry kind of a deviation (data of the inspection layout; the deviations panel draws it instead of the generic entries panel). */
export const DEVIATION_KIND = 'deviation';

/** GET /pack-records/{id}/eligible-inspectors (EligibleInspectorsView). */
export interface EligibleInspectors {
  items: { userId: string; name: string }[];
  count: number;
  excluded: { userId: string; name: string; reasonSet: string }[] | null;
}

/** POST /pack-records/{id}/deviations/{entryId}/follow-up (DeviationFollowUpView). */
interface FollowUpView {
  entryId: string;
  kind: string;
  workOrderId: string | null;
  reviewTaskId: string | null;
  linkId: string;
}

const REASON_MIN = 3;
const REASON_MAX = 500;
const DESCRIPTION_MAX = 1000;
const OUTCOMES = ['closed', 'accepted'];
const FOLLOW_UPS = ['work_order', 'retraining'];

type Dialog = { kind: 'record' } | { kind: 'follow'; entry: PackEntry } | { kind: 'resolve'; entry: PackEntry } | null;

/**
 * Run 12 R3 (SAF-31; spec R3 3.4): the deviations and inadequacies of a lockout inspection (entries of kind deviation, writable after the
 * certification): Record deviation (description, category, employee), Follow-up (a corrective work order, or a retraining task with the
 * person who gives it) and Resolve (closed, or accepted with pack_records.approve; a reason of 3 to 500 characters). Offered by
 * pack_records.edit, also on a locked record (post-lock entries); the answers signed at the certification never change.
 */
@Component({
  selector: 'ww-pack-deviations',
  imports: [WoDialog, StatusBadge, RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section class="ww-card" aria-labelledby="pd-h" data-testid="pack-deviations"><h2 id="pd-h">{{ s.deviations }}</h2>
      @if (error()) { <p class="ww-error" role="alert">{{ error() }}</p> }
      @if (done(); as m) {
        <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ m }}
          @if (workOrder(); as w) { <a class="ww-rec" [routerLink]="['/work-orders', w]">{{ s.openWorkOrder }}</a> }</p></div>
      }
      @if (list().length) {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.deviationsCaption }}</caption>
          <thead><tr><th scope="col">#</th><th scope="col">{{ s.description }}</th><th scope="col">{{ s.category }}</th><th scope="col">{{ s.employee }}</th>
            <th scope="col">{{ s.status }}</th>@if (editable()) { <th scope="col"><span class="ww-sr">{{ s.followUp }}</span></th> }</tr></thead>
          <tbody>@for (e of list(); track e.id) {
            <tr [attr.data-deviation]="e.id"><td>{{ e.seq }}</td><td>{{ e.fields['description'] ?? c.dash }}</td><td>{{ categoryLabel(e.fields['category']) }}</td>
              <td>{{ personName(e.fields['employee']) }}</td>
              <td><ww-status-badge [label]="statusLabel(e.status)" [tone]="e.status === 'open' ? 'warning' : 'success'" />@if (e.statusReason) { <br /><span class="ww-muted">{{ e.statusReason }}</span> }</td>
              @if (editable()) { <td>@if (e.status === 'open') {
                <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="followName(e)" (click)="open({ kind: 'follow', entry: e })">{{ s.followUp }}</button>
                <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="resolveName(e)" (click)="open({ kind: 'resolve', entry: e })">{{ s.resolve }}</button> }</td> }</tr>
          }</tbody></table></div>
      } @else { <p class="ww-muted">{{ s.deviationsNone }}</p> }
      @if (editable()) { <div class="ww-actions"><button type="button" class="ww-btn" (click)="open({ kind: 'record' })">{{ s.record }}</button></div> }
    </section>
    @switch (dialog()?.kind) {
      @case ('record') {
        <ww-wo-dialog [heading]="s.recordTitle" [intro]="s.recordIntro" (dismissed)="close('pack-deviation')">
          <form data-ww-form="pack-deviation" class="ww-form" (submit)="$event.preventDefault(); record()" novalidate>
            @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ f }}</p></div> }
            <div class="ww-field" [class.is-invalid]="err()['description']"><label for="pd-desc">{{ s.description }} <span class="ww-req">{{ c.req }}</span></label>
              <textarea class="ww-textarea" id="pd-desc" name="description" rows="3" [attr.maxlength]="descriptionMax" [value]="description()" [attr.aria-invalid]="err()['description'] ? 'true' : null"
                [attr.aria-describedby]="err()['description'] ? 'pd-desc-e' : null" (input)="description.set($any($event.target).value)"></textarea>
              @if (err()['description']) { <span class="ww-error" id="pd-desc-e">{{ err()['description'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="err()['category']"><label for="pd-cat">{{ s.category }} <span class="ww-req">{{ c.req }}</span></label>
              <select class="ww-select" id="pd-cat" name="category" [attr.aria-invalid]="err()['category'] ? 'true' : null" [attr.aria-describedby]="err()['category'] ? 'pd-cat-e' : null"
                (change)="category.set($any($event.target).value)">
                <option value="" [selected]="!category()">{{ c.choose }}</option>
                @for (o of categories(); track o) { <option [value]="o" [selected]="category() === o">{{ categoryLabel(o) }}</option> }
              </select>@if (err()['category']) { <span class="ww-error" id="pd-cat-e">{{ err()['category'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="err()['employee']"><label for="pd-emp">{{ s.employee }} <span class="ww-req">{{ c.opt }}</span></label>
              <select class="ww-select" id="pd-emp" name="employee" [attr.aria-invalid]="err()['employee'] ? 'true' : null" [attr.aria-describedby]="err()['employee'] ? 'pd-emp-e' : null"
                (change)="employee.set($any($event.target).value)">
                <option value="" [selected]="!employee()">{{ c.choose }}</option>
                @for (p of people(); track p.id) { <option [value]="p.id" [selected]="employee() === p.id">{{ p.name }}</option> }
              </select>@if (err()['employee']) { <span class="ww-error" id="pd-emp-e">{{ err()['employee'] }}</span> }</div>
            <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="close('pack-deviation')">{{ c.cancel }}</button>
              <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.record }}</button></div>
          </form>
        </ww-wo-dialog>
      }
      @case ('follow') {
        <ww-wo-dialog [heading]="s.followUpTitle" (dismissed)="close('pack-deviation-follow')">
          <form data-ww-form="pack-deviation-follow" class="ww-form" (submit)="$event.preventDefault(); follow()" novalidate>
            @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ f }}</p></div> }
            <div class="ww-field" [class.is-invalid]="err()['kind']"><label for="pd-kind">{{ s.followUpKind }} <span class="ww-req">{{ c.req }}</span></label>
              <select class="ww-select" id="pd-kind" name="kind" [attr.aria-invalid]="err()['kind'] ? 'true' : null" [attr.aria-describedby]="err()['kind'] ? 'pd-kind-e' : null"
                (change)="kind.set($any($event.target).value)">
                <option value="" [selected]="!kind()">{{ c.choose }}</option>
                @for (k of followUps; track k) { <option [value]="k" [selected]="kind() === k">{{ s.kinds[k] }}</option> }
              </select>@if (err()['kind']) { <span class="ww-error" id="pd-kind-e">{{ err()['kind'] }}</span> }</div>
            @if (kind() === 'retraining') {
              <div class="ww-field" [class.is-invalid]="err()['assignee']"><label for="pd-assignee">{{ s.assignee }} <span class="ww-req">{{ c.req }}</span></label>
                <select class="ww-select" id="pd-assignee" name="assigneeUserId" [attr.aria-invalid]="err()['assignee'] ? 'true' : null"
                  [attr.aria-describedby]="err()['assignee'] ? 'pd-assignee-e' : null" (change)="assignee.set($any($event.target).value)">
                  <option value="" [selected]="!assignee()">{{ c.choose }}</option>
                  @for (p of people(); track p.id) { <option [value]="p.id" [selected]="assignee() === p.id">{{ p.name }}</option> }
                </select>@if (err()['assignee']) { <span class="ww-error" id="pd-assignee-e">{{ err()['assignee'] }}</span> }</div>
            }
            <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="close('pack-deviation-follow')">{{ c.cancel }}</button>
              <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.followUp }}</button></div>
          </form>
        </ww-wo-dialog>
      }
      @case ('resolve') {
        <ww-wo-dialog [heading]="s.resolveTitle" (dismissed)="close('pack-deviation-resolve')">
          <form data-ww-form="pack-deviation-resolve" class="ww-form" (submit)="$event.preventDefault(); resolve()" novalidate>
            @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ f }}</p></div> }
            <div class="ww-field" [class.is-invalid]="err()['outcome']"><label for="pd-outcome">{{ s.outcome }} <span class="ww-req">{{ c.req }}</span></label>
              <select class="ww-select" id="pd-outcome" name="outcome" [attr.aria-invalid]="err()['outcome'] ? 'true' : null"
                [attr.aria-describedby]="err()['outcome'] ? 'pd-outcome-e' : canApprove() ? null : 'pd-outcome-h'" (change)="outcome.set($any($event.target).value)">
                <option value="" [selected]="!outcome()">{{ c.choose }}</option>
                @for (o of outcomes(); track o) { <option [value]="o" [selected]="outcome() === o">{{ s.outcomes[o] }}</option> }
              </select>@if (!canApprove()) { <span class="ww-hint" id="pd-outcome-h">{{ s.acceptNeedsApprove }}</span> }
              @if (err()['outcome']) { <span class="ww-error" id="pd-outcome-e">{{ err()['outcome'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="err()['reason']"><label for="pd-reason">{{ c.reasonLabel }} <span class="ww-req">{{ c.req }}</span></label>
              <textarea class="ww-textarea" id="pd-reason" name="reason" rows="3" [attr.maxlength]="reasonMax" [value]="reason()" [attr.aria-invalid]="err()['reason'] ? 'true' : null"
                [attr.aria-describedby]="err()['reason'] ? 'pd-reason-e' : null" (input)="reason.set($any($event.target).value)"></textarea>
              @if (err()['reason']) { <span class="ww-error" id="pd-reason-e">{{ err()['reason'] }}</span> }</div>
            <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="close('pack-deviation-resolve')">{{ c.cancel }}</button>
              <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.resolve }}</button></div>
          </form>
        </ww-wo-dialog>
      }
    }
  `,
})
export class PackDeviationsPanel {
  readonly recordId = input.required<string>();
  /** The record's own layout: the deviation kind's category choices and label come from it. */
  readonly layout = input<PackLayout | null | undefined>(null);
  readonly editable = input(false);
  /** pack_records.approve: accepting a deviation is offered only with it (the server decides). */
  readonly canApprove = input(false);
  readonly people = input<{ id: string; name: string }[]>([]);
  readonly changed = output<void>();
  readonly s = saf.inspection;
  readonly c = saf.common;
  readonly followUps = FOLLOW_UPS;
  readonly descriptionMax = DESCRIPTION_MAX;
  readonly reasonMax = REASON_MAX;
  private readonly api = inject(Api);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  readonly entries = signal<PackEntry[]>([]);
  readonly list = computed(() => this.entries().filter((e) => e.entryKind === DEVIATION_KIND));
  readonly error = signal<string | null>(null);
  readonly dialog = signal<Dialog>(null);
  readonly busy = signal(false);
  readonly failure = signal<string | null>(null);
  readonly err = signal<Record<string, string>>({});
  readonly done = signal<string | null>(null);
  readonly workOrder = signal<string | null>(null);
  readonly description = signal('');
  readonly category = signal('');
  readonly employee = signal('');
  readonly kind = signal('');
  readonly assignee = signal('');
  readonly outcome = signal('');
  readonly reason = signal('');
  private op = operationId();
  /** The category choices of the layout's deviation kind (data; never a copy). */
  readonly categories = computed(() => {
    const k = (this.layout()?.entryKinds ?? []).find((x) => x.code === DEVIATION_KIND);
    return k?.fields?.find((f) => f.code === 'category')?.choices ?? [];
  });
  readonly outcomes = computed(() => (this.canApprove() ? OUTCOMES : OUTCOMES.filter((o) => o !== 'accepted')));
  categoryLabel = (code: string | null | undefined) => (code ? (this.s.categories[code] ?? labelOf(code)) : this.c.dash);
  statusLabel = (code: string) => this.s.statuses[code] ?? labelOf(code);
  personName = (id: string | null | undefined) => (id ? (this.people().find((p) => p.id === id)?.name ?? id) : this.c.dash);
  followName = (e: PackEntry) => fmt(this.s.followUpName, { n: e.seq });
  resolveName = (e: PackEntry) => fmt(this.s.resolveName, { n: e.seq });

  constructor() {
    effect(() => void this.load(this.recordId()));
  }

  async load(id = this.recordId()): Promise<void> {
    try {
      const list = itemsOf<PackEntry>(await this.api.get<unknown>(`/pack-records/${id}/entries`));
      if (id !== this.recordId()) return;
      this.entries.set(list);
      this.error.set(null);
    } catch (e) {
      if (id === this.recordId()) this.error.set(messageOf(e, saf.common.failed));
    }
  }

  open(d: Exclude<Dialog, null>): void {
    this.err.set({});
    this.failure.set(null);
    this.description.set('');
    this.category.set('');
    this.employee.set('');
    this.kind.set('');
    this.assignee.set('');
    this.outcome.set('');
    this.reason.set('');
    this.op = operationId();
    this.dialog.set(d);
  }

  close(key: string): void {
    this.dirty.clear(key);
    this.dialog.set(null);
  }

  async record(): Promise<void> {
    const e: Record<string, string> = {};
    const description = this.description().trim();
    if (!description) e['description'] = this.s.descriptionRequired;
    else if (description.length > DESCRIPTION_MAX) e['description'] = fmt(this.s.descriptionMax, { max: DESCRIPTION_MAX });
    if (!this.category()) e['category'] = this.s.categoryRequired;
    this.err.set(e);
    if (Object.keys(e).length) return;
    await this.write('pack-deviation', () => this.api.post(`/pack-records/${this.recordId()}/deviations`, {
      description, category: this.category(), employee: this.employee() || null,
    }, { 'X-Client-Operation-Id': this.op }), () => this.s.recorded);
  }

  async follow(): Promise<void> {
    const d = this.dialog();
    if (d?.kind !== 'follow') return;
    const e: Record<string, string> = {};
    if (!this.kind()) e['kind'] = this.s.kindRequired;
    if (this.kind() === 'retraining' && !this.assignee()) e['assignee'] = this.s.assigneeRequired;
    this.err.set(e);
    if (Object.keys(e).length) return;
    await this.write('pack-deviation-follow', () => this.api.post<FollowUpView>(`/pack-records/${this.recordId()}/deviations/${d.entry.id}/follow-up`, {
      kind: this.kind(), assigneeUserId: this.kind() === 'retraining' ? this.assignee() : null,
    }, { 'X-Client-Operation-Id': this.op }), (r) => {
      const v = r as FollowUpView | null;
      this.workOrder.set(v?.workOrderId ?? null);
      return v?.kind === 'retraining' || this.kind() === 'retraining' ? this.s.followedRetraining : this.s.followedWorkOrder;
    });
  }

  async resolve(): Promise<void> {
    const d = this.dialog();
    if (d?.kind !== 'resolve') return;
    const e: Record<string, string> = {};
    const reason = this.reason().trim();
    if (!this.outcome()) e['outcome'] = this.s.outcomeRequired;
    if (reason.length < REASON_MIN || reason.length > REASON_MAX) e['reason'] = fmt(saf.common.reasonLength, { min: REASON_MIN, max: REASON_MAX });
    this.err.set(e);
    if (Object.keys(e).length) return;
    await this.write('pack-deviation-resolve', () => this.api.post(`/pack-records/${this.recordId()}/deviations/${d.entry.id}/resolve`, {
      outcome: this.outcome(), reason,
    }, { 'X-Client-Operation-Id': this.op }), () => this.s.resolved);
  }

  private async write(key: string, call: () => Promise<unknown>, done: (r: unknown) => string): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.failure.set(null);
    this.done.set(null);
    this.workOrder.set(null);
    try {
      const r = await call();
      const line = done(r);
      this.op = operationId();
      this.dirty.clear(key);
      this.dialog.set(null);
      this.done.set(line);
      this.toast.show(line);
      await this.load();
      this.changed.emit();
    } catch (x) {
      if (!keepsOperation(x)) this.op = operationId();
      // the person's entries stay in the dialog; a refusal naming a field (body.field or the problem's errors) shows under it
      const mapped: Record<string, string> = {};
      const body = (x as ApiError | null)?.body as { field?: unknown } | null;
      const detail = messageOf(x, saf.common.failed);
      const names: Record<string, string> = { description: 'description', category: 'category', employee: 'employee', kind: 'kind', assigneeUserId: 'assignee',
        assignee: 'assignee', outcome: 'outcome', reason: 'reason' };
      if (typeof body?.field === 'string' && names[body.field]) mapped[names[body.field]] = detail;
      if (x instanceof ApiError) for (const [k, v] of Object.entries(x.fieldErrors())) if (names[k] && !mapped[names[k]]) mapped[names[k]] = v;
      this.err.set(mapped);
      this.failure.set(keepsOperation(x) ? saf.common.notSaved : detail);
    } finally {
      this.busy.set(false);
    }
  }
}

/**
 * Run 12 R3 (SAF-27; spec R3 section 5, S12): the people who may be the inspector of this inspection on its inspection date (holders of the
 * inspector qualification who neither use the procedure nor are authorized on it). The excluded names with their reasons are shown only to
 * pack_records.edit holders (the server leaves them out for a view-only caller).
 */
@Component({
  selector: 'ww-pack-inspectors',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section class="ww-card" aria-labelledby="pi-h" data-testid="pack-inspectors"><h2 id="pi-h">{{ s.eligible }}</h2>
      @if (error()) { <p class="ww-error" role="alert">{{ error() }}</p> }
      @if (view(); as v) {
        @if (v.items.length) {
          <p class="ww-hint">{{ countLine(v.count) }}</p>
          <ul [attr.aria-label]="s.eligibleCaption">@for (p of v.items; track p.userId) { <li>{{ p.name }}</li> }</ul>
        } @else { <p class="ww-muted" role="status">{{ s.eligibleNone }}</p> }
        @if (showExcluded() && v.excluded?.length) {
          <h3>{{ s.excluded }}</h3>
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table" data-testid="pack-inspectors-excluded"><caption class="ww-sr">{{ s.excludedCaption }}</caption>
            <thead><tr><th scope="col">{{ c.person }}</th><th scope="col">{{ s.reason }}</th></tr></thead>
            <tbody>@for (p of v.excluded; track p.userId) { <tr><td>{{ p.name }}</td><td>{{ reasonLabel(p.reasonSet) }}</td></tr> }</tbody></table></div>
        }
      } @else if (!error()) { <p class="ww-loading" role="status">{{ c.loading }}</p> }
    </section>
  `,
})
export class PackInspectorsPanel {
  /** The read the page made (GET /pack-records/{id}/eligible-inspectors); the panel only draws it. */
  readonly state = input.required<InspectorsState>();
  /** pack_records.edit: the excluded names with reasons are drawn only for an editor. */
  readonly showExcluded = input(false);
  readonly s = saf.inspection;
  readonly c = saf.common;
  readonly view = computed(() => this.state().view);
  readonly error = computed(() => this.state().error);
  countLine = (n: number) => fmt(this.s.eligibleCount, { n });
  reasonLabel = (code: string) => this.s.reasons[code] ?? labelOf(code);

}

/** What the page knows of a record's eligible inspectors: the answer, or the failure of an applicable read. */
export interface InspectorsState {
  view: EligibleInspectors | null;
  error: string | null;
}

/**
 * Run 12 R3 (F750): reads the eligible inspectors of a record. 200: the record has inspectors to choose (the panel is shown); 404: it has
 * none (the record is not of a kind with an inspector slot; null, no panel); any other failure: the panel shows the failure.
 */
export async function readInspectors(api: Api, id: string): Promise<InspectorsState | null> {
  try {
    const v = await api.get<EligibleInspectors>(`/pack-records/${id}/eligible-inspectors`);
    return { view: { items: v?.items ?? [], count: v?.count ?? v?.items?.length ?? 0, excluded: v?.excluded ?? null }, error: null };
  } catch (e) {
    if (e instanceof ApiError && e.status === 404) return null;
    return { view: null, error: messageOf(e, saf.common.failed) };
  }
}
