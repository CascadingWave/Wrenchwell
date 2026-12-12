import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { refR2, refR7 } from '../../core/strings/refrigerant';
import { DirtyTracker } from '../../shell/dirty';
import { uuidv7 } from '../assets/models';
import { ADDITION_REASONS, itemsOf, toPounds } from './refrigerant-models';
import { keepsOp } from './refrigerant-pages';

interface QuickContext {
  applianceId: string; applianceName: string; location: string | null; refrigerantType: string | null; fullCharge: string | { state?: string } | null;
  lastResultState: string | null; openCylinders: { id: string; code: string; refrigerantType?: string | null }[]; reasons: { code: string; label: string }[]; today: string;
}
interface Posted {
  transaction: { id: string; applianceId?: string }; calculation?: { state?: string; stateReason?: string | null; ratePercent?: string | null } | null;
  exceedance?: { id: string } | null; exceedanceId?: string | null;
}

const FORM_KEY = 'ref-quick-add';

/**
 * Run 14 R7 (REF-71; spec R7 section 8): /refrigerant/add/:code (refrigerant.create, phone shell). The scanned code resolves to the appliance; one
 * screen takes the cylinder (or none), pounds and ounces on a numeric pad, a reason chip and Save through the R2 posting route with a client
 * operation id (a retry replays). The result words come from the post answer; the screen never says "compliant". Online only (REF-72 is the
 * offline half). A code with no appliance child offers the minimal inline appliance (RR6): recording is never blocked.
 */
