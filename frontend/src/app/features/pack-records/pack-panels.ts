import { ChangeDetectionStrategy, Component, computed, effect, inject, input, output, signal } from '@angular/core';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { saf } from '../../core/strings/safety';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { ExactPipe, FriendlyPipe } from '../../shell/when';
import { WoDialog } from '../work-orders/dialog';
import { EntryKindDef, PackLayout, entryKindsOf, itemsOf, keepsOperation, messageOf, operationId } from './pack-models';
import { PackFields, fieldErrors, wireFields } from './pack-pages';

/** GET /pack-records/{id}/links (Run 12 R1c, S5b). */
export interface PackLink {
  id: string;
  linkKind: string;
  targetId: string;
  targetRevisionNo: number | null;
  role: string | null;
  createdAt: string;
  createdBy: string;
  endedAt: string | null;
  endedBy: string | null;
  endedReason: string | null;
}

/** GET /pack-records/{id}/entries (Run 12 R1c, S5c). */
export interface PackEntry {
  id: string;
  entryKind: string;
  seq: number;
  fields: Record<string, string | null>;
  status: string;
  occurredAt?: string | null;
  postLock?: boolean;
  statusReason?: string | null;
}

const LINK_KINDS = ['work_order', 'asset', 'permit', 'document', 'document_revision', 'pack_record', 'inspection', 'incident', 'review_task'];
const REASON_MIN = 3;
const REASON_MAX = 500;
const UUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

/** The field messages of a refused entry write: "fields.<code>" or "<code>" keys under the dialog field, the rest null. */
function entryFieldErrors(e: unknown, kind: EntryKindDef | null): Record<string, string> {
  if (!(e instanceof ApiError) || !kind) return {};
  const out: Record<string, string> = {};
  for (const [k, v] of Object.entries(e.fieldErrors())) {
    const code = k.startsWith('fields.') ? k.slice(7) : k;
    if (kind.fields.some((f) => f.code === code)) out[code] = v;
  }
  return out;
}

/**
 * Run 12 R1e (SAF-23, S5b; spec R1 section 6): the links panel of a pack record (generic detail; later rounds reuse it): kind, target,
 * revision, role, added and ended; Add link (linkKind, targetId, optional revision and role) and End link with a reason, each with a client
 * operation id kept only for the retry of an answer that was not definitive. Offered by pack_records.edit; a locked or closed record only reads.
 */
