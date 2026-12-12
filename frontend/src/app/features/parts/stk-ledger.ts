import { HttpClient } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { OpApi } from '../work-orders/op-api';
import { CostingCutoverView, INVENTORY_FORMS, KINDS, LedgerRow, LocationView, OpAttempt, OverrideReportRow, SettingsView, itemsOf, messageOf, qty, signedQty, usd } from './parts-models';
import { p16 } from './parts-r16-strings';
import { prt } from './parts-strings';
import { prt2 } from './parts-r2-strings';
import { exportHref } from './parts-r4-models';
import { p4 } from './parts-r4-strings';
import { StkAdjust } from './stk-adjust';

type Tab = 'all' | 'overrides';
type Filters = { kind: string; storeroomId: string; from: string; to: string };

/**
 * scr-stk-ledger (/parts/stock/ledger; INV-11, INV-12, INV-10): tabs All movements (the append-only ledger, filtered on the server by type,
 * storeroom and dates, by the part of ?partId= / bin of ?binId=, and by the search box: q, part number, bin or storeroom code) and Negative stock
 * overrides (the report; Export CSV with inventory.export). Post a movement opens scr-stk-adjust; each row's Reverse transaction opens its
 * stk-reverse form (inventory.adjust; the server refuses a second or a reversal's reversal). Unit cost only with work_orders.view_costs.
 * Settings (inventory.administer): Allow negative stock is drafted by one administrator (stk-settings, with a reason) and approved by another;
 * the drafter sees Approve disabled with the reason.
 */