@Component({
  selector: 'ww-ref-quick-add',
  imports: [RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.qa-chips{display:flex;flex-wrap:wrap;gap:var(--ww-s2)}.qa-chips .ww-btn{min-height:3rem}.qa-nums{display:flex;gap:var(--ww-s3)}
    .qa-nums .ww-input{font-size:1.5rem;min-height:3.5rem;width:100%}.qa-save{min-height:3.5rem;width:100%;font-size:1.25rem}`],
  template: `
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    @if (offline()) { <div class="ww-banner ww-banner--stale" role="alert" data-testid="qa-offline"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span><p>{{ s.offline }}</p></div> }
    @if (state() === 'loading') { <div class="ww-loading" role="status">{{ s.loading }}</div> }
    @else if (state() === 'unavailable') { <div class="ww-banner ww-banner--error" role="alert"><p>{{ s.unavailable }}</p></div> }
    @else if (state() === 'none') {
      <section class="ww-card" aria-labelledby="qa-nf"><h2 id="qa-nf">{{ s.notFound }}</h2><p>{{ s.notFoundBody }}</p>
        @if (assetId()) {
          <h3>{{ s.newTitle }}</h3><p class="ww-hint">{{ s.newHint }}</p>
          <form class="ww-form" data-ww-form="ref-quick-add-new" (submit)="$event.preventDefault(); createNew()" novalidate>
            <div class="ww-field"><label for="qa-nn">{{ s.newName }}</label><input class="ww-input" id="qa-nn" name="newName" maxlength="200" [value]="newName()" (input)="newName.set($any($event.target).value)" /></div>
            <div class="ww-field"><label for="qa-nt">{{ s.newType }}</label><input class="ww-input" id="qa-nt" name="newType" maxlength="60" [value]="newType()" (input)="newType.set($any($event.target).value)" /></div>
            @if (error()) { <span class="ww-error" role="alert">{{ error() }}</span> }
            <div class="ww-actions"><button type="submit" class="ww-btn ww-btn--primary">{{ s.newAdd }}</button></div>
          </form>
        }
      </section>
    }
    @else if (result(); as r) {
      <section class="ww-card" aria-labelledby="qa-res" data-testid="qa-result" role="status"><h2 id="qa-res" tabindex="-1">{{ s.savedTitle }}</h2>
        <p><strong>{{ s.result }}: {{ stateWord(r) }}</strong>@if (reasonWord(r)) { ({{ reasonWord(r) }}) }@if (r.calculation?.ratePercent) { &middot; {{ s.rate }} {{ r.calculation?.ratePercent }} % }</p>
        <p><a routerLink="/reports/compliance/ref.appliance_rates">{{ s.formula }}</a></p>
        @if (reviewId(r); as rid) { <p>{{ s.reviewStarted }} <a [routerLink]="['/refrigerant/exceedances', rid]">{{ s.openReview }}</a></p> }
        <div class="ww-actions"><a class="ww-btn" [routerLink]="['/refrigerant/appliances', ctx()!.applianceId]">{{ s.openAppliance }}</a>
          <button type="button" class="ww-btn ww-btn--primary" (click)="another()">{{ s.another }}</button></div>
      </section>
    }
    @else if (ctx(); as c) {
      <form class="ww-form ww-card" [attr.data-ww-form]="formKey" (submit)="$event.preventDefault(); submit()" novalidate [attr.aria-label]="s.title">
        <dl class="ww-kv" data-testid="qa-appliance"><dt>{{ s.appliance }}</dt><dd>{{ c.applianceName }}</dd>
          @if (c.location) { <dt>{{ s.location }}</dt><dd>{{ c.location }}</dd> }
          @if (c.refrigerantType) { <dt>{{ s.type }}</dt><dd>{{ c.refrigerantType }}</dd> }
          <dt>{{ s.fullCharge }}</dt><dd>{{ chargeText() }}</dd>
          @if (c.lastResultState) { <dt>{{ s.lastResult }}</dt><dd>{{ word(c.lastResultState) }}</dd> }</dl>
        <div class="ww-field"><label for="qa-cyl">{{ s.cylinder }}</label>
          <select class="ww-select" id="qa-cyl" name="cylinder" (change)="cylinder.set($any($event.target).value)">
            <option value="none" [selected]="cylinder() === 'none'">{{ s.noCylinder }}</option>
            @for (k of c.openCylinders; track k.id) { <option [value]="k.id" [selected]="cylinder() === k.id">{{ k.code }}</option> }
          </select></div>
        @if (cylinder() === 'none') {
          <div class="ww-field"><label for="qa-nocyl-reason">{{ s.noCylinderReason }}</label>
            <input class="ww-input" id="qa-nocyl-reason" name="noCylinderReason" maxlength="500" [value]="noCylReason()" (input)="noCylReason.set($any($event.target).value)" /></div>
        }
        <div class="qa-nums">
          <div class="ww-field"><label for="qa-lb">{{ s.pounds }}</label>
            <input class="ww-input" id="qa-lb" name="pounds" inputmode="numeric" autocomplete="off" [value]="pounds()" (input)="pounds.set($any($event.target).value)" /></div>
          <div class="ww-field"><label for="qa-oz">{{ s.ounces }}</label>
            <input class="ww-input" id="qa-oz" name="ounces" inputmode="decimal" autocomplete="off" [value]="ounces()" (input)="ounces.set($any($event.target).value)" /></div>
        </div>
        <fieldset class="ww-field"><legend>{{ s.reason }}</legend>
          <div class="qa-chips">@for (r of c.reasons; track r.code) {
            <button type="button" class="ww-btn" data-testid="qa-reason" [class.ww-btn--primary]="reason() === r.code" [attr.aria-pressed]="reason() === r.code" (click)="reason.set(r.code)">{{ r.label }}</button> }</div>
        </fieldset>
        @if (error()) { <div class="ww-banner ww-banner--error" role="alert" data-testid="qa-error"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ error() }}</p></div> }
        <div class="ww-actions"><button type="submit" class="ww-btn ww-btn--primary qa-save" [disabled]="busy() || offline()">{{ busy() ? s.saving : s.save }}</button></div>
      </form>
    }
  `,
})
export class QuickAddPage implements OnInit {
  readonly s = refR7.quick;
  readonly formKey = FORM_KEY;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly dirty = inject(DirtyTracker);

  readonly state = signal<'loading' | 'ready' | 'none' | 'unavailable'>('loading');
  readonly ctx = signal<QuickContext | null>(null);
  readonly assetId = signal('');
  readonly offline = signal(typeof navigator !== 'undefined' && navigator.onLine === false);
  readonly cylinder = signal('none');
  readonly noCylReason = signal('');
  readonly pounds = signal('');
  readonly ounces = signal('');
  readonly reason = signal('');
  readonly error = signal('');
  readonly busy = signal(false);
  readonly result = signal<Posted | null>(null);
  readonly newName = signal('');
  readonly newType = signal('');
  private op: string | null = null;
  private pendingNew: Record<string, unknown> | null = null;

  readonly chargeText = computed(() => {
    const f = this.ctx()?.fullCharge;
    const v = typeof f === 'string' ? f : (f?.state ?? 'unknown');
    return !v || v === 'unknown' ? this.s.unknown : fmt(this.s.fullChargeLb, { lb: v });
  });

  word = (st: string): string => this.s.states[st] ?? st.replace(/_/g, ' ');
  stateWord = (r: Posted): string => this.word(r.calculation?.state ?? 'unknown');
  reasonWord = (r: Posted): string => { const k = r.calculation?.stateReason; return k ? (this.s.reasons[k] ?? '') : ''; };
  reviewId = (r: Posted): string => r.exceedance?.id ?? r.exceedanceId ?? '';

  ngOnInit(): void {
    void this.load(this.route.snapshot.paramMap.get('code') ?? '');
  }

  /** The code resolves to an asset; the appliance is that asset or its child; none offers the inline new one (RR6). */
  private async load(code: string): Promise<void> {
    try {
      const r = await this.api.get<{ assetId?: string; id?: string }>('/scan/resolve', { code });
      const id = r?.assetId ?? r?.id ?? '';
      this.assetId.set(id);
      if (!id) return this.state.set('none');
      if (await this.readContext(id)) return;
      const list = itemsOf<{ id: string; parentAssetId: string | null }>(await this.api.get<unknown>('/refrigerant/appliances', { parentAssetId: id }));
      const child = list.find((a) => a.parentAssetId === id);
      if (child && (await this.readContext(child.id))) return;
      this.state.set('none');
    } catch (x) {
      this.state.set(x instanceof ApiError && x.status === 404 ? 'none' : 'unavailable');
    }
  }

  private async readContext(applianceId: string): Promise<boolean> {
    try {
      const c = await this.api.get<QuickContext>(`/refrigerant/appliances/${applianceId}/quick-add`);
      this.ctx.set({ ...c, applianceId: c.applianceId ?? applianceId, openCylinders: c.openCylinders ?? [], reasons: c.reasons ?? [] });
      this.state.set('ready');
      return true;
    } catch (x) {
      if (x instanceof ApiError && x.status === 404) return false;
      throw x;
    }
  }

  private check(): string {
    if (!this.pounds().trim() && !this.ounces().trim()) return this.s.quantityRequired;
    const q = toPounds(this.pounds(), this.ounces());
    if (!q.ok) return q.problem === 'ounces_out_of_range' ? this.s.ouncesRange : this.s.quantityRequired;
    if (!this.reason()) return this.s.reasonRequired;
    // R7 close: an appliance with no refrigerant type on record cannot take an addition here (the post would be refused); say why in words
    if (!this.pendingNew && !this.ctx()?.refrigerantType) return this.s.typeMissing;
    return '';
  }

  async submit(): Promise<void> {
    if (this.busy() || this.offline()) return;
    const e = this.check();
    this.error.set(e);
    if (e) return;
    const c = this.ctx()!;
    const body: Record<string, unknown> = {
      applianceId: this.pendingNew ? null : c.applianceId, newAppliance: this.pendingNew,
      direction: 'add', occurredAt: new Date().toISOString(), occurredOn: null,
      enteredPounds: this.pounds().trim() || '0', enteredOunces: this.ounces().trim() || '0', refrigerantType: c.refrigerantType,
      reasonCode: this.reason(), reasonText: this.cylinder() === 'none' ? this.noCylReason().trim() || null : null,
      cylinderId: this.cylinder() === 'none' ? null : this.cylinder(), source: 'own', parts: [], acknowledgedWarnings: [],
    };
    this.busy.set(true);
    this.op ??= uuidv7();
    try {
      const r = await this.api.post<Posted>('/refrigerant/transactions', body, { 'X-Client-Operation-Id': this.op });
      this.op = null;
      this.dirty.clear(FORM_KEY);
      const created = r?.transaction?.applianceId;
      if (this.pendingNew && created) this.ctx.update((x) => ({ ...x!, applianceId: created }));
      this.result.set(r);
    } catch (x) {
      if (!keepsOp(x)) this.op = null;
      const ex = x as ApiError;
      this.error.set(ex instanceof ApiError && ex.status ? (ex.problem?.detail ?? this.s.failed) : this.s.notSaved);
    } finally {
      this.busy.set(false);
    }
  }

  /** RR6: no appliance, no block: the minimal appliance (name, type, under the scanned equipment) travels with the addition and is created by the R1 path. */
  async createNew(): Promise<void> {
    if (!this.newName().trim()) return this.error.set(this.s.nameRequired);
    if (!this.newType().trim()) return this.error.set(this.s.typeRequired);
    this.error.set('');
    const asset = await this.api.get<{ locationId?: string }>(`/assets/${this.assetId()}`).catch(() => ({}) as { locationId?: string });
    this.pendingNew = { name: this.newName().trim(), locationId: asset.locationId ?? null, parentAssetId: this.assetId(), tag: null, acknowledgedWarnings: [] };
    this.ctx.set({
      applianceId: '', applianceName: this.newName().trim(), location: null, refrigerantType: this.newType().trim(), fullCharge: 'unknown', lastResultState: null, openCylinders: [],
      reasons: ADDITION_REASONS.map((code) => ({ code, label: refR2.reasons[code] ?? code })), today: '',
    });
    this.state.set('ready');
  }

  another(): void {
    this.result.set(null);
    this.pounds.set('');
    this.ounces.set('');
    this.noCylReason.set('');
    this.error.set('');
  }
}
