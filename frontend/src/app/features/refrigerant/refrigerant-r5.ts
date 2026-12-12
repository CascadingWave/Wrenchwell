import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input, output, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { ref, refR5 } from '../../core/strings/refrigerant';
import { DirtyTracker } from '../../shell/dirty';
import { StateBanner } from '../../shell/ui';
import { uuidv7 } from '../assets/models';
import { WoDialog } from '../work-orders/dialog';
import { RefrigerantNav } from './refrigerant-pages';
import { itemsOf } from './refrigerant-models';

// Run 14 R5 (REF-48 to REF-58; spec R5 section 6): the thin R5 screens, one lazy chunk. They show the API's reading only: every rule (the band
// suggestion, the window, the refusals) is decided by the server; a refusal is shown in words with its code. Writes carry a client operation id.

export interface Opt { code: string; label: string; locatesLeak?: boolean | null }
export interface R5Options { siteId: string; methods: Opt[]; partCategories: Opt[]; triggerKinds: Opt[]; closeReasons: Opt[]; noticeKinds: Opt[]; channels: Opt[] }
export interface Period { from: string; to: string; resultCount: number; states: string[]; text: string }
export interface Schedule {
  state: string; band: string | null; suggestedBand: string | null; startRecordId: string | null; followUpTestDate: string | null; instanceId: string | null; nextDue: string | null;
  overdue: boolean; lastInspection: string | null; mothballed: boolean; text: string; window: { start: string; end: string; periods: Period[] } | null;
  releaseBlockers: { code: string; runIds: string[]; text: string }[]; dueState: string | null;
}
interface PackRecordView { id: string; recordVersion: number; status: string; siteId?: string; assetId?: string | null; fields?: Record<string, unknown>; title?: string }

