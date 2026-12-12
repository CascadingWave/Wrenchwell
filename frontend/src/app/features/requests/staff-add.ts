import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { rq } from '../../core/strings/requests';
import { rq2 } from '../../core/strings/requests-r2b';
import { DirtyTracker } from '../../shell/dirty';
import { RestoreForm } from '../../shell/restore-form';
import { Saved } from '../../shell/feedback';
import { StateBanner } from '../../shell/ui';
import { CreateAttempt, REPLAYED_HEADER, isRetryableFailure } from '../work-orders/client-id';
import { WoAssetPicker, WoPickedAsset } from '../work-orders/wo-asset-picker';
import { CategoryFields } from './category-fields';
import { WRQ_STAFF_ADD_FORM } from './form-keys';
import { AnswerDraft, CategoryOption, answerErrorsOf, customValuesOf, validateAnswers, versionOf } from './models-r2b';
import { RequestLookups, RequestView, URGENCIES, Urgency, codeOf, displayReference, looksLikeEmail, messageOf, orNull } from './models';

/** One create call kept for a Retry: the exact body (with its id) and headers that were sent. */
interface PendingCreate {
  body: Record<string, unknown> & { id: string };
  headers: Record<string, string>;
}

export interface RequestDraft {
  description: string;
  locationId: string;
  urgency: Urgency;
  safety: boolean;
  forName: string;
  forEmail: string;
  forPhone: string;
}

/** Client checks before any call (the server repeats every one). Keys are the form's field keys. */
export function validateRequest(d: RequestDraft): Record<string, string> {
  const e: Record<string, string> = {};
  const what = d.description.trim();
  if (!what) e['what'] = rq.add.whatRequired;
  else if (what.length > 2000) e['what'] = rq.add.whatLong;
  if (!d.locationId) e['location'] = rq.add.locationRequired;
  if (d.forEmail.trim() && !looksLikeEmail(d.forEmail)) e['forEmail'] = rq.add.behalfEmailInvalid;
  return e;
}

/** The server's field names mapped to this form's field keys. */
const FIELD_OF: Record<string, string> = {
  description: 'what', locationId: 'location', siteId: 'location', assetId: 'asset', suggestedUrgency: 'urgency',
  'enteredFor.name': 'forName', 'enteredFor.email': 'forEmail', 'enteredFor.phone': 'forPhone', enteredFor: 'forEmail',
};

/**
 * scr-wrq-staff-add (/requests/new; WRQ-01, WRQ-03, PEN-31 AC1): a signed-in person records a problem for themselves (T2)
 * or on behalf of someone (T3, the "Reported on behalf of" fields). Location (the site comes from it; the caller's sites
 * from GET /requests/lookups), optional asset (search or scan through GET /requests/asset-search; or from the scanned label, /requests/new?asset=<id>),
 * description, suggested urgency (a suggestion only) and the safety checkbox. Submit sends a client UUIDv7 as body id and
 * X-Client-Operation-Id (one id per attempt; R1 MOB-08 pattern): a lost answer offers Try again with the SAME call, and a
 * replayed answer shows the request that was already recorded. The recorded request is shown with its reference.
 * R2b (WRQ-11 AC1, AC4): an optional category; its current form version's questions appear below it and are checked
 * (required, type, choices) before the call; the body carries categoryId and customValues (the server stores the version).
 */
