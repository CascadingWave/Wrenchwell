import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { s6 } from '../../core/strings/safety-r6';
import { prm } from '../../core/strings/prm';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { StatusBadge, Tone } from '../../shell/table/status-badge';
import { ExactPipe, FriendlyPipe } from '../../shell/when';
import { keepsOperation, messageOf, operationId, refusal } from '../pack-records/pack-models';
import { signingRefusalText } from '../regulated-records/rr-models'; // Run 15 R3 (REC-33)
import { Person, readPeople } from '../safety/safety-models';
import { WoDialog } from '../work-orders/dialog';
import { siteTime } from '../work-orders/models';
import { SigDialog, SignatureFactors } from '../work-orders/sig-dialog';
import { PermitCancelDialog } from './permit-cancel';
import { PermitFields } from './permit-fields';
import { PermitNav } from './permit-nav';
import {
  PermitDetail, PermitEntry, PermitSlotState, TESTER_MAX, entryText, fieldValueErrors, formText, namedFields, wireValue, zoneOf,
} from './permit-models';

const FIELDS_FORM = 'prm-fields';
const ENTRY_FORM = 'prm-entry';
const STATUS_TONES: Record<string, Tone> = { pending: 'info', current: 'success', expired: 'danger', cancelled: 'neutral' };
type Dialog = { kind: 'entry' } | { kind: 'sign'; slot: PermitSlotState } | { kind: 'cancel' } | null;

/**
 * Run 12 R2d (SAF-47, SAF-48, SAF-50, SAF-51; spec R2 section 6): scr-prm-detail (/permits/:id, work_orders.view). The permit's fields - edited
 * while it is pending and no slot is signed (a draft saves with gaps, PUT /permits/{id}), read only after; the duration in minutes with the
 * template maximum (pending only); the entries after signing (post_sign fields, Add entry with the tester's label, POST entries with a client
 * operation id, append-only); the signer slots with Sign (the existing signing ceremony, scr-sig-dialog collecting the factors; a 422
 * permit_field_required marks EVERY empty field the server names under its own input); the links and the permits that depend on this one;
 * Cancel permit (the shared dialog) and Print. Every refusal keeps the entries; a success banner is cleared by the next change.
 */
