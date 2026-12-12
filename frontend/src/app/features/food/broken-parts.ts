import { ChangeDetectionStrategy, Component, OnInit, computed, effect, inject, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { food } from '../../core/strings/food';
import { StateBanner } from '../../shell/ui';
import { AssetPicker, PickedAsset } from '../assets/picker';
import { uuidv7 } from '../assets/models';
import { whenIn } from '../records/common';
import { OpApi } from '../work-orders/op-api';
import { problemCode } from '../work-orders/models';
import { FoodNav } from './food-pages';
import { BrokenPart, BrokenPartForm, NOTE_MAX, PART_MAX, brokenPartBody, brokenPartErrors, kindText, offerText, statusText } from './food-models';

/** The time zone of a site of the signed-in person (the organization's zone when the site is not listed). */
function zoneOf(session: Session, siteId: string | null | undefined): string {
  const me = session.me();
  const site = (me?.sites ?? []).find((s) => s.id === siteId) as { timeZone?: string } | undefined;
  return site?.timeZone || me?.organization.defaultTimeZone || 'UTC';
}

/**
 * Run 15 R5 (FDA-11; spec 4.7): /food/broken-parts (pack_records.view). The broken and missing part records of the chosen site (all visible sites
 * when none is chosen), newest first, each opening its record.
 */
@Component({
  selector: 'ww-food-broken-list',
  imports: [RouterLink, StateBanner, FoodNav],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/food">{{ c.crumb }}</a></li><li aria-current="page">{{ s.listTitle }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.listTitle }}</h1><p class="ww-sub">{{ s.listIntro }}</p></div>
      @if (canCreate) { <div class="ww-mainaction"><a class="ww-btn ww-btn--primary" routerLink="/food/broken-parts/new">{{ s.add }}</a></div> }</div>
    <ww-food-nav />
    @if (error(); as e) { <ww-state [error]="e" (retry)="load()" /> }
    @else if (items(); as list) {
      @if (list.length) {
        <div class="ww-tablewrap"><table class="ww-table" data-testid="food-broken-list"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.record }}</th><th scope="col">{{ s.found }}</th><th scope="col">{{ s.asset }}</th><th scope="col">{{ s.part }}</th><th scope="col">{{ s.kind }}</th><th scope="col">{{ s.status }}</th></tr></thead>
          <tbody>@for (r of list; track r.id) {
            <tr><td><a class="ww-rec" [routerLink]="['/food/broken-parts', r.id]">{{ s.viewRecord }}</a></td><td>{{ when(r) }}</td><td>{{ r.assetTag ?? c.dash }}</td>
              <td>{{ r.part }}</td><td>{{ kind(r.kind) }}</td><td><span class="ww-chip ww-chip--neutral">{{ status(r.status) }}</span></td></tr>
          }</tbody></table></div>
      } @else { <p class="ww-muted">{{ s.empty }}</p> }
    } @else { <p class="ww-loading" role="status">{{ c.loading }}</p> }
  `,
})
export class BrokenPartListPage {
  readonly s = food.broken;
  readonly c = food.common;
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  readonly canCreate = this.session.can('pack_records.create');
  readonly items = signal<BrokenPart[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  kind = kindText;
  status = statusText;
  when = (r: BrokenPart) => whenIn(r.occurredAt ?? r.createdAt, zoneOf(this.session, r.siteId));

  constructor() {
    effect(() => {
      this.session.siteId();
      void this.load();
    });
  }

  async load(): Promise<void> {
    this.error.set(null);
    this.items.set(null);
    try {
      const r = await this.api.get<{ items: BrokenPart[] }>('/food/broken-parts', { siteId: this.session.siteId() || null });
      this.items.set(r?.items ?? []);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.error.set(x);
    }
  }
}

/**
 * Run 15 R5 (FDA-11-AC1; spec 4.7, PD28): /food/broken-parts/new (pack_records.create). Site, asset (it must carry a food flag; the server says so
 * otherwise), the part as text, broken or missing, the work order (optional; ?workOrder= prefills it), a note and when it was found (site time;
 * blank is now). Saved with X-Client-Operation-Id and a client record key (a retry gives the same record). The answer's offers are shown: the
 * corrective action draft is confirm-only and is not built in this release, so it shows as a disabled hint and nothing is created.
 */
@Component({
  selector: 'ww-food-broken-new',
  imports: [RouterLink, AssetPicker, FoodNav],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/food">{{ c.crumb }}</a></li><li><a routerLink="/food/broken-parts">{{ s.listTitle }}</a></li><li aria-current="page">{{ s.newTitle }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.newTitle }}</h1><p class="ww-sub">{{ s.newIntro }}</p></div></div>
    <ww-food-nav />
    @if (saved(); as r) {
      <section class="ww-card" aria-labelledby="fb-done-h">
        <h2 id="fb-done-h" tabindex="-1">{{ s.saved }}</h2>
        <p>{{ r.part }} ({{ kind(r.kind) }}), {{ r.assetTag ?? c.dash }}</p>
        @if (r.offers?.length) {
          <div data-testid="food-offers"><h3>{{ s.offers }}</h3>
            <ul>@for (o of r.offers ?? []; track o.kind) {
              <li>@if (o.kind === 'corrective_action_draft') {
                  <button type="button" class="ww-btn" disabled [attr.aria-describedby]="'fb-offer-' + o.kind">{{ s.draft }}</button>
                }
                <span class="ww-hint" [id]="'fb-offer-' + o.kind">{{ offer(o) }}</span></li>
            }</ul></div>
        }
        <div class="ww-actions"><a class="ww-btn ww-btn--primary" [routerLink]="['/food/broken-parts', r.id]">{{ s.viewRecord }}</a>
          <a class="ww-btn" routerLink="/food/broken-parts">{{ s.back }}</a></div>
      </section>
    } @else {
      @let e = errors();
      <form class="ww-form ww-card" data-ww-form="food-broken-part" (submit)="$event.preventDefault(); save()" novalidate>
        @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ s.failed }}</h2><p>{{ f }}</p></div></div> }
        <div class="ww-field" [class.is-invalid]="!!e['siteId']"><label for="fb-site">{{ s.site }} <span class="ww-req">{{ c.req }}</span></label>
          <select class="ww-select" id="fb-site" name="siteId" (change)="setSite($any($event.target).value)" [attr.aria-invalid]="!!e['siteId']" [attr.aria-describedby]="e['siteId'] ? 'fb-site-e' : null">
            <option value="" [selected]="!form.siteId">{{ c.chooseSite }}</option>
            @for (st of sites(); track st.id) { <option [value]="st.id" [selected]="form.siteId === st.id">{{ st.name }}</option> }
          </select>
          @if (e['siteId']) { <span class="ww-error" id="fb-site-e">{{ e['siteId'] }}</span> }</div>
        <ww-asset-picker idPrefix="fb-asset" [label]="s.assetLabel" [required]="true" [selected]="asset()" [error]="e['assetId']" (picked)="pick($event)" />
        <div class="ww-field" [class.is-invalid]="!!e['part']"><label for="fb-part">{{ s.partLabel }} <span class="ww-req">{{ c.req }}</span></label>
          <input class="ww-input" id="fb-part" name="part" [attr.maxlength]="partMax" [value]="form.part" (input)="form.part = $any($event.target).value"
            [attr.aria-invalid]="!!e['part']" [attr.aria-describedby]="e['part'] ? 'fb-part-e' : null" />
          @if (e['part']) { <span class="ww-error" id="fb-part-e">{{ e['part'] }}</span> }</div>
        <fieldset class="ww-fieldset" [class.is-invalid]="!!e['kind']" [attr.aria-describedby]="e['kind'] ? 'fb-kind-e' : null"><legend>{{ s.kindLabel }} <span class="ww-req">{{ c.req }}</span></legend>
          @for (k of kinds; track k) {
            <div class="ww-radio"><input type="radio" [id]="'fb-kind-' + k" name="kind" [value]="k" [checked]="form.kind === k" (change)="form.kind = k" />
              <label [for]="'fb-kind-' + k">{{ kind(k) }}</label></div>
          }
          @if (e['kind']) { <span class="ww-error" id="fb-kind-e">{{ e['kind'] }}</span> }</fieldset>
        <div class="ww-field"><label for="fb-wo">{{ s.workOrder }} <span class="ww-req">{{ c.opt }}</span></label>
          <input class="ww-input" id="fb-wo" name="workOrderId" maxlength="64" [value]="form.workOrderId ?? ''" (input)="form.workOrderId = $any($event.target).value" /></div>
        <div class="ww-field"><label for="fb-at">{{ atLabel() }} <span class="ww-req">{{ c.opt }}</span></label>
          <input class="ww-input" id="fb-at" name="occurredAt" type="datetime-local" [value]="form.occurredAt ?? ''" (input)="form.occurredAt = $any($event.target).value"
            (change)="form.occurredAt = $any($event.target).value" aria-describedby="fb-at-h" />
          <span class="ww-hint" id="fb-at-h">{{ s.occurredHint }}</span></div>
        <div class="ww-field" [class.is-invalid]="!!e['note']"><label for="fb-note">{{ s.note }} <span class="ww-req">{{ c.opt }}</span></label>
          <textarea class="ww-textarea" id="fb-note" name="note" rows="3" [attr.maxlength]="noteMax" [value]="form.note ?? ''" (input)="form.note = $any($event.target).value"
            [attr.aria-invalid]="!!e['note']" [attr.aria-describedby]="e['note'] ? 'fb-note-e' : null"></textarea>
          @if (e['note']) { <span class="ww-error" id="fb-note-e">{{ e['note'] }}</span> }</div>
        <div class="ww-formfoot">
          <a class="ww-btn" routerLink="/food/broken-parts">{{ s.back }}</a>
          <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ busy() ? s.saving : s.save }}</button>
        </div>
      </form>
    }
  `,
})
export class BrokenPartNewPage implements OnInit {
  readonly s = food.broken;
  readonly c = food.common;
  readonly partMax = PART_MAX;
  readonly noteMax = NOTE_MAX;
  readonly kinds = ['broken', 'missing'];
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly session = inject(Session);
  private readonly route = inject(ActivatedRoute, { optional: true });
  readonly sites = computed(() => this.session.me()?.sites ?? []);
  readonly site = signal('');
  readonly asset = signal<PickedAsset | null>(null);
  readonly errors = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  readonly saved = signal<BrokenPart | null>(null);
  /** The form values (the client record key and the operation id stay for a retry of the same record). */
  form: BrokenPartForm = { siteId: '', assetId: '', part: '', kind: '', workOrderId: '', note: '', occurredAt: '', clientRecordKey: uuidv7() };
  private opId: string | null = null;
  readonly atLabel = computed(() => fmt(food.broken.occurredAt, { zone: zoneOf(this.session, this.site() || null) }));
  kind = kindText;
  offer = offerText;