const op = () => ({ 'X-Client-Operation-Id': uuidv7() });
const today = () => new Intl.DateTimeFormat('en-CA', { timeZone: 'America/Chicago', year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date());

/** The refusal of the server in words: its detail, its code and the fields it names. */
export function refusalText(x: unknown): string {
  const e = x as ApiError;
  const body = (e?.body ?? {}) as Record<string, unknown>;
  const fields = Array.isArray(body['fields']) ? (body['fields'] as string[]).join(', ') : typeof body['field'] === 'string' ? (body['field'] as string) : '';
  const parts = [e?.problem?.detail ?? e?.message ?? '', typeof body['code'] === 'string' ? `(${body['code'] as string})` : '', fields];
  return parts.filter((p) => p).join(' ');
}

/** Creates a pack record draft (POST /pack-records); its id. */
async function createRecord(api: Api, type: string, siteId: string, assetId: string | null, title: string, fields: Record<string, unknown>): Promise<PackRecordView> {
  return api.post<PackRecordView>('/pack-records', { recordTypeCode: type, siteId, assetId, title, fields }, op());
}

/** The signature dialog of a pack record's slot (password factor): POST /pack-records/{id}/signatures. */
@Component({
  selector: 'ww-ref5-sign',
  imports: [WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <ww-wo-dialog [heading]="s.title" [intro]="s.intro" (dismissed)="done.emit(false)">
      <form data-ww-form="ref-r5-51" data-ww-nodirty class="ww-form" (submit)="$event.preventDefault(); sign()" novalidate autocomplete="off">
        @if (err()) { <div class="ww-banner ww-banner--error" role="alert"><p>{{ err() }}</p></div> }
        <div class="ww-field"><label for="sig-pw">{{ s.password }}</label>
          <input class="ww-input" id="sig-pw" type="password" autocomplete="current-password" [value]="pw()" (input)="pw.set($any($event.target).value)" /></div>
        <div class="ww-dialog-actions"><button type="button" class="ww-btn" (click)="done.emit(false)">{{ s.cancel }}</button>
          <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.sign }}</button></div>
      </form>
    </ww-wo-dialog>
  `,
})
export class R5SignDialog {
  readonly s = refR5.sign;
  readonly recordId = input.required<string>();
  /** Run 14 R6 (R5 delta finding 1): the data-ww-form key of the page form whose record this dialog signs; only that form is saved. */
  readonly formKey = input.required<string>();
  readonly done = output<boolean>();
  readonly refused = output<string>();
  private readonly dirty = inject(DirtyTracker); // F1448: a completed final signature saves the form the dialog signed
  private readonly api = inject(Api);
  readonly pw = signal('');
  readonly busy = signal(false);
  readonly err = signal('');

  async sign(): Promise<void> {
    if (!this.pw()) { this.err.set(this.s.passwordRequired); return; }
    this.busy.set(true);
    try {
      const r = await this.api.get<PackRecordView>(`/pack-records/${this.recordId()}`);
      await this.api.post(`/pack-records/${this.recordId()}/signatures`, { slotNo: 1, recordVersion: r.recordVersion, password: this.pw() }, op());
      this.pw.set('');
      this.dirty.clear(this.formKey()); // F1448, R5 delta finding 1: the signed form is saved; any other form of the page keeps its unsaved state
      this.done.emit(true);
    } catch (x) {
      this.pw.set('');
      this.refused.emit(refusalText(x));
      this.done.emit(false);
    } finally { this.busy.set(false); }
  }
}

// ------------------------------------------------------------------------------------------------ REF-48 the schedule panel

@Component({
  selector: 'ww-ref5-panel',
  imports: [RouterLink, StateBanner, RefrigerantNav],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a [routerLink]="['/refrigerant/appliances', id()]">{{ c.crumb }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.startsAt }}</p></div></div>
    <ww-ref-nav />
    <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
    @if (d(); as x) {
      <section class="ww-card" data-testid="ref-insp-panel" aria-labelledby="ip-h"><h2 id="ip-h">{{ stateText(x.state) }}</h2>
        <dl class="ww-kv"><dt>{{ s.state }}</dt><dd>{{ stateText(x.state) }}</dd>
          <dt>{{ s.band }}</dt><dd>{{ bandText(x.band) }} @if (x.suggestedBand) { ({{ s.suggested }}: {{ bandText(x.suggestedBand) }}) }</dd>
          <dt>{{ s.followUp }}</dt><dd>{{ x.followUpTestDate ?? c.dash }}</dd>
          <dt>{{ s.nextDue }}</dt><dd>{{ x.nextDue ?? c.dash }} @if (x.overdue) { <span class="ww-chip ww-chip--danger">{{ s.overdue }}</span> }</dd>
          <dt>{{ s.lastInspection }}</dt><dd>{{ x.lastInspection ?? c.dash }}</dd></dl>
        <p>{{ s.mothball }}</p>
        @if (x.mothballed) { <p class="ww-banner ww-banner--warning" role="status">{{ s.mothballed }}</p> }
        <p class="ww-actions">
          @if (can('refrigerant.approve')) { <a class="ww-btn" [routerLink]="['/refrigerant/appliances', id(), 'inspections', 'start']">{{ s.start }}</a> }
          @if (can('refrigerant.create')) { <a class="ww-btn" routerLink="/refrigerant/inspections/new" [queryParams]="{ appliance: id() }">{{ s.record }}</a> }
          @if (x.state === 'active') { <a class="ww-btn" [routerLink]="['/refrigerant/appliances', id(), 'inspections', 'release']">{{ s.release }}</a> }
        </p>
      </section>
    } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class InspectionPanelPage implements OnInit {
  readonly s = { ...refR5.schedule, what: refR5.schedule.what };
  readonly c = ref.common;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly session = inject(Session);
  readonly id = signal('');
  readonly d = signal<Schedule | null>(null);
  readonly error = signal<ApiError | null>(null);
  can = (v: string) => this.session.can(v);
  stateText = (st: string) => refR5.schedule.states[st] ?? st;
  bandText = (b: string | null) => (b ? (refR5.schedule.bands[b] ?? b) : ref.common.dash);

  ngOnInit(): void { this.id.set(this.route.snapshot.paramMap.get('id') ?? ''); void this.load(); }

  async load(): Promise<void> {
    this.error.set(null);
    try { this.d.set(await this.api.get<Schedule>(`/assets/${this.id()}/inspection-schedule`)); } catch (x) { this.error.set(x as ApiError); }
  }
}

// ------------------------------------------------------------------------------------------------ REF-48 start form

interface ExTestOpt { id: string; kind?: string; status: string; performedOn?: string | null }

@Component({
  selector: 'ww-ref5-start',
  imports: [RouterLink, RefrigerantNav, R5SignDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a [routerLink]="['/refrigerant/appliances', id(), 'inspections']">{{ p.title }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ p.startsAt }}</p></div></div>
    <ww-ref-nav />
    <form data-ww-form="ref-r5-151" class="ww-form ww-card" data-testid="ref-insp-start" (submit)="$event.preventDefault(); save()" novalidate>
      @if (err()) { <div class="ww-banner ww-banner--error" role="alert" data-testid="ref-start-error"><p>{{ err() }}</p></div> }
      <div class="ww-field"><label for="insp-exceedance">{{ s.exceedance }}</label>
        <select class="ww-input" id="insp-exceedance" (change)="pickEx($any($event.target).value)"><option value="">{{ s.choose }}</option>
          @for (e of exceedances(); track e.id) { <option [value]="e.id">{{ e.exceedanceDate }}</option> }</select></div>
      <div class="ww-field"><label for="insp-followup">{{ s.followUp }}</label>
        <select class="ww-input" id="insp-followup" (change)="followUp.set($any($event.target).value)"><option value="">{{ s.choose }}</option>
          @for (t of tests(); track t.id) { <option [value]="t.id">{{ t.performedOn ?? t.id }}</option> }</select>
        @if (exId() && !tests().length) { <span class="ww-hint">{{ s.noTests }}</span> }</div>
      <p data-testid="ref-insp-suggested">{{ s.suggested }} {{ suggested() ? bandText(suggested()) : s.none }}</p>
      <div class="ww-field"><label for="insp-band">{{ s.band }}</label>
        <select class="ww-input" id="insp-band" [value]="band()" (change)="band.set($any($event.target).value)">
          <option value="quarterly" [selected]="band() === 'quarterly'">{{ p.bands['quarterly'] }}</option>
          <option value="annual" [selected]="band() === 'annual'">{{ p.bands['annual'] }}</option></select></div>
      <div class="ww-field"><label for="insp-override-reason">{{ s.overrideReason }}</label>
        <textarea class="ww-textarea" id="insp-override-reason" maxlength="500" (input)="override.set($any($event.target).value)"></textarea></div>
      <div class="ww-field"><label for="insp-late-reason">{{ s.lateReason }}</label>
        <textarea class="ww-textarea" id="insp-late-reason" maxlength="500" (input)="late.set($any($event.target).value)"></textarea></div>
      <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ g.saveAndSign }}</button>
    </form>
    @if (signing(); as rid) { <ww-ref5-sign [recordId]="rid" formKey="ref-r5-151" (refused)="err.set($event)" (done)="signed($event)" /> }
  `,
})
export class InspectionStartPage implements OnInit {
  readonly s = refR5.start;
  readonly p = refR5.schedule;
  readonly g = refR5.sign;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  readonly id = signal('');
  readonly exceedances = signal<{ id: string; exceedanceDate: string }[]>([]);
  readonly tests = signal<ExTestOpt[]>([]);
  readonly exId = signal('');
  readonly followUp = signal('');
  readonly suggested = signal<string | null>(null);
  readonly band = signal('annual');
  readonly override = signal('');
  readonly late = signal('');
  readonly busy = signal(false);
  readonly err = signal('');
  readonly signing = signal<string | null>(null);
  private siteId = '';
  bandText = (b: string | null) => (b ? (refR5.schedule.bands[b] ?? b) : '');

