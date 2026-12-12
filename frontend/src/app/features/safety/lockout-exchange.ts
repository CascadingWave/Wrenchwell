import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { saf } from '../../core/strings/safety';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { EmptyState } from '../../shell/table/empty-state';
import { StatusBadge } from '../../shell/table/status-badge';
import { WoDialog } from '../work-orders/dialog';
import { LayoutField, PackLayout, PackRecord, itemsOf, keepsOperation, messageOf, operationId, siteZone } from '../pack-records/pack-models';
import { PackNoticeComponent } from './pack-notice';
import { SafetyNav } from './safety-nav';
import { NOTICE_CODE } from './safety-models';
import { EXCHANGE_TYPE, ProcedureExchange, WoOption, closeItems, labelFrom, lockoutFieldErrors, readLayout, zoned } from './lockout-models';
import { LockoutTabs, LockoutWoPicker } from './lockout-shared';

const FORM = 'exchange-new';
const KIND_FIELD = 'exchange_kind';
/** The slots of a procedure exchange (shipped structure: 1 on-site employer informed, 2 contractor acknowledged; labels come from the server). */
const SLOTS = [1, 2];

/**
 * Run 12 R5 (SAF-43; spec R5 sections 3.5 and 6): /safety/lockout/exchange (pack_records.view). The procedure exchanges of the organization
 * (GET /pack-records?type=procedure_exchange, the generic list) and New procedure exchange (pack_records.create) on a work order: the form is
 * drawn from the layout in force of the type (company, contact, both bool fields, date, procedures covered); the entries survive a refused
 * create and the server's message is placed under its field (A5).
 */