  ngOnInit(): void {
    const q = this.route?.snapshot.queryParamMap;
    const site = q?.get('site') || this.session.siteId() || (this.sites().length === 1 ? this.sites()[0].id : '');
    this.setSite(site);
    const wo = q?.get('workOrder');
    if (wo) this.form.workOrderId = wo;
    const assetId = q?.get('asset');
    if (assetId) void this.prefillAsset(assetId);
  }

  setSite(id: string): void {
    this.form.siteId = id;
    this.site.set(id);
  }

  pick(a: PickedAsset | null): void {
    this.asset.set(a);
    this.form.assetId = a?.id ?? '';
  }

  private async prefillAsset(id: string): Promise<void> {
    try {
      const a = await this.api.get<{ id: string; tag: string; name: string }>(`/assets/${id}`);
      if (a) this.pick({ id: a.id, label: `${a.tag} ${a.name}` });
    } catch {
      // the asset is chosen by search instead
    }
  }

  async save(): Promise<void> {
    if (this.busy()) return;
    this.failure.set(null);
    const e = brokenPartErrors(this.form);
    this.errors.set(e);
    if (Object.keys(e).length) {
      setTimeout(() => document.querySelector<HTMLElement>('form[data-ww-form="food-broken-part"] [aria-invalid="true"]')?.focus());
      return;
    }
    this.busy.set(true);
    this.opId ??= uuidv7();
    try {
      const r = await this.op.post<BrokenPart>('/food/broken-parts', brokenPartBody(this.form, zoneOf(this.session, this.form.siteId)), this.opId);
      this.opId = null;
      this.saved.set(r);
      setTimeout(() => document.getElementById('fb-done-h')?.focus());
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (x.status > 0 && x.status < 500) this.opId = null;
      const fields = x.fieldErrors();
      const known: Record<string, string> = {};
      for (const k of ['siteId', 'assetId', 'part', 'kind', 'note', 'workOrderId', 'occurredAt']) if (fields[k]) known[k] = fields[k];
      if (Object.keys(known).length) this.errors.set(known);
      const code = problemCode(x);
      this.failure.set(x.status === 0 || x.status >= 500 ? this.s.notSaved : (x.problem?.detail ?? code ?? this.s.failed));
    } finally {
      this.busy.set(false);
    }
  }
}