  async ngOnInit(): Promise<void> {
    this.id.set(this.route.snapshot.paramMap.get('id') ?? '');
    try {
      const sch = await this.api.get<Schedule>(`/assets/${this.id()}/inspection-schedule`);
      this.suggested.set(sch.suggestedBand);
      if (sch.suggestedBand) this.band.set(sch.suggestedBand);
      this.exceedances.set(itemsOf(await this.api.get('/refrigerant/exceedances', { assetId: this.id() })));
      const sum = await this.api.get<{ siteId?: string }>(`/refrigerant/appliances/${this.id()}/summary`).catch(() => ({} as { siteId?: string }));
      this.siteId = sum.siteId ?? '';
    } catch (x) { this.err.set(refusalText(x)); }
  }

  async pickEx(exId: string): Promise<void> {
    this.exId.set(exId);
    this.tests.set([]);
    if (!exId) return;
    const d = await this.api.get<{ tests: ExTestOpt[]; siteId?: string }>(`/refrigerant/exceedances/${exId}`);
    this.tests.set(d.tests.filter((t) => (t.kind ?? '').includes('followup') && t.status === 'held'));
  }

  async save(): Promise<void> {
    this.err.set('');
    this.busy.set(true);
    try {
      const site = this.siteId || (await this.siteOf());
      const r = await createRecord(this.api, 'inspection_schedule_start', site, this.id(), 'Inspection schedule start', {
        appliance: this.id(), exceedance_record: this.exId(), follow_up_entry: this.followUp(), band: this.band(),
        band_override_reason: this.override() || null, late_reason: this.late() || null,
      });
      this.signing.set(r.id);
    } catch (x) { this.err.set(refusalText(x)); } finally { this.busy.set(false); }
  }

  private async siteOf(): Promise<string> {
    const a = await this.api.get<{ siteId?: string; location?: { siteId?: string } }>(`/assets/${this.id()}`);
    return a.siteId ?? a.location?.siteId ?? '';
  }

  signed(ok: boolean): void {
    this.signing.set(null);
    if (ok) void this.router.navigate(['/refrigerant/appliances', this.id(), 'inspections']);
  }
}

// ------------------------------------------------------------------------------------------------ REF-48 release form

