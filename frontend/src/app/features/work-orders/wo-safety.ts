import { ChangeDetectionStrategy, ChangeDetectorRef, Component, computed, inject, input, output, signal } from '@angular/core';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { tec } from '../../core/strings/technician';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import type { PermitFieldDef } from '../checklists/chk-permit-template-detail';
import { itemsOf } from '../checklists/models';
import { CreateAttempt, isRetryableFailure } from './client-id';
import { WoDialog } from './dialog';
import { WOM_PERMIT_CANCEL_FORM, WOM_PERMIT_FORM, WOM_SAFETY_ITEMS_FORM } from './form-keys';
import { problemDetail, siteTime } from './models';
import { ExecuteView, SafetyItem, StartWarning, WorkOrderPermit, permitCurrent } from './models-r4b';
import { RouterLink } from '@angular/router';
import { saf } from '../../core/strings/safety';
import { prm } from '../../core/strings/prm';
import { PermitCancelDialog } from '../permits/permit-cancel';
import { OpApi } from './op-api';
import { WoSdsSection } from './wo-sds';

const PRE_START = ['draft', 'pending_approval', 'approved', 'planned', 'scheduled'];
const ENDED = ['completed', 'closed', 'cancelled', 'declined'];
/** New items a planner adds here; permit and lockout items come from the templates (they need a permit or a pinned revision). */
const EDIT_KINDS = ['hazard', 'ppe'] as const;

type Dlg = { kind: 'permit' } | { kind: 'cancel'; permit: WorkOrderPermit } | { kind: 'items' } | null;
/** Run 9 Gate 4 K773: the newest published version of a permit template as read for the Add permit dialog (id null: none, or not readable). */
type PermitVersion = { templateId: string; id: string | null; fields: PermitFieldDef[]; max?: number | null; durationRequired?: boolean };
/** The server's limit on a text field value of a permit (PermitRules.MaxTextValue); the input stops there and the server states it again. */
const PERMIT_TEXT_MAX = 1000;
const INPUT_TYPES: Record<string, string> = { text: 'text', number: 'number', date: 'date' };

/**
 * The safety panel of an order (WOM-26, WOM-27; Checklists spec 8; contract F65): hazards, PPE, permits required and the
 * lockout reference pinned to a document revision ("A newer revision exists" when superseded; the procedure content stays in
 * packs), the acknowledgement ("I have read this", POST safety-ack with a client operation id; it has no undo, a change is
 * an addendum), and the permits on file (Add permit, Cancel permit with a reason; expiry in the site's zone, zone named).
 * Used first on scr-wom-execute (acknowledge) and on scr-wom-detail for planners (edit the panel before start).
 */