@Component({
  selector: 'ww-request-add',
  imports: [RouterLink, StateBanner, WoAssetPicker, CategoryFields, RestoreForm],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/requests/mine">{{ n.requests }}</a></li><li aria-current="page">{{ s.crumb }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    @if (!canCreate) {
      <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
        <div><h2>{{ s.deniedTitle }}</h2><p>{{ s.deniedBody }}</p></div></div>
    } @else if (done(); as r) {
      <div class="ww-banner ww-banner--success" role="status" id="done-h" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span>
        <div><h2>{{ doneTitle(r) }}</h2><p>{{ doneStatus(r) }}</p></div></div>
      <div class="ww-card">
        <dl class="ww-kv">
          <dt>{{ m.colRef }}</dt><dd class="ww-mono">{{ ref(r) }}</dd>
          <dt>{{ m.colWhat }}</dt><dd>{{ r.description }}</dd>
          <dt>{{ m.colWhere }}</dt><dd>{{ r.locationLabel }}</dd>
          <dt>{{ s.urgency }}</dt><dd>{{ urgencyLabel(r.suggestedUrgency) }}</dd>
          @if (doneCategory()) { <dt>{{ f.category }}</dt><dd>{{ doneCategory() }}</dd> }
          @if (r.safetyFlag) { <dt>{{ m.safety }}</dt><dd>{{ yes }}</dd> }
        </dl>
        <div class="ww-actions">
          <button type="button" class="ww-btn ww-btn--primary" (click)="another()">{{ s.addAnother }}</button>
          <a class="ww-btn" routerLink="/requests/mine">{{ s.openMine }}</a>
        </div>
      </div>
    } @else if (loadError(); as e) {
      <ww-state [error]="e" [what]="s.what2" (retry)="load()" />
    } @else if (loading()) {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ s.loading }}</div></div>
    } @else {
      @if (summary()) {
        <div class="ww-banner ww-banner--error" role="alert" id="sum-h" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ summary() }}</h2><p>{{ c.fixBelow }}</p></div></div>
      }
      @if (pending()) {
        <div class="ww-banner ww-banner--error" role="alert" id="fail-h" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ s.notSavedTitle }}</h2><p>{{ s.notSavedRetry }}</p>
            <div class="ww-actions"><button type="button" class="ww-btn ww-btn--primary" [disabled]="busy()" (click)="retry()">{{ s.retry }}</button></div></div></div>
      } @else if (failure(); as f) {
        <div class="ww-banner ww-banner--error" role="alert" id="fail-h" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ s.errorTitle }}</h2><p>{{ f }}</p></div></div>
      }
      @let e = errors();
      <form class="ww-form" wwRestore [attr.data-ww-form]="formKey" [attr.aria-label]="s.formLabel" (submit)="$event.preventDefault(); save()" (input)="changed()" (change)="changed()" novalidate>
        <div class="ww-field" [class.is-invalid]="e['what']"><label for="ra-what">{{ s.what }} <span class="ww-req">{{ c.req }}</span></label>
          <textarea class="ww-textarea" id="ra-what" name="description" rows="3" maxlength="2000" [value]="d().description" (input)="set('description', $any($event.target).value)"
            [attr.aria-invalid]="e['what'] ? 'true' : null" [attr.aria-describedby]="e['what'] ? 'ra-what-e' : null"></textarea>
          @if (e['what']) { <span class="ww-error" id="ra-what-e">{{ e['what'] }}</span> }</div>
        <div class="ww-field" [class.is-invalid]="e['location']"><label for="ra-loc">{{ s.location }} <span class="ww-req">{{ c.req }}</span></label>
          <select class="ww-select" id="ra-loc" name="locationId" (change)="set('locationId', $any($event.target).value)"
            [attr.aria-invalid]="e['location'] ? 'true' : null" [attr.aria-describedby]="e['location'] ? 'ra-loc-h ra-loc-e' : 'ra-loc-h'">
            <option value="" [selected]="!d().locationId">{{ s.chooseLocation }}</option>
            @for (l of locations(); track l.id) { <option [value]="l.id" [selected]="l.id === d().locationId">{{ l.label }}</option> }
          </select>
          <span class="ww-hint" id="ra-loc-h">{{ s.locationHint }}</span>
          @if (e['location']) { <span class="ww-error" id="ra-loc-e">{{ e['location'] }}</span> }</div>
        @if (categories().length) {
          <div class="ww-field" [class.is-invalid]="e['category']"><label for="ra-cat">{{ f.category }} <span class="ww-req">{{ c.opt }}</span></label>
            <select class="ww-select" id="ra-cat" name="categoryId" (change)="chooseCategory($any($event.target).value)"
              [attr.aria-invalid]="e['category'] ? 'true' : null" [attr.aria-describedby]="e['category'] ? 'ra-cat-h ra-cat-e' : 'ra-cat-h'">
              <option value="" [selected]="!categoryId()">{{ f.chooseCategory }}</option>
              @for (k of categories(); track k.id) { <option [value]="k.id" [selected]="k.id === categoryId()">{{ k.name }}</option> }
            </select>
            <span class="ww-hint" id="ra-cat-h">{{ f.categoryHint }}</span>
            @if (e['category']) { <span class="ww-error" id="ra-cat-e">{{ e['category'] }}</span> }</div>
          @if (category(); as k) {
            <ww-rq-category-fields [fields]="k.fields" [answers]="answers()" [errors]="answerErrors()" prefix="ra-cf" (answer)="setAnswer($event.key, $event.value)" />
          }
        }
        <fieldset class="ww-fieldset" [class.is-invalid]="e['asset']" aria-describedby="ra-ast-h"><legend>{{ s.asset }} <span class="ww-req">{{ c.opt }}</span></legend>
          <p class="ww-hint" id="ra-ast-h">{{ s.assetHint }}</p>
          @if (asset(); as a) {
            <ul class="ww-chip-set"><li class="ww-fchip">{{ a.label }}<button type="button" [attr.aria-label]="s.assetClear" (click)="clearAsset()">&#10005;</button></li></ul>
          }
          <ww-wo-asset-picker [searchPath]="assetSearchPath" (picked)="pickAsset($event)" />
          @if (e['asset']) { <span class="ww-error">{{ e['asset'] }}</span> }
        </fieldset>
        <fieldset class="ww-field" [class.is-invalid]="e['urgency']" aria-describedby="ra-urg-h"><legend>{{ s.urgency }} <span class="ww-req">{{ c.req }}</span></legend>
          @for (u of urgencies; track u) {
            <div class="ww-radio"><input type="radio" [id]="'ra-urg-' + u" name="suggestedUrgency" [value]="u" [checked]="d().urgency === u" (change)="set('urgency', u)" /><label [for]="'ra-urg-' + u">{{ urgencyLabel(u) }}</label></div>
          }
          <span class="ww-hint" id="ra-urg-h">{{ s.urgencyHint }}</span>
          @if (e['urgency']) { <span class="ww-error">{{ e['urgency'] }}</span> }</fieldset>
        <fieldset class="ww-fieldset" aria-describedby="ra-who-h"><legend>{{ s.behalf }} <span class="ww-req">{{ c.opt }}</span></legend>
          <p class="ww-hint" id="ra-who-h">{{ s.behalfHint }}</p>
          <div class="ww-field" [class.is-invalid]="e['forName']"><label for="ra-for-name">{{ s.behalfName }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" id="ra-for-name" name="forName" type="text" maxlength="200" autocomplete="off" [value]="d().forName" (input)="set('forName', $any($event.target).value)"
              [attr.aria-invalid]="e['forName'] ? 'true' : null" [attr.aria-describedby]="e['forName'] ? 'ra-for-name-e' : null" />
            @if (e['forName']) { <span class="ww-error" id="ra-for-name-e">{{ e['forName'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="e['forEmail']"><label for="ra-for-mail">{{ s.behalfEmail }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" id="ra-for-mail" name="forEmail" type="email" maxlength="254" autocomplete="off" [value]="d().forEmail" (input)="set('forEmail', $any($event.target).value)"
              [attr.aria-invalid]="e['forEmail'] ? 'true' : null" [attr.aria-describedby]="e['forEmail'] ? 'ra-for-mail-e' : null" />
            @if (e['forEmail']) { <span class="ww-error" id="ra-for-mail-e">{{ e['forEmail'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="e['forPhone']"><label for="ra-for-phone">{{ s.behalfPhone }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" id="ra-for-phone" name="forPhone" type="tel" maxlength="40" autocomplete="off" [value]="d().forPhone" (input)="set('forPhone', $any($event.target).value)"
              [attr.aria-invalid]="e['forPhone'] ? 'true' : null" [attr.aria-describedby]="e['forPhone'] ? 'ra-for-phone-e' : null" />
            @if (e['forPhone']) { <span class="ww-error" id="ra-for-phone-e">{{ e['forPhone'] }}</span> }</div>
        </fieldset>
        <div class="ww-field"><div class="ww-check"><input type="checkbox" id="ra-safe" name="safetyConcern" aria-describedby="ra-safe-h" [checked]="d().safety" (change)="set('safety', $any($event.target).checked)" />
          <label for="ra-safe">{{ s.safety }}</label></div>
          <span class="ww-hint" id="ra-safe-h">{{ s.safetyHint }}</span></div>
        @if (busy()) { <div role="status" class="ww-loading">{{ c.loading }}</div> }
        <div class="ww-formfoot">
          <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ s.submit }}</button>
          <button class="ww-btn" type="button" (click)="cancel()">{{ c.cancel }}</button>
        </div>
      </form>
    }
  `,
})
export class RequestAddPage implements OnInit {
  readonly s = rq.add;
  readonly c = rq.common;
  readonly m = rq.mine;
  readonly n = rq.nav;
  readonly f = rq2.fields;
  readonly yes = rq.common.yes;
  readonly formKey = WRQ_STAFF_ADD_FORM;
  readonly urgencies = URGENCIES;
  private readonly api = inject(Api);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  private readonly saved = inject(Saved);
  readonly canCreate = this.session.can('requests.create');
  /** The request asset search (requests.create; same answer as the work order search, which the requests pages never call). */
  readonly assetSearchPath = '/requests/asset-search';
  private readonly attempt = new CreateAttempt();

  readonly loading = signal(true);
  readonly loadError = signal<ApiError | null>(null);
  readonly locations = signal<{ id: string; siteId: string; label: string }[]>([]);
  readonly d = signal<RequestDraft>(emptyDraft());
  readonly asset = signal<{ id: string; label: string } | null>(null);
  readonly errors = signal<Record<string, string>>({});
  readonly summary = signal<string | null>(null);
  readonly failure = signal<string | null>(null);
  readonly pending = signal<PendingCreate | null>(null);
  readonly busy = signal(false);
  readonly done = signal<(RequestView & { replayed: boolean }) | null>(null);
  readonly doneCategory = signal<string | null>(null);
  readonly categories = signal<CategoryOption[]>([]);
  readonly categoryId = signal('');
  readonly answers = signal<AnswerDraft>({});
  readonly answerErrors = signal<Record<string, string>>({});
  readonly category = computed(() => this.categories().find((k) => k.id === this.categoryId()) ?? null);

  readonly siteOf = computed(() => this.locations().find((l) => l.id === this.d().locationId)?.siteId ?? null);
  urgencyLabel = (u: string) => rq.urgency[u] ?? u;
  ref = (r: RequestView) => displayReference(r.referenceCode);
  doneTitle = (r: RequestView) => fmt(this.s.savedTitle, { ref: displayReference(r.referenceCode) });
  doneStatus = (r: RequestView) => fmt(this.s.savedStatus, { status: r.statusLabel || r.status });

  ngOnInit(): void {
    if (this.canCreate) void this.load();
  }

  /** The caller's sites and locations (GET /requests/lookups, requests.create); an asset id from a scanned label is shown as chosen. */
  async load(): Promise<void> {
    this.loading.set(true);
    this.loadError.set(null);
    try {
      const lookups = await this.api.get<RequestLookups>('/requests/lookups');
      this.locations.set(lookups.locations.map((l) => ({ id: l.id, siteId: l.siteId, label: l.label })));
      this.categories.set(lookups.categories ?? []);
      if (this.categoryId() && !this.category()) this.chooseCategory('');
      const assetId = this.route.snapshot.queryParamMap.get('asset');
      if (assetId && /^[0-9a-f-]{36}$/i.test(assetId) && !this.asset()) this.asset.set({ id: assetId, label: fmt(this.s.assetFromLabel, { asset: assetId.slice(0, 8) }) });
    } catch (x) {
      this.loadError.set(x as ApiError);
    } finally {
      this.loading.set(false);
    }
  }

  set<K extends keyof RequestDraft>(key: K, value: RequestDraft[K]): void {
    this.d.update((d) => ({ ...d, [key]: value }));
  }

  /** Any change of the entries starts a new create attempt (a new client id); a kept failed call is dropped with it. */
  changed(): void {
    if (this.busy()) return;
    this.attempt.reset();
    this.pending.set(null);
  }

  /** A different category shows its questions; answers to the previous category's questions are dropped. */
  chooseCategory(id: string): void {
    this.categoryId.set(id);
    this.answers.set({});
    this.answerErrors.set({});
    this.errors.update((e) => {
      const rest = { ...e };
      delete rest['category'];
      return rest;
    });
  }

  setAnswer(key: string, value: string): void {
    this.answers.update((a) => ({ ...a, [key]: value }));
  }

  pickAsset(a: WoPickedAsset | null): void {
    if (!a) return;
    this.asset.set({ id: a.id, label: a.label });
    this.changed();
  }

  clearAsset(): void {
    this.asset.set(null);
    this.changed();
  }

  async save(): Promise<void> {
    if (this.busy()) return;
    this.failure.set(null);
    const d = this.d();
    const k = this.category();
    if (this.showErrors(validateRequest(d), k ? validateAnswers(k.fields, this.answers()) : {})) return;
    const forAny = [d.forName, d.forEmail, d.forPhone].some((v) => v.trim());
    const id = this.attempt.current();
    await this.send({
      body: {
        id, siteId: this.siteOf(), locationId: d.locationId, assetId: this.asset()?.id ?? null, description: d.description.trim(), suggestedUrgency: d.urgency,
        safetyConcern: d.safety, enteredFor: forAny ? { name: orNull(d.forName), email: orNull(d.forEmail), phone: orNull(d.forPhone) } : null,
        categoryId: k?.id ?? null, customValues: k ? customValuesOf(k.fields, this.answers()) : null,
      },
      headers: this.attempt.headers(),
    });
  }

  /** MOB-08 Retry: the same body (same id) and the same X-Client-Operation-Id as the call whose answer was lost. */
  async retry(): Promise<void> {
    const call = this.pending();
    if (!call || this.busy()) return;
    await this.send(call);
  }

  private async send(call: PendingCreate): Promise<void> {
    this.busy.set(true);
    try {
      const res = await this.api.postWithHeaders<RequestView>('/requests', call.body, call.headers);
      const replayed = (res.header(REPLAYED_HEADER) ?? '').toLowerCase() === 'true';
      this.attempt.reset();
      this.pending.set(null);
      const ref = displayReference(res.body.referenceCode);
      this.saved.saved(fmt(replayed ? this.s.alreadySaved : this.s.saved, { ref }));
      this.dirty.clear(this.formKey);
      const k = this.category();
      this.doneCategory.set(k ? fmt(rq2.detail.categoryVersion, { name: k.name, version: versionOf(k) }) : null);
      this.done.set({ ...res.body, replayed });
      setTimeout(() => document.getElementById('done-h')?.focus());
    } catch (x) {
      this.fail(x, call);
    } finally {
      this.busy.set(false);
    }
  }

  private fail(x: unknown, call: PendingCreate): void {
    if (!(x instanceof ApiError)) throw x;
    if (isRetryableFailure(x)) {
      this.pending.set(call);
      setTimeout(() => document.getElementById('fail-h')?.focus());
      return;
    }
    this.pending.set(null);
    const code = codeOf(x);
    if (code === 'client_id_conflict' || code === 'invalid_id') this.attempt.reset();
    if (code === 'category_retired') {
      this.showErrors({ category: rq2.fields.categoryRetired });
      void this.load();
      return;
    }
    const k = this.category();
    const answerErrs = k ? answerErrorsOf(x, k.fields) : {};
    if (Object.keys(answerErrs).length && this.showErrors({}, answerErrs)) return;
    const errs: Record<string, string> = {};
    for (const [k, msg] of Object.entries(x.fieldErrors())) {
      const name = k.split('.').map((part) => part.charAt(0).toLowerCase() + part.slice(1)).join('.'); // EnteredFor.Email -> enteredFor.email
      const key = FIELD_OF[name] ?? name;
      errs[key] = msg;
    }
    const known = Object.keys(errs).filter((k) => Object.values(FIELD_OF).includes(k));
    if (known.length && this.showErrors(Object.fromEntries(known.map((k) => [k, errs[k]])))) return;
    this.failure.set(messageOf(x) || rq.pub.notSentBody);
    setTimeout(() => document.getElementById('fail-h')?.focus());
  }

  private showErrors(errs: Record<string, string>, answerErrs: Record<string, string> = {}): boolean {
    this.errors.set(errs);
    this.answerErrors.set(answerErrs);
    const n = Object.keys(errs).length + Object.keys(answerErrs).length;
    this.summary.set(n === 0 ? null : n === 1 ? this.c.fixField : fmt(this.c.fixFields, { count: n }));
    if (n) setTimeout(() => document.getElementById('sum-h')?.focus());
    return n > 0;
  }

  /** After a recorded request: an empty form for the next one (a new create attempt). */
  another(): void {
    this.done.set(null);
    this.d.set(emptyDraft());
    this.asset.set(null);
    this.chooseCategory('');
    this.doneCategory.set(null);
    this.errors.set({});
    this.summary.set(null);
    this.attempt.reset();
    setTimeout(() => document.getElementById('page-h')?.focus());
  }

  /** Cancel discards the entries, so nothing is left unsaved and the leave prompt never fires. */
  cancel(): void {
    this.dirty.clear(this.formKey);
    void this.router.navigate(['/requests/mine']);
  }
}

function emptyDraft(): RequestDraft {
  return { description: '', locationId: '', urgency: 'normal', safety: false, forName: '', forEmail: '', forPhone: '' };
}
