import { ChangeDetectionStrategy, Component, OnInit, computed, effect, inject, signal, untracked } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { ref, refR2 } from '../../core/strings/refrigerant';
import { Saved } from '../../shell/feedback';
import { DirtyTracker } from '../../shell/dirty';
import { StateBanner } from '../../shell/ui';
import { EmptyState } from '../../shell/table/empty-state';
import { WoDialog } from '../work-orders/dialog';
import { localInZone, uuidv7, zonedToMs } from '../assets/models';
import {
  CYLINDER_CLASSES, CYLINDER_CONDITIONS, CYLINDER_EVENT_KINDS, Cylinder, CylinderEvent, DISPOSITIONS, FormOptions, formOptionsOf, itemsOf, needsDispositionNotice, poundsOk,
} from './refrigerant-models';
import { RefrigerantNav, keepsOp } from './refrigerant-pages';

const s = refR2.cyl;
/** The message of a coded cylinder refusal, else the server's sentence, else the fallback. */
export function cylRefusal(x: unknown, fallback: string): string {
  const e = x as ApiError;
  const code = (e?.body as { code?: string } | null)?.code;
  return (code && s.codes[code]) || e?.problem?.detail || (e instanceof ApiError && e.status === 0 ? ref.common.notSaved : fallback);
}

/** The last non-reversed count of a cylinder, or null. */
export function lastCount(events: CylinderEvent[] | null | undefined): CylinderEvent | null {
  const counts = (events ?? []).filter((e) => e.eventKind === 'count' && !e.reversed && !e.reversesId);
  return counts.sort((a, b) => b.occurredAt.localeCompare(a.occurredAt))[0] ?? null;
}

/** The count result line of a count event: expected, counted, variance, tolerance and within / outside tolerance. */
export function countLine(e: CylinderEvent): string {
  return fmt(s.countResult, { expected: e.expectedNetLb ?? '-', counted: e.countedNetLb ?? e.netLb ?? '-', variance: e.varianceLb ?? '-', tolerance: e.toleranceLb ?? '-',
    verdict: e.varianceFlag ? s.outside : s.within });
}

/** The pounds fields of the register form and the event form that must be pounds to four places when given. */
function decimalErrors(values: Record<string, string>, keys: string[], required: string[]): Record<string, string> {
  const e: Record<string, string> = {};
  for (const k of keys) {
    const v = (values[k] ?? '').trim();
    if (!v) { if (required.includes(k)) e[k] = s.required; continue; }
    if (!poundsOk(v)) e[k] = s.decimalInvalid;
  }
  return e;
}
const num = (v: string | undefined) => ((v ?? '').trim() ? Number((v ?? '').trim()) : null);

/**
 * Run 14 R2 (REF-19, REF-20; spec R2 sections 3.4 and 8): /refrigerant/cylinders (refrigerant.view). The cylinders at the person's sites
 * (list pattern): code, type, condition, class, size, site, expected on hand ("overdrawn" when negative), last count and status; filters
 * site, status and code; the register dialog (refrigerant.create).
 */
