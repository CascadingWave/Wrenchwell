import { ChangeDetectionStrategy, Component, untracked, OnDestroy, effect, inject, input, output, signal } from '@angular/core';
import { Api } from '../../core/api';
import { Saved } from '../../shell/feedback';
import { OperationIds, listOf, sentence } from '../identity/r4-models';

/**
 * Run 9 R6 (PEN-41, PEN-42, PEN-45; D19, D27, D30): the Couplings, Valid through and Readings cards of the asset detail. Lazy only (imported by
 * the asset detail chunk, never by the shell); the words live here, inline, because the initial bundle has no room.
 */
export const R6_ASSET_TEXT = {
  couplings: 'Couplings', noCouplings: 'This asset is not coupled to another asset.', partner: 'Partner', started: 'Started on', ended: 'Ended on', note: 'Note',
  open: 'Open', add: 'Add coupling', end: 'End', endCoupling: 'End coupling', endName: 'End coupling with {tag}', cancel: 'Cancel', req: 'Required', opt: 'Optional',
  partnerHint: 'Type at least 3 characters of the tag or name, then choose the asset.', searching: 'Searching...', noMatch: 'No asset matches.',
  partnerRequired: 'Choose the partner asset.', startRequired: 'Give the start date.', endRequired: 'Give the end date.', endReason: 'Reason',
  saving: 'Saving...', added: 'Coupling added.', endedDone: 'Coupling ended.', failed: 'The change was not saved. Try again.', loadFailed: 'The couplings could not be loaded.',
  couplingNote: 'While two assets are coupled, the timeline can show the partner\'s history of that period.',
  validity: 'Valid through', noValidity: 'No valid-through date is derived for this asset yet.', validLine: '{type}, valid through {date}', daysLeft: '{n} days left',
  expired: 'Expired {n} days ago', dueToday: 'Due today', derivedNote: 'Derived from the closed records of the asset; it cannot be edited here.', validityFailed: 'The valid-through dates could not be loaded.',
  // Run 13 R3 close (F1282, FLT-39-AC1): a record type whose latest report has a failed component (GET /assets/{id}/validity notPassed)
  notPassedLine: '{type}: not passed ({failing})',
  readings: 'Readings', from: 'From', to: 'To', show: 'Show', readingsIntro: 'Readings taken with this instrument, by date range (at most 366 days).',
  order: 'Work order', step: 'Step', value: 'Value', at: 'Taken', by: 'By', inTol: 'In tolerance', yes: 'Yes', no: 'No', amended: 'amended',
  noReadings: 'No readings in this range.', more: 'More', rangeRequired: 'Give both dates.', readingsFailed: 'The readings could not be loaded.',
};

const fill = (t: string, v: Record<string, string | number>) => t.replace(/\{(\w+)\}/g, (_, k) => String(v[k] ?? ''));

