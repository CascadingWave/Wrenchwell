import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { OpApi } from '../work-orders/op-api';
import { OpAttempt, REPORTS_FORMS, detailOf, fieldErrors, formatWhen } from './reports-models';
import { PacketListItem, PacketView, itemsOf, recordRef, sizeText } from './reports-r4';
import { rpt } from './reports-strings';
import { rpt4 } from './reports-strings-r4';
import { s6 } from '../../core/strings/safety-r6';
import { rr3 } from '../../core/strings/regulated-records-r3';
import { refusalText } from '../regulated-records/rr-models';
import { Completeness, packetCompleteness, verifyResult } from '../regulated-records/rr-models-r3';
import { RrInspectionCopy } from '../regulated-records/rr-inspection-copy'; // Run 15 R3 (REC-36, REC-37; E7, E8)
import { food } from '../../core/strings/food'; // Run 15 R8 (FDA-52)

/**
 * Run 12 R6 (SAF-69, S24, F531): the five pack record packet kinds join the three RPT-17 kinds. An asset's safety history is found by its
 * tag as an asset packet is; a procedure, pack record, permit or certification is chosen from its record (the record screen hands it over
 * with ?record=<kind>:<id>&label=<title>, so this page reads nothing of a record of a read-audited type).
 */
type RecordType = 'work_order' | 'asset' | 'pm_schedule' | 'procedure' | 'pack_record' | 'permit' | 'certification' | 'asset_safety';
const TYPES: RecordType[] = ['work_order', 'asset', 'pm_schedule', 'procedure', 'pack_record', 'permit', 'certification', 'asset_safety'];
const LIST: Partial<Record<RecordType, { path: string; q: string }>> = {
  work_order: { path: '/work-orders', q: 'q' },
  asset: { path: '/assets', q: 'search' },
  pm_schedule: { path: '/scheduling/pm', q: 'q' },
  asset_safety: { path: '/assets', q: 'search' },
};
const ONE: Partial<Record<RecordType, string>> = { work_order: '/work-orders/', asset: '/assets/', pm_schedule: '/scheduling/pm/', asset_safety: '/assets/' };
/** The kinds chosen only from their record (no number to type). */
const HANDED: RecordType[] = ['procedure', 'pack_record', 'permit', 'certification'];
const OPEN = new Set(['queued', 'assembling', 'running']);

/** One packet of this page: the record it is for and the server's latest state (Run 15 R3: its completeness counts when the server gives them). */
interface Packet {
  id: string; type: string; number: string; state: string; bytes: number | null; requestedAt: string | null; expiresAt: string | null; download: string | null;
  completeness?: Completeness | null;
}

/** The record number a lookup row carries (work order number, asset tag or short code, PM schedule number). */
function numbersOf(x: Record<string, unknown>): string[] {
  return ['number', 'tag', 'shortCode', 'assetNumber', 'code'].map((k) => x[k]).filter((v): v is string => typeof v === 'string');
}

/**
 * scr-rpt-packet "Audit packets" (/reports/packets; RPT-17-AC1/AC3/AC4/AC6/AC7, K330). The person types a record number (resolved through the
 * record's own list: GET /work-orders, /assets or /scheduling/pm, so only records the person can see) or arrives from a record screen with
 * ?record=<type>:<id>; POST /exports { kind: record_packet, entityType, entityId, formats } with an operation id queues the job (202).
 * GET /exports/{id} reads the state (polled while queued or being prepared); a ready packet downloads from GET /exports/{id}/file (one ZIP:
 * the readable HTML view, CSV and JSON, the attachment files; no PDF); a queued one can be cancelled. The caller's earlier packets come from
 * GET /reports/packets (K329). Every refusal is the server's message.
 * Run 15 R3 (REC-36, REC-37; E7, E8): with records.export the page also requests an inspection copy (a set of regulated pack records, see
 * RrInspectionCopy), shows a packet's completeness (records included and left out, signatures, partial, reason codes only) and verifies a
 * ready packet (POST /packets/{id}/verify: files checked and the entries that do not match their recorded hash).
 */