@Component({
  selector: 'ww-stk-ledger',
  imports: [RouterLink, StateBanner, StkAdjust],
  changeDetection: ChangeDetectionStrategy.OnPush,
  preserveWhitespaces: true,
  styles: [`
    .stk-tabs{display:flex;flex-wrap:wrap;border-bottom:1px solid var(--ww-border);margin:var(--ww-s4) 0}
    .stk-tabs button{background:none;border:0;border-bottom:3px solid transparent;min-height:44px;padding:0 var(--ww-s4);font:inherit;color:var(--ww-ink);cursor:pointer}
    .stk-tabs button[aria-selected="true"]{border-bottom-color:var(--ww-brand-dark);font-weight:600;color:var(--ww-brand-dark)}
    .stk-why{font-size:13px;color:var(--ww-mid);margin:4px 0 0}
    .stk-settings{margin-top:var(--ww-s5, 32px)}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.parts }}</li><li aria-current="page">{{ c.stock }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      <div class="ww-mainaction">
        <button type="button" class="ww-btn ww-btn--primary" [disabled]="!canMove" [attr.aria-describedby]="canMove ? null : 'stk-post-why'" (click)="posting.set(true)">{{ s.post }}</button>
        @if (!canMove) { <p class="stk-why" id="stk-post-why">{{ s.postWhy }}</p> }
        <p><a class="ww-btn" routerLink="/parts/stock/transfers">{{ transfersLink }}</a></p>
        @if (canExport) { <p><a class="ww-btn" [href]="ledgerExport" download>{{ exportLabel }}</a> <a class="ww-btn" [href]="stockExport" download>{{ stockExportLabel }}</a></p> }
      </div>
    </div>
    <div class="stk-tabs" role="tablist" [attr.aria-label]="s.title">
      <button type="button" role="tab" id="stk-tab-all" aria-controls="stk-panel" [attr.aria-selected]="tab() === 'all'" (click)="go('all')">{{ s.tabs.all }}</button>
      <button type="button" role="tab" id="stk-tab-overrides" aria-controls="stk-panel" [attr.aria-selected]="tab() === 'overrides'" (click)="go('overrides')">{{ s.tabs.overrides }}</button>
    </div>
    <div id="stk-panel" role="tabpanel" [attr.aria-labelledby]="'stk-tab-' + tab()">
      @if (tab() === 'all') {
        <form class="ww-filters" role="search" [attr.aria-label]="s.filterForm" (submit)="$event.preventDefault(); apply()">
          <div class="ww-field ww-search"><label for="stk-q">{{ l.search }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" id="stk-q" type="search" [placeholder]="l.searchHint" [value]="search()" (input)="search.set($any($event.target).value)"></div>
          <div class="ww-field"><label for="stk-kind">{{ s.kind }} <span class="ww-req">{{ c.opt }}</span></label>
            <select class="ww-select" id="stk-kind" (change)="patch({ kind: $any($event.target).value })">
              <option value="" [selected]="!draft().kind">{{ s.allKinds }}</option>
              @for (k of kinds; track k) { <option [value]="k" [selected]="draft().kind === k">{{ kindWord(k) }}</option> }
            </select></div>
          @if (rooms().length) {
            <div class="ww-field"><label for="stk-room">{{ s.storeroom }} <span class="ww-req">{{ c.opt }}</span></label>
              <select class="ww-select" id="stk-room" (change)="patch({ storeroomId: $any($event.target).value })">
                <option value="" [selected]="!draft().storeroomId">{{ s.allStorerooms }}</option>
                @for (r of rooms(); track r.id) { <option [value]="r.id" [selected]="draft().storeroomId === r.id">{{ r.code }}</option> }
              </select></div>
          }
          <div class="ww-field"><label for="stk-from">{{ s.from }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" id="stk-from" type="date" [value]="draft().from" (change)="patch({ from: $any($event.target).value })"></div>
          <div class="ww-field"><label for="stk-to">{{ s.to }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" id="stk-to" type="date" [value]="draft().to" (change)="patch({ to: $any($event.target).value })"></div>
          <button class="ww-btn" type="submit">{{ c.apply }}</button>
        </form>
        @if (loadError(); as e) { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
        @else if (rows()) {
          @if (shown().length) {
            <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
              <thead><tr><th scope="col">{{ s.date }}</th><th scope="col">{{ s.kind }}</th><th scope="col">{{ s.part }}</th><th scope="col">{{ s.bin }}</th>
                <th scope="col" class="ww-r">{{ s.quantity }}</th>@if (canSeeCosts) { <th scope="col" class="ww-r">{{ s.unitCost }}</th> }
                <th scope="col">{{ s.source }}</th><th scope="col">{{ s.by }}</th><th scope="col">{{ s.reason }}</th>@if (canAdjust) { <th scope="col">{{ s.actions }}</th> }</tr></thead>
              <tbody>@for (t of shown(); track t.id) {
                <tr><td>{{ when(t.recordedAt) }}</td>
                  <td>{{ kindWord(t.kind) }}
                    @if (t.reversesTransactionId) { <span class="ww-chip ww-chip--info">{{ s.reversal }}</span> }
                    @if (t.reversedById) { <span class="ww-chip ww-chip--neutral">{{ s.reversed }}</span> }
                    @if (t.negativeOverride) { <span class="ww-chip ww-chip--danger">{{ s.override }}</span> }
                    @if (t.costingMethod === 'fifo') { <span class="ww-chip ww-chip--neutral stk-fifo-tag">{{ k.fifoTag }}</span> }</td>
                  <td><a class="ww-rec ww-mono" [routerLink]="['/parts', t.partId]">{{ t.partNumber }}</a></td>
                  <td class="ww-mono">{{ t.storeroomCode }} / {{ t.binCode }}</td>
                  <td class="ww-r ww-num">{{ sq(t.quantityBase) }} {{ t.unitCode }}</td>
                  @if (canSeeCosts) { <td class="ww-r ww-num">{{ money(t.unitCostUsd) }}</td> }
                  <td>{{ sourceWord(t.sourceType) }}@if (t.workOrderId) { <a [routerLink]="['/work-orders', t.workOrderId]">{{ s.openWo }}</a> }</td>
                  <td>{{ t.actorName ?? c.dash }}</td>
                  <td>{{ t.reason ?? c.dash }}</td>
                  @if (canAdjust) { <td>@if (t.reversalAllowed !== false) { <button type="button" class="ww-btn ww-btn-sm" (click)="reversing.set(t)">{{ s.reverse }}</button> }</td> }</tr>
              }</tbody></table>
              <div class="ww-listfoot"><span role="status">{{ fmtText(s.showing, { n: shown().length }) }}</span></div></div>
          } @else if (filtered()) { <div class="ww-empty"><h2>{{ s.noMatch }}</h2></div> }
          @else { <div class="ww-empty"><h2>{{ s.empty }}</h2></div> }
        } @else { <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ c.loading }}</div></div> }
      } @else {
        <p class="ww-sub">{{ s.ovIntro }}</p>
        <div class="ww-actions">
          <div><button type="button" class="ww-btn" [disabled]="!canExport || busy()" [attr.aria-describedby]="canExport ? null : 'stk-export-why'" (click)="exportCsv()">{{ s.exportCsv }}</button>
            @if (!canExport) { <p class="stk-why" id="stk-export-why">{{ s.exportWhy }}</p> }</div>
        </div>
        @if (exportError(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ s.exportFailed }}</h2><p>{{ f }}</p></div></div> }
        @if (overridesError(); as e) { <ww-state [error]="e" [what]="s.what" (retry)="loadOverrides()" /> }
        @else if (overrides(); as list) {
          @if (list.length) {
            <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.ovCaption }}</caption>
              <thead><tr><th scope="col">{{ s.date }}</th><th scope="col">{{ s.part }}</th><th scope="col">{{ s.bin }}</th><th scope="col" class="ww-r">{{ s.ovQty }}</th>
                <th scope="col" class="ww-r">{{ s.ovAfter }}</th><th scope="col" class="ww-r">{{ s.ovNow }}</th><th scope="col">{{ s.reason }}</th><th scope="col">{{ s.ovUser }}</th></tr></thead>
              <tbody>@for (o of list; track o.transactionId) {
                <tr><td>{{ when(o.recordedAt) }}</td><td class="ww-mono">{{ o.partNumber }}</td><td class="ww-mono">{{ o.storeroomCode }} / {{ o.binCode }}</td>
                  <td class="ww-r ww-num">{{ sq(o.quantity) }}</td><td class="ww-r ww-num">{{ q(o.balanceAfter) }}</td><td class="ww-r ww-num">{{ q(o.currentBalance) }}</td>
                  <td>{{ o.reason ?? c.dash }}</td><td>{{ o.userName ?? c.dash }}</td></tr>
              }</tbody></table></div>
          } @else { <div class="ww-empty"><h2>{{ s.ovEmpty }}</h2><p>{{ s.ovEmptyBody }}</p></div> }
        } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
      }
    </div>

    @if (canAdminister) {
      <section class="ww-card stk-settings" aria-labelledby="stk-settings-h"><h2 id="stk-settings-h">{{ s.settings }}</h2>
        @if (settings(); as st) {
          <p>{{ fmtText(s.current, { state: st.allowNegativeStock ? s.on : s.off }) }}</p>
          <p id="stk-costing-current">{{ fmtText(k.current, { method: methodWord(st.costingMethod) }) }}@if (st.costingSince) { {{ fmtText(k.since, { at: when(st.costingSince) }) }} }</p>
          @if (st.pendingDraft; as pd) {
            <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">i</span><div>
              <p>{{ fmtText(s.pending, { state: pd.allowNegativeStock ? s.on : s.off, who: pd.draftedByName ?? c.dash, at: when(pd.draftedAt) }) }}</p>
              @if (pd.costingMethod) { <p id="stk-costing-pending">{{ fmtText(k.pending, { method: methodWord(pd.costingMethod) }) }}</p> }
              <button type="button" class="ww-btn ww-btn--primary" [disabled]="mine(pd.draftedBy) || !canSetOnAllSites || busy()" [attr.aria-describedby]="mine(pd.draftedBy) || !canSetOnAllSites ? 'stk-approve-why' : null" (click)="approve(pd.draftId)">{{ s.approve }}</button>
              @if (mine(pd.draftedBy)) { <p class="stk-why" id="stk-approve-why">{{ s.approveWhy }}</p> } @else if (!canSetOnAllSites) { <p class="stk-why" id="stk-approve-why">{{ settingsWhy }}</p> }</div></div>
          }
          <form class="ww-form" [attr.data-ww-form]="f.settings" (submit)="$event.preventDefault(); draftSetting(st)" novalidate>
            <div class="ww-field"><label class="ww-check" for="stk-allow"><input type="checkbox" id="stk-allow" name="allowNegativeStock" [checked]="allow()" (change)="allow.set($any($event.target).checked)"
              aria-describedby="stk-allow-h"> {{ s.allowNegative }}</label><span class="ww-hint" id="stk-allow-h">{{ s.allowNegativeHint }}</span></div>
            <fieldset class="ww-field" id="stk-costing" aria-describedby="stk-costing-note"><legend>{{ k.legend }}</legend>
              <label class="ww-check" for="stk-costing-average"><input type="radio" id="stk-costing-average" name="costingMethod" value="average" [checked]="method() === 'average'" (change)="method.set('average'); methodTouched.set(true)"> {{ k.average }}</label>
              <label class="ww-check" for="stk-costing-fifo"><input type="radio" id="stk-costing-fifo" name="costingMethod" value="fifo" [checked]="method() === 'fifo'" (change)="method.set('fifo'); methodTouched.set(true)"> {{ k.fifo }}</label>
              <span class="ww-hint" id="stk-costing-note">{{ k.note }}</span></fieldset>
            <div class="ww-field" [class.is-invalid]="!!settingsReasonError()"><label for="stk-set-reason">{{ s.settingsReason }} <span class="ww-req">{{ c.req }}</span></label>
              <textarea class="ww-textarea" id="stk-set-reason" name="reason" rows="2" maxlength="520" [value]="settingsReason()" (input)="settingsReason.set($any($event.target).value)"
                [attr.aria-invalid]="settingsReasonError() ? 'true' : null" [attr.aria-describedby]="settingsReasonError() ? 'stk-set-reason-e' : null"></textarea>
              @if (settingsReasonError(); as m) { <span class="ww-error" id="stk-set-reason-e">{{ m }}</span> }</div>
            @if (settingsError(); as m) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ s.settingsFailed }}</h2><p>{{ m }}</p></div></div> }
            <div class="ww-formfoot"><button type="submit" class="ww-btn" [disabled]="busy() || !canSetOnAllSites" [attr.aria-describedby]="canSetOnAllSites ? null : 'stk-draft-why'">{{ s.draft }}</button>
              @if (!canSetOnAllSites) { <p class="stk-why" id="stk-draft-why">{{ settingsWhy }}</p> }</div>
          </form>
          <section aria-labelledby="stk-costing-history-h"><h3 id="stk-costing-history-h">{{ k.history }}</h3>
            @if (historyError(); as he) { <ww-state [error]="he" [what]="k.history" (retry)="loadHistory()" /> }
            @else if (cutovers().length) {
              <div class="ww-tablewrap"><table class="ww-table" id="stk-costing-history"><caption class="ww-sr">{{ k.historyCaption }}</caption>
                <thead><tr><th scope="col">{{ k.when }}</th><th scope="col">{{ k.from }}</th><th scope="col">{{ k.to }}</th><th scope="col">{{ k.approvedBy }}</th><th scope="col">{{ k.reason }}</th></tr></thead>
                <tbody>@for (h of cutovers(); track h.id) {
                  <tr><td>{{ when(h.effectiveAt) }}</td><td>{{ methodWord(h.previousMethod) }}</td><td>{{ methodWord(h.method) }}</td><td>{{ h.approvedByName ?? c.dash }}</td><td>{{ h.reason }}</td></tr>
                }</tbody></table></div>
            } @else { <p class="ww-sub" id="stk-costing-history-empty">{{ k.historyEmpty }}</p> }
          </section>
        } @else if (settingsLoadError(); as e) { <ww-state [error]="e" [what]="s.settings" (retry)="loadSettings()" /> }
        @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
      </section>
    }

    @if (posting()) { <ww-stk-adjust (done)="posted()" (closed)="posting.set(false)" /> }
    @if (reversing(); as r) { <ww-stk-adjust [reverse]="r" (done)="posted()" (closed)="reversing.set(null)" /> }
  `,
})
export class StkLedger implements OnInit {
  readonly s = prt.ledger;
  readonly k = p16.costing;
  /** Run 16 R1 (INV-14): the costing method radio and the cut-over history. */
  readonly method = signal<string>('average');
  /** Run 17 final review (FR-2): the person chose a method on the radio buttons (else the form only shows the loaded one). */
  readonly methodTouched = signal(false);
  readonly cutovers = signal<CostingCutoverView[]>([]);
  readonly transfersLink = prt2.transfers.ledgerLink;
  readonly l = prt.list;
  readonly c = prt.common;
  readonly f = INVENTORY_FORMS;
  readonly kinds = KINDS;
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly http = inject(HttpClient);
  private readonly session = inject(Session);
  private readonly toast = inject(Toast);
  private readonly dirty = inject(DirtyTracker);
  private readonly title = inject(Title);
  private readonly query = inject(ActivatedRoute).snapshot.queryParamMap;
  readonly canMove = this.session.can('inventory.receive') || this.session.can('inventory.adjust');
  /** Run 5 R4b (INV-33, K234): the ledger and the stock by part and bin exports (inventory.export; canExport is the R1 one below). */
  readonly ledgerExport = exportHref('/inventory/ledger/export.csv');
  readonly stockExport = exportHref('/inventory/stock/export.csv');
  readonly exportLabel = p4.extras.exportMovements; // Developer (K249): distinct from the overrides tab's Export CSV
  readonly stockExportLabel = p4.extras.exportStock;
  readonly canAdjust = this.session.can('inventory.adjust');
  readonly canExport = this.session.can('inventory.export');
  readonly canAdminister = this.session.can('inventory.administer');
  /** Run 5 R4b: the settings draft and approve are organization-wide (OnAllSites): administer at every site. */
  readonly canSetOnAllSites = this.session.canOnAllSites('inventory.administer');
  readonly settingsWhy = prt.ledger.settingsAllSitesWhy;
  readonly canSeeCosts = this.session.can('work_orders.view_costs');
  private readonly attempt = new OpAttempt();

  readonly tab = signal<Tab>('all');
  readonly rows = signal<LedgerRow[] | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly overrides = signal<OverrideReportRow[] | null>(null);
  readonly overridesError = signal<ApiError | null>(null);
  readonly exportError = signal<string | null>(null);
  readonly rooms = signal<LocationView[]>([]);
  readonly draft = signal<Filters>({ kind: '', storeroomId: '', from: '', to: '' });
  private readonly applied = signal<Filters>({ kind: '', storeroomId: '', from: '', to: '' });
  readonly search = signal('');
  private readonly appliedSearch = signal('');
  readonly posting = signal(false);
  readonly reversing = signal<LedgerRow | null>(null);
  readonly busy = signal(false);
  readonly settings = signal<SettingsView | null>(null);
  readonly settingsLoadError = signal<ApiError | null>(null);
  /** Run 17 R2 (FX17-19, OR65): the cut-over history read failed (shown in the history section only). */
  readonly historyError = signal<ApiError | null>(null);
  readonly settingsError = signal<string | null>(null);
  readonly settingsReason = signal('');
  readonly settingsReasonError = signal<string | null>(null);
  readonly allow = signal(false);
  private seq = 0;

  readonly shown = computed(() => this.rows() ?? []);
  readonly filtered = computed(() => !!this.appliedSearch().trim() || Object.values(this.applied()).some((v) => !!v));

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    void this.load();
    void this.api.get<unknown>('/inventory/locations', { kind: 'storeroom' }).then((b) => this.rooms.set(itemsOf<LocationView>(b)), () => undefined);
    if (this.canAdminister) void this.loadSettings();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    const f = this.applied();
    const seq = ++this.seq;
    try {
      const body = await this.api.get<unknown>('/inventory/transactions', {
        q: this.appliedSearch().trim() || null, partId: this.query.get('partId'), binId: this.query.get('binId'), kind: f.kind || null, storeroomId: f.storeroomId || null,
        from: f.from ? new Date(`${f.from}T00:00:00`).toISOString() : null, to: f.to ? new Date(`${f.to}T23:59:59`).toISOString() : null, take: 200,
      });
      if (seq === this.seq) this.rows.set(itemsOf<LedgerRow>(body));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (seq === this.seq) this.loadError.set(x);
    }
  }

  async loadOverrides(): Promise<void> {
    this.overridesError.set(null);
    try {
      this.overrides.set(itemsOf<OverrideReportRow>(await this.api.get<unknown>('/inventory/reports/negative-overrides')));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.overridesError.set(x);
    }
  }

  async loadSettings(): Promise<void> {
    this.settingsLoadError.set(null);
    try {
      const st = await this.api.get<SettingsView>('/inventory/settings');
      this.settings.set(st);
      this.allow.set(st.allowNegativeStock);
      // Run 17 R2 (FX17-19, OR60): a pending method draft is what the form starts from, so re-drafting one flag keeps it
      this.method.set(st.pendingDraft?.costingMethod ?? st.costingMethod ?? 'average');
      this.methodTouched.set(false);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.settingsLoadError.set(x);
      return;
    }
    await this.loadHistory();
  }

  /** Run 17 R2 (FX17-19, OR65): the cut-over history in its own request: a failure shows in the history section with a retry, never blanks the card. */
  async loadHistory(): Promise<void> {
    this.historyError.set(null);
    try {
      this.cutovers.set(await this.api.get<CostingCutoverView[]>('/inventory/costing/cutovers'));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.historyError.set(x);
    }
  }

  go(t: Tab): void {
    this.tab.set(t);
    if (t === 'overrides') void this.loadOverrides();
  }

  patch(p: Partial<Filters>): void {
    this.draft.set({ ...this.draft(), ...p });
  }

  apply(): void {
    this.appliedSearch.set(this.search());
    this.applied.set({ ...this.draft() });
    void this.load();
  }

  posted(): void {
    this.posting.set(false);
    this.reversing.set(null);
    void this.load();
    if (this.overrides()) void this.loadOverrides();
  }

  mine(userId: string): boolean {
    return this.session.me()?.user.id === userId;
  }

  async draftSetting(st: SettingsView): Promise<void> {
    if (this.busy()) return;
    this.settingsError.set(null);
    const reason = this.settingsReason().trim();
    this.settingsReasonError.set(reason.length < 3 || reason.length > 500 ? this.c.reasonRequired : null);
    if (this.settingsReasonError()) return;
    if (this.allow() === st.allowNegativeStock && this.method() === (st.costingMethod ?? 'average') && !st.pendingDraft) {
      this.settingsError.set(this.s.noChange);
      return;
    }
    // OR51: the method is sent only when the person changed it (null keeps the current one on the server), so a page loaded before another
    // administrator's switch can never draft a cut-over back to the method it shows
    // Run 17 R2 (FX17-19, OR60): a pending draft's method is sent again (a new draft replaces the pending one and would otherwise drop it)
    // Run 17 final review (FR-2): decided on a FRESH read at save time. A method the person chose is sent only when it differs from the live
    // method (choosing the live method sends none); an untouched form re-sends the pending method only while that draft is still pending, so
    // a stale page never revives a draft that was approved, rejected or replaced meanwhile
    this.busy.set(true);
    let body: { allowNegativeStock: boolean; reason: string; costingMethod?: string };
    try {
      const fresh = await this.api.get<SettingsView>('/inventory/settings');
      const live = fresh.costingMethod ?? 'average';
      const pending = fresh.pendingDraft?.costingMethod ?? null;
      const changed = this.methodTouched() ? this.method() !== live : pending !== null && this.method() === pending;
      body = changed ? { allowNegativeStock: this.allow(), costingMethod: this.method(), reason } : { allowNegativeStock: this.allow(), reason };
    } catch (x) {
      this.busy.set(false);
      if (!(x instanceof ApiError)) throw x;
      this.settingsError.set(messageOf(x, this.s.settingsFailed));
      return;
    }
    try {
      await this.op.put('/inventory/settings', body, this.attempt.op(body));
      this.attempt.done();
      this.dirty.clear(this.f.settings);
      this.settingsReason.set('');
      this.toast.show(this.s.drafted);
      await this.loadSettings();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      this.settingsError.set(messageOf(x, this.s.settingsFailed));
    } finally {
      this.busy.set(false);
    }
  }

  async approve(draftId: string): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.settingsError.set(null);
    try {
      const res = await this.op.post<SettingsView>(`/inventory/settings/drafts/${draftId}/approve`, {}, this.attempt.op({ approve: draftId }));
      this.attempt.done();
      await this.loadSettings();
      this.toast.show(fmt(this.s.approved, { state: (this.settings()?.allowNegativeStock ?? res?.allowNegativeStock) ? this.s.on : this.s.off }));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      this.settingsError.set(messageOf(x, this.s.settingsFailed));
    } finally {
      this.busy.set(false);
    }
  }

  async exportCsv(): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.exportError.set(null);
    try {
      const blob = await firstValueFrom(this.http.get('/api/v1/inventory/reports/negative-overrides.csv', { responseType: 'blob' }));
      const url = URL.createObjectURL(blob);
      const a = document.createElement('a');
      a.href = url;
      a.download = 'negative-stock-overrides.csv';
      a.click();
      setTimeout(() => URL.revokeObjectURL(url), 1000);
    } catch {
      this.exportError.set(this.s.exportFailed);
    } finally {
      this.busy.set(false);
    }
  }

  q = (n: number | null | undefined) => qty(n);
  sq = (n: number) => signedQty(n);
  money = (n: number | null | undefined) => usd(n);
  kindWord = (k: string) => prt.kinds[k] ?? k;
  sourceWord = (s: string) => prt.sources[s] ?? s;
  fmtText = (t: string, v: Record<string, string | number | null | undefined>) => fmt(t, v);
  /** Run 16 R1 (INV-14): the plain word for a costing method. */
  methodWord(m: string | null | undefined): string { return p16.costing.methods[m ?? 'average'] ?? (m ?? ''); }

  when = (iso: string) => {
    const zone = this.session.me()?.organization.defaultTimeZone ?? 'UTC';
    const t = new Date(iso);
    return Number.isNaN(t.getTime()) ? iso : `${t.toLocaleString('en-US', { dateStyle: 'medium', timeStyle: 'short', timeZone: zone })} (${zone})`;
  };
}