@Component({
  selector: 'ww-lockout-exchanges',
  imports: [RouterLink, StateBanner, EmptyState, StatusBadge, WoDialog, PackNoticeComponent, SafetyNav, LockoutTabs, LockoutWoPicker],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li><a routerLink="/safety/lockout">{{ l.crumb }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      @if (canCreate) { <button type="button" class="ww-btn ww-btn--primary" (click)="openNew()">{{ s.newExchange }}</button> }</div>
    <ww-safety-nav />
    <ww-pack-notice [noticeCode]="noticeCode" />
    <ww-lockout-tabs />
    <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
    @if (rows(); as list) {
      @if (!list.length) { <ww-empty-state [title]="s.none" [body]="s.noneBody" /> }
      @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.title2 }}</th><th scope="col">{{ l.site }}</th><th scope="col">{{ l.status }}</th><th scope="col">{{ s.recorded }}</th></tr></thead>
          <tbody>@for (r of list; track r.id) {
            <tr><td><a class="ww-rec" [routerLink]="['/safety/lockout/exchange', r.id]" [attr.aria-label]="openName(r)">{{ r.title }}</a></td><td>{{ r.siteName ?? siteName(r.siteId) }}</td>
              <td><ww-status-badge [label]="statusLabel(r.status)" [tone]="r.status === 'open' ? 'warning' : 'success'" /></td>
              <td>@if (r.updatedAt) { <time [attr.datetime]="r.updatedAt">{{ at(r.updatedAt, r.siteId) }}</time> } @else { {{ c.dash }} }</td></tr>
          }</tbody></table></div>
      }
    } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }

    @if (creating()) {
      <ww-wo-dialog [heading]="s.newTitle" [intro]="s.newIntro" (dismissed)="closeNew()">
        <form [attr.data-ww-form]="form" class="ww-form" (submit)="$event.preventDefault(); create()" novalidate>
          @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ f }}</p></div> }
          @if (layoutMissing()) { <ww-empty-state [title]="s.unavailable" [body]="s.unavailableBody" /> }
          <ww-lockout-wo-picker inputId="xn-wo" [error]="err()['workOrderId'] ?? null" (chosen)="wo.set($event)" />
          @for (fd of fields(); track fd.code) {
            @if (fd.kind === 'bool') {
              <div class="ww-check"><input type="checkbox" [id]="'xn-' + fd.code" [name]="fd.code" [checked]="values()[fd.code] === 'true'" (change)="set(fd.code, $any($event.target).checked ? 'true' : 'false')" /><label [for]="'xn-' + fd.code">{{ fd.label ?? fd.code }}</label></div>
              @if (err()[fd.code]) { <span class="ww-error">{{ err()[fd.code] }}</span> }
            } @else {
              <div class="ww-field" [class.is-invalid]="err()[fd.code]"><label [for]="'xn-' + fd.code">{{ fd.label ?? fd.code }}@if (fd.required) { <span class="ww-req"> {{ c.req }}</span> }</label>
                @if (fd.kind === 'choice') {
                  <select class="ww-select" [id]="'xn-' + fd.code" [name]="fd.code" [attr.aria-invalid]="err()[fd.code] ? 'true' : null" [attr.aria-describedby]="err()[fd.code] ? 'xn-' + fd.code + '-e' : null" (change)="set(fd.code, $any($event.target).value)">
                    <option value="" [selected]="!values()[fd.code]">{{ c.choose }}</option>
                    @for (k of fd.choices ?? []; track k) { <option [value]="k" [selected]="values()[fd.code] === k">{{ choiceLabel(fd.code, k) }}</option> }
                  </select>
                } @else if (fd.kind === 'date') {
                  <input class="ww-input" type="date" [id]="'xn-' + fd.code" [name]="fd.code" [value]="values()[fd.code] ?? ''" [attr.aria-invalid]="err()[fd.code] ? 'true' : null" [attr.aria-describedby]="err()[fd.code] ? 'xn-' + fd.code + '-e' : null" (input)="set(fd.code, $any($event.target).value)" />
                } @else if ((fd.maxLength ?? 0) > 200) {
                  <textarea class="ww-textarea" rows="3" [id]="'xn-' + fd.code" [name]="fd.code" [attr.maxlength]="fd.maxLength" [value]="values()[fd.code] ?? ''" [attr.aria-invalid]="err()[fd.code] ? 'true' : null" [attr.aria-describedby]="err()[fd.code] ? 'xn-' + fd.code + '-e' : null" (input)="set(fd.code, $any($event.target).value)"></textarea>
                } @else {
                  <input class="ww-input" [id]="'xn-' + fd.code" [name]="fd.code" [attr.maxlength]="fd.maxLength" [value]="values()[fd.code] ?? ''" [attr.aria-invalid]="err()[fd.code] ? 'true' : null" [attr.aria-describedby]="err()[fd.code] ? 'xn-' + fd.code + '-e' : null" (input)="set(fd.code, $any($event.target).value)" />
                }
                @if (err()[fd.code]) { <span class="ww-error" [id]="'xn-' + fd.code + '-e'">{{ err()[fd.code] }}</span> }</div>
            }
          }
          <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="closeNew()">{{ c.cancel }}</button>
            <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy() || layoutMissing()">{{ s.create }}</button></div>
        </form>
      </ww-wo-dialog>
    }
  `,
})
export class ExchangeListPage implements OnInit {
  readonly s = saf.exchange;
  readonly l = saf.lockout;
  readonly c = saf.common;
  readonly form = FORM;
  readonly noticeCode = NOTICE_CODE;
  readonly session = inject(Session);
  private readonly api = inject(Api);
  private readonly router = inject(Router);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  readonly canCreate = this.session.can('pack_records.create');
  readonly rows = signal<PackRecord[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly layout = signal<PackLayout | null>(null);
  readonly layoutMissing = signal(false);
  readonly sites = computed(() => this.session.me()?.sites ?? []);
  readonly fields = computed<LayoutField[]>(() => (this.layout()?.fields ?? []).filter((f) => !f.hidden && !f.derived));
  readonly creating = signal(false);
  readonly wo = signal<WoOption | null>(null);
  readonly values = signal<Record<string, string>>({});
  readonly err = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  private op = operationId();
  statusLabel = (st: string) => labelFrom(this.s.statuses, st);
  siteName = (id: string) => this.sites().find((x) => x.id === id)?.name ?? this.c.dash;
  at = (iso: string, site: string) => zoned(iso, siteZone(this.session.me(), site));
  openName = (r: PackRecord) => fmt(this.s.openExchangeName, { title: r.title });
  choiceLabel = (code: string, k: string) => (code === KIND_FIELD ? labelFrom(this.s.kinds, k) : labelFrom({}, k));

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      this.rows.set(itemsOf<PackRecord>(await this.api.get<unknown>('/pack-records', { type: EXCHANGE_TYPE })));
    } catch (e) {
      this.error.set(e as ApiError);
    }
  }

  async openNew(): Promise<void> {
    this.wo.set(null);
    this.values.set({});
    this.err.set({});
    this.failure.set(null);
    this.op = operationId();
    this.creating.set(true);
    if (!this.layout()) {
      const t = await readLayout(this.api, EXCHANGE_TYPE);
      this.layout.set(t?.layout ?? null);
      this.layoutMissing.set(!t?.layout);
    }
  }

  closeNew(): void {
    this.dirty.clear(FORM);
    this.creating.set(false);
  }

  set(code: string, v: string): void {
    this.values.set({ ...this.values(), [code]: v });
  }

  async create(): Promise<void> {
    if (this.busy()) return;
    const e: Record<string, string> = {};
    if (!this.wo()) e['workOrderId'] = this.l.woRequired;
    for (const f of this.fields()) {
      const v = (this.values()[f.code] ?? '').trim();
      if (f.required && !v) e[f.code] = fmt(this.s.required, { label: f.label ?? f.code });
    }
    this.err.set(e);
    if (Object.keys(e).length) return;
    const fields: Record<string, string | null> = {};
    for (const f of this.fields()) {
      if (f.code === KIND_FIELD) continue;
      const v = (this.values()[f.code] ?? '').trim();
      fields[f.code] = v || (f.kind === 'bool' ? 'false' : null);
    }
    this.busy.set(true);
    this.failure.set(null);
    try {
      const made = await this.api.post<ProcedureExchange>('/procedure-exchanges', { workOrderId: this.wo()!.id, exchangeKind: this.values()[KIND_FIELD] ?? null, fields },
        { 'X-Client-Operation-Id': this.op });
      this.op = operationId();
      this.dirty.clear(FORM);
      this.creating.set(false);
      this.toast.show(this.s.created);
      await this.router.navigate(['/safety/lockout/exchange', made.id]);
    } catch (x) {
      if (!keepsOperation(x)) this.op = operationId();
      const names: Record<string, string> = { workOrderId: 'workOrderId', exchangeKind: KIND_FIELD };
      for (const f of this.fields()) names[f.code] = f.code;
      const fe = lockoutFieldErrors(x, names);
      // a coded fields_invalid names its field first ("contractor_company needs at least 2 characters.")
      const detail = (x as ApiError)?.body && typeof ((x as ApiError).body as { detail?: unknown }).detail === 'string' ? ((x as ApiError).body as { detail: string }).detail : '';
      const first = detail.split(' ')[0];
      if (first && names[first] && !fe[names[first]]) fe[names[first]] = detail;
      this.err.set(fe);
      this.failure.set(keepsOperation(x) ? this.c.notSaved : messageOf(x, this.c.failed));
    } finally {
      this.busy.set(false);
    }
  }
}

/**
 * Run 12 R5 (SAF-43; spec R5 3.5): /safety/lockout/exchange/:id (pack_records.view). The exchange's fields, the two slots with their
 * signatures, Sign (the existing signing dialog of the pack record page, where slot 2 is signed with the contractor's sign-only account) and
 * Close as acknowledged (pack_records.edit; the generic status route, 409 close_requirements_open lists each unsigned slot).
 */
@Component({
  selector: 'ww-lockout-exchange',
  imports: [RouterLink, StateBanner, StatusBadge, PackNoticeComponent, SafetyNav, LockoutTabs],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.lk-dl{display:grid;grid-template-columns:max-content 1fr;gap:var(--ww-s1) var(--ww-s4);margin:0}.lk-dl dt{font-weight:600}.lk-dl dd{margin:0;overflow-wrap:anywhere}
    @media (max-width: 600px){.lk-dl{grid-template-columns:1fr}}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li><a routerLink="/safety/lockout/exchange">{{ s.title }}</a></li><li aria-current="page">{{ heading() }}</li></ol></nav>
    <ww-state [error]="loadError()" [what]="s.detailWhat" (retry)="load()" />
    @if (record(); as r) {
      <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ heading() }}</h1>
        <p class="ww-sub"><ww-status-badge [label]="statusLabel(r.status)" [tone]="r.status === 'open' ? 'warning' : 'success'" /> {{ zoneLine() }}</p></div>
        @if (canEdit && r.status === 'open') { <button type="button" class="ww-btn ww-btn--primary" [disabled]="busy()" (click)="close(r)">{{ s.close }}</button> }</div>
      <ww-safety-nav />
      <ww-pack-notice [noticeCode]="noticeCode" [siteId]="r.siteId" />
      <ww-lockout-tabs />
      @if (done(); as m) { <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ m }}</p></div> }
      @if (closeOpen().length) {
        <div class="ww-banner ww-banner--error" role="alert" data-testid="lk-close-items"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ l.closeTitle }}</h2><ul>@for (x of closeOpen(); track $index) { <li>{{ x }}</li> }</ul></div></div>
      }
      @if (actionError(); as a) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ a }}</p></div> }
      <section class="ww-card" aria-labelledby="xd-f-h"><h2 id="xd-f-h">{{ s.fields }}</h2>
        <dl class="lk-dl">
          <dt>{{ l.workOrder }}</dt><dd>@if (r.workOrderId) { <a [routerLink]="['/work-orders', r.workOrderId]">{{ r.workOrderNumber ?? c.dash }}</a> } @else { {{ c.dash }} }</dd>
          @for (fd of shown(); track fd.code) { <dt>{{ fd.label }}</dt><dd>{{ fd.value }}</dd> }
          <dt>{{ s.recorded }}</dt><dd><time [attr.datetime]="r.createdAt">{{ at(r.createdAt) }}</time></dd>
          @if (r.closedAt) { <dt>{{ statusLabel('acknowledged') }}</dt><dd><time [attr.datetime]="r.closedAt">{{ at(r.closedAt) }}</time></dd> }
        </dl>
      </section>
      <section class="ww-card" aria-labelledby="xd-s-h" data-testid="xd-signatures"><h2 id="xd-s-h">{{ s.signatures }}</h2>
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table" [attr.aria-label]="s.signatures">
          <thead><tr><th scope="col">{{ s.slot }}</th><th scope="col">{{ l.status }}</th><th scope="col">{{ s.signer }}</th><th scope="col">{{ s.signedAt }}</th></tr></thead>
          <tbody>@for (n of slots; track n) {
            <tr><td>{{ slotLine(n) }}</td>
              @if (signatureOf(n); as g) {
                <td><ww-status-badge [label]="s.signed" tone="success" /></td><td>{{ g.signerName }}</td><td><time [attr.datetime]="g.signedAt">{{ at(g.signedAt) }}</time></td>
              } @else { <td><ww-status-badge [label]="s.notSigned" tone="warning" /></td><td>{{ c.dash }}</td><td>{{ c.dash }}</td> }</tr>
          }</tbody></table></div>
        @if (r.status === 'open') {
          <p class="ww-hint">{{ s.signHint }}</p>
          <a class="ww-btn" data-testid="xd-sign" [routerLink]="['/records/pack', exchangeType, r.id]">{{ s.sign }}</a>
        }
      </section>
    } @else if (!loadError()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class ExchangeDetailPage implements OnInit {
  readonly s = saf.exchange;
  readonly l = saf.lockout;
  readonly c = saf.common;
  readonly slots = SLOTS;
  readonly exchangeType = EXCHANGE_TYPE;
  readonly noticeCode = NOTICE_CODE;
  readonly session = inject(Session);
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly toast = inject(Toast);
  readonly canEdit = this.session.can('pack_records.edit');
  readonly id = this.route.snapshot.paramMap.get('id') ?? '';
  readonly record = signal<ProcedureExchange | null>(null);
  readonly layout = signal<PackLayout | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly done = signal<string | null>(null);
  readonly actionError = signal<string | null>(null);
  readonly closeOpen = signal<string[]>([]);
  readonly busy = signal(false);
  readonly zone = computed(() => siteZone(this.session.me(), this.record()?.siteId));
  readonly heading = computed(() => fmt(this.s.detailTitle, { wo: this.record()?.workOrderNumber ?? '' }).trim());
  /** The fields in layout order with their labels (a field no layout describes is shown by its code). */
  readonly shown = computed(() => {
    const values = this.record()?.fields ?? {};
    const defs = this.layout()?.fields ?? [];
    const keys = [...defs.map((d) => d.code), ...Object.keys(values).filter((k) => !defs.some((d) => d.code === k))];
    return keys.filter((k) => k in values).map((k) => {
      const d = defs.find((x) => x.code === k);
      const v = values[k];
      const text = d?.kind === 'bool' ? (v === 'true' ? this.c.yes : this.c.no) : k === KIND_FIELD ? labelFrom(this.s.kinds, v) : (v ?? this.c.dash);
      return { code: k, label: d?.label ?? labelFrom({}, k), value: text };
    });
  });
  statusLabel = (st: string) => labelFrom(this.s.statuses, st);
  at = (iso: string | null | undefined) => zoned(iso, this.zone());
  zoneLine = () => fmt(this.l.zoneNote, { zone: this.zone() });
  signatureOf = (n: number) => (this.record()?.signatures ?? []).find((g) => g.slotNo === n) ?? null;
  slotLine = (n: number) => {
    const label = this.signatureOf(n)?.slotLabel;
    return label ? fmt(this.s.slotLine, { n, label }) : String(n);
  };

  ngOnInit(): void {
    void readLayout(this.api, EXCHANGE_TYPE).then((t) => this.layout.set(t?.layout ?? null));
    void this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    try {
      this.record.set(await this.api.get<ProcedureExchange>(`/procedure-exchanges/${this.id}`));
    } catch (x) {
      this.loadError.set(x as ApiError);
    }
  }

  async close(r: ProcedureExchange): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.actionError.set(null);
    this.closeOpen.set([]);
    this.done.set(null);
    try {
      await this.api.post(`/pack-records/${r.id}/status`, { toStatus: 'acknowledged', reason: null });
      this.done.set(this.s.closed);
      this.toast.show(this.s.closed);
      await this.load();
    } catch (x) {
      const items = closeItems(x);
      if (items.length) this.closeOpen.set(items);
      else this.actionError.set(messageOf(x, this.c.failed));
    } finally {
      this.busy.set(false);
    }
  }
}