@Component({
  selector: 'ww-rpt-packets',
  imports: [RrInspectionCopy],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.rpt-form{max-width:640px;min-width:0}.rpt-form .ww-input,.rpt-form .ww-select{width:100%;max-width:100%;box-sizing:border-box}
    fieldset{border:0;padding:0;margin:0 0 var(--ww-s3);min-width:0}td{overflow-wrap:anywhere}`],
  template: `
    <nav class="ww-crumbs" [attr.aria-label]="c.breadcrumb"><ol><li>{{ c.reports }}&ngsp;</li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    <section class="ww-card" aria-labelledby="pk-what-h">
      <h2 id="pk-what-h">{{ s.contains }}</h2>
      <ul><li>{{ s.c1 }}</li><li>{{ s.c2 }}</li><li>{{ s.c3 }}</li></ul>
      <p>{{ s.c4 }}</p>
    </section>
    <section class="ww-card" aria-labelledby="pk-req-h">
      <h2 id="pk-req-h">{{ s.request }}</h2>
      <form class="ww-form rpt-form" [attr.data-ww-form]="f.packet" novalidate (submit)="$event.preventDefault(); create()">
        @if (failure(); as fl) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ fl }}</p></div></div> }
        @let e = errs();
        <div class="ww-field"><label for="pk-type">{{ s.type }} <span class="ww-req">{{ c.req }}</span></label>
          <select class="ww-select" id="pk-type" name="entityType" (change)="type.set($any($event.target).value); drop('number')">
            @for (t of types; track t) { <option [value]="t" [selected]="type() === t">{{ typeLabel(t) }}</option> }
          </select></div>
        <div class="ww-field" [class.is-invalid]="!!e['number']"><label for="pk-num">{{ s.number }} <span class="ww-req">{{ c.req }}</span></label>
          <input class="ww-input" id="pk-num" name="number" maxlength="80" [value]="number()" (input)="number.set($any($event.target).value); drop('number')"
            [attr.aria-invalid]="e['number'] ? 'true' : null" [attr.aria-describedby]="e['number'] ? 'pk-num-e pk-num-h' : 'pk-num-h'">
          <span class="ww-hint" id="pk-num-h">{{ prefilledText() || (handed() ? r6.handOver : s.numberHint) }}</span>
          @if (e['number']) { <span class="ww-error" id="pk-num-e">{{ e['number'] }}</span> }</div>
        <fieldset [attr.aria-describedby]="e['formats'] ? 'pk-fmt-e' : null">
          <legend>{{ s.formats }} <span class="ww-req">{{ c.req }}</span></legend>
          <label><input type="checkbox" name="readable" [checked]="readable()" (change)="readable.set($any($event.target).checked); drop('formats')"> {{ s.readable }}</label>
          <label><input type="checkbox" name="electronic" [checked]="electronic()" (change)="electronic.set($any($event.target).checked); drop('formats')"> {{ s.electronic }}</label>
          @if (e['formats']) { <span class="ww-error" id="pk-fmt-e">{{ e['formats'] }}</span> }
        </fieldset>
        <div class="ww-formfoot">
          <button type="button" class="ww-btn" (click)="clear()">{{ c.cancel }}</button>
          <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.create }}</button>
        </div>
      </form>
    </section>
    @if (canExport) { <ww-rr-inspection-copy (queued)="queuedSet($event)" /> }
    <section aria-labelledby="pk-list-h">
      <h2 id="pk-list-h">{{ s.list }}</h2>
      @if (actFailure(); as fl) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ fl }}</p></div></div> }
      @if (!packets().length) { <div class="ww-empty"><h3>{{ s.empty }}</h3><p>{{ s.emptyBody }}</p></div> }
      @else {
        <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ s.list }}</caption>
          <thead><tr><th scope="col">{{ s.record }}</th><th scope="col">{{ s.requested }}</th><th scope="col">{{ s.state }}</th><th scope="col">{{ s.size }}</th>
            <th scope="col">{{ s.action }}</th></tr></thead>
          <tbody>
            @for (p of packets(); track p.id) {
              <tr [attr.data-packet]="p.id">
                <td>{{ (typeLabel(p.type) + ' ' + p.number).trim() }}&ngsp;</td>
                <td>{{ p.requestedAt ? when(p.requestedAt) : c.none }}&ngsp;</td>
                <td><span [class]="'ww-status ww-status--' + (p.state === 'ready' ? 'success' : p.state === 'failed' ? 'danger' : 'neutral')">{{ s.states[p.state] ?? p.state }}</span>
                  @if (p.state === 'queued') { <span class="ww-hint"> {{ s.waiting }}</span> }
                  @if (p.completeness; as c) {
                    <span class="ww-hint" data-testid="packet-counts"> {{ countsText(c) }}@if (c.partial) { <span class="ww-chip ww-chip--warning">{{ r3.partial }}</span> }
                      @if (c.reasons.length) { {{ reasonsText(c) }} }</span>
                  }&ngsp;</td>
                <td>{{ p.bytes !== null ? size(p.bytes) : c.none }}@if (p.expiresAt) { <span class="ww-hint"> {{ kept(p.expiresAt) }}</span> }&ngsp;</td>
                <td>
                  @if (p.state === 'ready') { <a class="ww-btn ww-btn-sm" [href]="p.download ?? fileOf(p.id)" download>{{ s.download }}</a> }
                  @if (p.state === 'queued') { <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" (click)="cancel(p)">{{ s.cancel }}</button> }
                  @if (p.state === 'ready' && canExport) {
                    <button type="button" class="ww-btn ww-btn-sm" [disabled]="verifying() === p.id" [attr.aria-label]="verifyLabel(p)" (click)="verify(p)">{{ r3.verify }}</button>
                  }
                  @if (verified()[p.id]; as v) { <p [class]="v.ok ? 'ww-hint' : 'ww-error'" role="status" data-testid="packet-verify">{{ v.text }}</p> }
                </td>
              </tr>
            }
          </tbody></table></div>
      }
    </section>
  `,
})
export class PacketsPage implements OnInit {
  readonly c = rpt.common;
  readonly s = rpt4.packets;
  readonly f = REPORTS_FORMS;
  readonly types = TYPES;
  readonly r6 = s6.packets;
  readonly r3 = rr3.copy;
  /** Run 12 R6 (SAF-69): the label of a packet kind (the RPT-17 kinds' own, then the pack record kinds'; Run 15 R3: the inspection copy). */
  typeLabel = (t: string) => (this.s.types as Record<string, string>)[t] ?? s6.packets.types[t] ?? (t === 'inspection_set' ? rr3.copy.typeLabel : t === 'instrument' ? food.r8.packet.kind : t); // Run 15 R8 (FDA-52): kind instrument
  /** Run 12 R6 (SAF-69): a kind chosen from its record (procedure, pack record, permit, certification). */
  readonly handed = computed(() => HANDED.includes(this.type()));
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly toast = inject(Toast);
  private readonly route = inject(ActivatedRoute);
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  /** Run 15 R3 (E7, E8): the inspection copy request and the verify action need records.export. */
  readonly canExport = this.session.can('records.export');
  readonly verifying = signal<string | null>(null);
  readonly verified = signal<Record<string, { ok: boolean; text: string }>>({});
  countsText = (c: Completeness) => fmt(rr3.copy.counts, { included: c.included, excluded: c.excluded, signatures: c.signatures });
  reasonsText = (c: Completeness) => fmt(rr3.copy.reasons, { codes: c.reasons.join(', ') });
  verifyLabel = (p: Packet) => fmt(rr3.copy.verifyLabel, { name: (this.typeLabel(p.type) + ' ' + p.number).trim() });
  private readonly attempt = new OpAttempt();
  private readonly cancelAttempt = new OpAttempt();
  private timer: ReturnType<typeof setTimeout> | null = null;
  private gone = false;

  readonly type = signal<RecordType>('work_order');
  readonly number = signal('');
  readonly readable = signal(true);
  readonly electronic = signal(true);
  /** The record a detail screen handed over (?record=type:id) and the number it was shown with. */
  readonly prefilled = signal<{ type: RecordType; id: string; number: string } | null>(null);
  readonly errs = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly actFailure = signal<string | null>(null);
  readonly busy = signal(false);
  readonly mine = signal<Packet[]>([]);
  readonly local = signal<Packet[]>([]);
  readonly packets = computed(() => [...this.local(), ...this.mine().filter((m) => !this.local().some((l) => l.id === m.id))]);
  readonly prefilledText = computed(() => {
    const p = this.prefilled();
    return p && p.type === this.type() && p.number === this.number().trim() ? `${this.typeLabel(p.type)} ${p.number}` : '';
  });

  private readonly zone = computed(() => this.session.me()?.organization?.defaultTimeZone ?? 'UTC');
  when = (iso: string) => formatWhen(iso, this.zone());
  kept = (iso: string) => fmt(this.s.kept, { when: formatWhen(iso, this.zone()).slice(0, 10) });
  size = sizeText;
  fileOf = (id: string) => `/api/v1/exports/${encodeURIComponent(id)}/file`;

  constructor() {
    inject(DestroyRef).onDestroy(() => {
      this.gone = true;
      if (this.timer) clearTimeout(this.timer);
    });
  }

  ngOnInit(): void {
    const ref = recordRef(this.route.snapshot.queryParamMap.get('record'));
    if (ref) void this.prefill(ref.type as RecordType, ref.id, this.route.snapshot.queryParamMap.get('label'));
    this.api.get<unknown>('/reports/packets').then(
      (l) => this.mine.set(itemsOf<PacketListItem>(l).map((x) => ({
        id: x.id, type: x.recordType, number: x.recordNumber ?? '', state: x.status, bytes: null, requestedAt: x.requestedAt, expiresAt: x.expiresAt, download: x.downloadLink,
      }))),
      () => this.mine.set([]),
    );
  }

  private async prefill(type: RecordType, id: string, label: string | null = null): Promise<void> {
    this.type.set(type);
    // Run 12 R6 (SAF-69): a kind chosen from its record shows the label the record screen handed over (or the id); nothing is read here
    const one = ONE[type];
    if (!one || HANDED.includes(type)) {
      const n = (label ?? '').trim().slice(0, 80) || id;
      this.prefilled.set({ type, id, number: n });
      this.number.set(n);
      return;
    }
    try {
      const r = await this.api.get<Record<string, unknown>>(`${one}${encodeURIComponent(id)}`);
      const n = numbersOf(r)[0] ?? id;
      this.prefilled.set({ type, id, number: n });
      this.number.set(n);
    } catch {
      this.prefilled.set({ type, id, number: id });
      this.number.set(id);
    }
  }

  drop(key: string): void {
    if (!(key in this.errs())) return;
    const next = { ...this.errs() };
    delete next[key];
    this.errs.set(next);
  }

  clear(): void {
    this.dirty.clear(this.f.packet);
    this.number.set('');
    this.prefilled.set(null);
    this.errs.set({});
    this.failure.set(null);
  }

  /** The record id of the typed number: the hand-over of a detail screen, else an exact match in the record's own list (visible records only). */
  private async resolve(type: RecordType, number: string): Promise<string | null> {
    const p = this.prefilled();
    if (p && p.type === type && p.number === number) return p.id;
    const l = LIST[type];
    if (!l) return null; // Run 12 R6: a kind chosen from its record has no number to look up
    const body = await this.api.get<unknown>(l.path, { [l.q]: number, pageSize: 25 });
    const want = number.toLowerCase();
    const hit = itemsOf<Record<string, unknown>>(body).find((x) => numbersOf(x).some((n) => n.toLowerCase() === want));
    return typeof hit?.['id'] === 'string' ? (hit['id'] as string) : null;
  }

  async create(): Promise<void> {
    if (this.busy()) return;
    const number = this.number().trim();
    const errs: Record<string, string> = {};
    if (!number) errs['number'] = this.s.numberRequired;
    const formats = [...(this.readable() ? ['readable'] : []), ...(this.electronic() ? ['electronic'] : [])];
    if (!formats.length) errs['formats'] = this.s.formatsRequired;
    this.failure.set(null);
    if (Object.keys(errs).length) {
      this.errs.set(errs);
      return;
    }
    const type = this.type();
    this.busy.set(true);
    try {
      let id: string | null;
      try {
        id = await this.resolve(type, number);
      } catch (x) {
        if (!(x instanceof ApiError)) throw x;
        this.failure.set(detailOf(x, this.c.failed));
        return;
      }
      if (!id) {
        this.errs.set({ number: HANDED.includes(type) ? this.r6.handOver : fmt(this.s.notFound, { type: this.typeLabel(type).toLowerCase(), number }) });
        return;
      }
      const body = { kind: 'record_packet', entityType: type, entityId: id, formats };
      const r = await this.op.post<{ id: string; status: string }>('/exports', body, this.attempt.op(body));
      this.attempt.done();
      const p: Packet = { id: r.id, type, number, state: r.status ?? 'queued', bytes: null, requestedAt: new Date().toISOString(), expiresAt: null, download: null };
      this.local.update((l) => [p, ...l]);
      this.dirty.clear(this.f.packet);
      this.number.set('');
      this.prefilled.set(null);
      this.toast.show(fmt(this.s.queued, { record: `${this.typeLabel(type)} ${number}` }));
      void this.read(r.id);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      const fe = fieldErrors(x);
      if (fe['entityId'] || fe['entityType']) this.errs.set({ number: fe['entityId'] ?? fe['entityType'] });
      else if (fe['formats']) this.errs.set({ formats: fe['formats'] });
      else this.failure.set(detailOf(x, this.c.failed));
    } finally {
      this.busy.set(false);
    }
  }

  /** GET /exports/{id}: the server's state; polled every 5 seconds while the job is queued or being prepared. */
  private async read(id: string): Promise<void> {
    if (this.timer) clearTimeout(this.timer);
    this.timer = null;
    try {
      const v = await this.api.get<PacketView>(`/exports/${encodeURIComponent(id)}`);
      this.update(id, { state: v.state, bytes: v.bytes ?? null, completeness: packetCompleteness(v) });
      if (OPEN.has(v.state) && !this.gone) this.timer = setTimeout(() => void this.read(id), 5000);
    } catch {
      if (!this.gone) this.timer = setTimeout(() => void this.read(id), 15000);
    }
  }

  private update(id: string, o: Partial<Packet>): void {
    this.local.update((l) => l.map((p) => (p.id === id ? { ...p, ...o } : p)));
    this.mine.update((l) => l.map((p) => (p.id === id ? { ...p, ...o } : p)));
  }

  /** Run 15 R3 (E7): an inspection copy queued by the request section joins the list and is read until it is ready. */
  queuedSet(q: { id: string; status: string }): void {
    const p: Packet = { id: q.id, type: 'inspection_set', number: '', state: q.status, bytes: null, requestedAt: new Date().toISOString(), expiresAt: null, download: null };
    this.local.update((l) => [p, ...l.filter((x) => x.id !== q.id)]);
    this.toast.show(rr3.copy.queued);
    void this.read(q.id);
  }

  /** Run 15 R3 (REC-37, E8): POST /packets/{id}/verify re-hashes the stored packet; the result names the entries that do not match. */
  async verify(p: Packet): Promise<void> {
    if (this.verifying()) return;
    this.verifying.set(p.id);
    try {
      const v = verifyResult(await this.api.post<unknown>(`/packets/${encodeURIComponent(p.id)}/verify`, {}));
      const ok = v.passed && !v.mismatches.length;
      const text = ok ? fmt(rr3.copy.verifyPassed, { n: v.filesChecked }) : fmt(rr3.copy.verifyFailed, { n: v.filesChecked, list: v.mismatches.join(', ') });
      this.verified.update((m) => ({ ...m, [p.id]: { ok, text } }));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.verified.update((m) => ({ ...m, [p.id]: { ok: false, text: refusalText(x, rr3.copy.verifyRefused) } }));
    } finally {
      this.verifying.set(null);
    }
  }

  async cancel(p: Packet): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.actFailure.set(null);
    try {
      const v = await this.op.post<PacketView>(`/exports/${encodeURIComponent(p.id)}/cancel`, {}, this.cancelAttempt.op({ id: p.id }));
      this.cancelAttempt.done();
      this.update(p.id, { state: v?.state ?? 'cancelled' });
      this.toast.show(this.s.cancelled);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.cancelAttempt.done(x);
      this.actFailure.set(detailOf(x, this.c.failed));
    } finally {
      this.busy.set(false);
    }
  }
}