@Component({
  selector: 'ww-wo-safety',
  imports: [WoDialog, RouterLink, PermitCancelDialog, WoSdsSection],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    :host{display:block;min-width:0}
    .ww-chip{white-space:normal;max-width:100%;overflow-wrap:anywhere}
    .ww-sf-list{list-style:none;margin:0 0 var(--ww-s3);padding:0}
    .ww-sf-list li{padding:var(--ww-s1) 0;overflow-wrap:anywhere}
    .ww-sf-kind{font-weight:600;margin-right:var(--ww-s1)}
    .ww-sf-row{display:flex;flex-wrap:wrap;gap:var(--ww-s2);align-items:center;margin:var(--ww-s2) 0}
    .ww-sf-item{border:1px solid var(--ww-border);border-radius:var(--ww-r1);padding:var(--ww-s3);margin-bottom:var(--ww-s2)}
  `],
  template: `
    <section class="ww-card" aria-labelledby="sf-title">
      <h2 id="sf-title">{{ s.title }}</h2>
      @if (!items().length) {
        <p class="ww-muted">{{ s.none }}</p>
      } @else {
        <ul class="ww-sf-list">
          @for (i of items(); track $index) {
            <li><span class="ww-sf-kind">{{ kindLabel(i.kind) }}:</span> {{ i.text }}
              @if (i.documentRevisionLabel) { <span class="ww-hint"> ({{ revision(i) }})</span> }
              @if (i.newerRevisionExists) { <span class="ww-chip ww-chip--warning">{{ s.newer }}</span> }
              <!-- Run 12 R1e (SAF-20, SAF-22): a procedure's revision and effective date, the pin note, the newer-revision banner and its print page -->
              @if (i.kind === 'loto' && i.documentId) {
                <br /><span class="ww-hint" data-testid="loto-revision">{{ procedureLine(i) }}</span>
                @if (i.pinNote) { <br /><span class="ww-hint">{{ i.pinNote }}</span> }
                @if (i.revisionNo) { <a class="ww-rec" [routerLink]="['/safety/procedures', i.documentId, 'print']" [queryParams]="{ rev: i.revisionNo, workOrderId: view().id }">{{ w.printPage }}</a> }
                @if (i.banner) { <div class="ww-banner ww-banner--warning" role="status" data-testid="loto-banner"><span class="ww-banner-ico" aria-hidden="true">!</span><p>{{ i.banner }}</p></div> }
              }
              <!-- Run 12 R5 (SAF-37; F727): a lockout record is opened from the order (the lazy safety tree, no menu item) -->
              @if (i.kind === 'loto' && lockoutOffered()) { <br /><a class="ww-rec" data-testid="loto-new-lockout" [routerLink]="['/safety/lockout']" [queryParams]="{ workOrderId: view().id }">{{ lk.newFromOrder }}</a> }</li>
          }
        </ul>
      }
      @if (startWarnings().length) {
        <div class="ww-banner ww-banner--hold" role="status" data-testid="start-warnings"><span class="ww-banner-ico" aria-hidden="true">&#9650;</span>
          <div><h3>{{ w.startWarnings }}</h3><p>{{ w.startWarningsBody }}</p><ul>@for (x of startWarnings(); track $index) { <li>{{ x.message }}</li> }</ul></div></div>
      }
      @if (acknowledged()) {
        <p><span class="ww-chip ww-chip--success">{{ ackedText() }}</span></p>
      } @else if (ackable() && items().length) {
        <div class="ww-actions"><button type="button" class="ww-btn ww-btn--primary" [disabled]="busy()" (click)="acknowledge()">{{ s.ack }}</button></div>
      }
      @if (ackError(); as e) { <p class="ww-error" role="alert">{{ e }}</p> }

      <h3>{{ s.permitsTitle }}</h3>
      @if (!permits().length) { <p class="ww-muted">{{ s.permitsNone }}</p> }
      @else {
        <ul class="ww-sf-list">
          @for (p of permits(); track p.id) {
            <li>{{ permitText(p) }} <span [class]="'ww-chip ' + permitTone(p)">{{ permitState(p) }}</span>
              @if (canPermit() && (p.status === 'current' || p.status === 'expired')) {
                <div class="ww-sf-row"><button type="button" class="ww-btn" (click)="openCancel(p)">{{ cancelLabel(p) }}</button></div>
              }</li>
          }
        </ul>
      }
      <p class="ww-hint">{{ zoneText() }}</p>
      <!-- Run 12 R6 (SAF-64 AC1, AC2): the current safety data sheet of each hazardous part line -->
      <ww-wo-sds [workOrderId]="view().id" />
      @if (canPermit() || (editable() && preStart())) {
        <div class="ww-actions">
          @if (canPermit()) { <button type="button" class="ww-btn" (click)="openPermit()">{{ s.addPermit }}</button> }
          @if (editable() && preStart()) { <button type="button" class="ww-btn" (click)="openItems()">{{ s.edit }}</button> }
        </div>
      }
    </section>

    @switch (dlg()?.kind) {
      @case ('permit') {
        <ww-wo-dialog [heading]="s.addTitle" (dismissed)="close(permitKey)">
          <form class="ww-form" [attr.data-ww-form]="permitKey" (submit)="$event.preventDefault(); savePermit()" novalidate>
            @if (failure(); as f) { <p class="ww-error" role="alert">{{ f }}</p> }
            <div class="ww-field" [class.is-invalid]="!!errors()['permit']"><label for="sf-p">{{ s.permit }} <span class="ww-req">{{ c.req }}</span></label>
              <select class="ww-select" id="sf-p" name="sf-p" (change)="choosePermit($any($event.target).value)" [attr.aria-invalid]="!!errors()['permit']">
                @for (o of permitOptions(); track o.id) { <option [value]="o.id" [selected]="o.id === permitTemplateId()">{{ o.name }}</option> }
              </select>
              @if (errors()['permit']) { <span class="ww-error">{{ errors()['permit'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="!!errors()['number']"><label for="sf-n">{{ s.permitNumber }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input" id="sf-n" name="sf-n" maxlength="100" [value]="number()" (input)="number.set($any($event.target).value)" [attr.aria-invalid]="!!errors()['number']" [attr.aria-describedby]="errors()['number'] ? 'sf-n-e' : null" />
              @if (errors()['number']) { <span class="ww-error" id="sf-n-e">{{ errors()['number'] }}</span> }</div>
            <!-- Run 12 R2d (S17h, SAF-48 AC1): the planner's duration in whole minutes, the template maximum shown; sent only when given -->
            <div class="ww-field" [class.is-invalid]="!!errors()['duration']"><label for="sf-d">{{ pd.duration }} <span class="ww-req">{{ durationRequired() ? pc.req : pc.opt }}</span></label>
              <input class="ww-input" id="sf-d" name="sf-d" type="number" min="1" step="1" [attr.max]="durationMax()" [value]="duration()" (input)="duration.set($any($event.target).value)"
                [attr.aria-invalid]="!!errors()['duration']" [attr.aria-describedby]="durationMax() ? 'sf-d-h' + (errors()['duration'] ? ' sf-d-e' : '') : (errors()['duration'] ? 'sf-d-e' : null)" />
              @if (durationMax(); as m) { <span class="ww-hint" id="sf-d-h">{{ maxText(m) }}</span> }
              @if (errors()['duration']) { <span class="ww-error" id="sf-d-e">{{ errors()['duration'] }}</span> }</div>
            @for (f of permitFields(); track f.key) {
              <div class="ww-field" [class.is-invalid]="!!errors()['f.' + f.key]"><label [for]="'sf-f-' + f.key">{{ f.label }} @if (f.required) {<span class="ww-req">{{ c.req }}</span>}</label>
                @if (f.type === 'choice') {
                  <select class="ww-select" [id]="'sf-f-' + f.key" [name]="'sf-f-' + f.key" [attr.data-ww-permit-field]="f.key" (change)="setField(f.key, $any($event.target).value)" [attr.aria-invalid]="!!errors()['f.' + f.key]" [attr.aria-describedby]="errors()['f.' + f.key] ? 'sf-f-' + f.key + '-e' : null">
                    <option value="" [selected]="!fieldValue(f.key)">{{ s.fieldChoose }}</option>
                    @for (o of f.choices ?? []; track o) { <option [value]="o" [selected]="fieldValue(f.key) === o">{{ o }}</option> }
                  </select>
                } @else {
                  <input class="ww-input" [id]="'sf-f-' + f.key" [name]="'sf-f-' + f.key" [type]="inputType(f.type)" [attr.data-ww-permit-field]="f.key" [attr.maxlength]="f.type === 'text' ? textMax : null" [value]="fieldValue(f.key)" (input)="setField(f.key, $any($event.target).value)" [attr.aria-invalid]="!!errors()['f.' + f.key]" [attr.aria-describedby]="errors()['f.' + f.key] ? 'sf-f-' + f.key + '-e' : null" />
                }
                @if (errors()['f.' + f.key]) { <span class="ww-error" [id]="'sf-f-' + f.key + '-e'">{{ errors()['f.' + f.key] }}</span> }</div>
            }
            <div class="ww-dialog-actions"><button type="button" class="ww-btn" (click)="close(permitKey)">{{ c.cancel }}</button>
              <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.savePermit }}</button></div>
          </form>
        </ww-wo-dialog>
      }
      @case ('cancel') {
        <!-- Run 12 R2d (F525, one permit core): the shared Cancel permit dialog (reason, entries at cancel, child decisions, override reason) -->
        @if (cancelling(); as p) {
          <ww-permit-cancel [permitId]="p.id" [number]="p.permitNumber || p.name" [workOrderId]="view().id" [rowVersion]="p.rowVersion" [versionId]="p.permitTemplateVersionId"
            [zone]="zone()" [formKey]="cancelKey" (cancelled)="permitCancelled(p)" (closed)="close(cancelKey)" />
        }
      }
      @case ('items') {
        <ww-wo-dialog [heading]="s.editTitle" [intro]="s.editNotStarted" (dismissed)="close(itemsKey)">
          <form class="ww-form" [attr.data-ww-form]="itemsKey" (submit)="$event.preventDefault(); saveItems()" novalidate>
            @if (failure(); as f) { <p class="ww-error" role="alert">{{ f }}</p> }
            @for (i of draft(); track $index; let n = $index) {
              <fieldset class="ww-fieldset ww-sf-item"><legend>{{ itemLabel(n) }}</legend>
                @if (fixedKind(i)) { <p><span class="ww-sf-kind">{{ kindLabel(i.kind) }}:</span> {{ i.text }}</p> }
                @else {
                  <div class="ww-field"><label [for]="'sf-k' + n">{{ s.kind }}</label>
                    <select class="ww-select" [id]="'sf-k' + n" [name]="'sf-k' + n" (change)="setItem(n, { kind: $any($event.target).value })">
                      @for (k of editKinds; track k) { <option [value]="k" [selected]="i.kind === k">{{ kindLabel(k) }}</option> }
                    </select></div>
                  <div class="ww-field" [class.is-invalid]="!!errors()['t' + n]"><label [for]="'sf-t' + n">{{ s.text }} <span class="ww-req">{{ c.req }}</span></label>
                    <input class="ww-input" [id]="'sf-t' + n" [name]="'sf-t' + n" maxlength="500" [value]="i.text" (input)="setItem(n, { text: $any($event.target).value })" [attr.aria-invalid]="!!errors()['t' + n]" />
                    @if (errors()['t' + n]) { <span class="ww-error">{{ errors()['t' + n] }}</span> }</div>
                }
                <div class="ww-check"><input type="checkbox" [id]="'sf-q' + n" [name]="'sf-q' + n" [checked]="i.required !== false" (change)="setItem(n, { required: $any($event.target).checked })" /><label [for]="'sf-q' + n">{{ s.requiredItem }}</label></div>
                <button type="button" class="ww-btn" (click)="removeItem(n)">{{ removeLabel(n) }}</button>
              </fieldset>
            }
            <div class="ww-actions"><button type="button" class="ww-btn" (click)="addItem()">{{ s.addItem }}</button></div>
            <div class="ww-dialog-actions"><button type="button" class="ww-btn" (click)="close(itemsKey)">{{ c.cancel }}</button>
              <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.savePanel }}</button></div>
          </form>
        </ww-wo-dialog>
      }
    }
  `,
})
export class WoSafety {
  readonly view = input.required<ExecuteView>();
  /** scr-wom-execute: the person may acknowledge the panel. */
  readonly ackable = input(false);
  /** scr-wom-detail: a planner may change the panel before start. */
  readonly editable = input(false);
  /** Run 12 R1e (SAF-35-AC2): the authorized-employee warnings the start answered (warnings only, never a block). */
  readonly startWarnings = input<StartWarning[]>([]);
  readonly w = saf.woSafety;
  /** Asks the page to read the order again (the panel, permits and gate changed). */
  readonly changed = output<void>();

  readonly s = tec.safety;
  readonly pd = prm.panel;
  readonly pc = prm.common;
  readonly c = tec.common;
  readonly editKinds = EDIT_KINDS;
  readonly permitKey = WOM_PERMIT_FORM;
  readonly cancelKey = WOM_PERMIT_CANCEL_FORM;
  readonly itemsKey = WOM_SAFETY_ITEMS_FORM;
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  private readonly cdr = inject(ChangeDetectorRef);
  private readonly ackAttempt = new CreateAttempt();
  /** Run 12 R5 (SAF-37): New lockout record for this order, with pack_records.create while the order has not ended. */
  readonly lk = saf.lockout;
  readonly lockoutOffered = computed(() => this.session.can('pack_records.create') && !ENDED.includes(this.view().status));

  readonly dlg = signal<Dlg>(null);
  readonly busy = signal(false);
  readonly failure = signal<string | null>(null);
  readonly ackError = signal<string | null>(null);
  readonly errors = signal<Record<string, string>>({});
  readonly permitTemplateId = signal('');
  readonly number = signal('');
  /** Run 12 R2d (S17h): the requested duration in minutes typed into Add permit ('' = not given). */
  readonly duration = signal('');
  readonly draft = signal<SafetyItem[]>([]);
  readonly textMax = PERMIT_TEXT_MAX;
  /** K773: the published version read for the chosen permit, and the values typed into its fields (key -> input value). */
  readonly version = signal<PermitVersion | null>(null);
  readonly values = signal<Record<string, string>>({});
  /** Run 12 R2d: the template maximum of the chosen permit's version (minutes), shown beside the duration. */
  readonly durationMax = computed(() => {
    const v = this.version();
    return v && v.templateId === this.permitTemplateId() ? (v.max ?? null) : null;
  });
  /** Run 17 R2 (F1923): the chosen version requires a duration (the server refuses the permit without one), so the marker says Required. */
  readonly durationRequired = computed(() => {
    const v = this.version();
    return !!v && v.templateId === this.permitTemplateId() && !!v.durationRequired;
  });
  readonly cancelling = computed(() => {
    const d = this.dlg();
    return d?.kind === 'cancel' ? d.permit : null;
  });
  maxText = (m: number) => fmt(this.pd.durationHint, { max: m });
  readonly permitFields = computed(() => {
    const v = this.version();
    return v && v.templateId === this.permitTemplateId() ? v.fields : [];
  });

  readonly items = computed(() => this.view().safety?.items ?? []);
  readonly permits = computed(() => this.view().safety?.permits ?? []);
  readonly acknowledged = computed(() => !!this.view().safety?.acknowledged);
  readonly preStart = computed(() => PRE_START.includes(this.view().status));
  readonly canPermit = computed(() => !ENDED.includes(this.view().status) && (this.session.can('work_orders.execute') || this.session.can('work_orders.edit')));
  readonly zone = computed(() => this.view().siteTimeZone || 'UTC');
  readonly permitOptions = computed(() => {
    const seen = new Set<string>();
    const out: { id: string; name: string }[] = [];
    for (const i of this.items()) {
      if (i.kind !== 'permit' || !i.permitTemplateId || seen.has(i.permitTemplateId)) continue;
      seen.add(i.permitTemplateId);
      out.push({ id: i.permitTemplateId, name: i.text });
    }
    for (const t of this.templates()) if (!seen.has(t.id)) { seen.add(t.id); out.push(t); }
    return out;
  });
  private readonly templates = signal<{ id: string; name: string }[]>([]);

  kindLabel = (k: string) => this.s.kinds[k] ?? k;
  revision = (i: SafetyItem) => fmt(this.s.revision, { rev: i.documentRevisionLabel ?? '' });
  /** Run 12 R1e (SAF-20, SAF-22): "Procedure revision N, effective D" (pinned or in force), or the note that acknowledgment pins it. */
  procedureLine = (i: SafetyItem) =>
    i.revisionNo ? fmt(this.w.procedure, { n: i.revisionNo, date: i.effectiveDate ?? this.w.notEffective }) : this.w.procedureUnpinned;
  zoneText = () => fmt(this.s.zoneHint, { zone: this.zone() });
  itemLabel = (n: number) => fmt(this.s.itemLabel, { n: n + 1 });
  removeLabel = (n: number) => fmt(this.s.removeItem, { n: n + 1 });
  cancelLabel = (p: WorkOrderPermit) => fmt(this.s.cancelPermit, { number: p.permitNumber ?? '' });
  fixedKind = (i: SafetyItem) => i.kind === 'permit' || i.kind === 'loto';
  inputType = (type: string) => INPUT_TYPES[type] ?? 'text';
  fieldValue = (key: string) => this.values()[key] ?? '';
  setField = (key: string, value: string) => this.values.set({ ...this.values(), [key]: value });

  ackedText(): string {
    const sf = this.view().safety;
    return fmt(this.s.acked, { name: sf?.acknowledgedByName ?? sf?.acknowledgedBy ?? '', time: siteTime(sf?.acknowledgedAt, this.zone()) });
  }

  permitText(p: WorkOrderPermit): string {
    const name = p.name ?? this.items().find((i) => i.permitTemplateId === p.permitTemplateId)?.text ?? '';
    return fmt(this.s.permitFor, { name, number: p.permitNumber || this.s.permitNoNumber, time: siteTime(p.expiresAt, this.zone()) });
  }

  permitState(p: WorkOrderPermit): string {
    if (p.status === 'cancelled') return this.s.cancelled;
    if (p.status === 'expired') return this.s.expired;
    return permitCurrent(p) ? this.s.current : this.s.notCurrent;
  }

  permitTone(p: WorkOrderPermit): string {
    return p.status === 'current' && permitCurrent(p) ? 'ww-chip--success' : p.status === 'cancelled' ? 'ww-chip--neutral' : 'ww-chip--danger';
  }

  // ------------------------------------------------------------------------------------------ acknowledgement

  async acknowledge(): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.ackError.set(null);
    try {
      await this.op.post(`/work-orders/${this.view().id}/safety-ack`, { occurredAt: null }, this.ackAttempt.current());
      this.ackAttempt.reset();
      this.toast.show(this.s.ackSaved);
      this.changed.emit();
    } catch (x) {
      if (!isRetryableFailure(x as { status: number })) this.ackAttempt.reset();
      this.ackError.set(x instanceof ApiError && !isRetryableFailure(x) ? problemDetail(x) || tec.common.refused : tec.common.notSaved);
    } finally {
      this.busy.set(false);
    }
  }

  // ------------------------------------------------------------------------------------------ permits

  openPermit(): void {
    this.errors.set({});
    this.failure.set(null);
    const missing = this.permitOptions().find((o) => !this.permits().some((p) => p.permitTemplateId === o.id && permitCurrent(p)));
    this.permitTemplateId.set((missing ?? this.permitOptions()[0])?.id ?? '');
    this.number.set('');
    this.duration.set('');
    this.values.set({});
    this.version.set(null);
    this.dlg.set({ kind: 'permit' });
    this.cdr.detectChanges();
    void this.loadTemplates();
    if (this.permitTemplateId()) void this.loadVersion(this.permitTemplateId());
  }

  choosePermit(id: string): void {
    this.permitTemplateId.set(id);
    this.values.set({});
    const e = { ...this.errors() };
    for (const k of Object.keys(e)) if (k.startsWith('f.')) delete e[k];
    this.errors.set(e);
    if (id) void this.loadVersion(id);
  }

  /** The permit templates the person may read; the panel's own permits work without them. */
  private async loadTemplates(): Promise<void> {
    try {
      const list = itemsOf<{ id: string; name: string; active?: boolean }>(await this.api.get<unknown>('/checklists/permit-templates'));
      this.templates.set(list.filter((t) => t.active !== false).map((t) => ({ id: t.id, name: t.name })));
      if (!this.permitTemplateId() && this.permitOptions().length) {
        this.permitTemplateId.set(this.permitOptions()[0].id);
        void this.loadVersion(this.permitTemplateId());
      }
    } catch {
      // read-only roles may not list templates
    }
  }

  /** K773: reads the chosen permit's newest published version so its fields show in the dialog (kept only while that permit is still chosen). */
  private async loadVersion(templateId: string): Promise<PermitVersion> {
    const v = await this.publishedVersion(templateId);
    if (this.permitTemplateId() === templateId) {
      this.version.set(v);
      this.cdr.markForCheck();
    }
    return v;
  }

  /** K773: the typed field values of the version as sent (empty ones left out; a number as a number when it reads as one), and their errors. */
  private fieldValues(fields: PermitFieldDef[], e: Record<string, string>): Record<string, unknown> {
    const out: Record<string, unknown> = {};
    for (const f of fields) {
      const raw = this.fieldValue(f.key);
      const value = f.type === 'text' ? raw.trim() : raw;
      if (!value) {
        if (f.required) e['f.' + f.key] = fmt(this.s.fieldRequired, { label: f.label });
        continue;
      }
      if (f.type === 'text' && value.length > PERMIT_TEXT_MAX) e['f.' + f.key] = fmt(this.s.fieldTooLong, { label: f.label, max: PERMIT_TEXT_MAX });
      const n = Number(value);
      out[f.key] = f.type === 'number' && Number.isFinite(n) ? n : value;
    }
    return out;
  }

  async savePermit(): Promise<void> {
    if (this.busy()) return;
    const e: Record<string, string> = {};
    if (!this.permitTemplateId()) e['permit'] = this.s.permitRequired;
    if (!this.number().trim()) e['number'] = this.s.numberRequired;
    const known = this.version();
    const values = known?.templateId === this.permitTemplateId() ? this.fieldValues(known.fields, e) : {};
    const minutes = this.durationValue(e);
    this.errors.set(e);
    if (Object.keys(e).length) return;
    this.busy.set(true);
    this.failure.set(null);
    try {
      // Run 9 Gate 4 H1: a template with a published version takes the versioned body (the server times it by the version); the server
      // never takes the typed issue and expiry times (database clock, the template's validity), so they are not sent. K773: the version is the
      // one whose fields the dialog shows; when it was not read yet it is read now and its fields are checked before anything is sent
      const templateId = this.permitTemplateId();
      let version = known?.templateId === templateId ? known : null;
      let fieldValues = values;
      if (!version) {
        version = await this.loadVersion(templateId);
        const late: Record<string, string> = {};
        fieldValues = this.fieldValues(version.fields, late);
        if (Object.keys(late).length) {
          this.errors.set(late);
          return;
        }
      }
      const body: Record<string, unknown> = { permitTemplateId: templateId, permitNumber: this.number().trim() };
      if (version.id) {
        body['permitTemplateVersionId'] = version.id;
        if (Object.keys(fieldValues).length) body['fieldValues'] = fieldValues;
      }
      if (minutes !== null) body['requestedDurationMinutes'] = minutes;
      await this.api.post(`/work-orders/${this.view().id}/permits`, body);
      const n = this.number().trim();
      this.close(this.permitKey);
      this.toast.show(fmt(this.s.permitAdded, { number: n }));
      this.changed.emit();
    } catch (x) {
      this.failed(x);
    } finally {
      this.busy.set(false);
    }
  }

  /** The newest published version of a permit template with its fields, or id null (none, or the person cannot read the template: the version-less route). */
  private async publishedVersion(templateId: string): Promise<PermitVersion> {
    try {
      const t = await this.api.get<{ versions?: { id: string; state: string; versionNo: number; fieldsSchema?: PermitFieldDef[] | null; maxDurationMinutes?: number | null; durationRequired?: boolean | null }[] }>(`/checklists/permit-templates/${templateId}`);
      const published = (t.versions ?? []).filter((v) => v.state === 'published').sort((a, b) => b.versionNo - a.versionNo)[0];
      // Run 12 R2d: post-sign fields are entries after signing (never typed at Add permit); the version's maximum duration is kept for the hint
      return { templateId, id: published?.id ?? null, fields: published ? (published.fieldsSchema ?? []).filter((f) => !!f?.key && !(f as { postSign?: boolean }).postSign) : [],
        max: published?.maxDurationMinutes ?? null, durationRequired: !!published?.durationRequired };
    } catch {
      return { templateId, id: null, fields: [] };
    }
  }

  /**
   * Run 12 R2d (F525, one permit core): Cancel opens the shared permit cancel dialog, which sends PUT /work-orders/{id}/permits/{permitId} with
   * the reason, the entries at cancel, a decision per open linked child and the override reason (the server delegates to PermitService).
   */
  openCancel(p: WorkOrderPermit): void {
    this.errors.set({});
    this.failure.set(null);
    this.dlg.set({ kind: 'cancel', permit: p });
    this.cdr.detectChanges();
  }

  permitCancelled(p: WorkOrderPermit): void {
    this.dirty.clear(this.cancelKey);
    this.dlg.set(null);
    this.toast.show(fmt(this.s.permitCancelled, { number: p.permitNumber ?? '' }));
    this.changed.emit();
  }

  /** Run 12 R2d (S17h): the typed duration as whole minutes within the template maximum, null when not given; a wrong value sets its error. */
  private durationValue(e: Record<string, string>): number | null {
    const raw = this.duration().trim();
    if (!raw) return null;
    const n = Number(raw);
    const max = this.durationMax();
    if (!Number.isInteger(n) || n < 1 || (max !== null && n > max)) e['duration'] = fmt(this.pd.durationRange, { max: max ?? '' });
    return n;
  }

  // ------------------------------------------------------------------------------------------ planner edit (before start)

  openItems(): void {
    this.errors.set({});
    this.failure.set(null);
    this.draft.set(this.items().map((i) => ({ ...i })));
    this.dlg.set({ kind: 'items' });
    this.cdr.detectChanges();
  }

  setItem(n: number, patch: Partial<SafetyItem>): void {
    this.draft.set(this.draft().map((i, k) => (k === n ? { ...i, ...patch } : i)));
  }

  addItem(): void {
    this.draft.set([...this.draft(), { kind: 'hazard', text: '', required: true, ppeValueId: null, permitTemplateId: null, documentRevisionId: null }]);
  }

  removeItem(n: number): void {
    this.draft.set(this.draft().filter((_, k) => k !== n));
  }

  async saveItems(): Promise<void> {
    if (this.busy()) return;
    const e: Record<string, string> = {};
    this.draft().forEach((i, n) => { if (!i.text.trim()) e['t' + n] = fmt(this.s.itemText, { n: n + 1 }); });
    this.errors.set(e);
    if (Object.keys(e).length) return;
    this.busy.set(true);
    this.failure.set(null);
    try {
      const items = this.draft().map((i) => ({
        id: i.id ?? null, kind: i.kind, text: i.text.trim(), required: i.required !== false, ppeValueId: i.ppeValueId ?? null,
        permitTemplateId: i.permitTemplateId ?? null, documentRevisionId: i.documentRevisionId ?? null,
      }));
      await this.api.put(`/work-orders/${this.view().id}/safety-items`, { items, rowVersion: this.view().rowVersion });
      this.close(this.itemsKey);
      this.toast.show(this.s.panelSaved);
      this.changed.emit();
    } catch (x) {
      this.failed(x);
    } finally {
      this.busy.set(false);
    }
  }

  // ------------------------------------------------------------------------------------------ shared

  close(key: string): void {
    this.dirty.clear(key);
    this.dlg.set(null);
  }

  private failed(x: unknown): void {
    if (!(x instanceof ApiError)) throw x;
    const fields = x.fieldErrors();
    const mapped: Record<string, string> = {};
    if (fields['permitNumber']) mapped['number'] = fields['permitNumber'];
    if (fields['reason']) mapped['reason'] = fields['reason'];
    // Run 12 R2d (S17h): the duration's refusal shows under the duration input
    if (fields['requestedDurationMinutes']) mapped['duration'] = fields['requestedDurationMinutes'];
    const coded = x.body as { code?: unknown; detail?: unknown } | null;
    if (coded?.code === 'permit_duration_exceeds_template' && typeof coded.detail === 'string') mapped['duration'] = coded.detail;
    // K773: a field of the permit's version ("fieldValues.<key>") shows under its own input
    for (const [k, v] of Object.entries(fields)) if (k.startsWith('fieldValues.')) mapped['f.' + k.slice('fieldValues.'.length)] = v;
    if (Object.keys(mapped).length) this.errors.set(mapped);
    // the Issued and Expires inputs are gone (K773): the server's expiry or issue message is the dialog's message
    const timeMessage = fields['expiresAt'] ?? fields['issuedAt'];
    this.failure.set(isRetryableFailure(x) ? tec.common.notSaved : timeMessage || problemDetail(x) || (x.status === 403 ? tec.common.denied : tec.common.refused));
  }
}