@Component({
  selector: 'ww-ref5-release',
  imports: [RouterLink, RefrigerantNav, R5SignDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a [routerLink]="['/refrigerant/appliances', id(), 'inspections']">{{ p.title }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1></div></div>
    <ww-ref-nav />
    <form data-ww-form="ref-r5-250" class="ww-form ww-card" data-testid="ref-insp-release" (submit)="$event.preventDefault(); save()" novalidate>
      @if (err()) { <div class="ww-banner ww-banner--error" role="alert" data-testid="ref-rel-error"><p>{{ err() }}</p></div> }
      <div class="ww-tablewrap"><table class="ww-table" data-testid="ref-insp-evidence"><caption>{{ s.evidence }}</caption>
        <thead><tr><th scope="col">{{ p.from }}</th><th scope="col">{{ p.to }}</th><th scope="col">{{ p.results }}</th><th scope="col">{{ p.states2 }}</th></tr></thead>
        <tbody>@for (x of periods(); track x.from) { <tr><td>{{ x.from }}</td><td>{{ x.to }}</td><td>{{ x.resultCount }}</td><td>{{ x.states.join(', ') || x.text }}</td></tr> }</tbody></table></div>
      @for (b of blockers(); track b.code) { <p class="ww-hint">{{ b.text }}</p> }
      <div class="ww-field ww-check"><input type="checkbox" id="rel-attest" (change)="attest.set($any($event.target).checked)" /><label for="rel-attest">{{ s.attest }}</label></div>
      <div class="ww-field"><label for="rel-reason">{{ s.reason }}</label>
        <textarea class="ww-textarea" id="rel-reason" maxlength="500" (input)="reason.set($any($event.target).value)"></textarea></div>
      <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ g.saveAndSign }}</button>
    </form>
    @if (signing(); as rid) { <ww-ref5-sign [recordId]="rid" formKey="ref-r5-250" (refused)="refused($event)" (done)="signed($event)" /> }
  `,
})
export class InspectionReleasePage implements OnInit {
  readonly s = refR5.release;
  readonly p = refR5.schedule;
  readonly g = refR5.sign;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  readonly id = signal('');
  readonly sch = signal<Schedule | null>(null);
  readonly periods = computed(() => this.sch()?.window?.periods ?? []);
  readonly blockers = computed(() => this.sch()?.releaseBlockers ?? []);
  readonly attest = signal(false);
  readonly reason = signal('');
  readonly busy = signal(false);
  readonly err = signal('');
  readonly signing = signal<string | null>(null);

  async ngOnInit(): Promise<void> {
    this.id.set(this.route.snapshot.paramMap.get('id') ?? '');
    try { this.sch.set(await this.api.get<Schedule>(`/assets/${this.id()}/inspection-schedule`)); } catch (x) { this.err.set(refusalText(x)); }
  }

  async save(): Promise<void> {
    this.err.set('');
    const x = this.sch();
    if (!x?.startRecordId) return;
    this.busy.set(true);
    try {
      const start = await this.api.get<PackRecordView>(`/pack-records/${x.startRecordId}`);
      const r = await createRecord(this.api, 'inspection_schedule_release', start.siteId ?? '', this.id(), 'Inspection schedule release', {
        schedule_start_record: x.startRecordId, attestation: this.attest(), release_reason: this.reason(),
      });
      this.signing.set(r.id);
    } catch (e) { this.refused(refusalText(e)); } finally { this.busy.set(false); }
  }

  refused(text: string): void {
    const end = this.sch()?.window?.end;
    this.err.set(end ? `${text} ${fmt(this.s.refusedWindow, { date: end })}` : text);
  }

  signed(ok: boolean): void {
    this.signing.set(null);
    if (ok) void this.router.navigate(['/refrigerant/appliances', this.id(), 'inspections']);
  }
}

// ------------------------------------------------------------------------------------------------ REF-49 leak inspection form

@Component({
  selector: 'ww-ref5-inspection',
  imports: [RefrigerantNav, R5SignDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1></div></div>
    <ww-ref-nav />
    <form data-ww-form="ref-r5-320" class="ww-form ww-card" data-testid="ref-inspection-form" (submit)="$event.preventDefault(); save()" novalidate>
      @if (err()) { <div class="ww-banner ww-banner--error" role="alert" data-testid="ref-li-error"><p>{{ err() }}</p></div> }
      <div class="ww-field"><label for="li-date">{{ s.date }}</label>
        <input class="ww-input" id="li-date" type="date" [value]="date()" (input)="date.set($any($event.target).value)" /></div>
      <div class="ww-field"><label for="li-method">{{ s.method }}</label>
        <select class="ww-input" id="li-method" (change)="pick.set($any($event.target).value)"><option value="">-</option>
          @for (m of methods(); track m.code) { <option [value]="m.code">{{ m.label }}</option> }</select>
        <button type="button" class="ww-btn" (click)="add()">{{ s.addMethod }}</button></div>
      <p>{{ s.methods }}: {{ chosenLabels() }}</p>
      @if (warn()) { <span class="ww-chip ww-chip--warning" data-testid="ref-li-warning">{{ s.warning }}</span> }
      <div class="ww-field ww-check"><input type="checkbox" id="li-certified" (change)="certified.set($any($event.target).checked)" /><label for="li-certified">{{ s.certify }}</label></div>
      <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ g.saveAndSign }}</button>
    </form>
    @if (signing(); as rid) { <ww-ref5-sign [recordId]="rid" formKey="ref-r5-320" (refused)="err.set($event)" (done)="signing.set(null)" /> }
  `,
})
export class LeakInspectionPage implements OnInit {
  readonly s = refR5.inspection;
  readonly g = refR5.sign;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly session = inject(Session);
  readonly appliance = signal('');
  readonly methods = signal<Opt[]>([]);
  readonly chosen = signal<string[]>([]);
  readonly pick = signal('');
  readonly date = signal(today());
  readonly certified = signal(false);
  readonly busy = signal(false);
  readonly err = signal('');
  readonly signing = signal<string | null>(null);
  readonly chosenLabels = computed(() => this.chosen().map((c) => this.methods().find((m) => m.code === c)?.label ?? c).join(', '));
  readonly warn = computed(() => this.chosen().length > 0 && this.chosen().every((c) => this.methods().find((m) => m.code === c)?.locatesLeak === false));
  private siteId = '';