@Component({
  selector: 'ww-pack-links',
  imports: [WoDialog, FriendlyPipe, ExactPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section class="ww-card" aria-labelledby="pl-h"><h2 id="pl-h">{{ s.links }}</h2>
      @if (error()) { <p class="ww-error" role="alert">{{ error() }}</p> }
      @if (links().length) {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.linksCaption }}</caption>
          <thead><tr><th scope="col">{{ s.linkKind }}</th><th scope="col">{{ s.target }}</th><th scope="col">{{ s.targetRevision }}</th><th scope="col">{{ s.role }}</th>
            <th scope="col">{{ s.added }}</th><th scope="col">{{ s.endedAt }}</th>@if (editable()) { <th scope="col"><span class="ww-sr">{{ s.endLink }}</span></th> }</tr></thead>
          <tbody>@for (l of links(); track l.id; let n = $index) {
            <tr><td>{{ kindLabel(l.linkKind) }}</td><td><code>{{ l.targetId }}</code></td><td>{{ l.targetRevisionNo ?? c.dash }}</td><td>{{ l.role ?? c.dash }}</td>
              <td><time [attr.datetime]="l.createdAt" [title]="l.createdAt | exact">{{ l.createdAt | friendly }}</time></td>
              <td>@if (l.endedAt) { <time [attr.datetime]="l.endedAt" [title]="l.endedAt | exact">{{ l.endedAt | friendly }}</time> @if (l.endedReason) { <br /><span class="ww-muted">{{ l.endedReason }}</span> } } @else { {{ c.dash }} }</td>
              @if (editable()) { <td>@if (!l.endedAt) { <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="endName(n)" (click)="openEnd(l)">{{ s.endLink }}</button> }</td> }</tr>
          }</tbody></table></div>
      } @else { <p class="ww-muted">{{ s.linksNone }}</p> }
      @if (editable()) { <div class="ww-actions"><button type="button" class="ww-btn" (click)="openAdd()">{{ s.addLink }}</button></div> }
    </section>
    @if (dialog() === 'add') {
      <ww-wo-dialog [heading]="s.addLinkTitle" (dismissed)="close()">
        <form data-ww-form="pack-link" class="ww-form" (submit)="$event.preventDefault(); add()" novalidate>
          @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ f }}</p></div> }
          <div class="ww-field" [class.is-invalid]="err()['linkKind']"><label for="pl-kind">{{ s.linkKind }} <span class="ww-req">{{ c.req }}</span></label>
            <select class="ww-select" id="pl-kind" name="linkKind" [attr.aria-invalid]="err()['linkKind'] ? 'true' : null" [attr.aria-describedby]="err()['linkKind'] ? 'pl-kind-e' : null" (change)="kind.set($any($event.target).value)">
              <option value="" [selected]="!kind()">{{ c.choose }}</option>
              @for (k of kinds; track k) { <option [value]="k" [selected]="kind() === k">{{ kindLabel(k) }}</option> }
            </select>@if (err()['linkKind']) { <span class="ww-error" id="pl-kind-e">{{ err()['linkKind'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="err()['targetId']"><label for="pl-target">{{ s.target }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="pl-target" name="targetId" maxlength="36" [value]="target()" [attr.aria-invalid]="err()['targetId'] ? 'true' : null" [attr.aria-describedby]="err()['targetId'] ? 'pl-target-e' : null" (input)="target.set($any($event.target).value)" />
            @if (err()['targetId']) { <span class="ww-error" id="pl-target-e">{{ err()['targetId'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="err()['targetRevisionNo']"><label for="pl-rev">{{ s.targetRevision }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" id="pl-rev" name="targetRevisionNo" inputmode="numeric" maxlength="6" [value]="revision()" [attr.aria-invalid]="err()['targetRevisionNo'] ? 'true' : null" (input)="revision.set($any($event.target).value)" />
            @if (err()['targetRevisionNo']) { <span class="ww-error">{{ err()['targetRevisionNo'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="err()['role']"><label for="pl-role">{{ s.role }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" id="pl-role" name="role" maxlength="40" aria-describedby="pl-role-h" [value]="role()" [attr.aria-invalid]="err()['role'] ? 'true' : null" (input)="role.set($any($event.target).value)" />
            <span class="ww-hint" id="pl-role-h">{{ s.roleHint }}</span>@if (err()['role']) { <span class="ww-error">{{ err()['role'] }}</span> }</div>
          <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="close()">{{ c.cancel }}</button>
            <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.addLink }}</button></div>
        </form>
      </ww-wo-dialog>
    } @else if (dialog() === 'end') {
      <ww-wo-dialog [heading]="s.endLinkTitle" (dismissed)="close()">
        <form data-ww-form="pack-link-end" class="ww-form" (submit)="$event.preventDefault(); end()" novalidate>
          @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ f }}</p></div> }
          <div class="ww-field" [class.is-invalid]="err()['reason']"><label for="pl-reason">{{ c.reasonLabel }} <span class="ww-req">{{ c.req }}</span></label>
            <textarea class="ww-textarea" id="pl-reason" name="reason" rows="3" maxlength="500" [value]="reason()" [attr.aria-invalid]="err()['reason'] ? 'true' : null" [attr.aria-describedby]="err()['reason'] ? 'pl-reason-e' : null" (input)="reason.set($any($event.target).value)"></textarea>
            @if (err()['reason']) { <span class="ww-error" id="pl-reason-e">{{ err()['reason'] }}</span> }</div>
          <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="close()">{{ c.cancel }}</button>
            <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.endLink }}</button></div>
        </form>
      </ww-wo-dialog>
    }
  `,
})
export class PackLinksPanel {
  readonly recordId = input.required<string>();
  readonly editable = input(false);
  readonly changed = output<void>();
  readonly s = saf.packPanels;
  readonly c = saf.common;
  readonly kinds = LINK_KINDS;
  private readonly api = inject(Api);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  readonly links = signal<PackLink[]>([]);
  readonly error = signal<string | null>(null);
  readonly dialog = signal<'add' | 'end' | null>(null);
  readonly ending = signal<PackLink | null>(null);
  readonly busy = signal(false);
  readonly failure = signal<string | null>(null);
  readonly err = signal<Record<string, string>>({});
  readonly kind = signal('');
  readonly target = signal('');
  readonly revision = signal('');
  readonly role = signal('');
  readonly reason = signal('');
  private op = operationId();
  kindLabel = (k: string) => this.s.linkKinds[k] ?? k;
  endName = (n: number) => fmt(this.s.endLinkName, { n: n + 1 });

  constructor() {
    effect(() => void this.load(this.recordId()));
  }

  async load(id = this.recordId()): Promise<void> {
    try {
      const list = itemsOf<PackLink>(await this.api.get<unknown>(`/pack-records/${id}/links`));
      if (id !== this.recordId()) return;
      this.links.set(list);
      this.error.set(null);
    } catch (e) {
      if (id === this.recordId()) this.error.set(messageOf(e, saf.common.failed));
    }
  }

  openAdd(): void {
    this.reset();
    this.dialog.set('add');
  }

  openEnd(l: PackLink): void {
    this.reset();
    this.ending.set(l);
    this.dialog.set('end');
  }

  private reset(): void {
    this.err.set({});
    this.failure.set(null);
    this.kind.set('');
    this.target.set('');
    this.revision.set('');
    this.role.set('');
    this.reason.set('');
    this.op = operationId();
  }

  close(): void {
    this.dirty.clear(this.dialog() === 'end' ? 'pack-link-end' : 'pack-link');
    this.dialog.set(null);
  }

  async add(): Promise<void> {
    const e: Record<string, string> = {};
    if (!this.kind()) e['linkKind'] = this.s.kindRequired;
    if (!UUID.test(this.target().trim())) e['targetId'] = this.s.targetRequired;
    const rev = this.revision().trim();
    if (rev && !/^[1-9]\d*$/.test(rev)) e['targetRevisionNo'] = this.s.targetRevision;
    this.err.set(e);
    if (Object.keys(e).length) return;
    await this.write('pack-link', () => this.api.post(`/pack-records/${this.recordId()}/links`, {
      linkKind: this.kind(), targetId: this.target().trim(), targetRevisionNo: rev ? Number(rev) : null, role: this.role().trim() || null,
    }, { 'X-Client-Operation-Id': this.op }), this.s.linkAdded);
  }

  async end(): Promise<void> {
    const l = this.ending();
    const reason = this.reason().trim();
    if (!l) return;
    if (reason.length < REASON_MIN || reason.length > REASON_MAX) {
      this.err.set({ reason: fmt(saf.common.reasonLength, { min: REASON_MIN, max: REASON_MAX }) });
      return;
    }
    this.err.set({});
    await this.write('pack-link-end', () => this.api.post(`/pack-records/${this.recordId()}/links/${l.id}/end`, { reason }, { 'X-Client-Operation-Id': this.op }), this.s.linkEnded);
  }

  private async write(key: string, call: () => Promise<unknown>, done: string): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.failure.set(null);
    try {
      await call();
      this.op = operationId();
      this.dirty.clear(key);
      this.dialog.set(null);
      this.toast.show(done);
      await this.load();
      this.changed.emit();
    } catch (x) {
      if (!keepsOperation(x)) this.op = operationId();
      // the person's entries stay in the dialog; each refused field shows under its own input
      const fe = x instanceof ApiError ? x.fieldErrors() : {};
      const mapped: Record<string, string> = {};
      for (const k of ['linkKind', 'targetId', 'targetRevisionNo', 'role', 'reason']) if (fe[k]) mapped[k] = fe[k];
      this.err.set(mapped);
      this.failure.set(keepsOperation(x) ? saf.common.notSaved : messageOf(x, saf.common.failed));
    } finally {
      this.busy.set(false);
    }
  }
}

/**
 * Run 12 R1e (SAF-16, S5c; spec R1 section 6): the repeating entries of a pack record, one table per entry kind of its layout (the procedure
 * header's energy sources and isolation points; any kind its entries already use). Add <kind> draws the kind's fields; the status of an
 * entry moves by the layout's transitions with a reason (Withdraw); an entry's fields never change. Offered by pack_records.edit while the
 * record is neither locked nor closed.
 */
@Component({
  selector: 'ww-pack-entries',
  imports: [WoDialog, PackFields],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (error()) { <p class="ww-error" role="alert">{{ error() }}</p> }
    @for (k of kinds(); track k.code) {
      <section class="ww-card" [attr.aria-label]="heading(k)" [attr.data-entry-kind]="k.code"><h2>{{ heading(k) }}</h2>
        @if (of(k.code).length) {
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ heading(k) }}</caption>
            <thead><tr><th scope="col">{{ d.seq }}</th>@for (f of k.fields; track f.code) { <th scope="col">{{ f.label }}</th> }<th scope="col">{{ d.entryStatus }}</th>
              @if (editable()) { <th scope="col"><span class="ww-sr">{{ s.changeStatus }}</span></th> }</tr></thead>
            <tbody>@for (e of of(k.code); track e.id) {
              <tr><td>{{ e.seq }}</td>@for (f of k.fields; track f.code) { <td>{{ e.fields[f.code] ?? c.dash }}</td> }<td>{{ statusLabel(e.status) }}</td>
                @if (editable()) { <td>@if (next(k, e).length) { <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="moveName(k, e)" (click)="openStatus(k, e)">{{ moveLabel(k, e) }}</button> }</td> }</tr>
            }</tbody></table></div>
        } @else { <p class="ww-muted">{{ d.entriesNone }}</p> }
        @if (editable() && k.fields.length) { <div class="ww-actions"><button type="button" class="ww-btn" (click)="openAdd(k)">{{ addLabel(k) }}</button></div> }
      </section>
    }
    @if (adding(); as k) {
      <ww-wo-dialog [heading]="addLabel(k)" [intro]="s.fieldsHint" (dismissed)="close('pack-entry')">
        <form data-ww-form="pack-entry" class="ww-form" (submit)="$event.preventDefault(); add(k)" novalidate>
          @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ f }}</p></div> }
          <ww-pack-fields [fields]="k.fields" [values]="values()" [errors]="err()" prefix="pe-" [zone]="zone()" (changed)="setValue($event)" />
          <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="close('pack-entry')">{{ c.cancel }}</button>
            <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ d.add }}</button></div>
        </form>
      </ww-wo-dialog>
    }
    @if (moving(); as m) {
      <ww-wo-dialog [heading]="moveName(m.kind, m.entry)" (dismissed)="close('pack-entry-status')">
        <form data-ww-form="pack-entry-status" class="ww-form" (submit)="$event.preventDefault(); move(m.kind, m.entry)" novalidate>
          @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ f }}</p></div> }
          @if (next(m.kind, m.entry).length > 1) {
            <div class="ww-field" [class.is-invalid]="err()['status']"><label for="pe-status">{{ s.newStatus }} <span class="ww-req">{{ c.req }}</span></label>
              <select class="ww-select" id="pe-status" name="status" [attr.aria-invalid]="err()['status'] ? 'true' : null" (change)="to.set($any($event.target).value)">
                <option value="" [selected]="!to()">{{ c.choose }}</option>
                @for (x of next(m.kind, m.entry); track x) { <option [value]="x" [selected]="to() === x">{{ statusLabel(x) }}</option> }
              </select>@if (err()['status']) { <span class="ww-error">{{ err()['status'] }}</span> }</div>
          }
          <div class="ww-field" [class.is-invalid]="err()['reason']"><label for="pe-reason">{{ c.reasonLabel }} <span class="ww-req">{{ c.req }}</span></label>
            <textarea class="ww-textarea" id="pe-reason" name="reason" rows="3" maxlength="500" [value]="reason()" [attr.aria-invalid]="err()['reason'] ? 'true' : null" [attr.aria-describedby]="err()['reason'] ? 'pe-reason-e' : null" (input)="reason.set($any($event.target).value)"></textarea>
            @if (err()['reason']) { <span class="ww-error" id="pe-reason-e">{{ err()['reason'] }}</span> }</div>
          <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="close('pack-entry-status')">{{ c.cancel }}</button>
            <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ moveLabel(m.kind, m.entry) }}</button></div>
        </form>
      </ww-wo-dialog>
    }
  `,
})
export class PackEntriesPanel {
  readonly recordId = input.required<string>();
  /** Run 12 R1f (F629, F630): the record's own layout (GET /pack-records/{id}); its entry kinds are offered even with no entry yet. */
  readonly layout = input<PackLayout | null | undefined>(null);
  readonly editable = input(false);
  /** Entries already read by the page (the procedure view carries them); the panel reads them itself when absent. */
  readonly initial = input<PackEntry[] | null>(null);
  /** Run 12 R3 (SAF-31): entry kinds another panel of the page draws (the inspection's deviations panel); never drawn here. */
  readonly skip = input<string[]>([]);
  /** Run 12 R3: the IANA zone of the record's site (a datetime entry field is read on its wall clock). */
  readonly zone = input('UTC');
  readonly changed = output<void>();
  readonly s = saf.packPanels;
  readonly d = saf.detail;
  readonly c = saf.common;
  private readonly api = inject(Api);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  readonly entries = signal<PackEntry[]>([]);
  readonly error = signal<string | null>(null);
  readonly kinds = computed(() => entryKindsOf(this.layout(), this.entries()).filter((k) => !this.skip().includes(k.code)));
  readonly adding = signal<EntryKindDef | null>(null);
  readonly moving = signal<{ kind: EntryKindDef; entry: PackEntry } | null>(null);
  readonly values = signal<Record<string, string | boolean>>({});
  readonly err = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  readonly to = signal('');
  readonly reason = signal('');
  private op = operationId();

  of = (code: string) => this.entries().filter((e) => e.entryKind === code);
  heading = (k: EntryKindDef) => (k.code === 'isolation_point' ? this.d.isolationPoints : k.code === 'energy_source' ? this.d.energySources : k.label);
  addLabel = (k: EntryKindDef) => fmt(this.d.addTitle, { kind: k.label.toLowerCase() });
  statusLabel = (st: string) => this.d.entryStatuses[st] ?? st;
  next = (k: EntryKindDef, e: PackEntry) => k.transitions[e.status] ?? [];
  moveLabel = (k: EntryKindDef, e: PackEntry) => (this.next(k, e).length === 1 && this.next(k, e)[0] === 'withdrawn' ? this.d.withdraw : this.s.changeStatus);
  moveName = (k: EntryKindDef, e: PackEntry) =>
    this.moveLabel(k, e) === this.d.withdraw ? fmt(this.d.withdrawName, { kind: k.label.toLowerCase(), n: e.seq }) : fmt(this.s.changeStatusName, { n: e.seq });

  constructor() {
    effect(() => {
      const given = this.initial();
      const id = this.recordId();
      if (given) this.entries.set(given);
      else void this.load(id);
    });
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

  setValue(e: { code: string; value: string | boolean }): void {
    this.values.set({ ...this.values(), [e.code]: e.value });
  }

  openAdd(k: EntryKindDef): void {
    this.err.set({});
    this.failure.set(null);
    this.values.set({});
    this.op = operationId();
    this.adding.set(k);
  }

  openStatus(k: EntryKindDef, e: PackEntry): void {
    this.err.set({});
    this.failure.set(null);
    this.reason.set('');
    const next = this.next(k, e);
    this.to.set(next.length === 1 ? next[0] : '');
    this.moving.set({ kind: k, entry: e });
  }

  close(key: string): void {
    this.dirty.clear(key);
    this.adding.set(null);
    this.moving.set(null);
  }

  async add(k: EntryKindDef): Promise<void> {
    const e = fieldErrors(k.fields, this.values());
    this.err.set(e);
    if (Object.keys(e).length || this.busy()) return;
    const fields = Object.fromEntries(Object.entries(wireFields(k.fields, this.values(), this.zone())).filter(([, v]) => v !== null));
    await this.write('pack-entry', k, () => this.api.post(`/pack-records/${this.recordId()}/entries`, { entryKind: k.code, fields, occurredAt: null, refEntryId: null },
      { 'X-Client-Operation-Id': this.op }), fmt(this.d.added, { kind: k.label }));
  }

  async move(k: EntryKindDef, entry: PackEntry): Promise<void> {
    const e: Record<string, string> = {};
    const reason = this.reason().trim();
    if (!this.to()) e['status'] = this.s.statusRequired;
    if (reason.length < REASON_MIN || reason.length > REASON_MAX) e['reason'] = fmt(saf.common.reasonLength, { min: REASON_MIN, max: REASON_MAX });
    this.err.set(e);
    if (Object.keys(e).length || this.busy()) return;
    const done = this.to() === 'withdrawn' ? fmt(this.d.withdrawn, { kind: k.label, n: entry.seq }) : this.s.statusChanged;
    await this.write('pack-entry-status', k, () => this.api.patch(`/pack-records/${this.recordId()}/entries/${entry.id}/status`, { status: this.to(), reason, occurredAt: null }), done);
  }

  private async write(key: string, k: EntryKindDef, call: () => Promise<unknown>, done: string): Promise<void> {
    this.busy.set(true);
    this.failure.set(null);
    try {
      await call();
      this.op = operationId();
      this.dirty.clear(key);
      this.adding.set(null);
      this.moving.set(null);
      this.toast.show(done);
      await this.load();
      this.changed.emit();
    } catch (x) {
      if (!keepsOperation(x)) this.op = operationId();
      const fe = entryFieldErrors(x, k);
      if (x instanceof ApiError && x.fieldErrors()['reason']) fe['reason'] = x.fieldErrors()['reason'];
      if (Object.keys(fe).length) this.err.set(fe);
      this.failure.set(keepsOperation(x) ? saf.common.notSaved : messageOf(x, saf.common.failed));
    } finally {
      this.busy.set(false);
    }
  }
}