@Component({
  selector: 'ww-permit-detail',
  imports: [RouterLink, StateBanner, StatusBadge, FriendlyPipe, ExactPipe, WoDialog, SigDialog, PermitFields, PermitCancelDialog, PermitNav],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.pd-actions{display:flex;flex-wrap:wrap;gap:var(--ww-s2);align-items:flex-start}.pd-meta{overflow-wrap:anywhere}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/permits">{{ c.crumb }}</a></li><li aria-current="page">{{ title() }}</li></ol></nav>
    @if (loadError(); as e) {
      @if (e.kind === 'not-found') { <div class="ww-empty"><h1>{{ d.notFound }}</h1><p>{{ d.notFoundBody }}</p><a class="ww-btn" routerLink="/permits">{{ d.back }}</a></div> }
      @else { <ww-state [error]="e" [what]="d.what" (retry)="load()" /> }
    } @else if (view(); as v) {
      <div class="ww-pagehead">
        <div><h1 id="page-h" tabindex="-1">{{ title() }}</h1>
          <p class="ww-sub"><ww-status-badge [label]="statusLabel(v.status)" [tone]="tone(v.status)" />@if (v.versionNo) { {{ versionLine(v) }} }</p></div>
        <div class="pd-actions">
          <a class="ww-btn" [routerLink]="['/permits', v.id, 'print']">{{ d.print }}</a>
          <!-- Run 12 R6 (SAF-69, F531): the permit's audit packet (records.export at its site and reports.export; the server decides the site) -->
          @if (canPacket) { <a class="ww-btn" routerLink="/reports/packets" [queryParams]="{ record: 'permit:' + v.id, label: v.permitNumber || v.name }">{{ packetLabel }}</a> }
          @if (cancellable()) { <button type="button" class="ww-btn" (click)="open({ kind: 'cancel' })">{{ d.cancelPermit }}</button> }
        </div>
      </div>
      <ww-permit-nav />
      @if (done(); as m) { <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ m }}</p></div> }
      @if (v.hardStop) { <p class="ww-hint">{{ d.hardStop }}</p> }
      <dl class="ww-kv pd-meta">
        <dt>{{ d.issued }}</dt><dd>{{ at(v.issuedAt) }}</dd><dt>{{ d.expires }}</dt><dd>{{ at(v.expiresAt) }}</dd>
        @if (v.cancelledAt) { <dt>{{ d.cancelledAt }}</dt><dd>{{ at(v.cancelledAt) }}</dd><dt>{{ d.cancelReason }}</dt><dd>{{ v.cancelReason ?? c.dash }}</dd> }
        @if (v.workOrderId) { <dt>{{ d.workOrder }}</dt><dd><a class="ww-rec" [routerLink]="['/work-orders', v.workOrderId]">{{ d.workOrder }}</a></dd> }
      </dl>
      <p class="ww-hint">{{ zoneLine() }}</p>

      <section class="ww-card" aria-labelledby="pd-f-h"><h2 id="pd-f-h">{{ d.fields }}</h2>
        @if (signError(); as m) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h3>{{ d.fixFields }}</h3><p>{{ m }}</p></div></div> }
        @if (saveError(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ f }}</p>
          @if (conflict()) { <p><button type="button" class="ww-btn ww-btn-sm" (click)="load()">{{ c.reload }}</button></p> }</div></div> }
        @if (!editable()) { <p class="ww-hint">{{ d.fieldsReadOnly }}</p> }
        <form [attr.data-ww-form]="fieldsForm" class="ww-form" (submit)="$event.preventDefault(); save()" novalidate>
          <ww-permit-fields prefix="pd-f-" [fields]="headerFields()" [values]="values()" [errors]="err()" [readonly]="!editable()" [people]="people()" (changed)="setValue($event)" />
          @if (v.status === 'pending' && editable()) {
            <div class="ww-field" [class.is-invalid]="!!err()['duration']"><label for="pd-duration">{{ d.duration }}</label>
              <input class="ww-input" id="pd-duration" name="requestedDurationMinutes" type="number" min="1" [attr.max]="v.maxDurationMinutes" step="1" [value]="duration()"
                aria-describedby="pd-duration-h" [attr.aria-invalid]="err()['duration'] ? 'true' : 'false'" (input)="duration.set($any($event.target).value); done.set(null)" />
              <span class="ww-hint" id="pd-duration-h">{{ maxLine(v) }}</span>
              @if (err()['duration']) { <span class="ww-error" id="pd-duration-e">{{ err()['duration'] }}</span> }</div>
          } @else if (v.requestedDurationMinutes) { <p>{{ durationLine(v) }}</p> }
          @if (editable()) { <div class="ww-formfoot"><button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ busy() ? c.saving : d.save }}</button></div> }
        </form>
      </section>

      @if (postSign().length) {
        <section class="ww-card" aria-labelledby="pd-e-h"><h2 id="pd-e-h">{{ d.entries }}</h2>
          @if (entries().length) {
            <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ d.entriesCaption }}</caption>
              <thead><tr><th scope="col">{{ d.entryField }}</th><th scope="col">{{ d.entryValue }}</th><th scope="col">{{ d.tester }}</th><th scope="col">{{ d.enteredBy }}</th><th scope="col">{{ d.enteredAt }}</th></tr></thead>
              <tbody>@for (e of entries(); track e.id) {
                <tr><td>{{ fieldLabel(e.fieldKey) }} #{{ e.entrySeq }}</td><td>{{ valueText(e) }}</td><td>{{ e.testerLabel ?? c.dash }}</td><td>{{ e.enteredByName ?? c.dash }}</td>
                  <td>@if (e.enteredAt) { <time [attr.datetime]="e.enteredAt" [title]="e.enteredAt | exact">{{ at(e.enteredAt) }}</time> } @else { {{ c.dash }} }</td></tr>
              }</tbody></table></div>
          } @else { <p class="ww-muted">{{ d.entriesNone }}</p> }
          @if (canEntry()) { <div class="ww-actions"><button type="button" class="ww-btn" (click)="openEntry()">{{ d.addEntry }}</button></div> }
        </section>
      }

      <section class="ww-card" aria-labelledby="pd-s-h"><h2 id="pd-s-h">{{ d.slots }}</h2>
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ d.slotsCaption }}</caption>
          <thead><tr><th scope="col">{{ d.slot }}</th><th scope="col">{{ d.meaning }}</th><th scope="col">{{ d.role }}</th><th scope="col">{{ d.signer }}</th><th scope="col">{{ d.signedAt }}</th>
            <th scope="col"><span class="ww-sr">{{ d.sign }}</span></th></tr></thead>
          <tbody>@for (sl of v.slots; track sl.slotNo) {
            <tr><td>{{ sl.slotNo }}@if (sl.required) { <span class="ww-hint"> ({{ d.required }})</span> }</td><td>{{ sl.meaning }}</td><td>{{ sl.signerRole ?? c.dash }}</td>
              <td>{{ sl.signedByName ?? d.notSigned }}</td><td>{{ sl.signedAt ? at(sl.signedAt) : c.dash }}</td>
              <td>@if (signable(sl)) { <button type="button" class="ww-btn ww-btn-sm ww-btn--primary" [attr.aria-label]="signName(sl)" (click)="open({ kind: 'sign', slot: sl })">{{ d.sign }}</button> }</td></tr>
          }</tbody></table></div>
      </section>

      <section class="ww-card" aria-labelledby="pd-l-h"><h2 id="pd-l-h">{{ d.links }}</h2>
        @if (v.links.length) {
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ d.linksCaption }}</caption>
            <thead><tr><th scope="col">{{ d.linkKind }}</th><th scope="col">{{ d.target }}</th><th scope="col">{{ d.since }}</th><th scope="col">{{ d.ended }}</th></tr></thead>
            <tbody>@for (l of v.links; track l.id) {
              <tr><td>{{ l.linkKind }}</td>
                <td>@if (l.targetKind === 'permit') { <a class="ww-rec" [routerLink]="['/permits', l.targetId]">{{ l.targetKind }}</a> }
                  @else if (l.targetKind === 'work_order') { <a class="ww-rec" [routerLink]="['/work-orders', l.targetId]">{{ l.targetKind }}</a> } @else { {{ l.targetKind }} }</td>
                <td><time [attr.datetime]="l.createdAt" [title]="l.createdAt | exact">{{ l.createdAt | friendly }}</time></td><td>{{ l.endedAt ? at(l.endedAt) : c.dash }}</td></tr>
            }</tbody></table></div>
        } @else { <p class="ww-muted">{{ d.linksNone }}</p> }
        <h3>{{ d.children }}</h3>
        @if (v.children?.length) {
          <ul data-testid="prm-detail-children">@for (ch of v.children; track ch.permitId) {
            <li><a class="ww-rec" [routerLink]="['/permits', ch.permitId]">{{ ch.permitNumber || ch.name }}</a> {{ ch.name }} - {{ statusLabel(ch.status) }}</li>
          }</ul>
        } @else { <p class="ww-muted">{{ d.childrenNone }}</p> }
      </section>

      @switch (dialog()?.kind) {
        @case ('entry') {
          <ww-wo-dialog [heading]="d.addEntryTitle" (dismissed)="close(entryForm)">
            <form [attr.data-ww-form]="entryForm" class="ww-form" (submit)="$event.preventDefault(); addEntry(v)" novalidate>
              @if (dialogError(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ f }}</p></div> }
              <div class="ww-field" [class.is-invalid]="!!dErr()['fieldKey']"><label for="pe-field">{{ d.entryField }} <span class="ww-req">{{ c.req }}</span></label>
                <select class="ww-select" id="pe-field" name="fieldKey" [attr.aria-invalid]="dErr()['fieldKey'] ? 'true' : 'false'" [attr.aria-describedby]="dErr()['fieldKey'] ? 'pe-field-e' : null"
                  (change)="entryKey.set($any($event.target).value); entryValue.set('')">
                  @for (f of postSign(); track f.key) { <option [value]="f.key" [selected]="entryKey() === f.key">{{ f.label }}</option> }
                </select>@if (dErr()['fieldKey']) { <span class="ww-error" id="pe-field-e">{{ dErr()['fieldKey'] }}</span> }</div>
              @if (entryField(); as ef) {
                <ww-permit-fields prefix="pe-v-" [fields]="[ef]" [values]="entryValues()" [errors]="entryErrors()" [people]="people()" (changed)="entryValue.set($event.value)" />
              }
              <div class="ww-field" [class.is-invalid]="!!dErr()['testerLabel']"><label for="pe-tester">{{ d.testerLabel }} <span class="ww-req">{{ c.opt }}</span></label>
                <input class="ww-input" id="pe-tester" name="testerLabel" [attr.maxlength]="testerMax" [value]="tester()" aria-describedby="pe-tester-h" [attr.aria-invalid]="dErr()['testerLabel'] ? 'true' : 'false'"
                  (input)="tester.set($any($event.target).value)" /><span class="ww-hint" id="pe-tester-h">{{ d.testerHint }}</span>
                @if (dErr()['testerLabel']) { <span class="ww-error">{{ dErr()['testerLabel'] }}</span> }</div>
              <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="close(entryForm)">{{ c.cancel }}</button>
                <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ d.addEntry }}</button></div>
            </form>
          </ww-wo-dialog>
        }
        @case ('sign') {
          @if (signing(); as sl) {
            <ww-sig-dialog subjectType="work_order_permit" [subjectId]="v.id" [meaning]="sl.meaning" [what]="signWhat(sl)" [zone]="zone()" [collect]="true" [slotNo]="sl.slotNo"
              (collected)="sign(v, sl, $event)" (closed)="dialog.set(null)" />
          }
        }
        @case ('cancel') {
          <ww-permit-cancel [permitId]="v.id" [number]="v.permitNumber || v.name" [versionId]="v.permitTemplateVersionId" [zone]="zone()" [people]="people()"
            (cancelled)="cancelled(v)" (closed)="dialog.set(null)" />
        }
      }
    } @else { <div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class PermitDetailPage implements OnInit {
  readonly d = prm.detail;
  readonly c = prm.common;
  readonly fieldsForm = FIELDS_FORM;
  readonly entryForm = ENTRY_FORM;
  readonly testerMax = TESTER_MAX;
  readonly session = inject(Session);
  readonly canPacket = this.session.can('records.export') && this.session.can('reports.export');
  readonly packetLabel = s6.packet.request;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly destroyRef = inject(DestroyRef);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  readonly canEdit = this.session.can('work_orders.execute') || this.session.can('work_orders.edit');
  readonly canSign = this.session.can('work_orders.sign');
  readonly canExecute = this.session.can('work_orders.execute');
  private id = '';
  private op = operationId();

  readonly view = signal<PermitDetail | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly people = signal<Person[]>([]);
  readonly values = signal<Record<string, string>>({});
  readonly duration = signal('');
  readonly err = signal<Record<string, string>>({});
  readonly saveError = signal<string | null>(null);
  readonly signError = signal<string | null>(null);
  readonly conflict = signal(false);
  readonly done = signal<string | null>(null);
  readonly busy = signal(false);
  readonly dialog = signal<Dialog>(null);
  readonly dialogError = signal<string | null>(null);
  readonly dErr = signal<Record<string, string>>({});
  readonly entryKey = signal('');
  readonly entryValue = signal('');
  readonly tester = signal('');

  readonly zone = computed(() => zoneOf(this.session, this.view()?.siteId));
  readonly title = computed(() => {
    const v = this.view();
    return v ? (v.permitNumber ? `${v.name} ${v.permitNumber}` : v.name) : '';
  });
  /** The fields entered before signing (post_sign fields are entries after signing). */
  readonly headerFields = computed(() => (this.view()?.fieldsSchema ?? []).filter((f) => !!f?.key && !f.postSign));
  readonly postSign = computed(() => (this.view()?.fieldsSchema ?? []).filter((f) => !!f?.key && !!f.postSign));
  readonly entries = computed(() => this.view()?.entries ?? []);
  readonly anySigned = computed(() => (this.view()?.slots ?? []).some((s) => !!s.signedAt || !!s.signatureId));
  /** Fields change while the permit is pending and no slot is signed (the server freezes them at the first signature). */
  readonly editable = computed(() => this.canEdit && this.view()?.status === 'pending' && !this.anySigned());
  readonly cancellable = computed(() => ['pending', 'current', 'expired'].includes(this.view()?.status ?? ''));
  readonly canEntry = computed(() => this.canExecute && this.view()?.status === 'current');
  readonly signing = computed(() => {
    const d = this.dialog();
    return d?.kind === 'sign' ? d.slot : null;
  });
  readonly entryField = computed(() => this.postSign().find((f) => f.key === this.entryKey()) ?? null);
  readonly entryValues = computed(() => ({ [this.entryKey()]: this.entryValue() }));
  readonly entryErrors = computed(() => (this.dErr()['value'] ? { [this.entryKey()]: this.dErr()['value'] } : {}));

  statusLabel = (st: string) => prm.statuses[st] ?? st;
  tone = (st: string): Tone => STATUS_TONES[st] ?? 'neutral';
  at = (iso: string | null | undefined) => (iso ? siteTime(iso, this.zone()) : this.c.dash);
  zoneLine = () => fmt(this.c.zoneNote, { zone: this.zone() });
  versionLine = (v: PermitDetail) => ' ' + fmt(this.d.version, { n: v.versionNo ?? '' });
  maxLine = (v: PermitDetail) => fmt(this.d.durationMax, { max: v.maxDurationMinutes ?? '' });
  durationLine = (v: PermitDetail) => fmt(this.d.durationLine, { n: v.requestedDurationMinutes ?? '' });
  fieldLabel = (key: string) => this.view()?.fieldsSchema.find((f) => f.key === key)?.label ?? key;
  signName = (sl: PermitSlotState) => fmt(this.d.signName, { n: sl.slotNo, meaning: sl.meaning });
  signWhat = (sl: PermitSlotState) => fmt(this.d.signWhat, { n: sl.slotNo });
  signable = (sl: PermitSlotState) => this.canSign && !sl.signedAt && !sl.signatureId && ['pending', 'current'].includes(this.view()?.status ?? '');

  /** The text of an entry value: a person by name, a datetime in the site's time. */
  valueText(e: PermitEntry): string {
    const f = this.view()?.fieldsSchema.find((x) => x.key === e.fieldKey);
    if (f?.type === 'person') return this.people().find((p) => p.id === e.value)?.name ?? entryText(e.value);
    if (f?.type === 'datetime' && typeof e.value === 'string') return siteTime(e.value, this.zone());
    return entryText(e.value);
  }

  ngOnInit(): void {
    const sub = this.route.paramMap.subscribe((pm) => {
      this.id = pm.get('id') ?? '';
      this.view.set(null);
      void this.load();
    });
    this.destroyRef.onDestroy(() => sub.unsubscribe());
    void readPeople(this.api).then((list) => this.people.set(list));
  }

  async load(): Promise<void> {
    const id = this.id;
    this.loadError.set(null);
    this.saveError.set(null);
    this.conflict.set(false);
    try {
      const v = await this.api.get<PermitDetail>(`/permits/${id}`);
      if (id !== this.id) return;
      this.show(v);
    } catch (e) {
      if (id === this.id) this.loadError.set(e as ApiError);
    }
  }

  private show(v: PermitDetail): void {
    this.view.set(v);
    const zone = zoneOf(this.session, v.siteId);
    const vals: Record<string, string> = {};
    for (const f of v.fieldsSchema ?? []) if (f?.key && !f.postSign) vals[f.key] = formText(f, v.fieldValues?.[f.key], zone);
    this.values.set(vals);
    this.duration.set(v.requestedDurationMinutes ? String(v.requestedDurationMinutes) : '');
    this.err.set({});
  }

  setValue(e: { key: string; value: string }): void {
    this.values.set({ ...this.values(), [e.key]: e.value });
    this.done.set(null);
  }

  /** PUT /permits/{id}: the draft's values (empty ones left out: a draft saves with gaps) and, while pending, the duration. */
  async save(): Promise<void> {
    const v = this.view();
    if (!v || this.busy()) return;
    const e: Record<string, string> = {};
    const raw = this.duration().trim();
    const minutes = raw ? Number(raw) : null;
    const max = v.maxDurationMinutes ?? null;
    if (minutes !== null && (!Number.isInteger(minutes) || minutes < 1 || (max !== null && minutes > max))) e['duration'] = fmt(prm.create.durationRange, { max: max ?? '' });
    this.err.set(e);
    if (Object.keys(e).length) return;
    const fieldValues: Record<string, unknown> = {};
    for (const f of this.headerFields()) {
      const w = wireValue(f, this.values()[f.key] ?? '', this.zone());
      if (w !== null) fieldValues[f.key] = w;
    }
    this.busy.set(true);
    this.saveError.set(null);
    this.signError.set(null);
    this.conflict.set(false);
    this.done.set(null);
    try {
      const body: Record<string, unknown> = { fieldValues, rowVersion: v.rowVersion };
      if (v.status === 'pending' && minutes !== null) body['requestedDurationMinutes'] = minutes;
      const next = await this.api.put<PermitDetail>(`/permits/${v.id}`, body);
      this.dirty.clear(FIELDS_FORM);
      const gaps = this.headerFields().some((f) => f.required && !(f.key in fieldValues));
      const m = gaps ? this.d.savedGaps : this.d.saved;
      this.done.set(m);
      this.toast.show(m);
      if (next && typeof next === 'object' && 'fieldsSchema' in next) this.show(next);
      else await this.load();
    } catch (x) {
      const ex = x as ApiError;
      this.conflict.set(ex.status === 409 && refusal(x).code !== 'permit_signed_fields_frozen' && refusal(x).code !== 'permit_duration_fixed');
      const fe = fieldValueErrors(x);
      if (ex instanceof ApiError && ex.fieldErrors()['requestedDurationMinutes']) fe['duration'] = ex.fieldErrors()['requestedDurationMinutes'];
      if (refusal(x).code === 'permit_duration_exceeds_template') fe['duration'] = refusal(x).detail ?? this.maxLine(v);
      this.err.set(fe);
      this.saveError.set(keepsOperation(x) ? this.c.notSaved : messageOf(x, ex.status === 409 ? this.d.conflict : this.c.failed));
    } finally {
      this.busy.set(false);
    }
  }

  open(d: Dialog): void {
    this.dialogError.set(null);
    this.dErr.set({});
    this.op = operationId();
    this.done.set(null);
    this.dialog.set(d);
  }

  openEntry(): void {
    this.entryKey.set(this.postSign()[0]?.key ?? '');
    this.entryValue.set('');
    this.tester.set('');
    this.open({ kind: 'entry' });
  }

  close(key: string): void {
    this.dirty.clear(key);
    this.dialog.set(null);
  }

  /** POST /permits/{id}/entries (append-only; a client operation id, kept for a retry after a lost answer). */
  async addEntry(v: PermitDetail): Promise<void> {
    const f = this.entryField();
    const e: Record<string, string> = {};
    const tester = this.tester().trim();
    if (!f) e['fieldKey'] = this.d.valueRequired;
    const value = f ? wireValue(f, this.entryValue(), this.zone()) : null;
    if (f && value === null) e['value'] = this.d.valueRequired;
    if (tester.length > TESTER_MAX) e['testerLabel'] = this.d.testerMax;
    this.dErr.set(e);
    if (Object.keys(e).length || !f || this.busy()) return;
    this.busy.set(true);
    this.dialogError.set(null);
    try {
      await this.api.post(`/permits/${v.id}/entries`, { fieldKey: f.key, value, testerLabel: tester || null, occurredAt: null }, { 'X-Client-Operation-Id': this.op });
      this.op = operationId();
      this.dirty.clear(ENTRY_FORM);
      this.dialog.set(null);
      this.done.set(this.d.entryAdded);
      this.toast.show(this.d.entryAdded);
      await this.load();
    } catch (x) {
      if (!keepsOperation(x)) this.op = operationId();
      const fe: Record<string, string> = {};
      if (x instanceof ApiError) {
        const all = x.fieldErrors();
        for (const k of ['fieldKey', 'value', 'testerLabel']) if (all[k]) fe[k] = all[k];
      }
      const r = refusal(x);
      if ((r.code === 'permit_field_invalid' || r.code === 'permit_person_role_missing') && r.detail) fe[r.code === 'permit_field_invalid' ? 'fieldKey' : 'value'] = r.detail;
      this.dErr.set(fe);
      this.dialogError.set(keepsOperation(x) ? this.c.notSaved : messageOf(x, this.c.failed));
    } finally {
      this.busy.set(false);
    }
  }

  /**
   * POST /permits/{id}/slots/{n}/sign with the factors the ceremony collected (never kept). A 422 permit_field_required names every empty
   * field: each is marked under its own input and the banner says to complete them; the factors are asked again on the next Sign.
   */
  async sign(v: PermitDetail, sl: PermitSlotState, f: SignatureFactors): Promise<void> {
    this.dialog.set(null);
    if (this.busy()) return;
    this.busy.set(true);
    this.signError.set(null);
    this.saveError.set(null);
    this.done.set(null);
    try {
      await this.api.post(`/permits/${v.id}/slots/${sl.slotNo}/sign`,
        { password: f.credential ?? f.pin, secondFactorCode: f.secondFactor, rowVersion: v.rowVersion }, { 'X-Client-Operation-Id': this.op });
      this.op = operationId();
      const m = fmt(this.d.signed, { n: sl.slotNo });
      this.done.set(m);
      this.toast.show(m);
      await this.load();
    } catch (x) {
      if (!keepsOperation(x)) this.op = operationId();
      const missing = namedFields(x, ['permit_field_required']);
      if (missing.length) {
        const fe: Record<string, string> = {};
        for (const m of missing) fe[m.key] = this.d.neededToSign;
        this.err.set(fe);
        this.signError.set(messageOf(x, this.d.fixFields));
      } else {
        this.saveError.set(keepsOperation(x) ? this.c.notSaved : (signingRefusalText(x) ?? messageOf(x, this.c.failed)));
      }
    } finally {
      this.busy.set(false);
    }
  }

  async cancelled(v: PermitDetail): Promise<void> {
    this.dialog.set(null);
    const m = fmt(this.d.cancelled, { number: v.permitNumber || v.name });
    this.toast.show(m);
    await this.load();
    this.done.set(m);
  }
}