  async ngOnInit(): Promise<void> {
    this.appliance.set(this.route.snapshot.queryParamMap.get('appliance') ?? '');
    try {
      const a = await this.api.get<{ siteId?: string; location?: { siteId?: string } }>(`/assets/${this.appliance()}`).catch(() => ({} as { siteId?: string; location?: { siteId?: string } }));
      this.siteId = a.siteId ?? a.location?.siteId ?? '';
      const o = await this.api.get<R5Options>('/refrigerant/r5-options', this.siteId ? { siteId: this.siteId } : undefined);
      this.siteId ||= o.siteId;
      this.methods.set(o.methods);
    } catch (x) { this.err.set(refusalText(x)); }
  }

  add(): void { if (this.pick() && !this.chosen().includes(this.pick())) this.chosen.update((c) => [...c, this.pick()]); }

  async save(): Promise<void> {
    this.err.set('');
    this.busy.set(true);
    try {
      const me = this.session.me()?.user.id ?? '';
      const r = await createRecord(this.api, 'leak_inspection', this.siteId, this.appliance(), 'Leak inspection', {
        appliance: this.appliance(), inspection_date: this.date(), technician: me, inspected_all_visible_accessible: this.certified(),
      });
      for (const m of this.chosen())
        await this.api.post(`/pack-records/${r.id}/entries`, { entryKind: 'method', fields: { value: m }, occurredAt: new Date().toISOString() }, op());
      this.signing.set(r.id);
    } catch (x) { this.err.set(refusalText(x)); } finally { this.busy.set(false); }
  }
}

// ------------------------------------------------------------------------------------------------ REF-50, 52 leak detection

interface AssetRow { id: string; tag: string; name: string; className?: string; classLabel?: string; siteId?: string }

@Component({
  selector: 'ww-ref5-ald',
  imports: [RouterLink, StateBanner, RefrigerantNav],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1></div></div>
    <ww-ref-nav />
    <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
    @if (rows(); as list) {
      @if (list.length) {
        <ul data-testid="ref-ald-list">@for (a of list; track a.id) { <li><a [routerLink]="['/refrigerant/ald', a.id]">{{ a.tag }} {{ a.name }}</a></li> }</ul>
      } @else { <p class="ww-muted">{{ s.empty }}</p> }
    }
    <p><a routerLink="/reports/compliance/ref_ald_advisory">{{ s.advisory }}</a></p>
  `,
})
export class AldListPage implements OnInit {
  readonly s = refR5.ald;
  private readonly api = inject(Api);
  readonly rows = signal<AssetRow[] | null>(null);
  readonly error = signal<ApiError | null>(null);

  ngOnInit(): void { void this.load(); }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      const all = itemsOf<AssetRow>(await this.api.get('/assets', { pageSize: 200 }));
      this.rows.set(all.filter((a) => /leak detection/i.test(a.className ?? a.classLabel ?? '')));
    } catch (x) { this.error.set(x as ApiError); }
  }
}

@Component({
  selector: 'ww-ref5-ald-detail',
  imports: [RouterLink, RefrigerantNav, WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/refrigerant/ald">{{ s.title }}</a></li><li aria-current="page">{{ s.detail }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.detail }}</h1></div></div>
    <ww-ref-nav />
    @if (err()) { <div class="ww-banner ww-banner--error" role="alert"><p>{{ err() }}</p></div> }
    <section class="ww-card" data-testid="ref-ald-alerts"><h2>{{ s.alerts }}</h2>
      <ul>@for (a of alerts(); track a.id) { <li>{{ a.fields?.['alert_at'] }} {{ a.status }}
        @if (a.status === 'open') { <button type="button" class="ww-btn" (click)="open.set(a.id)">{{ s.resolve }}</button> }</li> }</ul>
      <a class="ww-btn" [routerLink]="['/refrigerant/ald', id(), 'alerts', 'new']">{{ s.newAlert }}</a>
    </section>
    @if (open(); as aid) {
      <ww-wo-dialog [heading]="s.resolve" (dismissed)="open.set(null)">
        <form data-ww-form="ref-r5-436" class="ww-form" (submit)="$event.preventDefault(); resolve(aid)" novalidate>
          <div class="ww-field"><label for="ald-reason">{{ s.closeReason }}</label><select class="ww-input" id="ald-reason" (change)="reason.set($any($event.target).value)">
            @for (o of reasons(); track o.code) { <option [value]="o.code">{{ o.label }}</option> }</select></div>
          <div class="ww-field"><label for="ald-run">{{ s.run }}</label><input class="ww-input" id="ald-run" (input)="run.set($any($event.target).value)" /></div>
          <div class="ww-field"><label for="ald-note">{{ s.note }}</label><textarea class="ww-textarea" id="ald-note" (input)="note.set($any($event.target).value)"></textarea></div>
          <div class="ww-dialog-actions"><button type="submit" class="ww-btn ww-btn--primary">{{ s.resolve }}</button></div>
        </form>
      </ww-wo-dialog>
    }
  `,
})
export class AldDetailPage implements OnInit {
  readonly s = refR5.ald;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  readonly id = signal('');
  readonly alerts = signal<PackRecordView[]>([]);
  readonly reasons = signal<Opt[]>([]);
  readonly open = signal<string | null>(null);
  readonly reason = signal('calculated');
  readonly run = signal('');
  readonly note = signal('');
  readonly err = signal('');