@Component({
  selector: 'ww-ref-cylinders',
  imports: [RouterLink, StateBanner, EmptyState, RefrigerantNav, WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.rc-dialog .ww-input,.rc-dialog .ww-textarea,.rc-dialog .ww-select{width:100%;max-width:100%;box-sizing:border-box}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      @if (canCreate) { <div class="ww-actions"><button type="button" class="ww-btn ww-btn--primary" (click)="openRegister()">{{ s.register }}</button></div> }</div>
    <ww-ref-nav />
    <form role="search" class="ww-filters" [attr.aria-label]="s.filters" (submit)="$event.preventDefault(); load()" novalidate>
      <div class="ww-field"><label for="rc-site">{{ c.site }}</label>
        <select class="ww-select" id="rc-site" name="siteId" (change)="siteId.set($any($event.target).value)">
          <option value="" [selected]="!siteId()">{{ c.allSites }}</option>
          @for (x of sites(); track x.id) { <option [value]="x.id" [selected]="siteId() === x.id">{{ x.name }}</option> }
        </select></div>
      <div class="ww-field"><label for="rc-st">{{ s.status }}</label>
        <select class="ww-select" id="rc-st" name="status" (change)="status.set($any($event.target).value)">
          <option value="" [selected]="!status()">{{ s.statusAny }}</option>
          <option value="active" [selected]="status() === 'active'">{{ s.active }}</option><option value="retired" [selected]="status() === 'retired'">{{ s.retired }}</option>
        </select></div>
      <div class="ww-field"><label for="rc-q">{{ s.search }}</label>
        <input class="ww-input" id="rc-q" name="q" [value]="q()" (change)="q.set($any($event.target).value)" /></div>
    </form>
    <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
    @if (rows(); as list) {
      @if (!list.length) { <ww-empty-state [title]="s.empty" [body]="s.emptyBody" /> }
      @else {
        <p class="ww-hint" role="status">{{ countText(list.length) }}</p>
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table" data-testid="ref-cylinders"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.code }}</th><th scope="col">{{ s.type }}</th><th scope="col">{{ s.condition }}</th><th scope="col">{{ s.containerClass }}</th>
            <th scope="col">{{ s.size }}</th><th scope="col">{{ s.site }}</th><th scope="col">{{ s.expected }}</th><th scope="col">{{ s.lastCount }}</th><th scope="col">{{ s.status }}</th></tr></thead>
          <tbody>@for (r of list; track r.id) {
            <tr [attr.data-cylinder]="r.cylinderCode"><td><a class="ww-rec" [routerLink]="['/refrigerant/cylinders', r.id]">{{ r.cylinderCode }}</a></td><td>{{ r.refrigerantType }}</td>
              <td>{{ s.conditions[r.condition] ?? r.condition }}</td><td>{{ s.classes[r.containerClass] ?? r.containerClass }}</td><td class="ww-num">{{ r.sizeLb }}</td>
              <td>{{ siteName(r.siteId) }}</td>
              <td class="ww-num">{{ r.balance?.expectedOnHand ?? c.dash }} @if (r.balance?.overdrawn) { <span class="ww-chip ww-chip--danger">{{ s.overdrawn }}</span> }</td>
              <td>{{ lastText(r) }}</td><td>{{ r.status === 'retired' ? s.retired : s.active }}</td></tr>
          }</tbody></table></div>
      }
    } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }
    @if (registering()) {
      <ww-wo-dialog [heading]="s.registerTitle" (dismissed)="closeRegister()">
        <form class="rc-dialog" data-ww-form="ref-cyl-register" (submit)="$event.preventDefault(); register()" novalidate>
          <div class="ww-field"><label for="rc-r-site">{{ s.site }} {{ c.req }}</label>
            <select class="ww-select" id="rc-r-site" name="siteId" (change)="setF('siteId', $any($event.target).value)" [attr.aria-invalid]="err()['siteId'] ? true : null">
              <option value="" [selected]="!f()['siteId']">{{ s.chooseSite }}</option>
              @for (x of sites(); track x.id) { <option [value]="x.id" [selected]="f()['siteId'] === x.id">{{ x.name }}</option> }
            </select>@if (err()['siteId']) { <span class="ww-error">{{ err()['siteId'] }}</span> }</div>
          <div class="ww-field"><label for="rc-r-code">{{ s.code }} {{ c.req }}</label>
            <input class="ww-input" id="rc-r-code" name="cylinderCode" maxlength="60" [value]="f()['cylinderCode'] ?? ''" (input)="setF('cylinderCode', $any($event.target).value)"
              [attr.aria-invalid]="err()['cylinderCode'] ? true : null" />@if (err()['cylinderCode']) { <span class="ww-error">{{ err()['cylinderCode'] }}</span> }</div>
          <div class="ww-field"><label for="rc-r-type">{{ s.type }} {{ c.req }}</label>
            @if (types().length) {
              <select class="ww-select" id="rc-r-type" name="refrigerantType" (change)="setF('refrigerantType', $any($event.target).value)" [attr.aria-invalid]="err()['refrigerantType'] ? true : null">
                <option value="" [selected]="!f()['refrigerantType']">{{ s.chooseType }}</option>
                @for (t of types(); track t) { <option [value]="t" [selected]="f()['refrigerantType'] === t">{{ t }}</option> }
              </select>
            } @else {
              <input class="ww-input" id="rc-r-type" name="refrigerantType" maxlength="60" [value]="f()['refrigerantType'] ?? ''" (input)="setF('refrigerantType', $any($event.target).value)" />
            }
            @if (err()['refrigerantType']) { <span class="ww-error">{{ err()['refrigerantType'] }}</span> }</div>
          <div class="ww-field"><label for="rc-r-cond">{{ s.condition }} {{ c.req }}</label>
            <select class="ww-select" id="rc-r-cond" name="condition" (change)="setF('condition', $any($event.target).value)" [attr.aria-invalid]="err()['condition'] ? true : null">
              <option value="" [selected]="!f()['condition']"></option>
              @for (k of conditions; track k) { <option [value]="k" [selected]="f()['condition'] === k">{{ s.conditions[k] }}</option> }
            </select>@if (err()['condition']) { <span class="ww-error">{{ err()['condition'] }}</span> }</div>
          <div class="ww-field"><label for="rc-r-cls">{{ s.containerClass }} {{ c.req }}</label>
            <select class="ww-select" id="rc-r-cls" name="containerClass" (change)="setF('containerClass', $any($event.target).value)" [attr.aria-invalid]="err()['containerClass'] ? true : null">
              <option value="" [selected]="!f()['containerClass']"></option>
              @for (k of classes; track k) { <option [value]="k" [selected]="f()['containerClass'] === k">{{ s.classes[k] }}</option> }
            </select>@if (err()['containerClass']) { <span class="ww-error">{{ err()['containerClass'] }}</span> }</div>
          <div class="ww-field"><label for="rc-r-size">{{ s.size }} {{ c.req }}</label>
            <input class="ww-input" id="rc-r-size" name="sizeLb" inputmode="decimal" [value]="f()['sizeLb'] ?? ''" (input)="setF('sizeLb', $any($event.target).value)"
              [attr.aria-invalid]="err()['sizeLb'] ? true : null" />@if (err()['sizeLb']) { <span class="ww-error">{{ err()['sizeLb'] }}</span> }</div>
          <div class="ww-field"><label for="rc-r-tare">{{ s.tare }} {{ c.opt }}</label>
            <input class="ww-input" id="rc-r-tare" name="tareLb" inputmode="decimal" [value]="f()['tareLb'] ?? ''" (input)="setF('tareLb', $any($event.target).value)"
              [attr.aria-invalid]="err()['tareLb'] ? true : null" />@if (err()['tareLb']) { <span class="ww-error">{{ err()['tareLb'] }}</span> }</div>
          <div class="ww-field"><label for="rc-r-notes">{{ s.notes }} {{ c.opt }}</label>
            <textarea class="ww-textarea" id="rc-r-notes" name="notes" rows="2" maxlength="1000" [value]="f()['notes'] ?? ''" (input)="setF('notes', $any($event.target).value)"></textarea></div>
          @if (failure()) { <p class="ww-error" role="alert">{{ failure() }}</p> }
          <div class="ww-actions"><button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ busy() ? c.saving : s.register }}</button>
            <button type="button" class="ww-btn" (click)="closeRegister()">{{ c.cancel }}</button></div>
        </form>
      </ww-wo-dialog>
    }
  `,
})
export class CylinderListPage implements OnInit {
  readonly s = s;
  readonly c = ref.common;
  readonly conditions = CYLINDER_CONDITIONS;
  readonly classes = CYLINDER_CLASSES;
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly saved = inject(Saved);
  private readonly dirty = inject(DirtyTracker);
  readonly canCreate = this.session.can('refrigerant.create');
  readonly sites = computed(() => this.session.me()?.sites ?? []);
  readonly siteId = signal(this.session.siteId() || '');
  readonly status = signal('active');
  readonly q = signal('');
  readonly rows = signal<Cylinder[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly options = signal<FormOptions>(formOptionsOf(null));
  readonly types = computed(() => (this.options().attributeChoices['ref_refrigerant_type'] ?? []).filter((t) => t !== 'other'));
  readonly registering = signal(false);
  readonly f = signal<Record<string, string>>({});
  readonly err = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  private op: string | null = null;
  private seq = 0;
  countText = (n: number) => fmt(s.count, { n });
  siteName = (id: string) => this.sites().find((x) => x.id === id)?.name ?? ref.common.dash;
  lastText = (r: Cylinder) => { const e = lastCount(r.events); return e ? `${e.occurredAt.slice(0, 10)}${e.varianceFlag ? ` (${s.outside})` : ''}` : ref.common.dash; };

  constructor() {
    effect(() => {
      this.siteId();
      this.status();
      this.q();
      untracked(() => void this.load());
    });
  }

  ngOnInit(): void {
    void this.api.get<Partial<FormOptions>>('/refrigerant/form-options').then((o) => this.options.set(formOptionsOf(o)), () => undefined);
  }

  async load(): Promise<void> {
    const mine = ++this.seq;
    this.error.set(null);
    this.rows.set(null);
    try {
      const b = await this.api.get<unknown>('/refrigerant/cylinders', { siteId: this.siteId() || null, status: this.status() || null, q: this.q().trim() || null });
      if (mine === this.seq) this.rows.set(itemsOf<Cylinder>(b));
    } catch (x) {
      if (mine === this.seq) this.error.set(x as ApiError);
    }
  }

  openRegister(): void {
    this.f.set({ siteId: this.siteId() || (this.sites().length === 1 ? this.sites()[0].id : '') });
    this.err.set({});
    this.failure.set(null);
    this.op = null;
    this.registering.set(true);
  }

  closeRegister(): void {
    this.dirty.clear('ref-cyl-register');
    this.registering.set(false);
  }

  setF(k: string, v: string): void {
    this.f.update((m) => ({ ...m, [k]: v }));
  }

  async register(): Promise<void> {
    if (this.busy()) return;
    const v = this.f();
    const e: Record<string, string> = decimalErrors(v, ['sizeLb', 'tareLb'], ['sizeLb']);
    for (const k of ['siteId', 'cylinderCode', 'refrigerantType', 'condition', 'containerClass']) if (!(v[k] ?? '').trim()) e[k] = s.required;
    this.err.set(e);
    if (Object.keys(e).length) return;
    this.busy.set(true);
    this.failure.set(null);
    this.op ??= uuidv7();
    try {
      await this.api.post('/refrigerant/cylinders', {
        siteId: v['siteId'], cylinderCode: v['cylinderCode'].trim(), refrigerantType: v['refrigerantType'].trim(), condition: v['condition'], containerClass: v['containerClass'],
        sizeLb: num(v['sizeLb']), tareLb: num(v['tareLb']), binId: null, notes: (v['notes'] ?? '').trim() || null,
      }, { 'X-Client-Operation-Id': this.op });
      this.op = null;
      this.closeRegister();
      this.saved.saved(s.registered);
      await this.load();
    } catch (x) {
      if (!keepsOp(x)) this.op = null;
      if (x instanceof ApiError && x.kind === 'validation') this.err.set(x.fieldErrors());
      this.failure.set(cylRefusal(x, s.failed));
    } finally {
      this.busy.set(false);
    }
  }
}

/**
 * Run 14 R2 (REF-19, REF-20; spec R2 sections 3.4 and 8): /refrigerant/cylinders/:id (refrigerant.view). The balance with its four
 * components ("overdrawn" when negative, data not a block), the event list (a count shows its variance and "outside tolerance"), the event
 * form per kind (receive, weigh out, weigh in, count, disposition with the notice for a sale to a recipient not recorded as a reclaimer,
 * variance note; refrigerant.create), the reverse of an event and the retire of the cylinder (refrigerant.edit, reason 10 to 500).
 */
@Component({
  selector: 'ww-ref-cylinder',
  imports: [RouterLink, StateBanner, RefrigerantNav, WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.rc-dialog .ww-input,.rc-dialog .ww-textarea,.rc-dialog .ww-select{width:100%;max-width:100%;box-sizing:border-box}.rc-struck td{text-decoration:line-through}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li><a routerLink="/refrigerant/cylinders">{{ n.cylinders }}</a></li>
      <li aria-current="page">{{ heading() }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ heading() }}</h1>
      @if (cyl(); as k) { <p class="ww-sub">{{ k.refrigerantType }} &middot; {{ s.conditions[k.condition] ?? k.condition }} &middot; {{ s.classes[k.containerClass] ?? k.containerClass }}
        &middot; {{ k.sizeLb }} lb @if (k.status === 'retired') { <span class="ww-chip ww-chip--neutral">{{ s.retired }}</span> }</p> }</div>
      @if (cyl(); as k) {
        @if (k.status === 'active') {
          <div class="ww-actions">
            @if (canCreate) { <button type="button" class="ww-btn ww-btn--primary" (click)="openEvent()">{{ s.record }}</button> }
            @if (canEdit) { <button type="button" class="ww-btn" (click)="openRetire()">{{ s.retire }}</button> }
          </div>
        }
      }</div>
    <ww-ref-nav />
    <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
    @if (notice()) { <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ notice() }}</p></div> }
    @if (cyl(); as k) {
      @if (k.status === 'retired') { <p class="ww-hint">{{ retiredLine(k) }}</p> }
      <section class="ww-card" aria-labelledby="rc-bal" data-testid="ref-cyl-balance"><h2 id="rc-bal">{{ s.balance }}</h2>
        <dl class="ww-kv">
          <dt>{{ s.received }}</dt><dd>{{ k.balance.received }} lb</dd><dt>{{ s.recoveredIn }}</dt><dd>{{ k.balance.recoveredIn }} lb</dd>
          <dt>{{ s.addedOut }}</dt><dd>{{ k.balance.addedOut }} lb</dd><dt>{{ s.disposedOut }}</dt><dd>{{ k.balance.disposedOut }} lb</dd>
          <dt>{{ s.expected }}</dt><dd><strong>{{ k.balance.expectedOnHand }} lb</strong> @if (k.balance.overdrawn) { <span class="ww-chip ww-chip--danger">{{ s.overdrawn }}</span> }</dd>
        </dl>
      </section>
      <section class="ww-card" aria-labelledby="rc-ev"><h2 id="rc-ev">{{ s.events }}</h2>
        @if (!k.events.length) { <p class="ww-muted">{{ c.dash }}</p> }
        @else {
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table" data-testid="ref-cyl-events"><caption class="ww-sr">{{ s.eventsCaption }}</caption>
            <thead><tr><th scope="col">{{ s.when }}</th><th scope="col">{{ s.kind }}</th><th scope="col">{{ s.qty }}</th><th scope="col">{{ s.variance }}</th><th scope="col">{{ s.notes }}</th>
              @if (canEdit) { <th scope="col"><span class="ww-sr">{{ s.reverse }}</span></th> }</tr></thead>
            <tbody>@for (e of k.events; track e.id) {
              <tr [attr.data-event]="e.id" [class.rc-struck]="e.reversed || !!e.reversesId"><td>{{ e.occurredAt }}</td>
                <td>{{ s.kinds[e.eventKind] ?? e.eventKind }}@if (e.dispositionCode) { : {{ s.dispositions[e.dispositionCode] ?? e.dispositionCode }} }
                  @if (e.reversed) { <span class="ww-chip ww-chip--neutral">{{ s.reversedChip }}</span> }</td>
                <td class="ww-num">{{ e.quantityLb ?? e.netLb ?? e.countedNetLb ?? c.dash }}</td>
                <td>@if (e.eventKind === 'count') { {{ countText(e) }} @if (e.varianceFlag) { <span class="ww-chip ww-chip--warning">{{ s.outside }}</span> } } @else { {{ c.dash }} }</td>
                <td>{{ e.note ?? e.recipientName ?? c.dash }}</td>
                @if (canEdit) { <td>@if (!e.reversed && !e.reversesId && k.status === 'active') {
                  <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="s.reverse + ' ' + (s.kinds[e.eventKind] ?? e.eventKind)" (click)="openReverse(e)">{{ s.reverse }}</button> }</td> }</tr>
            }</tbody></table></div>
        }
      </section>
    } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }

    @if (dialog(); as d) {
      <ww-wo-dialog [heading]="d === 'event' ? s.record : d === 'retire' ? s.retireTitle : s.reverseTitle" (dismissed)="close()">
        <form class="rc-dialog" [attr.data-ww-form]="'ref-cyl-' + d" (submit)="$event.preventDefault(); save(d)" novalidate>
          @if (d === 'event') {
            <div class="ww-field"><label for="rc-e-kind">{{ s.eventKind }} {{ c.req }}</label>
              <select class="ww-select" id="rc-e-kind" name="eventKind" (change)="kind.set($any($event.target).value)" [attr.aria-invalid]="err()['eventKind'] ? true : null">
                <option value="" [selected]="!kind()">{{ s.chooseKind }}</option>
                @for (x of kinds; track x) { <option [value]="x" [selected]="kind() === x">{{ s.kinds[x] }}</option> }
              </select>@if (err()['eventKind']) { <span class="ww-error">{{ err()['eventKind'] }}</span> }</div>
            @if (kind()) {
              <div class="ww-field"><label for="rc-e-at">{{ atLabel() }}</label>
                <input class="ww-input" type="datetime-local" id="rc-e-at" name="occurredAt" [value]="v()['occurredAt'] ?? ''" (input)="setV('occurredAt', $any($event.target).value)"
                  [attr.aria-invalid]="err()['occurredAt'] ? true : null" />@if (err()['occurredAt']) { <span class="ww-error">{{ err()['occurredAt'] }}</span> }</div>
            }
            @for (fld of fieldsOf(kind()); track fld.key) {
              <div class="ww-field"><label [for]="'rc-e-' + fld.key">{{ fld.label }} @if (fld.required) { {{ c.req }} } @else { {{ c.opt }} }</label>
                @if (fld.key === 'dispositionCode') {
                  <select class="ww-select" [id]="'rc-e-' + fld.key" [name]="fld.key" (change)="setV(fld.key, $any($event.target).value)" [attr.aria-invalid]="err()[fld.key] ? true : null">
                    <option value="" [selected]="!v()[fld.key]">{{ s.chooseDisposition }}</option>
                    @for (x of dispositions; track x) { <option [value]="x" [selected]="v()[fld.key] === x">{{ s.dispositions[x] }}</option> }
                  </select>
                } @else if (fld.key === 'varianceOfId') {
                  <select class="ww-select" [id]="'rc-e-' + fld.key" [name]="fld.key" (change)="setV(fld.key, $any($event.target).value)" [attr.aria-invalid]="err()[fld.key] ? true : null">
                    <option value="" [selected]="!v()[fld.key]">{{ s.chooseCount }}</option>
                    @for (x of counts(); track x.id) { <option [value]="x.id" [selected]="v()[fld.key] === x.id">{{ x.occurredAt }}: {{ x.varianceLb ?? c.dash }} lb</option> }
                  </select>
                } @else if (fld.key === 'note' || fld.key === 'lateReason') {
                  <textarea class="ww-textarea" [id]="'rc-e-' + fld.key" [name]="fld.key" rows="2" maxlength="1000" [value]="v()[fld.key] ?? ''" (input)="setV(fld.key, $any($event.target).value)"
                    [attr.aria-invalid]="err()[fld.key] ? true : null"></textarea>
                } @else {
                  <input class="ww-input" [type]="fld.key === 'disposedOn' ? 'date' : 'text'" [attr.inputmode]="fld.decimal ? 'decimal' : null" [id]="'rc-e-' + fld.key" [name]="fld.key"
                    maxlength="200" [value]="v()[fld.key] ?? ''" (input)="setV(fld.key, $any($event.target).value)" [attr.aria-invalid]="err()[fld.key] ? true : null" />
                }
                @if (err()[fld.key]) { <span class="ww-error" role="alert">{{ err()[fld.key] }}</span> }</div>
            }
            @if (kind() === 'count') { <p class="ww-hint">{{ s.countHint }}</p> }
            @if (kind() === 'disposition' && saleLike()) {
              <div class="ww-check"><input type="checkbox" id="rc-e-recl" name="recipientIsReclaimer" [checked]="reclaimer() === true"
                (change)="reclaimer.set($any($event.target).checked)" /><label for="rc-e-recl">{{ s.reclaimer }}</label></div>
              @if (err()['recipientIsReclaimer']) { <span class="ww-error" role="alert">{{ err()['recipientIsReclaimer'] }}</span> }
            }
            @if (kind() === 'disposition' && noticeNeeded()) {
              <div class="ww-banner ww-banner--info" role="region" [attr.aria-label]="s.noticeTitle" data-testid="ref-disposition-notice"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span>
                <div><h3>{{ s.noticeTitle }}</h3><p>{{ s.noticeBody }}</p>
                  <div class="ww-check"><input type="checkbox" id="rc-e-ack" name="noticeAcknowledged" [checked]="ack()" (change)="ack.set($any($event.target).checked)" />
                    <label for="rc-e-ack">{{ s.noticeAck }}</label></div>
                  @if (err()['noticeAcknowledged']) { <span class="ww-error" role="alert">{{ err()['noticeAcknowledged'] }}</span> }</div></div>
            }
            @if (lastEvent(); as le) { @if (le.eventKind === 'count') { <p class="ww-hint" role="status" data-testid="ref-count-result">{{ countText(le) }}</p> } }
          } @else {
            <div class="ww-field"><label for="rc-reason">{{ d === 'retire' ? s.retireReason : s.reverseReason }} {{ c.req }}</label>
              <textarea class="ww-textarea" id="rc-reason" name="reason" rows="3" maxlength="500" [value]="reason()" (input)="reason.set($any($event.target).value)"
                [attr.aria-invalid]="err()['reason'] ? true : null" [attr.aria-describedby]="err()['reason'] ? 'rc-reason-e' : null"></textarea>
              @if (err()['reason']) { <span class="ww-error" id="rc-reason-e">{{ err()['reason'] }}</span> }</div>
          }
          @if (failure()) { <p class="ww-error" role="alert">{{ failure() }}</p> }
          <div class="ww-actions"><button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ busy() ? c.saving : d === 'event' ? s.save : d === 'retire' ? s.retire : s.reverse }}</button>
            <button type="button" class="ww-btn" (click)="close()">{{ c.cancel }}</button></div>
        </form>
      </ww-wo-dialog>
    }
  `,
})
export class CylinderDetailPage implements OnInit {
  readonly s = s;
  readonly c = ref.common;
  readonly n = ref.nav;
  readonly kinds = CYLINDER_EVENT_KINDS;
  readonly dispositions = DISPOSITIONS;
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly saved = inject(Saved);
  private readonly dirty = inject(DirtyTracker);
  readonly id: string = inject(ActivatedRoute).snapshot.paramMap.get('id') ?? '';
  readonly canCreate = this.session.can('refrigerant.create');
  readonly canEdit = this.session.can('refrigerant.edit');
  readonly cyl = signal<Cylinder | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly notice = signal<string | null>(null);
  readonly dialog = signal<'event' | 'retire' | 'reverse' | null>(null);
  readonly reversing = signal<CylinderEvent | null>(null);
  readonly kind = signal('');
  readonly v = signal<Record<string, string>>({});
  readonly reclaimer = signal<boolean | null>(null);
  readonly ack = signal(false);
  readonly reason = signal('');
  readonly err = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  /** The event recorded last in this dialog (a count shows its result before the dialog is closed). */
  readonly lastEvent = signal<CylinderEvent | null>(null);
  private op: string | null = null;
  readonly heading = computed(() => fmt(s.detail, { code: this.cyl()?.cylinderCode ?? '' }).trim());
  readonly zone = computed(() => this.session.me()?.sites?.find((x) => x.id === this.cyl()?.siteId)?.timeZone ?? this.session.me()?.organization.defaultTimeZone ?? 'UTC');
  readonly atLabel = computed(() => fmt(s.occurredAt, { zone: this.zone() }));
  readonly counts = computed(() => (this.cyl()?.events ?? []).filter((e) => e.eventKind === 'count' && !e.reversed && !e.reversesId));
  readonly noticeNeeded = computed(() => needsDispositionNotice(this.v()['dispositionCode'] ?? '', this.reclaimer() === true));
  /** A disposition that names its recipient (and asks whether it is a reclaimer). */
  saleLike = () => ['sold', 'returned_to_supplier', 'sent_to_reclaimer'].includes(this.v()['dispositionCode'] ?? '');
  countText = countLine;
  retiredLine = (k: Cylinder) => fmt(s.retiredLine, { when: (k.retiredAt ?? '').slice(0, 10), reason: k.retiredReason ?? '' });