/** The calendar date of now in a site's zone (yyyy-MM-dd). */
export function siteToday(zone: string | null | undefined): string {
  try {
    return new Intl.DateTimeFormat('en-CA', { timeZone: zone || 'UTC', year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date());
  } catch {
    return new Date().toISOString().slice(0, 10);
  }
}

export interface CouplingView {
  id: string; assetId?: string; partnerAssetId: string; partnerTag: string; partnerName?: string | null; startedOn: string; endedOn: string | null;
  couplingKindValueId?: string | null; note: string | null; endReason?: string | null; open?: boolean; rowVersion: number;
}
export interface ValidityItem {
  id: string; recordType: string; recordTypeLabel: string; validThrough: string; daysLeft: number; sourceRecordId: string; sourceKind?: string; derivationCode: string;
  performedOn?: string | null;
}
/** Run 13 R3 close (F1282, FLT-39-AC1): a record type whose latest report has a failed component (validity answer notPassed). */
export interface NotPassedItem { recordType: string; recordTypeLabel: string; state: string; recordId: string; inspectionDate?: string | null; failing: string[] }
export interface InstrumentReading {
  readingId: string; source: string; workOrderId: string; workOrderNumber: string; stepName: string; value: string | null; unit: string | null; occurredAtLocal: string;
  inTolerance: boolean | null; performerName: string | null; instrumentReason: string | null; amended: boolean;
}
interface AssetHit { id: string; tag: string; name: string }

/**
 * PEN-41 (T2): the couplings of the asset (either asset of the pair reads them). With assets.edit (and the asset's own edit permission)
 * "Add coupling" opens form coupling (Partner from an asset search, Started on, Ended on, Note; POST with an X-Client-Operation-Id) and an
 * open row offers End (form coupling-end with Ended on and an optional reason; PUT .../end with the row version). The server's refusal sentence
 * (409 coupling_overlap, 422 coupling_start_in_future, ...) is shown as given inside the form.
 */
@Component({
  selector: 'ww-asset-couplings',
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.cpl-list{list-style:none;margin:0;padding:0}.cpl-list>li{margin:0;padding:0}
    .cpl-opts{list-style:none;margin:4px 0 0;padding:0;border:1px solid var(--ww-border, currentColor);max-height:220px;overflow:auto}
    .cpl-opts button{display:block;width:100%;text-align:left;background:none;border:0;padding:6px 8px;cursor:pointer;font:inherit;color:inherit}
    .cpl-opts button:hover,.cpl-opts button:focus{background:var(--ww-surface-2, rgba(0,0,0,.06))}`],
  template: `
    <section class="ww-card" id="t-couplings">
      <h2 id="t-couplings-h" tabindex="-1">{{ s.couplings }}</h2>
      <p class="ww-hint">{{ s.couplingNote }}</p>
      @if (loadFailed()) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ loadFailed() }}</p></div> }
      @if (items().length) {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.couplings }}</caption>
          <thead><tr><th scope="col">{{ s.partner }}</th><th scope="col">{{ s.started }}</th><th scope="col">{{ s.ended }}</th><th scope="col">{{ s.note }}</th><th scope="col"><span class="ww-sr">{{ s.end }}</span></th></tr></thead>
          <tbody>@for (c of items(); track c.id) {
            <tr><td>{{ c.partnerTag }}@if (c.partnerName) { <span class="ww-hint"> {{ c.partnerName }}</span> }</td><td>{{ c.startedOn }}</td>
              <td>{{ c.endedOn ?? s.open }}</td><td>{{ c.note ?? '' }}@if (c.endReason) { <span class="ww-hint"> {{ c.endReason }}</span> }</td>
              <td>@if (canEdit() && !c.endedOn) {
                <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" [attr.aria-label]="endName(c)" (click)="startEnd(c)">{{ s.end }}</button>
              }
              @if (ending()?.id === c.id) {
                <form class="ww-form" data-ww-form="coupling-end" [attr.aria-label]="endName(c)" (submit)="$event.preventDefault(); end(c)" novalidate>
                  <div class="ww-field" [class.is-invalid]="!!errors()['endedOn']"><label for="cpl-end-on">{{ s.ended }} <span class="ww-req">{{ s.req }}</span></label>
                    <input class="ww-input" id="cpl-end-on" name="cpl-end-on" type="date" [value]="endedOn()" (input)="endedOn.set($any($event.target).value)" (change)="endedOn.set($any($event.target).value)"
                      [attr.aria-invalid]="!!errors()['endedOn']" aria-describedby="cpl-end-on-e" />
                    @if (errors()['endedOn']) { <span class="ww-error" id="cpl-end-on-e">{{ errors()['endedOn'] }}</span> }</div>
                  <div class="ww-field"><label for="cpl-end-r">{{ s.endReason }} <span class="ww-req">{{ s.opt }}</span></label>
                    <input class="ww-input" id="cpl-end-r" name="cpl-end-r" maxlength="500" [value]="endReason()" (input)="endReason.set($any($event.target).value)" /></div>
                  @if (formFailure()) { <p class="ww-error" role="alert">{{ formFailure() }}</p> }
                  <div class="ww-formfoot"><button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.endCoupling }}</button>
                    <button type="button" class="ww-btn" (click)="ending.set(null)">{{ s.cancel }}</button></div>
                </form>
              }</td></tr>
          }</tbody></table></div>
      } @else if (loaded()) { <p class="ww-muted">{{ s.noCouplings }}</p> }
      @if (canEdit()) {
        @if (adding()) {
          <form class="ww-form" data-ww-form="coupling" [attr.aria-label]="s.add" (submit)="$event.preventDefault(); add()" novalidate>
            <div class="ww-field" [class.is-invalid]="!!errors()['partner']"><label for="cpl-partner">{{ s.partner }} <span class="ww-req">{{ s.req }}</span></label>
              <input class="ww-input" id="cpl-partner" name="cpl-partner" type="search" autocomplete="off" role="combobox" aria-controls="cpl-opts" [attr.aria-expanded]="hits().length > 0"
                [value]="query()" (input)="typed($any($event.target).value)" (keydown.enter)="$event.preventDefault(); search()"
                [attr.aria-invalid]="!!errors()['partner']" aria-describedby="cpl-partner-h cpl-partner-e" />
              <span class="ww-hint" id="cpl-partner-h">{{ s.partnerHint }}</span>
              @if (hits().length) {
                <ul class="cpl-opts" id="cpl-opts" role="listbox" [attr.aria-label]="s.partner">
                  @for (h of hits(); track h.id) { <li role="presentation"><button type="button" role="option" [attr.aria-selected]="picked()?.id === h.id" (click)="pick(h)">{{ h.tag }} {{ h.name }}</button></li> }
                </ul>
              }
              <span class="ww-hint" role="status" aria-live="polite">{{ searching() ? s.searching : noMatch() ? s.noMatch : '' }}</span>
              @if (errors()['partner']) { <span class="ww-error" id="cpl-partner-e">{{ errors()['partner'] }}</span> }</div>
            <div class="ww-grid2">
              <div class="ww-field" [class.is-invalid]="!!errors()['startedOn']"><label for="cpl-start">{{ s.started }} <span class="ww-req">{{ s.req }}</span></label>
                <input class="ww-input" id="cpl-start" name="cpl-start" type="date" [value]="startedOn()" (input)="startedOn.set($any($event.target).value)" (change)="startedOn.set($any($event.target).value)"
                  [attr.aria-invalid]="!!errors()['startedOn']" aria-describedby="cpl-start-e" />
                @if (errors()['startedOn']) { <span class="ww-error" id="cpl-start-e">{{ errors()['startedOn'] }}</span> }</div>
              <div class="ww-field"><label for="cpl-endon">{{ s.ended }} <span class="ww-req">{{ s.opt }}</span></label>
                <input class="ww-input" id="cpl-endon" name="cpl-endon" type="date" [value]="newEndedOn()" (input)="newEndedOn.set($any($event.target).value)" (change)="newEndedOn.set($any($event.target).value)" /></div>
            </div>
            <div class="ww-field"><label for="cpl-note">{{ s.note }} <span class="ww-req">{{ s.opt }}</span></label>
              <textarea class="ww-textarea" id="cpl-note" name="cpl-note" maxlength="1000" [value]="note()" (input)="note.set($any($event.target).value)"></textarea></div>
            @if (formFailure()) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ formFailure() }}</p></div> }
            @if (busy()) { <div role="status" class="ww-loading">{{ s.saving }}</div> }
            <div class="ww-formfoot"><button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.add }}</button>
              <button type="button" class="ww-btn" (click)="adding.set(false)">{{ s.cancel }}</button></div>
          </form>
        } @else {
          <div class="ww-actions"><button type="button" class="ww-btn" (click)="openAdd()">{{ s.add }}</button></div>
        }
      }
    </section>
  `,
})
export class AssetCouplingsCard implements OnDestroy {
  readonly assetId = input.required<string>();
  /** Run 13 R1: a coupling was started or ended (the vehicle record reloads its units coupled today). */
  readonly changed = output<void>();
  readonly zone = input<string | null | undefined>('UTC');
  /** The asset's own edit permission (permissions.canEdit) and assets.edit. */
  readonly editable = input(false);

  readonly s = R6_ASSET_TEXT;
  private readonly api = inject(Api);
  private readonly saved = inject(Saved);
  private readonly ops = new OperationIds();
  readonly items = signal<CouplingView[]>([]);
  readonly loaded = signal(false);
  readonly loadFailed = signal<string | null>(null);
  readonly adding = signal(false);
  readonly ending = signal<CouplingView | null>(null);
  readonly busy = signal(false);
  readonly errors = signal<Record<string, string>>({});
  readonly formFailure = signal<string | null>(null);
  readonly query = signal('');
  readonly hits = signal<AssetHit[]>([]);
  readonly picked = signal<AssetHit | null>(null);
  readonly searching = signal(false);
  readonly noMatch = signal(false);
  readonly startedOn = signal('');
  readonly newEndedOn = signal('');
  readonly note = signal('');
  readonly endedOn = signal('');
  readonly endReason = signal('');
  private timer: ReturnType<typeof setTimeout> | null = null;

  canEdit = () => this.editable();
  endName = (c: CouplingView) => fill(this.s.endName, { tag: c.partnerTag });

  constructor() {
    effect(() => {
      const id = this.assetId();
      untracked(() => { if (id) void this.load(id); });
    });
  }

  async load(id = this.assetId()): Promise<void> {
    try {
      const r = await this.api.get<unknown>(`/assets/${id}/couplings`);
      this.items.set(listOf<CouplingView>(r));
      this.loadFailed.set(null);
    } catch (x) {
      this.loadFailed.set(sentence(x, this.s.loadFailed));
    } finally {
      this.loaded.set(true);
    }
  }

  openAdd(): void {
    this.errors.set({});
    this.formFailure.set(null);
    this.query.set('');
    this.hits.set([]);
    this.picked.set(null);
    this.startedOn.set(siteToday(this.zone()));
    this.newEndedOn.set('');
    this.note.set('');
    this.adding.set(true);
  }

  typed(v: string): void {
    this.query.set(v);
    this.picked.set(null);
    this.noMatch.set(false);
    if (this.timer) clearTimeout(this.timer);
    if (v.trim().length >= 3) this.timer = setTimeout(() => void this.search(), 300);
    else this.hits.set([]);
  }

  async search(): Promise<void> {
    if (this.timer) clearTimeout(this.timer);
    const q = this.query().trim();
    if (!q) return;
    this.searching.set(true);
    try {
      const page = await this.api.get<unknown>('/assets', { search: q, page: 1, pageSize: 20 });
      const list = listOf<AssetHit>(page).filter((a) => a.id !== this.assetId());
      this.hits.set(list);
      this.noMatch.set(list.length === 0);
    } catch {
      this.hits.set([]);
      this.noMatch.set(true);
    } finally {
      this.searching.set(false);
    }
  }

  pick(h: AssetHit): void {
    this.picked.set(h);
    this.query.set(`${h.tag} ${h.name}`);
    this.hits.set([]);
    this.noMatch.set(false);
  }

  /** The picked asset; else a typed exact tag of the last search; else the typed text itself (a pasted asset id). */
  private partnerId(): string | null {
    if (this.picked()) return this.picked()!.id;
    const q = this.query().trim();
    if (!q) return null;
    return this.hits().find((h) => h.tag.toLowerCase() === q.toLowerCase())?.id ?? q;
  }

  async add(): Promise<void> {
    if (this.busy()) return;
    this.formFailure.set(null);
    const partner = this.partnerId();
    const e: Record<string, string> = {};
    if (!partner) e['partner'] = this.s.partnerRequired;
    if (!this.startedOn()) e['startedOn'] = this.s.startRequired;
    this.errors.set(e);
    if (Object.keys(e).length) return;
    const body = { partnerAssetId: partner, startedOn: this.startedOn(), endedOn: this.newEndedOn() || null, couplingKindValueId: null, note: this.note().trim() || null };
    this.busy.set(true);
    try {
      await this.ops.run('coupling', (h) => this.api.post(`/assets/${this.assetId()}/couplings`, body, h));
      this.adding.set(false);
      this.saved.saved(this.s.added);
      await this.load();
      this.changed.emit();
    } catch (x) {
      this.formFailure.set(sentence(x, this.s.failed));
    } finally {
      this.busy.set(false);
    }
  }

  startEnd(c: CouplingView): void {
    this.errors.set({});
    this.formFailure.set(null);
    this.endedOn.set(siteToday(this.zone()));
    this.endReason.set('');
    this.ending.set(c);
  }

  async end(c: CouplingView): Promise<void> {
    if (this.busy()) return;
    this.formFailure.set(null);
    if (!this.endedOn()) {
      this.errors.set({ endedOn: this.s.endRequired });
      return;
    }
    this.errors.set({});
    this.busy.set(true);
    try {
      await this.api.put(`/assets/${this.assetId()}/couplings/${c.id}/end`, { endedOn: this.endedOn(), reason: this.endReason().trim() || null, rowVersion: c.rowVersion });
      this.ending.set(null);
      this.saved.saved(this.s.endedDone);
      await this.load();
      this.changed.emit();
    } catch (x) {
      this.formFailure.set(sentence(x, this.s.failed));
    } finally {
      this.busy.set(false);
    }
  }

  ngOnDestroy(): void {
    if (this.timer) clearTimeout(this.timer);
  }
}

/** PEN-42 (T3, D30): the derived valid-through dates of the asset; read only, no input of any kind. */
@Component({
  selector: 'ww-asset-validity',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section class="ww-card" id="t-validity">
      <h2 id="t-validity-h" tabindex="-1">{{ s.validity }}</h2>
      @if (failed()) { <p class="ww-error" role="alert">{{ failed() }}</p> }
      @if (items().length) {
        <ul>@for (v of items(); track v.id) { <li>{{ line(v) }} <span class="ww-hint">({{ left(v) }})</span></li> }</ul>
      } @else if (loaded() && !notPassed().length) { <p class="ww-muted">{{ s.noValidity }}</p> }
      <!-- Run 13 R3 close (F1282, FLT-39-AC1): one line per record type not passed, naming the failing components -->
      @if (notPassed().length) {
        <ul data-validity="not-passed">@for (n of notPassed(); track n.recordType) { <li>{{ notPassedLine(n) }}</li> }</ul>
      }
      <p class="ww-hint">{{ s.derivedNote }}</p>
    </section>
  `,
})
export class AssetValidityCard {
  readonly assetId = input.required<string>();
  readonly s = R6_ASSET_TEXT;
  private readonly api = inject(Api);
  readonly items = signal<ValidityItem[]>([]);
  /** Run 13 R3 close (F1282): the not-passed record types of the answer (absent from an older server: none). */
  readonly notPassed = signal<NotPassedItem[]>([]);
  readonly loaded = signal(false);
  readonly failed = signal<string | null>(null);