  async ngOnInit(): Promise<void> {
    this.id.set(this.route.snapshot.paramMap.get('id') ?? '');
    await this.load();
  }

  async load(): Promise<void> {
    try {
      this.alerts.set(itemsOf<PackRecordView>(await this.api.get('/pack-records', { recordTypeCode: 'ald_alert', assetId: this.id() })));
      this.reasons.set((await this.api.get<R5Options>('/refrigerant/r5-options')).closeReasons);
    } catch (x) { this.err.set(refusalText(x)); }
  }

  async resolve(alertId: string): Promise<void> {
    try {
      await this.api.post(`/ald-alerts/${alertId}/resolve`, { closeReason: this.reason(), calcRunId: this.run() || null, repairWorkOrderId: null, note: this.note() || null }, op());
      this.open.set(null);
      await this.load();
    } catch (x) { this.err.set(refusalText(x)); }
  }
}

@Component({
  selector: 'ww-ref5-alert-new',
  imports: [RefrigerantNav],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.newAlert }}</h1></div></div>
    <ww-ref-nav />
    <form data-ww-form="ref-r5-488" class="ww-form ww-card" data-testid="ref-alert-form" (submit)="$event.preventDefault(); save()" novalidate>
      @if (err()) { <div class="ww-banner ww-banner--error" role="alert"><p>{{ err() }}</p></div> }
      <div class="ww-field"><label for="al-at">{{ s.alertAt }}</label><input class="ww-input" id="al-at" type="datetime-local" (input)="at.set($any($event.target).value)" /></div>
      <div class="ww-field"><label for="al-app">{{ s.appliance }}</label><input class="ww-input" id="al-app" (input)="app.set($any($event.target).value)" /></div>
      <div class="ww-field"><label for="al-loc">{{ s.location }}</label><input class="ww-input" id="al-loc" (input)="loc.set($any($event.target).value)" /></div>
      <button type="submit" class="ww-btn ww-btn--primary">{{ s.newAlert }}</button>
    </form>
  `,
})
export class AldAlertNewPage implements OnInit {
  readonly s = refR5.ald;
  private readonly dirty = inject(DirtyTracker);
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  readonly id = signal('');
  readonly at = signal('');
  readonly app = signal('');
  readonly loc = signal('');
  readonly err = signal('');

  ngOnInit(): void { this.id.set(this.route.snapshot.paramMap.get('id') ?? ''); }

  async save(): Promise<void> {
    try {
      const a = await this.api.get<{ siteId?: string; location?: { siteId?: string } }>(`/assets/${this.id()}`);
      await createRecord(this.api, 'ald_alert', a.siteId ?? a.location?.siteId ?? '', this.id(), 'Automatic leak detection alert', {
        appliance: this.app(), alert_at: this.at() ? new Date(this.at()).toISOString() : null, location: this.loc(),
      });
      this.dirty.saved(); // F1448: the alert is stored
      void this.router.navigate(['/refrigerant/ald', this.id()]);
    } catch (x) { this.err.set(refusalText(x)); }
  }
}

// ------------------------------------------------------------------------------------------------ REF-53, 54, 57 plans and requests

@Component({
  selector: 'ww-ref5-plans',
  imports: [RouterLink, RefrigerantNav],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1></div></div>
    <ww-ref-nav />
    @if (err()) { <div class="ww-banner ww-banner--error" role="alert"><p>{{ err() }}</p></div> }
    <ul data-testid="ref-plan-list">@for (p of rows(); track p.id) { <li><a [routerLink]="['/refrigerant/plans', p.id]">{{ p.title }}</a> {{ p.status }}</li> }
      @empty { <li class="ww-muted">{{ s.empty }}</li> }</ul>
  `,
})
export class PlansPage implements OnInit {
  readonly s = refR5.plans;
  private readonly api = inject(Api);
  readonly rows = signal<PackRecordView[]>([]);
  readonly err = signal('');

  async ngOnInit(): Promise<void> {
    try {
      const lists = await Promise.all(['retrofit_retirement_plan', 'plan_relief_request', 'schedule_extension_request', 'chronic_leaker_report_statement']
        .map((t) => this.api.get('/pack-records', { recordTypeCode: t }).then((b) => itemsOf<PackRecordView>(b)).catch(() => [] as PackRecordView[])));
      this.rows.set(lists.flat());
    } catch (x) { this.err.set(refusalText(x)); }
  }
}