/** Run 15 R5 (FDA-11): /food/broken-parts/:id (pack_records.view): one broken or missing part record. */
@Component({
  selector: 'ww-food-broken-detail',
  imports: [RouterLink, StateBanner, FoodNav],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/food">{{ c.crumb }}</a></li><li><a routerLink="/food/broken-parts">{{ s.listTitle }}</a></li><li aria-current="page">{{ s.detailTitle }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.detailTitle }}</h1></div></div>
    <ww-food-nav />
    @if (error(); as e) {
      @if (e.status === 404) { <p class="ww-muted">{{ s.notFound }}</p> } @else { <ww-state [error]="e" (retry)="load()" /> }
    } @else if (record(); as r) {
      <dl class="ww-card ww-dl" data-testid="food-broken-detail">
        <dt>{{ s.part }}</dt><dd>{{ r.part }}</dd>
        <dt>{{ s.kind }}</dt><dd>{{ kind(r.kind) }}</dd>
        <dt>{{ s.status }}</dt><dd>{{ status(r.status) }}</dd>
        <dt>{{ s.asset }}</dt><dd>@if (r.assetId) { <a [routerLink]="['/assets', r.assetId]">{{ r.assetTag ?? r.assetId }}</a> } @else { {{ c.dash }} }</dd>
        <dt>{{ s.found }}</dt><dd>{{ when(r, r.occurredAt) }}</dd>
        <dt>{{ s.workOrderShort }}</dt><dd>@if (r.workOrderId) { <a [routerLink]="['/work-orders', r.workOrderId]">{{ r.workOrderId }}</a> } @else { {{ c.dash }} }</dd>
        <dt>{{ s.noteShort }}</dt><dd>{{ r.note || c.dash }}</dd>
        <dt>{{ s.createdAt }}</dt><dd>{{ when(r, r.createdAt) }}</dd>
        <dt>{{ s.sourceRef }}</dt><dd>{{ r.sourceRef ?? c.dash }}</dd>
      </dl>
      <p><a [routerLink]="['/records/pack', r.recordTypeCode, r.id]">{{ s.viewRecord }}</a></p>
    } @else { <p class="ww-loading" role="status">{{ c.loading }}</p> }
  `,
})
export class BrokenPartDetailPage implements OnInit {
  readonly s = food.broken;
  readonly c = food.common;
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  readonly record = signal<BrokenPart | null>(null);
  readonly error = signal<ApiError | null>(null);
  kind = kindText;
  status = statusText;
  when = (r: BrokenPart, v: string | null) => whenIn(v, zoneOf(this.session, r.siteId));

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    const id = this.route.snapshot.paramMap.get('id');
    if (!id) {
      void this.router.navigate(['/food/broken-parts']);
      return;
    }
    this.error.set(null);
    try {
      this.record.set(await this.api.get<BrokenPart>(`/food/broken-parts/${id}`));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.error.set(x);
    }
  }
}