  /** The fields of each event kind (spec R2 3.4; CylinderService), in form order. */
  fieldsOf(kind: string): { key: string; label: string; required: boolean; decimal?: boolean }[] {
    switch (kind) {
      case 'receive': return [{ key: 'quantityLb', label: s.quantity, required: true, decimal: true }, { key: 'supplierName', label: s.supplier, required: false },
        { key: 'invoiceRef', label: s.invoice, required: false }];
      case 'weigh_out': case 'weigh_in': return [{ key: 'grossLb', label: s.gross, required: false, decimal: true }, { key: 'tareLb', label: s.tare, required: false, decimal: true },
        { key: 'netLb', label: s.netLb, required: false, decimal: true }];
      case 'count': return [{ key: 'grossLb', label: s.gross, required: false, decimal: true }, { key: 'tareLb', label: s.tare, required: false, decimal: true },
        { key: 'countedNetLb', label: s.countedNet, required: false, decimal: true }];
      case 'disposition': {
        const code = this.v()['dispositionCode'] ?? '';
        const out: { key: string; label: string; required: boolean; decimal?: boolean }[] = [{ key: 'dispositionCode', label: s.dispositionCode, required: true }];
        if (code && code !== 'held') out.push({ key: 'quantityLb', label: s.quantity, required: true, decimal: true }, { key: 'disposedOn', label: s.disposedOn, required: true });
        if (['sold', 'returned_to_supplier', 'sent_to_reclaimer'].includes(code)) out.push({ key: 'recipientName', label: s.recipient, required: true });
        out.push({ key: 'note', label: s.note, required: code === 'other' });
        return out;
      }
      case 'variance_note': return [{ key: 'varianceOfId', label: s.varianceOf, required: true }, { key: 'note', label: s.note, required: true }];
      default: return [];
    }
  }

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      const k = await this.api.get<Cylinder>(`/refrigerant/cylinders/${this.id}`);
      this.cyl.set({ ...k, events: k?.events ?? [] });
    } catch (x) {
      this.error.set(x as ApiError);
    }
  }

  private reset(): void {
    this.err.set({});
    this.failure.set(null);
    this.notice.set(null);
    this.lastEvent.set(null);
    this.op = null;
  }

  openEvent(): void {
    this.reset();
    this.kind.set('');
    this.v.set({ occurredAt: localInZone(Date.now(), this.zone()) });
    this.reclaimer.set(null);
    this.ack.set(false);
    this.dialog.set('event');
  }

  openRetire(): void {
    this.reset();
    this.reason.set('');
    this.dialog.set('retire');
  }

  openReverse(e: CylinderEvent): void {
    this.reset();
    this.reason.set('');
    this.reversing.set(e);
    this.dialog.set('reverse');
  }

  close(): void {
    const d = this.dialog();
    if (d) this.dirty.clear('ref-cyl-' + d);
    this.dialog.set(null);
  }

  setV(k: string, val: string): void {
    this.v.update((m) => ({ ...m, [k]: val }));
  }

  private checkEvent(): Record<string, string> {
    const kind = this.kind();
    if (!kind) return { eventKind: s.chooseKind };
    const fields = this.fieldsOf(kind);
    const vals = this.v();
    const e = decimalErrors(vals, fields.filter((f) => f.decimal).map((f) => f.key), fields.filter((f) => f.decimal && f.required).map((f) => f.key));
    for (const f of fields) if (!f.decimal && f.required && !(vals[f.key] ?? '').trim()) e[f.key] = s.required;
    if ((kind === 'note' || kind === 'variance_note') && (vals['note'] ?? '').trim().length < 3) e['note'] = s.required;
    if (kind === 'count' && !(vals['countedNetLb'] ?? '').trim() && !(vals['grossLb'] ?? '').trim()) e['countedNetLb'] = s.countHint;
    if (kind === 'disposition' && this.noticeNeeded() && !this.ack()) e['noticeAcknowledged'] = s.noticeRequired;
    if (Number.isNaN(zonedToMs(vals['occurredAt'] ?? '', this.zone()))) e['occurredAt'] = s.required;
    return e;
  }

  private eventBody(): Record<string, unknown> {
    const vals = this.v();
    const kind = this.kind();
    const text = (k: string) => (vals[k] ?? '').trim() || null;
    const sale = kind === 'disposition' && ['sold', 'returned_to_supplier', 'sent_to_reclaimer'].includes(vals['dispositionCode'] ?? '');
    return {
      eventKind: kind, occurredAt: new Date(zonedToMs(vals['occurredAt'], this.zone())).toISOString(), lateReason: text('lateReason'),
      quantityLb: num(vals['quantityLb']), grossLb: num(vals['grossLb']), tareLb: num(vals['tareLb']), netLb: num(vals['netLb']), countedNetLb: num(vals['countedNetLb']),
      supplierName: text('supplierName'), invoiceRef: text('invoiceRef'), custodyUserId: null, stockTransactionId: null, varianceOfId: text('varianceOfId'),
      dispositionCode: text('dispositionCode'), recipientName: text('recipientName'), recipientIsReclaimer: sale ? this.reclaimer() === true : null, disposedOn: text('disposedOn'),
      noticeAcknowledged: kind === 'disposition' ? this.ack() : null, recoveryTransactionId: null, note: text('note'),
    };
  }

  async save(d: 'event' | 'retire' | 'reverse'): Promise<void> {
    if (this.busy()) return;
    let e: Record<string, string> = {};
    if (d === 'event') e = this.checkEvent();
    else {
      const r = this.reason().trim();
      if (r.length < 10 || r.length > 500) e['reason'] = ref.common.reasonLength;
    }
    this.err.set(e);
    if (Object.keys(e).length) return;
    this.busy.set(true);
    this.failure.set(null);
    this.op ??= uuidv7();
    const path = d === 'event' ? `/refrigerant/cylinders/${this.id}/events` : d === 'retire' ? `/refrigerant/cylinders/${this.id}/retire`
      : `/refrigerant/cylinders/${this.id}/events/${this.reversing()!.id}/reverse`;
    try {
      const res = await this.api.post<CylinderEvent | null>(path, d === 'event' ? this.eventBody() : { reason: this.reason().trim() }, { 'X-Client-Operation-Id': this.op });
      this.op = null;
      const done = d === 'event' ? s.recorded : d === 'retire' ? s.retiredDone : s.reversed;
      this.saved.saved(done);
      if (d === 'event' && res?.eventKind === 'count') {
        // a count stays open to show its result; the next event is a new operation
        this.dirty.clear('ref-cyl-event');
        this.lastEvent.set(res);
        this.notice.set(countLine(res));
      } else {
        this.close();
        this.notice.set(done);
      }
      await this.load();
    } catch (x) {
      if (!keepsOp(x)) this.op = null;
      if (x instanceof ApiError && x.kind === 'validation') this.err.set(x.fieldErrors());
      this.failure.set(cylRefusal(x, s.failed));
    } finally {
      this.busy.set(false);
    }
  }
}