@Component({
  selector: 'ww-ref5-plan',
  imports: [RouterLink, RefrigerantNav],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/refrigerant/plans">{{ s.title }}</a></li></ol></nav>
    <ww-ref-nav />
    @if (err()) { <div class="ww-banner ww-banner--error" role="alert"><p>{{ err() }}</p></div> }
    @if (rec(); as r) {
      <section class="ww-card"><h1 id="page-h" tabindex="-1">{{ r.title }}</h1><p>{{ s.status }}: {{ r.status }}</p>
        <p><a [routerLink]="['/pack-records', r.id]">{{ r.id }}</a></p></section>
      <section class="ww-card" data-testid="ref-plan-signers"><h2>{{ s.signers }}</h2>
        <ul>@for (p of people(); track p.userId) { <li>{{ p.name }} ({{ s.since }} {{ p.since }})</li> } @empty { <li>{{ s.noOfficial }}</li> }</ul></section>
    }
  `,
})
export class PlanDetailPage implements OnInit {
  readonly s = refR5.plans;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  readonly rec = signal<PackRecordView | null>(null);
  readonly people = signal<{ userId: string; name: string; since: string }[]>([]);
  readonly err = signal('');

  async ngOnInit(): Promise<void> {
    try {
      const r = await this.api.get<PackRecordView & { recordTypeCode?: string }>(`/pack-records/${this.route.snapshot.paramMap.get('id')}`);
      this.rec.set(r);
      const e = await this.api.get<{ people?: { userId: string; name: string; since: string }[] }>(
        `/pack-record-types/${r.recordTypeCode ?? 'retrofit_retirement_plan'}/eligible-signers`, { siteId: r.siteId ?? '' }).catch(() => ({ people: [] }));
      this.people.set(e.people ?? []);
    } catch (x) { this.err.set(refusalText(x)); }
  }
}

// ------------------------------------------------------------------------------------------------ REF-55 chronic leakers

interface ChronicRow { applianceId: string; applianceName: string | null; state: string; percent: string | null; flagged: boolean; clockDue: string | null; statementRecordId: string | null; isShadow: boolean }

@Component({
  selector: 'ww-ref5-chronic',
  imports: [RouterLink, RefrigerantNav],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1></div></div>
    <ww-ref-nav />
    @if (err()) { <div class="ww-banner ww-banner--error" role="alert"><p>{{ err() }}</p></div> }
    @if (msg()) { <p class="ww-banner ww-banner--info" role="status">{{ msg() }}</p> }
    <form data-ww-form="ref-r5-600" class="ww-form" (submit)="$event.preventDefault(); load()" novalidate>
      <div class="ww-field"><label for="ch-year">{{ s.year }}</label><input class="ww-input" id="ch-year" type="number" [value]="year()" (input)="year.set(+$any($event.target).value)" /></div>
      <button type="button" class="ww-btn" (click)="run('record')">{{ s.run }}</button> <button type="button" class="ww-btn" (click)="run('shadow')">{{ s.preview }}</button>
    </form>
    <div class="ww-tablewrap"><table class="ww-table" data-testid="ref-chronic-list"><caption class="ww-sr">{{ s.title }}</caption>
      <thead><tr><th scope="col">{{ s.appliance }}</th><th scope="col">{{ s.state }}</th><th scope="col">{{ s.percent }}</th><th scope="col">{{ s.due }}</th><th scope="col">{{ s.statement }}</th></tr></thead>
      <tbody>@for (r of rows(); track r.applianceId) {
        <tr><td>{{ r.applianceName ?? r.applianceId }}</td><td>{{ stateText(r.state) }} @if (r.isShadow) { ({{ s.preview }}) }</td><td>{{ r.percent ?? '-' }}</td><td>{{ r.clockDue ?? '-' }}</td>
          <td>@if (r.statementRecordId) { <a [routerLink]="['/pack-records', r.statementRecordId]">{{ s.statement }}</a> }</td></tr>
      } @empty { <tr><td colspan="5">{{ s.empty }}</td></tr> }</tbody></table></div>
  `,
})
export class ChronicLeakersPage implements OnInit {
  readonly s = refR5.chronic;
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  readonly year = signal(new Date().getFullYear() - 1);
  readonly rows = signal<ChronicRow[]>([]);
  readonly err = signal('');
  readonly msg = signal('');
  stateText = (st: string) => refR5.chronic.states[st] ?? st;
  private site(): string { return this.session.siteId() || (this.session.me()?.sites?.[0] as { id?: string } | undefined)?.id || ''; }

  ngOnInit(): void { void this.load(); }

  async load(): Promise<void> {
    this.err.set('');
    try { this.rows.set(itemsOf<ChronicRow>(await this.api.get('/refrigerant/chronic-leakers', { siteId: this.site(), year: this.year() }))); } catch (x) { this.err.set(refusalText(x)); }
  }

  async run(mode: string): Promise<void> {
    this.err.set('');
    try {
      const r = await this.api.post<{ text: string }>('/refrigerant/chronic-leakers/runs', { siteId: this.site(), year: this.year(), mode }, op());
      this.msg.set(r.text);
      await this.load();
    } catch (x) { this.err.set(refusalText(x)); }
  }
}

// ------------------------------------------------------------------------------------------------ REF-56 packages and submissions

