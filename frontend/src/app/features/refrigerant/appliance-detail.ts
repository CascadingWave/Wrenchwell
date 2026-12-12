import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { ref, refR2, refR3 } from '../../core/strings/refrigerant';
import { Saved } from '../../shell/feedback';
import { DirtyTracker } from '../../shell/dirty';
import { StateBanner } from '../../shell/ui';
import { WoDialog } from '../work-orders/dialog';
import { uuidv7 } from '../assets/models';
import { Advisory, ApplianceSummary, ApplianceValue, FormOptions, RefrigerantTransaction, formOptionsOf, itemsOf } from './refrigerant-models';
import { RefrigerantNav, keepsOp, missingText, ruleSetText, words } from './refrigerant-pages';
import { txChips, txRefusal } from './transaction-detail';

type Ask = { code: string; label: string; current: ApplianceValue } | null;

/**
 * Run 14 R1 (REF-03 to REF-07; spec R1 section 6): /refrigerant/appliances/:id (refrigerant.view). The values in force on a chosen date
 * (each value or "unknown", its effective date and edit kind, a link to the attribute history on the asset record), the completeness, the
 * advisory panel (what looks likely, never a decision), the protected value edit dialog (refrigerant.administer; changed or correction with a
 * reason of 10 to 500 characters, through the existing POST /assets/{id}/attributes/{code}), the transactions table and the links to post a
 * transaction and to start a retrofit record.
 */