  line = (v: ValidityItem) => fill(this.s.validLine, { type: v.recordTypeLabel, date: v.validThrough });
  notPassedLine = (n: NotPassedItem) => fill(this.s.notPassedLine, { type: n.recordTypeLabel || n.recordType, failing: (n.failing ?? []).join(', ') });
  left = (v: ValidityItem) => (v.daysLeft > 0 ? fill(this.s.daysLeft, { n: v.daysLeft }) : v.daysLeft === 0 ? this.s.dueToday : fill(this.s.expired, { n: -v.daysLeft }));

  constructor() {
    effect(() => {
      const id = this.assetId();
      untracked(() => { if (id) void this.load(id); });
    });
  }

  private async load(id: string): Promise<void> {
    try {
      const answer = await this.api.get<unknown>(`/assets/${id}/validity`);
      this.items.set(listOf<ValidityItem>(answer));
      const np = (answer as { notPassed?: unknown } | null)?.notPassed;
      this.notPassed.set(Array.isArray(np) ? (np as NotPassedItem[]) : []);
      this.failed.set(null);
    } catch (x) {
      this.failed.set(sentence(x, this.s.validityFailed));
    } finally {
      this.loaded.set(true);
    }
  }
}

/** PEN-45-AC1 (T6): the readings taken with a measuring instrument, by date range (GET /instruments/{id}/readings?from=&to=&page=). */
@Component({
  selector: 'ww-instrument-readings',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section class="ww-card" id="t-readings">
      <h2 id="t-readings-h" tabindex="-1">{{ s.readings }}</h2>
      <p class="ww-hint">{{ s.readingsIntro }}</p>
      <form class="ww-filters" role="search" [attr.aria-label]="s.readings" (submit)="$event.preventDefault(); show(1)" novalidate>
        <div class="ww-field"><label for="rdg-from">{{ s.from }}</label>
          <input class="ww-input" id="rdg-from" name="rdg-from" type="date" [value]="from()" (input)="from.set($any($event.target).value)" (change)="from.set($any($event.target).value)" /></div>
        <div class="ww-field"><label for="rdg-to">{{ s.to }}</label>
          <input class="ww-input" id="rdg-to" name="rdg-to" type="date" [value]="to()" (input)="to.set($any($event.target).value)" (change)="to.set($any($event.target).value)" /></div>
        <button type="submit" class="ww-btn">{{ s.show }}</button>
      </form>
      @if (failure()) { <p class="ww-error" role="alert">{{ failure() }}</p> }
      @if (rows(); as list) {
        @if (list.length) {
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.readings }}</caption>
            <thead><tr><th scope="col">{{ s.order }}</th><th scope="col">{{ s.step }}</th><th scope="col">{{ s.value }}</th><th scope="col">{{ s.at }}</th><th scope="col">{{ s.inTol }}</th><th scope="col">{{ s.by }}</th></tr></thead>
            <tbody>@for (r of list; track r.readingId) {
              <tr><td>{{ r.workOrderNumber }}</td><td>{{ r.stepName }}</td><td>{{ r.value ?? '' }} {{ r.unit ?? '' }}@if (r.amended) { <span class="ww-hint"> ({{ s.amended }})</span> }</td>
                <td>{{ r.occurredAtLocal }}</td><td>{{ r.inTolerance === null ? '' : r.inTolerance ? s.yes : s.no }}</td>
                <td>{{ r.performerName ?? '' }}@if (r.instrumentReason) { <span class="ww-hint"> {{ r.instrumentReason }}</span> }</td></tr>
            }</tbody></table></div>
          @if (hasMore()) { <div class="ww-actions"><button type="button" class="ww-btn" (click)="show(page() + 1)">{{ s.more }}</button></div> }
        } @else { <p class="ww-muted">{{ s.noReadings }}</p> }
      }
    </section>
  `,
})
export class InstrumentReadingsCard {
  readonly assetId = input.required<string>();
  readonly s = R6_ASSET_TEXT;
  private readonly api = inject(Api);
  readonly from = signal('');
  readonly to = signal('');
  readonly rows = signal<InstrumentReading[] | null>(null);
  readonly page = signal(1);
  readonly hasMore = signal(false);
  readonly failure = signal<string | null>(null);

  async show(page: number): Promise<void> {
    this.failure.set(null);
    if (!this.from() || !this.to()) {
      this.failure.set(this.s.rangeRequired);
      return;
    }
    try {
      const r = await this.api.get<{ items?: InstrumentReading[]; page?: number; hasMore?: boolean }>(`/instruments/${this.assetId()}/readings`, { from: this.from(), to: this.to(), page });
      const items = listOf<InstrumentReading>(r);
      this.rows.set(page > 1 ? [...(this.rows() ?? []), ...items] : items);
      this.page.set(r?.page ?? page);
      this.hasMore.set(!!r?.hasMore);
    } catch (x) {
      this.failure.set(sentence(x, this.s.readingsFailed));
    }
  }
}