@Component({
  selector: 'ww-ref5-epa',
  imports: [RefrigerantNav],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    <ww-ref-nav />
    @if (err()) { <div class="ww-banner ww-banner--error" role="alert"><p>{{ err() }}</p></div> }
    @if (msg()) { <p class="ww-banner ww-banner--info" role="status">{{ msg() }}</p> }
    <form data-ww-form="ref-r5-651" class="ww-form ww-card" data-testid="ref-epa-package" (submit)="$event.preventDefault(); generate()" novalidate>
      <div class="ww-field"><label for="epa-rec">{{ s.record }}</label><input class="ww-input" id="epa-rec" (input)="rec.set($any($event.target).value)" /></div>
      <button type="submit" class="ww-btn ww-btn--primary">{{ s.generate }}</button>
    </form>
    <section class="ww-card"><h2>{{ s.submissions }}</h2>
      <ul>@for (x of subs(); track x.id) { <li>{{ x.title }} {{ x.status }}</li> } @empty { <li>{{ s.noNotice }}</li> }</ul></section>
  `,
})
export class EpaPage implements OnInit {
  readonly s = refR5.epa;
  private readonly api = inject(Api);
  readonly rec = signal('');
  readonly subs = signal<PackRecordView[]>([]);
  readonly err = signal('');
  readonly msg = signal('');

  async ngOnInit(): Promise<void> {
    this.subs.set(itemsOf<PackRecordView>(await this.api.get('/pack-records', { recordTypeCode: 'epa_submission' }).catch(() => ({ items: [] }))));
  }

  async generate(): Promise<void> {
    this.err.set('');
    try {
      await this.api.post('/exports', { kind: 'record_packet', entityType: 'data_package', packetKind: 'data_package', entityId: this.rec(), packRecordId: this.rec(),
        formats: ['readable', 'electronic'], cover: true }, op());
      this.msg.set(this.s.queued);
    } catch (x) { this.err.set(refusalText(x)); }
  }
}

// ------------------------------------------------------------------------------------------------ REF-58 retirement record

@Component({
  selector: 'ww-ref5-retirement',
  imports: [RouterLink, RefrigerantNav],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a [routerLink]="['/refrigerant/appliances', id()]">{{ c.crumb }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.advisory }}</p></div></div>
    <ww-ref-nav />
    @if (err()) { <div class="ww-banner ww-banner--error" role="alert"><p>{{ err() }}</p></div> }
    <section class="ww-card" data-testid="ref-retire-blockers"><h2>{{ s.blockers }}</h2>
      <ul>@for (b of blockers(); track b.id) { <li>{{ b.kind }}: {{ b.label }} @if (b.decided) { ✓ }</li> }</ul></section>
    <form data-ww-form="ref-r5-694" class="ww-form ww-card" data-testid="ref-retirement-form" (submit)="$event.preventDefault(); save()" novalidate>
      <div class="ww-field"><label for="rt-on">{{ s.performedOn }}</label><input class="ww-input" id="rt-on" type="date" (input)="on.set($any($event.target).value)" /></div>
      <div class="ww-field"><label for="rt-unusable">{{ s.unusable }}</label><input class="ww-input" id="rt-unusable" type="date" (input)="unusable.set($any($event.target).value)" /></div>
      <div class="ww-field"><label for="rt-parts">{{ s.parts }}</label><input class="ww-input" id="rt-parts" (input)="parts.set($any($event.target).value)" /></div>
      <div class="ww-field"><label for="rt-none">{{ s.noRemoval }}</label><textarea class="ww-textarea" id="rt-none" (input)="none.set($any($event.target).value)"></textarea></div>
      <button type="submit" class="ww-btn ww-btn--primary">{{ s.save }}</button>
    </form>
  `,
})
export class RetirementPage implements OnInit {
  readonly s = refR5.retirement;
  readonly c = ref.common;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly session = inject(Session);
  readonly id = signal('');
  readonly blockers = signal<{ id: string; kind: string; label: string; decided: boolean }[]>([]);
  readonly on = signal(today());
  readonly unusable = signal(today());
  readonly parts = signal('');
  readonly none = signal('');
  readonly err = signal('');

  async ngOnInit(): Promise<void> {
    this.id.set(this.route.snapshot.paramMap.get('id') ?? '');
    const b = await this.api.get<{ blockers?: { id: string; kind: string; label: string; decided: boolean }[] }>(`/assets/${this.id()}/retire-blockers`).catch(() => ({ blockers: [] }));
    this.blockers.set(b.blockers ?? []);
  }

  async save(): Promise<void> {
    try {
      const a = await this.api.get<{ siteId?: string; location?: { siteId?: string } }>(`/assets/${this.id()}`);
      const r = await createRecord(this.api, 'appliance_retirement_disposal', a.siteId ?? a.location?.siteId ?? '', this.id(), 'Appliance retirement and disposal record', {
        appliance: this.id(), performed_by: this.session.me()?.user.id ?? null, performed_on: this.on(), circuit_unusable_date: this.unusable(), parts: this.parts(),
        no_removal_reason: this.none() || null,
      });
      void this.router.navigate(['/pack-records', r.id]);
    } catch (x) { this.err.set(refusalText(x)); }
  }
}