@Component({
  selector: 'ww-ref-appliance',
  imports: [RouterLink, StateBanner, RefrigerantNav, WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.ra-struck td{text-decoration:line-through}.ra-struck td:last-child{text-decoration:none}.ra-dialog .ww-input,.ra-dialog .ww-textarea{width:100%;max-width:100%;box-sizing:border-box}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li><a routerLink="/refrigerant/appliances">{{ n.appliances }}</a></li>
      <li aria-current="page">{{ heading() }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ heading() }}</h1>@if (summary(); as sm) { <p class="ww-sub">{{ sm.name }}</p> }</div>
      <div class="ww-actions">
        @if (canPost) { <a class="ww-btn ww-btn--primary" routerLink="/refrigerant/post" [queryParams]="{ appliance: id }">{{ s.postHere }}</a> }
        @if (canRetrofit) { <a class="ww-btn" [routerLink]="['/records/pack', 'refrigerant_retrofit', 'new']" [queryParams]="{ assetId: id }">{{ s.retrofit }}</a> }
        <a class="ww-btn" [routerLink]="['/assets', id]">{{ s.attributesLink }}</a>
        <a class="ww-btn" [routerLink]="['/refrigerant/appliances', id, 'results']">{{ r3.history }}</a>
        <a class="ww-btn" [routerLink]="['/refrigerant/appliances', id, 'clocks']">{{ r3.clocks }}</a>
        <a class="ww-btn" [routerLink]="['/refrigerant/appliances', id, 'inspections']">Leak inspection schedule</a>
        <a class="ww-btn" [routerLink]="['/refrigerant/appliances', id, 'retirement']">Retirement record</a></div></div>
    <ww-ref-nav />
    <form role="search" class="ww-filters" [attr.aria-label]="s.on" (submit)="$event.preventDefault()" novalidate>
      <div class="ww-field"><label for="ra-on">{{ s.on }}</label>
        <input class="ww-input" type="date" id="ra-on" name="on" [value]="on()" (change)="setOn($any($event.target).value)" /></div>
    </form>
    <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
    @if (notice()) { <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ notice() }}</p></div> }
    @if (summary(); as sm) {
      <section class="ww-card" aria-labelledby="ra-sum"><h2 id="ra-sum">{{ s.summary }}</h2>
        <dl class="ww-kv"><dt>{{ a.ruleSet }}</dt><dd>{{ rsText(sm.ruleSet) }}</dd>
          <dt>{{ s.completeness }}</dt><dd>@if (sm.needsCompletion) { <span class="ww-chip ww-chip--warning">{{ a.incomplete }}</span> {{ needs(sm) }} } @else { {{ s.ok }} }</dd>
          @if (sm.late === true) { <dt>{{ a.late }}</dt><dd><span class="ww-chip ww-chip--danger">{{ a.late }}</span> {{ s.lateLine }}</dd> }
          @if (sm.late === null && sm.needsCompletion) { <dt>{{ a.late }}</dt><dd>{{ s.lateNoDate }}</dd> }</dl>
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table" data-testid="ref-values"><caption class="ww-sr">{{ caption(sm.on) }}</caption>
          <thead><tr><th scope="col">{{ s.attribute }}</th><th scope="col">{{ s.value }}</th><th scope="col">{{ s.from }}</th><th scope="col">{{ s.kind }}</th>
            <th scope="col">{{ s.history }}</th>@if (canEdit) { <th scope="col"><span class="ww-sr">{{ s.edit }}</span></th> }</tr></thead>
          <tbody>@for (v of values(); track v.code) {
            <tr [attr.data-attribute]="v.code"><th scope="row">{{ v.label }}</th>
              <td>@if (v.value.state === 'set' && v.value.value !== null) { {{ v.value.value }} } @else { <span class="ww-muted">{{ c.unknown }}</span> }</td>
              <td>{{ v.value.effectiveFrom ?? c.dash }}</td><td>{{ kindText(v.value.editKind) }}</td>
              <td><a [routerLink]="['/assets', id]" fragment="t-attributes" [attr.aria-label]="historyFor(v.label)">{{ s.history }}</a></td>
              @if (canEdit) { <td><button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="editFor(v.label)" (click)="open(v.code, v.label, v.value)">{{ s.edit }}</button></td> }</tr>
          }</tbody></table></div>
        @if (!canEdit) { <p class="ww-hint">{{ s.needsAdminister }}</p> }
      </section>
    } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }
    @if (advisory(); as ad) {
      <section class="ww-card" aria-labelledby="ra-adv" data-testid="ref-advisory"><h2 id="ra-adv">{{ s.advisory }}</h2>
        <p class="ww-hint">{{ s.advisoryIntro }}</p>
        <p><strong>{{ ad.text }}</strong></p>
        <p class="ww-hint">{{ asOf(ad) }}@if (ad.likelyRuleSet) { &middot; {{ likely(ad.likelyRuleSet) }} }</p>
        @for (st of ad.sets; track st.set) {
          <div class="ww-tablewrap ww-tablewrap--scroll" [attr.data-set]="st.set"><table class="ww-table">
            <caption>{{ rsText(st.set) }}: {{ verdict(st.verdict) }}</caption>
            <thead><tr><th scope="col">{{ s.check }}</th><th scope="col">{{ s.state }}</th><th scope="col">{{ s.value }}</th><th scope="col">{{ s.threshold }}</th><th scope="col">{{ s.source }}</th></tr></thead>
            <tbody>@for (ck of st.checks; track ck.code) {
              <tr><td>{{ words(ck.code) }}</td><td>{{ checkText(ck.state) }}</td><td>{{ ck.value ?? c.unknown }}</td><td>{{ ck.threshold ?? c.dash }}</td><td>{{ ck.source || c.dash }}</td></tr>
            }</tbody></table></div>
        }
      </section>
    }
    <section class="ww-card" aria-labelledby="ra-tx"><h2 id="ra-tx">{{ s.transactions }}</h2>
      <!-- Run 14 R2 (REF-16, spec R2 3.6): the person-run refresh of the leak-rate calculations of this appliance -->
      @if (canRefresh) {
        <div class="ww-actions"><button type="button" class="ww-btn" data-testid="ref-refresh" [disabled]="refreshing()" (click)="refresh()">{{ t2.refresh }}</button></div>
      }
      @if (refreshLine()) { <p class="ww-hint" role="status" data-testid="ref-refresh-result">{{ refreshLine() }}</p> }
      @if (txError()) { <ww-state [error]="txError()" [what]="s.transactions" (retry)="loadTransactions()" /> }
      @else if (transactions(); as list) {
        @if (!list.length) { <p class="ww-muted">{{ s.txEmpty }}</p> }
        @else {
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table" data-testid="ref-transactions"><caption class="ww-sr">{{ s.txCaption }}</caption>
            <thead><tr><th scope="col">{{ s.when }}</th><th scope="col">{{ s.direction }}</th><th scope="col">{{ s.quantity }}</th><th scope="col">{{ s.type }}</th>
              <th scope="col">{{ t2.reasonCode }}</th><th scope="col">{{ s.performer }}</th><th scope="col">{{ t2.leakRate }}</th><th scope="col">{{ t2.status }}</th>
              <th scope="col"><span class="ww-sr">{{ t2.open }}</span></th></tr></thead>
            <tbody>@for (t of list; track t.id) {
              <tr [class.ra-struck]="reversedIds().has(t.id) || !!t.reversesId" [attr.data-tx]="t.id">
                <td>{{ t.occurredTimeKnown ? t.occurredAt : (t.serviceDate ?? t.occurredAt) }}</td><td>{{ dirText(t.direction) }}</td><td class="ww-num">{{ t.quantityPounds }}</td>
                <td>{{ t.refrigerantType }}</td><td>{{ reasonOf(t.reasonCode) }}</td><td>{{ t.performerName ?? c.dash }}</td><td>{{ t.leakRate ?? c.dash }}</td>
                <td>@if (reversedIds().has(t.id)) { <span class="ww-chip ww-chip--neutral">{{ t2.reversedChip }}</span> }
                  @for (ch of chipsOf(t); track ch.text) { <span [class]="'ww-chip ww-chip--' + ch.tone">{{ ch.text }}</span> }</td>
                <td><a [routerLink]="['/refrigerant/transactions', t.id]" [attr.aria-label]="t2.open + ' ' + t2.title.toLowerCase()">{{ t2.open }}</a></td></tr>
            }</tbody></table></div>
        }
      } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
    </section>
    @if (asking(); as q) {
      <ww-wo-dialog [heading]="dialogTitle(q.label)" [intro]="s.dialogIntro" (dismissed)="close()">
        <form class="ra-dialog" data-ww-form="ref-attr" (submit)="$event.preventDefault(); save(q)" novalidate>
          <fieldset class="ww-field"><legend>{{ s.editKind }}</legend>
            <div class="ww-radio"><input type="radio" id="ra-k-ch" name="editKind" value="changed" [checked]="kind() === 'changed'" (change)="kind.set('changed')" /><label for="ra-k-ch">{{ kinds['changed'] }}</label></div>
            <div class="ww-radio"><input type="radio" id="ra-k-co" name="editKind" value="correction" [checked]="kind() === 'correction'" [disabled]="q.current.state !== 'set'"
              (change)="kind.set('correction')" /><label for="ra-k-co">{{ kinds['correction'] }}</label></div>
          </fieldset>
          <div class="ww-field"><label for="ra-v">{{ s.newValue }} {{ c.req }}</label>
            @if (choicesOf(q.code); as ch) {
              <select class="ww-select" id="ra-v" name="value" (change)="value.set($any($event.target).value)"
                [attr.aria-invalid]="err()['value'] ? true : null" [attr.aria-describedby]="err()['value'] ? 'ra-v-e' : null">
                <option value="" [selected]="!value()">{{ s.chooseValue }}</option>
                @for (v of ch; track v) { <option [value]="v" [selected]="value() === v">{{ v }}</option> }
              </select>
            } @else {
              <input class="ww-input" id="ra-v" name="value" [value]="value()" (input)="value.set($any($event.target).value)"
                [attr.aria-invalid]="err()['value'] ? true : null" [attr.aria-describedby]="err()['value'] ? 'ra-v-e' : null" />
            }
            @if (err()['value']) { <span class="ww-error" id="ra-v-e">{{ err()['value'] }}</span> }</div>
          @if (kind() === 'changed') {
            <div class="ww-field"><label for="ra-f">{{ s.effectiveFrom }} {{ c.req }}</label>
              <input class="ww-input" type="date" id="ra-f" name="effectiveFrom" [value]="from()" (input)="from.set($any($event.target).value)"
                [attr.aria-invalid]="err()['effectiveFrom'] ? true : null" [attr.aria-describedby]="err()['effectiveFrom'] ? 'ra-f-e' : null" />
              @if (err()['effectiveFrom']) { <span class="ww-error" id="ra-f-e">{{ err()['effectiveFrom'] }}</span> }</div>
          }
          <div class="ww-field"><label for="ra-r">{{ s.reason }} {{ c.req }}</label>
            <textarea class="ww-textarea" id="ra-r" name="reason" rows="3" maxlength="500" [value]="reason()" (input)="reason.set($any($event.target).value)"
              [attr.aria-invalid]="err()['reason'] ? true : null" [attr.aria-describedby]="err()['reason'] ? 'ra-r-e' : null"></textarea>
            @if (err()['reason']) { <span class="ww-error" id="ra-r-e">{{ err()['reason'] }}</span> }</div>
          @if (failure()) { <p class="ww-error" role="alert">{{ failure() }}</p> }
          <div class="ww-actions"><button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ busy() ? c.saving : s.save }}</button>
            <button type="button" class="ww-btn" (click)="close()">{{ c.cancel }}</button></div>
        </form>
      </ww-wo-dialog>
    }
  `,
})
export class ApplianceDetailPage implements OnInit {
  readonly s = ref.appliance;
  readonly r3 = refR3.result; // Run 14 R3: the results history and clocks links
  readonly a = ref.appliances;
  readonly n = ref.nav;
  readonly c = ref.common;
  readonly kinds = ref.appliance.editKinds;
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly saved = inject(Saved);
  private readonly dirty = inject(DirtyTracker);
  readonly id: string = inject(ActivatedRoute).snapshot.paramMap.get('id') ?? '';
  readonly canPost = this.session.can('refrigerant.create');
  // Run 14 R2 (REF-16): the refresh needs refrigerant.create and calculations.create (the server decides at the site)
  readonly t2 = { ...refR2.tx, leakRate: refR2.calc.rate, status: refR2.cyl.status };
  readonly canRefresh = this.session.can('refrigerant.create') && this.session.can('calculations.create');
  readonly refreshing = signal(false);
  readonly refreshLine = signal<string | null>(null);
  /** The ids of the rows another row reverses (drawn struck with their reversal). */
  readonly reversedIds = computed(() => new Set((this.transactions() ?? []).map((t) => t.reversesId).filter((x): x is string => !!x)));
  chipsOf = txChips;
  reasonOf = (code: string | null | undefined) => (code ? (refR2.reasons[code] ?? code) : ref.common.dash);
  readonly canEdit = this.session.can('refrigerant.administer');
  readonly canRetrofit = this.session.can('refrigerant.administer') && this.session.can('pack_records.create');
  readonly on = signal('');
  readonly summary = signal<ApplianceSummary | null>(null);
  readonly advisory = signal<Advisory | null>(null);
  readonly transactions = signal<RefrigerantTransaction[] | null>(null);
  /** GET /refrigerant/form-options: the attribute labels and choices (codes in words and a text field when unreadable). */
  readonly options = signal<FormOptions>(formOptionsOf(null));
  readonly error = signal<ApiError | null>(null);
  readonly txError = signal<ApiError | null>(null);
  readonly notice = signal<string | null>(null);
  readonly asking = signal<Ask>(null);
  readonly kind = signal<'changed' | 'correction'>('changed');
  readonly value = signal('');
  readonly from = signal('');
  readonly reason = signal('');
  readonly err = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  private op: string | null = null;
  words = words;
  rsText = ruleSetText;
  readonly heading = computed(() => fmt(ref.appliance.title, { tag: this.summary()?.tag ?? '' }).trim());
  /** The values in force with their labels (the asset's attribute labels when readable, else the code in words). */
  readonly values = computed(() => {
    const sm = this.summary();
    if (!sm) return [];
    const labels = this.options().attributeLabels;
    return Object.entries(sm.values ?? {}).map(([code, value]) => ({ code, value, label: labels[code] || words(code) }));
  });
  /** The choices of a choice attribute, or null for a typed value. */
  choicesOf = (code: string): string[] | null => { const c = this.options().attributeChoices[code]; return c?.length ? c : null; };
  caption = (on: string) => fmt(ref.appliance.summaryCaption, { date: on });
  needs = (sm: ApplianceSummary) => fmt(ref.appliance.needs, { items: missingText(sm.missing ?? []) });
  kindText = (k: string | null) => (k ? (ref.appliance.editKinds[k] ?? words(k)) : ref.common.dash);
  dirText = (d: string) => ref.directions[d] ?? words(d);
  verdict = (v: string) => ref.appliance.verdicts[v] ?? words(v);
  checkText = (v: string) => ref.appliance.checkStates[v] ?? words(v);
  asOf = (ad: Advisory) => fmt(ref.appliance.advisoryAsOf, { date: ad.asOf, set: ruleSetText(ad.ruleSetChosen) });
  likely = (set: string) => fmt(ref.appliance.likely, { set: ruleSetText(set) });
  historyFor = (label: string) => fmt(ref.appliance.historyLink, { label });
  editFor = (label: string) => `${ref.appliance.edit} ${label}`;
  dialogTitle = (label: string) => fmt(ref.appliance.dialogTitle, { label });

  ngOnInit(): void {
    void this.load();
    void this.loadTransactions();
    void this.api.get<Partial<FormOptions>>('/refrigerant/form-options').then((o) => this.options.set(formOptionsOf(o)), () => undefined);
  }

  setOn(v: string): void {
    this.on.set(v);
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    const q = { on: this.on() || null };
    try {
      const [sm, ad] = await Promise.all([
        this.api.get<ApplianceSummary>(`/refrigerant/appliances/${this.id}/summary`, q),
        this.api.get<Advisory>(`/refrigerant/appliances/${this.id}/advisory`, q).catch(() => null),
      ]);
      this.summary.set(sm);
      if (!this.on() && sm?.on) this.on.set(sm.on);
      this.advisory.set(ad ? { ...ad, sets: ad.sets ?? [] } : null);
    } catch (x) {
      this.error.set(x as ApiError);
    }
  }

  async refresh(): Promise<void> {
    if (this.refreshing()) return;
    this.refreshing.set(true);
    this.refreshLine.set(null);
    try {
      const b = await this.api.post<unknown>(`/refrigerant/appliances/${this.id}/calculations/refresh`, {}, { 'X-Client-Operation-Id': uuidv7() });
      const n = itemsOf<unknown>(b).length;
      this.refreshLine.set(n ? fmt(refR2.tx.refreshed, { n }) : refR2.tx.refreshNone);
      await this.loadTransactions();
    } catch (x) {
      this.refreshLine.set(txRefusal(x, refR2.tx.failed));
    } finally {
      this.refreshing.set(false);
    }
  }

  async loadTransactions(): Promise<void> {
    this.txError.set(null);
    try {
      this.transactions.set(itemsOf<RefrigerantTransaction>(await this.api.get<unknown>('/refrigerant/transactions', { applianceId: this.id })));
    } catch (x) {
      this.txError.set(x as ApiError);
    }
  }

  open(code: string, label: string, current: ApplianceValue): void {
    this.kind.set('changed');
    this.value.set('');
    this.from.set('');
    this.reason.set('');
    this.err.set({});
    this.failure.set(null);
    this.notice.set(null);
    this.op = null;
    this.asking.set({ code, label, current });
  }

  close(): void {
    this.dirty.clear('ref-attr');
    this.asking.set(null);
  }

  async save(q: NonNullable<Ask>): Promise<void> {
    const e: Record<string, string> = {};
    const v = this.value().trim();
    const reason = this.reason().trim();
    const correction = this.kind() === 'correction';
    const from = correction ? (q.current.effectiveFrom ?? '') : this.from();
    if (!v) e['value'] = this.s.valueRequired;
    if (!from) e['effectiveFrom'] = this.s.dateRequired;
    if (reason.length < 10 || reason.length > 500) e['reason'] = ref.common.reasonLength;
    this.err.set(e);
    if (Object.keys(e).length || this.busy()) return;
    this.busy.set(true);
    this.failure.set(null);
    this.op ??= uuidv7();
    try {
      await this.api.post(`/assets/${this.id}/attributes/${encodeURIComponent(q.code)}`,
        { value: v, effectiveFrom: from, editKind: this.kind(), reason }, { 'X-Client-Operation-Id': this.op });
      this.op = null;
      this.close();
      this.saved.saved(this.s.saved);
      this.notice.set(this.s.saved);
      await this.load();
    } catch (x) {
      if (!keepsOp(x)) this.op = null;
      const ex = x as ApiError;
      if (ex instanceof ApiError && ex.kind === 'validation') this.err.set(ex.fieldErrors());
      this.failure.set(ex?.problem?.detail ?? this.s.failed);
    } finally {
      this.busy.set(false);
    }
  }
}
